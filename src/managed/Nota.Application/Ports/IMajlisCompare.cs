// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (c) 2026 Minbar contributors. Based on Nota (Nota DAW Team and contributors).

namespace Nota.Application;

public sealed record MajlisComparison(double OriginalLufs, double ProcessedLufs);

/// <summary>Hearing the recordings without effects against the finished mix, at the same loudness.</summary>
public interface IMajlisCompare
{
    /// <summary>Renders a passage both ways to measure it. Needs the engine to itself, like an export; the playhead ends at <paramref name="startBeat"/>.</summary>
    MajlisComparison Measure(double startBeat, double seconds, bool loop, bool metronome);

    /// <summary>Plays the original or the finished mix from here on. The louder of the two is turned down.</summary>
    void Listen(bool original);

    /// <summary>Puts every effect and level back.</summary>
    void End();
}
