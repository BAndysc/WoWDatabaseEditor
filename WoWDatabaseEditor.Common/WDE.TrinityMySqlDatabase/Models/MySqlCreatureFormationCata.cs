using LinqToDB.Mapping;
using WDE.MySqlDatabaseCommon.CommonModels;

namespace WDE.TrinityMySqlDatabase.Models;

// Cataclysm creature_formations renamed several columns:
//   dist -> FollowDistance, angle -> FollowAngle, point_1 -> InversionPoint1, point_2 -> InversionPoint2.
[Table(Name = "creature_formations")]
public class MySqlCreatureFormationCata : MySqlCreatureFormation
{
    [Column(Name = "FollowDistance")]
    public override float Dist { get; set; }

    [Column(Name = "FollowAngle")]
    public override float Angle { get; set; }

    // the inversion points are signed in Cataclysm (-1 = no inversion point), reading them directly
    // as uint overflows, so the raw columns are mapped and exposed as unsigned (-1 becomes 0)
    [Column(Name = "InversionPoint1")]
    public int RawPoint1 { get; set; }

    [Column(Name = "InversionPoint2")]
    public int RawPoint2 { get; set; }

    [NotColumn]
    public override uint Point1
    {
        get => RawPoint1 < 0 ? 0 : (uint)RawPoint1;
        set => RawPoint1 = (int)value;
    }

    [NotColumn]
    public override uint Point2
    {
        get => RawPoint2 < 0 ? 0 : (uint)RawPoint2;
        set => RawPoint2 = (int)value;
    }
}
