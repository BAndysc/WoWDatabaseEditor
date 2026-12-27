using WDE.Common.Database;
using WDE.SqlQueryGenerator;

namespace WDE.QueryGenerators.Base;

public abstract class BaseInsertQueryProvider<T> : IInsertQueryProvider<T>
{
    public virtual IQuery Insert(T t)
    {
        return Queries.Table(TableName).Insert(Convert(t));
    }

    public virtual IQuery BulkInsert(IReadOnlyCollection<T> collection)
    {
        return Queries.Table(TableName).BulkInsert(collection.Select(Convert));
    }

    public IQuery BulkReplace(IReadOnlyCollection<T> collection)
    {
        if (RowKey.Length == 0)
            return BulkInsert(collection);
        var transaction = Queries.BeginTransaction(TableName.Database);
        foreach (var where in transaction.Table(TableName).WhereRows(collection.Select(Convert), RowKey))
            where.Delete();
        transaction.Add(BulkInsert(collection));
        return transaction.Close();
    }

    /// <summary>The columns which tell the rows of the table apart, for <see cref="BulkReplace"/>.</summary>
    protected virtual string[] RowKey => [];

    protected abstract object Convert(T obj);

    public abstract DatabaseTable TableName { get; }
}