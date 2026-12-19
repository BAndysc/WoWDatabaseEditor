using System;
using System.Collections.Generic;
using System.Linq;
using WDE.DatabaseEditors.Data.Structs;

namespace WDE.DatabaseEditors.Utils;

/// <summary>
/// Adds a "Pick from 3D" button after every X/Y/Z(/orientation) column triple of a table (position_x,
/// target_position_x, PositionX...), so world positions can be clicked in the 3D view instead of typed.
/// The columns are added to what the editors SHOW only - never to the definition itself (the definition
/// editor saves definitions back to json).
/// </summary>
public static class PositionPickColumns
{
    public const string MetaPrefix = "pick_position:";

    /// <param name="fields">the columns of one group</param>
    /// <param name="allColumns">every column of the table: the map column often sits in another group</param>
    public static IList<DatabaseColumnJson> WithPickButtons(IList<DatabaseColumnJson> fields, IList<DatabaseColumnJson> allColumns)
    {
        List<DatabaseColumnJson>? result = null;
        for (int i = 0; i < fields.Count; ++i)
        {
            var column = fields[i];
            if (TryGetTriple(fields, column, out var y, out var z) is not { } prefix)
                continue;
            var orientation = Find(fields, prefix, "orientation") ?? Find(fields, prefix, "o");
            var map = Find(allColumns, prefix, "map") ?? Find(allColumns, prefix, "mapid") ?? Find(allColumns, "", "map") ?? Find(allColumns, "", "mapid");

            var last = new[] { column, y, z, orientation }.Where(c => c != null).Max(c => fields.IndexOf(c!));
            result ??= fields.ToList();
            var insertAt = result.IndexOf(fields[last]) + 1;
            result.Insert(insertAt, new DatabaseColumnJson
            {
                Name = "Pick position",
                Help = "Pick the position in the 3D view: click the ground, click-drag to set the facing",
                Meta = MetaPrefix + string.Join(",", new[] { column.DbColumnName, y.DbColumnName, z.DbColumnName, orientation?.DbColumnName ?? "" }) +
                       (map != null ? ";map=" + map.DbColumnName : ""),
                PreferredWidth = 110
            });
        }
        return result ?? fields;
    }

    private static string? TryGetTriple(IList<DatabaseColumnJson> fields, DatabaseColumnJson column, out DatabaseColumnJson y, out DatabaseColumnJson z)
    {
        y = z = null!;
        if (column.IsMetaColumn || !column.IsTypeFloat || column.ForeignTable != null)
            return null;
        var name = Normalize(column.DbColumnName);
        string? prefix = null;
        if (name.EndsWith("positionx"))
            prefix = name[..^"positionx".Length];
        else if (name.EndsWith("posx"))
            prefix = name[..^"posx".Length];
        else if (name == "x")
            prefix = "";
        if (prefix == null)
            return null;
        var axis = name[prefix.Length..^1]; // "position" / "pos" / ""
        var foundY = Find(fields, prefix, axis + "y");
        var foundZ = Find(fields, prefix, axis + "z");
        if (foundY == null || foundZ == null || !foundY.IsTypeFloat || !foundZ.IsTypeFloat)
            return null;
        y = foundY;
        z = foundZ;
        return prefix;
    }

    private static DatabaseColumnJson? Find(IList<DatabaseColumnJson> fields, string prefix, string suffix) =>
        fields.FirstOrDefault(f => !f.IsMetaColumn && f.ForeignTable == null && Normalize(f.DbColumnName) == prefix + suffix);

    private static string Normalize(string? name) => (name ?? "").Replace("_", "").ToLowerInvariant();
}
