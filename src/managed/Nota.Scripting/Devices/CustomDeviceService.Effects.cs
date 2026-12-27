// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (c) 2026 Minbar contributors. Based on Nota (Nota DAW Team and contributors).
//
// The effects Minbar brings from EffeTune (Effects/*.notadevice, made by the scripts in its own
// language) with their presets (Effects/presets.json). They are part of the app and therefore
// allowed. On start they join the saved devices, so the browser lists them; one the user deleted
// stays deleted and one the user edited is left alone (effects.json remembers what was installed).

using System.Text.Json;
using Nota.Application;
using Nota.Scripting.Dsp;
using Nota.Scripting.Library;
using Nota.Scripting.Trust;

namespace Nota.Scripting.Devices;

public sealed partial class CustomDeviceService : IMajlisEffects
{
    private const int Limiter = 14;   // Nota Ceiling
    private static readonly Lazy<IReadOnlyList<LibraryDevice>> Bundled = new(() =>
        typeof(CustomDeviceService).Assembly.GetManifestResourceNames()
            .Where(n => n.StartsWith("effects/", StringComparison.Ordinal) && n.EndsWith(DeviceLibrary.Extension, StringComparison.Ordinal))
            .Select(n => DeviceLibrary.Read(Resource(n)).Device).OfType<LibraryDevice>().ToList());
    private static readonly Lazy<Dictionary<string, Dictionary<string, Dictionary<string, double>>>> Presets = new(() =>
        JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, Dictionary<string, double>>>>(Resource("effects/presets.json"))!);

    private static string Resource(string name)
    {
        using var reader = new StreamReader(typeof(CustomDeviceService).Assembly.GetManifestResourceStream(name)!);
        return reader.ReadToEnd();
    }

    public IReadOnlyList<MajlisEffect> Effects { get; } =
        Bundled.Value.Select(d => new MajlisEffect(d.Name, Presets.Value[d.Name].Keys.ToList())).ToList();

    public void InstallBundledEffects()
    {
        if (SavedLibrary is not { } library || _libraryDir is null) return;
        string notes = Path.Combine(_libraryDir, "effects.json");
        Dictionary<Guid, string> installed = [];
        try { if (File.Exists(notes)) installed = JsonSerializer.Deserialize<Dictionary<Guid, string>>(File.ReadAllText(notes)) ?? []; }
        catch (Exception) { }
        try
        {
            foreach (var fresh in Bundled.Value)
            {
                string print = Fingerprint.Of(fresh.Source);
                if (!_trust.IsAllowed(print)) _trust.Allow(fresh.Id, fresh.Source);
                bool known = installed.TryGetValue(fresh.Id, out string? before);
                var mine = library.Find(fresh.Id);
                if (mine is null ? known : !known || before == print || Fingerprint.Of(mine.Source) != before) continue;
                if (mine is not null) library.Delete(fresh.Id);
                string file = Path.Combine(_libraryDir, "install" + DeviceLibrary.Extension);
                Directory.CreateDirectory(_libraryDir);
                File.WriteAllText(file, DeviceLibrary.ToJson(fresh));
                try { if (library.Import(file).Error is null) installed[fresh.Id] = print; }
                finally { File.Delete(file); }
            }
            File.WriteAllText(notes, JsonSerializer.Serialize(installed));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }   // tried again on the next start
    }

    public int Add(int trackId, string effect, string? preset, double amount)
    {
        var device = Bundled.Value.FirstOrDefault(d => d.Name == effect)
            ?? throw new InvalidOperationException($"There is no effect \"{effect}\". The effects are {string.Join(", ", Bundled.Value.Select(d => d.Name))}.");
        Dictionary<string, double>? values = null;
        if (preset is not null && !Presets.Value[effect].TryGetValue(preset, out values))
            throw new InvalidOperationException($"{effect} has no preset \"{preset}\". It has {string.Join(", ", Presets.Value[effect].Keys)}.");
        var devices = (trackId == _tracks.Master.Id ? _tracks.Master : _tracks.FindById(trackId))?.Devices
            ?? throw new InvalidOperationException("There is no such track.");

        int index = -1;
        for (int i = 0; i < devices.AudioEffectCount && index < 0; i++)
            if (devices.GetAudioEffectBuiltinKind(i) == AudioKind && DeviceName(trackId, i, 0) == effect) index = i;
        if (index < 0)
        {
            int end = devices.AudioEffectCount;
            index = devices.AddAudioEffectIndex(AudioKind);
            if (index < 0) throw new InvalidOperationException("The effect could not be added to this track.");
            var applied = Apply(trackId, index, device.Source, checkpoint: false);
            if (!applied.Ok)
            {
                devices.RemoveAudioEffect(index);
                throw new InvalidOperationException($"{effect} does not run: {applied.Errors.FirstOrDefault()}");
            }
            if (end > 0 && index == end && devices.GetAudioEffectBuiltinKind(end - 1) == Limiter)
            {
                devices.MoveAudioEffect(index, end - 1);
                index = end - 1;
            }
        }
        foreach (var p in ParamsOf(trackId, index))
        {
            double value = values is not null && values.TryGetValue(p.Name, out double v) ? v : p.Default;
            if (p.Name is "wetMix" or "mix") value = Math.Clamp(value * amount, p.Min, p.Max);
            devices.SetAudioEffectParameter(index, p.Slot, (float)(p.Curve == DspCurve.Exponential
                ? Math.Log(value / p.Min) / Math.Log(p.Max / p.Min) : (value - p.Min) / (p.Max - p.Min)));
        }
        return index;
    }
}
