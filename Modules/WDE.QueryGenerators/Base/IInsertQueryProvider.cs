using WDE.Common.Database;
using WDE.Module.Attributes;
using WDE.SqlQueryGenerator;

namespace WDE.QueryGenerators.Base;

[NonUniqueProvider]
public interface IInsertQueryProvider<T>
{
    IQuery Insert(T t);
    IQuery BulkInsert(IReadOnlyCollection<T> collection);
    /// <summary>Like <see cref="BulkInsert"/>, but the same rows can be there already: those are deleted first.</summary>
    IQuery BulkReplace(IReadOnlyCollection<T> collection) => BulkInsert(collection);
    DatabaseTable TableName { get; }
    int Priority => 0;
}