#nullable enable
using System.Collections.Generic;
using NSubstitute;
using NUnit.Framework;
using WDE.MVVM.Observable;
using WDE.SmartScriptEditor.Data;
using WDE.SmartScriptEditor.Editor;
using WDE.SmartScriptEditor.Inspections;
using WDE.SmartScriptEditor.Models;

namespace WDE.SmartScriptEditor.Test.Inspections;

public class RemovedFromCoreInspectionTests
{
    private const int InUse = 1, Worse = 9, Removed = 15;

    [TestCase(InUse, false)]
    [TestCase(Worse, false, Description = "deprecated, but it still works")]
    [TestCase(Removed, true)]
    public void OnlyWhatTheCoreSkipsIsAnError(int id, bool isRemoved)
    {
        IReadOnlyList<SmartGenericJsonData> data = [new() { Id = InUse }, new() { Id = Worse, Deprecated = true }, new() { Id = Removed, Deprecated = true, DeprecatedIn = ["TrinityMaster"] }];
        var manager = Substitute.For<ISmartDataManager>();
        manager.GetAllData(default).ReturnsForAnyArgs(new ReactiveProperty<IReadOnlyList<SmartGenericJsonData>>(data));
        var features = Substitute.For<IEditorFeatures>();
        var inspection = new RemovedFromCoreInspection(manager);
        Assert.That(inspection.Inspect(new SmartEvent(id, features)) != null, Is.EqualTo(isRemoved));
        var self = new SmartSource(1, features);
        Assert.That(inspection.Inspect(new SmartAction(id, features, self, new SmartTarget(1, features))) != null, Is.EqualTo(isRemoved));
    }
}
