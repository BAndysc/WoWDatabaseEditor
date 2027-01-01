using WDE.Common.Managers;
using WDE.Common.Parameters;
using WDE.Parameters;
using WDE.SmartScriptEditor.Models;

namespace WDE.SmartScriptEditor.Inspections
{
    public class ParameterRangeInspection : IActionInspection, IEventInspection
    {
        private readonly bool skipsInvalidBooleans;

        /// <param name="skipsInvalidBooleans">the core does not load a row when a yes/no parameter is something else</param>
        public ParameterRangeInspection(bool skipsInvalidBooleans)
        {
            this.skipsInvalidBooleans = skipsInvalidBooleans;
        }

        private static int ContainsAllFlags(FlagParameter fp, long val)
        {
            if (fp.Items == null || val == -1) // -1 = all of them
                return 0;
            
            for (int i = 0; i < 32; ++i)
            {
                if (((1 << i) & val) > 0 && !fp.Items.ContainsKey(1 << i))
                    return (1 << i);
            }
            return 0;
        }
        
        public InspectionResult? Inspect(SmartBaseElement e)
        {
            for (int i = 0; i < e.ParametersCount; ++i)
            {
                if (skipsInvalidBooleans && e.GetParameter(i) is { IsUsed: true, Parameter: BoolParameter, Value: not (0 or 1) } wrong)
                    return new InspectionResult()
                    {
                        Severity = DiagnosticSeverity.Error,
                        Message = $"Parameter `{wrong.Name}` is {wrong.Value}, but it has to be 0 or 1: the core can skip the whole row",
                        Line = e.VirtualLineId
                    };

                if (e.GetParameter(i).IsUsed &&
                    e.GetParameter(i).HasItems)
                {
                    if (e.GetParameter(i).Parameter is FlagParameter fp &&
                        e.GetParameter(i).Value > 0 &&
                        ContainsAllFlags(fp, e.GetParameter(i).Value) != 0)
                    {
                        var unknownFlag = ContainsAllFlags(fp, e.GetParameter(i).Value);
                        return new InspectionResult()
                        {
                            Severity = DiagnosticSeverity.Info,
                            Message = $"Parameter `{e.GetParameter(i).Name}` uses non existing flag {unknownFlag}",
                            Line = e.VirtualLineId
                        }; 
                    }
                    
                    if (e.GetParameter(i).Value > 0 &&
                        e.GetParameter(i).Parameter is not FlagParameter &&
                        !e.GetParameter(i).Parameter.AllowUnknownItems &&
                        e.GetParameter(i).Items is { } items && // unknown when another parameter decides what it is
                        !items.ContainsKey(e.GetParameter(i).Value))
                    {
                        return new InspectionResult()
                        {
                            Severity = DiagnosticSeverity.Info,
                            Message = $"Parameter `{e.GetParameter(i).Name}` value out of range ({e.GetParameter(i).Value})",
                            Line = e.VirtualLineId
                        };   
                    }
                }
            }

            return null;
        }

        public InspectionResult? Inspect(SmartAction a)
        {
            return Inspect((SmartBaseElement)a);
        }

        public InspectionResult? Inspect(SmartEvent e)
        {
            return Inspect((SmartBaseElement)e);
        }
    }
}