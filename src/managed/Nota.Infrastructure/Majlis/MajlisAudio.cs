// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (c) 2026 Minbar contributors. Based on Nota (Nota DAW Team and contributors).
//
// Minbar's majlis features on audio clips (IMajlisAudio), in the three steps ClipAi uses: read the
// clip, work on any thread, apply as one undo step.

using Nota.Application;
using Nota.Application.Majlis;
using Nota.Application.Samples;
using Nota.Engine;

namespace Nota.Infrastructure;

public sealed class MajlisAudio(TrackCollection tracks, AudioIo audio, EditHistory history, SampleProvenance samples) : IMajlisAudio
{
    private sealed class Job : MajlisJob
    {
        public required Track Track { get; init; }
        public required AudioClipInfo Clip { get; init; }
        public required AudioClipDto Shape { get; init; }
        public required float[] Data { get; init; }       // the whole source, interleaved
        public required int Channels { get; init; }
        public required double Rate { get; init; }
        public required long From { get; init; }          // the part the clip plays, in source frames
        public required long To { get; init; }

        public ReadOnlySpan<float> Played => Data.AsSpan((int)(From * Channels), (int)((To - From) * Channels));
    }

    public int[] AudioClips(int trackId)
    {
        if (tracks.FindById(trackId) is not { } track || !track.TryGetSnapshot(out var info)) return [];
        var list = new List<int>();
        for (int i = 0; i < info.ClipCount; i++)
            if (track.Clips.TryGetAudioClipInfo(i, out var clip) && AudioClipState.Capture(track, i, clip).Active) list.Add(i);
        return list.ToArray();
    }

    public MajlisJob Read(int trackId, int clipIndex)
    {
        var track = tracks.FindById(trackId) ?? throw new InvalidOperationException("There is no such track.");
        if (!track.Clips.TryGetAudioClipInfo(clipIndex, out var clip)) throw new InvalidOperationException("That isn't an audio clip.");
        if (!audio.TryGetSampleInfo(clip.SampleId, out var info) || info.Frames <= 0 || info.Channels <= 0 || info.SampleRate <= 0)
            throw new InvalidOperationException("This clip has no audio.");
        var data = audio.ReadSample(clip.SampleId);
        long frames = data.Length / info.Channels, from = 0, to = frames;
        if (!clip.WarpEnabled)
        {
            from = Math.Clamp((long)Math.Floor(clip.SourceOffsetFrames), 0, frames);
            to = clip.LengthFrames > 0 ? Math.Clamp(from + clip.LengthFrames, from, frames) : frames;
        }
        if (to - from < info.SampleRate) throw new InvalidOperationException("This clip is shorter than a second.");
        return new Job
        {
            TrackId = trackId, ClipIndex = clipIndex, Track = track, Clip = clip, Shape = AudioClipState.Capture(track, clipIndex, clip),
            Data = data, Channels = info.Channels, Rate = info.SampleRate, From = from, To = to,
        };
    }

    public MajlisReading Analyze(MajlisJob job)
    {
        var j = (Job)job;
        var slaps = MajlisDsp.FindSlaps(j.Played, j.Channels, j.Rate);
        double gain = 20 * Math.Log10(Math.Max(1e-6, j.Clip.Gain));
        return new MajlisReading(slaps.Seconds, MajlisDsp.Loudness(j.Played, j.Channels, j.Rate) + gain, slaps.Count, slaps.PerMinute,
            slaps.TypicalPeakDb + gain, slaps.LoudPeakDb + gain);
    }

    public (double WordBeat, double EndBeat)[] PhraseEnds(MajlisJob job, double bpm)
    {
        var j = (Job)job;
        RequirePlain(j);
        double beats = bpm / 60;
        return Array.ConvertAll(MajlisDsp.FindPhraseEnds(j.Played, j.Channels, j.Rate),
            e => (j.Clip.StartBeat + e.WordSeconds * beats, j.Clip.StartBeat + e.EndSeconds * beats));
    }

    public string RemoveNoise(MajlisJob job, double amountDb, (double Beat, double Beats)? noise, double bpm,
        IProgress<double>? progress = null, CancellationToken ct = default)
    {
        var j = (Job)job;
        double[] profile;
        if (noise is { } n)
        {
            RequirePlain(j);
            long at = j.From + (long)((n.Beat - j.Clip.StartBeat) * 60 / bpm * j.Rate), length = (long)(n.Beats * 60 / bpm * j.Rate);
            if (at < j.From || at + length > j.To) throw new InvalidOperationException("The noise sample is outside this clip.");
            profile = MajlisDsp.NoiseFrom(j.Data, j.Channels, at, length);
        }
        else profile = MajlisDsp.NoiseOf(j.Played, j.Channels);
        string path = Path.Combine(Path.GetTempPath(), $"minbar-clean-{Guid.NewGuid():N}.wav");
        try
        {
            using var w = new WavWriter(path, (int)Math.Round(j.Rate), j.Channels, WavBitDepth.Pcm24);
            MajlisDsp.RemoveNoise(j.Data, j.Channels, profile, amountDb, (block, frames) => w.WriteFrames(block, frames), progress, ct);
        }
        catch
        {
            try { File.Delete(path); } catch { /* temp; best-effort */ }
            throw;
        }
        return path;
    }

    public void Replace(MajlisJob job, string cleaned)
    {
        var j = (Job)job;
        if (!tracks.Contains(j.Track) || !j.Track.Clips.TryGetAudioClipInfo(j.ClipIndex, out var now) || now != j.Clip)
            throw new InvalidOperationException("The clip changed while Minbar was working on it.");
        history.BeginGroup();
        try
        {
            // The old clip goes first: a clip added over it could trim or reorder it.
            j.Track.Clips.Remove(j.ClipIndex);
            int index = AudioClipState.Restore(j.Track, j.Shape, cleaned);
            if (index < 0) throw new InvalidOperationException("Minbar couldn't load the cleaned recording. Undo brings the original back.");
            if (j.Track.Clips.TryGetAudioClipInfo(index, out var info)) samples.RememberSource(info.SampleId, cleaned);
        }
        finally { history.EndGroup(); }
    }

    private static void RequirePlain(Job j)
    {
        if (j.Clip.WarpEnabled || j.Clip.Reversed)
            throw new InvalidOperationException("Turn Warp (and Reverse) off on this clip first: a majlis plays at its own speed.");
    }
}
