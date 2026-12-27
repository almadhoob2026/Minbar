// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (c) 2026 Minbar contributors. Based on Nota (Nota DAW Team and contributors).
//
// Minbar's A/B: the recordings without effects against the finished mix. The original is every effect
// off and the returns silent; faders and pans stay. The louder side is turned down on the master
// fader, which comes after the limiter, so neither side can clip.

using Nota.Application;
using Nota.Application.Majlis;
using Nota.Engine;

namespace Nota.Infrastructure;

public sealed class MajlisCompare(Nota.Engine.Engine engine) : IMajlisCompare
{
    private const int Rate = 48000;
    private readonly List<(Track Track, int Device)> _off = [];
    private readonly List<(Track Track, float Volume)> _returns = [];
    private float? _master;
    private MajlisComparison? _measured;

    public MajlisComparison Measure(double startBeat, double seconds, bool loop, bool metronome)
    {
        End();
        bool wasRunning = engine.Audio.IsRunning;
        var region = (engine.Transport.LoopStart, engine.Transport.LoopEnd);
        engine.Audio.Stop();
        engine.Transport.SetLoop(false, 0, 0);
        engine.Transport.SetMetronome(false);
        engine.Transport.Stop();
        try
        {
            engine.SetOfflineRender(true, Rate);
            double processed = Loudness(startBeat, seconds);
            Original(true);
            double original;
            try { original = Loudness(startBeat, seconds); }
            finally { Original(false); }
            return _measured = new MajlisComparison(original, processed);
        }
        finally
        {
            engine.Transport.Stop();
            engine.Transport.Seek(startBeat);
            engine.Transport.SetLoop(loop, region.LoopStart, region.LoopEnd);
            engine.Transport.SetMetronome(metronome);
            try { if (wasRunning) engine.Audio.Start(); }
            finally { if (!engine.Audio.IsRunning) engine.SetOfflineRender(false); }
        }
    }

    public void Listen(bool original)
    {
        var m = _measured ?? throw new InvalidOperationException("Measure first.");
        float master = _master ??= engine.Mixer.MasterVolume;
        double here = original ? m.OriginalLufs : m.ProcessedLufs, other = original ? m.ProcessedLufs : m.OriginalLufs;
        // Silence on either side has no loudness to match.
        double down = here > -69 && other > -69 ? Math.Min(0, other - here) : 0;
        Original(original);
        engine.Mixer.SetMasterVolume(master * (float)Math.Pow(10, down / 20));
    }

    public void End()
    {
        Original(false);
        if (_master is { } master) engine.Mixer.SetMasterVolume(master);
        _master = null;
        _measured = null;
    }

    private void Original(bool on)
    {
        if (!on)
        {
            foreach (var (track, device) in _off) if (track.IsAvailable && device < track.Devices.AudioEffectCount) track.Devices.SetAudioEffectBypassed(device, false);
            foreach (var (track, volume) in _returns) if (track.IsAvailable) track.SetVolume(volume);
            _off.Clear();
            _returns.Clear();
            return;
        }
        if (_off.Count > 0 || _returns.Count > 0) return;
        var all = new List<Track> { engine.Tracks.Master };
        for (int i = 0; i < engine.Tracks.Count; i++)
            if (engine.Tracks.TryGetSnapshot(i, out var info) && engine.Tracks.FindById(info.Id) is { } track)
            {
                all.Add(track);
                if (info.Kind != TrackKind.Return) continue;
                _returns.Add((track, info.Volume));
                track.SetVolume(0);
            }
        foreach (var track in all)
            for (int d = 0; d < track.Devices.AudioEffectCount; d++)
                if (!track.Devices.IsAudioEffectBypassed(d))
                {
                    track.Devices.SetAudioEffectBypassed(d, true);
                    _off.Add((track, d));
                }
    }

    private double Loudness(double startBeat, double seconds)
    {
        const int chunk = 8192;
        engine.Transport.Stop();
        engine.Transport.Seek(startBeat);
        engine.Transport.Play();
        var all = new float[(int)(seconds * Rate) * 2];
        for (int at = 0; at < all.Length; at += chunk * 2)
            engine.RenderOffline(all.AsSpan(at, Math.Min(chunk * 2, all.Length - at)), Rate);
        engine.Transport.Stop();
        return MajlisDsp.Loudness(all, 2, Rate);
    }
}
