#nullable enable
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json;
using NSubstitute;
using NUnit.Framework;
using Prism.Ioc;
using Unity;
using WDE.Common;
using WDE.Common.CoreVersion;
using WDE.Common.Database;
using WDE.Common.Managers;
using WDE.Common.Parameters;
using WDE.Common.Providers;
using WDE.Common.Services;
using WDE.Common.Services.MessageBox;
using WDE.Common.Solution;
using WDE.Conditions.Data;
using WDE.Module.Attributes;
using WDE.SmartScriptEditor.Data;
using WDE.SmartScriptEditor.Editor;
using WDE.SmartScriptEditor.Exporter;
using WDE.SmartScriptEditor.Models;
using WDE.TrinitySmartScriptEditor.Editor;
using WDE.TrinitySmartScriptEditor.Exporter;

namespace WDE.SmartScriptEditor.Test.Exporter;

public class LinkedRowsTests
{
    private const int SpellHit = 8;
    private const int Once = SmartConstants.EventFlagNotRepeatable;

    private IMessageBoxService messageBox = null!;
    private SmartFactory factory = null!;
    private SmartDataManager data = null!;
    private ICachedDatabaseProvider database = null!;
    private TrinityCoreSmartScriptImporter importer = null!;
    private TrinityCoreSmartScriptExporter exporter = null!;
    private IEditorFeatures features = null!;
    private IUnityContainer previousContainer = null!;

    [SetUp]
    public async Task Setup()
    {
        var parameters = Substitute.For<IParameterFactory>();
        previousContainer = DI.Container;
        DI.Container = new UnityContainer().RegisterInstance(Substitute.For<IWindowManager>());
        parameters.IsRegisteredLong(default!).ReturnsForAnyArgs(true);
        parameters.Factory(default!).ReturnsForAnyArgs(Parameter.Instance);
        var core = Substitute.For<ICurrentCoreVersion>();
        core.Current.Tag.Returns("TrinityMaster");
        core.Current.SmartScriptFeatures.ForceLoadTag.Returns((string?)null);
        features = new TrinityMasterEditorFeatures(core);
        messageBox = Substitute.For<IMessageBoxService>();

        var raw = Substitute.For<ISmartRawDataProviderAsync>();
        raw.GetEvents().Returns(Load<SmartGenericJsonData>("events"));
        raw.GetActions().Returns(Load<SmartGenericJsonData>("actions"));
        raw.GetTargets().Returns(Load<SmartGenericJsonData>("targets"));
        raw.GetEventsGroups().Returns(Load<SmartGroupsJsonData>("events_groups"));
        raw.GetActionsGroups().Returns(Load<SmartGroupsJsonData>("actions_groups"));
        raw.GetTargetsGroups().Returns(Load<SmartGroupsJsonData>("targets_groups"));
        data = new SmartDataManager(new SmartDataProviderAsync(raw, core), features, parameters, Substitute.For<IStatusBar>());
        await data.Initialize();

        database = Substitute.For<ICachedDatabaseProvider>();
        factory = new SmartFactory(parameters, features, data, database, Substitute.For<IConditionDataManager>(),
            Substitute.For<ITableEditorPickerService>(), Substitute.For<IItemFromListProvider>(), core,
            Substitute.For<IQuestEntryProviderService>(), Substitute.For<IContainerProvider>(), Substitute.For<IParameterPickerService>());
        var conditions = Substitute.For<ISimpleConditionsImporter>();
        conditions.ImportConditions(default!, default(IReadOnlyList<IConditionLine>)!).ReturnsForAnyArgs(new Dictionary<long, List<SmartCondition>>());
        importer = new TrinityCoreSmartScriptImporter(factory, data, messageBox, database, features, conditions);
        exporter = new TrinityCoreSmartScriptExporter(factory, data, core, Substitute.For<ISolutionItemNameRegistry>(),
            database, messageBox, importer, features, Substitute.For<IConditionQueryGenerator>());
    }

    [TearDown]
    public void TearDown() => DI.Container = previousContainer;

    private static IReadOnlyList<T> Load<T>(string name) =>
        JsonConvert.DeserializeObject<List<T>>(File.ReadAllText(Path.Combine(TestContext.CurrentContext.TestDirectory, "SmartData", name + ".json")))!;

    private async Task<SmartScript> Import(IReadOnlyList<ISmartScriptLine> lines)
    {
        var script = new SmartScript(new SmartScriptSolutionItem(lines[0].EntryOrGuid, (SmartScriptType)lines[0].ScriptSourceType),
            factory, data, messageBox, features, importer);
        await importer.Import(script, true, lines, new List<IConditionLine>(), null);
        return script;
    }

    private async Task<ISmartScriptLine[]> RoundTrip(params ISmartScriptLine[] lines) =>
        exporter.ToDatabaseCompatibleSmartScript(await Import(lines)).Item1;

    private static AbstractSmartScriptLine Row(int id, int link, int eventType, int action, long param, int flags = 0, int phases = 0) => new()
    {
        EntryOrGuid = 1, Id = id, Link = link, EventType = eventType, EventChance = 100, EventFlags = flags, EventPhaseMask = phases,
        ActionType = action, ActionParam1 = param, TargetType = SmartConstants.TargetSelf
    };

    private static AbstractSmartScriptLine Linked(int id, int link, long text, int flags = 0, int phases = 0) =>
        Row(id, link, SmartConstants.EventLink, SmartConstants.ActionTalk, text, flags, phases);

    private static AbstractSmartScriptLine First(int action = SmartConstants.ActionTalk, int flags = 0, int phases = 0) =>
        Row(0, 1, SpellHit, action, 1, flags, phases);

    [Test]
    public async Task ARowWhichRunsOnceKeepsItsFlag()
    {
        var rows = await RoundTrip(First(), Linked(1, 2, 2, Once), Linked(2, 0, 3));

        Assert.That(rows.Select(r => r.EventType), Is.EqualTo(new[] { SpellHit, SmartConstants.EventLink, SmartConstants.EventTriggerTimed, SmartConstants.EventLink }));
        Assert.That(rows.Select(r => r.Link), Is.EqualTo(new[] { 1, 0, 3, 0 }));
        Assert.That(rows[1].ActionType, Is.EqualTo(SmartConstants.ActionTriggerTimed));
        Assert.That(rows[1].ActionParam1, Is.EqualTo(rows[2].EventParam1));
        Assert.That(rows.Select(r => r.EventFlags), Is.EqualTo(new[] { 0, 0, Once, 0 }));
        Assert.That(rows[3].ActionParam1, Is.EqualTo(3));
    }

    [Test]
    public async Task ARowWithItsOwnPhaseKeepsIt()
    {
        var rows = await RoundTrip(First(), Linked(1, 0, 2, phases: 2));

        Assert.That(rows.Single(r => r.EventType == SmartConstants.EventTriggerTimed).EventPhaseMask, Is.EqualTo(2));
    }

    [Test]
    public async Task TheSamePhaseIsCheckedAgainAfterItWasChanged()
    {
        var rows = await RoundTrip(First(SmartConstants.ActionSetEventPhase, phases: 1), Linked(1, 0, 2, phases: 1));

        Assert.That(rows.Single(r => r.EventType == SmartConstants.EventTriggerTimed).EventPhaseMask, Is.EqualTo(1));
    }

    [TestCase(0, 0, 0, 0)]
    [TestCase(Once, 0, Once, 0)]
    [TestCase(0, 1, 0, 1)]
    [TestCase(0, 1, 0, 3)]
    [TestCase(0, 1, 0, 0)]
    public async Task ARowWhichAlwaysRunsWithItsParentStaysInTheEvent(int flags, int phases, int linkedFlags, int linkedPhases)
    {
        var rows = await RoundTrip(First(flags: flags, phases: phases), Linked(1, 0, 2, linkedFlags, linkedPhases));

        Assert.That(rows.Select(r => r.EventType), Is.EqualTo(new[] { SpellHit, SmartConstants.EventLink }));
        await messageBox.DidNotReceiveWithAnyArgs().ShowDialog<bool>(default!);
    }

    [Test]
    public async Task AnIdOfATimedEventInUseIsNotTaken()
    {
        var rows = await RoundTrip(First(), Linked(1, 0, 2, Once),
            Row(2, 0, SpellHit, SmartConstants.ActionCreateTimed, 7));

        Assert.That(rows.Single(r => r.EventType == SmartConstants.EventTriggerTimed).EventParam1, Is.EqualTo(8));
    }

    [Test]
    public async Task ASplitScriptIsLoadedWithoutFurtherChanges()
    {
        var once = await RoundTrip(First(), Linked(1, 2, 2, Once), Linked(2, 0, 3, phases: 4));
        messageBox.ClearReceivedCalls();
        var twice = await RoundTrip(once);

        Assert.That(twice.Select(Key), Is.EqualTo(once.Select(Key)));
        await messageBox.DidNotReceiveWithAnyArgs().ShowDialog<bool>(default!);

        static (int, int, int, int, int, long, int, long) Key(ISmartScriptLine r) =>
            (r.Id, r.Link, r.EventType, r.EventFlags, r.EventPhaseMask, r.EventParam1, r.ActionType, r.ActionParam1);
    }

    [Test]
    public async Task ARowWithASmallerIdThanItsParentStaysLinked()
    {
        var rows = await RoundTrip(Linked(1, 2, 2), Linked(2, 0, 3), Row(3, 1, SpellHit, SmartConstants.ActionTalk, 1));

        Assert.That(rows.Select(r => r.EventType), Is.EqualTo(new[] { SpellHit, SmartConstants.EventLink, SmartConstants.EventLink }));
        Assert.That(rows.Select(r => r.ActionParam1), Is.EqualTo(new[] { 1, 2, 3 }));
    }

    [Test]
    public async Task ALinkToARowWithItsOwnEventDoesNotTakeTheEventAway()
    {
        const int respawn = 11;
        var rows = await RoundTrip(First(), Row(1, 0, respawn, SmartConstants.ActionTalk, 2));

        Assert.That(rows.Select(r => (r.EventType, r.Link)), Is.EqualTo(new[] { (SpellHit, 0), (respawn, 0) }));
    }

    [Test]
    public async Task TwoLinksToARowWithItsOwnEventStartNothing()
    {
        const int respawn = 11;
        var rows = await RoundTrip(First(), Row(2, 1, SpellHit, SmartConstants.ActionTalk, 2), Row(1, 0, respawn, SmartConstants.ActionTalk, 3));

        Assert.That(rows.Select(r => r.ActionType), Is.All.EqualTo(SmartConstants.ActionTalk));
    }

    private static AbstractSmartScriptLine Timed(int id, int time, int flags = 0, int phases = 0, int chance = 100)
    {
        var row = Row(id, 0, SmartConstants.EventUpdateInCombat, SmartConstants.ActionTalk, id, flags, phases);
        row.EntryOrGuid = 100;
        row.ScriptSourceType = (int)SmartScriptType.TimedActionList;
        row.EventParam1 = row.EventParam2 = time;
        row.EventChance = chance;
        return row;
    }

    [Test]
    public async Task RowsOfATimedListKeepTheirChancePhasesAndFlags()
    {
        var rows = new ISmartScriptLine[]
        {
            Timed(0, 1000), Timed(1, 0, chance: 20), Timed(2, 0), Timed(3, 0, phases: 2), Timed(4, 0, phases: 2),
            Timed(5, 2000, SmartConstants.EventFlagWhileCharmed), Timed(6, 0, SmartConstants.EventFlagWhileCharmed)
        };

        var saved = await RoundTrip(rows);

        Assert.That(saved.Select(Key), Is.EqualTo(rows.Select(Key)));

        static (long, int, int, int, long) Key(ISmartScriptLine r) =>
            (r.EventParam1, r.EventChance, r.EventPhaseMask, r.EventFlags, r.ActionParam1);
    }

    [Test]
    public async Task RowsOfATimedListWithNothingOfTheirOwnShareAnEvent()
    {
        var script = await Import(new ISmartScriptLine[] { Timed(0, 1000), Timed(1, 0), Timed(2, 500) });

        Assert.That(script.Events.Select(e => e.Actions.Count), Is.EqualTo(new[] { 2, 1 }));
    }

    [TestCase(100, true)]
    [TestCase(20, false)]
    public async Task ATimedListIsInlinedOnlyWhenNothingGetsLost(int chance, bool inlined)
    {
        const int list = 100;
        var call = Row(0, 0, SpellHit, SmartConstants.ActionCallTimedActionList, list);
        call.Comment = "Somebody - On spell hit - Call list // " + SmartConstants.CommentInlineActionList;
        database.GetScriptForAsync(0, list, SmartScriptType.TimedActionList).Returns(new ISmartScriptLine[] { Timed(0, 0), Timed(1, 0, chance: chance) });

        var script = await Import(new ISmartScriptLine[] { call });

        Assert.That(script.Events.Single().Actions.Any(a => a.Id == SmartConstants.ActionTalk), Is.EqualTo(inlined));
    }

    [Test]
    public void WhatTheCoreDoesNotAcceptAnymoreCanBeLoadedButNotPicked()
    {
        Assert.That(data.GetRawData(SmartType.SmartAction, 75).Deprecated, Is.True);
        Assert.That(data.GetRawData(SmartType.SmartEvent, 12).Deprecated, Is.True);
        Assert.That(data.GetRawData(SmartType.SmartAction, 158).Deprecated, Is.False); // the id was unused for some time
    }
}
