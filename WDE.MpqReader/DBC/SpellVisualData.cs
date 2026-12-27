using System.Buffers.Binary;
using System.Text;
using TheMaths;
using WDE.Common.DBC;
using WDE.Common.MPQ;
using WDE.MpqReader.Structures;

namespace WDE.MpqReader.DBC;

/// <summary>One model a spell visual kit shows, and where on the unit.</summary>
public readonly struct SpellVisualKitEffect
{
    /// <summary>M2 attachment id; -1 = at the unit's position.</summary>
    public readonly int Attachment;
    public readonly uint EffectName;
    public readonly Vector3 Offset;
    public readonly float Yaw;
    /// <summary>On top of the size of the model itself</summary>
    public readonly float Scale;

    public SpellVisualKitEffect(int attachment, uint effectName, Vector3 offset = default, float yaw = 0, float scale = 1)
    {
        Attachment = attachment;
        EffectName = effectName;
        Offset = offset;
        Yaw = yaw;
        Scale = scale > 0 ? scale : 1;
    }
}

public sealed class SpellVisualKit
{
    public int StartAnimation = -1;
    public int Animation = -1;
    /// <summary>What the unit plays as long as the kit is on it, by AnimKit (0 = none); since 4.x</summary>
    public uint AnimKit;
    /// <summary>The models of the kit go round their standing for as long as an aura has them, also when they have
    /// an animation of staying or when their standing is one which ends</summary>
    public bool LoopsStand;
    /// <summary>A chain or a beam from the one who cast to the one who has the kit, see <see cref="SpellVisualData.TryGetChain"/>; 0 = none</summary>
    public uint Chain;
    /// <summary>The attachments the chain is tied to, -1 = the visual says it or the chest</summary>
    public int ChainFrom = -1;
    public int ChainTo = -1;
    public SpellVisualKitEffect[] Effects = Array.Empty<SpellVisualKitEffect>();
    /// <summary>What falls on the area of the spell, see <see cref="SpellVisualData.TryGetAreaModel"/></summary>
    public uint AreaModel;
    /// <summary>How many of them in a second, 0 = none.</summary>
    public float AreaModelRate;
}

public sealed class SpellVisual
{
    public uint PrecastKit;
    public uint CastKit;
    public uint ImpactKit;
    public uint StateKit;
    public uint StateDoneKit;
    public uint ChannelKit;
    public uint MissileModel;
    public int MissileAttachment = -1;
    public int MissileDestinationAttachment = -1;
    /// <summary>More missiles which fly at the same time, e.g. from the other hand: they have nothing but the missile.</summary>
    public SpellVisual[] MoreMissiles = Array.Empty<SpellVisual>();
    public uint CasterImpactKit;
    public uint TargetImpactKit;
    /// <summary>Shown once in the place which the spell was cast at</summary>
    public uint InstantAreaKit;
    /// <summary>Shown once in the place where the missile of a spell cast at a place lands</summary>
    public uint ImpactAreaKit;
    /// <summary>Shown where a spell with an area lies, as long as it does.</summary>
    public uint PersistentAreaKit;
}

/// <summary>How a chain or a beam between two units looks</summary>
public readonly struct SpellChainEffect
{
    public readonly FileId Texture;
    public readonly float Width;
    public readonly M2Blend Blend;
    public readonly Vector4 Color;

    public SpellChainEffect(FileId texture, float width) : this(texture, width, M2Blend.M2BlendAlphaKey, Vector4.One)
    {
    }

    public SpellChainEffect(FileId texture, float width, M2Blend blend, Vector4 color)
    {
        Texture = texture;
        Width = width > 0 ? width : 0.2f;
        Blend = blend;
        Color = color;
    }
}

public readonly struct SpellVisualEffectName
{
    public readonly FileId File;
    public readonly float Scale;
    /// <summary>The texture of the model which the model leaves to who shows it (the wings of a demon hunter are
    /// one model for all the wings there are), 0 = it has all its textures</summary>
    public readonly uint Texture;

    public SpellVisualEffectName(FileId file, float scale, uint texture = 0)
    {
        File = file;
        Scale = scale;
        Texture = texture;
    }
}

/// <summary>
/// The client tables behind spell visuals (Spell -> SpellVisual -> SpellVisualKit -> SpellVisualEffectName),
/// read straight from the raw DBC files with the layout of the given client version. A table that is
/// missing, in another format or with an unexpected field count is skipped: its spells then simply
/// have no visual.
/// </summary>
public sealed class SpellVisualData
{
    // kit columns of the 3.x / 4.x SpellVisualKit, in file order, and the M2 attachment they hang on
    private static readonly int[] KitColumnAttachments =
    {
        20, // head
        34, // chest
        19, // base
        21, // left hand
        22, // right hand
        17, // breath
        2,  // left weapon
        1,  // right weapon
        23, 24, 25, // special 1-3
        -1  // world
    };

    private readonly Dictionary<uint, (uint Visual, float Speed)> spells = new();
    private readonly Dictionary<uint, SpellVisual> visuals = new();
    private readonly Dictionary<uint, SpellVisualKit> kits = new();
    private readonly Dictionary<uint, SpellVisualEffectName> effectNames = new();
    private readonly Dictionary<uint, SpellVisualEffectName> areaModels = new();

    private readonly Dictionary<uint, SpellChainEffect> chains = new();

    public bool TryGetChain(uint id, out SpellChainEffect chain) => chains.TryGetValue(id, out chain);

    // the kit procedure which drops models on an area
    private const uint AreaModelProcedure = 9;
    // the one which draws a chain between two units, its first parameter is a row of SpellChainEffects
    private const uint ChainProcedure = 0;
    private const int KitProcedures = 4;

    public int SpellCount => spells.Count;
    public int VisualCount => visuals.Count;
    public int KitCount => kits.Count;
    public int EffectNameCount => effectNames.Count;

    public bool TryGetSpell(uint spellId, out SpellVisual visual, out float speed)
    {
        visual = null!;
        speed = 0;
        if (!spells.TryGetValue(spellId, out var spell))
            return false;
        speed = spell.Speed;
        return visuals.TryGetValue(spell.Visual, out visual!);
    }

    public bool TryGetKit(uint kitId, out SpellVisualKit kit)
    {
        kit = null!;
        return kitId != 0 && kits.TryGetValue(kitId, out kit!);
    }

    public bool TryGetEffectName(uint id, out SpellVisualEffectName effectName)
    {
        effectName = default;
        return id != 0 && effectNames.TryGetValue(id, out effectName);
    }

    public bool TryGetAreaModel(uint id, out SpellVisualEffectName model) => areaModels.TryGetValue(id, out model);

    /// <summary>true when this client version keeps the tables in a format read here.</summary>
    public static bool IsSupported(GameFilesVersion version) =>
        version is GameFilesVersion.Wrath_3_3_5a or GameFilesVersion.Cataclysm_4_3_4 or >= GameFilesVersion.Legion_7_3_5;

    /// <summary>Tables which <see cref="LoadLegion"/> reads.</summary>
    // SpellVisualKit.Flags
    private const uint KitLoopsStand = 0x20;

    public static readonly string[] LegionTables =
    {
        "SpellVisualEffectName", "SpellVisualKitModelAttach", "SpellVisualAnim", "SpellVisualKitEffect", "SpellVisualMissile",
        "SpellVisual", "SpellVisualEvent", "SpellXSpellVisual", "SpellMisc", "SpellVisualKit",
        "SpellProceduralEffect", "BeamEffect", "SpellChainEffects"
    };

    // SpellVisualKitEffect.EffectType
    private const int KitEffectProcedure = 1;
    private const int KitEffectModel = 2;
    private const int KitEffectAnimation = 6;
    private const int KitEffectBeam = 13;

    // SpellVisualEvent.StartEvent: what makes a kit start
    private const int EventPrecast = 1;
    private const int EventCast = 3;
    private const int EventMissileEnd = 5;
    private const int EventImpact = 6;
    private const int EventAura = 7;
    private const int EventAuraEnd = 8;
    private const int EventAreaTrigger = 9;
    private const int EventChannel = 11;

    // SpellVisualEvent.TargetType: where it shows
    private const int EventOnCaster = 1;
    private const int EventInPlace = 3;

    /// <summary>The tables of Legion and of the clients after it: there a visual is a list of events (the cast, the impact, an aura...), each of which
    /// starts a kit, and a kit is a list of effects (a model, an animation...).</summary>
    /// <param name="open">rows of a table by its name, null when it is missing. The rows are read once, in order.</param>
    public static SpellVisualData LoadLegion(Func<string, IEnumerable<IWdcIterator>?> open)
    {
        var data = new SpellVisualData();
        foreach (var row in open("SpellVisualEffectName") ?? [])
        {
            var file = row.GetInt("ModelFileDataID");
            if (file > 0)
                data.effectNames[(uint)row.Id] = new SpellVisualEffectName((uint)file, row.GetFloat("Scale"), (uint)Math.Max(0, row.GetInt("TextureFileDataID")));
        }

        var models = new Dictionary<int, SpellVisualKitEffect>();
        foreach (var row in open("SpellVisualKitModelAttach") ?? [])
        {
            models[row.Id] = new SpellVisualKitEffect(row.GetSByte("AttachmentID"), row.GetUInt("SpellVisualEffectNameID"),
                new Vector3(row.GetFloat("Offset", 0), row.GetFloat("Offset", 1), row.GetFloat("Offset", 2)), row.GetFloat("Yaw"), row.GetFloat("Scale"));
        }

        var animations = new Dictionary<int, (int Start, int Loop, uint Kit)>();
        foreach (var row in open("SpellVisualAnim") ?? [])
            animations[row.Id] = (row.GetInt("InitialAnimID"), row.GetInt("LoopAnimID"), (uint)Math.Max(0, row.GetInt("AnimKitID")));

        foreach (var row in open("SpellChainEffects") ?? [])
        {
            var texture = row.GetInt("TextureFileDataID", 0);
            if (texture > 0)
                data.chains[(uint)row.Id] = new SpellChainEffect((uint)texture, row.GetFloat("StartWidth"), ChainBlend(row.GetByte("BlendMode")),
                    new Vector4(row.GetByte("Red"), row.GetByte("Green"), row.GetByte("Blue"), row.GetByte("Alpha")) / 255f);
        }

        var procedures = new Dictionary<int, uint>();
        foreach (var row in open("SpellProceduralEffect") ?? [])
        {
            if (row.GetByte("Type") == ChainProcedure)
                procedures[row.Id] = (uint)Math.Max(0, row.GetFloat("Value", 0));
        }

        var beams = new Dictionary<int, (uint Chain, int From, int To)>();
        foreach (var row in open("BeamEffect") ?? [])
            beams[row.Id] = ((uint)Math.Max(0, row.GetInt("BeamID")), row.GetInt("SourceAttachID"), row.GetInt("DestAttachID"));

        var kitModels = new Dictionary<uint, List<SpellVisualKitEffect>>();
        foreach (var row in open("SpellVisualKitEffect") ?? [])
        {
            var kitId = row.GetUInt("ParentSpellVisualKitID");
            int type = row.GetInt("EffectType");
            int effect = row.GetInt("Effect");
            if (type is not (KitEffectModel or KitEffectAnimation or KitEffectProcedure or KitEffectBeam))
                continue;
            if (!data.kits.TryGetValue(kitId, out var kit))
                data.kits[kitId] = kit = new SpellVisualKit();
            if (type == KitEffectAnimation)
            {
                if (animations.TryGetValue(effect, out var animation))
                    (kit.StartAnimation, kit.Animation, kit.AnimKit) = animation;
            }
            else if (type == KitEffectProcedure)
            {
                if (procedures.TryGetValue(effect, out var chain) && data.chains.ContainsKey(chain))
                    kit.Chain = chain;
            }
            else if (type == KitEffectBeam)
            {
                if (beams.TryGetValue(effect, out var beam) && data.chains.ContainsKey(beam.Chain))
                    (kit.Chain, kit.ChainFrom, kit.ChainTo) = beam;
            }
            else if (models.TryGetValue(effect, out var model) && model.EffectName != 0)
            {
                if (!kitModels.TryGetValue(kitId, out var list))
                    kitModels[kitId] = list = new List<SpellVisualKitEffect>();
                list.Add(model);
            }
        }
        foreach (var (kit, list) in kitModels)
            data.kits[kit].Effects = list.ToArray();

        foreach (var row in open("SpellVisualKit") ?? [])
        {
            if (data.kits.TryGetValue((uint)row.Id, out var kit))
                kit.LoopsStand = (row.GetUInt("Flags") & KitLoopsStand) != 0;
        }

        var missiles = new Dictionary<uint, List<SpellVisual>>();
        foreach (var row in open("SpellVisualMissile") ?? [])
        {
            var model = row.GetUInt("SpellVisualEffectNameID");
            if (model == 0)
                continue;
            if (!missiles.TryGetValue(row.GetUInt("SpellVisualMissileSetID"), out var set))
                set = missiles[row.GetUInt("SpellVisualMissileSetID")] = new();
            set.Add(new SpellVisual { MissileModel = model, MissileAttachment = row.GetSByte("Attachment"), MissileDestinationAttachment = row.GetSByte("DestinationAttachment") });
        }

        foreach (var row in open("SpellVisual") ?? [])
        {
            var visual = data.visuals[(uint)row.Id] = new SpellVisual();
            if (missiles.TryGetValue(row.GetUInt("SpellVisualMissileSetID"), out var missile))
            {
                visual.MissileModel = missile[0].MissileModel;
                visual.MissileAttachment = missile[0].MissileAttachment;
                visual.MissileDestinationAttachment = missile[0].MissileDestinationAttachment;
                if (missile.Count > 1)
                    visual.MoreMissiles = missile.Skip(1).ToArray();
            }
        }

        // the kit of an aura is on the one who has it and the kit of a channel on the one who casts, unless there is only the other one
        var aurasOnCaster = new Dictionary<SpellVisual, uint>();
        var channelsOnTarget = new Dictionary<SpellVisual, uint>();
        foreach (var row in open("SpellVisualEvent") ?? [])
        {
            if (!data.visuals.TryGetValue(row.GetUInt("SpellVisualID"), out var visual))
                continue;
            var kit = row.GetUInt("SpellVisualKitID");
            int where = row.GetInt("TargetType");
            bool onCaster = where == EventOnCaster;
            switch (row.GetInt("StartEvent"))
            {
                case EventPrecast when onCaster:
                    visual.PrecastKit = data.Join(visual.PrecastKit, kit);
                    break;
                case EventCast when onCaster:
                    visual.CastKit = data.Join(visual.CastKit, kit);
                    break;
                case EventCast or EventImpact when where == EventInPlace:
                    visual.InstantAreaKit = data.Join(visual.InstantAreaKit, kit);
                    break;
                case EventMissileEnd when where == EventInPlace:
                    visual.ImpactAreaKit = data.Join(visual.ImpactAreaKit, kit);
                    break;
                case EventAuraEnd when where != EventInPlace:
                    visual.StateDoneKit = data.Join(visual.StateDoneKit, kit);
                    break;
                case EventImpact when onCaster:
                    visual.CasterImpactKit = data.Join(visual.CasterImpactKit, kit);
                    break;
                case EventImpact:
                    visual.ImpactKit = data.Join(visual.ImpactKit, kit);
                    break;
                case EventAura when onCaster:
                    aurasOnCaster[visual] = data.Join(aurasOnCaster.GetValueOrDefault(visual), kit);
                    break;
                case EventAura:
                    visual.StateKit = data.Join(visual.StateKit, kit);
                    break;
                case EventChannel when !onCaster:
                    channelsOnTarget[visual] = data.Join(channelsOnTarget.GetValueOrDefault(visual), kit);
                    break;
                case EventChannel:
                    visual.ChannelKit = data.Join(visual.ChannelKit, kit);
                    break;
                case EventAreaTrigger:
                    visual.PersistentAreaKit = data.Join(visual.PersistentAreaKit, kit);
                    break;
            }
        }
        foreach (var (visual, kit) in aurasOnCaster)
            if (visual.StateKit == 0)
                visual.StateKit = kit;
        foreach (var (visual, kit) in channelsOnTarget)
            if (visual.ChannelKit == 0)
                visual.ChannelKit = kit;

        var speeds = new Dictionary<uint, float>();
        foreach (var row in open("SpellMisc") ?? [])
        {
            if (row.GetByte("DifficultyID") == 0)
                speeds[row.GetUInt("SpellID")] = row.GetFloat("Speed");
        }

        // a spell can have other visuals for some players and difficulties: the usual one has no conditions
        var priorities = new Dictionary<uint, int>();
        foreach (var row in open("SpellXSpellVisual") ?? [])
        {
            if (row.GetByte("DifficultyID") != 0)
                continue;
            var spell = row.GetUInt("SpellID");
            int priority = (row.GetUInt("CasterPlayerConditionID") == 0 && row.GetUInt("CasterUnitConditionID") == 0 ? 1000 : 0) - row.GetInt("Priority");
            if (priorities.TryGetValue(spell, out var known) && known >= priority)
                continue;
            priorities[spell] = priority;
            data.spells[spell] = (row.GetUInt("SpellVisualID"), speeds.GetValueOrDefault(spell));
        }

        return data;
    }

    // the ids of the kits which are put together here, from the other end than the ones of the tables
    private uint lastJoinedKit = uint.MaxValue;
    private readonly Dictionary<(uint, uint), uint> joinedKits = new();

    /// <summary>One moment of a visual can start several kits (a model by one, an animation by another): they are shown as one.</summary>
    private uint Join(uint first, uint second)
    {
        if (first == second || !kits.TryGetValue(second, out var b))
            return first != 0 ? first : second;
        if (!kits.TryGetValue(first, out var a))
            return second;
        if (joinedKits.TryGetValue((first, second), out var id))
            return id;
        id = joinedKits[(first, second)] = lastJoinedKit--;
        var chain = a.Chain != 0 ? a : b;
        kits[id] = new SpellVisualKit
        {
            StartAnimation = a.StartAnimation >= 0 ? a.StartAnimation : b.StartAnimation,
            Animation = a.Animation >= 0 ? a.Animation : b.Animation,
            AnimKit = a.AnimKit != 0 ? a.AnimKit : b.AnimKit,
            LoopsStand = a.LoopsStand || b.LoopsStand,
            Chain = chain.Chain, ChainFrom = chain.ChainFrom, ChainTo = chain.ChainTo,
            AreaModel = a.AreaModel != 0 ? a.AreaModel : b.AreaModel,
            AreaModelRate = a.AreaModel != 0 ? a.AreaModelRate : b.AreaModelRate,
            Effects = a.Effects.Concat(b.Effects).ToArray()
        };
        return id;
    }

    private static M2Blend ChainBlend(byte mode) => mode switch
    {
        0 or 1 => M2Blend.M2BlendAlphaKey,
        2 => M2Blend.M2BlendAlpha,
        4 => M2Blend.M2BlendMod,
        5 => M2Blend.M2BlendMod2X,
        13 => M2Blend.M2BlendBlendAdd,
        _ => M2Blend.M2BlendAdd
    };

    /// <param name="readFile">raw file content by DBC name (without path and extension), null when missing</param>
    /// <param name="version">the client the files are from</param>
    public static SpellVisualData Load(GameFilesVersion version, Func<string, byte[]?> readFile)
    {
        var data = new SpellVisualData();
        // later clients have other tables, see LoadLegion
        if (version is not (GameFilesVersion.Wrath_3_3_5a or GameFilesVersion.Cataclysm_4_3_4))
            return data;
        bool cata = version == GameFilesVersion.Cataclysm_4_3_4;

        if (RawDbc.TryOpen(readFile("SpellVisualEffectName"), cata ? 9 : 7, out var names))
        {
            for (int i = 0; i < names.RowCount; ++i)
            {
                var file = names.GetString(i, 2);
                if (file.Length > 0)
                    data.effectNames[names.GetUInt(i, 0)] = new SpellVisualEffectName((FileId)file, names.GetFloat(i, 4));
            }
        }

        // 3.x has (id, model, index) and the kits use the index, 4.x has more columns and the kits use the id
        if (RawDbc.TryOpen(readFile("SpellVisualKitAreaModel"), cata ? 7 : 3, out var areaModelRows))
        {
            for (int i = 0; i < areaModelRows.RowCount; ++i)
            {
                var file = areaModelRows.GetString(i, 1);
                if (file.Length > 0)
                    data.areaModels[areaModelRows.GetUInt(i, cata ? 0 : 2)] = new SpellVisualEffectName((FileId)file, 1);
            }
        }

        var kitEffects = new Dictionary<uint, List<SpellVisualKitEffect>>();
        if (RawDbc.TryOpen(readFile("SpellVisualKit"), cata ? 39 : 38, out var kitRows))
        {
            // 4.x has one more column (an anim kit) before the effect columns
            int firstEffect = cata ? 4 : 3;
            for (int i = 0; i < kitRows.RowCount; ++i)
            {
                var id = kitRows.GetUInt(i, 0);
                data.kits[id] = new SpellVisualKit
                {
                    StartAnimation = kitRows.GetInt(i, 1),
                    Animation = kitRows.GetInt(i, 2),
                    AnimKit = cata ? kitRows.GetUInt(i, 3) : 0,
                    LoopsStand = (kitRows.GetUInt(i, cata ? 38 : 37) & KitLoopsStand) != 0
                };
                // four procedures, then the first parameters of all of them, then the second ones
                int firstProcedure = cata ? 18 : 17;
                for (int procedure = 0; procedure < KitProcedures; ++procedure)
                {
                    if (cata && kitRows.GetUInt(i, firstProcedure + procedure) == ChainProcedure && data.kits[id].Chain == 0)
                        data.kits[id].Chain = (uint)Math.Max(0, kitRows.GetFloat(i, firstProcedure + KitProcedures + procedure));
                    if (kitRows.GetUInt(i, firstProcedure + procedure) != AreaModelProcedure)
                        continue;
                    data.kits[id].AreaModel = (uint)Math.Max(0, kitRows.GetFloat(i, firstProcedure + KitProcedures + procedure));
                    data.kits[id].AreaModelRate = kitRows.GetFloat(i, firstProcedure + 2 * KitProcedures + procedure);
                    break;
                }
                for (int column = 0; column < KitColumnAttachments.Length; ++column)
                {
                    var effect = kitRows.GetUInt(i, firstEffect + column);
                    if (effect == 0)
                        continue;
                    if (!kitEffects.TryGetValue(id, out var list))
                        kitEffects[id] = list = new List<SpellVisualKitEffect>();
                    list.Add(new SpellVisualKitEffect(KitColumnAttachments[column], effect));
                }
            }
        }

        // extra models of a kit: 3.x has (id, kit, effect, attachment, offset xyz, yaw, pitch, roll), 4.x adds 4 columns at the end
        if (RawDbc.TryOpen(readFile("SpellVisualKitModelAttach"), cata ? 14 : 10, out var attach))
        {
            for (int i = 0; i < attach.RowCount; ++i)
            {
                var kit = attach.GetUInt(i, 1);
                var effect = attach.GetUInt(i, 2);
                if (effect == 0 || !data.kits.ContainsKey(kit))
                    continue;
                if (!kitEffects.TryGetValue(kit, out var list))
                    kitEffects[kit] = list = new List<SpellVisualKitEffect>();
                list.Add(new SpellVisualKitEffect(attach.GetInt(i, 3), effect,
                    new Vector3(attach.GetFloat(i, 4), attach.GetFloat(i, 5), attach.GetFloat(i, 6)), attach.GetFloat(i, 7)));
            }
        }
        foreach (var (kit, list) in kitEffects)
            data.kits[kit].Effects = list.ToArray();

        // (id, average length of a segment, width, noise, scale of the texture, two times, texture, ...)
        if (cata && RawDbc.TryOpen(readFile("SpellChainEffects"), 48, out var chainRows, 180))
        {
            for (int i = 0; i < chainRows.RowCount; ++i)
            {
                var texture = chainRows.GetString(i, 7);
                if (texture.Length > 0)
                    data.chains[chainRows.GetUInt(i, 0)] = new SpellChainEffect((FileId)texture, chainRows.GetFloat(i, 2));
            }
        }

        if (RawDbc.TryOpen(readFile("SpellVisual"), cata ? 33 : 32, out var visualRows))
        {
            for (int i = 0; i < visualRows.RowCount; ++i)
            {
                data.visuals[visualRows.GetUInt(i, 0)] = new SpellVisual
                {
                    PrecastKit = visualRows.GetUInt(i, 1),
                    CastKit = visualRows.GetUInt(i, 2),
                    ImpactKit = visualRows.GetUInt(i, 3),
                    StateKit = visualRows.GetUInt(i, 4),
                    StateDoneKit = visualRows.GetUInt(i, 5),
                    ChannelKit = visualRows.GetUInt(i, 6),
                    MissileModel = visualRows.GetInt(i, 7) != 0 ? visualRows.GetUInt(i, 8) : 0,
                    MissileDestinationAttachment = visualRows.GetInt(i, 10),
                    CasterImpactKit = visualRows.GetUInt(i, 14),
                    TargetImpactKit = visualRows.GetUInt(i, 15),
                    MissileAttachment = visualRows.GetInt(i, 16),
                    InstantAreaKit = visualRows.GetUInt(i, 23),
                    ImpactAreaKit = visualRows.GetUInt(i, 24),
                    PersistentAreaKit = visualRows.GetUInt(i, 25),
                };
            }
        }

        // Spell.dbc: 3.3.5 has 234 columns (speed 47, visual 131), 4.3.4 has 48 (speed 16, visual 17)
        if (RawDbc.TryOpen(readFile("Spell"), cata ? 48 : 234, out var spellRows))
        {
            int speedColumn = cata ? 16 : 47;
            int visualColumn = cata ? 17 : 131;
            for (int i = 0; i < spellRows.RowCount; ++i)
            {
                var visual = spellRows.GetUInt(i, visualColumn);
                if (visual != 0)
                    data.spells[spellRows.GetUInt(i, 0)] = (visual, spellRows.GetFloat(i, speedColumn));
            }
        }

        return data;
    }

    /// <summary>Minimal reader of a WDBC file with 4 byte columns.</summary>
    public readonly struct RawDbc
    {
        private const int HeaderSize = 20;
        private readonly byte[] bytes;
        private readonly int recordSize;
        private readonly int stringsOffset;
        public readonly int RowCount;
        public readonly int FieldCount;

        private RawDbc(byte[] bytes, int rowCount, int fieldCount, int recordSize)
        {
            this.bytes = bytes;
            RowCount = rowCount;
            FieldCount = fieldCount;
            this.recordSize = recordSize;
            stringsOffset = HeaderSize + rowCount * recordSize;
        }

        /// <summary>false when the file is missing, not WDBC, truncated or has another column count.</summary>
        /// <param name="recordSize">for a table whose fields are not all of 4 bytes: the size of its rows. Fields
        /// are then still read as if they were, which is right for the ones before the first shorter one.</param>
        public static bool TryOpen(byte[]? bytes, int expectedFields, out RawDbc dbc, int recordSize = 0)
        {
            dbc = default;
            if (bytes == null || bytes.Length < HeaderSize)
                return false;
            if (bytes[0] != 'W' || bytes[1] != 'D' || bytes[2] != 'B' || bytes[3] != 'C')
                return false;
            int rows = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(4));
            int fields = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(8));
            int expectedRecordSize = recordSize > 0 ? recordSize : expectedFields * 4;
            recordSize = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(12));
            int stringSize = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(16));
            if (rows < 0 || fields != expectedFields || recordSize != expectedRecordSize || stringSize < 0)
                return false;
            if ((long)HeaderSize + (long)rows * recordSize + stringSize > bytes.Length)
                return false;
            dbc = new RawDbc(bytes, rows, fields, recordSize);
            return true;
        }

        public int GetInt(int row, int field) =>
            BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(HeaderSize + row * recordSize + field * 4));

        public uint GetUInt(int row, int field) => (uint)GetInt(row, field);

        public float GetFloat(int row, int field) => BitConverter.Int32BitsToSingle(GetInt(row, field));

        public string GetString(int row, int field)
        {
            int offset = GetInt(row, field);
            if (offset <= 0 || stringsOffset + offset >= bytes.Length)
                return "";
            int start = stringsOffset + offset;
            int end = start;
            while (end < bytes.Length && bytes[end] != 0)
                end++;
            return Encoding.UTF8.GetString(bytes, start, end - start);
        }
    }
}
