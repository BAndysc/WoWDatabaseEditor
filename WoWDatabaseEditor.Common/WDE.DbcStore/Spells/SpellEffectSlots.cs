using System;

namespace WDE.DbcStore.Spells;

/// <summary>The effects of a spell by their index. The client files have them in any order.</summary>
public static class SpellEffectSlots
{
    /// <summary>Puts the effect at its index and keeps all others.</summary>
    public static void Put<T>(ref T[]? effects, uint index, T effect) where T : class
    {
        if (effects == null || effects.Length <= index)
            Array.Resize(ref effects, (int)index + 1);
        effects[index] = effect;
    }
}
