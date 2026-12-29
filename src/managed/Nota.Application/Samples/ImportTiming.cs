// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (c) 2026 Nota DAW Team and contributors. See AUTHORS and LICENSES/.

namespace Nota.Application.Samples;

public static class ImportTiming
{
    // A converted clip follows its displayed (possibly warped) length. A placeholder
    // has no displayed duration yet and uses the source at the current project tempo.
    public static double Length(double displayed, long frames, double sampleRate, double bpm)
        => displayed > 0 ? displayed : frames / sampleRate * bpm / 60.0;

    public static double BeatsPerFrame(double beats, int frames) => frames > 0 ? beats / frames : 0;

    /// <summary>Longer than this is a recording, not a loop, whatever tempo was heard in it.</summary>
    public const double LoopMaxSeconds = 60;

    // Minbar: only a short loop is fitted to the project's tempo. A recording keeps its own speed: Nota also
    // fitted long takes and files not indexed yet, which played a reciter at 4/5 speed beside his own crowd.
    public static (double Tempo, int Semitones) Adjustments(SampleInfo? sample, double measured,
        bool warpLoops, MusicalKey? matchKey)
    {
        double tempo = sample switch
        {
            { Kind: SampleKind.Loop, DurationSec: <= LoopMaxSeconds } when warpLoops => sample.Bpm > 0 ? sample.Bpm : measured,
            _ => 0,
        };
        int shift = matchKey is { } project && sample is { Kind: not SampleKind.OneShot, Key: { } key }
            ? key.SemitonesTo(project) : 0;
        return (tempo, shift);
    }
}
