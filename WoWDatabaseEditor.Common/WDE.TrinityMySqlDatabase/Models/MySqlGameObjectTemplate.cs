using LinqToDB.Mapping;
using WDE.Common.Database;

namespace WDE.TrinityMySqlDatabase.Models
{
    [Table(Name = "gameobject_template")]
    public class MySqlGameObjectTemplate : IGameObjectTemplate
    {
        [PrimaryKey]
        [Column(Name = "entry")]
        public uint Entry { get; set; }

        [Column(Name = "displayId")]
        public uint DisplayId { get; set; }

        [Column(Name = "size")]
        public float Size { get; set; }

        [Column(Name = "type")]
        public GameobjectType Type { get; set; }

        public uint Flags => 0;

        [Column(Name = "name")]
        public string Name { get; set; } = "";

        [Column(Name = "AIName")] 
        public string AIName { get; set; } = "";

        [Column(Name = "ScriptName")] 
        public string ScriptName { get; set; } = "";

        [Column(Name = "Data0")] public int Data0 { get; set; }
        [Column(Name = "Data1")] public int Data1 { get; set; }
        [Column(Name = "Data2")] public int Data2 { get; set; }
        [Column(Name = "Data3")] public int Data3 { get; set; }
        [Column(Name = "Data4")] public int Data4 { get; set; }
        [Column(Name = "Data5")] public int Data5 { get; set; }
        [Column(Name = "Data6")] public int Data6 { get; set; }
        [Column(Name = "Data7")] public int Data7 { get; set; }
        [Column(Name = "Data8")] public int Data8 { get; set; }
        [Column(Name = "Data9")] public int Data9 { get; set; }
        [Column(Name = "Data10")] public int Data10 { get; set; }
        [Column(Name = "Data11")] public int Data11 { get; set; }
        [Column(Name = "Data12")] public int Data12 { get; set; }
        [Column(Name = "Data13")] public int Data13 { get; set; }
        [Column(Name = "Data14")] public int Data14 { get; set; }
        [Column(Name = "Data15")] public int Data15 { get; set; }
        [Column(Name = "Data16")] public int Data16 { get; set; }
        [Column(Name = "Data17")] public int Data17 { get; set; }
        [Column(Name = "Data18")] public int Data18 { get; set; }
        [Column(Name = "Data19")] public int Data19 { get; set; }
        [Column(Name = "Data20")] public int Data20 { get; set; }
        [Column(Name = "Data21")] public int Data21 { get; set; }
        [Column(Name = "Data22")] public int Data22 { get; set; }
        [Column(Name = "Data23")] public int Data23 { get; set; }

        public virtual uint this[int dataIndex] => dataIndex switch
        {
            0 => Unsigned(Data0),
            1 => Unsigned(Data1),
            2 => Unsigned(Data2),
            3 => Unsigned(Data3),
            4 => Unsigned(Data4),
            5 => Unsigned(Data5),
            6 => Unsigned(Data6),
            7 => Unsigned(Data7),
            8 => Unsigned(Data8),
            9 => Unsigned(Data9),
            10 => Unsigned(Data10),
            11 => Unsigned(Data11),
            12 => Unsigned(Data12),
            13 => Unsigned(Data13),
            14 => Unsigned(Data14),
            15 => Unsigned(Data15),
            16 => Unsigned(Data16),
            17 => Unsigned(Data17),
            18 => Unsigned(Data18),
            19 => Unsigned(Data19),
            20 => Unsigned(Data20),
            21 => Unsigned(Data21),
            22 => Unsigned(Data22),
            23 => Unsigned(Data23),
            _ => 0
        };

        protected static uint Unsigned(int data) => data < 0 ? 0 : (uint)data;

        public virtual uint DataCount => 24;
        public ushort Faction => 0;
    }

    [Table(Name = "gameobject_template")]
    public class MySqlGameObjectTemplateCata : MySqlGameObjectTemplate
    {
        [Column(Name = "Data24")] public int Data24 { get; set; }
        [Column(Name = "Data25")] public int Data25 { get; set; }
        [Column(Name = "Data26")] public int Data26 { get; set; }
        [Column(Name = "Data27")] public int Data27 { get; set; }
        [Column(Name = "Data28")] public int Data28 { get; set; }
        [Column(Name = "Data29")] public int Data29 { get; set; }
        [Column(Name = "Data30")] public int Data30 { get; set; }
        [Column(Name = "Data31")] public int Data31 { get; set; }

        public override uint this[int dataIndex] => dataIndex switch
        {
            24 => Unsigned(Data24),
            25 => Unsigned(Data25),
            26 => Unsigned(Data26),
            27 => Unsigned(Data27),
            28 => Unsigned(Data28),
            29 => Unsigned(Data29),
            30 => Unsigned(Data30),
            31 => Unsigned(Data31),
            _ => base[dataIndex]
        };

        public override uint DataCount => 32;
    }

    [Table(Name = "gameobject_template")]
    public class MySqlGameObjectTemplateMaster : MySqlGameObjectTemplateCata
    {
        [Column(Name = "Data32")] public int Data32 { get; set; }
        [Column(Name = "Data33")] public int Data33 { get; set; }
        [Column(Name = "Data34")] public int Data34 { get; set; }

        public override uint this[int dataIndex] => dataIndex switch
        {
            32 => Unsigned(Data32),
            33 => Unsigned(Data33),
            34 => Unsigned(Data34),
            _ => base[dataIndex]
        };

        public override uint DataCount => 35;
    }
}
