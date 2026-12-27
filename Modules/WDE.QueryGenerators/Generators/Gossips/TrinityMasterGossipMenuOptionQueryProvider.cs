using WDE.Common.Database;
using WDE.Module.Attributes;
using WDE.QueryGenerators.Base;
using WDE.SqlQueryGenerator;

namespace WDE.QueryGenerators.Generators.Gossips;

[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityMaster")]
public class TrinityMasterGossipMenuOptionQueryProvider : BaseInsertQueryProvider<IGossipMenuOption>, IDeleteQueryProvider<IGossipMenuOption>
{
    protected override string[] RowKey => ["MenuID", "OptionID"];

    protected override object Convert(IGossipMenuOption option)
    {
        return new
        {
            MenuID = option.MenuId,
            // the client answers with it. Options of old clients don't have one, the database has these numbers for them
            GossipOptionID = option.GossipOptionId != 0 ? option.GossipOptionId : -(int)(option.MenuId * 256 + option.OptionIndex),
            OptionID = option.OptionIndex,
            OptionText = option.Text,
            OptionBroadcastTextID = option.BroadcastTextId,
            OptionNpc = (uint)option.Icon, // it is both the icon and the type
            //OptionNpcFlag = option.NpcFlag, // no npc flag in TrinityMaster
            ActionMenuID = option.ActionMenuId,
            ActionPoiID = option.ActionPoiId,
            BoxCoded = option.BoxCoded,
            BoxMoney = option.BoxMoney,
            BoxText = option.BoxText,
            BoxBroadcastTextID = option.BoxBroadcastTextId,
            __comment = option.__comment,
            __ignored = option.__ignored
        };
    }
    
    public IQuery Delete(IGossipMenuOption t)
    {
        return Queries.Table(TableName)
            .Where(row => row.Column<uint>("MenuID") == t.MenuId)
            .Delete();
    }

    public override DatabaseTable TableName => DatabaseTable.WorldTable("gossip_menu_option");
}