using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.Module.Attributes;
using WDE.SqlQueryGenerator;
using WowPacketParser.Proto;
using WowPacketParser.Proto.Processing;

namespace WDE.PacketViewer.Processing.Processors;

[AutoRegister]
public class SpellTargetsDumper : PacketProcessor<bool>, IPacketTextDumper, IUnfilteredTwoStepPacketBoolProcessor
{
    private const int ConditionSourceImplicitTarget = 13;
    private const int ConditionTypeEntryGuid = 31;
    private const int ConditionEntryGuidCreatureType = 3;
    private const int ConditionEntryGuidPlayerType = 4;

    private readonly ISpellService spellService;
    private long lastMapId = -1;

    private readonly Dictionary<uint, SpellDestination> targets = new();
    private readonly Dictionary<uint, float> summonOrientations = new();
    private readonly Dictionary<uint, HashSet<SpellHitTarget>> hitEntries = new();

    private readonly record struct SpellDestination(long Map, Vec3 Position, float? Orientation);

    /// <param name="Type">as in the condition: creature or player</param>
    /// <param name="Entry">0 = any</param>
    private readonly record struct SpellHitTarget(int Type, uint Entry);

    public SpellTargetsDumper(IDbcSpellService spellService)
    {
        this.spellService = spellService;
    }

    public Task<string> Generate()
    {
        var trans = Queries.BeginTransaction(DataDatabaseType.World);
        foreach (var (spell, dest) in targets)
            if (spellService.Exists(spell))
                AddPosition(trans, spell, dest);
        trans.BlankLine();
        foreach (var (spell, hits) in hitEntries)
            if (spellService.Exists(spell))
                AddConditions(trans, spell, hits);
        return Task.FromResult(trans.Close().ToString() ?? "");
    }

    private void AddPosition(IMultiQuery trans, uint spell, SpellDestination dest)
    {
        var effects = EffectsWithTarget(spell, target => target == SpellTarget.DestDb);
        if (effects.Count == 0)
            return;

        var name = spellService.GetName(spell);
        trans.Comment($"{name} ({spell})");
        trans.Table(DatabaseTable.WorldTable("spell_target_position"))
            .Where(row => row.Column<uint>("ID") == spell)
            .Delete();
        trans.Table(DatabaseTable.WorldTable("spell_target_position"))
            .BulkInsert(effects.Select(effect => new
            {
                ID = spell,
                EffectIndex = effect,
                MapID = dest.Map,
                PositionX = dest.Position.X,
                PositionY = dest.Position.Y,
                PositionZ = dest.Position.Z,
                Orientation = summonOrientations.TryGetValue(spell, out var facing) ? facing : dest.Orientation ?? 0,
                __comment = name
            }));
        trans.BlankLine();
    }

    private void AddConditions(IMultiQuery trans, uint spell, HashSet<SpellHitTarget> hits)
    {
        var effectsMask = EffectsWithTarget(spell, IsEntryTarget).Aggregate(0, (mask, effect) => mask | 1 << effect);
        if (effectsMask == 0)
            return;

        trans.Comment($"{spellService.GetName(spell)} ({spell})");
        trans.Table(DatabaseTable.WorldTable("conditions"))
            .Where(row => row.Column<uint>("SourceTypeOrReferenceId") == ConditionSourceImplicitTarget && row.Column<uint>("SourceEntry") == spell)
            .Delete();
        trans.Table(DatabaseTable.WorldTable("conditions"))
            .BulkInsert(hits.Select((hit, index) => new
            {
                SourceTypeOrReferenceId = ConditionSourceImplicitTarget,
                SourceGroup = effectsMask,
                SourceEntry = spell,
                ElseGroup = index,
                ConditionTypeOrReference = ConditionTypeEntryGuid,
                ConditionValue1 = hit.Type,
                ConditionValue2 = hit.Entry,
                Comment = hit.Type == ConditionEntryGuidPlayerType ? "Target of spell is player" : $"Target of spell is creature {hit.Entry}"
            }));
        trans.BlankLine();
    }

    /// <returns>the indexes of the effects</returns>
    private List<int> EffectsWithTarget(uint spell, Func<SpellTarget, bool> isWanted)
    {
        List<int> effects = [];
        var count = spellService.GetSpellEffectsCount(spell);
        for (int i = 0; i < count; ++i)
        {
            var (a, b) = spellService.GetSpellEffectTargetType(spell, i);
            if (isWanted(a) || isWanted(b))
                effects.Add(i);
        }
        return effects;
    }

    private static bool IsEntryTarget(SpellTarget target)
    {
        return target switch
        {
            SpellTarget.DestNearbyEntry => true,
            SpellTarget.UnitSrcAreaEntry => true,
            SpellTarget.UnitDestAreaEntry => true,
            SpellTarget.UnitNearbyEntry => true,
            SpellTarget.GameobjectNearbyEntry => true,
            SpellTarget.DestRandomEntry => true,
            SpellTarget.UnitConeEntry => true,
            SpellTarget.DestAreaEntryExtra => true,
            SpellTarget.UnitConeEntry110 => true,
            SpellTarget.UnitConeEntry129 => true,
            SpellTarget.DestNearbyEntryOrSelfPos => true,
            _ => false
        };
    }

    protected override bool Process(ref readonly PacketBase basePacket, ref readonly PacketUpdateObject packet)
    {
        lastMapId = packet.MapId;
        TakeOrientationOfSummons(in packet);
        return base.Process(in basePacket, in packet);
    }

    // SMSG_SPELL_GO often lacks the orientation or has another one than the unit the spell summons there
    private unsafe void TakeOrientationOfSummons(ref readonly PacketUpdateObject packet)
    {
        foreach (ref readonly var create in packet.Created.AsSpan())
        {
            if (create.CreateType != CreateObjectType.Spawn || create.Movement == null)
                continue;

            var position = create.Movement->Position;
            foreach (var (spell, dest) in targets)
            {
                if (dest.Map == packet.MapId &&
                    Math.Abs(dest.Position.X - position.X) <= 0.01f &&
                    Math.Abs(dest.Position.Y - position.Y) <= 0.01f &&
                    Math.Abs(dest.Position.Z - position.Z) <= 1f)
                    summonOrientations[spell] = create.Movement->Orientation;
            }
        }
    }

    protected override unsafe bool Process(ref readonly PacketBase basePacket, ref readonly PacketSpellGo packet)
    {
        if (packet.Data == null)
            return default;

        var spell = packet.Data->Spell;
        if (packet.Data->DstLocation != null)
        {
            targets[spell] = new SpellDestination(lastMapId, *packet.Data->DstLocation, packet.Data->DstOrientation);
        }

        foreach (var target in packet.Data->HitTargets.AsSpan())
        {
            if (target.Type is UniversalHighGuid.Creature or UniversalHighGuid.Vehicle && target.Entry > 0)
                AddHit(spell, new SpellHitTarget(ConditionEntryGuidCreatureType, target.Entry));
            else if (target.Type is UniversalHighGuid.Player)
                AddHit(spell, new SpellHitTarget(ConditionEntryGuidPlayerType, 0));
        }

        return base.Process(in basePacket, in packet);
    }

    private void AddHit(uint spell, SpellHitTarget hit)
    {
        if (!hitEntries.TryGetValue(spell, out var entries))
            entries = hitEntries[spell] = new();
        entries.Add(hit);
    }

    public bool UnfilteredPreProcess(ref readonly PacketHolder packet)
    {
        if (packet.KindCase == PacketHolder.KindOneofCase.UpdateObject)
        {
            ref var updateObject = ref packet.UpdateObject;
            lastMapId = updateObject.MapId;
        }
        return true;
    }
}
