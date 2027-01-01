#nullable enable
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using NUnit.Framework;

namespace WDE.SmartScriptEditor.Test.Validation;

/// <summary>What is in no group can be shown, but nobody can choose it in the editor.</summary>
public class SmartDataGroupsTests
{
    /// <summary>Only the editor adds it itself, or the core knows it no longer.</summary>
    private static readonly string[] NotToChoose = ["SMART_EVENT_LINK", "SMART_ACTION_META_LINK", "SMART_ACTION_ADD_AURA_WRATH"];

    private const string Hidden = "_HIDDEN";

    [TestCase("events")]
    [TestCase("actions")]
    [TestCase("targets")]
    public void EverythingCanBeChosen(string file)
    {
        var names = Read(file).Where(d => !d.TryGetProperty("deprecated", out var deprecated) || !deprecated.GetBoolean()).Select(d => d.GetProperty("name").GetString()!).ToList();
        var chosen = Read($"{file}_groups").SelectMany(g => g.GetProperty("group_members").EnumerateArray()).Select(m => m.GetString()!).ToHashSet();
        Assert.That(names.Where(n => !n.EndsWith(Hidden) && !NotToChoose.Contains(n) && !chosen.Contains(n)), Is.Empty);
        Assert.That(chosen.Except(Read(file).Select(d => d.GetProperty("name").GetString()!)), Is.Empty, "groups name what doesn't exist");
    }

    /// <summary>Two definitions of an id for one core: only one of them would be used.</summary>
    [TestCase("events")]
    [TestCase("actions")]
    [TestCase("targets")]
    public void EachCoreHasOneDefinitionOfAnId(string file)
    {
        var all = Read(file).SelectMany(d => Tags(d).Select(tag => (Id: d.GetProperty("id").GetInt32(), Tag: tag)));
        Assert.That(all.GroupBy(d => d).Where(same => same.Count() > 1).Select(same => same.Key), Is.Empty);
    }

    /// <summary>A core which has its own definition of an id must not fall back to the long text, e.g. "between 0s and 0s (and later repeats every 0s and 0s)".</summary>
    [TestCase("events")]
    [TestCase("actions")]
    [TestCase("targets")]
    public void TheShortTextsAreForEachCore(string file)
    {
        var variants = Read(file).GroupBy(d => d.GetProperty("id").GetInt32()).Where(ofId => ofId.Any(HasRules));
        Assert.That(variants.SelectMany(ofId => ofId).Where(d => !HasRules(d)).Select(d => d.GetProperty("name").GetString()), Is.Empty);

        static bool HasRules(JsonElement definition) => definition.TryGetProperty("description_rules", out _);
    }

    private static IEnumerable<string> Tags(JsonElement definition) =>
        definition.TryGetProperty("tags", out var tags) ? tags.EnumerateArray().Select(t => t.GetString()!) : [];

    private static List<JsonElement> Read(string file) =>
        [.. JsonDocument.Parse(File.ReadAllText(Path.Combine(TestContext.CurrentContext.TestDirectory, "SmartData", $"{file}.json"))).RootElement.EnumerateArray()];
}
