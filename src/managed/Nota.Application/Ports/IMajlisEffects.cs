// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (c) 2026 Minbar contributors. Based on Nota (Nota DAW Team and contributors).

namespace Nota.Application;

public sealed record MajlisEffect(string Name, IReadOnlyList<string> Presets);

/// <summary>The effects Minbar brings from EffeTune, as custom devices with their presets.</summary>
public interface IMajlisEffects
{
    IReadOnlyList<MajlisEffect> Effects { get; }

    /// <summary>Puts an effect on a track, before a limiter that ends its chain, or sets the one already there. <paramref name="preset"/>
    /// null uses the effect's defaults; <paramref name="amount"/> scales its level (1 = as the preset). Returns the device's index.</summary>
    int Add(int trackId, string effect, string? preset, double amount);
}
