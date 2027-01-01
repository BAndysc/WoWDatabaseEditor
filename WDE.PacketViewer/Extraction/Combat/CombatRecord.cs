using System.Collections.Generic;
using System.Linq;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Extraction.Verification;

namespace WDE.PacketViewer.Extraction.Combat;

/// <summary>What the creatures of one entry did in their fights.</summary>
public sealed class CombatRecord
{
    public required uint Entry { get; init; }
    public List<Fight> Fights { get; } = new();
    public HashSet<string> Units { get; } = new();
    public int Deaths { get; internal set; }
    public int Spawns { get; internal set; }
    /// <summary>All its lines, with how many times it said them.</summary>
    public Dictionary<string, int> Said { get; } = new();
    /// <summary>How many lines it said in a language which the player does not understand.</summary>
    public int UnclearLines { get; internal set; }
    /// <summary>The packet of the first of them.</summary>
    public int FirstUnclearLine { get; internal set; }
    /// <summary>What a script can cast in a fight.</summary>
    public IReadOnlyDictionary<uint, CombatObservation> Spells { get; internal set; } = new Dictionary<uint, CombatObservation>();
    /// <summary>What it casts in the moment of its death.</summary>
    public DeathSpells DeathSpells { get; internal set; } = DeathSpells.None;
    public IReadOnlyList<CombatLine> Lines { get; internal set; } = [];
    /// <summary>All lines of these moments, also the ones which it says at any time.</summary>
    public IReadOnlyList<SaidLine> SaidAt { get; internal set; } = [];
    public IReadOnlyList<string> LineNotes { get; internal set; } = [];
    /// <summary>What it says in the middle of fights.</summary>
    /// <summary>null = no spell makes them speak</summary>
    public HitLines? LinesOfHits { get; internal set; }
    public SpellLines SpellLines { get; internal set; } = SpellLines.None;
    /// <summary>The ones which other creatures cast in their death, too, but which come with most of its deaths.</summary>
    public IEnumerable<DeathSpell> UsualSpellsOfMany => DeathSpells.Because(DeathSpellReason.OfMany).Where(d => d.Deaths >= MinOfMany && d.Deaths * 2 >= Deaths);
    private const int MinOfMany = 3;
    /// <summary>What it casts only right before it despawns or dies, or on itself when it stops to fight: the end of its event, and not of a fight.</summary>
    public IReadOnlyList<uint> FarewellSpells { get; internal set; } = [];
    /// <summary>What it cast in its death on the one it was hitting.</summary>
    internal HashSet<uint> DeathSpellsOnEnemy { get; } = new();
    /// <summary>On itself, only when its faction changes or a passenger leaves.</summary>
    public IReadOnlyList<uint> ChangeSpells { get; internal set; } = [];
    /// <summary>What it cast only once, in the same moment as another one of them: rather one step of a scene than several timers.</summary>
    public IReadOnlyList<uint> StepSpells { get; internal set; } = [];
    /// <summary>What it casts only without health, in fights in which it seems to die and does not.</summary>
    public IReadOnlyList<uint> FeignedDeathSpells { get; internal set; } = [];
    /// <summary>What comes in fights only in the moment in which it begins to seem dead.</summary>
    public IReadOnlyList<uint> SpellsWithFeignedDeath { get; internal set; } = [];
    /// <summary>The spells which always follow another one at once, with that one: it casts them.</summary>
    public IReadOnlyDictionary<uint, uint> FollowingSpells { get; internal set; } = new Dictionary<uint, uint>();
    /// <summary>The packets of all casts on its own, in fights and outside of them.</summary>
    public SpellPackets AllCasts { get; } = new();
    /// <summary>The packets of all begins of casts with a cast bar: the end can be out of sight, or never come.</summary>
    public SpellPackets BegunCasts { get; } = new();
    /// <summary>The spells which it began to cast, and whose end was never seen. (in fights the begin alone can count as a cast)</summary>
    public IEnumerable<uint> UnfinishedSpells => BegunCasts.Spells.Where(s => !AllCasts.Contains(s) && !Spells.ContainsKey(s));
    /// <summary>The casts right before a fight on somebody whom the creature did not hit. Shots in a fight of several look the same.</summary>
    internal SpellPackets CastsOnBystanders { get; } = new();
    /// <summary>The spells which are cast only in that way, so they are no part of the fight.</summary>
    public IReadOnlyList<uint> SpellsBeforeFights { get; internal set; } = [];
    /// <summary>On itself, some time before each fight: what starts the fight makes it cast them, too.</summary>
    public IReadOnlyList<uint> PreparingSpells { get; internal set; } = [];
    /// <summary>The packets of the casts which an aura or another spell made.</summary>
    public SpellPackets TriggeredCasts { get; } = new();
    /// <summary>How long after each other the triggered casts of one creature came in a fight, in milliseconds.</summary>
    internal Dictionary<uint, List<int>> TriggeredPauses { get; } = new();
    /// <summary>The ones of them which no known spell or aura of the creature makes: a script can cast them like that, too.</summary>
    public IReadOnlyList<uint> UnexplainedCasts { get; internal set; } = [];
    /// <summary>The spell which made it cast the other one, as the packets tell it.</summary>
    public Dictionary<uint, uint> Causes { get; } = new();
    /// <summary>The ones of them which a script of the server made, and this core has none: see <see cref="EffectsOfScripts"/>.</summary>
    public IReadOnlyDictionary<uint, uint> LostEffects { get; internal set; } = new Dictionary<uint, uint>();
    /// <summary>All auras which were on it, of anybody.</summary>
    public HashSet<uint> Auras { get; } = new();
    /// <summary>The ones which it got in the moment of its spawn, and of nobody else. (its cast is not in the sniff: nobody saw the creature yet)</summary>
    public SpellPackets SpawnAuras { get; } = new();
    /// <summary>The ones without an end which it had each time when it spawned, and no cast tells it.</summary>
    public IEnumerable<SpawnSpell> AurasOfEachSpawn(IDbcSpellService spells) => Spawns < EnoughSpawns ? [] : SpawnAuras.Spells
        .Where(s => SpawnAuras.Of(s)!.Count >= Spawns && !AllCasts.Contains(s) && spells.HasAuraWithoutEnd(s) && !spells.IsBoarding(s)).Select(s => new SpawnSpell(s, Spawns, SpawnSpellKind.Aura));
    /// <summary>With fewer it can be by chance.</summary>
    internal const int EnoughSpawns = 3;
    public List<Surrender> Surrenders { get; } = new();
    /// <summary>What nothing here compares nor drafts: the scene tools do. null = it never gives up.</summary>
    public string? SurrenderNote => Surrenders is [var first, ..] && Surrenders.MinBy(s => s.Yards ?? float.MaxValue) is var closest
        ? $"Gives up in {Surrenders.Count} of {Fights.Count} fights instead of dying: {(first.Faction is { } faction ? $"it takes the faction {faction}" : "players can't attack it any more")} (packets " +
            $"{string.Join(", ", Surrenders.Take(MaxShownSurrenders).Select(s => s.Packet))}). " +
          $"Only the scene tools draft and check that: when its script does not have it yet, take sniff_scene_draft of the packets {closest.Packet} - {closest.LastPacket} with the actor {closest.Guid}"
        : null;
    private const int MaxShownSurrenders = 3;
    /// <summary>In which moments each spell was cast.</summary>
    internal Dictionary<uint, CastMoments> Moments { get; } = new();
    /// <summary>What it casts only when it spawns: an aura which it always has, or an event of its spawn, and not of a fight.</summary>
    public IReadOnlyDictionary<uint, SpawnSpell> SpawnSpells { get; internal set; } = new Dictionary<uint, SpawnSpell>();
    /// <summary>What it casts in fights, but as often outside of them: the fight is not the reason.</summary>
    public IReadOnlyList<uint> SpellsOfAnyTime { get; internal set; } = [];
    /// <summary>What it casts always soon after one of these, in fights and outside of them.</summary>
    public IReadOnlyList<SpellStep> StepsOfAnyTime { get; internal set; } = [];
    /// <summary>What it casts after a spell of another creature hit it: an event of that hit, and not of a fight.</summary>
    public IReadOnlyDictionary<uint, SpellReaction> Reactions { get; internal set; } = new Dictionary<uint, SpellReaction>();
    internal SpellReactions Hits { get; } = new();
    /// <summary>What the player who controls the creature cast.</summary>
    public HashSet<uint> CastByPlayer { get; } = new();
    /// <summary>What it cast on its own while a player controlled it: more likely the steps of a scene than timers of a fight.</summary>
    public SpellPackets CastWhileControlled { get; } = new();
    /// <summary>What it cast only after it gave up.</summary>
    public IReadOnlyList<uint> SpellsAfterSurrender { get; internal set; } = [];
    /// <summary>What creatures channeled already when they came into sight, and did not fight.</summary>
    internal HashSet<uint> ChannelsInPeace { get; } = [];
    /// <summary>Channels without an end which they keep up outside of fights, e.g. beams: no timer of a fight casts them.</summary>
    public IReadOnlyList<uint> EndlessChannels { get; internal set; } = [];
    /// <summary>What it casts always so long after another spell with which it answers to somebody: the next step of the answer.</summary>
    public IReadOnlyList<SpellStep> StepsOfReactions { get; internal set; } = [];
    /// <summary>What it casts always so long after a line of its own, also outside of fights.</summary>
    public IReadOnlyList<uint> SpellsAfterLines { get; internal set; } = [];
    /// <summary>What it casts when a fight is over, and right before the next one, but not in between.</summary>
    public IReadOnlyList<uint> SpellsBetweenFights { get; internal set; } = [];
    /// <summary>What it casts together with many others.</summary>
    public IReadOnlyList<uint> CommonSpells { get; internal set; } = [];
    /// <summary>What comes always right after somebody died.</summary>
    public IReadOnlyList<uint> SpellsAfterDeaths { get; internal set; } = [];
    /// <summary>What comes in fights always the same time after another spell which has no regular timer.</summary>
    public IReadOnlyList<SpellStep> StepsOfFights { get; internal set; } = [];
    /// <summary>The auras without an end which others of the entry had already when they came into sight, and did not fight.</summary>
    internal SpellPackets AurasInPeace { get; } = new();
    /// <summary>The ones of them which it casts again only after its spawn: it always has them, and no fight is needed for them.</summary>
    public IReadOnlyList<uint> KeptAuras { get; internal set; } = [];
    /// <summary>What comes again and again while it channels another spell.</summary>
    public IReadOnlyList<ChannelTick> Ticks { get; internal set; } = [];
    /// <summary>It changes its faction soon after its spawn, null = it does not.</summary>
    public SpawnFaction? SpawnFaction { get; internal set; }
    public FightEnablers Enablers { get; } = new();
    public QuietDeaths QuietDeaths { get; } = new();
    public TimedStates TimedStates { get; } = new();
    public AurasUntilFight AurasUntilFight { get; } = new();
    internal List<FactionAfterSpawn> FactionsAfterSpawn { get; } = new();
    /// <summary>The factions which it takes at the beginning of a fight: with one of them it does not give up.</summary>
    internal HashSet<uint> FactionsOfFights { get; } = new();
    /// <summary>Credits of quests and such: no part of the fight.</summary>
    public IReadOnlyList<uint> NoCombatSpells { get; internal set; } = [];
    /// <summary>The spells which the client doesn't have, the sniff is of a newer one.</summary>
    public IReadOnlyList<uint> UnknownSpells { get; internal set; } = [];
    /// <summary>The creatures which a spell was cast on.</summary>
    public Dictionary<uint, HashSet<uint>> TargetEntries { get; } = new();

    /// <summary>So many times it was cast in the moment of a spawn.</summary>
    public int SpawnsWith(uint spell) => Moments.TryGetValue(spell, out var moments) ? moments.AtSpawn : 0;

    /// <returns>null = it is not cast in the moment of its death, or for another reason</returns>
    public DeathSpell? DeathSpellOf(uint spell, DeathSpellReason reason) => DeathSpells.Of(Entry, spell, reason);

    /// <summary>All difficulties the fights were in, null = not known.</summary>
    public DungeonModes? Modes => Fights.Count == 0 || Fights.Any(f => f.Mode == null) ? null : Fights.Aggregate(DungeonModes.None, (all, fight) => all | fight.Mode!.Value);

    /// <summary>The difficulties in which the spell was cast, null = one is not known. When the core has others for it, it is for all.</summary>
    public DungeonModes? ModesOf(uint spell)
    {
        DungeonModes modes = DungeonModes.None;
        foreach (var fight in Fights)
            if (fight.Casts.Any(cast => cast.Spell == spell))
            {
                if (fight.Mode is not { } mode)
                    return null;
                modes |= fight.Casts.Exists(cast => cast.Spell == spell && cast.IsOfDifficulty) ? DungeonModes.Dungeons : mode;
            }
        return modes;
    }

    public IEnumerable<int> PacketsOf(uint spell) => Fights.SelectMany(f => f.Casts).Where(c => c.Spell == spell).Select(c => c.Packet);
}

/// <summary>A creature gave up in a fight: it changed its faction, or could not be attacked any more, and did not die.</summary>
/// <param name="Packet">of the change</param>
/// <param name="LastPacket">of its despawn, or the one of the change when it stayed</param>
/// <param name="Faction">the new one, null = the same as before</param>
/// <param name="Guid">the creature</param>
/// <param name="Yards">how far away the player was, null = not known. Nobody hears its line from far away</param>
/// <param name="HealthPct">the last one of the fight, null = not known. It can get all of it back in the same moment</param>
public readonly record struct Surrender(int Packet, int LastPacket, uint? Faction, string Guid, float? Yards = null, float? HealthPct = null);

/// <param name="Spell">of the step</param>
/// <param name="First">the spell of the answer</param>
/// <param name="After">from that one to the step</param>
/// <param name="Count">how many times</param>
public readonly record struct SpellStep(uint Spell, uint First, TimeRange After, int Count);

/// <summary>A creature changed its faction right after its spawn.</summary>
/// <param name="Guid">the creature</param>
/// <param name="Faction">the new one</param>
/// <param name="AfterMs">from the spawn</param>
/// <param name="Packet">of the change</param>
internal readonly record struct FactionAfterSpawn(string Guid, uint Faction, int AfterMs, int Packet);

/// <summary>Creatures of an entry change their faction right after their spawn.</summary>
/// <param name="Faction">the new one</param>
/// <param name="After">from the spawn</param>
/// <param name="Count">how many of them</param>
/// <param name="Packet">of the first change</param>
/// <param name="Guid">of the first creature</param>
public readonly record struct SpawnFaction(uint Faction, TimeRange After, int Count, int Packet, string Guid);

/// <summary>What a creature casts only when it spawns.</summary>
/// <param name="Spell">the spell</param>
/// <param name="Times">how many times</param>
/// <param name="Kind">what does it</param>
public readonly record struct SpawnSpell(uint Spell, int Times, SpawnSpellKind Kind)
{
    /// <summary>What has to do it when it is an aura.</summary>
    public const string Aura = "an aura which it always has, so creature_template_addon should hold it, and not a script (see the suggestions of the kind addon)";

    /// <summary>What can do it when it is not sure that an event of the spawn does.</summary>
    public const string Unclear = "an aura which it always has (creature_template_addon), or an event of the spawn, and not of the fight";

    /// <returns>the beginning of a note</returns>
    public string Describe(CombatRecord record, string name) => $"{name} is cast only when it spawns ({Times} of {record.Spawns} times, packet {record.AllCasts.Of(Spell)![0]}): ";
}

public enum SpawnSpellKind
{
    /// <summary>It is not known.</summary>
    Unclear,
    /// <summary>An event of the spawn can do it: on itself, nearly every time, and no buff which has to be renewed.</summary>
    Script,
    /// <summary>On itself, nearly every time, and it never ends: the addon of the creature has such auras.</summary>
    Aura
}

/// <summary>How many times a spell was cast in the moments which are no part of a fight.</summary>
internal sealed class CastMoments
{
    public int All;
    /// <summary>Far from any fight, or right after one.</summary>
    public int InPeace;
    /// <summary>On itself, too long before a fight to be a part of it.</summary>
    public int BeforeFight;
    public int AtSpawn;
    public int OnSelf;
    public int AfterSurrender;
    /// <summary>Right before the creature despawned or died.</summary>
    public int AtEnd;
    /// <summary>On itself, in the moment in which it stopped to fight.</summary>
    public int AtExit;
    /// <summary>Right before a fight, though it had not seen an enemy: the cast can bring the enemy.</summary>
    public int AtEnter;
    /// <summary>On itself, in the moment in which it got another faction, or somebody left it as a vehicle.</summary>
    public int WithChange;
    /// <summary>From its last line to each cast which came soon after one, in milliseconds.</summary>
    public readonly List<int> SinceLine = [];

    /// <summary>One time can be an accident.</summary>
    private const int MinLines = 2;
    /// <summary>In milliseconds: a script always waits as long.</summary>
    private const int SameWait = 700;
    /// <summary>What makes it speak makes it cast, too, and not a fight: it came without one.</summary>
    public bool IsAfterLine => InPeace > 0 && All >= MinLines && SinceLine.Count == All && SinceLine.Max() - SinceLine.Min() <= SameWait;
}
