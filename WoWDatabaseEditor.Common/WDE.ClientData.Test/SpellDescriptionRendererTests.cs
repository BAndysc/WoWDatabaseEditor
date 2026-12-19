using System.Text;
using NUnit.Framework;
using WDE.ClientData.Spells;

namespace WDE.ClientData.Test;

/// <summary>Descriptions rendered from real 3.3.5 client data (WDE_TEST_CLIENT_DATA must list a 3.3.5 folder).</summary>
public class SpellDescriptionRendererTests
{
    private static ClientDatabase? Open335()
    {
        var definitions = Environment.GetEnvironmentVariable("WDE_TEST_DBD");
        var sets = Environment.GetEnvironmentVariable("WDE_TEST_CLIENT_DATA");
        if (string.IsNullOrEmpty(definitions) || string.IsNullOrEmpty(sets))
            return null;
        foreach (var set in sets.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = set.Split('|');
            if (parts.Length > 1 && parts[1].StartsWith("3.3.5") && Directory.Exists(parts[0]))
                return new ClientDatabase(parts[0], new FolderDbdSource(definitions), parts[1]);
        }
        return null;
    }

    [TestCase(133, "Hurls a fiery ball that causes 14 to 22 Fire damage and an additional 2 Fire damage over 4 sec.")]
    [TestCase(172, "Corrupts the target, causing 40 Shadow damage over 12 sec.")]
    // $<total> description variable
    [TestCase(139, "Heals the target for 45 over 15 sec.")]
    // ${$m1*5*$<mult>}: mult -> genesis5 -> ... -> genesis1 chain of talent conditions, base branch
    [TestCase(774, "Heals the target for 40 over 15 sec.")]
    // $6788d: another spell's duration
    [TestCase(17, "Draws on the soul of the friendly target to shield them, absorbing 44 damage.  Lasts 30 sec.  While the shield holds, spellcasting will not be interrupted by damage.  Once shielded, the target cannot be shielded again for 15 sec.")]
    public void RendersDescription(int spell, string expected)
    {
        using var db = Open335();
        if (db == null)
            Assert.Ignore("no 3.3.5 client data configured");
        var schema = SpellSchema.TryCreate(db!)!;
        var renderer = new SpellDescriptionRenderer(schema);
        Assert.That(renderer.Render(spell, schema.GetString(spell, SpellFields.Description)), Is.EqualTo(expected));
    }

    [Test]
    public void RenderingAllocatesOnlyItsOutput()
    {
        using var db = Open335();
        if (db == null)
            Assert.Ignore("no 3.3.5 client data configured");
        var schema = SpellSchema.TryCreate(db!)!;
        var renderer = new SpellDescriptionRenderer(schema);
        var description = schema.GetString(774, SpellFields.Description);
        var output = new StringBuilder(1024);
        renderer.Render(774, description, output);
        output.Clear();
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; ++i)
        {
            renderer.Render(774, description, output);
            output.Clear();
        }
        // rendering into a reused builder: scratch builders and decoded texts are pooled, nothing per token
        Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.EqualTo(0));
    }
}
