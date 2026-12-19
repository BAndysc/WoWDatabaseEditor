using NUnit.Framework;
using WDE.ClientData.Spells;

namespace WDE.ClientData.Test;

/// <summary>Known spells read through the build-independent spell schema on every configured client (see
/// <see cref="DbcdOracleTests"/> for the environment variables); ignored without client data.</summary>
public class SpellSchemaTests
{
    public static IEnumerable<TestCaseData> Sets() => DbcdOracleTests.Sets();

    [TestCaseSource(nameof(Sets))]
    public void ReadsKnownSpells(string folder, string build)
    {
        var definitions = Environment.GetEnvironmentVariable("WDE_TEST_DBD");
        if (string.IsNullOrEmpty(folder) || string.IsNullOrEmpty(definitions) || !Directory.Exists(folder))
            Assert.Ignore("no client data / definitions configured");

        using var db = new ClientDatabase(folder, new FolderDbdSource(definitions!), string.IsNullOrEmpty(build) ? null : build);
        var schema = SpellSchema.TryCreate(db);
        Assert.That(schema, Is.Not.Null);

        // Fireball: mage, fire, school damage on the enemy target
        Assert.That(schema!.GetName(133), Is.EqualTo("Fireball"));
        Assert.That(schema.GetLong(133, SpellFields.SpellClassSet), Is.EqualTo(3));
        Assert.That(schema.GetLong(133, SpellFields.SchoolMask), Is.EqualTo(4));
        Assert.That(schema.GetLong(133, SpellFields.Attributes, 0) & 0x10000, Is.Not.Zero);
        Assert.That(schema.GetLong(133, SpellFields.CastingTimeIndex), Is.Not.Zero);
        Assert.That(schema.GetLong(133, SpellFields.RangeIndex), Is.Not.Zero);
        Assert.That(schema.GetLong(133, SpellFields.StartRecoveryTime), Is.EqualTo(1500));
        bool damage = false;
        foreach (var effect in schema.Effects(133))
            if (effect.GetLong(SpellFields.Effect) == 2)
            {
                damage = true;
                Assert.That(effect.GetLong(SpellFields.ImplicitTarget, 0), Is.EqualTo(6));
            }
        Assert.That(damage, "Fireball deals school damage");

        // Summon Imp: summon pet effect, misc value = the imp's creature entry
        Assert.That(schema.GetName(688), Is.EqualTo("Summon Imp"));
        int effects = 0;
        foreach (var effect in schema.Effects(688))
        {
            effects++;
            Assert.That(effect.GetLong(SpellFields.Effect), Is.EqualTo(56));
            Assert.That(effect.GetLong(SpellFields.EffectMiscValue, 0), Is.EqualTo(416));
            Assert.That(effect.GetLong(SpellFields.ImplicitTarget, 0), Is.EqualTo(32));
        }
        Assert.That(effects, Is.EqualTo(1));
        Assert.That(schema.Exists(999999999), Is.False);
    }

    [TestCaseSource(nameof(Sets))]
    public void SpellReadsDoNotAllocate(string folder, string build)
    {
        var definitions = Environment.GetEnvironmentVariable("WDE_TEST_DBD");
        if (string.IsNullOrEmpty(folder) || string.IsNullOrEmpty(definitions) || !Directory.Exists(folder))
            Assert.Ignore("no client data / definitions configured");
        using var db = new ClientDatabase(folder, new FolderDbdSource(definitions!), string.IsNullOrEmpty(build) ? null : build);
        var schema = SpellSchema.TryCreate(db)!;
        long sum = 0;
        var ids = new[] { 133, 688 };
        void Work()
        {
            foreach (var id in ids)
            {
                sum += schema.GetNameUtf8(id).Length + schema.GetLong(id, SpellFields.Attributes, 1) + schema.GetLong(id, SpellFields.RecoveryTime);
                foreach (var effect in schema.Effects(id))
                    sum += effect.GetLong(SpellFields.ImplicitTarget, 1) + (long)effect.GetDouble(SpellFields.EffectBasePoints);
                foreach (var power in schema.Powers(id))
                    sum += power.Id;
            }
        }
        Work();
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; ++i)
            Work();
        Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.EqualTo(0), $"({sum})");
    }
}
