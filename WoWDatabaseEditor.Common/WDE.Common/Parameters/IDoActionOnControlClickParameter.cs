using System.Threading.Tasks;
using WDE.Module.Attributes;

namespace WDE.Common.Parameters;

/// <summary>A parameter that does something with its value on Ctrl / Cmd + click (e.g. opens the referenced
/// script). For parameters defined elsewhere use <see cref="IParameterControlClickHandler"/>.</summary>
public interface IDoActionOnControlClickParameter
{
    Task Invoke(long value);
}

/// <summary>Ctrl / Cmd + click on a parameter value, for parameters a module doesn't own: e.g. the spell info module
/// opens the spell for every spell parameter.</summary>
[NonUniqueProvider]
public interface IParameterControlClickHandler
{
    bool CanHandle(IParameter parameter);
    Task Handle(IParameter parameter, long value);
    /// <summary>What the action is called in the UI (quick access settings), e.g. "Spell info".</summary>
    string ActionName => "Open";
}

/// <summary>What Ctrl / Cmd + click on a parameter value does, for every editor showing parameter values
/// (scripts, tables...): the parameter's own action (<see cref="IDoActionOnControlClickParameter"/>), else the first
/// <see cref="IParameterControlClickHandler"/> taking it.</summary>
[UniqueProvider]
public interface IParameterControlClickService
{
    bool CanHandle(IParameter? parameter);

    /// <summary>The action's name for the UI, null when the parameter has none.</summary>
    string? ActionName(IParameter? parameter);

    /// <summary>Runs the action; false when nothing handles the parameter (the click should do its usual thing).</summary>
    Task<bool> TryHandle(IParameter? parameter, long value);
}
