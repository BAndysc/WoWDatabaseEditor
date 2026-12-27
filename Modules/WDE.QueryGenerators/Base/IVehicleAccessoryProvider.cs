using System.Collections.Generic;
using System.Threading.Tasks;
using WDE.Module.Attributes;
using WDE.SqlQueryGenerator;

namespace WDE.QueryGenerators.Base;

/// <summary>Creatures which come together with a vehicle and sit on it. Registered only for the cores which have the table.</summary>
[NonUniqueProvider]
public interface IVehicleAccessoryProvider
{
    /// <summary>Who sits on every vehicle of the entry.</summary>
    Task<IReadOnlyList<(int Seat, uint Rider)>> GetRiders(uint vehicle);
    /// <summary>Adds the riders, with all the core needs to put them on the vehicle.</summary>
    Task<IQuery> Add(uint vehicle, IReadOnlyList<(int Seat, uint Rider, string Comment)> riders);
}
