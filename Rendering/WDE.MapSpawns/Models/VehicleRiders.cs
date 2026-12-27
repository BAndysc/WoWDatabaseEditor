using WDE.Common.Database;
using WDE.QueryGenerators.Base;

namespace WDE.MapSpawns.Models;

/// <summary>A creature which comes together with a vehicle and sits on it.</summary>
public sealed class VehicleRider
{
    public required int Seat { get; init; }
    public required ICreatureTemplate Template { get; init; }
    public IBaseCreatureAddon? Addon { get; init; }
    public IBaseEquipmentTemplate? Equipment { get; init; }
    /// <summary>Who sits on the rider</summary>
    public IReadOnlyList<VehicleRider>? Riders { get; init; }
}

/// <summary>Finds who sits on the vehicles of the database.</summary>
public sealed class VehicleRiderFinder
{
    // a rider which is a vehicle with riders which are vehicles... a mistake in the database could go on forever
    private const int DeepestRiders = 3;

    private readonly Dictionary<uint, List<VehicleAccessory>> ofEntry = new();
    private readonly Dictionary<uint, List<VehicleAccessory>> ofSpawn = new();
    private readonly Func<uint, ICreatureTemplate?> templates;
    private readonly Func<ICreatureTemplate, (IBaseCreatureAddon?, IBaseEquipmentTemplate?)> looks;

    public VehicleRiderFinder(IEnumerable<VehicleAccessory> accessories, Func<uint, ICreatureTemplate?> templates,
        Func<ICreatureTemplate, (IBaseCreatureAddon?, IBaseEquipmentTemplate?)> looks)
    {
        this.templates = templates;
        this.looks = looks;
        foreach (var accessory in accessories)
        {
            var riders = accessory.OfSpawn ? ofSpawn : ofEntry;
            if (!riders.TryGetValue(accessory.Vehicle, out var list))
                riders[accessory.Vehicle] = list = new();
            list.Add(accessory);
        }
    }

    /// <summary>null = nobody</summary>
    public IReadOnlyList<VehicleRider>? Find(uint entry, uint guid)
    {
        if (!ofSpawn.TryGetValue(guid, out var riders) && !ofEntry.TryGetValue(entry, out riders))
            return null;
        return Create(riders, 1);
    }

    private IReadOnlyList<VehicleRider>? Create(List<VehicleAccessory> accessories, int depth)
    {
        List<VehicleRider>? result = null;
        foreach (var accessory in accessories)
        {
            if (templates(accessory.Rider) is not { } template)
                continue;
            var (addon, equipment) = looks(template);
            (result ??= new()).Add(new VehicleRider
            {
                Seat = accessory.Seat, Template = template, Addon = addon, Equipment = equipment,
                Riders = depth < DeepestRiders && ofEntry.TryGetValue(accessory.Rider, out var next) ? Create(next, depth + 1) : null
            });
        }
        return result;
    }
}
