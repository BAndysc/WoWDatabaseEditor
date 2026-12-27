using WDE.MpqReader.DBC;
using System.Runtime.CompilerServices;
using TheEngine.ECS;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.MapRenderer.Managers;
using WDE.MapRenderer.Managers.Effects;
using WDE.MapRenderer.Managers.Entities;
using WDE.MpqReader.Structures;
using WDE.PacketViewer.Utils;
using WowPacketParser.Proto;

namespace WDE.SniffRenderer.Rendering;

/// <summary>Effects which are shown on the unit because of its auras</summary>
public struct ReplayAuras : IComponentData
{
    public const int MaxVisuals = 16;

    public struct Visual
    {
        public uint Spell;
        /// <summary>See <see cref="SpellVisualManager.StopGroup"/></summary>
        public int Group;
    }

    [InlineArray(MaxVisuals)]
    public struct VisualArray
    {
        private Visual first;
    }

    public VisualArray Visuals;
    public int VisualsCount;
    /// <summary>Which of the recorded lists of auras is shown, -1 = none</summary>
    public int Shown;
    /// <summary>Some aura has effects, but the unit was too far to show them</summary>
    public bool Incomplete;
    /// <summary>The spell which the unit keeps up (0 = none) and the effects shown for it</summary>
    public uint ChannelSpell;
    public int ChannelGroup;
    /// <summary>The visual which the server put on the unit without a spell (0 = none) and its effects</summary>
    public uint StateVisual;
    public int StateVisualGroup;
    /// <summary>What an aura makes the unit play as long as it is on it: an animation (-1 = none) or an anim kit (0 = none)</summary>
    public int StateAnimation;
    public uint StateAnimKit;

    public static ReplayAuras Create() => new() { Shown = -1, StateAnimation = -1 };
}

/// <summary>Shows casts, missiles, auras and the spells lying on the ground.</summary>
public sealed class ReplaySpellSystem : IDisposable
{
    private const int MaxImpacts = 8;
    // how far back to look for casts which are still going on after a jump
    private const int MaxCastsBack = 64;
    // units which were too far to show effects are tried again once in that many updates
    private const int RetryInterval = 32;

    private readonly record struct CastInProgress(SniffSpellCast Cast, int Caster, int Animation, int PrecastGroup);

    private readonly ReplayScene scene;
    private readonly SpellVisualManager visuals;
    private readonly SpellAreaSystem areas;
    private readonly M2EffectsManager effects;
    private readonly Entity[] areaEntities;
    private readonly ReplayChatWindow chat;
    private readonly ICachedDatabaseProvider databaseProvider;
    private readonly ISpellService spellService;
    private readonly AnimKitStore animKits;
    // casts are taken in time order while the replay plays forward
    private readonly List<CastInProgress> castsInProgress = new();
    private int nextCast;
    // visuals shown without a spell which last for some time: when they end and what to stop then
    private readonly List<(long End, int Group)> kitsInProgress = new();
    private int nextKit;
    private int nextVisual;
    private int updates;

    public ReplaySpellSystem(ReplayScene scene, IGameContext gameContext, ReplayChatWindow chat, ICachedDatabaseProvider databaseProvider, ISpellService spellService)
    {
        this.scene = scene;
        this.chat = chat;
        this.databaseProvider = databaseProvider;
        this.spellService = spellService;
        animKits = gameContext.DbcManager.AnimKitStore;
        visuals = gameContext.SpellVisualManager;
        areas = gameContext.SpellAreas;
        effects = gameContext.EffectsManager;
        areaEntities = new Entity[scene.Replay.SpellAreas.Count];
        scene.Leaving += StopAuras;
    }

    /// <summary>The tables of the client which say how spells look are read in the background</summary>
    public bool HasTables => visuals.Data != null;

    /// <summary>A jump in time: nothing of the old moment may stay (missiles in flight, impact effects,
    /// particles). Aura and cast visuals of the new moment are put back by the next update.</summary>
    public void Restart(long time)
    {
        visuals.Clear();
        areas.Restart();
        effects.ClearAll();
        castsInProgress.Clear();
        kitsInProgress.Clear();
        nextKit = FindFirstAfter(scene.Replay.SpellKits, time);
        nextVisual = FindFirstAfter(scene.Replay.SpellVisuals, time);
        foreach (var index in scene.Units)
        {
            scene.Get<ReplayAuras>(index) = ReplayAuras.Create();
            scene.Get<ReplayAnimation>(index).Cast = -1;
        }

        // first cast that starts after the new time; the ones still casting at it get their precast visual back
        var casts = scene.Replay.SpellCasts;
        int lo = 0, hi = casts.Count;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (casts[mid].StartTime <= time)
                lo = mid + 1;
            else
                hi = mid;
        }
        nextCast = lo;
        for (int i = lo - 1; i >= 0 && i >= lo - MaxCastsBack; --i)
        {
            if (casts[i].IsCastingAt(time))
                BeginCast(casts[i]);
        }
    }

    public void Update(in ReplayClock clock, bool isOnMap)
    {
        updates++;
        foreach (var index in scene.Units)
            UpdateAuras(index, clock.Time);
        if (isOnMap)
        {
            UpdateCasts(in clock);
            UpdateKits(in clock);
            UpdateVisuals(in clock);
        }
        // after the casts: a spell which is kept up goes on when its cast is over
        foreach (var index in scene.Units)
        {
            UpdateChannel(index, clock.Time);
            UpdateStateVisual(index, clock.Time);
        }
        UpdateAreas(clock.Time, isOnMap);
    }

    private void UpdateCasts(in ReplayClock clock)
    {
        var casts = scene.Replay.SpellCasts;
        while (nextCast < casts.Count && casts[nextCast].StartTime <= clock.Time)
        {
            var cast = casts[nextCast++];
            if (!clock.Steady)
                continue;
            WriteCast(cast);
            if (cast.Went && cast.GoTime <= clock.Time)
                SpellWent(cast); // instant
            else if (cast.IsCastingAt(clock.Time))
                BeginCast(cast);
        }

        for (int i = castsInProgress.Count - 1; i >= 0; --i)
        {
            var (cast, caster, animation, precastGroup) = castsInProgress[i];
            bool isCasting = cast.IsCastingAt(clock.Time);
            // also when it is casting: the caster could have been loaded only now
            if (scene.GetPresentUnit(caster) != null)
                scene.Get<ReplayAnimation>(caster).Cast = isCasting ? animation : -1;
            if (isCasting)
                continue;
            castsInProgress.RemoveAt(i);
            visuals.StopGroup(precastGroup);
            if (clock.Steady && cast.Went && cast.GoTime <= clock.Time)
                SpellWent(cast);
        }
    }

    private void UpdateKits(in ReplayClock clock)
    {
        var kits = scene.Replay.SpellKits;
        for (; nextKit < kits.Count && kits[nextKit].Time <= clock.Time; ++nextKit)
        {
            var kit = kits[nextKit];
            if (!clock.Steady || scene.GetShownUnit(kit.Unit) is not { } unit)
                continue;
            int group = visuals.PlayKit(kit.Kit, unit, kit.Duration > 0);
            if (kit.Duration > 0 && group != 0)
                kitsInProgress.Add((kit.Time + kit.Duration, group));
        }

        for (int i = kitsInProgress.Count - 1; i >= 0; --i)
        {
            if (kitsInProgress[i].End > clock.Time)
                continue;
            visuals.StopGroup(kitsInProgress[i].Group);
            kitsInProgress.RemoveAt(i);
        }
    }

    // the visuals of spells which the server showed without a cast
    private void UpdateVisuals(in ReplayClock clock)
    {
        var shown = scene.Replay.SpellVisuals;
        if (visuals.Data is not { } data)
            return; // the tables are still loading
        for (; nextVisual < shown.Count && shown[nextVisual].Time <= clock.Time; ++nextVisual)
        {
            var visual = shown[nextVisual];
            if (!clock.Steady || !data.TryGetVisual(visual.Visual, out var ofSpell))
                continue;
            var target = visual.Target.IsEmpty() ? null : scene.GetShownUnit(visual.Target);
            Vector3? to = visual.To == default ? null : visual.To;
            if (visual.Source.IsEmpty())
            {
                visuals.PlayKitAt(ofSpell.CastKit, Matrix.CreateTranslation(visual.From), true);
                visuals.LaunchMissile(ofSpell, visual.Speed, visual.From, target, to, visual.TravelMs);
            }
            else if (scene.GetShownUnit(visual.Source) is { } source)
            {
                visuals.PlayKit(ofSpell.CastKit, source, false);
                visuals.LaunchMissile(ofSpell, visual.Speed, source, target, to, visual.TravelMs);
            }
        }
    }

    /// <summary>Index of the first visual which starts after the time</summary>
    private static int FindFirstAfter(List<SniffSpellVisual> shown, long time)
    {
        int found = 0;
        while (found < shown.Count && shown[found].Time <= time)
            ++found; // there are only a few
        return found;
    }

    /// <summary>Index of the first kit which is shown after the time</summary>
    private static int FindFirstAfter(List<SniffSpellKit> kits, long time)
    {
        int lo = 0, hi = kits.Count;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (kits[mid].Time <= time)
                lo = mid + 1;
            else
                hi = mid;
        }
        return lo;
    }

    // the casts whose spell ties two units with a chain or a beam, null until the tables of visuals are there
    private List<(SniffSpellCast Cast, SpellVisualKit Kit, SpellVisual Visual, ChainTime Shown)>? chainCasts;

    private enum ChainTime
    {
        Aura,
        /// <summary>For a moment, between the caster and each one who was hit</summary>
        Cast
    }

    // how long a beam of a cast is seen: it goes out little by little
    private const int CastChainTime = 600;
    // the auras of somebody else which tie their unit to the one who put them on
    private readonly List<(SniffAuraLink Link, SpellVisualKit Kit, SpellVisual Visual)> chainAuras = new();
    private readonly List<(SniffChannel Channel, SpellVisualKit Kit, SpellVisual Visual)> chainChannels = new();
    private readonly HashSet<(UniversalGuid, UniversalGuid, uint)> chainsDrawn = new();

    private bool HasAura(UniversalGuid guid, uint spell, long time) =>
        scene.IndexOf(guid) is >= 0 and var index && scene.GetObject(index).Auras.GetValueAt(time).Contains(spell);

    /// <summary>Every frame: the chains and beams between a caster and its target, as long as the spell is on one
    /// of them (or is kept up). From the time alone, so it is right after any jump in time.</summary>
    public void DrawChains(long time)
    {
        if (visuals.Data is not { } data || !scene.IsOnMap)
            return;
        if (chainCasts == null)
        {
            chainCasts = new();
            foreach (var cast in scene.Replay.SpellCasts)
            {
                if (!cast.Went || !data.TryGetSpell(cast.Spell, out var visual, out _))
                    continue;
                if (data.TryGetKit(visual.CastKit, out var went) && went.Chains.Length > 0)
                    chainCasts.Add((cast, went, visual, ChainTime.Cast));
                if (data.TryGetKit(visual.StateKit, out var state) && state.Chains.Length > 0)
                    chainCasts.Add((cast, state, visual, ChainTime.Aura));
            }
            foreach (var channel in scene.Replay.Channels)
            {
                if (channel.Targets.Length > 0 && data.TryGetSpell(channel.Spell, out var visual, out _) &&
                    data.TryGetKit(visual.ChannelKit, out var kit) && kit.Chains.Length > 0)
                    chainChannels.Add((channel, kit, visual));
            }
            // what was already on when the sniff began, or was put on without a cast, is known from the aura itself
            foreach (var link in scene.Replay.AuraLinks)
            {
                if (data.TryGetSpell(link.Spell, out var visual, out _) && data.TryGetKit(visual.StateKit, out var state) && state.Chains.Length > 0)
                    chainAuras.Add((link, state, visual));
            }
        }
        if (chainCasts.Count == 0 && chainAuras.Count == 0 && chainChannels.Count == 0)
            return;

        chainsDrawn.Clear();
        foreach (var (link, kit, visual) in chainAuras)
        {
            if (link.From > time)
                break; // they are in the order of their start
            if (!link.IsOnAt(time) || !chainsDrawn.Add((link.Caster, link.Owner, link.Spell)))
                continue;
            if (scene.GetShownUnit(link.Caster) is { } from && scene.GetShownUnit(link.Owner) is { } to)
                DrawChain(kit, visual, from, to, time);
        }
        foreach (var (channel, kit, visual) in chainChannels)
        {
            if (channel.From > time)
                break; // these are too
            if (!channel.IsOnAt(time) || scene.GetShownUnit(channel.Caster) is not { } from)
                continue;
            foreach (var target in channel.Targets)
            {
                if (chainsDrawn.Add((channel.Caster, target, channel.Spell)) && scene.GetShownUnit(target) is { } to)
                    DrawChain(kit, visual, from, to, time);
            }
        }
        foreach (var (cast, kit, visual, shown) in chainCasts)
        {
            if (cast.StartTime > time)
                break;
            if (cast.GoTime > time)
                continue;
            if (shown == ChainTime.Cast)
            {
                if (time - cast.GoTime < CastChainTime)
                    DrawCastChain(cast, kit, visual, time, 1 - (time - cast.GoTime) / (float)CastChainTime);
                continue;
            }
            var target = !cast.Target.IsEmpty() ? cast.Target : cast.HitTargets.Length > 0 ? cast.HitTargets[0] : default;
            if (target.IsEmpty() || target == cast.Caster)
                continue;
            if (!(HasAura(target, cast.Spell, time) || HasAura(cast.Caster, cast.Spell, time)) || !chainsDrawn.Add((cast.Caster, target, cast.Spell)))
                continue;
            if (scene.GetShownUnit(cast.Caster) is { } from && scene.GetShownUnit(target) is { } to)
                DrawChain(kit, visual, from, to, time);
        }
    }

    private void DrawCastChain(SniffSpellCast cast, SpellVisualKit kit, SpellVisual visual, long time, float alpha)
    {
        if (scene.GetShownUnit(cast.Caster) is not { } caster)
            return;
        int drawn = 0;
        for (int i = 0; i < cast.HitTargets.Length && drawn < MaxImpacts; ++i)
        {
            if (cast.HitTargets[i] == cast.Caster || scene.GetShownUnit(cast.HitTargets[i]) is not { } hit)
                continue;
            DrawChain(kit, visual, caster, hit, time, alpha);
            drawn++;
        }
    }

    private void DrawChain(SpellVisualKit kit, SpellVisual visual, WorldObjectInstance from, WorldObjectInstance to, long time, float alpha = 1)
    {
        foreach (var chain in kit.Chains)
        {
            visuals.DrawChain(chain.Chain, from, to, chain.From >= 0 ? chain.From : visual.MissileAttachment,
                chain.To >= 0 ? chain.To : visual.MissileDestinationAttachment, alpha, time / 1000.0);
        }
    }

    /// <summary>A line in the chat window about a spell which a creature starts to cast</summary>
    private void WriteCast(SniffSpellCast cast)
    {
        if (!chat.ShowCasts || cast.Caster.Type is not (UniversalHighGuid.Creature or UniversalHighGuid.Vehicle or UniversalHighGuid.Pet))
            return;
        var caster = databaseProvider.GetCachedCreatureTemplate(cast.Caster.Entry)?.Name ??
                     scene.Replay.CreatureNames.GetValueOrDefault(cast.Caster.Entry) ?? "Creature";
        var spell = spellService.Exists(cast.Spell) ? spellService.GetName(cast.Spell) : null;
        chat.AddCast($"{caster} ({cast.Caster.Entry}) casts {spell ?? "spell"} ({cast.Spell})", cast.Spell);
    }

    /// <summary>What who casts does as long as the kit is on them, -1 = the kit doesn't say</summary>
    private int GetLastingAnimation(SpellVisualKit kit)
    {
        if (kit.Animation >= 0 || kit.AnimKit == 0 || !animKits.TryGetState(kit.AnimKit, out var state))
            return kit.Animation;
        return state.Body > 0 ? state.Body : state.UpperBody > 0 ? state.UpperBody : -1;
    }

    private void BeginCast(SniffSpellCast cast)
    {
        var caster = scene.IndexOf(cast.Caster);
        if (caster < 0 || visuals.Data is not { } data)
            return;
        int group = 0;
        int animation = (int)(cast.Target.IsEmpty() ? M2AnimationType.ReadySpellOmni : M2AnimationType.ReadySpellDirected);
        if (data.TryGetSpell(cast.Spell, out var visual, out _))
        {
            if (data.TryGetKit(visual.PrecastKit, out var kit) && GetLastingAnimation(kit) is >= 0 and var ofKit)
                animation = ofKit;
            if (scene.GetShownUnit(caster) is { } unit)
                group = visuals.PlayKit(visual.PrecastKit, unit, true);
        }
        castsInProgress.Add(new CastInProgress(cast, caster, animation, group));
        if (scene.GetPresentUnit(caster) != null)
            scene.Get<ReplayAnimation>(caster).Cast = animation;
    }

    private void SpellWent(SniffSpellCast cast)
    {
        if (visuals.Data is not { } data || !data.TryGetSpell(cast.Spell, out var visual, out var missileSpeed))
            return;
        var caster = scene.GetShownUnit(cast.Caster);
        if (caster != null)
        {
            visuals.PlayKit(visual.CastKit, caster, false);
            visuals.PlayKit(visual.CasterImpactKit, caster, false);
            if (data.TryGetKit(visual.CastKit, out var castKit))
            {
                if (castKit.Animation > 0)
                    caster.OneShotAnimation = (M2AnimationType)castKit.Animation;
                else if (castKit.AnimKit != 0 && animKits.TryGetAnimation(castKit.AnimKit, out var first) && first > 0)
                    caster.OneShotAnimation = (M2AnimationType)first;
            }
        }

        var mainTarget = !cast.Target.IsEmpty() ? cast.Target : cast.HitTargets.Length > 0 ? cast.HitTargets[0] : default;
        if (caster != null && visual.MissileModel != 0 && (missileSpeed > 0 || cast.MissileTravelTime != 0) && mainTarget != cast.Caster)
        {
            // each one who is hit has a missile of its own
            int launched = 0;
            for (int i = 0; i < cast.HitTargets.Length && launched < MaxImpacts; ++i)
            {
                if (cast.HitTargets[i] == cast.Caster || scene.GetShownUnit(cast.HitTargets[i]) is not { } hit)
                    continue;
                visuals.LaunchMissile(visual, missileSpeed, caster, hit, null, cast.MissileTravelTime, cast.MissilePitch);
                launched++;
            }
            if (launched > 0)
                return;
            var target = scene.GetShownUnit(mainTarget);
            if (target != null || cast.TargetPosition.HasValue)
            {
                visuals.LaunchMissile(visual, missileSpeed, caster, target, cast.TargetPosition, cast.MissileTravelTime, cast.MissilePitch);
                return;
            }
        }

        if (cast.TargetPosition is { } place)
            visuals.PlayKitAt(visual.InstantAreaKit, Matrix.CreateTranslation(place), true);

        // no missile: the impact shows at once on everything hit
        int shown = 0;
        for (int i = 0; i < cast.HitTargets.Length && shown < MaxImpacts; ++i)
        {
            if (scene.GetShownUnit(cast.HitTargets[i]) is not { } hit)
                continue;
            visuals.PlayKit(visual.ImpactKit, hit, false);
            visuals.PlayKit(visual.TargetImpactKit, hit, false);
            shown++;
        }
        if (shown == 0 && scene.GetShownUnit(mainTarget) is { } single)
            visuals.PlayKit(visual.ImpactKit, single, false);
    }

    private void UpdateAuras(int index, long time)
    {
        var recorded = scene.GetObject(index).Auras;
        ref var shown = ref scene.Get<ReplayAuras>(index);
        int current = Math.Max(0, recorded.GetIndexAt(time));
        if (current == shown.Shown && !(shown.Incomplete && (updates + index) % RetryInterval == 0))
            return;
        if (visuals.Data is not { } data)
            return; // tables still loading, try again on the next update

        var unit = scene.GetUnit(index);
        var auras = recorded.GetEntry(current).Value;
        for (int i = shown.VisualsCount - 1; i >= 0; --i)
        {
            if (auras.Contains(shown.Visuals[i].Spell))
                continue;
            visuals.StopGroup(shown.Visuals[i].Group);
            if (data.TryGetSpell(shown.Visuals[i].Spell, out var ended, out _))
                visuals.PlayKit(ended.StateDoneKit, unit, false);
            shown.Visuals[i] = shown.Visuals[--shown.VisualsCount];
        }

        shown.Shown = current;
        shown.Incomplete = false;
        // e.g. the arm held out by one who chokes somebody: the pose is a part of the look of the aura
        shown.StateAnimation = -1;
        shown.StateAnimKit = 0;
        for (int i = 0; i < auras.Count; ++i)
        {
            if (!data.TryGetSpell(auras[i], out var look, out _) || !data.TryGetKit(look.StateKit, out var stateKit))
                continue;
            if (stateKit.Animation > 0 && shown.StateAnimation < 0)
                shown.StateAnimation = stateKit.Animation;
            if (stateKit.AnimKit != 0 && shown.StateAnimKit == 0)
                shown.StateAnimKit = stateKit.AnimKit;
        }
        for (int i = 0; i < auras.Count; ++i)
        {
            if (HasVisual(in shown, auras[i]) || !data.TryGetSpell(auras[i], out var visual, out _) || visual.StateKit == 0)
                continue;
            int group = shown.VisualsCount < ReplayAuras.MaxVisuals ? visuals.PlayKit(visual.StateKit, unit, true) : 0;
            if (group == 0)
                shown.Incomplete = true;
            else
                shown.Visuals[shown.VisualsCount++] = new ReplayAuras.Visual { Spell = auras[i], Group = group };
        }
    }

    private void UpdateStateVisual(int index, long time)
    {
        uint wanted = scene.GetObject(index).StateVisual.GetValueAt(time);
        ref var shown = ref scene.Get<ReplayAuras>(index);
        if (wanted == shown.StateVisual || visuals.Data is not { } data)
            return;
        visuals.StopGroup(shown.StateVisualGroup);
        shown.StateVisual = wanted;
        shown.StateVisualGroup = wanted != 0 && data.TryGetVisual(wanted, out var visual)
            ? visuals.PlayKit(visual.StateKit, scene.GetUnit(index), true)
            : 0;
    }

    private void UpdateChannel(int index, long time)
    {
        uint spell = scene.GetObject(index).ChannelSpell.GetValueAt(time);
        ref var shown = ref scene.Get<ReplayAuras>(index);
        if (spell != shown.ChannelSpell && visuals.Data is { } data)
        {
            visuals.StopGroup(shown.ChannelGroup);
            if (shown.ChannelSpell != 0)
                scene.Get<ReplayAnimation>(index).Cast = -1;
            shown.ChannelSpell = spell;
            shown.ChannelGroup = spell != 0 && data.TryGetSpell(spell, out var visual, out _)
                ? visuals.PlayKit(visual.ChannelKit, scene.GetUnit(index), true)
                : 0;
        }

        if (shown.ChannelSpell == 0 || visuals.Data is not { } tables)
            return;
        // every time: the end of the cast took the animation away
        int animation = (int)M2AnimationType.ChannelCastOmni;
        if (tables.TryGetSpell(shown.ChannelSpell, out var channel, out _) && tables.TryGetKit(channel.ChannelKit, out var kit) &&
            GetLastingAnimation(kit) is >= 0 and var ofKit)
            animation = ofKit;
        scene.Get<ReplayAnimation>(index).Cast = animation;
    }

    private static bool HasVisual(in ReplayAuras auras, uint spell)
    {
        for (int i = 0; i < auras.VisualsCount; ++i)
            if (auras.Visuals[i].Spell == spell)
                return true;
        return false;
    }

    private void StopAuras(int index)
    {
        if (ReplayScene.IsGameObject(scene.GetGuid(index)))
            return;
        ref var shown = ref scene.Get<ReplayAuras>(index);
        for (int i = 0; i < shown.VisualsCount; ++i)
            visuals.StopGroup(shown.Visuals[i].Group);
        visuals.StopGroup(shown.ChannelGroup);
        visuals.StopGroup(shown.StateVisualGroup);
        shown = ReplayAuras.Create();
        // it can come back at another time, when it casts nothing
        scene.Get<ReplayAnimation>(index).Cast = -1;
    }

    private void UpdateAreas(long time, bool visible)
    {
        for (int i = 0; i < areaEntities.Length; ++i)
        {
            var area = scene.Replay.SpellAreas[i];
            bool exists = visible && area.ExistsAt(time);
            if (exists == (areaEntities[i] != Entity.Empty))
                continue;
            if (exists)
                areaEntities[i] = areas.Create(area.Spell, area.Position, area.Orientation, area.Radius);
            else
            {
                areas.Destroy(areaEntities[i]);
                areaEntities[i] = Entity.Empty;
            }
        }
    }

    public void Dispose()
    {
        scene.Leaving -= StopAuras;
        UpdateAreas(0, false);
        visuals.Clear();
        visuals.TimeScale = 1;
    }
}
