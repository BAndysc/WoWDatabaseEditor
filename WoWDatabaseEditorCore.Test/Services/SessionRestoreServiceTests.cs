using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json;
using NSubstitute;
using NUnit.Framework;
using Prism.Events;
using WDE.Common;
using WDE.Common.Database;
using WDE.Common.Managers;
using WDE.Common.Services.MessageBox;
using WDE.Common.Solution;
using WDE.Common.Tasks;
using WoWDatabaseEditorCore.Managers;
using WoWDatabaseEditorCore.Services.FileSystemService;
using WoWDatabaseEditorCore.Settings;

namespace WoWDatabaseEditorCore.Test.Services;

public class SessionRestoreServiceTests
{
    private string file = null!;

    [SetUp]
    public void CreateFile() => file = Path.GetTempFileName();

    [TearDown]
    public void DeleteFile() => File.Delete(file);

    private static AbstractSmartScriptProjectItem Item(string path) => new() { Type = 25, StringValue = path };

    [TestCase("", "a,b", Description = "nothing is open")]
    [TestCase("a", "b", Description = "opened before the session is restored")]
    [TestCase("c", "a,b")]
    public void WhatIsOpenAlreadyIsNotOpenedAgain(string open, string restored)
    {
        File.WriteAllText(file, JsonConvert.SerializeObject(new[] { "a", "b" }.Select(path => new SessionRestoreService.SavedSnapshot { Item = Item(path) })));
        var documents = Substitute.For<IDocumentManager>();
        var serializer = Substitute.For<ISolutionItemSerializerRegistry>();
        var deserializer = Substitute.For<ISolutionItemDeserializerRegistry>();
        var tasks = Substitute.For<ITaskRunner>();
        var files = Substitute.For<IVirtualFileSystem>();
        var settings = Substitute.For<IGeneralEditorSettingsProvider>();
        var opened = new ObservableCollection<IDocument>();
        if (open.Length > 0)
        {
            var item = Substitute.For<ISolutionItem>();
            var document = Substitute.For<ISolutionItemDocument>();
            document.SolutionItem.Returns(item);
            serializer.Serialize(item, true).Returns(Item(open));
            opened.Add(document);
        }
        documents.OpenedDocuments.Returns(opened);
        files.ResolvePath(Arg.Any<string>()).Returns(new FileInfo(file));
        settings.RestoreOpenTabsMode.Returns(RestoreOpenTabsMode.AlwaysRestore);
        var asked = new System.Collections.Generic.List<string>();
        deserializer.TryDeserialize(Arg.Do<ISmartScriptProjectItem>(i => asked.Add(i.StringValue!)), out Arg.Any<ISolutionItem?>()).Returns(false);
        tasks.When(t => t.ScheduleTask(Arg.Any<string>(), Arg.Any<Func<Task>>())).Do(call => call.Arg<Func<Task>>()());

        _ = new SessionRestoreService(documents, serializer, deserializer, tasks, Substitute.For<IEventAggregator>(), Substitute.For<IMessageBoxService>(), Substitute.For<IStatusBar>(), files, settings);

        Assert.That(asked, Is.EqualTo(restored.Split(',')));
    }
}
