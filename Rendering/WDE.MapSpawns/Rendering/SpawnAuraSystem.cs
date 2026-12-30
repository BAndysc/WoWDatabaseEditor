using TheEngine.Structures;
using WDE.MapRenderer;
using WDE.MapRenderer.Managers;
using WDE.MapRenderer.Managers.Effects;
using WDE.MapRenderer.Managers.Entities;
using WDE.MapSpawns.ViewModels;
using WDE.MpqReader.DBC;
using WDE.MpqReader.Structures;

namespace WDE.MapSpawns.Rendering;

/// <summary>Shows what the auras of the database look like on the creatures which have them.</summary>
public sealed class SpawnAuraSystem(IGameContext gameContext, RenderLayer layer, Func<SpawnInstance, bool> isShown)
{
    /// <summary>Each creature is looked at only once in so many frames.</summary>
    private const int LookInterval = 16;
    /// <summary>The rest of the effects is left for a replay.</summary>
    private const int MostEffects = 160;

    private readonly SpellVisualManager visuals = gameContext.SpellVisualManager;
    private readonly List<Wearer> wearers = new();
    private int frame;

    /// <summary>A creature with its effects. Disposed before the creature is.</summary>
    private sealed class Wearer(SpawnAuraSystem system, CreatureSpawnInstance spawn, CreatureInstance creature) : IDisposable
    {
        public readonly CreatureSpawnInstance Spawn = spawn;
        public readonly CreatureInstance Creature = creature;
        /// <summary>The kits which its auras show, null = the tables of the client are not read yet</summary>
        public uint[]? Kits;
        /// <summary>See <see cref="SpellVisualManager.StopGroup"/>, 0 = not shown</summary>
        public int[] Groups = [];
        public int Generation;

        public void Dispose()
        {
            system.Hide(this);
            system.wearers.Remove(this);
        }
    }

    /// <summary>The creature is in the world now.</summary>
    public void Add(CreatureSpawnInstance spawn, CreatureInstance creature)
    {
        if (spawn.Auras.Spells.Count == 0)
            return;
        var wearer = new Wearer(this, spawn, creature);
        spawn.AuraEffects = wearer;
        wearers.Add(wearer);
    }

    public void Update()
    {
        if (wearers.Count == 0 || visuals.Data is not { } tables)
            return;
        frame = (frame + 1) % LookInterval;
        for (int i = frame; i < wearers.Count; i += LookInterval)
        {
            var wearer = wearers[i];
            if (wearer.Kits == null)
                Prepare(wearer, tables);
            if (wearer.Groups.Length == 0)
                continue;
            if (isShown(wearer.Spawn) && visuals.IsInReach(wearer.Creature.Position))
                Show(wearer);
            else
                Hide(wearer);
        }
    }

    private void Prepare(Wearer wearer, SpellVisualData tables)
    {
        var kits = new List<uint>();
        var animation = -1;
        foreach (var spell in wearer.Spawn.Auras.Spells)
        {
            if (!tables.TryGetSpell(spell, out var visual, out _) || !tables.TryGetKit(visual.StateKit, out var kit))
                continue;
            if (kit.Effects.Length > 0)
                kits.Add(visual.StateKit);
            // who lies dead can do so in the water, but nothing else
            if (animation <= 0 && visuals.GetLastingAnimation(kit) is > 0 and var ofKit
                && (!wearer.Spawn.Auras.LiesDead || ofKit is (int)M2AnimationType.Drowned))
                animation = ofKit;
        }
        wearer.Kits = [.. kits];
        wearer.Groups = new int[kits.Count];
        // what the database lets it do goes first
        if (animation > 0 && (wearer.Spawn.Auras.LiesDead || wearer.Spawn.Addon is { Emote: 0, StandState: 0 }))
            wearer.Creature.Animation = (M2AnimationType)animation;
    }

    private void Show(Wearer wearer)
    {
        if (wearer.Generation != visuals.Generation)
            Array.Clear(wearer.Groups);
        wearer.Generation = visuals.Generation;
        for (int i = 0; i < wearer.Groups.Length; ++i)
            if (wearer.Groups[i] == 0 && visuals.ActiveCount < MostEffects)
                wearer.Groups[i] = visuals.PlayKit(wearer.Kits![i], wearer.Creature, true, layer);
    }

    private void Hide(Wearer wearer)
    {
        if (wearer.Generation == visuals.Generation)
            foreach (var group in wearer.Groups)
                visuals.StopGroup(group);
        Array.Clear(wearer.Groups);
    }
}
