using System.Linq;
using WDE.DatabaseEditors.Data.Interfaces;
using WDE.DatabaseEditors.Extensions;
using WDE.DatabaseEditors.Models;

namespace WDE.DatabaseEditors.Services;

public static class AutoCommentStripper
{
    /// <summary>
    /// Rows loaded to be generated again: keep only the user part of auto-commented columns, like the table editors do
    /// on load (the query generator prefixes "&lt;generated&gt; // " again). Without it every regeneration of loaded rows
    /// doubled the prefix ("Helix Gearbreaker // Helix Gearbreaker // text"). The whole comment is remembered: a row whose
    /// comment is not changed keeps it.
    /// </summary>
    public static void StripAutoComments(this IDatabaseTableData data, ICommentGeneratorService commentGenerator)
    {
        var commentColumns = data.TableDefinition.Groups.SelectMany(g => g.Fields)
            .Where(f => f.AutogenerateComment != null && !f.IsMetaColumn && !f.IsConditionColumn)
            .ToList();
        if (commentColumns.Count == 0)
            return;
        foreach (var entity in data.Entities)
        {
            foreach (var column in commentColumns)
            {
                if (entity.GetCell(column.DbColumnFullName) is not DatabaseField<string> field)
                    continue;
                var generated = commentGenerator.GenerateAutoCommentOnly(entity, data.TableDefinition, column.DbColumnFullName);
                if (entity.ExistInDatabase)
                    entity.SetDatabaseComment(column.DbColumnFullName, new DatabaseComment(field.Current.Value, generated));
                field.Current.Value = field.Current.Value.GetCommentUnlessDefault(generated, column.CanBeNull);
                field.Original.Value = field.Original.Value.GetCommentUnlessDefault(generated, column.CanBeNull);
            }
        }
    }
}
