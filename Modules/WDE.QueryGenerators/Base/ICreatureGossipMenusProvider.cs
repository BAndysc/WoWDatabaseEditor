using System.Collections.Generic;
using System.Threading.Tasks;
using WDE.Module.Attributes;

namespace WDE.QueryGenerators.Base;

/// <summary>The gossip menus of a creature. Registered only for the cores where they are not in creature_template.</summary>
[NonUniqueProvider]
public interface ICreatureGossipMenusProvider
{
    Task<IReadOnlyList<uint>> GetMenus(uint entry);
}
