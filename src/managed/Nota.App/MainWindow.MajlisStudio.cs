// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (c) 2026 Minbar contributors. Based on Nota (Nota DAW Team and contributors).
//
// The two Majlis commands that are not tools: Compare with the original (A/B at the same loudness)
// and Process several files.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using Nota.Application;
using Nota.Infrastructure;
using Nota.Presentation;
using Nota.Scripting;
using Nota.Scripting.Majlis;

namespace Nota.App;

public partial class MainWindow
{
    private void AddMajlisCommands(NativeMenu menu)
    {
        void Add(string header, Func<Task> open)
        {
            var item = new NativeMenuItem { Header = header };
            item.Click += (_, _) => Dispatcher.UIThread.Post(async () =>
            {
                if (_majlisRunning) return;
                _majlisRunning = true;
                try { await open(); }
                catch (Exception e) { if (_vm is not null) _vm.StatusText = e.Message; }
                finally { _majlisRunning = false; }
            });
            menu.Items.Add(item);
        }
        menu.Items.Add(new NativeMenuItemSeparator());
        Add("Compare with the original (A/B)…", CompareAsync);
        Add("Process several files…", ProcessFilesAsync);
    }

    private async Task CompareAsync()
    {
        if (_vm is null) return;
        double end = ProjectEndBeats(), beats = Engine.Transport.Bpm / 60;
        if (end <= 0) { _vm.StatusText = "There is nothing to compare: add a recording first."; return; }
        // Half a minute from the playhead, or the last half minute when it stands too late.
        double start = Engine.Transport.PositionBeats;
        if (start > end - 10 * beats) start = Math.Max(0, end - 30 * beats);
        double seconds = Math.Clamp((end - start) / beats, 1, 30);

        var compare = App.Services.GetRequiredService<IMajlisCompare>();
        MajlisComparison? measured = null;
        if (await _vm.TryBeginRenderAsync() is not { } render) return;
        using (render)
        {
            bool loop = _vm.Transport.LoopOn, click = _vm.Transport.MetronomeOn;
            await RunBlockingAsync("Compare with the original", "Measuring both versions…",
                async _ => measured = await Task.Run(() => compare.Measure(start, seconds, loop, click)));
        }
        if (measured is null) return;
        try { await new MajlisCompareWindow(measured, compare.Listen, Engine.Transport, start).ShowDialog(this); }
        finally
        {
            Engine.Transport.Stop();
            compare.End();
            App.Services.GetRequiredService<ArrangementRefresh>().Refresh();
        }
    }

    private MajlisBatch NewMajlisBatch() => new(
        (engine, samples) => new MajlisAudio(engine.Tracks, engine.Audio, engine.History, samples), engine => new AudioExporter(engine));

    /// <summary>The choices of a parameter of the Voice style tool, as it declares them.</summary>
    private static IReadOnlyList<string> VoiceStyleChoices(string parameter) =>
        App.Services.GetRequiredService<ScriptingService>().Bundled.FirstOrDefault(b => b.Name.StartsWith("Majlis 3", StringComparison.Ordinal))
            ?.Tool?.Params.FirstOrDefault(p => p.Name == parameter)?.Options ?? [];

    private async Task ProcessFilesAsync()
    {
        if (_vm is null) return;
        var window = new MajlisBatchWindow(VoiceStyleChoices("style"), VoiceStyleChoices("publishTo"));
        if (await window.ShowDialog<MajlisBatchOptions?>(this) is not { } options) return;
        var files = window.Files.ToList();
        var lines = new List<string>();
        var batch = NewMajlisBatch();
        bool finished = await RunBlockingAsync("Process several files", "Starting…", async (progress, ct) =>
        {
            for (int i = 0; i < files.Count; i++)
            {
                string name = Path.GetFileName(files[i]);
                int at = i;
                var part = new Progress<double>(f => progress.Report(ProgressReport.At((at + f) / files.Count, $"{name} ({at + 1} of {files.Count})")));
                progress.Report(ProgressReport.At((double)i / files.Count, $"{name} ({i + 1} of {files.Count})"));
                try
                {
                    var r = await Task.Run(() => batch.Process(files[at], options, part, ct), ct);
                    lines.Add($"{Path.GetFileName(r.Output)}: {r.Lufs:0.0} LUFS, true peak {r.TruePeak:0.0} dB{(r.OnTarget ? "" : " (not quite on target: listen to it)")}");
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception e) { lines.Add($"⚠ {name}: {e.Message}"); }
            }
        });
        if (!finished) lines.Add("Stopped. The files above are complete.");
        lines.Add("Folder: " + options.Folder);
        await new MajlisResultWindow("Process several files", string.Join("\n", lines)).ShowDialog(this);
    }
}

/// <summary>Switches between the original and the finished mix while it plays. A and B on the keyboard, Space plays and stops.</summary>
internal sealed class MajlisCompareWindow : NotaWindow
{
    private readonly Action<bool> _listen;
    private readonly Nota.Engine.Transport _transport;
    private readonly double _start;
    private readonly Button _a = new() { Content = "A   Original", MinWidth = 150, HorizontalContentAlignment = HorizontalAlignment.Center };
    private readonly Button _b = new() { Content = "B   Finished", MinWidth = 150, HorizontalContentAlignment = HorizontalAlignment.Center };
    private readonly Button _play = new() { Content = "Stop", MinWidth = 70, Classes = { "ghost" }, HorizontalContentAlignment = HorizontalAlignment.Center };

    public MajlisCompareWindow(MajlisComparison measured, Action<bool> listen, Nota.Engine.Transport transport, double start)
    {
        (_listen, _transport, _start) = (listen, transport, start);
        Title = "Compare with the original";
        Width = 380;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = NotaPalette.Panel;
        _a.Click += (_, _) => Choose(true);
        _b.Click += (_, _) => Choose(false);
        _play.Click += (_, _) => TogglePlay();
        var done = new Button { Content = "Done", Classes = { "ghost" } };
        done.Click += (_, _) => Close();
        bool heard = measured is { OriginalLufs: > -69, ProcessedLufs: > -69 };
        SetBody(new StackPanel
        {
            Margin = new Thickness(20), Spacing = 14,
            Children =
            {
                new TextBlock
                {
                    TextWrapping = TextWrapping.Wrap, Foreground = NotaPalette.TextSecondary,
                    Text = heard
                        ? $"Original {measured.OriginalLufs:0.0} LUFS, finished {measured.ProcessedLufs:0.0} LUFS. The louder one is turned down here, so you compare the sound and not the level."
                        : "This passage is silent. Close this, move the playhead to a part with voice and try again.",
                },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center, Children = { _a, _b } },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { _play, done } },
            },
        });
        AddHandler(KeyDownEvent, OnKey, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        Opened += (_, _) => { Choose(false); _transport.Seek(_start); _transport.Play(); };
    }

    private void Choose(bool original)
    {
        _listen(original);
        foreach (var (button, on) in new[] { (_a, original), (_b, !original) })
        {
            button.BorderThickness = new Thickness(2);
            button.BorderBrush = on ? NotaPalette.Accent : Brushes.Transparent;
            button.Foreground = on ? NotaPalette.Accent : NotaPalette.TextSecondary;
        }
    }

    private void TogglePlay()
    {
        if (_transport.IsPlaying) _transport.Stop();
        else { _transport.Seek(_start); _transport.Play(); }
        _play.Content = _transport.IsPlaying ? "Stop" : "Play";
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        switch (e.PhysicalKey)   // the same keys on an Arabic layout
        {
            case PhysicalKey.A: Choose(true); break;
            case PhysicalKey.B: Choose(false); break;
            case PhysicalKey.Space: TogglePlay(); break;
            case PhysicalKey.Escape: Close(); break;
            default: return;
        }
        e.Handled = true;
    }
}

/// <summary>The files, the voice style and where the results go. Returns the options, or null when cancelled.</summary>
internal sealed class MajlisBatchWindow : NotaWindow
{
    private static readonly string[] Formats = ["WAV 24-bit", "FLAC 24-bit", "MP3 320 kbps"];
    private readonly StackPanel _list = new() { Spacing = 4 };
    private readonly TextBlock _folder = new() { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Foreground = NotaPalette.TextSecondary };
    private readonly Button _run = new() { Content = "Process", Classes = { "primary" }, IsEnabled = false };
    private string? _path;

    public List<string> Files { get; } = [];

    public MajlisBatchWindow(IReadOnlyList<string> styles, IReadOnlyList<string> targets)
    {
        Title = "Process several files";
        Width = 520;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = NotaPalette.Panel;
        var style = new ComboBox { ItemsSource = styles, SelectedIndex = 0, MinWidth = 220 };
        var target = new ComboBox { ItemsSource = targets, SelectedIndex = 0, MinWidth = 220 };
        var format = new ComboBox { ItemsSource = Formats, SelectedIndex = 0, MinWidth = 220 };
        var noise = new CheckBox { Content = "Remove steady noise first (up to 8 dB)" };
        var add = new Button { Content = "Add files…" };
        var clear = new Button { Content = "Clear", Classes = { "ghost" } };
        var choose = new Button { Content = "Choose folder…" };
        var cancel = new Button { Content = "Cancel", Classes = { "ghost" }, IsCancel = true };
        add.Click += async (_, _) =>
        {
            var picked = await this.PickFilesAsync(new FilePickerOpenOptions
            {
                Title = "Recordings to process", AllowMultiple = true,
                FileTypeFilter = [new FilePickerFileType("Audio") { Patterns = ["*.wav", "*.flac", "*.mp3"] }],
            });
            AddFiles(picked.Select(f => f.TryGetLocalPath()).OfType<string>());
        };
        clear.Click += (_, _) => { Files.Clear(); Fill(); };
        choose.Click += async (_, _) =>
        {
            var picked = await this.PickFoldersAsync(new FolderPickerOpenOptions { Title = "Where the results go", AllowMultiple = false });
            if (picked.Count > 0 && picked[0].TryGetLocalPath() is { } path) { _path = path; Fill(); }
        };
        cancel.Click += (_, _) => Close(null);
        _run.Click += (_, _) => Close(new MajlisBatchOptions(styles[style.SelectedIndex], targets[target.SelectedIndex], noise.IsChecked == true,
            format.SelectedIndex switch { 1 => ExportFormat.Flac, 2 => ExportFormat.Mp3, _ => ExportFormat.Wav }, _path!));
        static Control Row(string label, Control control) => new DockPanel
        {
            Children = { new TextBlock { Text = label, Width = 100, VerticalAlignment = VerticalAlignment.Center, Foreground = NotaPalette.TextSecondary, [DockPanel.DockProperty] = Dock.Left }, control },
        };
        foreach (var c in new Control[] { style, target, format }) c.HorizontalAlignment = HorizontalAlignment.Left;
        SetBody(new StackPanel
        {
            Margin = new Thickness(20), Spacing = 12,
            Children =
            {
                new TextBlock
                {
                    Text = "For single voice recordings. Each file gets the voice style and the loudness you choose, and is saved as a new file. The originals and the open project are not changed.",
                    TextWrapping = TextWrapping.Wrap, Foreground = NotaPalette.TextSecondary,
                },
                new Border
                {
                    BorderBrush = NotaPalette.GraphBorder, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(10),
                    Child = new ScrollViewer { MinHeight = 80, MaxHeight = 180, Content = _list },
                },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { add, clear } },
                Row("Voice style", style), Row("Publish to", target), Row("Format", format), Row("", noise),
                Row("Save in", new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { choose, _folder } }),
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel, _run } },
            },
        });
        _folder.MaxWidth = 240;
        Fill();
    }

    public void AddFiles(IEnumerable<string> files)
    {
        foreach (string file in files)
        {
            if (Files.Contains(file)) continue;
            Files.Add(file);
            _path ??= Path.Combine(Path.GetDirectoryName(file)!, "Minbar");
        }
        Fill();
    }

    private void Fill()
    {
        _list.Children.Clear();
        foreach (string file in Files) _list.Children.Add(new TextBlock { Text = Path.GetFileName(file), TextTrimming = TextTrimming.CharacterEllipsis, Foreground = NotaPalette.TextPrimary });
        if (Files.Count == 0) _list.Children.Add(new TextBlock { Text = "No files yet. WAV, FLAC or MP3.", Foreground = NotaPalette.TextTertiary });
        _folder.Text = _path ?? "A folder named Minbar beside the files";
        _run.IsEnabled = Files.Count > 0 && _path is not null;
    }
}
