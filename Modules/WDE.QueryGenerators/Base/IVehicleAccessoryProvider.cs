using System.Collections.Generic;
using System.Threading.Tasks;
using WDE.Module.Attributes;
using WDE.SqlQueryGenerator;

namespace WDE.QueryGenerators.Base;

/// <param name="Vehicle">the entry of the vehicle, or the guid of its spawn</param>
/// <param name="OfSpawn">only this one spawn has it, it goes before all of its entry</param>
/// <param name="Seat">of the vehicle</param>
/// <param name="Rider">the entry of who sits there</param>
public readonly record struct VehicleAccessory(uint Vehicle, bool OfSpawn, int Seat, uint Rider);

/// <summary>Creatures which come together with a vehicle and sit on it. Registered only for the cores which have the table.</summary>
[NonUniqueProvider]
public interface IVehicleAccessoryProvider
{
    /// <summary>Who sits on every vehicle of the entry.</summary>
    Task<IReadOnlyList<(int Seat, uint Rider)>> GetRiders(uint vehicle);
    /// <summary>All of them</summary>
    Task<IReadOnlyList<VehicleAccessory>> GetAll();
    /// <summary>Adds the riders, with all the core needs to put them on the vehicle.</summary>
    Task<IQuery> Add(uint vehicle, IReadOnlyList<(int Seat, uint Rider, string Comment)> riders);
}
