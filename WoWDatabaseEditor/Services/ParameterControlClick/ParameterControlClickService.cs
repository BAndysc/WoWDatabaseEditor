using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Parameters;
using WDE.Module.Attributes;

namespace WoWDatabaseEditorCore.Services.ParameterControlClick;

[AutoRegister]
[SingleInstance]
public class ParameterControlClickService : IParameterControlClickService
{
    private readonly Lazy<IReadOnlyList<IParameterControlClickHandler>> handlers;

    public ParameterControlClickService(Func<IEnumerable<IParameterControlClickHandler>> handlers)
    {
        // modules register handlers while loading: read them on first use
        this.handlers = new Lazy<IReadOnlyList<IParameterControlClickHandler>>(() => handlers().ToList());
    }

    private IParameterControlClickHandler? HandlerOf(IParameter parameter)
    {
        foreach (var handler in handlers.Value)
            if (handler.CanHandle(parameter))
                return handler;
        return null;
    }

    public bool CanHandle(IParameter? parameter) =>
        parameter is IDoActionOnControlClickParameter || (parameter != null && HandlerOf(parameter) != null);

    public string? ActionName(IParameter? parameter) =>
        parameter is IDoActionOnControlClickParameter ? "Open" : parameter != null ? HandlerOf(parameter)?.ActionName : null;

    public async Task<bool> TryHandle(IParameter? parameter, long value)
    {
        if (parameter is IDoActionOnControlClickParameter own)
        {
            await own.Invoke(value);
            return true;
        }
        if (parameter == null || HandlerOf(parameter) is not { } handler)
            return false;
        await handler.Handle(parameter, value);
        return true;
    }
}
