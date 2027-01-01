using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.Common.Services.Mcp;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Drafts.Models;
using WDE.PacketViewer.Extraction.Verification;

namespace WDE.PacketViewer.Test.Extraction;

public class SpellListWriterTests
{
    private const uint Creature = 7, Bolt = 100, Shield = 200, Heal = 300, OnlyForScripts = 400;
    private const long FirstList = 701;

    private static IDbcSpellService Spells()
    {
        var spells = Substitute.For<IDbcSpellService>();
        spells.Exists(default).ReturnsForAnyArgs(true);
        spells.SpellCount.Returns(4);
        spells.GetName(default).ReturnsForAnyArgs(c => $"S{c.Arg<uint>()}");
        spells.GetAttributes<SpellAttr1>(OnlyForScripts).Returns(SpellAttr1.NoAutoCastAi);
        spells.GetSpellCastingTime(Bolt).Returns(TimeSpan.FromSeconds(3));
        spells.GetSpellDuration(Shield).Returns(TimeSpan.FromSeconds(30));
        spells.GetSpellRange(Bolt).Returns(new SpellRange(0, 30));
        return spells;
    }

    private static NativeDrafts Move(EventAiEvent[] events, NativeRequest? request = null)
    {
        var lists = new MangosSpellLists(DispatchProxy.Create<IMySqlExecutor, MangosScriptDraftWriterTests.NoRows>());
        return new SpellListWriter(lists, Spells(), "Mage").Move(request ?? new NativeRequest(Creature, false), [MangosDrafts.EventAi(Creature, events)]).Result;
    }

    private static EventAiEvent Cast(EventAiEventType id, uint spell, EventAiTarget target, ScriptParameters times, EventAiCastFlags flags = EventAiCastFlags.None) => new()
    {
        Id = id, Flags = EventAiEventFlags.Repeatable | EventAiEventFlags.CombatAction, Params = times, Actions = [new EventAiAction(EventAiActionType.Cast, [spell, (long)target, (long)flags])]
    };

    private static EventAiEvent Timer(uint spell, EventAiTarget target = EventAiTarget.Victim, EventAiCastFlags flags = EventAiCastFlags.None, int repeatMin = 3000) =>
        Cast(EventAiEventType.TimerInCombat, spell, target, [1000, 2000, repeatMin, repeatMin + 1000], flags);

    private static IReadOnlyList<CreatureSpellListRow> Rows(NativeDrafts drafts) => ScriptDrafts.Of(drafts.Drafts).RowsOf<CreatureSpellListRow>(CreatureSpellListRow.Table).ToList();
    private static bool HasScript(NativeDrafts drafts) => drafts.Drafts.Any(d => d.Tool == ScriptTools.EventAiUpdate);

    [Test]
    public void ATimerIsAPositionOfANewList()
    {
        var native = Move([Timer(Bolt)]);
        Assert.That(Rows(native).Single(), Is.EqualTo(new CreatureSpellListRow
        {
            Id = FirstList, Position = 1, SpellId = Bolt, TargetId = SpellListTarget.Victim, InitialMin = 1000, InitialMax = 2000, RepeatMin = 3000, RepeatMax = 4000, Comments = "Mage - S100 - current"
        }));
        Assert.That(HasScript(native), Is.False, "nothing is left for a script");
        var update = ScriptDrafts.Of(native.Drafts).UpdatesOf(MangosSpellLists.CreatureTemplate).Single();
        Assert.That(update.Fields[MangosSpellLists.SpellList], Is.EqualTo(FirstList));
        Assert.That(native.PlaceOf(0), Is.EqualTo(new ScriptPlace(ScriptPart.SpellList, 1)));
    }

    [TestCase(EventAiTarget.Random, true, false)]
    [TestCase(EventAiTarget.Random, false, true)]
    [TestCase(EventAiTarget.Victim, true, true)]
    public void AListHasNoRandomCreatures(EventAiTarget target, bool hitCreatures, bool isListed)
    {
        var native = Move([Timer(Bolt, target)], new NativeRequest(Creature, false) { SpellsOnCreatures = hitCreatures ? new HashSet<uint> { Bolt } : null });
        Assert.That((Rows(native).Count > 0, HasScript(native)), Is.EqualTo((isListed, !isListed)));
    }

    /// <summary>E.g. a guard which fights undead, and which nobody saw casting its fear.</summary>
    [Test]
    public void WhoFightsCreaturesKeepsItsRandomTargetsInTheScript()
    {
        var native = Move([Timer(Bolt, EventAiTarget.RandomNotTop), Timer(Shield)], new NativeRequest(Creature, false) { SpellsOnCreatures = new HashSet<uint> { Shield } });
        Assert.That(Rows(native).Single().SpellId, Is.EqualTo(Shield));
        Assert.That(HasScript(native));
    }

    [Test]
    public void TheScriptKeepsWhatAListCannotDo()
    {
        var says = Timer(Shield) with { Actions = [.. Timer(Shield).Actions!, new EventAiAction(EventAiActionType.Text, [1])] };
        EventAiEvent[] onlyInScripts =
        [
            says, Timer(OnlyForScripts), Timer(Shield) with { Chance = 50 }, Timer(Shield) with { PhaseMask = 1 }, Timer(Shield) with { Flags = EventAiEventFlags.Repeatable | EventAiEventFlags.Difficulty1 },
            Timer(Shield) with { Flags = EventAiEventFlags.CombatAction }, Timer(Shield, flags: EventAiCastFlags.Triggered), Cast(EventAiEventType.Health, Shield, EventAiTarget.Self, [30, 0, 5000, 6000])
        ];
        foreach (var e in onlyInScripts)
        {
            var native = Move([e, Timer(Bolt)]);
            Assert.That(Rows(native).Single().SpellId, Is.EqualTo(Bolt));
            Assert.That(HasScript(native));
            Assert.That(native.PlaceOf(0), Is.EqualTo(new ScriptPlace(ScriptPart.Event, 0)));
        }
    }

    [TestCase(EventAiTarget.Self, EventAiCastFlags.None, 3000, SpellListTarget.Self)]
    [TestCase(EventAiTarget.Self, EventAiCastFlags.AuraNotPresent, 30000, SpellListTarget.Self, Description = "the aura is over then")]
    [TestCase(EventAiTarget.Self, EventAiCastFlags.AuraNotPresent, 3000, null)]
    [TestCase(EventAiTarget.Victim, EventAiCastFlags.AuraNotPresent, 3000, SpellListTarget.VictimWithoutAura)]
    [TestCase(EventAiTarget.Random, EventAiCastFlags.None, 3000, SpellListTarget.RandomPlayer)]
    [TestCase(EventAiTarget.RandomNotTop, EventAiCastFlags.PlayerOnly, 3000, SpellListTarget.RandomPlayerNotTop)]
    public void TheTargetIsOneOfTheLists(EventAiTarget target, EventAiCastFlags flags, int repeat, SpellListTarget? expected) =>
        Assert.That(Rows(Move([Timer(Shield, target, flags, repeat)])).SingleOrDefault()?.TargetId, Is.EqualTo(expected));

    [TestCase(EventAiEventType.FriendlyHealth, 50, 40, 1, SpellListTarget.FriendLost50)]
    [TestCase(EventAiEventType.FriendlyHealth, 35, 40, 1, null, Description = "there is no target for so much")]
    [TestCase(EventAiEventType.FriendlyMissingBuff, (int)Heal, 40, 0, SpellListTarget.FriendWithoutBuff)]
    public void FriendsAreTargetsToo(EventAiEventType id, int first, int distance, int isPercent, SpellListTarget? expected) =>
        Assert.That(Rows(Move([Cast(id, Heal, EventAiTarget.EventTarget, [first, distance, 5000, 6000, isPercent])])).SingleOrDefault()?.TargetId, Is.EqualTo(expected));

    [TestCase(0, SpellListTarget.Victim)]
    [TestCase(5, SpellListTarget.VictimNotInMelee)]
    [TestCase(12, null)]
    public void TheSpellItselfKnowsHowFarItReaches(int from, SpellListTarget? expected) =>
        Assert.That(Rows(Move([Cast(EventAiEventType.Range, Bolt, EventAiTarget.Victim, [from, 30, 3000, 4000])])).SingleOrDefault()?.TargetId, Is.EqualTo(expected));

    [Test]
    public void TheMainSpellOfACasterComesLastAndByChance()
    {
        var native = Move([Cast(EventAiEventType.Range, Bolt, EventAiTarget.Victim, [0, 30, 3000, 3500], EventAiCastFlags.MainSpell), Timer(Shield), RangedMode]);
        Assert.That(Rows(native).Select(r => r.SpellId), Is.EqualTo(new[] { Shield, Bolt }));
        var bolt = Rows(native)[1];
        Assert.That((bolt.Flags, bolt.RepeatMin, bolt.RepeatMax), Is.EqualTo((SpellListFlags.RangedAction, 0, 0)));
        Assert.That(ScriptDrafts.Of(native.Drafts).RowsOf<CreatureSpellListEntryRow>(CreatureSpellListEntryRow.Table).Single().ChanceRangedAttack, Is.GreaterThan(0), "without it the server skips the spell");
        Assert.That((native.PlaceOf(0).Index, native.PlaceOf(1).Index), Is.EqualTo((2, 1)));
    }

    private static readonly EventAiEvent RangedMode = new() { Id = EventAiEventType.Spawned, Actions = [new EventAiAction(EventAiActionType.SetRangedMode, [2, 30])] };

    [TestCase(9000, true, SpellListFlags.RangedAction, Description = "sometimes much later: the chance alone would cast it all the time")]
    [TestCase(3500, false, SpellListFlags.None, Description = "without the ranged mode the server halves the chance")]
    public void AMainSpellWithItsOwnPauses(int repeatMax, bool hasRangedMode, SpellListFlags flags)
    {
        var shoot = Cast(EventAiEventType.Range, Bolt, EventAiTarget.Victim, [0, 30, 3000, repeatMax], EventAiCastFlags.MainSpell);
        var bolt = Rows(Move(hasRangedMode ? [shoot, RangedMode] : [shoot])).Single();
        Assert.That((bolt.Flags, bolt.RepeatMin, bolt.RepeatMax), Is.EqualTo((flags, 3000, repeatMax)));
    }

    [Test]
    public void OnlyAReasonMovesTheTimersOfTheUser()
    {
        EventAiEvent[] events = [Timer(Bolt), Timer(Shield), Cast(EventAiEventType.Aggro, Heal, EventAiTarget.Self, [])];
        Assert.That(Rows(Move(events, new NativeRequest(Creature, true, false, new HashSet<int> { 2 }))), Is.Empty, "the timers are right");
        var native = Move(events, new NativeRequest(Creature, true, false, new HashSet<int> { 1 }));
        Assert.That(Rows(native), Has.Count.EqualTo(2));
        Assert.That(native.Notes.Single(), Does.Contain("S100").And.Not.Contain("S200"));
    }

    [Test]
    public void AnEmptyScriptReplacesTheOneOfTheUser() => Assert.That(HasScript(Move([Timer(Bolt)], new NativeRequest(Creature, true))));

    /// <summary>A list which casts <see cref="Bolt"/> and <see cref="Heal"/>.</summary>
    private static IMySqlExecutor ExistingList(int users = 1, int rangedChance = 0, bool hasUnused = false)
    {
        static object[] Row(int position, uint spell, params object[] more) => [500L, position, spell, 0, -1, 1, 0, 100, 0, 1000, 2000, 3000, 4000, .. more];
        var executor = Substitute.For<IMySqlExecutor>();
        executor.ExecuteSelectSql(default!).ReturnsForAnyArgs(call => call.Arg<string>() switch
        {
            var sql when sql.Contains("NOT IN") => hasUnused ? DbScriptSceneReaderTests.Table([905L, 3, Shield, 0, -1, 0, 0, 100, 0, 0, 0, 15000, 16000]) : EmptyDatabaseSelectResult.Instance,
            var sql when sql.Contains("JOIN") => DbScriptSceneReaderTests.Table(Row(1, Bolt, 9u), Row(2, Heal, 9u)),
            var sql when sql.StartsWith("SELECT `SpellList`") => DbScriptSceneReaderTests.Table([500L]),
            var sql when sql.StartsWith("SELECT COUNT") => DbScriptSceneReaderTests.Table([users]),
            var sql when sql.StartsWith("SELECT `ChanceRangedAttack`") => DbScriptSceneReaderTests.Table([rangedChance]),
            var sql when sql.StartsWith("SELECT l.") => DbScriptSceneReaderTests.Table(Row(1, Bolt), Row(4, Heal)),
            _ => EmptyDatabaseSelectResult.Instance
        });
        return executor;
    }

    private static NativeDrafts MoveToExisting(IMySqlExecutor executor, EventAiEvent[] events, params int[] changed) =>
        new SpellListWriter(new MangosSpellLists(executor), Spells(), "Mage").Move(new NativeRequest(Creature, true, false, changed.ToHashSet()), [MangosDrafts.EventAi(Creature, events)]).Result;

    [Test]
    public void AnExistingListIsCorrectedPositionByPosition()
    {
        var native = MoveToExisting(ExistingList(), [Timer(Bolt, repeatMin: 9000), Timer(Shield)], 0, 1);
        var drafts = ScriptDrafts.Of(native.Drafts);
        var update = drafts.UpdatesOf(CreatureSpellListRow.Table).Single();
        Assert.That(update.Key, Is.EqualTo(new long[] { 500, 1 }));
        Assert.That(update.Fields, Is.EquivalentTo(new Dictionary<string, long> { ["RepeatMin"] = 9000, ["RepeatMax"] = 10000 }), "only what is different");
        Assert.That(Rows(native).Select(r => (r.Id, r.Position, r.SpellId)), Is.EqualTo(new[] { (500L, 5, Shield) }), "after the last one");
        Assert.That(drafts.UpdatesOf(MangosSpellLists.CreatureTemplate), Is.Empty);
        Assert.That(drafts.RowsOf<CreatureSpellListEntryRow>(CreatureSpellListEntryRow.Table), Is.Empty);
        Assert.That(native.Notes, Is.Empty);
    }

    [TestCase(0, true)]
    [TestCase(75, false)]
    public void AMainSpellNeedsTheChanceOfTheList(int chance, bool isSet) =>
        Assert.That(ScriptDrafts.Of(MoveToExisting(ExistingList(rangedChance: chance), [Timer(Shield, flags: EventAiCastFlags.MainSpell), RangedMode], 0).Drafts).UpdatesOf(CreatureSpellListEntryRow.Table).Any(), Is.EqualTo(isSet));

    [Test]
    public void TheUserIsToldWhoElseCastsFromTheList() => Assert.That(MoveToExisting(ExistingList(users: 3), [Timer(Shield)], 0).Notes.Single(), Does.Contain("3 creatures"));

    [Test]
    public void AListWhichNobodyUsesIsTold() =>
        Assert.That(MoveToExisting(ExistingList(hasUnused: true), [Timer(Shield)], 0).Notes.Single(), Does.Contain("spell list 905").And.Contain("every 15 - 16 s"));

    [Test]
    public async Task OthersWhoCastFromListsArePrecedents()
    {
        var casts = await new MangosSpellLists(ExistingList()).CastersOf([Bolt, Heal]);
        Assert.That(casts.Select(c => (c.Entry, c.Cast.Spell, c.Cast.Cast, c.Cast.RepeatMin)), Is.EqualTo(new[] { (9u, Bolt, CombatCast.Timed, 3000), (9u, Heal, CombatCast.Timed, 3000) }));
    }

    [Test]
    public void TwoTimersOfOneSpellStayInTheScript() => Assert.That(Rows(Move([Timer(Bolt), Timer(Bolt, EventAiTarget.Random), Timer(Shield)])).Select(r => r.SpellId), Is.EqualTo(new[] { Shield }));

    [TestCase(0, 0, SpellListTarget.Victim, EventAiEventType.Range, Description = "as soon as it reaches its enemy")]
    [TestCase(0, 0, SpellListTarget.VictimNotInMelee, EventAiEventType.Range)]
    [TestCase(1000, 2000, SpellListTarget.Victim, EventAiEventType.TimerInCombat)]
    [TestCase(0, 0, SpellListTarget.Self, EventAiEventType.TimerInCombat)]
    [TestCase(0, 0, SpellListTarget.FriendLost50, null)]
    public void ARowIsTheSameEventAgain(int firstMin, int firstMax, SpellListTarget target, EventAiEventType? expected)
    {
        var row = new CreatureSpellListRow { Id = FirstList, Position = 1, SpellId = Bolt, TargetId = target, InitialMin = firstMin, InitialMax = firstMax, RepeatMin = 3000, RepeatMax = 4000, Comments = "" };
        var e = SpellListSpells.AsEvent(row);
        Assert.That(e?.Id, Is.EqualTo(expected));
        if (e != null)
            Assert.That(Rows(Move([e])).Single() with { Comments = "" }, Is.EqualTo(row));
    }

    [Test]
    public async Task TheReaderFindsTheListOfTheDraft()
    {
        var list = await new MangosSpellLists(DispatchProxy.Create<IMySqlExecutor, MangosScriptDraftWriterTests.NoRows>()).Find(Creature, ScriptDrafts.Of(Move([Timer(Bolt, EventAiTarget.Random)]).Drafts));
        Assert.That(list!.Id, Is.EqualTo(FirstList));
        var cast = SpellListSpells.Read(list.Rows.Single())!;
        Assert.That((cast.Target, cast.FirstMin, cast.RepeatMax), Is.EqualTo((CombatTarget.RandomEnemy, 1000, 4000)));
    }
}
