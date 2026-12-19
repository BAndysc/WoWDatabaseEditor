using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows.Input;
using Prism.Commands;
using PropertyChanged.SourceGenerator;
using WDE.Common;
using WDE.Common.Types;
using WDE.Common.Utils;
using WDE.Module.Attributes;
using WDE.MVVM;
using WDE.MVVM.Observable;

namespace WDE.Parameters.QuickAccess;

[AutoRegister]
internal class ParameterSearchConfiguration : ObservableBase, IConfigurable
{
    public ParameterSearchConfiguration(ISolutionItemProvideService solutionItemProvideService,
        IParametersSearchSettings settings,
        IQuickAccessRegisteredParameters parameters)
    {
        Dictionary<string, List<INumberSolutionItemProvider>> byParameterProviders = new();
        foreach (var provider in solutionItemProvideService.AllCompatible)
        {
            if (provider is INumberSolutionItemProvider numberSolutionItemProvider)
            {
                var parameter = numberSolutionItemProvider.ParameterName;
                if (!byParameterProviders.TryGetValue(parameter, out var list))
                    list = byParameterProviders[parameter] = new();
                list.Add(numberSolutionItemProvider);
            }
        }

        foreach (var param in parameters.RegisteredAll)
        {
            // parameters with solution items to open, or with a Ctrl+click action (spells: spell info)
            if (byParameterProviders.TryGetValue(param.key, out var providers) || settings.GetControlClickActionName(param.key) != null)
            {
                providers ??= new();
                var parameter = new SearchConfigurationParameter(settings, param.name, param.key, providers);
                parameter.ToObservable(o => o.IsModified).SubscribeAction(_ => RaisePropertyChanged(nameof(IsModified)));
                Parameters.Add(parameter);
            }
        }

        Save = new DelegateCommand(() =>
        {
            foreach (var param in Parameters)
            {
                if (param.Action.Key == "default")
                    settings.ResetProvider(param.ParameterKey);
                else if (param.Action.Key == "copy")
                    settings.SetCopy(param.ParameterKey);
                else if (param.Action.Key == "ctrlclick")
                    settings.SetControlClick(param.ParameterKey);
                else if (param.Action.Provider != null)
                    settings.SetProvider(param.ParameterKey, param.Action.Provider);
                param.Save();
            }
            settings.Save();
        });
    }
    
    public ICommand Save { get; }
    public ImageUri Icon { get; } = new ImageUri("Icons/document_startmenu_big.png");
    public string Name => "Quick access";
    public string? ShortDescription => "You can configure the default action in quick access window for each parameter here";
    public bool IsModified => Parameters.Any(p => p.IsModified);
    public bool IsRestartRequired => false;
    public ConfigurableGroup Group => ConfigurableGroup.Advanced;
    public List<SearchConfigurationParameter> Parameters { get; } = new();
}

internal partial class SearchConfigurationParameter
{
    public SearchConfigurationParameter(IParametersSearchSettings settings, 
        string friendlyName, 
        string parameterKey, 
        List<INumberSolutionItemProvider> providers)
    {
        ParameterName = friendlyName;
        ParameterKey = parameterKey;
        SearchConfigurationAction? copyAction = null;
        SearchConfigurationAction? defaultAction = null;
        Actions = providers.Select(p => new SearchConfigurationAction(p, p.GetName(), p.GetName())).ToList();
        // the parameter's Ctrl+click action (spells: "Spell info") is listed first and is the default
        var controlClickName = settings.GetControlClickActionName(parameterKey);
        SearchConfigurationAction? controlClickAction = null;
        if (controlClickName != null)
            Actions.Insert(0, controlClickAction = new SearchConfigurationAction(null, controlClickName, "ctrlclick"));
        if (controlClickName != null)
            defaultAction = new SearchConfigurationAction(null, $"Default ({controlClickName})", "default");
        else if (settings.GetDefaultProviderForParameter(parameterKey) is { } defaultProvider)
            defaultAction = new SearchConfigurationAction(null, $"Default ({defaultProvider.GetName()})", "default");
        copyAction = new SearchConfigurationAction(null, "Copy", "copy");
        Actions.AddIfNotNull(defaultAction);
        Actions.AddIfNotNull(copyAction);

        if (settings.IsCopyForParameter(parameterKey))
            action = savedAction = copyAction;
        else if (controlClickAction != null && settings.IsControlClickSavedForParameter(parameterKey))
            action = savedAction = controlClickAction;
        else if (settings.GetSavedProviderForParameter(parameterKey) is { } provider)
        {
            var indexOf = providers.IndexOf(provider);
            if (indexOf == -1)
                action = savedAction = Actions[^1];
            else
                action = savedAction = Actions[indexOf + (controlClickAction != null ? 1 : 0)];
        }
        else if (defaultAction != null)
            action = savedAction = defaultAction;
        else
            action = savedAction = copyAction;
    }

    public void Save() => SavedAction = action;

    public bool IsModified => action != savedAction;
    public string ParameterName { get; }
    public string ParameterKey { get; }
    public List<SearchConfigurationAction> Actions { get; }
    [AlsoNotify(nameof(IsModified))] [Notify] private SearchConfigurationAction action;
    [AlsoNotify(nameof(IsModified))] [Notify] private SearchConfigurationAction savedAction;
}

internal class SearchConfigurationAction
{
    public INumberSolutionItemProvider? Provider { get; }
    public string Name { get; }
    public string Key { get; }
    
    public SearchConfigurationAction(INumberSolutionItemProvider? provider, string name, string key)
    {
        Provider = provider;
        Name = name;
        Key = key;
    }
}