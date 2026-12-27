using WDE.Common;
using WDE.Common.Database;
using WDE.SqlQueryGenerator;

namespace WDE.QueryGenerators.Base;

internal class QueryGenerator<R> : IQueryGenerator<R>
{
    private IInsertQueryProvider<R>? insertProvider;
    private IDeleteQueryProvider<R>? deleteProvider;
    private IDeleteAllQueryProvider<R>? deleteAllProvider;
    private IUpdateQueryProvider<R>? updateProvider;

    public QueryGenerator(IEnumerable<IInsertQueryProvider<R>> insertProviders,
        IEnumerable<IDeleteQueryProvider<R>> deleteProviders,
        IEnumerable<IDeleteAllQueryProvider<R>> deleteAllProviders,
        IEnumerable<IUpdateQueryProvider<R>> updateProviders)
    {
        insertProvider = insertProviders.MaxBy(p => p.Priority);

        deleteProvider = deleteProviders.MaxBy(p => p.Priority);

        deleteAllProvider = deleteAllProviders.MaxBy(p => p.Priority);

        updateProvider = updateProviders.MaxBy(p => p.Priority);

        if (insertProvider == null && deleteProvider == null && updateProvider == null)
            // expected: not every core has every table (no creature formations on cmangos, no mangos waypoints on
            // trinity). Callers get null from the Try* methods. It used to be logged as an error on every start,
            // which also went out through the error reporting.
            LOG.LogInformation("No query provider for " + typeof(R) + " on this core");
    }

    public IQuery? TryInsert(R element) => insertProvider?.Insert(element);
    public IQuery? TryBulkInsert(IReadOnlyCollection<R> elements) => insertProvider?.BulkInsert(elements);

    public IQuery? TryBulkReplace(IReadOnlyCollection<R> elements) => insertProvider?.BulkReplace(elements);

    public IQuery? TryDelete(R element) => deleteProvider?.Delete(element);
    public IQuery? TryDeleteAll(R element) => deleteAllProvider?.DeleteAll(element);
    public IQuery? TryUpdate(R element) => updateProvider?.Update(element);

    public DatabaseTable? TableName => insertProvider?.TableName;
}