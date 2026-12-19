using Prism.Ioc;
using WDE.Common.Avalonia.Utils;
using WDE.Common.Parameters;
using WDE.Common.Utils;
using WDE.DatabaseEditors.Models;
using WDE.DatabaseEditors.ViewModels;

namespace WDE.DatabaseEditors.Avalonia.Utils;

/// <summary>Ctrl / Cmd + click on a table cell: the value's action (e.g. open the spell's info), see
/// <see cref="IParameterControlClickService"/>.</summary>
internal static class CellControlClick
{
    // template, multi row and single row cells
    private static IParameterValue? ValueOf(object? cell) => (cell as BaseDatabaseCellViewModel)?.ParameterValue;

    /// <summary>True when the cell's value has a Ctrl+click action (it was started).</summary>
    public static bool TryHandle(object? cell)
    {
        if (ValueOf(cell) is not IParameterValue<long> value)
            return false;
        var service = ViewBind.ContainerProvider.Resolve<IParameterControlClickService>();
        if (!service.CanHandle(value.Parameter))
            return false;
        service.TryHandle(value.Parameter, value.Value).ListenErrors();
        return true;
    }
}
