// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (c) 2026 Minbar contributors. Based on Nota (Nota DAW Team and contributors).

using Nota.Application.Majlis;

namespace Nota.Application;

/// <summary>What a track's recording holds: its loudness, the chest slaps heard in it and how many phrases end in it.</summary>
public sealed record MajlisReading(double Seconds, double Lufs, int Slaps, double SlapsPerMinute, double SlapPeakDb, double LoudSlapPeakDb);

/// <summary>A clip's audio read on the engine thread, to be worked on elsewhere.</summary>
public abstract class MajlisJob
{
    public required int TrackId { get; init; }
    public required int ClipIndex { get; init; }
}

/// <summary>Minbar's majlis features on audio clips. Each reads on the engine thread, works on any
/// thread and applies on the engine thread as one undo step. Failures throw
/// <see cref="InvalidOperationException"/> with a message for the user.</summary>
public interface IMajlisAudio
{
    /// <summary>The audio clips that are switched on, on a track.</summary>
    int[] AudioClips(int trackId);

    MajlisJob Read(int trackId, int clipIndex);

    MajlisReading Analyze(MajlisJob job);

    /// <summary>Phrase ends in project beats. The clip must play unwarped.</summary>
    (double WordBeat, double EndBeat)[] PhraseEnds(MajlisJob job, double bpm);

    /// <summary>Writes a cleaned copy of the clip's source. <paramref name="noise"/> is a passage of noise
    /// alone in project beats; null estimates it from the quietest parts. Returns the file.</summary>
    string RemoveNoise(MajlisJob job, double amountDb, (double Beat, double Beats)? noise, double bpm,
        IProgress<double>? progress = null, CancellationToken ct = default);

    /// <summary>Puts the cleaned file in the clip's place, with the same shape. The original recording is not changed.</summary>
    void Replace(MajlisJob job, string cleaned);
}
