using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Parameters;
using WDE.QueryGenerators.Base;

namespace WDE.PacketViewer.Extraction;

/// <summary>The items creatures hold, as far as the editor knows them.</summary>
public sealed class HeldItemNames(IParameterFactory parameters)
{
    private const string ItemParameter = "ItemParameter";

    private HashSet<uint> ofDatabase = [];

    private Dictionary<long, SelectOption>? Names => parameters.Factory(ItemParameter).Items;

    /// <summary>False: a set of a newer version of the game, the core would not load it.</summary>
    public bool Exist(EquipmentItems set) => Exists(set.MainHand) && Exists(set.OffHand) && Exists(set.Ranged);

    /// <summary>The client data can lack items which the core knows: some creature holds them already.</summary>
    public async Task LoadItemsOf(IDatabaseProvider database) =>
        ofDatabase = await database.GetCreatureEquipmentTemplates() is { } sets ? [.. sets.SelectMany(s => new[] { s.Item1, s.Item2, s.Item3 })] : [];

    public string Describe(EquipmentItems set) => string.Join(" + ", new[] { set.MainHand, set.OffHand, set.Ranged }.Where(i => i != 0)
        .Select(i => Names is { } names && names.TryGetValue(i, out var option) ? $"{option.Name} ({i})" : i.ToString()));

    private bool Exists(uint item) => item == 0 || Names is not { Count: > 0 } names || names.ContainsKey(item) || ofDatabase.Contains(item);
}
