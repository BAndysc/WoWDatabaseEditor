#nullable enable
using NSubstitute;
using NUnit.Framework;
using WDE.SmartScriptEditor.Editor;
using WDE.SmartScriptEditor.Inspections;
using WDE.SmartScriptEditor.Models;

namespace WDE.SmartScriptEditor.Test.Inspections;

public class AttackOfTheDeadInspectionTests
{
    [TestCase(SmartConstants.ActionAttackStart, 0, false)]
    [TestCase(SmartConstants.ActionAttackStart, 1, true)]
    [TestCase(SmartConstants.ActionAttackStart, 2, false)]
    [TestCase(SmartConstants.ActionAttackStart, 3, true)]
    [TestCase(SmartConstants.ActionCast, 1, false)]
    public void OnlyTheLivingCanBeAttacked(int action, int state, bool isProblem)
    {
        var features = Substitute.For<IEditorFeatures>();
        features.ActionParametersCount.Returns(new ParametersCount(6, 0, 0));
        features.TargetParametersCount.Returns(new ParametersCount(4, 4, 0));
        var target = new SmartTarget(SmartConstants.TargetClosestCreature, features);
        target.GetParameter(2).Value = state;
        var attack = new SmartAction(action, features, new SmartSource(SmartConstants.SourceSelf, features), target);

        Assert.That(new AttackOfTheDeadInspection().Inspect(attack), isProblem ? Is.Not.Null : Is.Null);
    }
}
