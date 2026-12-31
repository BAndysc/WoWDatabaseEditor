using WDE.Common.Services;
using WDE.PacketViewer.Utils;
using WowPacketParser.Proto;

namespace WDE.SniffRenderer.Rendering;

/// <summary>Which spells are shown: the ones of the classes of players (attacks, heals, talents, forms) say little about the world,
/// and there are many of them. What an item casts stays, whatever class its spell is of, and so do spells of quests, races and professions.</summary>
public sealed class ReplayCastFilter
{
    private readonly IDbcSpellService spells;
    private readonly Dictionary<uint, bool> classSpells = new();
    private readonly HashSet<uint> spellsOfItems = new();
    // who has an aura of a player's class spell on, and which spells others than players cast as well
    private readonly HashSet<(UniversalGuid Owner, uint Spell)> aurasOfPlayers = new();
    private readonly HashSet<uint> spellsOfOthers = new();

    /// <summary>Off = no spells of classes which players and their pets cast</summary>
    public bool ShowClassSpells = true;

    public ReplayCastFilter(SniffReplay replay, IDbcSpellService spells)
    {
        this.spells = spells;
        for (int i = 0; i < replay.PlayerUpdates.Count; ++i)
        {
            if (replay.PlayerUpdates.GetEntry(i).Value is { UpdateKind: PlayerUpdateKind.UseItem } use)
                spellsOfItems.Add(use.SpellId);
        }
        foreach (var cast in replay.SpellCasts)
        {
            if (!IsPlayers(cast.Caster))
                spellsOfOthers.Add(cast.Spell);
        }
        foreach (var link in replay.AuraLinks)
        {
            if (IsPlayers(link.Caster))
                aurasOfPlayers.Add((link.Owner, link.Spell));
        }
    }

    public bool Hides(UniversalGuid caster, uint spell) => !ShowClassSpells && IsPlayers(caster) && IsClassSpell(spell);

    /// <param name="owner">who has the aura, not who cast it</param>
    /// <param name="spell">of the aura</param>
    public bool HidesAura(UniversalGuid owner, uint spell) =>
        !ShowClassSpells && (IsPlayers(owner) || aurasOfPlayers.Contains((owner, spell))) && IsClassSpell(spell);

    /// <summary>The sniff doesn't tell whose a spell on the ground is.</summary>
    public bool HidesArea(uint spell) => !ShowClassSpells && !spellsOfOthers.Contains(spell) && IsClassSpell(spell);

    private static bool IsPlayers(UniversalGuid guid) => guid.Type is UniversalHighGuid.Player or UniversalHighGuid.Pet;

    private bool IsClassSpell(uint spell)
    {
        if (!classSpells.TryGetValue(spell, out var isOfClass))
            classSpells[spell] = isOfClass = !spellsOfItems.Contains(spell) && spells.GetSpellFamily(spell).IsOfClass();
        return isOfClass;
    }
}
