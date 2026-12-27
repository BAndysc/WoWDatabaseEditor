using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Drafts.Models;
using WDE.PacketViewer.Extraction.Verification;

namespace WDE.PacketViewer.Test.Extraction;

public class SmartScriptReaderTests
{
    private static SmartEvent On(SmartEventType id, long? phases, long parameter, params SmartAction[] actions) => new() { Id = id, Phases = phases, Params = ScriptParameters.Create([parameter]), Actions = actions };

    private static (int, DeadEventReason)[] Dead(params SmartEvent[] events) => SmartScriptReader.DeadEventsOf(events).ToArray();

    [Test]
    public void AnEventOfAnotherPhaseNeverRuns()
    {
        var setsFirst = On(SmartEventType.Aggro, null, 0, new SmartAction(SmartActionType.SetPhase, [1]));
        Assert.That(Dead(setsFirst, On(SmartEventType.Health, 0b10, 0), On(SmartEventType.Health, 0b11, 0)), Is.EqualTo(new[] { (1, DeadEventReason.Phase) }));
        // nobody knows which phase it is
        Assert.That(Dead(On(SmartEventType.Aggro, null, 0, new SmartAction(SmartActionType.ChangePhase, [1])), On(SmartEventType.Health, 0b10, 0)), Is.Empty);
    }

    [Test]
    public void ATimedEventNeedsItsCreator()
    {
        var creates = On(SmartEventType.Aggro, null, 0, new SmartAction(SmartActionType.CreateTimedEvent, [5]));
        Assert.That(Dead(creates, On(SmartEventType.TimedEventTriggered, null, 5), On(SmartEventType.TimedEventTriggered, null, 6)), Is.EqualTo(new[] { (2, DeadEventReason.TimedEvent) }));
    }

    [Test]
    public void AStartedListCanDoItAll() =>
        Assert.That(Dead(On(SmartEventType.Aggro, null, 0, new SmartAction(SmartActionType.CallTimedActionList, [700])), On(SmartEventType.Health, 0b10, 0), On(SmartEventType.TimedEventTriggered, null, 6)), Is.Empty);
}
