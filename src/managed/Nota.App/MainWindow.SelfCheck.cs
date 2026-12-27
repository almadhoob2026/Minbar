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
            Check(headers is { Count: 8 }, "the Majlis menu: " + string.Join(", ", headers ?? []));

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
            int number = 0;
            foreach (var item in scripting.Bundled.ToList())
            {
                number++;
                if (item.Tool is { Params.Count: > 0 } tool)
                    await PictureAsync(new MajlisToolWindow(item.Name, item.Description, tool, tracks), Path.Combine(dir, $"{number}-form.png"));
                var lines = new List<string>();
                var result = await scripting.Tools.RunAsync(item, null,
                    line => { if (line.Kind is ConsoleKind.Log or ConsoleKind.Warn) lock (lines) lines.Add(line.Text); },
                    _ => Task.FromResult(true));
                string text;
                lock (lines) text = string.Join(" | ", lines);
                Check(result.Ok, $"{item.Name}: {(result.Ok ? text : result.Error)}");
                if (number is 1 or 8) await PictureAsync(new MajlisResultWindow(item.Name, result.Ok ? text.Replace(" | ", "\n") : result.Error ?? ""), Path.Combine(dir, $"{number}-result.png"));
            }
            await Task.Delay(1000);
            Picture(this, Path.Combine(dir, "main.png"));
        }
        catch (Exception e) { Check(false, e.ToString()); }
        report.Add(failed == 0 ? "All checks passed." : failed + " checks failed.");
        await File.WriteAllLinesAsync(Path.Combine(dir, "result.txt"), report);
        Environment.Exit(failed == 0 ? 0 : 1);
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
