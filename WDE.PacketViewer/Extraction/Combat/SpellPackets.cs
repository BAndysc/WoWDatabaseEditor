using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;

namespace WDE.PacketViewer.Extraction.Combat;

/// <summary>The packets in which each spell was cast.</summary>
public sealed class SpellPackets
{
    private readonly Dictionary<uint, List<int>> packets = new();

    public IEnumerable<uint> Spells => packets.Keys;

    public void Add(uint spell, params ReadOnlySpan<int> of)
    {
        ref var known = ref CollectionsMarshal.GetValueRefOrAddDefault(packets, spell, out _);
        (known ??= new()).AddRange(of);
    }

    public bool Contains(uint spell) => packets.ContainsKey(spell);

    /// <returns>null = it was never cast</returns>
    public IReadOnlyList<int>? Of(uint spell) => packets.GetValueOrDefault(spell);

    public bool TryGet(uint spell, [NotNullWhen(true)] out IReadOnlyList<int>? of) => (of = Of(spell)) != null;
}
