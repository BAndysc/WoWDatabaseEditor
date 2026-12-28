using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Drafts.Models;
using WDE.PacketViewer.Extraction.Verification;

namespace WDE.PacketViewer.Test.Extraction;

public class SmartScriptReaderTests
{
    private static SmartEvent On(SmartEventType id, long? phases, long parameter, params SmartAction[] actions) => new() { Id = id, Phases = phases, Params = ScriptParameters.Create([parameter]), Actions = actions };

    private static DeadEvent[] Dead(params SmartEvent[] events) => SmartScriptReader.DeadEventsOf(events, []).ToArray();

    [Test]
    public void AnEventOfAnotherPhaseNeverRuns()
    {
        var setsFirst = On(SmartEventType.Aggro, null, 0, new SmartAction(SmartActionType.SetPhase, [1]));
        Assert.That(Dead(setsFirst, On(SmartEventType.Health, 0b10, 0), On(SmartEventType.Health, 0b11, 0)), Is.EqualTo(new DeadEvent[] { new(1, DeadEventReason.Phase) }));
        // nobody knows which phase it is
        Assert.That(Dead(On(SmartEventType.Aggro, null, 0, new SmartAction(SmartActionType.ChangePhase, [1])), On(SmartEventType.Health, 0b10, 0)), Is.Empty);
    }

    [Test]
    public void ATimedEventNeedsItsCreator()
    {
        var creates = On(SmartEventType.Aggro, null, 0, new SmartAction(SmartActionType.CreateTimedEvent, [5]));
        Assert.That(Dead(creates, On(SmartEventType.TimedEventTriggered, null, 5), On(SmartEventType.TimedEventTriggered, null, 6)), Is.EqualTo(new DeadEvent[] { new(2, DeadEventReason.TimedEvent) }));
    }

    [Test]
    public async Task AStartedListCanDoItAll()
    {
        const long list = 700;
        SmartEvent[] events = [On(SmartEventType.Aggro, null, 0, new SmartAction(SmartActionType.CallTimedActionList, [list])), On(SmartEventType.Health, 0b10, 0), On(SmartEventType.TimedEventTriggered, null, 6)];
        var ofLists = await SmartScriptReader.ActionsOfLists(events, id => Task.FromResult<IReadOnlyList<SmartEvent>>(id != list ? [] :
            [On(SmartEventType.UpdateInCombat, null, 0, new SmartAction(SmartActionType.SetPhase, [2]), new SmartAction(SmartActionType.CreateTimedEvent, [6]))]));
        Assert.That(SmartScriptReader.DeadEventsOf(events, ofLists), Is.Empty);
        Assert.That(Dead(events).Select(e => e.Index), Is.EqualTo(new[] { 1, 2 }));
    }

    [Test]
    public void TheServerLeavesSomeEventsOut() =>
        Assert.That(Dead(On(SmartEventType.QuestRewarded, null, 0), On(SmartEventType.Aggro, null, 0) with { Flags = SmartEventFlags.DebugOnly }), Is.EqualTo(new DeadEvent[] { new(0, DeadEventReason.QuestOnly), new(1, DeadEventReason.DebugOnly) }));
}
