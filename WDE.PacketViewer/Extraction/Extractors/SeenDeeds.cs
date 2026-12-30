using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using WDE.Common.Parameters;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Extractors;

/// <summary>What the creatures of an entry said, cast and played.</summary>
internal sealed class SeenDeeds
{
    private const int ShownPackets = 5;
    /// <summary>Spells, emotes and lines in the notes.</summary>
    private const int ShownNames = 4;

    private readonly List<int> packets = [];
    private readonly HashSet<string> lines = [];
    private readonly Dictionary<uint, int> spells = [], emotes = [];

    /// <summary>The server sends some twice.</summary>
    private const int SameMomentMs = 100;
    /// <summary>With fewer pauses nobody knows how often it is.</summary>
    private const int EnoughPauses = 5;
    private readonly Dictionary<uint, int> animKits = [];
    private readonly Dictionary<(string Unit, uint Kit), long> lastAnimKit = [];
    private readonly List<int> animKitPauses = [];

    /// <summary>Not the creature chose to cast them, but the player who controls it.</summary>
    public HashSet<uint> SpellsOfPlayer { get; } = [];

    private readonly HashSet<(string Unit, uint Spell)> castOnSelf = [];
    private readonly HashSet<uint> castAgain = [];
    /// <summary>At least once nothing else caused the cast, or it was for the creature itself.</summary>
    private readonly HashSet<uint> castOnItsOwn = [];

    /// <summary>The endless auras which creatures cast on themselves again though they have them: the server only renews them, they need no script.</summary>
    public IEnumerable<uint> RenewedAuras(IDbcSpellService spellService) => castAgain.Where(spellService.IsOnlyEndlessAura);

    /// <summary>The casts which another cast of the creatures brings along: a script only casts that other one.</summary>
    public IEnumerable<uint> CastsOfCasts(IDbcSpellService spellService) =>
        spells.Keys.SelectMany(spell => spellService.TriggeredSpells(spell).Where(triggered => spells.ContainsKey(triggered) && !spellService.TriggeredSpells(triggered).Contains(spell)));

    /// <summary>The casts which spells of player classes cause, e.g. the souls which come out of who a demon hunter kills.</summary>
    public IEnumerable<uint> CastsForPlayerClasses(IDbcSpellService spellService) =>
        spells.Keys.Where(spell => !castOnItsOwn.Contains(spell) && spellService.GetSpellFamily(spell).IsOfClass());

    /// <summary>The spells which only a newer client has: the core can't cast them.</summary>
    public IEnumerable<uint> UnknownSpells(IDbcSpellService spellService) => spellService.WarningOfMissingData() != null ? [] : spells.Keys.Where(spell => !spellService.Exists(spell));

    /// <summary>All different ones.</summary>
    public IReadOnlyCollection<string> Lines => lines;

    /// <summary>The first ones.</summary>
    public IReadOnlyList<int> Packets => packets;

    /// <summary>A script which casts one of them can miss the others.</summary>
    public bool HasSeveralSpells => spells.Count > 1;

    public void Add(SniffEvent e)
    {
        // (something took it away: the next cast is a new one)
        if (e.Type == SniffEventType.AuraRemoved)
        {
            if (e is { Guid: { } owner, Spell: { } gone })
                castOnSelf.Remove((owner, gone));
            return;
        }
        if (packets.Count < ShownPackets)
            packets.Add(e.Packet);
        if (e is { Type: SniffEventType.SpellCast, Spell: { } spell })
        {
            CollectionsMarshal.GetValueRefOrAddDefault(spells, spell, out _)++;
            if (e.Triggered != true || e.Target == null || e.Target == e.Guid)
                castOnItsOwn.Add(spell);
            if (e.ByPlayer == true)
                SpellsOfPlayer.Add(spell);
            else if (e.Guid is { } unit && (e.Target == null || e.Target == unit) && !castOnSelf.Add((unit, spell)))
                castAgain.Add(spell);
        }
        else if (e is { Type: SniffEventType.Emote, Emote: > 0 and var emote })
            CollectionsMarshal.GetValueRefOrAddDefault(emotes, (uint)emote, out _)++;
        else if (e is { Type: SniffEventType.AnimKitOneshot, Id: > 0 and var kit, Guid: { } actor })
            AddAnimKit(actor, (uint)kit, e.TimeMs);
        else if (e is { Type: SniffEventType.Chat, Text: { Length: > 0 } text })
            lines.Add(text);
    }

    private void AddAnimKit(string unit, uint kit, long timeMs)
    {
        ref var last = ref CollectionsMarshal.GetValueRefOrAddDefault(lastAnimKit, (unit, kit), out var isAgain);
        var pause = timeMs - last;
        if (isAgain && pause <= SameMomentMs)
            return;
        if (isAgain)
            animKitPauses.Add((int)pause);
        last = timeMs;
        CollectionsMarshal.GetValueRefOrAddDefault(animKits, kit, out _)++;
    }

    /// <summary>The auras which cast some of the spells on their own: with them no script is needed for that.</summary>
    /// <param name="spellService">the client data</param>
    /// <param name="auras">which the creatures had</param>
    public IEnumerable<string> DescribeAuras(IDbcSpellService spellService, IReadOnlyCollection<uint> auras)
    {
        foreach (var aura in auras)
            if (spellService.TriggeredSpells(aura).Where(s => spells.ContainsKey(s) && spellService.CastsAgainAndAgain(aura, s)).ToList() is [var cast, ..])
                yield return $"{spellService.Named(cast)} comes from the aura {spellService.Named(aura)}: the creature only needs that aura, and no timer";
    }

    /// <returns>how many there were</returns>
    public int RemoveCasts(IReadOnlySet<uint> ofSpells)
    {
        var removed = 0;
        foreach (var spell in ofSpells)
            if (spells.Remove(spell, out var count))
                removed += count;
        return removed;
    }

    /// <summary>One note for each kind, the most frequent first.</summary>
    public IEnumerable<string> Describe(IDbcSpellService spellNames, IParameterFactory parameters)
    {
        if (lines.Count > 0)
            yield return "Says " + Shorten([.. lines.Select(l => $"'{l}'")]);
        if (spells.Count > 0)
            yield return "Casts " + Shorten(MostFrequent(spells, spellNames.Named));
        if (emotes.Count > 0)
            yield return "Plays " + Shorten(MostFrequent(emotes, e => parameters.Named("EmoteParameter", e)));
        if (animKits.Count > 0)
            yield return "Plays the animation kits " + Shorten(MostFrequent(animKits, kit => kit.ToString())) +
                         (animKitPauses.Count >= EnoughPauses ? $", mostly every {CombatTimes.Middle(animKitPauses)}" : "");
    }

    private static List<string> MostFrequent(Dictionary<uint, int> counts, Func<uint, string> nameOf) =>
        [.. counts.OrderByDescending(c => c.Value).ThenBy(c => c.Key).Select(c => $"{nameOf(c.Key)} {c.Value}x")];

    private static string Shorten(List<string> names) =>
        string.Join(", ", names.Take(ShownNames)) + (names.Count > ShownNames ? $" and {names.Count - ShownNames} more" : "");
}
