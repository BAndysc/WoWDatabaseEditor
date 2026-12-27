using System;
using WDE.Common.DBC;

namespace WDE.MpqReader.DBC;

[Flags]
public enum FactionGroups : uint
{
    Player = 1,
    Alliance = 2,
    Horde = 4,
    Monster = 8
}

public ref struct FactionTemplate
{
    public readonly uint Id;
    /// <summary>which ones it belongs to</summary>
    public readonly FactionGroups Groups;
    public readonly FactionGroups Friends;
    public readonly FactionGroups Enemies;

    public FactionTemplate(IDbcIterator row)
    {
        Id = row.GetUInt(0);
        Groups = (FactionGroups)row.GetUInt(3);
        Friends = (FactionGroups)row.GetUInt(4);
        Enemies = (FactionGroups)row.GetUInt(5);
    }

    /// <summary>A row of Legion</summary>
    public FactionTemplate(IWdcIterator row)
    {
        Id = (uint)row.Id;
        Groups = (FactionGroups)row.GetByte("FactionGroup");
        Friends = (FactionGroups)row.GetByte("FriendGroup");
        Enemies = (FactionGroups)row.GetByte("EnemyGroup");
    }
}

public class FactionTemplateStore : NativeBaseDbcStore<uint, FactionTemplate>
{
    public FactionTemplateStore(IDBC rows) : base(rows.RecordCount)
    {
        int index = 0;
        foreach (var row in rows)
        {
            ref var o = ref this.ElementAt(index++);
            o = new FactionTemplate(row);
            Set(o.Id, ref o);
        }
    }

    public FactionTemplateStore(IWDC rows) : base(rows.RecordCount)
    {
        int index = 0;
        foreach (var row in rows)
        {
            ref var o = ref this.ElementAt(index++);
            o = new FactionTemplate(row);
            Set(o.Id, ref o);
        }
    }

    public FactionTemplateStore() : base(0)
    {
    }
}
