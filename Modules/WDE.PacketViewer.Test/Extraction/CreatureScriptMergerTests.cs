using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using WDE.Common.Services.Mcp;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Drafts.Models;
using WDE.PacketViewer.Extraction.Verification;

namespace WDE.PacketViewer.Test.Extraction;

public class CreatureScriptMergerTests
{
    private const uint Entry = 7, Bolt = 100, Shield = 200, Heal = 300;

    private static ScriptedCreature Script(params (int e, uint spell)[] casts)
    {
        var script = new ScriptedCreature { Origin = ScriptOrigin.Database, Events = casts.Length == 0 ? 0 : casts.Max(c => c.e) + 1 };
        foreach (var (e, spell) in casts)
            script.Casts.Add(new ScriptedCast(new ScriptPlace(ScriptPart.Event, e), 100, spell, null));
        return script;
    }

    private static CreatureVerification Check(params (ScriptPlace place, VerificationResult result)[] checks) => new()
    {
        Confirmed = 0, Plausible = 0, WithReservation = 0, NotCompared = 0, Origin = ScriptOrigin.Database, Events = 1, Fights = 5, Deaths = 0, Score = 0, Missing = [], Notes = [],
        Checks = [.. checks.Select(c => new ScriptCheck { Place = c.place, What = "casts", Result = c.result, Why = "why" })]
    };

    private static ScriptPlace Event(int index) => new(ScriptPart.Event, index);

    private static string Taken(MergePlan plan) => string.Join(" ", plan.Taken.Select(t => $"{t.Draft}->{t.InsteadOf?.ToString() ?? "new"}"));

    [Test]
    public void OnlyWhatIsWrongOrMissingIsTaken()
    {
        var plan = CreatureScriptMerger.Plan(Script((0, Bolt), (1, Shield)), Check((Event(0), VerificationResult.Confirmed), (Event(1), VerificationResult.Differs)), Script((0, Bolt), (1, Shield), (2, Heal)));
        Assert.That(Taken(plan), Is.EqualTo("1->1 2->new"));
        Assert.That(plan.Notes, Is.Empty);
    }

    [TestCase(true, "0->0", Description = "the draft plays the emotes which were seen")]
    [TestCase(false, "")]
    public void EmotesWhichNobodySawAreReplaced(bool hasOthers, string taken)
    {
        static ScriptedCreature Playing(uint emote) => new()
        {
            Origin = ScriptOrigin.Database, Events = 1,
            Ambient = { new ScriptedAmbient(Event(0), new AmbientAction { Kind = AmbientKind.Emotes, Emotes = [emote], RepeatMin = 4000, RepeatMax = 8000 }, true) }
        };
        var plan = CreatureScriptMerger.Plan(Playing(1), Check((Event(0), VerificationResult.NotSeen)), hasOthers ? Playing(396) : Script());
        Assert.That(Taken(plan), Is.EqualTo(taken));
        Assert.That(plan.Notes, Has.Count.EqualTo(hasOthers ? 0 : 1));
    }

    [TestCase(DeadEventReason.NoPhases, "0->0")]
    [TestCase(DeadEventReason.Phase, "")]
    [TestCase(DeadEventReason.DebugOnly, "")]
    public void AnEventIsOnlyCorrectedWhenItRunsThen(DeadEventReason reason, string taken)
    {
        var script = Script((0, Bolt));
        script.EventsWhichNeverRun[0] = reason;
        var plan = CreatureScriptMerger.Plan(script, Check((Event(0), VerificationResult.Differs)), Script((0, Bolt)));
        Assert.That(Taken(plan), Is.EqualTo(taken));
        Assert.That(plan.Notes, Has.Count.EqualTo(taken == "" ? 1 : 0));
    }

    /// <summary>The script casts the effect of the spell which was seen.</summary>
    [Test]
    public void TheSpellForWhichAnotherStandsIsNotAdded()
    {
        var check = Check((Event(0), VerificationResult.CantTell));
        check = check with { Checks = [check.Checks[0] with { RightSpell = Shield }] };
        Assert.That(CreatureScriptMerger.Plan(Script((0, Bolt)), check, Script((0, Shield))).IsEmpty);
    }

    [TestCase(1, 14, "")]
    [TestCase(1, 5, "1->new")]
    [TestCase(2, 14, "1->new")]
    public void OneCastInManyFightsIsOnlyTold(int casts, int fights, string taken)
    {
        var check = Check((Event(0), VerificationResult.Confirmed)) with
        {
            Fights = fights, Missing = [new MissingInScript { What = "casts Shield", Spell = Shield, Seen = new SeenTimes { Count = casts } }]
        };
        var plan = CreatureScriptMerger.Plan(Script((0, Bolt)), check, Script((0, Bolt), (1, Shield)));
        Assert.That(Taken(plan), Is.EqualTo(taken));
        Assert.That(plan.Notes, Has.Count.EqualTo(taken == "" ? 1 : 0));
    }

    [Test]
    public void OneCastWhichAnswersAHitIsTaken()
    {
        var check = Check((Event(0), VerificationResult.Confirmed)) with
        {
            Fights = 29, Missing = [new MissingInScript { What = "casts Shield", Spell = Shield, Seen = new SeenTimes { Count = 1 } }]
        };
        var draft = Script((0, Bolt), (1, Shield));
        draft.Casts[1] = draft.Casts[1] with { Answers = new SpellAnswer(Heal, new TimeRange(1000, 1500)) };
        var plan = CreatureScriptMerger.Plan(Script((0, Bolt)), check, draft);
        Assert.That(Taken(plan), Is.EqualTo("1->new"));
        Assert.That(plan.Notes, Is.Empty);
    }

    [TestCase(CombatCast.LowHealth, 0, "", Description = "nobody saw when the fight began")]
    [TestCase(CombatCast.LowHealth, 1, "0->0")]
    [TestCase(CombatCast.Timed, 1, "", Description = "from 6 to 28 s would be any time")]
    [TestCase(CombatCast.Timed, 1, "", 5000, Description = "it is late, and the other fights had none")]
    [TestCase(CombatCast.Timed, 2, "0->0")]
    public void OneCastDoesNotTellNewTimes(CombatCast cast, int first, string taken, int firstMax = 28000)
    {
        var script = new ScriptedCreature { Origin = ScriptOrigin.Database, Events = 1 };
        script.Casts.Add(new ScriptedCast(Event(0), 100, Bolt, new CombatSpell { Spell = Bolt, Cast = cast, FirstMin = firstMax / 2, FirstMax = firstMax }));
        var check = Check((Event(0), VerificationResult.Differs));
        check = check with { Checks = [check.Checks[0] with { Faults = firstMax < 6000 ? ScriptFaults.FirstTime | ScriptFaults.Chance : ScriptFaults.FirstTime, Seen = new SeenTimes { Count = Math.Max(1, first), FirstCount = first, First = SeenRange.Of([6000]) } }] };
        Assert.That(Taken(CreatureScriptMerger.Plan(script, check, Script((0, Bolt)))), Is.EqualTo(taken));
    }

    [Test]
    public void TheSpellComesInsteadOfItsCredit()
    {
        var script = Script((0, Bolt));
        script.Credits.Add(new ScriptedCredit(Event(1), 9));
        var check = Check((Event(0), VerificationResult.Confirmed), (Event(1), VerificationResult.Differs));
        check = check with { Checks = [check.Checks[0], check.Checks[1] with { RightSpell = Shield, Faults = ScriptFaults.Action }] };
        Assert.That(Taken(CreatureScriptMerger.Plan(script, check, Script((0, Shield)))), Is.EqualTo("0->1"));
    }

    /// <summary>The script casts the effect of the spell in one event, and the spell itself in another one.</summary>
    [Test]
    public void TheRightSpellIsNotCastTwice()
    {
        var check = Check((Event(0), VerificationResult.Differs), (Event(1), VerificationResult.Confirmed));
        check = check with { Checks = [check.Checks[0] with { RightSpell = Shield, Faults = ScriptFaults.Action }, check.Checks[1]] };
        var plan = CreatureScriptMerger.Plan(Script((0, Bolt), (1, Shield)), check, Script((0, Shield)));
        Assert.That(plan.Taken, Is.Empty);
        Assert.That(plan.Notes.Single(), Does.Contain("has to go"));
    }

    [Test]
    public void AnEventWithSeveralSpellsIsLeftToTheAuthor()
    {
        var plan = CreatureScriptMerger.Plan(Script((0, Bolt), (0, Shield)), Check((Event(0), VerificationResult.Differs)), Script((0, Bolt), (1, Shield)));
        Assert.That(plan.IsEmpty);
        Assert.That(plan.Notes.Single(), Does.Contain("by hand"));
    }

    [Test]
    public void AnEventWhichDoesMoreIsLeftToTheAuthor()
    {
        var script = Script((0, Bolt));
        script.EventsWithMore.Add(0);
        var plan = CreatureScriptMerger.Plan(script, Check((Event(0), VerificationResult.Differs)), Script((0, Bolt)));
        Assert.That(plan.IsEmpty);
        Assert.That(plan.Notes.Single(), Does.Contain("by hand"));
    }

    [Test]
    public void WhatAStartedScriptCastsIsNotAdded()
    {
        var script = Script((0, Bolt));
        script.Auras.Add(Shield);
        Assert.That(CreatureScriptMerger.Plan(script, Check(), Script((0, Shield))).IsEmpty);
    }

    [TestCase(true, "")]
    [TestCase(false, "0->new")]
    public void ATimerInAndOutOfFightsIsNotDoubled(bool alsoInFights, string expected)
    {
        var script = new ScriptedCreature { Origin = ScriptOrigin.Database, Events = 1 };
        script.Ambient.Add(new ScriptedAmbient(Event(0), new AmbientAction { Kind = AmbientKind.Spell, Spell = Bolt, RepeatMin = 30000, RepeatMax = 60000 }, true) { AlsoInFights = alsoInFights });
        Assert.That(Taken(CreatureScriptMerger.Plan(script, Check((Event(0), VerificationResult.CantTell)), Script((0, Bolt)))), Is.EqualTo(expected));
    }

    [TestCase(false, "0->new")]
    [TestCase(true, "")]
    public void AnEventWhichStartsListsWithNewSpellsIsAdded(bool isKnown, string expected)
    {
        var draft = new ScriptedCreature { Origin = ScriptOrigin.Draft, Events = 1 };
        draft.StartedBy(Event(0)).Casts.Add(Shield);
        var script = isKnown ? Script((0, Bolt), (1, Shield)) : Script((0, Bolt));
        Assert.That(Taken(CreatureScriptMerger.Plan(script, Check(), draft)), Is.EqualTo(expected));
    }

    [Test]
    public void ALineOfAStartedScriptIsNotAdded()
    {
        static ScriptedCreature Saying(string text)
        {
            var draft = new ScriptedCreature { Origin = ScriptOrigin.Draft, Events = 1 };
            draft.Lines.Add(new ScriptedLine(Event(0), 100, CombatCast.Spawn, [text]));
            return draft;
        }

        var script = Script((0, Bolt));
        script.StartedBy(new ScriptPlace(ScriptPart.Event, 0)).Lines.Add("The feast has arrived!");
        Assert.That(CreatureScriptMerger.Plan(script, Check(), Saying("The feast has arrived!")).IsEmpty);
        Assert.That(Taken(CreatureScriptMerger.Plan(script, Check(), Saying("DIE!"))), Is.EqualTo("0->new"));
    }

    [TestCase("Ouch!", "", Description = "the list says others at this moment")]
    [TestCase("No!", "0->new")]
    public void ANewTextOfARandomLineIsNoNewEvent(string known, string taken)
    {
        var draft = new ScriptedCreature { Origin = ScriptOrigin.Draft, Events = 1 };
        draft.Lines.Add(new ScriptedLine(Event(0), 100, null, ["Ouch!", "Dat hurt!"]) { Hit = Bolt });
        var script = Script((0, Shield));
        script.StartedBy(Event(0)).Lines.Add(known);
        var plan = CreatureScriptMerger.Plan(script, Check(), draft);
        Assert.That(Taken(plan), Is.EqualTo(taken));
        Assert.That(plan.Notes.Any(note => note.Contains("Dat hurt!")), Is.EqualTo(taken.Length == 0));
    }

    [TestCase(VerificationResult.Confirmed, "")]
    [TestCase(VerificationResult.Differs, "0->new")]
    public void TheDraftCorrectsThePositionOfTheSpellList(VerificationResult result, string taken)
    {
        var script = Script();
        script.Casts.Add(new ScriptedCast(new ScriptPlace(ScriptPart.SpellList, 1), 100, Bolt, null));
        var plan = CreatureScriptMerger.Plan(script, Check((new ScriptPlace(ScriptPart.SpellList, 1), result)), Script((0, Bolt)));
        Assert.That(Taken(plan), Is.EqualTo(taken));
        Assert.That(plan.Taken.Select(t => t.Position), Is.All.EqualTo(1));
    }

    private sealed class OneScript : IMcpToolCaller
    {
        public bool Has(string tool) => true;

        public Task<string> Call(string tool, object arguments, CancellationToken token = default) => Task.FromResult(
            """{"entryOrGuid": 7, "fromOpenDocument": false, "events": [{"id": 0, "line": 1, "readable": "a", "conditions": [{"type": 5}], "actions": [{"id": 11, "readable": "b"}]}, {"id": 4}]}""");
    }

    [Test]
    public async Task TheKeptEventsAreNotChanged()
    {
        var composer = new SmartScriptComposer(new OneScript(), new WrathSmartScriptDialect());
        SniffScriptDraft Draft(SmartEventType id) => new()
        {
            Tool = ScriptTools.SmartScriptUpdate, Arguments = new SmartScriptDraft(Entry, WDE.Common.Database.SmartScriptType.Creature, new SmartScript([new SmartEvent { Id = id }]))
        };
        var joined = composer.Join([Draft(SmartEventType.Death), Draft(SmartEventType.Health)]);
        Assert.That(joined, Has.Count.EqualTo(1));
        var merged = await composer.Merge(Entry, joined, new MergePlan([new TakenEvent(0, 1, []), new TakenEvent(1, null, [])], []));
        Assert.That(merged.Single().ToJson()["script"]!["events"]!.ToJsonString(),
            Is.EqualTo("""[{"id":0,"conditions":[{"type":5}],"actions":[{"id":11}]},{"id":6},{"id":2,"name":"Health"}]"""));
    }

    /// <summary>The spell of the script can be right in normal dungeons.</summary>
    [TestCase(null, 0x1A)]
    [TestCase(DungeonModes.Normal | DungeonModes.Heroic, 0x2, Description = "it was not for raids before")]
    public async Task TheSpellOfAnotherDifficultyIsKept(DungeonModes? modes, int flags)
    {
        var drafted = Script((0, Shield));
        drafted.EventModes[0] = DungeonModes.Heroic;
        var check = Check((Event(0), VerificationResult.Differs));
        var script = Script((0, Bolt));
        if (modes is { } known)
            script.EventModes[0] = known;
        var plan = CreatureScriptMerger.Plan(script, check with { Checks = [check.Checks[0] with { RightSpell = Shield }] }, drafted);
        Assert.That(Taken(plan), Is.EqualTo("0->new"));
        var draft = new SniffScriptDraft
        {
            Tool = ScriptTools.SmartScriptUpdate, Arguments = new SmartScriptDraft(Entry, WDE.Common.Database.SmartScriptType.Creature, new SmartScript([new SmartEvent { Id = SmartEventType.Aggro, Flags = (SmartEventFlags)0x4 }]))
        };
        var merged = await new SmartScriptComposer(new OneScript(), new WrathSmartScriptDialect()).Merge(Entry, [draft], plan);
        Assert.That(merged.Single().ToJson()["script"]!["events"]!.AsArray().Select(e => (int?)e!["flags"]), Is.EqualTo(new int?[] { flags, null, 0x4 }));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task ALineIsAddedToTheEventWhichCastsTheSpell(bool isFull)
    {
        const string text = "The ground will shake!";
        var (script, drafted) = (Script((0, Bolt)), Script((0, Bolt)));
        drafted.Lines.Add(new ScriptedLine(Event(0), 100, null, [text]));
        if (isFull)
            script.EventsWithoutRoom.Add(0);
        var check = Check((Event(0), VerificationResult.Confirmed)) with { Missing = [new MissingInScript { What = "a line when it casts Bolt", Spell = Bolt, Text = text }] };
        var plan = CreatureScriptMerger.Plan(script, check, drafted);
        Assert.That(plan.IsEmpty, Is.EqualTo(isFull));
        Assert.That(plan.Notes, Has.Count.EqualTo(isFull ? 1 : 0));
        if (isFull)
            return;

        var draft = new SniffScriptDraft
        {
            Tool = ScriptTools.SmartScriptUpdate, Arguments = new SmartScriptDraft(Entry, WDE.Common.Database.SmartScriptType.Creature, new SmartScript([new SmartEvent
            {
                Id = SmartEventType.UpdateInCombat, Actions = [new SmartAction(SmartActionType.Cast, [Bolt]), new SmartAction(SmartActionType.Talk, [3])]
            }]))
        };
        var merged = await new SmartScriptComposer(new OneScript(), new WrathSmartScriptDialect()).Merge(Entry, [draft], plan);
        Assert.That(merged.Single().ToJson()["script"]!["events"]![0]!["actions"]!.AsArray().Select(a => (int)a!["id"]!), Is.EqualTo(new[] { (int)SmartActionType.Cast, (int)SmartActionType.Talk }));
    }

    [Test]
    public async Task WhatAStartedScriptCastsIsLeftOutOfANewEvent()
    {
        var (script, drafted) = (Script(), new ScriptedCreature { Origin = ScriptOrigin.Draft, Events = 1 });
        script.Auras.Add(Shield);
        foreach (var spell in new[] { Bolt, Shield })
            drafted.Casts.Add(new ScriptedCast(Event(0), 100, spell, null) { Answers = new SpellAnswer(Heal, default) });
        var plan = CreatureScriptMerger.Plan(script, Check(), drafted);
        Assert.That(plan.Taken.Single().Subjects.Select(s => s.Id), Is.EqualTo(new[] { Bolt }));

        var draft = new SniffScriptDraft
        {
            Tool = ScriptTools.SmartScriptUpdate, Arguments = new SmartScriptDraft(Entry, WDE.Common.Database.SmartScriptType.Creature, new SmartScript([new SmartEvent
            {
                Id = SmartEventType.SpellHit, Actions = [new SmartAction(SmartActionType.Cast, [Bolt]), new SmartAction(SmartActionType.Cast, [Shield])]
            }]))
        };
        var merged = await new SmartScriptComposer(new OneScript(), new WrathSmartScriptDialect()).Merge(Entry, [draft], plan);
        Assert.That(merged.Single().ToJson()["script"]!["events"]!.AsArray()[^1]!["actions"]!.AsArray().Select(a => (uint)a!["params"]![0]!), Is.EqualTo(new[] { Bolt }));
    }

    private static ScriptedCreature AtDeath(params uint[] spells)
    {
        var script = new ScriptedCreature { Origin = ScriptOrigin.Database, Events = 1 };
        foreach (var spell in spells)
            script.Casts.Add(new ScriptedCast(Event(0), 100, spell, new CombatSpell { Spell = spell, Cast = CombatCast.Death }));
        return script;
    }

    [Test]
    public void AnEventWithOnlyAPartIsReplacedAndNotDoubled() =>
        Assert.That(Taken(CreatureScriptMerger.Plan(AtDeath(Bolt), Check((Event(0), VerificationResult.Confirmed)), AtDeath(Bolt, Shield))), Is.EqualTo("0->0"));

    /// <summary>The line comes with the spell, which the script has already.</summary>
    [Test]
    public void ALineWithASpellDoesNotDoubleTheSpell()
    {
        var draft = Script((0, Bolt));
        draft.Lines.Add(new ScriptedLine(Event(0), 100, null, ["Die!"]) { RepeatInFights = new TimeRange(1000, 2000) });
        Assert.That(CreatureScriptMerger.Plan(Script((0, Bolt)), Check((Event(0), VerificationResult.Confirmed)), draft).Taken, Is.Empty);
    }

    [Test]
    public void AllFaultsOfTheEventAreCorrected()
    {
        var wrongTime = Check((Event(0), VerificationResult.Differs));
        var twice = wrongTime with { Checks = [wrongTime.Checks[0] with { Faults = ScriptFaults.Target }, wrongTime.Checks[0] with { Faults = ScriptFaults.Repeat }] };
        Assert.That(CreatureScriptMerger.Plan(Script((0, Bolt)), twice, Script((0, Bolt))).Taken.Single().Faults, Is.EqualTo(ScriptFaults.Target | ScriptFaults.Repeat));
    }
}
