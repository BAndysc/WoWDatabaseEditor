using System.Text;
using NUnit.Framework;
using WDE.ClientData.Spells;

namespace WDE.ClientData.Test;

/// <summary>The build-independent spell schema on synthetic WotLK and Cata+ clients.</summary>
public class SpellSchemaTests
{
    [Test]
    public void WotlkLayout_OneSpellTableWithEffectArrays()
    {
        using var client = SyntheticSpells.Wotlk();
        using var db = client.Open();
        var schema = SpellSchema.TryCreate(db)!;

        Assert.That(schema.GetName(133), Is.EqualTo("Fireball"));
        Assert.That(schema.GetString(133, SpellFields.NameSubtext), Is.EqualTo("Rank 1"));
        Assert.That(schema.TableOf(SpellFields.SchoolMask), Is.EqualTo("Spell"));
        Assert.That(schema.GetLong(133, SpellFields.SchoolMask), Is.EqualTo(4));
        Assert.That(schema.GetLong(133, SpellFields.SpellClassMask, 2), Is.EqualTo(8));
        // Attributes, AttributesEx, ... are one logical field
        Assert.That(schema.GetLong(688, SpellFields.Attributes, 0), Is.EqualTo(0x10000));
        Assert.That(schema.GetLong(688, SpellFields.Attributes, 1), Is.EqualTo(0x20001));
        Assert.That(schema.Has(SpellFields.Attributes, 2), Is.False);
        Assert.That(schema.Has(SpellFields.MaxTargets), Is.False);

        var effects = new List<(int index, long type, long aura, double points, long targetB)>();
        foreach (var effect in schema.Effects(133))
            effects.Add((effect.Index, effect.GetLong(SpellFields.Effect), effect.GetLong(SpellFields.EffectAura),
                effect.GetDouble(SpellFields.EffectBasePoints), effect.GetLong(SpellFields.ImplicitTarget, 1)));
        Assert.That(effects, Is.EqualTo(new[] { (0, 2L, 0L, 13.0, 0L), (1, 6L, 3L, 0.0, 0L) }));

        foreach (var effect in schema.Effects(688))
        {
            Assert.That(effect.GetLong(SpellFields.EffectMiscValue, 0), Is.EqualTo(416));
            Assert.That(effect.GetLong(SpellFields.ImplicitTarget, 0), Is.EqualTo(32));
        }
        Assert.That(schema.Effects(688).Count(), Is.EqualTo(1));
        Assert.That(schema.Exists(999), Is.False);
        Assert.That((schema.DurationMs(133), schema.DurationMs(688)), Is.EqualTo((4000L, 0L)));
        // this client has no ranges
        Assert.That(schema.RangeOf(133), Is.Null);
    }

    [Test]
    public void CataLayout_SplitTables()
    {
        using var client = SyntheticSpells.Cata();
        using var db = client.Open();
        var schema = SpellSchema.TryCreate(db)!;

        Assert.That(schema.GetLong(133, SpellFields.Attributes, 1), Is.EqualTo(0x40));
        // through Spell.AuraOptionsID -> SpellAuraOptions
        Assert.That(schema.TableOf(SpellFields.ProcChance), Is.EqualTo("SpellAuraOptions"));
        Assert.That(schema.GetLong(133, SpellFields.ProcChance), Is.EqualTo(101));
        Assert.That(schema.GetLong(133, SpellFields.CumulativeAura), Is.EqualTo(3));
        Assert.That(schema.TryGetLong(300, SpellFields.ProcChance, 0, out _), Is.False, "no aura options row");
        // SpellCooldowns rows by SpellID: the base difficulty's
        Assert.That(schema.GetLong(133, SpellFields.RecoveryTime), Is.EqualTo(5000));

        var effects = new Dictionary<int, (long type, long targetB, long miscB, long period)>();
        foreach (var effect in schema.Effects(133))
            effects[effect.Index] = (effect.GetLong(SpellFields.Effect), effect.GetLong(SpellFields.ImplicitTarget, 1),
                effect.GetLong(SpellFields.EffectMiscValue, 1), effect.GetLong(SpellFields.EffectAuraPeriod));
        Assert.That(effects[0], Is.EqualTo((2L, 0L, 0L, 0L)));
        Assert.That(effects[1], Is.EqualTo((6L, 15L, 7L, 2000L)));
    }

    [Test]
    public void ReverseLookups()
    {
        using var client = SyntheticSpells.Wotlk();
        using var db = client.Open();
        var schema = SpellSchema.TryCreate(db)!;
        Assert.That(schema.Reverse.TriggeredBy(133).ToArray(), Is.EqualTo(new[] { 200 }));
        Assert.That(schema.Reverse.TriggeredBy(688).ToArray(), Is.Empty);
        Assert.That(schema.Reverse.SpellsOfFamily(3).ToArray(), Is.EqualTo(new[] { 133, 200 }));
    }

    [Test]
    public void SpellReadsDoNotAllocate()
    {
        using var client = SyntheticSpells.Cata();
        using var db = client.Open();
        var schema = SpellSchema.TryCreate(db)!;
        long sum = 0;
        void Work()
        {
            sum += schema.GetNameUtf8(133).Length + schema.GetLong(133, SpellFields.Attributes, 1) +
                   schema.GetLong(133, SpellFields.ProcChance) + schema.GetLong(133, SpellFields.RecoveryTime);
            foreach (var effect in schema.Effects(133))
                sum += effect.GetLong(SpellFields.ImplicitTarget, 1) + (long)effect.GetDouble(SpellFields.EffectBasePoints);
        }
        Work();
        var allocated = Allocations.Of(() =>
        {
            for (int i = 0; i < 1000; ++i)
                Work();
        });
        Assert.That(allocated, Is.EqualTo(0), $"({sum})");
    }
}
