// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (c) 2026 Minbar contributors. Based on Nota (Nota DAW Team and contributors).
//
// The Majlis menu: Minbar's bundled tools, each opening its form and then showing what it did. They
// are ordinary user tools too, so the command palette, shortcuts and the Assistant reach them.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using Nota.App.Scripting;
using Nota.Application.Localization;
using Nota.Presentation;
using Nota.Scripting;
using Nota.Scripting.Model;
using Nota.Scripting.Runtime;

namespace Nota.App;

public partial class MainWindow
{
    private bool _majlisRunning;

    private void InitMajlisMenu()
    {
        if (NativeMenu.GetMenu(this) is not { } bar) return;
        var menu = new NativeMenu();
        foreach (var tool in App.Services.GetRequiredService<ScriptingService>().Bundled)
        {
            var id = tool.Id;
            var item = new NativeMenuItem { Header = tool.Name.Replace("Majlis ", "", StringComparison.Ordinal) + (tool.Tool is { Params.Count: > 0 } ? "…" : "") };
            item.Click += (_, _) => Dispatcher.UIThread.Post(() => _ = OpenMajlisToolAsync(id));
            menu.Items.Add(item);
        }
        if (menu.Items.Count == 0) return;
        bar.Items.Insert(Math.Max(0, bar.Items.Count - 1), new NativeMenuItem { Header = "Majlis", Menu = menu });   // before Help
    }

    private async Task OpenMajlisToolAsync(Guid id)
    {
        if (_majlisRunning || App.Services.GetRequiredService<ScriptingService>().Find(id) is not { Tool: { } tool } item) return;
        JsonObject? args = null;
        if (tool.Params.Count > 0)
        {
            var tracks = new List<(int Id, string Name)>();
            for (int i = 0; i < Engine.Tracks.Count; i++)
                if (Engine.Tracks.TryGetSnapshot(i, out var info) && info.Kind == Nota.Engine.TrackKind.Audio) tracks.Add((info.Id, ChipTrackName(info.Id)));
            args = await new MajlisToolWindow(item.Name, item.Description, tool, tracks).ShowDialog<JsonObject?>(this);
            if (args is null) return;
        }
        _majlisRunning = true;
        try
        {
            if (_vm is not null) _vm.StatusText = item.Name + "…";
            var lines = new List<string>();
            var svc = App.Services.GetRequiredService<ScriptingService>();
            var result = await svc.Tools.RunAsync(item, args is null ? null : JsonSerializer.SerializeToElement(args),
                line => { if (line.Kind is ConsoleKind.Log or ConsoleKind.Warn) lock (lines) lines.Add((line.Kind == ConsoleKind.Warn ? "⚠ " : "") + line.Text); },
                _ => Task.FromResult(false));
            if (_vm is not null) _vm.StatusText = result.Ok ? item.Name + " — done" : result.Error ?? "";
            string text;
            lock (lines) text = string.Join("\n", lines);
            await new MajlisResultWindow(item.Name, result.Ok ? text : result.Error ?? "It could not finish.").ShowDialog(this);
        }
        finally { _majlisRunning = false; }
    }
}

/// <summary>A bundled tool's description and parameters; returns the arguments, or null when cancelled.</summary>
internal sealed class MajlisToolWindow : NotaWindow
{
    public MajlisToolWindow(string title, string about, ToolDeclaration tool, IReadOnlyList<(int Id, string Name)> tracks)
    {
        Title = title;
        Width = 520;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = NotaPalette.Panel;
        var form = new UserToolForm(title, tool, tracks);
        form.Run += args => Close(args);
        form.Cancelled += () => Close(null);
        Opened += (_, _) => form.FocusFirst();
        SetBody(new StackPanel
        {
            Children =
            {
                new TextBlock { Text = about, TextWrapping = TextWrapping.Wrap, Foreground = NotaPalette.TextSecondary, Margin = new Thickness(16, 14, 16, 12) },
                form,
            },
        });
    }
}

/// <summary>What a bundled tool reported, with a button to copy it (the YouTube chapters).</summary>
internal sealed class MajlisResultWindow : NotaWindow
{
    public MajlisResultWindow(string title, string text)
    {
        Title = title;
        Width = 480;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = NotaPalette.Panel;
        var copy = new Button { Content = "Copy", Classes = { "ghost" } };
        copy.Click += async (_, _) => { if (Clipboard is { } clipboard) await clipboard.SetTextAsync(text); };
        var ok = new Button { Content = "OK", Classes = { "primary" }, IsDefault = true, IsCancel = true };
        ok.Click += (_, _) => Close();
        SetBody(new StackPanel
        {
            Margin = new Thickness(20), Spacing = 16,
            Children =
            {
                new ScrollViewer { MaxHeight = 360, Content = new SelectableTextBlock { Text = text, TextWrapping = TextWrapping.Wrap } },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { copy, ok } },
            },
        });
    }
}
