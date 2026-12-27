using NUnit.Framework;
using WDE.SniffRenderer.Rendering;

namespace WDE.MapSpawns.Test;

public class PlayerAppearanceTests
{
    private static long Pack(int b0, int b1, int b2, int b3) => (uint)(b0 | b1 << 8 | b2 << 16 | b3 << 24);

    [Test]
    public void LegionLayoutHasSexAndFacialHairInTheLastByte()
    {
        var layout = PlayerFieldLayout.ForBuild(26124);
        var appearance = PlayerAppearanceDecoder.Apply(null, layout, Pack(4, 8, 0, 1), Pack(7, 7, 13, 4), Pack(0, 0, 0, 6))!;

        Assert.AreEqual(4, appearance.Race);
        Assert.AreEqual(8, appearance.Class);
        Assert.AreEqual(1, appearance.Sex);
        Assert.AreEqual(7, appearance.Skin);
        Assert.AreEqual(7, appearance.Face);
        Assert.AreEqual(13, appearance.HairStyle);
        Assert.AreEqual(4, appearance.HairColor);
        Assert.AreEqual(6, appearance.FacialHair);
    }

    [Test]
    public void LegionLayoutHasTheLooksOfAClassBeforeTheFacialHair()
    {
        var layout = PlayerFieldLayout.ForBuild(26124);
        // a demon hunter: tattoos 2, horns 5, blindfold 9
        var appearance = PlayerAppearanceDecoder.Apply(null, layout, Pack(10, 12, 0, 1), Pack(1, 1, 1, 1), Pack(2, 5, 9, 3))!;

        Assert.AreEqual(2, appearance.CustomDisplay0);
        Assert.AreEqual(5, appearance.CustomDisplay1);
        Assert.AreEqual(9, appearance.CustomDisplay2);
        Assert.AreEqual(3, appearance.FacialHair);

        // before Legion those bytes were something else
        var older = PlayerAppearanceDecoder.Apply(null, PlayerFieldLayout.ForBuild(12340), Pack(1, 2, 1, 0), Pack(4, 4, 2, 6), Pack(5, 7, 2, 1))!;
        Assert.AreEqual(0, older.CustomDisplay0);
        Assert.AreEqual(0, older.CustomDisplay1);
        Assert.AreEqual(0, older.CustomDisplay2);
    }

    [Test]
    public void OldLayoutHasSexInTheThirdByteAndFacialHairInTheFirst()
    {
        var layout = PlayerFieldLayout.ForBuild(12340);
        var appearance = PlayerAppearanceDecoder.Apply(null, layout, Pack(1, 2, 1, 0), Pack(4, 4, 2, 6), Pack(5, 0, 2, 1))!;

        Assert.AreEqual(1, appearance.Race);
        Assert.AreEqual(1, appearance.Sex);
        Assert.AreEqual(5, appearance.FacialHair);
    }

    [Test]
    public void WarlordsMovedOnlyTheSex()
    {
        var layout = PlayerFieldLayout.ForBuild(20779);
        Assert.AreEqual(3, layout.SexByteInUnitBytes0);
        Assert.AreEqual(0, layout.FacialHairByteInPlayerBytes2);
    }

    [Test]
    public void NothingKnownStaysNull()
    {
        Assert.IsNull(PlayerAppearanceDecoder.Apply(null, PlayerFieldLayout.ForBuild(26124), null, null, null));
    }

    [Test]
    public void UnchangedValuesKeepTheSameObject()
    {
        var layout = PlayerFieldLayout.ForBuild(26124);
        var first = PlayerAppearanceDecoder.Apply(null, layout, Pack(1, 2, 0, 0), Pack(4, 4, 2, 6), null)!;
        var same = PlayerAppearanceDecoder.Apply(first, layout, Pack(1, 2, 0, 0), null, null);
        Assert.AreSame(first, same);

        var changed = PlayerAppearanceDecoder.Apply(first, layout, null, Pack(4, 4, 3, 6), null)!;
        Assert.AreNotSame(first, changed);
        Assert.AreEqual(3, changed.HairStyle);
        Assert.AreEqual(1, changed.Race, "fields not in the update keep their value");
        Assert.AreEqual(2, first.HairStyle, "the old look is not touched");
    }

    [Test]
    public void SeparateValuesChangeOnlyWhatTheyCarry()
    {
        var first = PlayerAppearanceDecoder.Apply(null, 11, 7, 1, null, null)!;
        Assert.AreEqual(11, first.Race);
        Assert.AreEqual(1, first.Sex);

        var changed = PlayerAppearanceDecoder.Apply(first, null, null, 0, null, null)!;
        Assert.AreEqual(11, changed.Race, "a missing race is not a race 0");
        Assert.AreEqual(7, changed.Class);
        Assert.AreEqual(0, changed.Sex);
        Assert.AreSame(first, PlayerAppearanceDecoder.Apply(first, null, null, null, null, null));
    }

    [Test]
    public void ItemsAreKeptPerSlot()
    {
        var naked = new PlayerAppearance();
        var dressed = naked.WithItem(PlayerAppearance.SlotChest, 6123, 0).WithItem(PlayerAppearance.SlotMainHand, 2488, 1);

        Assert.AreEqual(0, naked.GetItem(PlayerAppearance.SlotChest));
        Assert.AreEqual(6123, dressed.GetItem(PlayerAppearance.SlotChest));
        Assert.AreEqual(2488, dressed.GetItem(PlayerAppearance.SlotMainHand));
        Assert.AreEqual(1, dressed.GetItemAppearanceMod(PlayerAppearance.SlotMainHand));
        Assert.AreSame(dressed, dressed.WithItem(PlayerAppearance.SlotChest, 6123, 0));
        Assert.AreNotEqual(naked, dressed);
        Assert.AreEqual(0, dressed.GetItem(99), "an unknown slot is empty");
        Assert.AreSame(dressed, dressed.WithItem(99, 1, 0));
    }

    [Test]
    public void LookChangesFollowTheReplayTime()
    {
        var obj = new SniffObject();
        var layout = PlayerFieldLayout.ForBuild(26124);
        var naked = PlayerAppearanceDecoder.Apply(null, layout, Pack(1, 2, 0, 0), Pack(4, 4, 2, 6), null)!;
        var dressed = naked.WithItem(PlayerAppearance.SlotChest, 6123, 0);
        obj.Appearance.Add(1000, naked);
        obj.Appearance.Add(5000, dressed);

        Assert.AreSame(naked, obj.Appearance.GetValueAt(2000));
        Assert.AreSame(dressed, obj.Appearance.GetValueAt(6000));
        Assert.AreSame(naked, obj.Appearance.GetValueAt(4999), "seeking back gives the old look again");
    }

    [Test]
    public void ObjectsWithoutPlayerFieldsHaveNoAppearance()
    {
        Assert.IsNull(new SniffObject().Appearance.GetValueAt(1000));
    }
}
