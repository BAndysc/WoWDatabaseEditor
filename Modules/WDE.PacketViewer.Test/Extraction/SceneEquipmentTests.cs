using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.Common.Services.Mcp;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.QueryGenerators.Base;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class SceneEquipmentTests
{
    private const uint Entry = 7;
    private const string Actor = "a";
    private static readonly EquipmentItems Hammer = new(1903, 0, 0), Usual = new(0, 0, 5);

    /// <summary>It takes the hammer, and puts it away again.</summary>
    private static List<SceneStep> Steps()
    {
        var objects = new Dictionary<string, SniffObjectInfo> { [Actor] = new() { Guid = Actor, Entry = Entry, Look = new SniffCreatureLook(35, 0, Usual, 1, 1) } };
        SniffEvent Holds(int packet, EquipmentItems items) => new()
        {
            Type = SniffEventType.EquipmentChanged, Packet = packet, TimeMs = packet * 1000, Guid = Actor, Entry = Entry, ObjectType = UniversalHighGuid.Creature, Equipment = items
        };
        return SceneStepReader.Read([Holds(1, Hammer), Holds(4, Usual)], new HashSet<string> { Actor }, objects, 1, 9, Substitute.For<IDbcSpellService>(), Actor);
    }

    private static IReadOnlyList<SniffScriptDraft> OnMangos() => new MangosScriptDraftWriter(DispatchProxy.Create<IDatabaseProvider, SmartScriptDraftWriterTests.EmptyDatabase>(),
        DispatchProxy.Create<IMySqlExecutor, MangosScriptDraftWriterTests.NoRows>(), new NoMcpToolCaller()).Scene(Entry, Steps(), null, null, []).Result;

    private static IReadOnlyList<SniffScriptDraft> OnTrinity() => new SmartScriptDraftWriter(DispatchProxy.Create<IDatabaseProvider, PathStopTests.NoScripts>(), new NoMcpToolCaller(),
        new WrathSmartScriptDialect()).Scene(Entry, Steps(), null, null, []).Result;

    private static string Json(IReadOnlyList<SniffScriptDraft> drafts) => string.Join("\n", drafts.Select(d => JsonSerializer.Serialize(d.Arguments)));

    [Test]
    public void MangosKnowsTheUsualEquipment() => Assert.That(Json(OnMangos()),
        Does.Contain("{\"Name\":\"Main hand\",\"Value\":1903}").And.Contain("\"Variant\":\"Reset to default\"").And.Not.Contain("\"Name\":\"Ranged\",\"Value\":5"));

    [Test]
    public void SmartScriptsGiveTheItems() => Assert.That(Json(OnTrinity()), Does.Contain("[0,0,1903,0,0]").And.Contain("[0,0,0,0,5]"));

    [TestCase(true)]
    [TestCase(false)]
    public async Task TheDraftDoesWhatTheSniffHas(bool isMangos)
    {
        var drafts = ScriptDrafts.Of(isMangos ? OnMangos() : OnTrinity());
        ISniffSceneReader reader = isMangos ? new DbScriptSceneReader(Substitute.For<IDatabaseProvider>(), Substitute.For<IMySqlExecutor>(), new NoMcpToolCaller(), [])
            : new SmartScriptSceneReader(Substitute.For<IDatabaseProvider>(), new NoMcpToolCaller(), new WrathSmartScriptDialect());
        var scene = (await reader.Read(new SceneScripts(null, null, drafts), new SceneContent(Entry, [Entry], []))).First(s => s.Steps.Count > 0);
        Assert.That(scene.Steps.Select(s => s.Kind), Is.All.EqualTo(SceneStepKind.Equip));
        Assert.That(scene.Steps.Select(s => s.Equipment), Is.EqualTo(new EquipmentItems?[] { Hammer, isMangos ? null : Usual }));
    }
}
