using LinqToDB.Mapping;

namespace WDE.TrinityMySqlDatabase.Models;

[Table(Name = "spelldifficulty_dbc")]
public class MySqlSpellDifficulty
{
    [PrimaryKey]
    [Column(Name = "id")]
    public uint Id { get; set; }

    [Column(Name = "spellid0")]
    public uint Normal { get; set; }

    [Column(Name = "spellid1")]
    public uint Heroic { get; set; }

    [Column(Name = "spellid2")]
    public uint HeroicOf10 { get; set; }

    [Column(Name = "spellid3")]
    public uint HeroicOf25 { get; set; }
}

[Table(Name = "spelldifficulty_dbc")]
public class MySqlSpellDifficultyAzeroth
{
    [PrimaryKey]
    [Column(Name = "ID")]
    public uint Id { get; set; }

    [Column(Name = "DifficultySpellID_1")]
    public uint Normal { get; set; }

    [Column(Name = "DifficultySpellID_2")]
    public uint Heroic { get; set; }

    [Column(Name = "DifficultySpellID_3")]
    public uint HeroicOf10 { get; set; }

    [Column(Name = "DifficultySpellID_4")]
    public uint HeroicOf25 { get; set; }
}
