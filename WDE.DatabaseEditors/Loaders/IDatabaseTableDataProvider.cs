using System.Collections.Generic;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.DatabaseEditors.Models;
using WDE.Module.Attributes;

namespace WDE.DatabaseEditors.Loaders
{
    [UniqueProvider]
    public class TableLoadException : System.Exception
    {
        public TableLoadException(string message, System.Exception? inner = null) : base(message, inner) { }
    }

    public interface IDatabaseTableDataProvider
    {
        // silent: throw TableLoadException instead of showing an error dialog (callers that must not block on a modal
        // box, such as MCP tools)
        Task<IDatabaseTableData?> Load(DatabaseTable tableName, string? customWhere, long? offset, int? limit, DatabaseKey[]? keys, bool silent = false);
        Task<long> GetCount(DatabaseTable tableName, string? customWhere, IEnumerable<DatabaseKey>? keys);
    }
}