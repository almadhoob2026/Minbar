// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (c) 2026 Minbar contributors. Based on Nota (Nota DAW Team and contributors).
//
// The packaged app checking itself, for the build (.github/workflows/minbar.yml): with
// MINBAR_SELF_CHECK=<folder> holding take1.wav and take2.wav, it builds every operation from the
// services the app really registers, runs each Majlis tool, pictures the windows, writes
// result.txt there and quits. tests/Minbar.Checks wires its own services, so it cannot see one
// missing here.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media.Imaging;
using Microsoft.Extensions.DependencyInjection;
using Nota.Scripting;
using Nota.Scripting.Runtime;

namespace Nota.App;

public partial class MainWindow
{
    private void InitSelfCheck()
    {
        if (Environment.GetEnvironmentVariable("MINBAR_SELF_CHECK") is { Length: > 0 } dir)
            Opened += async (_, _) => await SelfCheckAsync(dir);
    }

    private async Task SelfCheckAsync(string dir)
    {
        var report = new List<string>();
        int failed = 0;
        void Check(bool ok, string what) { report.Add((ok ? "ok    " : "FAIL  ") + what); if (!ok) failed++; }
        var desktop = (IClassicDesktopStyleApplicationLifetime)Avalonia.Application.Current!.ApplicationLifetime!;
        try
        {
            await Task.Delay(4000);
            foreach (var other in desktop.Windows.Where(w => w != this).ToList()) other.Close();   // the welcome window
            await Task.Delay(500);

            var services = App.Services.GetRequiredService<McpService>().BuildToolServices();
            var missing = new List<string>();
            foreach (var type in typeof(Nota.Mcp.Tools.MajlisTools).Assembly.GetTypes()
                         .Where(t => t is { IsClass: true, IsAbstract: false } && t.IsDefined(typeof(ModelContextProtocol.Server.McpServerToolTypeAttribute), false)))
                try { ActivatorUtilities.CreateInstance(services, type); }
                catch (Exception e) { missing.Add(type.Name + ": " + e.Message); }
            Check(missing.Count == 0, "every operation finds its services" + string.Concat(missing.Select(m => "\n      " + m)));

            var headers = NativeMenu.GetMenu(this)?.Items.OfType<NativeMenuItem>().FirstOrDefault(i => i.Header == "Majlis")?.Menu?.Items.OfType<NativeMenuItem>().Select(i => i.Header).ToList();
            Check(headers is { Count: >= 12 }, "the Majlis menu: " + string.Join(", ", headers ?? []));

            var tracks = new List<(int Id, string Name)>();
            foreach (var (file, name) in new[] { ("take2.wav", "Audio 1"), ("take1.wav", "Audio 2") })
            {
                var track = Engine.Tracks.AddAudio();
                track.Name = name;
                track.Clips.AddAudio(Path.Combine(dir, file), 0, 0, 0, 1f);
                tracks.Add((track.Id, name));
            }
            App.Services.GetRequiredService<ArrangementRefresh>().Refresh();

            var scripting = App.Services.GetRequiredService<ScriptingService>();
            int number = -1;
            foreach (var item in scripting.Bundled.ToList())
            {
                number++;
                if (item.Tool is { Params.Count: > 0 } tool)
                    await PictureAsync(new MajlisToolWindow(item.Name, item.Description, tool, tracks), Path.Combine(dir, $"{number}-form.png"));
                var lines = new List<string>();
                if (number is 2 or 4) await PlayAsync();
                if (number is 6) Engine.Transport.SetSections([new(0, 40, "One"), new(40, 40, "Two")]);
                object? args = number switch
                {
                    3 => new { voice = tracks[1].Id, style = "Naai (wide echo)" },
                    7 => new { voice = tracks[1].Id, amountDb = 9 },
                    9 => new { voice = tracks[1].Id },
                    _ => null,
                };
                var result = await scripting.Tools.RunAsync(item, args is null ? null : System.Text.Json.JsonSerializer.SerializeToElement(args),
                    line => { if (line.Kind is ConsoleKind.Log or ConsoleKind.Warn) lock (lines) lines.Add(line.Text); },
                    _ => Task.FromResult(true));
                string text;
                lock (lines) text = string.Join(" | ", lines);
                // A build machine may have no sound output: nothing plays there, and these two say so.
                bool silent = number is 2 or 4 && !_selfCheckPlayed && result.Error?.StartsWith("Play at least", StringComparison.Ordinal) == true;
                Check(result.Ok || silent, $"{item.Name}: {(result.Ok ? text : result.Error)}{(silent ? " (no sound output here)" : "")}");
                if (number is 0 or 1 or 8) await PictureAsync(new MajlisResultWindow(item.Name, result.Ok ? text.Replace(" | ", "\n") : result.Error ?? ""), Path.Combine(dir, $"{number}-result.png"));
            }
            // A recording dropped on the timeline keeps its own speed, whatever tempo is heard in it.
            var dropped = Engine.Tracks.AddAudio();
            await ImportAudioInBackgroundAsync(Path.Combine(dir, "take1.wav"), dropped.Id, 0);
            Check(dropped.Clips.TryGetAudioClipInfo(0, out var fresh) && !fresh.WarpEnabled, $"a dropped recording is not stretched (Warp {fresh.WarpEnabled})");
            Engine.Tracks.Remove(dropped);

            var saved = App.Services.GetRequiredService<Nota.Application.ISavedDevices>().Saved();
            Check(saved.Count >= 4 && saved.All(d => App.Services.GetRequiredService<Nota.Application.ISavedDevices>().Loads(d.Id)), "the browser lists: " + string.Join(", ", saved.Select(d => d.Name)));

            // A/B: measure, listen to both, and everything back as it was.
            var compare = App.Services.GetRequiredService<Nota.Application.IMajlisCompare>();
            var voice = Engine.Tracks.FindById(tracks[1].Id)!;
            string Switches() => string.Join("", Enumerable.Range(0, voice.Devices.AudioEffectCount).Select(i => voice.Devices.IsAudioEffectBypassed(i) ? "0" : "1")) + $" {Engine.Mixer.MasterVolume:0.000}";
            string before = Switches();
            var both = await Task.Run(() => compare.Measure(0, 20, false, false));
            var ab = new MajlisCompareWindow(both, compare.Listen, Engine.Transport, 0);
            await PictureAsync(ab, Path.Combine(dir, "compare.png"));
            compare.Listen(true);
            string original = Switches();
            compare.End();
            Engine.Transport.Stop();
            Check(original != before && Switches() == before, $"A/B: original {both.OriginalLufs:0.0}, finished {both.ProcessedLufs:0.0} LUFS; {before} -> {original} -> {Switches()}");

            var files = new MajlisBatchWindow(VoiceStyleChoices("style"), VoiceStyleChoices("publishTo"));
            files.AddFiles([Path.Combine(dir, "take1.wav")]);
            await PictureAsync(files, Path.Combine(dir, "batch.png"));
            var made = await Task.Run(() => NewMajlisBatch().Process(Path.Combine(dir, "take1.wav"),
                new Nota.Scripting.Majlis.MajlisBatchOptions("Narration (teaching)", "Podcast", true, Nota.Application.ExportFormat.Flac, Path.Combine(dir, "out"))));
            Check(made.OnTarget && new FileInfo(made.Output).Length > 100000, $"batch: {Path.GetFileName(made.Output)}, {made.Lufs:0.0} LUFS, true peak {made.TruePeak:0.0} dB");
            var plate = Engine.Tracks.AddAudio();
            plate.Name = "Plate";
            App.Services.GetRequiredService<Nota.Scripting.Devices.CustomDeviceService>().Add(plate.Id, "Dattorro Plate Reverb", "Vocal Plate", 1);
            App.Services.GetRequiredService<ArrangementRefresh>().Refresh();
            ShowDevices(plate.Id);
            await Task.Delay(1000);
            Picture(this, Path.Combine(dir, "main.png"));
        }
        catch (Exception e) { Check(false, e.ToString()); }
        report.Add(failed == 0 ? "All checks passed." : failed + " checks failed.");
        await File.WriteAllLinesAsync(Path.Combine(dir, "result.txt"), report);
        Environment.Exit(failed == 0 ? 0 : 1);
    }

    private bool _selfCheckPlayed;

    private async Task PlayAsync()
    {
        double from = 0;
        Engine.Transport.Seek(0);
        Engine.Transport.Play();
        await Task.Delay(33000);
        _selfCheckPlayed = Engine.Transport.PositionBeats > from;
        Engine.Transport.Stop();
    }

    private async Task PictureAsync(Window window, string path)
    {
        window.Show(this);
        await Task.Delay(700);
        Picture(window, path);
        window.Close();
    }

    private static void Picture(Window window, string path)
    {
        using var bitmap = new RenderTargetBitmap(new PixelSize(Math.Max(1, (int)window.Bounds.Width), Math.Max(1, (int)window.Bounds.Height)), new Vector(96, 96));
        bitmap.Render(window);
        bitmap.Save(path);
    }
}
