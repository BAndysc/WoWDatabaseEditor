using System;
using LinqToDB.Mapping;
using WDE.Common.Database;

namespace WDE.TrinityMySqlDatabase.Models
{
    [Table(Name = "acore_string")]
    public class ACoreString : ITrinityString
    {
        [PrimaryKey]
        [Column(Name = "entry")]
        public uint Entry { get; set; }

        // AzerothCore keeps the translations in acore_string_locale (entry, locale, content),
        // the locale properties below are filled from there by the database provider
        [Column(Name = "content_default")] public string ContentDefault { get; set; } = "";
        [NotColumn] public string? ContentLocKo { get; set; }
        [NotColumn] public string? ContentLocFr { get; set; }
        [NotColumn] public string? ContentLocDe { get; set; }
        [NotColumn] public string? ContentLocZhCn { get; set; }
        [NotColumn] public string? ContentLocZhTw { get; set; }
        [NotColumn] public string? ContentLocEsEs { get; set; }
        [NotColumn] public string? ContentLocEsMx { get; set; }
        [NotColumn] public string? ContentLocRu { get; set; }

        public int LocalesCount => 8;

        public string? this[int index]
        {
            get
            {
                switch (index)
                {
                    case 0: return ContentDefault;
                    case 1: return ContentLocKo;
                    case 2: return ContentLocFr;
                    case 3: return ContentLocDe;
                    case 4: return ContentLocZhCn;
                    case 5: return ContentLocZhTw;
                    case 6: return ContentLocEsEs;
                    case 7: return ContentLocEsMx;
                    case 8: return ContentLocRu;
                    default:
                        throw new IndexOutOfRangeException();
                }
            }
        }
    }

    [Table(Name = "acore_string_locale")]
    public class ACoreStringLocale
    {
        [PrimaryKey(0)]
        [Column(Name = "entry")]
        public uint Entry { get; set; }

        [PrimaryKey(1)]
        [Column(Name = "locale")]
        public string Locale { get; set; } = "";

        [Column(Name = "content")]
        public string? Content { get; set; }
    }
}
