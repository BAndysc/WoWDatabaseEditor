using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FuzzySharp;
using FuzzySharp.PreProcess;
using Prism.Events;
using WDE.Common;
using WDE.Common.Events;
using WDE.Common.Managers;
using WDE.Common.Parameters;
using WDE.Common.QuickAccess;
using WDE.Common.Types;
using WDE.Common.Utils;
using WDE.Module.Attributes;
using WDE.Parameters.Models;

namespace WDE.Parameters.QuickAccess;

[UniqueProvider]
internal interface IQuickAccessRegisteredParameters
{
    void Register(QuickAccessMode mode, string key, string name);
    IEnumerable<(string key, string name)> RegisteredLimited { get; }
    IEnumerable<(string key, string name)> RegisteredAll { get; }
    IEnumerable<(string key, string name)> RegisteredFull { get; }
}

[SingleInstance]
[AutoRegister]
internal class QuickAccessRegisteredParameters : IQuickAccessRegisteredParameters
{
    private List<(string key, string name)> registeredLimited = new();
    private List<(string key, string name)> registeredAll = new();
    private List<(string key, string name)> registeredFull = new();
    
    public void Register(QuickAccessMode mode, string key, string name)
    {
        if (mode == QuickAccessMode.None)
            return;
        
        registeredAll.Add((key, name));

        if (mode == QuickAccessMode.Full)
            registeredFull.Add((key, name));
        else
            registeredLimited.Add((key, name));
    }

    public IEnumerable<(string key, string name)> RegisteredLimited => registeredLimited;
    public IEnumerable<(string key, string name)> RegisteredAll => registeredAll;
    public IEnumerable<(string key, string name)> RegisteredFull => registeredFull;
}

[AutoRegister]
public class ParametersSearch : IQuickAccessSearchProvider
{
    private readonly IParameterFactory parameterFactory;
    private readonly IQuickAccessRegisteredParameters parameters;
    private readonly IParametersSearchSettings settings;
    private readonly IQuickCommands quickCommands;
    private readonly IParameterControlClickService controlClick;
    // items of a parameter with a Ctrl+click action (e.g. spells -> spell info) open it instead of copying the id
    private readonly AsyncAutoCommand<(IParameter<long>, long)?> controlClickCommand;

    private AsyncAutoCommand<(INumberSolutionItemProvider, long)?> openItemCommand;

    internal ParametersSearch(IEventAggregator eventAggregator,
        IParameterFactory parameterFactory, 
        IQuickAccessRegisteredParameters parameters,
        IParametersSearchSettings settings,
        IQuickCommands quickCommands,
        IParameterControlClickService controlClick)
    {
        this.controlClick = controlClick;
        controlClickCommand = new AsyncAutoCommand<(IParameter<long>, long)?>(async tuple =>
        {
            var (parameter, value) = tuple!.Value;
            quickCommands.CloseSearchCommand.Execute(null);
            await controlClick.TryHandle(parameter, value);
        });
        this.parameterFactory = parameterFactory;
        this.parameters = parameters;
        this.settings = settings;
        this.quickCommands = quickCommands;

        openItemCommand = new AsyncAutoCommand<(INumberSolutionItemProvider, long)?>(async tuple =>
        {
            var (provider, entry) = tuple!.Value;
            var solutionItem = await provider.CreateSolutionItem(entry);
            if (solutionItem != null)
            {       
                eventAggregator.GetEvent<EventRequestOpenItem>().Publish(solutionItem);
            }
            quickCommands.CloseSearchCommand.Execute(null);
        });
    }

    public int Order => 500;

    public async Task Provide(string text, Action<QuickAccessItem> produce, CancellationToken cancellationToken)
    {
        text = text.ToLower();

        await Process(parameters.RegisteredAll, text, produce, cancellationToken, (a, b) => b.Contains(a, StringComparison.OrdinalIgnoreCase) ? 100 : 0);
        if (cancellationToken.IsCancellationRequested)
            return;
        await Process(parameters.RegisteredFull, text, produce, cancellationToken, (a, b) => b.Contains(a, StringComparison.OrdinalIgnoreCase) ? 0 : Fuzz.WeightedRatio(a, b.ToLower(), PreprocessMode.None));
    }

    private async Task Process(IEnumerable<(string key, string name)> parameters, string text, Action<QuickAccessItem> produce, CancellationToken cancellationToken, Func<string, string, int> scorer)
    {
        List<(int, long, QuickAccessItem)> results = new();
        long? textAsNumber = null;
        if (long.TryParse(text, out var textAsNumber_))
            textAsNumber = textAsNumber_;

        foreach (var model in parameters)
        {
            if (cancellationToken.IsCancellationRequested)
                return;

            var parameter = parameterFactory.Factory(model.key);
            
            if (parameter.Items == null)
                continue;

            var nameScore = scorer(text, model.name.ToLower());
            // the item runs the parameter's Ctrl+click action (spells: spell info) - the default for such parameters
            bool opens = settings.IsControlClickForParameter(model.key);
            bool nameMatches = false;//nameScore > 70;

            int total = 0;
            foreach (var item in parameter.Items)
            {
                var fullName = parameter.Prefix + item.Value.Name;

                var itemScore = scorer(text, fullName);

                if (textAsNumber.HasValue && textAsNumber == item.Key)
                    itemScore = 101;
                
                if (nameMatches || itemScore > 70)
                {
                    var provider = settings.GetProviderForParameter(model.key);
                    QuickAccessItem quickItem;
                    if (provider != null)
                    {
                        quickItem = new QuickAccessItem(provider.GetImage(), fullName,  item.Key.ToString(), provider.GetName(), openItemCommand, (provider, item.Key), (byte)itemScore);
                    }
                    else
                    {
                        var icon = model.key == "SpellParameter" ? new ImageUri($"Spell/{item.Key}") : new ImageUri("Icons/icon_copy.png");
                        quickItem = opens
                            ? new QuickAccessItem(icon, fullName, item.Key.ToString(), model.name, controlClickCommand, (parameter, item.Key), (byte)itemScore)
                            : new QuickAccessItem(icon, fullName, item.Key.ToString(), model.name, quickCommands.CopyCommand, item.Key, (byte)itemScore);
                    }
                    results.Add((-Math.Max(nameScore, itemScore), item.Key, quickItem));
                    total++;

                    if (total >= 100)
                    {
                        results.Add((nameScore, nameScore, quickCommands.AndMoreItem));
                        break;
                    }
                }
            }
            
            if (cancellationToken.IsCancellationRequested)
                return;
        }

        results.Sort(Comparer<(int, long, QuickAccessItem)>.Create((a, b) =>
        {
            if (a.Item1 == b.Item1)
                return a.Item2.CompareTo(b.Item2);
            return a.Item1.CompareTo(b.Item1);
        }));
        
        foreach (var r in results)
        {
            produce(r.Item3);
            if (cancellationToken.IsCancellationRequested)
                return;
        }
    }
}