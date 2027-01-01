using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Drafts.Models;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.PacketViewer.Extraction.Movement;
using WDE.QueryGenerators.Base;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>Something a creature repeats outside of combat. Times in milliseconds.</summary>
public sealed class AmbientAction
{
    public required AmbientKind Kind { get; init; }
    public uint Spell { get; init; }
    /// <summary>One of them is played, the most frequent first.</summary>
    public IReadOnlyList<uint> Emotes { get; init; } = [];
    /// <summary>How often each emote was seen, empty = not known.</summary>
    public IReadOnlyDictionary<uint, int> EmoteTimes { get; init; } = ReadOnlyDictionary<uint, int>.Empty;
    /// <summary>Each time either this creature plays an emote or that one, null = only this one does.</summary>
    public EmotePartner? OrPartner { get; init; }
    /// <summary>Played in the same moment as the emote, null = none.</summary>
    public uint? Sound { get; init; }
    /// <summary>The line, with the others which are said instead of it.</summary>
    public SceneStep? Line { get; init; }
    /// <summary>null = the spell is cast on itself.</summary>
    public uint? TargetEntry { get; init; }
    /// <summary>How far away the target was at most, null = not known.</summary>
    public float? TargetYards { get; init; }
    public int SearchDistance => SceneStep.SearchForPartner(TargetYards);
    /// <summary>A random one of the entry, and not the closest.</summary>
    public bool TakesAnyTarget { get; init; }
    /// <summary>It goes to somebody before it casts, null = it stays where it is.</summary>
    public AmbientApproach? Approach { get; init; }
    /// <summary>The spell does not find the target on its own.</summary>
    public bool NeedsTarget { get; init; }
    /// <summary>null = the first time comes like all others.</summary>
    public TimeRange? First { get; init; }
    /// <summary>It is done once, by the event of the spawn and not by a timer.</summary>
    public bool IsAtSpawn { get; init; }
    /// <summary>The creature goes on walking while it channels the spell.</summary>
    public bool WhileWalking { get; init; }
    public required int RepeatMin { get; init; }
    public required int RepeatMax { get; init; }
    /// <summary>The timer starts again only when the creature comes home from a fight.</summary>
    public bool IsOnce => Answers == null && RepeatMax == 0;
    /// <summary>It answers at once, and nothing comes after it: one event can do all such answers to a hit.</summary>
    public bool IsOnlyAnswer => Answers is { IsAtOnce: true } && Then.Count == 0;
    /// <summary>The spells which come after it, in the order of time.</summary>
    public IReadOnlyList<AmbientFollower> Then { get; init; } = [];
    /// <summary>An answer ends with the creature: in milliseconds from it to the despawn, null = it stays.</summary>
    public int? DespawnsAfterMs { get; init; }
    /// <summary>The player whose spell it answers gets the credit for this entry, null = none.</summary>
    public uint? Credit { get; set; }
    /// <summary>An answer changes the stand state, too, null = it does not.</summary>
    public PoseChange? Stands { get; init; }
    /// <summary>The spells one of which is cast instead of it, the most frequent first.</summary>
    public IReadOnlyList<AmbientSpell> OrElse { get; init; } = [];
    /// <summary>All with the same key are done at once, null = it comes alone.</summary>
    public AmbientKey? Together { get; init; }
    /// <summary>The spell which makes it do that when it hits the creature, null = a timer does it.</summary>
    public SpellAnswer? Answers { get; init; }
}

/// <summary>Another creature whose emotes the script plays as well.</summary>
/// <param name="Entry">the closest one of it</param>
/// <param name="EmoteTimes">how often it was seen with each emote</param>
/// <param name="Yards">how far away it stands</param>
public sealed record EmotePartner(uint Entry, IReadOnlyDictionary<uint, int> EmoteTimes, float Yards);

/// <summary>The creature goes to the closest one of an entry.</summary>
/// <param name="Entry">to whom</param>
/// <param name="Yards">how far away it stops</param>
public readonly record struct AmbientApproach(uint Entry, float Yards);

/// <summary>When the spell hits the creature, it does something.</summary>
/// <param name="Hit">the spell</param>
/// <param name="After">the time from the hit</param>
/// <param name="IsOnCaster">it casts on the one who cast the spell</param>
public readonly record struct SpellAnswer(uint Hit, TimeRange After, bool IsOnCaster = false)
{
    /// <summary>In milliseconds: so soon is at once.</summary>
    private const int AtOnceMs = 500;
    public bool IsAtOnce => After.Max <= AtOnceMs;
}

/// <summary>A spell with its target.</summary>
/// <param name="Spell">the spell</param>
/// <param name="TargetEntry">null = the spell is cast on itself</param>
/// <param name="NeedsTarget">the spell does not find the target on its own</param>
public readonly record struct AmbientSpell(uint Spell, uint? TargetEntry, bool NeedsTarget)
{
    /// <summary>How far away the target was at most, null = not known.</summary>
    public float? TargetYards { get; init; }
    public int SearchDistance => SceneStep.SearchForPartner(TargetYards);
}

/// <summary>A spell, an emote or the end of an aura which comes some time after another action.</summary>
/// <param name="Spell">the spell, 0 = an emote</param>
/// <param name="DelayMs">after the first action</param>
/// <param name="TargetEntry">null = the spell is cast on itself</param>
/// <param name="NeedsTarget">the spell does not find the target on its own</param>
public readonly record struct AmbientFollower(uint Spell, int DelayMs, uint? TargetEntry, bool NeedsTarget)
{
    /// <summary>How far away the target was at most, null = not known.</summary>
    public float? TargetYards { get; init; }
    public int SearchDistance => SceneStep.SearchForPartner(TargetYards);
    /// <summary>null = it is a spell</summary>
    public uint? Emote { get; private init; }
    /// <summary>The creature loses the aura of the spell.</summary>
    public bool EndsAura { get; private init; }
    /// <summary>It comes at a random time of these, and <see cref="DelayMs"/> is the usual one. null = always at that one</summary>
    public TimeRange? Between { get; private init; }
    public static AmbientFollower OfAuraEnd(uint spell, int delayMs, TimeRange? between = null) => new(spell, delayMs, null, false) { EndsAura = true, Between = between };
    public static AmbientFollower OfEmote(uint emote, int delayMs) => new(0, delayMs, null, false) { Emote = emote };
}

public enum SceneStepKind
{
    Talk,
    Emote,
    Sound,
    Cast,
    Move,
    Jump,
    /// <summary>It is at the place at once.</summary>
    Teleport,
    Despawn,
    /// <summary>Only the facing changes, to the target or to the orientation.</summary>
    Turn,
    StandState,
    /// <summary>The emote stays until it is reset.</summary>
    EmoteState,
    /// <summary>An animation of newer clients.</summary>
    AnimKit,
    /// <summary>It stays until it is reset, 0 = none.</summary>
    AnimKitState,
    AddNpcFlags,
    RemoveNpcFlags,
    /// <summary>Who can attack it, and if it can be clicked.</summary>
    AddUnitFlags,
    RemoveUnitFlags,
    /// <summary>0 = back to its own.</summary>
    Faction,
    /// <summary>It becomes another creature, with the name, the look, the faction and the flags of that one.</summary>
    UpdateTemplate,
    /// <summary>The actor summons another one.</summary>
    Summon,
    /// <summary>The player gets the credit for a creature.</summary>
    KillCredit,
    /// <summary>What the quest of the player waits for has happened.</summary>
    CompleteQuest,
    /// <summary>It begins to fight with its target.</summary>
    Attack,
    /// <summary>It loses an aura which it had for as long as it wants.</summary>
    RemoveAura,
    /// <summary>The server goes on with it when no player is near, 0 = not any more. No sniff has it.</summary>
    Active,
    /// <summary>An object appears.</summary>
    SummonObject,
    /// <summary>It takes something else into its hands.</summary>
    Equip,
    /// <summary>The script of the actor makes the player cast a spell.</summary>
    PlayerCast,
    /// <summary>It goes behind the player who summoned it, from then on.</summary>
    Follow
}

/// <summary>In yards per second, as the cores take it: with their gravity it takes as long as in the sniff to fly
/// when the vertical one is the time in the air * gravity / 2. Height in yards.</summary>
public sealed record JumpSpeed(float Horizontal, float Vertical, float Height)
{
    private const float Gravity = 19.29110527f;
    public static readonly JumpSpeed Default = new(10, 10, 100 / (2 * Gravity));

    public static JumpSpeed? Of(float distance, float seconds, float gravity)
    {
        if (seconds <= 0 || gravity <= 0)
            return null;
        // the middle of the way is the top
        return WithHeight(MathF.Round(distance / seconds, 1), gravity * seconds * seconds / 8);
    }

    public static JumpSpeed WithHeight(float horizontal, float height) => new(horizontal, MathF.Round(MathF.Sqrt(2 * Gravity * height), 1), height);

    public static JumpSpeed WithVertical(float horizontal, float vertical) => new(horizontal, vertical, vertical * vertical / (2 * Gravity));
}

/// <summary>A script sends the creature to the closest thing of an entry, and not to a place.</summary>
/// <param name="Target">what it is</param>
/// <param name="Yards">how far away from it the creature stops, null = not known</param>
/// <param name="IsUnseen">the client never knew it</param>
public sealed record SceneGoal(SpellTargetEntry Target, float? Yards, bool IsUnseen)
{
    /// <summary>In yards, from the farthest start of all who go there. null = not known</summary>
    public float? Farthest { get; init; }
    /// <summary>There is only this one, and it stands where all go to: the place is better than a search.</summary>
    public bool IsOnePlace { get; init; }
    /// <summary>In which a script finds it.</summary>
    public int SearchDistance => SceneStep.SearchFor(Farthest);

    /// <returns>null = it goes nowhere</returns>
    public static SceneGoal? Of(VisitedTarget? visited) => visited == null ? null : new SceneGoal(visited.Target, visited.Yards, visited.IsUnseen) { Farthest = visited.Farthest, IsOnePlace = visited.IsOnePlace };

    public static string Describe(SpellTargetEntry target) => $"{(target.Kind == SpellTargetKind.GameObject ? "object" : "creature")} {target.Entry}";
}

public sealed class SceneStep
{
    private long time;

    /// <summary>The same step at other times.</summary>
    public SceneStep At(long newTime, long? appearedAt)
    {
        var copy = (SceneStep)MemberwiseClone();
        copy.time = newTime;
        copy.AppearedAt = appearedAt;
        return copy;
    }

    /// <summary>A line which a creature says to all, a random one of them.</summary>
    /// <param name="entry">of the creature</param>
    /// <param name="lines">in the sniff, the most frequent one first</param>
    public static SceneStep Saying(uint entry, IEnumerable<SniffEvent> lines) => Saying(entry, [.. lines.Select(SpokenLine.Of)]);

    /// <summary>The same with lines which are known already</summary>
    public static SceneStep Saying(uint entry, List<SpokenLine> said)
    {
        var first = said[0];
        return new SceneStep
        {
            Kind = SceneStepKind.Talk, Entry = entry, Time = 0, Text = first.Text, Id = first.Emote, Voice = first.Voice, ChatType = first.ChatType, Language = first.Language, TargetsSelf = true,
            Others = said[1..]
        };
    }

    public required SceneStepKind Kind { get; init; }
    public required uint Entry { get; init; }
    /// <summary>The guid of the creature in the sniff, null = one of the entry.</summary>
    public string? Actor { get; init; }
    /// <summary>When the actor came, null = it was there from the start.</summary>
    public long? AppearedAt { get; set; }
    /// <summary>1, 2... tells the actors of one entry apart.</summary>
    public int Number { get; set; } = 1;
    /// <summary>The spawn of the actor in the database, only when several actors have the entry.</summary>
    public uint? SpawnGuid { get; set; }
    /// <summary>Milliseconds from the start of the scene.</summary>
    public required long Time { get => time; init => time = value; }
    /// <summary>0 = it is from another play.</summary>
    public int Packet { get; init; }
    /// <summary>The spell, the sound, the emote (of a line too: 0 = none), the state, the flags, the faction, the summoned entry, the creature of the credit, the map of a teleport.</summary>
    public uint Id { get; init; }
    public string? Text { get; init; }
    /// <summary>The sound which is a part of the line, 0 = none.</summary>
    public uint Voice { get; init; }
    public int? ChatType { get; init; }
    public int? Language { get; init; }
    /// <summary>What was said instead of the text in other plays: a random one is said.</summary>
    public List<SpokenLine> Others { get; init; } = [];
    public IEnumerable<string> OtherTexts => Others.Select(o => o.Text);
    /// <summary>All texts of the line, the most frequent one first.</summary>
    public IEnumerable<string> Texts => Text == null ? [] : OtherTexts.Prepend(Text);
    /// <summary>All lines, the most frequent one first.</summary>
    public IEnumerable<SpokenLine> Lines => Text == null ? [] : Others.Prepend(new SpokenLine(Text, Id, Voice, ChatType, Language));
    /// <summary>The lines which are not known yet are said instead of it, too.</summary>
    public void AddOthers(IEnumerable<SpokenLine> lines)
    {
        foreach (var line in lines)
            if (!Texts.Contains(line.Text))
                Others.Add(line);
    }

    /// <summary>Of an emote: what it played instead in other plays, a random one is played.</summary>
    public IReadOnlyList<uint> OtherEmotes { get; set; } = [];
    public float[]? Position { get; init; }
    /// <summary>The stand state or the faction before.</summary>
    public uint Previous { get; init; }
    /// <summary>Of a summon: the creature goes away on its own so long after it, null = not known, or the scene despawns it.</summary>
    public int? StaysMs { get; set; }
    /// <summary>How long a script lets a summoned creature stay when the sniff doesn't tell it.</summary>
    public const int UsualStayMs = 300000;
    /// <summary>Of a cast: rather the script of its fights does it than the one of the scene.</summary>
    public bool IsOfFight { get; set; }
    /// <summary>Of the despawn of a vehicle: the player who summoned it got out, <see cref="SceneRides"/>.</summary>
    public bool IsLeftByRider { get; set; }
    /// <summary>Of a despawn: the creature is there again so long after it, null = not soon.</summary>
    public int? RespawnSeconds { get; set; }
    /// <summary>Of an object: the spawn of the database which waits for the script, null = there is none.</summary>
    public uint? ObjectSpawn { get; init; }
    /// <summary>The guid of the summoned creature or object in the sniff.</summary>
    public string? SummonedActor { get; init; }
    /// <summary>It appeared, but the sniff doesn't tell that somebody summoned it: it can be a respawn.</summary>
    public bool IsSummonerUnknown { get; init; }
    /// <summary>With an unknown summoner: neither a spawn of the database nor a spell explains it, so a script has to summon it.</summary>
    public bool NeedsSummon { get; set; }
    /// <summary>The number of the summoned creature, 0 = it is no actor.</summary>
    public int SummonedNumber { get; set; }
    /// <summary>What it holds from now on.</summary>
    public EquipmentItems? Equipment { get; init; }
    /// <summary>It is what it held when it came in sight.</summary>
    public bool IsUsualEquipment { get; init; }
    /// <summary>The facing after a move or a turn.</summary>
    public float? Orientation { get; init; }
    /// <summary>Of a jump, null = the sniff doesn't tell.</summary>
    public JumpSpeed? Jump { get; init; }
    /// <summary>Of a move which does not go straight to the position, null = it does.</summary>
    public SceneRoute? Route { get; init; }
    /// <summary>Of a move which goes straight, or nearly so.</summary>
    public SceneRoute? StraightWay { get; init; }

    /// <summary>What the points of a drafted path do not tell. Every core turns the creature at the end of a path in another way.</summary>
    public string FacingAfterPath => (Route ?? StraightWay) != null && Orientation is { } facing ? $". It ends with the facing {facing:0.##}, and a path has none: check that the draft turns the creature when it is there" : "";
    /// <summary>The actor waits for this death, null = it only waits some time. The writer of the draft has to tell what it does with it.</summary>
    public SceneDeath? After { get; set; }
    /// <summary>It comes with this death, or the actor waits for it, but only the dead one can tell it. Only for a writer with <see cref="ISniffScriptDraftWriter.TellsDeaths"/>.</summary>
    public ToldDeath? Told { get; set; }
    /// <summary>The answer to this hit, null = it comes on its own. The writer of the draft has to tell what it does with it.</summary>
    public SceneHit? Hit { get; set; }
    /// <summary>The first step of an actor which a spell summons, and which does it each time when it is summoned.</summary>
    public bool StartsWithSummon { get; set; }
    /// <summary>A player steers the actor then: its script has to go on in spite of it.</summary>
    public bool WhileControlled { get; set; }
    /// <summary>Of a move: straight up, or as the first one of an actor to where it looked. null = it goes somewhere else.</summary>
    public RelativeMove? Relative { get; init; }
    /// <summary>Of a move: the position is an offset from the ship, elevator or vehicle which carries it.</summary>
    public bool OnTransport { get; init; }
    /// <summary>Of a move: it ends in the point where the player stands. The position is only the one of this play.</summary>
    public bool ToPlayer { get; init; }
    /// <summary>Of a move: it goes to such a thing, of a turn: it turns to it. The position is only the one of this play. null = it does not.</summary>
    public SceneGoal? Goal { get; init; }
    /// <summary>Of a move: back to the place of the creature.</summary>
    public bool ToHome { get; init; }
    /// <summary>Of the last cast: when its aura ends the creature begins again. null = it does not.</summary>
    public SceneRest? Rest { get; set; }
    /// <summary>A core with such a step can draft it without a place.</summary>
    public bool NeedsNoPlace => Relative != null && Orientation == null;
    /// <summary>Of a move: from where to where it goes in a straight line, in yards. null = not known.</summary>
    public float? Distance { get; init; }
    /// <summary>Of a move: how much higher it ends, in yards. null = not known.</summary>
    public float? Rise { get; init; }
    /// <summary>How long a move takes.</summary>
    public int MovesMs { get; init; }
    /// <summary>What comes next waits until it is there: the others of its entry start somewhere else, so their way takes another time.</summary>
    public bool WaitsForArrival { get; set; }
    /// <summary>How long it stands on the way of a move, e.g. to fight. A part of <see cref="MovesMs"/>.</summary>
    public int PausesMs { get; init; }
    /// <summary>Of a summon: see <see cref="SceneStepKind.Active"/>.</summary>
    public bool SummonsActive { get; set; }
    /// <summary>A move faster than a walk.</summary>
    public bool Runs { get; init; }
    public bool TargetsSelf { get; init; }
    public uint? TargetEntry { get; init; }
    public bool TargetsPlayer { get; init; }
    /// <summary>How far away from the main actor it is done, in yards. null = not known, or it is the main actor.</summary>
    public float? FromMain { get; set; }
    /// <summary>The same until all actors came to their last places.</summary>
    public float? FromMainAtEnd { get; set; }

    /// <summary>A usual one, or a longer one when the actor was farther away.</summary>
    public int SearchDistance => SearchFor(FromMain);
    /// <summary>How far away its target is, in yards. null = not known, or it has none.</summary>
    public float? ToTarget { get; set; }
    /// <summary>The same as <see cref="SearchDistance"/>, for the actor who looks for its target.</summary>
    public int TargetSearchDistance => SearchFor(ToTarget);

    /// <summary>In which a script looks for a target.</summary>
    /// <param name="distance">null = not known</param>
    internal static int SearchFor(float? distance) => distance is { } yards ? Math.Max(UsualSearch, (int)MathF.Ceiling(yards / SearchStep + 1) * SearchStep) : UsualSearch;
    /// <summary>The same, for what is done again and again: who only has a partner a few yards away has to leave the ones farther away alone.</summary>
    internal static int SearchForPartner(float? distance) => distance <= PartnerYards ? PartnerSearch : SearchFor(distance);
    private const int PartnerYards = 8, PartnerSearch = 10;
    public const int UsualSearch = 50;
    private const int SearchStep = 10;
}

/// <summary>How often the scene is played, in milliseconds between the starts.</summary>
public sealed record SceneRepeat(int Min, int Max);

/// <summary>Writes a draft in the script system of the core. The result is the input of its MCP update tool.</summary>
[NonUniqueProvider]
public interface ISniffScriptDraftWriter
{
    /// <summary>It writes moves without a place, see <see cref="SceneStep.NeedsNoPlace"/>.</summary>
    bool CanWalkAhead { get; }

    /// <summary>It writes <see cref="AmbientAction.OrPartner"/>.</summary>
    bool PlaysEmotesOfPartner { get; }

    /// <summary>The script of a dead actor lets others go on, see <see cref="SceneStep.Told"/>.</summary>
    bool TellsDeaths { get; }

    /// <summary>The script of a summoner hears about the death, see <see cref="SceneStep.After"/>.</summary>
    bool TellsDeathsOfSummons { get; }
    /// <summary>A quest waits for a script because of <see cref="WDE.Common.Database.QuestFlags"/> of its template. false = because of its special flags.</summary>
    bool HasEventInQuestFlags { get; }

    Task<IReadOnlyList<SniffScriptDraft>> Combat(uint entry, IReadOnlyList<CombatSpell> spells, IReadOnlyList<CombatLine> lines, List<string> notes);

    /// <summary>How the scripts of the database cast these spells in combat.</summary>
    Task<ILookup<uint, CombatPrecedent>> PrecedentsOf(IReadOnlyCollection<uint> spells);

    Task<IReadOnlyList<SniffScriptDraft>> Ambient(uint entry, IReadOnlyList<AmbientAction> actions, List<string> notes);

    /// <summary>What the actors do, with the pauses between the steps. A scene which repeats is started by a timer, else the
    /// trigger is the one seen in the sniff, or left to the author. What is missing in the draft is added to the notes.
    /// 'before' are the drafts of another part of the scene: their ids are in use.</summary>
    Task<IReadOnlyList<SniffScriptDraft>> Scene(uint mainEntry, IReadOnlyList<SceneStep> steps, SceneRepeat? repeat, SceneTrigger? trigger, List<string> notes, IReadOnlyList<SniffScriptDraft>? before = null);

    /// <summary>What creatures of an entry do at the stops of the paths which they walk on their own.</summary>
    /// <returns>empty = they have scripts for it already</returns>
    Task<IReadOnlyList<SniffScriptDraft>> AtStops(uint entry, IReadOnlyList<PathWithStops> paths, List<string> notes);

    /// <summary>Where the creature looks while it waits at a point, and how long it waits: the path does it without a script.</summary>
    SniffScriptDraft ChangePoint(SpawnPath path, uint point, PathPointChange change);
}
