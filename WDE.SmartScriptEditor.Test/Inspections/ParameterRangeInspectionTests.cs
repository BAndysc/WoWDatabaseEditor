#nullable enable
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Managers;
using WDE.Parameters;
using WDE.SmartScriptEditor.Editor;
using WDE.SmartScriptEditor.Inspections;
using WDE.SmartScriptEditor.Models;

namespace WDE.SmartScriptEditor.Test.Inspections;

public class ParameterRangeInspectionTests
{
    [TestCase(true, 1, null)]
    [TestCase(true, 2, DiagnosticSeverity.Error)]
    [TestCase(false, 2, DiagnosticSeverity.Info)]
    public void ABooleanIsZeroOrOne(bool coreSkipsIt, int value, DiagnosticSeverity? expected)
    {
        var features = Substitute.For<IEditorFeatures>();
        features.EventParametersCount.Returns(new ParametersCount(4, 0, 0));
        var e = new SmartEvent(1, features);
        e.GetParameter(0).Parameter = BoolParameter.Instance;
        e.GetParameter(0).IsUsed = true;
        e.GetParameter(0).Value = value;
        Assert.That(new ParameterRangeInspection(coreSkipsIt).Inspect(e)?.Severity, Is.EqualTo(expected));
    }
}
