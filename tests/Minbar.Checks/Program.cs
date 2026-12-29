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
using Nota.Scripting.Devices;
using Nota.Scripting.Dsp;
using Nota.Scripting.Majlis;
using Nota.Scripting.Runtime;

int failed = 0;
void Check(bool ok, string what) { Console.WriteLine((ok ? "ok    " : "FAIL  ") + what); if (!ok) failed++; }

if (args is ["effects", { } libraryFile])   // no engine: do the EffeTune effects build? library.json is the engine's own list of functions
{
    var library = DspIntrinsics.FromJson(File.ReadAllText(libraryFile));
    foreach (string name in typeof(ScriptingService).Assembly.GetManifestResourceNames().Where(n => n.EndsWith(".notadevice", StringComparison.Ordinal)))
    {
        using var reader = new StreamReader(typeof(ScriptingService).Assembly.GetManifestResourceStream(name)!);
        var (device, error) = Nota.Scripting.Library.DeviceLibrary.Read(reader.ReadToEnd());
        var built = device is null ? null : DspCompiler.Compile(device.Source, library);
        Check(built?.Ok == true, $"{name}: {error}{string.Join("; ", built?.Errors.Take(5) ?? [])}");
        if (built?.Ok == true) Console.WriteLine($"BYTES {device!.Name}|{Convert.ToBase64String(built.Bytes)}|{string.Join(",", built.Program!.Params.Select(q => $"{q.Slot}:{q.Name}"))}");
    }
    return failed == 0 ? 0 : 1;
}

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
CustomDeviceService? custom = null;
services.AddSingleton<IMajlisEffects>(_ => custom!);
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
custom = new CustomDeviceService(engine.CustomDevices, engine.Tracks, service.Trust, Path.Combine(scripts, "devices"));
custom.InstallBundledEffects();
Check(service.Bundled.Count == 10 && service.Bundled.All(b => b.Tool is not null), "ten tools are installed and declared: " + string.Join(", ", service.Bundled.Select(b => b.Name + (b.DeclarationError is { } e ? " (" + e + ")" : ""))));

var crowd = engine.Tracks.AddAudio(); crowd.Name = "Audio 1"; crowd.Clips.AddAudio(crowdPath, 0, 0, 0, 1f);
var voice = engine.Tracks.AddAudio(); voice.Name = "Audio 2"; voice.Clips.AddAudio(voicePath, 0, 0, 0, 1f);
var log = new List<string>();

string? Run(int number, object? args = null)
{
    log.Clear();
    var item = service.Bundled[number];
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

// The EffeTune effects: every preset runs, sounds, and dies away; one device per effect; the style still updates in place.
int chain = voice.Devices.AudioEffectCount;
Check(custom.Saved().Count == 4 && custom.Saved().All(d => custom.Loads(d.Id)), "the four effects are in the browser's saved devices: " + string.Join(", ", custom.Saved().Select(d => d.Name)));
foreach (var effect in custom.Effects)
    foreach (string preset in effect.Presets)
        Check(Run(9, new { voice = voice.Id, effect = effect.Name + ": " + preset }) is null, effect.Name + ": " + preset);
Check(voice.Devices.AudioEffectCount == chain + 4, $"one device per effect ({chain} -> {voice.Devices.AudioEffectCount})");
Check(Run(3, new { voice = voice.Id, style = "Narration (teaching)" }) is null && voice.Devices.AudioEffectCount == chain + 4, "Voice style updates its chain around them");
var bench = engine.Tracks.AddAudio();
string click = Path.Combine(dir, "click.wav");
using (var w = new WavWriter(click, rate, 2, WavBitDepth.Float32)) { var c = new float[rate * 2]; c[2000] = c[2001] = 0.8f; w.WriteFrames(c, rate); }
bench.Clips.AddAudio(click, 0, 0, 0, 1f);
voice.SetMute(true); crowd.SetMute(true);
engine.Tracks.Master.Devices.SetAudioEffectBypassed(0, true);
foreach (var effect in custom.Effects)
    foreach (string preset in effect.Presets)
    {
        int at = custom.Add(bench.Id, effect.Name, preset, 1);
        var ring = Play(12);
        double Level(double from, double to) => 10 * Math.Log10(ring[(int)(from * rate * 2)..(int)(to * rate * 2)].Average(v => v * (double)v) + 1e-30);
        var fault = engine.CustomDevices.GetFault(bench.Id, at);
        double early = Level(0.1, 1.5), late = Level(10, 12);
        Check(fault.State.ToString() is "None" or "Ok" or "Running" && early > -110 && late < early - 15 && ring.All(float.IsFinite), $"  {effect.Name}, {preset}: rings {early:0} dB, then {late:0} dB ({fault.State})");
        bench.Devices.RemoveAudioEffect(at);
    }
bench.SetMute(true);
voice.SetMute(false); crowd.SetMute(false);
engine.Tracks.Master.Devices.SetAudioEffectBypassed(0, false);

// A/B: the levels match, and everything comes back as it was.
var compare = new MajlisCompare(engine);
var pair = compare.Measure(0, 20, false, false);
double Loud() => Nota.Application.Majlis.MajlisDsp.Loudness(Play(20), 2, rate);
compare.Listen(true); double a = Loud();
compare.Listen(false); double b = Loud();
compare.End(); double after = Loud();
Check(Math.Abs(a - b) < 0.5 && pair.OriginalLufs != pair.ProcessedLufs, $"A/B plays both at one loudness: original {pair.OriginalLufs:0.0} and finished {pair.ProcessedLufs:0.0} LUFS are heard at {a:0.0} and {b:0.0}");
Check(Math.Abs(after - pair.ProcessedLufs) < 0.3, $"and leaves the mix as it was ({after:0.0})");

// Several files.
var batch = new MajlisBatch((e, samples) => new MajlisAudio(e.Tracks, e.Audio, e.History, samples), e => new AudioExporter(e));
string results = Path.Combine(dir, "results");
byte[] untouched = System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(voicePath));
foreach (var (style, target, format, noise) in new[] { ("Narration (teaching)", "Podcast", ExportFormat.Flac, true), ("Khatib (lecture)", "YouTube / Spotify", ExportFormat.Wav, false), ("Naai (wide echo)", "Instagram / TikTok", ExportFormat.Mp3, false) })
{
    var timer = System.Diagnostics.Stopwatch.StartNew();
    string what = $"{style}, {target}, {format}";
    try
    {
        var made = batch.Process(voicePath, new MajlisBatchOptions(style, target, noise, format, results));
        // Read the finished file back and measure it on its own.
        var check = engine.Tracks.AddAudio();
        int clip = check.Clips.AddAudio(made.Output, 0, 0, 0, 1f);
        check.Clips.TryGetAudioClipInfo(clip, out var info);
        engine.Audio.TryGetSampleInfo(info.SampleId, out var sample);
        var sound = engine.Audio.ReadSample(info.SampleId);
        double lufs = Nota.Application.Majlis.MajlisDsp.Loudness(sound, sample.Channels, sample.SampleRate), goal = target == "Podcast" ? -16 : -14;
        Check(made.OnTarget && Math.Abs(lufs - goal) < 1.3 && sound.Max(Math.Abs) <= 0.95, $"batch: {Path.GetFileName(made.Output)} ({what}): the file is {lufs:0.0} LUFS, peak {20 * Math.Log10(sound.Max(Math.Abs)):0.0} dB, {timer.Elapsed.TotalSeconds:0.0} s for a minute");
        engine.Tracks.Remove(check);
    }
    catch (Exception e) { Check(false, $"batch: {what}: {e.Message}"); }
}
Check(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(voicePath)).SequenceEqual(untouched), "the recording itself is unchanged");
string? refused = null;
try { File.WriteAllText(Path.Combine(dir, "text.wav"), "not audio"); batch.Process(Path.Combine(dir, "text.wav"), new MajlisBatchOptions("Khatib (lecture)", "Podcast", false, ExportFormat.Wav, results)); }
catch (Exception e) { refused = e.Message; }
Check(refused?.Contains("could not be read", StringComparison.Ordinal) == true, "a file that is not audio is refused: " + refused);

// Lining up: a reciter and a crowd whose microphones hear each other, dropped at different places.
engine.Transport.SetBpm(120);
string near = Path.Combine(dir, "near.wav"), far = Path.Combine(dir, "far.wav"), other = Path.Combine(dir, "other.wav");
Pair(3, near, far, 90, 3.7);
Pair(4, other, Path.Combine(dir, "unused.wav"), 90, 0);
foreach (var t in new[] { voice, crowd, bench }) while (t.Clips.TryGetAudioClipInfo(0, out _)) t.Clips.Remove(0);
double StartOf(Track t) => t.Clips.TryGetAudioClipInfo(0, out var c) ? c.StartBeat / 2 : double.NaN;   // seconds at 120
double Apart() => StartOf(crowd) - StartOf(voice);   // 3.7 when together: that much is missing from the crowd's start
voice.Clips.AddAudio(near, 0, 0, 0, 1f);
crowd.Clips.AddAudio(far, 16, 0, 0, 1f);
Check(Run(0) is null && Math.Abs(Apart() - 3.7) < 0.004 && StartOf(crowd) == 8, $"Line up: the crowd belongs 3.7 s after the reciter and is now at {Apart():0.0000}");
Check(Run(0) is null && Math.Abs(Apart() - 3.7) < 0.004, "run again, nothing moves");
engine.History.Undo();
Check(Math.Abs(StartOf(crowd) - 8) < 1e-6 || Math.Abs(Apart() - 3.7) < 0.004, $"Undo ({StartOf(crowd):0.000} s)");
crowd.Clips.Move(0, 0); voice.Clips.Move(0, 40);
Check(Run(1, new { reciter = voice.Id, crowd = crowd.Id }) is null && Math.Abs(Apart() - 3.7) < 0.004, $"Latmiya lines them up by itself ({Apart():0.0000})");
crowd.Clips.Move(0, 0); voice.Clips.Move(0, 0);
Check(Run(0, new { reference = crowd.Id }) is null && Math.Abs(Apart() - 3.7) < 0.004 && StartOf(voice) >= 0, $"when there is no room before the start, the reference moves later ({StartOf(voice):0.000} and {StartOf(crowd):0.000} s)");
voice.Clips.AutoWarp(0, 150); crowd.Clips.Move(0, 30);
Check(voice.Clips.TryGetAudioClipInfo(0, out var stretched) && stretched.WarpEnabled && Run(0) is null
    && voice.Clips.TryGetAudioClipInfo(0, out stretched) && !stretched.WarpEnabled && Math.Abs(Apart() - 3.7) < 0.004, $"a stretched recording gets its own speed back and is lined up ({Apart():0.0000})");
crowd.Clips.Remove(0); crowd.Clips.AddAudio(other, 10, 0, 0, 1f); voice.Clips.Move(0, 0);
Check(Run(0) is null && StartOf(crowd) == 5 && StartOf(voice) == 0, "recordings of two different majalis are left where they are");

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
service.Save(service.Bundled[6], service.Bundled[6].Source + "\n// mine");
service.Delete(service.Bundled[5]);
service = Start();
Check(service.Bundled.Count == 9 && service.Bundled.Any(b => b.Source.EndsWith("// mine", StringComparison.Ordinal)), "a restart keeps the user's edits and deletions");

Console.WriteLine(failed == 0 ? "All checks passed." : failed + " checks failed.");
return failed == 0 ? 0 : 1;

static long Sample(Track track) => track.Clips.TryGetAudioClipInfo(0, out var info) ? info.SampleId : -1;

// Words and slaps at irregular moments; each microphone hears the other side faintly, and the far one starts later.
static void Pair(int seed, string nearPath, string farPath, int length, double late)
{
    var random = new Random(seed);
    int n = rate * length, skip = (int)(late * rate);
    var words = new float[n];
    var slaps = new float[n];
    for (double t = 0.4; t < length - 1; t += 0.25 + random.NextDouble() * 0.7)
    {
        double hz = 110 + random.NextDouble() * 180, hold = 0.12 + random.NextDouble() * 0.3;
        for (int i = 0; i < (int)(hold * rate); i++)
        {
            double s = (double)i / rate, v = 0;
            for (int h = 1; h < 16; h++) v += Math.Sin(2 * Math.PI * hz * h * s) / h;
            words[(int)(t * rate) + i] += (float)(0.12 * Math.Min(1, Math.Min(s, hold - s) * 60) * v);
        }
    }
    for (double t = 0.9; t < length - 1; t += 1.7 + random.NextDouble() * 0.5)
        for (int i = 0; i < rate / 5; i++) slaps[(int)(t * rate) + i] += (float)(0.6 * Math.Exp(-i / (0.03 * rate)) * (random.NextDouble() * 2 - 1));
    var near = new float[n];
    var far = new float[n - skip];
    for (int i = 0; i < n; i++) near[i] = (float)(words[i] + 0.05 * slaps[i] + 0.001 * (random.NextDouble() - 0.5));
    for (int i = 0; i < far.Length; i++) far[i] = (float)(slaps[i + skip] + 0.1 * words[i + skip] + 0.002 * (random.NextDouble() - 0.5));
    using (var w = new WavWriter(nearPath, rate, 1, WavBitDepth.Pcm24)) w.WriteFrames(near, near.Length);
    using (var w = new WavWriter(farPath, rate, 1, WavBitDepth.Pcm24)) w.WriteFrames(far, far.Length);
}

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
