using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Services.QueryParser;
using WDE.Common.Services.QueryParser.Models;

namespace WDE.MapSpawns.Models.Solution;

/// <summary>Finds what SQL changes in tables which have no table editor on the core: rows belong together by a single column.</summary>
public abstract class KeyColumnQueryParser : IQueryParserProvider
{
    public bool IsFallback => true;

    /// <returns>null = the table is not for this parser</returns>
    protected abstract string? KeyColumnOf(DatabaseTable table);

    protected abstract void Add(DatabaseTable table, uint key);

    public abstract void Finish(IQueryParsingContext context);

    public Task<bool> ParseDelete(DeleteQuery query, IQueryParsingContext context) =>
        Task.FromResult(query.Where.Conditions.All(c => TryAdd(query.TableName, c.Columns, c.Values)));

    public Task<bool> ParseUpdate(UpdateQuery query, IQueryParsingContext context) =>
        Task.FromResult(query.Where.Conditions.All(c => TryAdd(query.TableName, c.Columns, c.Values)));

    public Task<bool> ParseInsert(InsertQuery query, IQueryParsingContext context) =>
        Task.FromResult(query.Inserts.All(row => TryAdd(query.TableName, query.Columns, row)));

    private bool TryAdd(DatabaseTable table, IReadOnlyList<string> columns, IReadOnlyList<object?> values)
    {
        if (KeyColumnOf(table) is not { } keyColumn)
            return false;
        for (int i = 0; i < columns.Count; ++i)
        {
            if (columns[i].Equals(keyColumn, StringComparison.OrdinalIgnoreCase) && values[i] is long key)
            {
                Add(table, (uint)key);
                return true;
            }
        }
        return false;
    }
}
