using System.Collections.Generic;
using WDE.Common.Database;
using WDE.Common.Services.QueryParser.Models;

namespace WDE.SqlInterpreter.Changes;

/// <summary>A DELETE or an UPDATE whose WHERE doesn't name its rows one by one, e.g. id >= 3.</summary>
/// <param name="Table">of the rows</param>
/// <param name="Updates">null = it deletes them</param>
/// <param name="Filter">tells which rows</param>
public sealed record FilteredStatement(DatabaseTable Table, IReadOnlyList<UpdateElement>? Updates, RowFilter Filter);

/// <param name="Queries">which name their rows</param>
/// <param name="Filtered">which don't, but tell which they are</param>
/// <param name="NotUnderstood">all others which change something</param>
public sealed record ParsedSql(IReadOnlyList<IBaseQuery> Queries, IReadOnlyList<FilteredStatement> Filtered, IReadOnlyList<string> NotUnderstood);
