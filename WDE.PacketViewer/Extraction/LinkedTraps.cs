using System.Collections.Generic;
using System.Linq;
using WDE.Common.Database;

namespace WDE.PacketViewer.Extraction;

/// <summary>Traps which belong to other objects, e.g. the smoke of a camp fire: the core spawns them together, a spawn of their own would double them.</summary>
/// <param name="templates">of all objects</param>
internal sealed class LinkedTraps(IEnumerable<IGameObjectTemplate> templates)
{
    private readonly HashSet<uint> linked = [.. templates.Select(TrapOf).Where(trap => trap != 0)];

    /// <param name="template">of the object</param>
    /// <returns>0 = it has none</returns>
    private static uint TrapOf(IGameObjectTemplate template) => template.Type switch
    {
        GameobjectType.Button => Data(template, 3),
        GameobjectType.Chest => Data(template, 7),
        GameobjectType.SpellFocus => Data(template, 2),
        GameobjectType.Goober => Data(template, 12),
        _ => 0
    };

    private static uint Data(IGameObjectTemplate template, int index) => index < template.DataCount ? template[index] : 0;

    public bool Contains(IGameObjectTemplate? template) => template is { Type: GameobjectType.Trap } && linked.Contains(template.Entry);
}
