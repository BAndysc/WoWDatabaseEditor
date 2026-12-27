using System;
using NUnit.Framework;
using SixLabors.ImageSharp.PixelFormats;
using WDE.MapRenderer.Managers;

namespace WDE.MapSpawns.Test;

public class CharacterModelTests
{
    private static int[] Compute(CharacterGeosetInput input)
    {
        var groups = new int[CharacterGeosets.GroupCount];
        CharacterGeosets.Compute(in input, groups);
        return groups;
    }

    [Test]
    public void NakedCharacterShowsBodyHandsFeetAndEars()
    {
        var groups = Compute(new CharacterGeosetInput { Race = 1, HairKnown = true, HairGeoset = 5 });

        Assert.IsTrue(CharacterGeosets.IsActive(groups, 0), "body");
        Assert.IsTrue(CharacterGeosets.IsActive(groups, 5), "hair style");
        Assert.IsFalse(CharacterGeosets.IsActive(groups, 4), "another hair style");
        Assert.IsTrue(CharacterGeosets.IsActive(groups, 401));
        Assert.IsTrue(CharacterGeosets.IsActive(groups, 501));
        Assert.IsTrue(CharacterGeosets.IsActive(groups, 702));
        Assert.IsTrue(CharacterGeosets.IsActive(groups, 1301));
        Assert.IsFalse(CharacterGeosets.IsActive(groups, 1502), "no cloak");
        Assert.IsFalse(CharacterGeosets.IsActive(groups, 1202), "no tabard");
        Assert.IsTrue(CharacterGeosets.IsActive(groups, 3202), "the face of the newer models");
        Assert.IsFalse(CharacterGeosets.IsActive(groups, 3201), "what is left of the face under a helmet");
        Assert.IsFalse(CharacterGeosets.IsActive(groups, 6401), "groups nobody knows stay off");
    }

    [Test]
    public void UnknownOrBaldHairStyleShowsTheScalp()
    {
        Assert.AreEqual(1, Compute(new CharacterGeosetInput())[CharacterGeosets.Hair]);
        Assert.AreEqual(1, Compute(new CharacterGeosetInput { HairKnown = true, HairGeoset = 0, HairShowsScalp = true })[CharacterGeosets.Hair]);
    }

    [TestCase(2, 0, 1)] // a bald orc
    [TestCase(2, 5, 5)]
    [TestCase(52, 0, 0)] // a dragon without a crest
    public void LookWithoutHairHasTheTopOfTheHead(int race, int hair, int expected)
    {
        var groups = new int[CharacterGeosets.GroupCount];
        groups[CharacterGeosets.Hair] = hair;
        CharacterGeosets.CoverBaldHead(groups, race);
        Assert.AreEqual(expected, groups[CharacterGeosets.Hair]);
    }

    [Test]
    public void OfAFaceUnderAHelmetTheEdgeIsLeft()
    {
        var groups = Compute(new CharacterGeosetInput());
        CharacterGeosets.Hide(groups, 1UL << CharacterGeosets.Face);
        Assert.AreEqual(3201, groups[CharacterGeosets.Face]);
    }

    [Test]
    public void FacialHairColumnsGoToGroups100_300_200()
    {
        var groups = Compute(new CharacterGeosetInput { FacialKnown = true, Facial1 = 1, Facial2 = 2, Facial3 = 3, Facial4 = 4, Facial5 = 2 });

        Assert.AreEqual(101, groups[CharacterGeosets.Facial1]);
        Assert.AreEqual(302, groups[CharacterGeosets.Facial3]);
        Assert.AreEqual(203, groups[CharacterGeosets.Facial2]);
        Assert.AreEqual(1604, groups[CharacterGeosets.FacialJewelry]);
        Assert.AreEqual(1702, groups[CharacterGeosets.EyeGlow]);
    }

    [Test]
    public void ItemsSetTheirGroups()
    {
        var groups = Compute(new CharacterGeosetInput
        {
            Shirt = new ItemGeosetGroups(0, 1, 0),
            Chest = new ItemGeosetGroups(1, 0, 0),
            Legs = new ItemGeosetGroups(1, 2, 0),
            Boots = new ItemGeosetGroups(0, 0, 0),
            Cape = new ItemGeosetGroups(3, 0, 0),
            Belt = new ItemGeosetGroups(1, 0, 0),
            Shoulder = new ItemGeosetGroups(0, 0, 0),
        });

        Assert.AreEqual(802, groups[CharacterGeosets.Sleeves]);
        Assert.AreEqual(1002, groups[CharacterGeosets.Chest]);
        Assert.AreEqual(1102, groups[CharacterGeosets.Pants]);
        Assert.AreEqual(903, groups[CharacterGeosets.LegCuffs]);
        Assert.AreEqual(1504, groups[CharacterGeosets.Cloak]);
        Assert.AreEqual(1802, groups[CharacterGeosets.Belt]);
        Assert.AreEqual(2601, groups[CharacterGeosets.Shoulders]);
    }

    [Test]
    public void ShirtSleevesShowOnlyOnABareArm()
    {
        var input = new CharacterGeosetInput
        {
            Shirt = new ItemGeosetGroups(2, 0, 0),
            Chest = new ItemGeosetGroups(0, 0, 0),
        };
        Assert.AreEqual(803, Compute(input)[CharacterGeosets.Sleeves], "sleeveless chest");
        input.LowerArmCovered = true;
        Assert.AreEqual(801, Compute(input)[CharacterGeosets.Sleeves]);
        input.Chest = new ItemGeosetGroups(1, 0, 0);
        Assert.AreEqual(802, Compute(input)[CharacterGeosets.Sleeves], "chest wins");
    }

    [Test]
    public void TabardHidesShirtEdgeAndPantsFlaps()
    {
        var groups = Compute(new CharacterGeosetInput
        {
            Shirt = new ItemGeosetGroups(0, 1, 0),
            Legs = new ItemGeosetGroups(1, 0, 0),
            Tabard = new ItemGeosetGroups(1, 0, 0),
        });
        Assert.AreEqual(1202, groups[CharacterGeosets.Tabard]);
        Assert.AreEqual(1001, groups[CharacterGeosets.Chest]);
        Assert.AreEqual(1101, groups[CharacterGeosets.Pants]);
    }

    [Test]
    public void RobeHidesEverythingBelowIt()
    {
        var groups = Compute(new CharacterGeosetInput
        {
            Shirt = new ItemGeosetGroups(0, 1, 0),
            Chest = new ItemGeosetGroups(1, 0, 1),
            Legs = new ItemGeosetGroups(1, 2, 0),
            Boots = new ItemGeosetGroups(2, 0, 0),
            Tabard = new ItemGeosetGroups(1, 0, 0),
        });

        Assert.AreEqual(1302, groups[CharacterGeosets.Trousers]);
        Assert.IsFalse(CharacterGeosets.IsActive(groups, 501), "bare lower legs");
        Assert.IsFalse(CharacterGeosets.IsActive(groups, 503), "boots");
        Assert.AreEqual(901, groups[CharacterGeosets.LegCuffs]);
        Assert.IsFalse(CharacterGeosets.IsActive(groups, 1102), "pants");
        Assert.AreEqual(1201, groups[CharacterGeosets.Tabard]);
        Assert.AreEqual(1001, groups[CharacterGeosets.Chest]);
    }

    [Test]
    public void LegsModelReplacesPlainLegs()
    {
        var groups = Compute(new CharacterGeosetInput { Legs = new ItemGeosetGroups(3, 0, 0) });
        Assert.AreEqual(1104, groups[CharacterGeosets.Pants]);
        Assert.IsFalse(CharacterGeosets.IsActive(groups, 1301));
    }

    private static int Layer(CharacterItemSlot slot, CharacterTextureRegion region, int group1 = 0, int group3 = 0, bool robe = false)
    {
        var item = new ItemGeosetGroups(group1, 0, group3);
        return CharacterTextureCompositor.GetItemLayer(slot, region, in item, robe);
    }

    [Test]
    public void ItemsArePaintedInOrder()
    {
        var arm = CharacterTextureRegion.ArmLower;
        Assert.Less(Layer(CharacterItemSlot.Chest, arm), Layer(CharacterItemSlot.Wrist, arm));
        Assert.Greater(Layer(CharacterItemSlot.Chest, arm, group1: 1), Layer(CharacterItemSlot.Gloves, arm), "wide sleeves");
        Assert.Greater(Layer(CharacterItemSlot.Gloves, arm, group1: 1), Layer(CharacterItemSlot.Chest, arm, group1: 1), "wide gloves");

        var leg = CharacterTextureRegion.LegLower;
        Assert.Greater(Layer(CharacterItemSlot.Boots, leg), Layer(CharacterItemSlot.Chest, leg));
        Assert.Greater(Layer(CharacterItemSlot.Chest, leg, group3: 1), Layer(CharacterItemSlot.Boots, leg, group1: 1), "robe");
        Assert.Greater(Layer(CharacterItemSlot.Legs, leg, group3: 1), Layer(CharacterItemSlot.Boots, leg, group1: 1), "skirt");
        Assert.AreEqual(-1, Layer(CharacterItemSlot.Tabard, leg));
    }

    [Test]
    public void RobeNeedsNoLegs()
    {
        var groups = Compute(new CharacterGeosetInput { Chest = new ItemGeosetGroups(0, 0, 1) });
        Assert.AreEqual(1302, groups[CharacterGeosets.Trousers]);
    }

    [Test]
    public void BootsHideLegCuffsAndGlovesHideSleeves()
    {
        var groups = Compute(new CharacterGeosetInput
        {
            Chest = new ItemGeosetGroups(2, 0, 0),
            Legs = new ItemGeosetGroups(0, 2, 0),
            Boots = new ItemGeosetGroups(1, 0, 0),
            Gloves = new ItemGeosetGroups(2, 0, 0),
        });

        Assert.AreEqual(502, groups[CharacterGeosets.Boots]);
        Assert.AreEqual(901, groups[CharacterGeosets.LegCuffs]);
        Assert.AreEqual(403, groups[CharacterGeosets.Gloves]);
        Assert.AreEqual(801, groups[CharacterGeosets.Sleeves]);
    }

    [Test]
    public void PlainGlovesKeepTheSleeves()
    {
        var groups = Compute(new CharacterGeosetInput
        {
            Chest = new ItemGeosetGroups(2, 0, 0),
            Gloves = new ItemGeosetGroups(0, 0, 0),
        });
        Assert.AreEqual(803, groups[CharacterGeosets.Sleeves]);
    }

    [Test]
    public void HelmetHidesHairOnlyForTheRacesOfItsMask()
    {
        var input = new CharacterGeosetInput
        {
            HairKnown = true,
            HairGeoset = 5,
            FacialKnown = true,
            Facial1 = 3,
            Helm = new ItemGeosetGroups(0, 0, 0),
            HasHelmetVis = true,
            HelmetHidesHair = 0xFFFFFFBF, // everyone but race 6
            HelmetHidesFacial1 = 1u << 3,
            HelmetHidesEars = 1u << 1,
        };

        input.Race = 1;
        var human = Compute(input);
        Assert.AreEqual(1, human[CharacterGeosets.Hair]);
        Assert.AreEqual(103, human[CharacterGeosets.Facial1]);
        Assert.AreEqual(701, human[CharacterGeosets.Ears]);
        Assert.AreEqual(2702, human[CharacterGeosets.Helm]);

        input.Race = 6;
        var tauren = Compute(input);
        Assert.AreEqual(5, tauren[CharacterGeosets.Hair]);
        Assert.AreEqual(702, tauren[CharacterGeosets.Ears]);

        input.Race = 3;
        Assert.AreEqual(101, Compute(input)[CharacterGeosets.Facial1]);

        input.Race = 40; // no bit for races the mask can't hold
        Assert.AreEqual(5, Compute(input)[CharacterGeosets.Hair]);
    }

    [Test]
    public void HelmetMaskWithoutHelmDoesNothing()
    {
        var groups = Compute(new CharacterGeosetInput { Race = 1, HairKnown = true, HairGeoset = 5, HasHelmetVis = true, HelmetHidesHair = uint.MaxValue });
        Assert.AreEqual(5, groups[CharacterGeosets.Hair]);
    }

    [Test]
    public void TextureRegionsTileTheBodyTexture()
    {
        // the ten regions cover the square exactly once
        foreach (var size in new[] { 256, 512, 1024 })
        {
            var covered = new int[size * size];
            for (var region = CharacterTextureRegion.ArmUpper; region < CharacterTextureRegion.Whole; ++region)
            {
                var (x, y, w, h) = CharacterTextureCompositor.GetRegion(region, size);
                for (int yy = y; yy < y + h; ++yy)
                for (int xx = x; xx < x + w; ++xx)
                    covered[yy * size + xx]++;
            }
            Assert.IsTrue(Array.TrueForAll(covered, c => c == 1), "size " + size);
        }
        Assert.AreEqual((0, 0, 512, 512), CharacterTextureCompositor.GetRegion(CharacterTextureRegion.Whole, 512));
        Assert.AreEqual((256, 0, 256, 128), CharacterTextureCompositor.GetRegion(CharacterTextureRegion.TorsoUpper, 512));
        Assert.AreEqual((0, 384, 256, 128), CharacterTextureCompositor.GetRegion(CharacterTextureRegion.FaceLower, 512));
    }

    [Test]
    public void WideSkin_BodyInTheLeftSquare_FaceInTheRight()
    {
        Assert.AreEqual((256, 0, 256, 128), CharacterTextureCompositor.GetRegion(CharacterTextureRegion.TorsoUpper, 512, true));
        Assert.AreEqual((0, 0, 512, 512), CharacterTextureCompositor.GetRegion(CharacterTextureRegion.Whole, 512, true));
        Assert.AreEqual((512, 0, 512, 512), CharacterTextureCompositor.GetRegion(CharacterTextureRegion.FaceLower, 512, true));
        Assert.AreEqual((512, 0, 512, 512), CharacterTextureCompositor.GetRegion(CharacterTextureRegion.FaceUpper, 512, true));
    }

    [Test]
    public void WideSkin_Blend()
    {
        const int size = 4;
        var target = new Rgba32[size * 2 * size];
        var red = new Rgba32(255, 0, 0, 255);
        var green = new Rgba32(0, 255, 0, 255);
        var blue = new Rgba32(0, 0, 255, 255);

        // a square skin is only the body
        CharacterTextureCompositor.Blend(target, size, new[] { red }, 1, 1, CharacterTextureRegion.Whole, true, true);
        Assert.AreEqual(red, target[0]);
        Assert.AreEqual(red, target[3 * 8 + 3]);
        Assert.AreEqual(default(Rgba32), target[4]);

        // the face fills the right square
        CharacterTextureCompositor.Blend(target, size, new[] { green }, 1, 1, CharacterTextureRegion.FaceLower, false, true);
        Assert.AreEqual(green, target[4]);
        Assert.AreEqual(green, target[3 * 8 + 7]);
        Assert.AreEqual(red, target[3 * 8 + 3]);

        // a skin which is itself wide covers both
        CharacterTextureCompositor.Blend(target, size, new[] { blue, blue }, 2, 1, CharacterTextureRegion.Whole, true, true);
        Assert.AreEqual(blue, target[0]);
        Assert.AreEqual(blue, target[3 * 8 + 7]);
    }

    [Test]
    public void LayersBlendIntoTheirRegionOnly()
    {
        const int size = 256;
        var target = new Rgba32[size * size];
        var skin = new Rgba32[4 * 4];
        Array.Fill(skin, new Rgba32(200, 150, 100, 0)); // skins may come with an empty alpha channel
        CharacterTextureCompositor.Blend(target, size, skin, 4, 4, CharacterTextureRegion.Whole, true);
        Assert.AreEqual(new Rgba32(200, 150, 100, 0), target[0]);
        Assert.AreEqual(new Rgba32(200, 150, 100, 0), target[size * size - 1]);

        // a 2x1 item texture: left half solid blue, right half see-through
        var item = new[] { new Rgba32(0, 0, 255, 255), new Rgba32(255, 0, 0, 0) };
        CharacterTextureCompositor.Blend(target, size, item, 2, 1, CharacterTextureRegion.TorsoUpper);
        Assert.AreEqual(new Rgba32(0, 0, 255, 255), target[128], "left half of the torso");
        Assert.AreEqual(new Rgba32(200, 150, 100, 0), target[200], "see-through part keeps the skin");
        Assert.AreEqual(new Rgba32(200, 150, 100, 0), target[127], "arm region untouched");
        Assert.AreEqual(new Rgba32(200, 150, 100, 0), target[64 * size + 128], "below the torso untouched");

        var half = new[] { new Rgba32(0, 0, 0, 128) };
        CharacterTextureCompositor.Blend(target, size, half, 1, 1, CharacterTextureRegion.Foot);
        var foot = target[230 * size + 200];
        Assert.AreEqual(100, foot.R, 1);
        Assert.AreEqual(75, foot.G, 1);
        Assert.AreEqual(50, foot.B, 1);

        CharacterTextureCompositor.MakeOpaque(target);
        Assert.AreEqual(255, target[0].A);
    }

    [Test]
    public void BrokenLayerIsIgnored()
    {
        var target = new Rgba32[256 * 256];
        CharacterTextureCompositor.Blend(target, 256, new Rgba32[3], 2, 2, CharacterTextureRegion.Hand);
        CharacterTextureCompositor.Blend(target, 256, Array.Empty<Rgba32>(), 0, 0, CharacterTextureRegion.Hand);
        Assert.AreEqual(default(Rgba32), target[128 * 256]);
    }

    [Test]
    public void SameLookIsTheSameCacheKey()
    {
        var a = new CharacterAppearance { Race = 1, Sex = 1, Skin = 2, HairStyle = 3, Chest = 100, Cape = 7 };
        var b = a;
        Assert.AreEqual(a, b);
        Assert.AreEqual(a.GetHashCode(), b.GetHashCode());
        b.Cape = 8;
        Assert.AreNotEqual(a, b);
    }

    [Test]
    public void AlliedRacesFallBackToTheRaceTheyDescendFrom()
    {
        Assert.AreEqual(11, CharacterRaces.GetRelatedRace(30));
        Assert.AreEqual(4, CharacterRaces.GetRelatedRace(27));
        Assert.AreEqual(0, CharacterRaces.GetRelatedRace(25), "no older race has this body");
        Assert.AreEqual(0, CharacterRaces.GetRelatedRace(1));
    }
}
