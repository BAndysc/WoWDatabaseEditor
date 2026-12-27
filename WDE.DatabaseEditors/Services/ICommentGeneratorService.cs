using WDE.DatabaseEditors.Data.Structs;
using WDE.DatabaseEditors.Models;
using WDE.Module.Attributes;

namespace WDE.DatabaseEditors.Services;

[UniqueProvider]
public interface ICommentGeneratorService
{
    /// <summary>The comment to write. One which nobody changed stays as it is in the database, when that is known.</summary>
    string? GenerateFinalComment(DatabaseEntity entity, DatabaseTableDefinitionJson tableDefinition, ColumnFullName columnName);
    string GenerateAutoCommentOnly(DatabaseEntity entity, DatabaseTableDefinitionJson tableDefinition, ColumnFullName columnName);
}