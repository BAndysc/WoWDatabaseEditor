using System;
using System.Threading.Tasks;
using WDE.Common.Parameters;
using WDE.Module.Attributes;

namespace WDE.SpellInfo.Services;

/// <summary>Ctrl / Cmd + click on any spell parameter value (scripts, tables...) opens the spell's info.</summary>
[AutoRegister]
[SingleInstance]
public class SpellParameterControlClick : IParameterControlClickHandler
{
    // every parameter whose value is a spell id (negative = all ranks for SpellOrRankedSpellParameter)
    private static readonly string[] SpellParameterKeys =
    {
        "SpellParameter", "DbcSpellParameter", "SpellOrRankedSpellParameter", "SpellAreaSpellParameter"
    };

    private readonly IParameterFactory parameterFactory;
    private readonly Lazy<ISpellInfoPageService> pageService;

    public SpellParameterControlClick(IParameterFactory parameterFactory, Lazy<ISpellInfoPageService> pageService)
    {
        this.parameterFactory = parameterFactory;
        this.pageService = pageService;
    }

    public string ActionName => "Spell info";

    public bool CanHandle(IParameter parameter)
    {
        // SpellParameter, Spell(spell_override)Parameter...
        if (parameter is ISpellParameter)
            return true;
        foreach (var key in SpellParameterKeys)
            if (parameterFactory.IsRegisteredLong(key) && ReferenceEquals(parameterFactory.Factory(key), parameter))
                return true;
        return false;
    }

    public Task Handle(IParameter parameter, long value)
    {
        var spell = Math.Abs(value);
        if (spell is > 0 and <= int.MaxValue)
            pageService.Value.Open((int)spell);
        return Task.CompletedTask;
    }
}
