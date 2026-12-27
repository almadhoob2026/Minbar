// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (c) 2026 Minbar contributors. Based on Nota (Nota DAW Team and contributors).
//
// A made-up latmiya (a voice with pauses, and a crowd with a slap every two seconds) through every
// bundled Majlis tool: install, separate the tracks by ear, balance, clean, echo ends, loudness,
// phone check, chapters. Exits with 1 when a check fails.

using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Nota.Application;
using Nota.Application.Samples;
using Nota.Engine;
using Nota.Infrastructure;
using Nota.Mcp;
using Nota.Mcp.Assistant;
using Nota.Scripting;
using Nota.Scripting.Runtime;

int failed = 0;
void Check(bool ok, string what) { Console.WriteLine((ok ? "ok    " : "FAIL  ") + what); if (!ok) failed++; }

string dir = Directory.CreateTempSubdirectory("minbar-checks").FullName;
const int rate = 48000, seconds = 60;
string voicePath = Path.Combine(dir, "take1.wav"), crowdPath = Path.Combine(dir, "take2.wav");
Synthesize(voicePath, crowdPath);
if (args is ["make", { } folder])   // only the two recordings, for the packaged app's own check
{
    Directory.CreateDirectory(folder);
    foreach (string take in new[] { voicePath, crowdPath }) File.Copy(take, Path.Combine(folder, Path.GetFileName(take)), true);
    return 0;
}

using var engine = new Engine();
var services = new ServiceCollection();
foreach (object part in new object[] { engine.Tracks, engine.Transport, engine.Recorder, engine.Session, engine.Audio, engine.Midi, engine.Diagnostics,
    engine.Preview, engine.Mixer, engine.History, new SampleProvenance(engine.Tracks) }) services.AddSingleton(part.GetType(), part);
services.AddSingleton<IAudioExporter>(new AudioExporter(engine));
services.AddSingleton<IEngineDispatch>(new Direct());
services.AddSingleton<IArrangementRefresh>(new Direct());
services.AddSingleton<IMajlisAudio, MajlisAudio>();
var catalog = ToolCatalog.Build(services.BuildServiceProvider());
string scripts = Path.Combine(dir, "scripting");
ScriptingService Start()
{
    var s = new ScriptingService(scripts, () => catalog, engine.Tracks, engine.Transport, engine.Mixer, engine.History, new Direct(), new Direct());
    s.InstallBundled(scripts);
    return s;
}
var service = Start();
catalog.UserTools = service.Tools;
Check(service.Bundled.Count == 8 && service.Bundled.All(b => b.Tool is not null), "eight tools are installed and declared: " + string.Join(", ", service.Bundled.Select(b => b.Name + (b.DeclarationError is { } e ? " (" + e + ")" : ""))));

var crowd = engine.Tracks.AddAudio(); crowd.Name = "Audio 1"; crowd.Clips.AddAudio(crowdPath, 0, 0, 0, 1f);
var voice = engine.Tracks.AddAudio(); voice.Name = "Audio 2"; voice.Clips.AddAudio(voicePath, 0, 0, 0, 1f);
var log = new List<string>();

string? Run(int number, object? args = null)
{
    log.Clear();
    var item = service.Bundled[number - 1];
    JsonElement? a = args is null ? null : JsonSerializer.SerializeToElement(args);
    var r = service.Tools.RunAsync(item, a, l => { if (l.Kind is ConsoleKind.Log or ConsoleKind.Warn) log.Add(l.Text); }, _ => Task.FromResult(true)).GetAwaiter().GetResult();
    Console.WriteLine($"      {item.Name}: {(r.Ok ? r.ResultJson : "error: " + r.Error)}  [{string.Join(" | ", log)}]");
    return r.Ok ? null : r.Error ?? "failed";
}

float[] Play(double length)
{
    engine.Transport.Seek(0);
    engine.Transport.Play();
    var all = new float[(int)(length * rate) * 2];
    for (int at = 0; at < all.Length; at += 1024) engine.RenderOffline(all.AsSpan(at, Math.Min(1024, all.Length - at)), rate);
    engine.Transport.Stop();
    return all;
}

Check(Run(1) is null && log.Any(l => l.Contains("Reciter: Audio 2")) && log.Any(l => l.Contains("slaps: Audio 1")), "Latmiya tells the reciter from the crowd by ear");
Check(voice.Devices.AudioEffectCount == 7 && crowd.Devices.AudioEffectCount == 4 && engine.Tracks.Master.Devices.AudioEffectCount == 1, "the chains are on the two tracks and the master");
int devices = voice.Devices.AudioEffectCount;
Check(Run(1, new { slapsDb = 2 }) is null && voice.Devices.AudioEffectCount == devices, "running it again updates the chains in place");
engine.History.Undo();
Check(voice.Devices.AudioEffectCount == devices, "Undo takes back one run only");
var mix = Play(40);
Check(mix.Any(v => Math.Abs(v) > 0.05f) && mix.All(v => float.IsFinite(v) && Math.Abs(v) <= 0.9f), $"the mix sounds and stays under the ceiling (peak {mix.Max(Math.Abs):0.00})");
Check(Run(2) is null, "Balance slaps");
Check(Run(4, new { publishTo = "Instagram / TikTok" }) is null, "Loudness reads the master");
Play(40);
Check(Run(4) is null && log.Any(l => l.Contains("Ready")), "Loudness is on target the second time");
Check(Run(8) is null && voice.Automation.Count == 4, $"Echo ends drew its lanes ({voice.Automation.Count})");
Check(Run(8) is null && voice.Automation.Count == 4, "and reuses them");
long before = Sample(voice);
Check(Run(7, new { voice = voice.Id, amountDb = 9 }) is null && Sample(voice) != before && voice.Devices.AudioEffectCount == devices, "Remove noise puts a cleaned clip in place");
engine.History.Undo();
Check(Sample(voice) == before, "Undo brings the original recording back");
Check(Run(5) is null && Run(5) is null, "Phone check turns on and off");
Check(Run(3, new { voice = voice.Id, style = "Naai (wide echo)" }) is null && voice.Devices.AudioEffectCount == devices, "Voice style replaces the reciter's settings");
engine.Transport.SetSections([new(0, 40, "النعي"), new(40, 40, "المحاضرة"), new(80, 40, "الدعاء")]);
Check(Run(6) is null && log.SequenceEqual(["00:00 النعي", "00:20 المحاضرة", "00:40 الدعاء"]), "Chapters");

// The same tools for an unmodified Nota (tests/Minbar.Checks/standalone) stay inside a tool's limits too.
foreach (var track in new[] { voice, crowd, engine.Tracks.Master }) while (track.Devices.AudioEffectCount > 0) track.Devices.RemoveAudioEffect(0);
var alone = new ScriptingService(Path.Combine(dir, "standalone"), () => catalog, engine.Tracks, engine.Transport, engine.Mixer, engine.History, new Direct(), new Direct());
foreach (string file in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "standalone"), "*.notatool").Order())
{
    var (item, error) = alone.Import(file);
    error ??= alone.Save(item!, item!.Source) ?? item.DeclarationError;
    if (error is null && item!.Name.StartsWith("Majlis 1", StringComparison.Ordinal))
        error = alone.Tools.RunAsync(item, JsonSerializer.SerializeToElement(new { reciter = voice.Id, crowd = crowd.Id }), null, null).GetAwaiter().GetResult().Error;
    Check(error is null, "for plain Nota: " + Path.GetFileName(file) + (error is null ? "" : " — " + error));
}

// An edited tool is left alone, a deleted one stays deleted.
service.Save(service.Bundled[5], service.Bundled[5].Source + "\n// mine");
service.Delete(service.Bundled[4]);
service = Start();
Check(service.Bundled.Count == 7 && service.Bundled.Any(b => b.Source.EndsWith("// mine", StringComparison.Ordinal)), "a restart keeps the user's edits and deletions");

Console.WriteLine(failed == 0 ? "All checks passed." : failed + " checks failed.");
return failed == 0 ? 0 : 1;

static long Sample(Track track) => track.Clips.TryGetAudioClipInfo(0, out var info) ? info.SampleId : -1;

static void Synthesize(string voicePath, string crowdPath)
{
    var random = new Random(7);
    int n = rate * seconds;
    var voice = new float[n];
    var crowd = new float[n * 2];
    for (int i = 0; i < n; i++)
    {
        double t = (double)i / rate, inVerse = t % 6;
        double env = inVerse < 4.5 ? Math.Min(1, Math.Min(inVerse, 4.5 - inVerse) * 8) * (0.75 + 0.25 * Math.Sin(t * 9)) : 0;
        double s = 0;
        for (int h = 1; h < 14; h++) s += Math.Sin(2 * Math.PI * 165 * h * t) / h;
        voice[i] = (float)(0.09 * env * s + 0.0006 * (random.NextDouble() - 0.5));
        double since = t % 2 - 0.5, hit = since >= 0 ? Math.Exp(-since / 0.03) : 0;
        for (int c = 0; c < 2; c++) crowd[2 * i + c] = (float)(0.75 * hit * (random.NextDouble() * 2 - 1) + 0.12 * voice[i] + 0.002 * (random.NextDouble() - 0.5));
    }
    using (var w = new WavWriter(voicePath, rate, 1, WavBitDepth.Pcm24)) w.WriteFrames(voice, n);
    using (var w = new WavWriter(crowdPath, rate, 2, WavBitDepth.Pcm24)) w.WriteFrames(crowd, n);
}

// The app runs operations on its UI thread, not on the script's: what they allocate there does not
// count against a tool's memory limit. The same here.
internal sealed class Direct : IEngineDispatch, IArrangementRefresh
{
    private static readonly System.Collections.Concurrent.BlockingCollection<Action> Queue = [];
    private static readonly Thread Ui = Start();

    private static Thread Start()
    {
        var thread = new Thread(() => { foreach (var work in Queue.GetConsumingEnumerable()) work(); }) { IsBackground = true, Name = "ui" };
        thread.Start();
        return thread;
    }

    public Task<T> InvokeAsync<T>(Func<T> func)
    {
        if (Thread.CurrentThread == Ui) return Task.FromResult(func());
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        Queue.Add(() => { try { done.SetResult(func()); } catch (Exception e) { done.SetException(e); } });
        return done.Task;
    }

    public Task InvokeAsync(Action action) => InvokeAsync(() => { action(); return true; });
    public void Refresh() { }
}
