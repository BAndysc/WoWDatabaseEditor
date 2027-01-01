using System.Collections.Generic;
using WDE.Common.Parameters;

namespace WDE.SmartScriptEditor.Parameters;

/// <summary>The number of a point, or the value which the core takes for any of them.</summary>
public class AnyPointParameter : Parameter, IParameter<long>
{
    public AnyPointParameter(long anyPoint)
    {
        Items = new Dictionary<long, SelectOption> { [anyPoint] = new("Any point") };
    }

    public bool AllowUnknownItems => true;
}
