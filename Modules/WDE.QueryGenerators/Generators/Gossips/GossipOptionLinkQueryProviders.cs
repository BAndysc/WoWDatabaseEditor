using WDE.Common.Database;
using WDE.Module.Attributes;
using WDE.QueryGenerators.Base;
using WDE.QueryGenerators.Models;
using WDE.SqlQueryGenerator;

namespace WDE.QueryGenerators.Generators.Gossips;

[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityMaster", "TrinityCata", "TrinityWrath", "Azeroth")]
public class GossipOptionLinkQueryProvider : IUpdateQueryProvider<GossipOptionLinkUpdate>
{
    public IQuery Update(GossipOptionLinkUpdate link) => Queries.Table(TableName)
        .Where(row => row.Column<uint>("MenuID") == link.MenuId && row.Column<uint>("OptionID") == link.OptionIndex)
        .Set("ActionMenuID", link.ActionMenuId)
        .Update(link.__comment);

    public DatabaseTable TableName => DatabaseTable.WorldTable("gossip_menu_option");
}

[AutoRegister]
[SingleInstance]
[RequiresCore("CMaNGOS-WoTLK", "CMaNGOS-TBC", "CMaNGOS-Classic")]
public class CmangosGossipOptionLinkQueryProvider : IUpdateQueryProvider<GossipOptionLinkUpdate>
{
    public IQuery Update(GossipOptionLinkUpdate link) => Queries.Table(TableName)
        .Where(row => row.Column<uint>("menu_id") == link.MenuId && row.Column<uint>("id") == link.OptionIndex)
        .Set("action_menu_id", link.ActionMenuId)
        .Update(link.__comment);

    public DatabaseTable TableName => DatabaseTable.WorldTable("gossip_menu_option");
}
