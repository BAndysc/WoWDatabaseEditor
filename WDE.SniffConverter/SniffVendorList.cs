using System.Collections.Generic;

namespace WDE.SniffRenderer.Rendering;

/// <param name="Item">an item or a currency</param>
/// <param name="Limit">how many the vendor has, 0 = there are always more. Of a currency: how many are sold at once</param>
public readonly record struct SniffVendorItem(SniffLootItem Item, uint Limit);

/// <summary>What a vendor showed to the player.</summary>
/// <param name="Entry">of the vendor</param>
/// <param name="Items">in the order of the window</param>
public sealed record SniffVendorList(uint Entry, IReadOnlyList<SniffVendorItem> Items);
