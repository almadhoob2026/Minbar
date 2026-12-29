// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (c) 2026 Minbar contributors. Based on Nota (Nota DAW Team and contributors).
//
// MCP tools — Minbar's majlis operations on recorded voice and crowd tracks. The bundled Majlis
// tools (Nota.Scripting/Bundled) are built on them.

using System.ComponentModel;
using ModelContextProtocol.Server;
using Nota.Application;
using Nota.Engine;

namespace Nota.Mcp.Tools;

[McpServerToolType]
public sealed class MajlisTools(Transport transport, EditHistory history, IEngineDispatch dispatch, IArrangementRefresh refresh, IMajlisAudio majlis, IMajlisEffects effects)
    : ToolGroup(dispatch, refresh, history.BeginGroup, history.EndGroup)
{
    public sealed record TrackReading(
        [property: Description("Loudness of the longest clip, LUFS, before effects")] double Lufs,
        double Seconds, int Slaps, double SlapsPerMinute,
        [property: Description("Peak of a typical slap, dBFS")] double SlapPeakDb,
        [property: Description("Peak of a loud slap (90th percentile), dBFS")] double LoudSlapPeakDb);

    [McpServerTool(Name = "majlis_analyze"), ToolSafety(Safety.Read), Description(
        "Measure a recorded track without playing it: loudness, and the chest slaps (latm) in it — how many per minute and how loud. "
        + "The crowd track of a latmiya has the higher slapsPerMinute × (slapPeakDb − lufs).")]
    public async Task<TrackReading> Analyze(int trackId)
    {
        var clips = await Clips(trackId);
        MajlisReading? best = null;
        foreach (int clip in clips)
        {
            var job = await Read(() => majlis.Read(trackId, clip));
            var r = await Task.Run(() => majlis.Analyze(job));
            if (best is null || r.Seconds > best.Seconds) best = r;
        }
        static double R(double v) => Math.Round(v, 1);
        return new TrackReading(R(best!.Lufs), R(best.Seconds), best.Slaps, R(best.SlapsPerMinute), R(best.SlapPeakDb), R(best.LoudSlapPeakDb));
    }

    public sealed record PhraseEndBeats(double WordBeat, double EndBeat);

    [McpServerTool(Name = "majlis_phrase_ends"), ToolSafety(Safety.Read), Description(
        "Find where the phrases (verses) on a voice track end: the start of the last word and the end of the voice before a pause, in "
        + "beats. Clips must play unwarped and the tempo must not be automated.")]
    public async Task<PhraseEndBeats[]> PhraseEnds(int trackId)
    {
        double bpm = await Read(() => transport.IsTempoAutomated
            ? throw new InvalidOperationException("The tempo is automated: remove its lane first.") : transport.Bpm);
        var all = new List<PhraseEndBeats>();
        foreach (int clip in await Clips(trackId))
        {
            var job = await Read(() => majlis.Read(trackId, clip));
            foreach (var (word, end) in await Task.Run(() => majlis.PhraseEnds(job, bpm)))
                all.Add(new PhraseEndBeats(Math.Round(word, 4), Math.Round(end, 4)));
        }
        return all.OrderBy(e => e.WordBeat).ToArray();
    }

    [McpServerTool(Name = "majlis_play_as_recorded"), ToolSafety(Safety.Change), Description(
        "Switch Warp off on every recording of a track, so it plays at the speed it was recorded at and not fitted to the project's tempo. "
        + "Returns how many had it on.")]
    public Task<int> PlayAsRecorded(int trackId) => Mutate(() => majlis.PlayAsRecorded(trackId));

    public sealed record LineUpReading(
        [property: Description("False when the two recordings have too little in common to tell; nothing was moved")] bool Found,
        [property: Description("How far the recordings were moved against each other, ms; 0 = they were already together")] double MovedMs,
        [property: Description("The best match against the next best; 2 and more is sure")] double Certainty,
        [property: Description("How much they slip apart from start to end, ms (recorders with different clocks)")] double DriftMs);

    [McpServerTool(Name = "majlis_line_up"), ToolSafety(Safety.Change), Description(
        "Line up two recordings of the same event on the timeline by listening to both (they need not share a start or an end), as one undo "
        + "step. Moves the recordings of trackId to fit referenceTrackId. Clips must play unwarped and the tempo must not be automated.")]
    public async Task<LineUpReading> LineUp(int referenceTrackId, int trackId)
    {
        if (referenceTrackId == trackId) throw new ArgumentException("Choose two different tracks.");
        double bpm = await Read(() => transport.IsTempoAutomated
            ? throw new InvalidOperationException("The tempo is automated: remove its lane first.") : transport.Bpm);
        MajlisJob a = await Longest(referenceTrackId), b = await Longest(trackId);
        var found = await Task.Run(() => majlis.Compare(a, b));
        double certainty = Math.Round(found.Certainty, 1);
        if (found.Certainty < 1.6) return new LineUpReading(false, 0, certainty, 0);
        double moved = await Mutate(() => majlis.Align(a, b, found, bpm));
        return new LineUpReading(true, Math.Round(moved * 1000, 1), certainty, Math.Round(found.DriftSeconds * 1000, 1));
    }

    private async Task<MajlisJob> Longest(int trackId)
    {
        MajlisJob? best = null;
        foreach (int clip in await Clips(trackId))
        {
            var job = await Read(() => majlis.Read(trackId, clip));
            if (best is null || job.Seconds > best.Seconds) best = job;
        }
        return best!;
    }

    [McpServerTool(Name = "majlis_remove_noise"), ToolSafety(Safety.Change), Description(
        "Lower steady background noise (fans, air conditioning, hiss) on every audio clip of a track, as one undo step. The recordings on disk "
        + "are not changed. amountDb 1..24 is the most it takes off (6–12 sounds natural). noiseBeat and noiseBeats choose a passage of noise "
        + "alone on the first clip; without them it is estimated from the quietest parts. Returns how many clips were cleaned.")]
    public async Task<int> RemoveNoise(int trackId, double amountDb = 8, double? noiseBeat = null, double? noiseBeats = null)
    {
        if (amountDb is < 1 or > 24) throw new ArgumentException("amountDb is 1..24");
        double bpm = await Read(() => transport.Bpm);
        (double, double)? noise = noiseBeat is { } at && noiseBeats is { } length && length > 0 ? (at, length) : null;
        var clips = await Clips(trackId);
        if (noise is not null && clips.Length > 1) throw new InvalidOperationException("A noise sample works with one clip on the track. Leave it out, or join the clips first.");
        var ct = AssistantToken;
        var done = new List<(MajlisJob Job, string File)>();
        try
        {
            foreach (int clip in clips)
            {
                var job = await Read(() => majlis.Read(trackId, clip));
                done.Add((job, await Task.Run(() => majlis.RemoveNoise(job, amountDb, noise, bpm, null, ct), ct)));
            }
            // Last clip first, so the indexes of the ones before it stay as they were read.
            await Mutate(() => { for (int i = done.Count - 1; i >= 0; i--) majlis.Replace(done[i].Job, done[i].File); });
        }
        finally
        {
            foreach (var (_, file) in done) try { File.Delete(file); } catch { /* temp; best-effort */ }
        }
        return done.Count;
    }

    [McpServerTool(Name = "majlis_add_effect"), ToolSafety(Safety.Change), Description(
        "Put one of the EffeTune effects on a track with a preset, or change the one already there: Dattorro Plate Reverb, FDN Reverb, RS Reverb or "
        + "Echo Delay. It goes before a Ceiling that ends the chain. amount 0..2 scales its level (1 = as the preset). Without a preset it uses the "
        + "effect's defaults. Returns the device's index in the chain.")]
    public Task<int> AddEffect(int trackId, string effect, string? preset = null, double amount = 1)
    {
        if (amount is < 0 or > 2) throw new ArgumentException("amount is 0..2");
        return Mutate(() => effects.Add(trackId, effect, preset, amount));
    }

    private async Task<int[]> Clips(int trackId)
    {
        var clips = await Read(() => majlis.AudioClips(trackId));
        return clips.Length > 0 ? clips : throw new InvalidOperationException("This track has no recording on it.");
    }
}
