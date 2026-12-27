using SixLabors.ImageSharp.PixelFormats;
using WDE.MpqReader.DBC;

namespace WDE.MapRenderer.Managers;

public enum CharacterTextureRegion
{
    ArmUpper,
    ArmLower,
    Hand,
    TorsoUpper,
    TorsoLower,
    LegUpper,
    LegLower,
    Foot,
    FaceUpper,
    FaceLower,
    Whole
}

public enum CharacterItemSlot
{
    Shirt,
    Chest,
    Belt,
    Legs,
    Boots,
    Wrist,
    Gloves,
    Tabard
}

/// <summary>
/// Paints the body texture of a character: skin, face, hair, underwear and the texture parts of the worn
/// armor, each into its fixed region of one square texture (the layout of the original character models,
/// described on wowdev.wiki DB/CharComponentTextureSections; newer layouts are tables in the client data).
/// </summary>
public static class CharacterTextureCompositor
{
    // the item texture regions in ItemDisplayInfo column order
    public const int ItemRegionCount = 8;

    private static readonly string[] itemFolders =
    {
        "ArmUpperTexture", "ArmLowerTexture", "HandTexture", "TorsoUpperTexture",
        "TorsoLowerTexture", "LegUpperTexture", "LegLowerTexture", "FootTexture"
    };

    /// <summary>Folder (below Item\TextureComponents) of the item textures of the region.</summary>
    public static string ItemFolder(CharacterTextureRegion region) => itemFolders[(int)region];

    /// <summary>Order in which the items are painted over a region, lower first; -1 = the item is not painted there.</summary>
    /// <param name="robeWorn">whether the chest item is a robe</param>
    /// <param name="slot">where the item is worn</param>
    /// <param name="region">the part of the skin texture</param>
    /// <param name="item">which parts of the model the item changes</param>
    public static int GetItemLayer(CharacterItemSlot slot, CharacterTextureRegion region, in ItemGeosetGroups item, bool robeWorn)
    {
        return (region, slot) switch
        {
            (CharacterTextureRegion.ArmUpper, CharacterItemSlot.Shirt) => 0,
            (CharacterTextureRegion.ArmUpper, CharacterItemSlot.Chest) => 1,

            // wide sleeves hang over the bracers and tight gloves, wide gloves over all
            (CharacterTextureRegion.ArmLower, CharacterItemSlot.Shirt) => 0,
            (CharacterTextureRegion.ArmLower, CharacterItemSlot.Chest) => item.Group1 > 0 ? 5 : 1,
            (CharacterTextureRegion.ArmLower, CharacterItemSlot.Wrist) => 2,
            (CharacterTextureRegion.ArmLower, CharacterItemSlot.Gloves) => item.Group1 > 0 ? 6 : 3,

            (CharacterTextureRegion.Hand, CharacterItemSlot.Gloves) => 0,

            (CharacterTextureRegion.TorsoUpper or CharacterTextureRegion.TorsoLower, CharacterItemSlot.Shirt) => 0,
            (CharacterTextureRegion.TorsoUpper or CharacterTextureRegion.TorsoLower, CharacterItemSlot.Chest) => 1,
            (CharacterTextureRegion.TorsoUpper or CharacterTextureRegion.TorsoLower, CharacterItemSlot.Tabard) => 4,
            (CharacterTextureRegion.TorsoLower, CharacterItemSlot.Belt) => 5,

            (CharacterTextureRegion.LegUpper, CharacterItemSlot.Legs) => 0,
            (CharacterTextureRegion.LegUpper, CharacterItemSlot.Chest) => 1,
            (CharacterTextureRegion.LegUpper, CharacterItemSlot.Belt) => 2,

            // robes and skirts hang over the boots
            (CharacterTextureRegion.LegLower, CharacterItemSlot.Legs) => item.Group3 > 0 ? (robeWorn ? 3 : 4) : 0,
            (CharacterTextureRegion.LegLower, CharacterItemSlot.Chest) => item.Group3 > 0 ? 4 : 1,
            (CharacterTextureRegion.LegLower, CharacterItemSlot.Boots) => item.Group1 > 0 ? 3 : 2,

            (CharacterTextureRegion.Foot, CharacterItemSlot.Boots) => 0,
            _ => -1
        };
    }

    /// <summary>The rectangle of the region in a texture of size x size pixels; in a <paramref name="wide"/> one
    /// (twice as wide as high, of the newer character models) the body is the left square and the face the right.</summary>
    public static (int X, int Y, int Width, int Height) GetRegion(CharacterTextureRegion region, int size, bool wide = false)
    {
        if (wide && region is CharacterTextureRegion.FaceUpper or CharacterTextureRegion.FaceLower)
            return (size, 0, size, size);

        // in 1/256 of the texture
        var (x, y, w, h) = region switch
        {
            CharacterTextureRegion.ArmUpper => (0, 0, 128, 64),
            CharacterTextureRegion.ArmLower => (0, 64, 128, 64),
            CharacterTextureRegion.Hand => (0, 128, 128, 32),
            CharacterTextureRegion.FaceUpper => (0, 160, 128, 32),
            CharacterTextureRegion.FaceLower => (0, 192, 128, 64),
            CharacterTextureRegion.TorsoUpper => (128, 0, 128, 64),
            CharacterTextureRegion.TorsoLower => (128, 64, 128, 32),
            CharacterTextureRegion.LegUpper => (128, 96, 128, 64),
            CharacterTextureRegion.LegLower => (128, 160, 128, 64),
            CharacterTextureRegion.Foot => (128, 224, 128, 32),
            _ => (0, 0, 256, 256)
        };
        return (x * size / 256, y * size / 256, w * size / 256, h * size / 256);
    }

    /// <summary>Blends the source image over the region of the target (size x size pixels), scaled to fit.
    /// The skin itself goes in with <paramref name="ignoreAlpha"/>: it is the bottom layer.</summary>
    public static void Blend(Span<Rgba32> target, int size, ReadOnlySpan<Rgba32> source, int sourceWidth, int sourceHeight,
        CharacterTextureRegion region, bool ignoreAlpha = false, bool wide = false)
    {
        if (sourceWidth <= 0 || sourceHeight <= 0 || source.Length < sourceWidth * sourceHeight)
            return;
        var (left, top, width, height) = GetRegion(region, size, wide);
        int stride = wide ? size * 2 : size;
        // a skin which is itself wide has the face in it
        if (wide && region == CharacterTextureRegion.Whole && sourceWidth >= sourceHeight * 2)
            width = stride;
        for (int y = 0; y < height; ++y)
        {
            int sourceRow = y * sourceHeight / height * sourceWidth;
            int targetRow = (top + y) * stride + left;
            for (int x = 0; x < width; ++x)
            {
                var pixel = source[sourceRow + x * sourceWidth / width];
                if (pixel.A == 0 && !ignoreAlpha)
                    continue;
                ref var dest = ref target[targetRow + x];
                if (pixel.A == 255 || ignoreAlpha)
                {
                    dest = pixel;
                    continue;
                }
                int a = pixel.A;
                dest.R = (byte)((pixel.R * a + dest.R * (255 - a) + 127) / 255);
                dest.G = (byte)((pixel.G * a + dest.G * (255 - a) + 127) / 255);
                dest.B = (byte)((pixel.B * a + dest.B * (255 - a) + 127) / 255);
                dest.A = (byte)Math.Max(dest.A, a);
            }
        }
    }

    // ChrModelTextureLayer.BlendMode
    private const int BlendCopy = 1, BlendMultiply = 4, BlendOverlay = 6, BlendScreen = 7;

    /// <summary>Paints a picture over a part of a skin whose layers are told by the tables of the newer clients.</summary>
    /// <param name="target">width x height pixels</param>
    /// <param name="mode">ChrModelTextureLayer.BlendMode: how the picture mixes with what is below it</param>
    public static void Paint(Span<Rgba32> target, int width, int height, ReadOnlySpan<Rgba32> source, int sourceWidth, int sourceHeight,
        CharacterSkinPlace place, int mode)
    {
        if (sourceWidth <= 0 || sourceHeight <= 0 || source.Length < sourceWidth * sourceHeight)
            return;
        int left = place.IsWhole ? 0 : place.X * height / 256, top = place.IsWhole ? 0 : place.Y * height / 256;
        int across = place.IsWhole ? width : Math.Min(place.Width * height / 256, width - left);
        int down = place.IsWhole ? height : Math.Min(place.Height * height / 256, height - top);
        for (int y = 0; y < down; ++y)
        {
            var from = source.Slice(y * sourceHeight / down * sourceWidth, sourceWidth);
            var to = target.Slice((top + y) * width + left, across);
            for (int x = 0; x < across; ++x)
            {
                var pixel = from[x * sourceWidth / across];
                ref var dest = ref to[x];
                if (mode == BlendCopy)
                {
                    dest = pixel;
                    continue;
                }
                int a = pixel.A;
                if (a == 0)
                    continue;
                dest.R = Mix(dest.R, pixel.R, a, mode);
                dest.G = Mix(dest.G, pixel.G, a, mode);
                dest.B = Mix(dest.B, pixel.B, a, mode);
            }
        }
    }

    private static byte Mix(int below, int above, int alpha, int mode)
    {
        int mixed = mode switch
        {
            BlendMultiply => below * above / 255,
            BlendScreen => 255 - (255 - below) * (255 - above) / 255,
            BlendOverlay => below < 128 ? 2 * below * above / 255 : 255 - 2 * (255 - below) * (255 - above) / 255,
            _ => above
        };
        return (byte)((mixed * alpha + below * (255 - alpha) + 127) / 255);
    }

    /// <summary>The body is drawn opaque, whatever alpha the skin texture has.</summary>
    public static void MakeOpaque(Span<Rgba32> target)
    {
        for (int i = 0; i < target.Length; ++i)
            target[i].A = 255;
    }
}
