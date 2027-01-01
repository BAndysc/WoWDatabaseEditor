#nullable enable
using System.Linq;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.Common.Services.MessageBox;
using WDE.SmartScriptEditor.Data;
using WDE.SmartScriptEditor.Editor;
using WDE.SmartScriptEditor.Inspections;
using WDE.SmartScriptEditor.Models;

namespace WDE.SmartScriptEditor.Test.Inspections;

public class TimedEventInspectionTests
{
    private const int Aggro = 4;

    [TestCase(SmartScriptType.Creature, SmartConstants.ActionTriggerTimed, 5, 0, 1)]
    [TestCase(SmartScriptType.TimedActionList, SmartConstants.ActionTriggerTimed, 5, 0, 0, Description = "the event is in the script of the creature")]
    [TestCase(SmartScriptType.Creature, SmartConstants.ActionTriggerTimed, 1, 0, 0)]
    [TestCase(SmartScriptType.Creature, SmartConstants.ActionCallTimedActionList, 100, 0, 0, Description = "the list can trigger it")]
    [TestCase(SmartScriptType.Creature, Aggro, 0, 0, 1, Description = "nothing triggers it")]
    [TestCase(SmartScriptType.Creature, SmartConstants.ActionTriggerRandomTimed, 1, 2, 1, Description = "2 is missing")]
    public void TimedEventsCanBeInAnotherScript(SmartScriptType type, int action, int first, int second, int problems)
    {
        var features = Substitute.For<IEditorFeatures>();
        features.ActionParametersCount.Returns(new ParametersCount(6, 0, 0));
        features.TargetParametersCount.Returns(new ParametersCount(4, 4, 0));
        features.EventParametersCount.Returns(new ParametersCount(4, 0, 0));
        var script = new SmartScript(new SmartScriptSolutionItem(1, type), Substitute.For<ISmartFactory>(), Substitute.For<ISmartDataManager>(), Substitute.For<IMessageBoxService>(), features,
            Substitute.For<ISmartScriptImporter>());
        var timed = new SmartEvent(SmartConstants.EventTriggerTimed, features) { Parent = script };
        timed.GetParameter(0).Value = 1;
        var start = new SmartEvent(Aggro, features) { Parent = script };
        var row = new SmartAction(action, features, new SmartSource(SmartConstants.SourceSelf, features), new SmartTarget(SmartConstants.TargetSelf, features));
        row.GetParameter(0).Value = first;
        row.GetParameter(1).Value = second;
        start.AddAction(row);
        script.Events.Add(start);
        if (type != SmartScriptType.TimedActionList)
            script.Events.Add(timed);

        // (an event which another id triggers is never triggered, too)
        var found = new TimedEventInspection().Inspect(script).Count(r => r.Severity == (action == Aggro ? WDE.Common.Managers.DiagnosticSeverity.Info : WDE.Common.Managers.DiagnosticSeverity.Warning)
            || action == SmartConstants.ActionCallTimedActionList);
        Assert.That(found, Is.EqualTo(problems));
    }
}
