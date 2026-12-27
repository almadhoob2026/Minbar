// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (c) 2026 Minbar contributors. Based on Nota (Nota DAW Team and contributors).
//
// Minbar's own tools (Bundled/*.notatool), part of the app and therefore allowed. They are put in the
// user's library on start; one the user edited is left alone, and one the user deleted stays deleted.
// bundled.json remembers the text each was installed with.

using System.Text.Json;
using Nota.Scripting.Library;
using Nota.Scripting.Model;
using Nota.Scripting.Trust;

namespace Nota.Scripting;

public sealed partial class ScriptingService
{
    /// <summary>The bundled tools in the library, in order (the Majlis menu).</summary>
    public IReadOnlyList<ScriptItem> Bundled { get; private set; } = [];

    public void InstallBundled(string scriptingDir)
    {
        string notes = Path.Combine(scriptingDir, "bundled.json");
        Dictionary<Guid, string> installed = [];
        try { if (File.Exists(notes)) installed = JsonSerializer.Deserialize<Dictionary<Guid, string>>(File.ReadAllText(notes)) ?? []; }
        catch (Exception) { }   // unreadable: treat every tool as new, keeping what is in the library

        var assembly = typeof(ScriptingService).Assembly;
        var ids = new List<Guid>();
        foreach (string name in assembly.GetManifestResourceNames().Where(n => n.StartsWith("bundled/", StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            using var reader = new StreamReader(assembly.GetManifestResourceStream(name)!);
            var (fresh, _) = ScriptExchange.Read(reader.ReadToEnd());
            if (fresh is null) continue;
            ids.Add(fresh.Id);
            string print = Fingerprint.Of(fresh.Source);
            bool known = installed.TryGetValue(fresh.Id, out string? before);
            var mine = Find(fresh.Id);
            if (mine is null && known) continue;                                             // deleted by the user
            if (mine is not null && (!known || before == print || Fingerprint.Of(mine.Source) != before)) continue;   // current, or edited
            var item = mine ?? fresh;
            item.Description = fresh.Description;
            if (Save(item, fresh.Source) is null) installed[fresh.Id] = print;
        }
        Bundled = ids.Select(Find).OfType<ScriptItem>().ToList();
        try
        {
            Directory.CreateDirectory(scriptingDir);
            File.WriteAllText(notes, JsonSerializer.Serialize(installed));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }   // tried again on the next start
    }
}
