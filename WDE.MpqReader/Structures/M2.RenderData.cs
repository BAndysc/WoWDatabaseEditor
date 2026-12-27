using System;
using System.Collections.Generic;

namespace WDE.MpqReader.Structures;

/// <summary>What a batch of the model is tinted with: a color track and the weights of its textures (-1 = none).</summary>
public readonly record struct M2ColorSlot(short Color, short Weight1, short Weight2, short Weight3, bool WeightInAlpha);

/// <summary>Parts of a skeleton which can play another animation than the rest of the body.</summary>
public enum M2BoneRegion : byte
{
    Body = 0,
    UpperBody = 1,
    RightFingers = 2,
    LeftFingers = 3
}

public partial class M2
{
    private const int KeyBoneSpineLow = 4;
    private const int KeyBoneHead = 6;
    private const int KeyBoneFirstRightFinger = 8;
    private const int KeyBoneFirstLeftFinger = 13;
    private const int FingersInHand = 5;

    private M2ColorSlot[] colorSlots = Array.Empty<M2ColorSlot>();
    private byte[]? boneRegions;
    private bool hasUpperBody;
    private int spineBone = -1, headBone = -1;

    /// <summary>Distinct tints of the batches of the loaded skin, see <see cref="BuildColorSlots"/>.</summary>
    public ReadOnlySpan<M2ColorSlot> ColorSlots => colorSlots;
    public int ColorSlotCount => colorSlots.Length;

    /// <summary>Has to be called once, before the model is animated.</summary>
    public void BuildColorSlots(in M2Skin skin)
    {
        var slots = new List<M2ColorSlot>();
        foreach (var batch in skin.Batches)
        {
            var slot = GetColorSlot(in batch);
            if (!slots.Contains(slot))
                slots.Add(slot);
        }
        colorSlots = slots.ToArray();
    }

    public int GetColorSlotIndex(in M2Batch batch) => Array.IndexOf(colorSlots, GetColorSlot(in batch));

    /// <summary>Whether none of the animations of the model makes the batch see-through</summary>
    public bool IsAlwaysOpaque(in M2Batch batch)
    {
        var slot = GetColorSlot(in batch);
        return (slot.Color < 0 || IsAlwaysOne(in colors[slot.Color].alpha)) &&
               (!slot.WeightInAlpha || slot.Weight1 < 0 || IsAlwaysOne(in textureWeights[slot.Weight1].weight));
    }

    private static bool IsAlwaysOne(in M2Track<Fixed16> track)
    {
        for (int i = 0; i < track.values.Length; ++i)
            for (int j = 0; j < track.values[i].Length; ++j)
                if (track.values[i][j].Value < 0.999f)
                    return false;
        return true;
    }

    private M2ColorSlot GetColorSlot(in M2Batch batch)
    {
        const int alphaIgnoresWeight = 0x40;
        return new M2ColorSlot(
            batch.colorIndex >= 0 && batch.colorIndex < colors.Length ? batch.colorIndex : (short)-1,
            GetWeight(in batch, 0), GetWeight(in batch, 1), GetWeight(in batch, 2),
            (batch.flags & alphaIgnoresWeight) == 0);
    }

    private short GetWeight(in M2Batch batch, int texture)
    {
        int index = batch.textureTransparencyLookupId + texture;
        if (texture >= batch.textureCount || batch.textureTransparencyLookupId < 0 || index >= transparency_lookup_table.Length)
            return -1;
        var weight = transparency_lookup_table[index];
        return weight >= 0 && weight < textureWeights.Length ? weight : (short)-1;
    }

    /// <summary>Region of every bone, or an empty span when the whole model always moves as one.</summary>
    public ReadOnlySpan<byte> BoneRegions
    {
        get
        {
            if (boneRegions == null)
                BuildBoneRegions();
            return boneRegions;
        }
    }

    public bool HasUpperBody
    {
        get
        {
            if (boneRegions == null)
                BuildBoneRegions();
            return hasUpperBody;
        }
    }

    /// <summary>The bone which everything above the hips hangs on, -1 = the model has none</summary>
    public int SpineBone
    {
        get
        {
            if (boneRegions == null)
                BuildBoneRegions();
            return spineBone;
        }
    }

    /// <summary>-1 = the model has none</summary>
    public int HeadBone
    {
        get
        {
            if (boneRegions == null)
                BuildBoneRegions();
            return headBone;
        }
    }

    private void BuildBoneRegions()
    {
        var regions = new byte[bones.Length];
        spineBone = FindKeyBone(KeyBoneSpineLow);
        headBone = FindKeyBone(KeyBoneHead);
        int upperBody = spineBone >= 0 ? spineBone : headBone;

        bool any = false;
        for (int bone = 0; bone < regions.Length; ++bone)
        {
            int parent = bones[bone].parent_bone;
            var region = parent >= 0 && parent < bone ? regions[parent] : (byte)M2BoneRegion.Body;
            if (bone == upperBody)
                region = (byte)M2BoneRegion.UpperBody;
            regions[bone] = region;
            any |= region != 0;
        }
        for (int finger = 0; finger < FingersInHand; ++finger)
        {
            any |= MarkBranch(regions, FindKeyBone(KeyBoneFirstRightFinger + finger), M2BoneRegion.RightFingers);
            any |= MarkBranch(regions, FindKeyBone(KeyBoneFirstLeftFinger + finger), M2BoneRegion.LeftFingers);
        }
        // a root with everything under it is not an upper body
        hasUpperBody = upperBody > 0;
        boneRegions = any ? regions : Array.Empty<byte>();
    }

    private bool MarkBranch(byte[] regions, int root, M2BoneRegion region)
    {
        if (root < 0)
            return false;
        regions[root] = (byte)region;
        for (int bone = root + 1; bone < regions.Length; ++bone)
        {
            for (int parent = bones[bone].parent_bone; parent >= root; parent = bones[parent].parent_bone)
            {
                if (parent != root)
                    continue;
                regions[bone] = (byte)region;
                break;
            }
        }
        return true;
    }

    private int FindKeyBone(int keyBone)
    {
        if (keyBone >= boneIndicesById.Length)
            return -1;
        int bone = boneIndicesById[keyBone];
        return bone < bones.Length ? bone : -1;
    }
}
