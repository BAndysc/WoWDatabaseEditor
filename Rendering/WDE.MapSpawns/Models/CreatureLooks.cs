using WDE.Common.Database;
using WDE.Common.Services;
using WDE.MapSpawns.ViewModels;
using WDE.QueryGenerators.Base;

namespace WDE.MapSpawns.Models;

/// <summary>What the creatures of the database wear, what they do by default and who rides them.</summary>
public sealed class CreatureLooks
{
    private readonly Dictionary<uint, ICreatureTemplateAddon> templateAddons;
    private readonly Dictionary<(uint, byte), IBaseEquipmentTemplate>? trinityEquipments;
    private readonly Dictionary<uint, IBaseEquipmentTemplate>? mangosEquipments;
    private readonly VehicleRiderFinder? riders;
    private readonly ISpellService spells;
    private readonly Func<uint, ICreatureTemplate?> templates;

    public CreatureLooks(IEnumerable<ICreatureTemplateAddon> templateAddons,
        IReadOnlyList<ICreatureEquipmentTemplate>? trinityEquipments,
        IReadOnlyList<IMangosCreatureEquipmentTemplate>? mangosEquipments,
        IEnumerable<VehicleAccessory>? accessories, Func<uint, ICreatureTemplate?> templates, ISpellService spells)
    {
        this.spells = spells;
        this.templates = templates;
        this.templateAddons = templateAddons.ToDictionary(x => x.Entry);
        this.trinityEquipments = trinityEquipments?.ToDictionary(x => (x.Entry, x.Id), x => (IBaseEquipmentTemplate)x);
        this.mangosEquipments = mangosEquipments?.ToDictionary(x => x.Entry, x => (IBaseEquipmentTemplate)x);
        // (a rider has no row in creature, it is as its template says: there -1 is any of the sets)
        riders = accessories == null ? null : new VehicleRiderFinder(accessories, templates,
            template => (this.templateAddons.GetValueOrDefault(template.Entry), FindEquipment(template, template.EquipmentTemplateId.HasValue ? 0 : -1)));
    }

    /// <summary>Addon: the one of the spawn, null = it has none.</summary>
    public void Dress(CreatureSpawnInstance instance, ICreature data, ICreatureTemplate template, IBaseCreatureAddon? addon)
    {
        instance.Addon = addon ?? templateAddons.GetValueOrDefault(template.Entry);
        instance.Auras = CreatureAuras.Of(spells, template, instance.Addon);
        instance.Equipment = FindEquipment(template, (int)data.EquipmentId);
        instance.Riders = riders?.Find(data.Entry, data.Guid);
    }

    /// <summary>The model of what it rides, 0 = it stands on its own feet.</summary>
    public uint GetMountModel(IBaseCreatureAddon addon) =>
        addon.Mount != 0 || addon.MountCreatureId == 0 || templates(addon.MountCreatureId) is not { ModelsCount: > 0 } mount ? addon.Mount : mount.GetModel(0);

    private IBaseEquipmentTemplate? FindEquipment(ICreatureTemplate template, int equipmentId)
    {
        var id = equipmentId == 0 ? (int?)template.EquipmentTemplateId ?? 0 : equipmentId;
        if (id == 0)
            return null;
        if (trinityEquipments != null && trinityEquipments.TryGetValue((template.Entry, id == -1 ? (byte)1 : (byte)id), out var equipment))
            return equipment;
        return mangosEquipments != null && mangosEquipments.TryGetValue((uint)id, out equipment) ? equipment : null;
    }
}
