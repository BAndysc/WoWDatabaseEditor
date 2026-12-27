using System;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using WDE.Common;
using WDE.Common.Database;
using WDE.Common.Solution;
using WDE.Module.Attributes;
using WDE.SqlQueryGenerator;

namespace WDE.PacketViewer.Solutions;

/// <summary>The chosen suggestions of an open document. It is never stored: with it everything which works with the SQL of
/// a document (the toolbar, the menu) works with the suggestions too.</summary>
public class SniffSuggestionsSolutionItem : ISolutionItem
{
    private readonly Func<Task<IQuery>> query;

    public SniffSuggestionsSolutionItem(string name, Func<Task<IQuery>> query)
    {
        Name = name;
        this.query = query;
    }

    public string Name { get; }
    public bool IsContainer => false;
    public ObservableCollection<ISolutionItem>? Items => null;
    public string? ExtraId => null;
    public bool IsExportable => false;
    public ISolutionItem Clone() => this;

    public Task<IQuery> GenerateQuery() => query();
}

[AutoRegister]
public class SniffSuggestionsSolutionItemProviders : ISolutionNameProvider<SniffSuggestionsSolutionItem>,
    ISolutionItemSqlProvider<SniffSuggestionsSolutionItem>, ISolutionItemSerializer<SniffSuggestionsSolutionItem>
{
    public string GetName(SniffSuggestionsSolutionItem item) => item.Name;

    public Task<IQuery> GenerateSql(SniffSuggestionsSolutionItem item) => item.GenerateQuery();

    // nothing to restore later
    public ISmartScriptProjectItem? Serialize(SniffSuggestionsSolutionItem item, bool forMostRecentlyUsed) => null;
}
