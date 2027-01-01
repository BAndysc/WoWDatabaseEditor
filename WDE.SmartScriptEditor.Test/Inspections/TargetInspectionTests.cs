#nullable enable
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.Common.Services.MessageBox;
using WDE.SmartScriptEditor.Data;
using WDE.SmartScriptEditor.Editor;
using WDE.SmartScriptEditor.Inspections;
using WDE.SmartScriptEditor.Models;

namespace WDE.SmartScriptEditor.Test.Inspections;

public class TargetInspectionTests
{
    private IEditorFeatures features = null!;

    [SetUp]
    public void Setup()
    {
        features = Substitute.For<IEditorFeatures>();
        features.ActionParametersCount.Returns(new ParametersCount(6, 0, 0));
        features.TargetParametersCount.Returns(new ParametersCount(4, 4, 0));
        features.EventParametersCount.Returns(new ParametersCount(4, 0, 0));
    }

    private SmartAction Action(int id, int source, SmartTarget target) => new(id, features, new SmartSource(source, features), target);

    [TestCase(SmartConstants.ActionAttackStart, 0, false)]
    [TestCase(SmartConstants.ActionAttackStart, 1, true)]
    [TestCase(SmartConstants.ActionAttackStart, 2, false)]
    [TestCase(SmartConstants.ActionAttackStart, 3, true)]
    [TestCase(SmartConstants.ActionCast, 1, false)]
    public void OnlyTheLivingCanBeAttacked(int action, int state, bool isProblem)
    {
        var target = new SmartTarget(SmartConstants.TargetClosestCreature, features);
        target.GetParameter(2).Value = state;
        var attack = Action(action, SmartConstants.SourceSelf, target);

        Assert.That(new AttackOfTheDeadInspection().Inspect(attack), isProblem ? Is.Not.Null : Is.Null);
    }

    [TestCase(SmartConstants.SourceNone, SmartConstants.TargetPosition, true, true)]
    [TestCase(SmartConstants.SourceSelf, SmartConstants.TargetPosition, true, false)]
    [TestCase(SmartConstants.SourceNone, SmartConstants.TargetNone, true, false)]
    [TestCase(SmartConstants.SourceNone, SmartConstants.TargetPosition, false, false)]
    public void APlaceDoesNothing(int source, int target, bool targetIsSource, bool isProblem)
    {
        const int jump = 97;
        var data = Substitute.For<ISmartDataManager>();
        data.Contains(SmartType.SmartAction, jump).Returns(true);
        data.GetRawData(SmartType.SmartAction, jump).Returns(new SmartGenericJsonData { Id = jump, TargetIsSource = targetIsSource });
        data.TryGetRawData(SmartType.SmartTarget, target, out Arg.Any<SmartGenericJsonData>()!).Returns(call =>
        {
            call[2] = new SmartGenericJsonData { Id = target, IsOnlyTarget = target == SmartConstants.TargetPosition };
            return true;
        });

        Assert.That(new PlaceAsSourceInspection(data).Inspect(Action(jump, source, new SmartTarget(target, features))), isProblem ? Is.Not.Null : Is.Null);
    }

    [TestCase(SmartScriptType.AreaTrigger, SmartConstants.TargetClosestCreature, "crashes")]
    [TestCase(SmartScriptType.AreaTrigger, SmartConstants.TargetPlayerDistance, "finds nobody")]
    [TestCase(SmartScriptType.AreaTrigger, SmartConstants.TargetActionInvoker, null)]
    [TestCase(SmartScriptType.Creature, SmartConstants.TargetClosestCreature, null)]
    public void AnAreaTriggerCanNotLookAround(SmartScriptType type, int target, string? expected)
    {
        var script = Substitute.For<SmartScriptBase>(Substitute.For<ISmartFactory>(), features, Substitute.For<ISmartDataManager>(),
            Substitute.For<IMessageBoxService>(), Substitute.For<ISmartScriptImporter>());
        script.SourceType.Returns(type);
        var action = Action(SmartConstants.ActionTalk, target, new SmartTarget(SmartConstants.TargetActionInvoker, features));
        action.Parent = new SmartEvent(46, features) { Parent = script };

        var message = new AreaTriggerTargetsInspection().Inspect(action)?.Message;

        Assert.That(message, expected == null ? Is.Null : Does.Contain(expected));
    }

    [TestCase(SmartConstants.EventPassengerBoarded, 0, true)]
    [TestCase(SmartConstants.EventPassengerBoarded, SmartConstants.EventFlagWhileCharmed, false)]
    [TestCase(SmartConstants.EventLink, 0, false)]
    public void ASteeredVehicleIsCharmed(int id, int flags, bool isProblem)
    {
        var e = new SmartEvent(id, features);
        e.Flags.Value = flags;
        Assert.That(new RiddenCreatureInspection().Inspect(e), isProblem ? Is.Not.Null : Is.Null);
    }
}
