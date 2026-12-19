using System.Text;
using NUnit.Framework;
using WDE.ClientData.Spells;

namespace WDE.ClientData.Test;

/// <summary>Description tokens substituted from a synthetic WotLK client.</summary>
public class SpellDescriptionRendererTests
{
    // $s1 with die sides (range), $o2 = points x ticks, $d from SpellDuration
    [TestCase(133, "Hurls a fiery ball that causes 14 to 22 Fire damage and an additional 2 Fire damage over 4 sec.")]
    // a description variable: ${$m1*5}
    [TestCase(139, "Heals the target for 45 over 15 sec.")]
    // a variable using another one with a talent condition (its base branch), and a condition kept in the text
    [TestCase(774, "Heals for 40 over 15 sec.‹if has aura 157642›  Extra. ‹end›")]
    // another spell's duration
    [TestCase(200, "Lasts as long as Fireball: 4 sec.")]
    public void RendersDescription(int spell, string expected)
    {
        using var client = SyntheticSpells.Wotlk();
        using var db = client.Open();
        var schema = SpellSchema.TryCreate(db)!;
        var renderer = new SpellDescriptionRenderer(schema);
        Assert.That(renderer.Render(spell, schema.GetString(spell, SpellFields.Description)), Is.EqualTo(expected));
    }

    [Test]
    public void RendersTooltip()
    {
        using var client = SyntheticSpells.Wotlk();
        using var db = client.Open();
        var schema = SpellSchema.TryCreate(db)!;
        var renderer = new SpellDescriptionRenderer(schema);
        Assert.That(renderer.Render(133, schema.GetString(133, SpellFields.AuraDescription)), Is.EqualTo("1 Fire damage every 2 seconds."));
    }

    [Test]
    public void RenderingIntoAReusedBuilderDoesNotAllocate()
    {
        using var client = SyntheticSpells.Wotlk();
        using var db = client.Open();
        var schema = SpellSchema.TryCreate(db)!;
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
        Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.EqualTo(0));
    }
}
