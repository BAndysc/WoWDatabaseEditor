using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction.Drafts;

namespace WDE.PacketViewer.Test.Extraction;

public class SmartScriptDraftWriterTests
{
    /// <summary>A database without any rows.</summary>
    public class EmptyDatabase : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            var type = method!.ReturnType.GetGenericArguments()[0];
            var rows = type.IsGenericType ? Array.CreateInstance(type.GetGenericArguments()[0], 0) : null;
            return typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(type).Invoke(null, new object?[] { rows });
        }
    }

    private static readonly SmartScriptDraftWriter Writer = new(DispatchProxy.Create<IDatabaseProvider, EmptyDatabase>());

    [Test]
    public async Task VariantsHeardLaterGetTheNextIds()
    {
        SceneStep Say(long time, string text, params string[] others) => new() { Kind = SceneStepKind.Talk, Entry = 1, Time = time, Text = text, OtherTexts = others.ToList() };

        var drafts = await Writer.Scene(1, new[] { Say(0, "a", "b"), Say(1000, "other"), Say(2000, "a", "c", "b") }, null, null, new List<string>());

        var texts = JObject.FromObject(drafts.Single(d => d.Tool == "table_change").Arguments).SelectTokens("$..GroupID").Select(t => t.Parent!.Parent!)
            .Select(r => ((int)r["GroupID"]!, (int)r["ID"]!, (string)r["Text"]!));
        Assert.That(texts, Is.EqualTo(new[] { (0, 0, "a"), (0, 1, "b"), (1, 0, "other"), (0, 2, "c") }));
    }

    [TestCase(SceneTriggerKind.GossipSelect, 7)]
    [TestCase(SceneTriggerKind.Spawn, 21)]
    public async Task SpellForThePlayerGoesToTheOneWhoStartedTheScene(SceneTriggerKind kind, int target)
    {
        var cast = new SceneStep { Kind = SceneStepKind.Cast, Entry = 1, Time = 0, Id = 5, TargetsPlayer = true };
        var trigger = new SceneTrigger { Kind = kind, Id = 3, Entry = 1, TimeMs = 0, Description = "" };

        var drafts = await Writer.Scene(1, new[] { cast }, null, trigger, new List<string>());

        Assert.That((int)JObject.FromObject(drafts.Single().Arguments).SelectToken("$..actions[1].target.id")!, Is.EqualTo(target));
    }

    [Test]
    public async Task VoiceIsAPartOfTheNewText()
    {
        var say = new SceneStep { Kind = SceneStepKind.Talk, Entry = 1, Time = 0, Text = "a", Voice = 5, OtherTexts = new() { "b" } };

        var drafts = await Writer.Scene(1, new[] { say }, null, null, new List<string>());

        var texts = JObject.FromObject(drafts.Single(d => d.Tool == "table_change").Arguments).SelectTokens("$..Sound").Select(s => (int)s);
        Assert.That(texts, Is.EqualTo(new[] { 5, 0 }));
        Assert.That(JObject.FromObject(drafts.Single(d => d.Tool != "table_change").Arguments).SelectTokens("$..actions[*].id").Select(s => (int)s), Is.EqualTo(new[] { 9997, 1 }));
    }

    [Test]
    public void SpellsCastTogetherAreOneEvent()
    {
        CombatSpell Cast(uint spell, int first) => new() { Spell = spell, OnSelf = false, FirstMin = first, FirstMax = first + 2000, RepeatMin = 9000, RepeatMax = 12000 };

        var script = JObject.FromObject(Writer.Combat(1, new[] { Cast(10, 3000), Cast(20, 5000), Cast(11, 3000) }).Arguments);

        Assert.That(script.SelectTokens("script.events[*]").Select(e => string.Join(" ", e["actions"]!.Select(a => a["params"]![0]))), Is.EqualTo(new[] { "10 11", "20" }));
    }
}
