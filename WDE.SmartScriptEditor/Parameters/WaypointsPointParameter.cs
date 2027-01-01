using System.Collections.Generic;
using System.Threading.Tasks;
using WDE.Common.CoreVersion;
using WDE.Common.Database;
using WDE.Common.Parameters;
using WDE.Common.Services;
using WDE.SmartScriptEditor.Models;

namespace WDE.SmartScriptEditor.Parameters;

public class WaypointsPointParameter : IParameter<long>, ICustomPickerContextualParameter<long>
{
    private readonly ITableEditorPickerService pickerService;
    private readonly PathPointsTable paths;
    private readonly long anyPoint;
    private readonly IParameterPickerService parameterPickerService;

    public WaypointsPointParameter(ITableEditorPickerService pickerService,
        IParameterPickerService parameterPickerService, ISmartScriptFeatures features)
    {
        paths = features.PathPoints;
        anyPoint = features.AnyPathPoint;
        this.pickerService = pickerService;
        this.parameterPickerService = parameterPickerService;
    }
    
    public async Task<(long, bool)> PickValue(long value, object context)
    {
        if (context is SmartBaseElement element)
        {
            var pathId = element.GetParameter(1).Value;
            var newValue = await pickerService.PickByColumn(DatabaseTable.WorldTable(paths.Table), new DatabaseKey(pathId), paths.PointColumn, value, null, null);
            return (newValue ?? 0, newValue.HasValue);
        }
        return await parameterPickerService.PickParameter(Parameter.Instance, value);
    }

    public string? Prefix => null;
    
    public bool HasItems => true;

    public bool AllowUnknownItems => true;

    public string ToString(long value)
    {
        return value == anyPoint && anyPoint != 0 ? "any" : value.ToString();
    }

    public Dictionary<long, SelectOption>? Items => null;
}