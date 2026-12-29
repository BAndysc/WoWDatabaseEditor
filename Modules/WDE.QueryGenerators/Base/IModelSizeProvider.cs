using WDE.Module.Attributes;
using WDE.SqlQueryGenerator;

namespace WDE.QueryGenerators.Base;

/// <summary>How much space the creatures with a model take.</summary>
[NonUniqueProvider]
public interface IModelSizeProvider
{
    /// <param name="model">has to be in the table already</param>
    /// <param name="boundingRadius">in yards, null = stays as it is</param>
    /// <param name="combatReach">in yards</param>
    /// <param name="comment">for the reader of the query</param>
    IQuery SetSize(uint model, float? boundingRadius, float combatReach, string? comment);
}
