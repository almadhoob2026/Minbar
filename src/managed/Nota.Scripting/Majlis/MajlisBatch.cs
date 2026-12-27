// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (c) 2026 Minbar contributors. Based on Nota (Nota DAW Team and contributors).
//
// Several recordings through one voice style, each to its own file. Every file gets an engine of its
// own, so the open project is not touched, and goes through the same tools as by hand: Remove noise,
// Voice style, then Loudness for publishing until it is on target.

using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Nota.Application;
using Nota.Application.Samples;
using Nota.Engine;
using Nota.Mcp;
using Nota.Mcp.Assistant;
using Nota.Scripting.Devices;
using Nota.Scripting.Model;

namespace Nota.Scripting.Majlis;

public sealed record MajlisBatchOptions(string Style, string PublishTo, bool RemoveNoise, ExportFormat Format, string Folder);

public sealed record MajlisBatchResult(string Output, double Lufs, double TruePeak, bool OnTarget);

public sealed class MajlisBatch(Func<Nota.Engine.Engine, SampleProvenance, IMajlisAudio> audio, Func<Nota.Engine.Engine, IAudioExporter> exporter)
{
    private const double Bpm = 120, Tail = 3, Enough = 26;   // seconds: echoes that ring on, and what the loudness tool needs

    /// <summary>Works on the calling thread. A failure throws with a message for the user.</summary>
    public MajlisBatchResult Process(string file, MajlisBatchOptions options, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        string work = Directory.CreateTempSubdirectory("minbar-batch").FullName;
        using var ui = new WorkThread();
        using var engine = new Nota.Engine.Engine();
        ScriptingService? scripting = null;
        try
        {
            engine.Transport.SetBpm(Bpm);
            var track = engine.Tracks.AddAudio();
            if (!track.Clips.TryAddAudio(file, 0, out int clip) || !track.Clips.TryGetAudioClipInfo(clip, out var info)
                || !engine.Audio.TryGetSampleInfo(info.SampleId, out var source) || source.Frames <= 0 || source.SampleRate <= 0)
                throw new InvalidOperationException("This file could not be read. Use WAV, FLAC or MP3.");
            double seconds = source.Frames / (double)source.SampleRate + Tail;
            int rate = (int)source.SampleRate is 44100 or 48000 or 88200 or 96000 ? (int)source.SampleRate : 48000;
            if (options.Format == ExportFormat.Mp3 && rate > 48000) rate = 48000;

            var samples = new SampleProvenance(engine.Tracks);
            var services = new ServiceCollection();
            foreach (object part in new object[] { engine.Tracks, engine.Transport, engine.Recorder, engine.Session, engine.Audio, engine.Midi,
                engine.Diagnostics, engine.Preview, engine.Mixer, engine.History, samples }) services.AddSingleton(part.GetType(), part);
            var export = exporter(engine);
            services.AddSingleton(export);
            services.AddSingleton<IEngineDispatch>(ui);
            services.AddSingleton<IArrangementRefresh>(ui);
            services.AddSingleton(audio(engine, samples));
            services.AddSingleton<IMajlisEffects>(_ => new CustomDeviceService(engine.CustomDevices, engine.Tracks, scripting!.Trust));
            using var provider = services.BuildServiceProvider();
            var catalog = ToolCatalog.Build(provider);
            scripting = new ScriptingService(work, () => catalog, engine.Tracks, engine.Transport, engine.Mixer, engine.History, ui, ui);
            scripting.InstallBundled(work);

            JsonElement Run(string tool, object args)
            {
                ct.ThrowIfCancellationRequested();
                var item = scripting.Bundled.First(b => b.Name.StartsWith(tool, StringComparison.Ordinal));
                var r = scripting.Tools.RunAsync(item, JsonSerializer.SerializeToElement(args), null, _ => Task.FromResult(true)).GetAwaiter().GetResult();
                return r.Ok ? JsonDocument.Parse(r.ResultJson ?? "null").RootElement.Clone() : throw new InvalidOperationException(r.Error ?? "It could not finish.");
            }

            if (options.RemoveNoise) Run("Majlis 7", new { voice = track.Id, amountDb = 8 });
            progress?.Report(0.1);
            Run("Majlis 3", new { voice = track.Id, style = options.Style, publishTo = options.PublishTo });

            var reading = default(JsonElement);
            for (int pass = 0; pass < 4; pass++)
            {
                for (double played = 0; played < Enough; played += seconds) Play(engine, seconds, rate, ct);
                reading = Run("Majlis 4", new { publishTo = options.PublishTo });
                progress?.Report(0.1 + 0.2 * (pass + 1));
                if (reading.GetProperty("ready").GetBoolean()) break;
            }

            Directory.CreateDirectory(options.Folder);
            string output = FreeName(options.Folder, Path.GetFileNameWithoutExtension(file) + " - Minbar",
                options.Format switch { ExportFormat.Flac => ".flac", ExportFormat.Mp3 => ".mp3", _ => ".wav" });
            ct.ThrowIfCancellationRequested();
            engine.SetOfflineRender(false);
            export.ExportMaster(new ExportRequest(output, seconds * Bpm / 60, Bpm, rate, WavBitDepth.Pcm24, false, false, Format: options.Format));
            progress?.Report(1);
            return new MajlisBatchResult(output, reading.GetProperty("lufs").GetDouble(), reading.GetProperty("truePeak").GetDouble(), reading.GetProperty("ready").GetBoolean());
        }
        finally
        {
            (scripting as IDisposable)?.Dispose();
            try { Directory.Delete(work, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }   // temp; best-effort
        }
    }

    private static void Play(Nota.Engine.Engine engine, double seconds, int rate, CancellationToken ct)
    {
        var buffer = new float[8192 * 2];
        engine.SetOfflineRender(true, rate);
        engine.Transport.Stop();
        engine.Transport.Seek(0);
        engine.Transport.Play();
        for (long left = (long)(seconds * rate); left > 0; left -= 8192)
        {
            ct.ThrowIfCancellationRequested();
            engine.RenderOffline(buffer, (int)Math.Min(8192, left), rate);
        }
        engine.Transport.Stop();
    }

    private static string FreeName(string folder, string name, string extension)
    {
        string path = Path.Combine(folder, name + extension);
        for (int n = 2; File.Exists(path); n++) path = Path.Combine(folder, $"{name} {n}{extension}");
        return path;
    }

    /// <summary>Runs the operations as the app's window thread does for the open project.</summary>
    private sealed class WorkThread : IEngineDispatch, IArrangementRefresh, IDisposable
    {
        private readonly BlockingCollection<Action> _queue = [];
        private readonly Thread _thread;

        public WorkThread()
        {
            _thread = new Thread(() => { foreach (var work in _queue.GetConsumingEnumerable()) work(); }) { IsBackground = true, Name = "minbar batch" };
            _thread.Start();
        }

        public Task<T> InvokeAsync<T>(Func<T> func)
        {
            if (Thread.CurrentThread == _thread) return Task.FromResult(func());
            var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            _queue.Add(() => { try { done.SetResult(func()); } catch (Exception e) { done.SetException(e); } });
            return done.Task;
        }

        public Task InvokeAsync(Action action) => InvokeAsync(() => { action(); return true; });
        public void Refresh() { }
        public void Dispose() { _queue.CompleteAdding(); _thread.Join(); }
    }
}
