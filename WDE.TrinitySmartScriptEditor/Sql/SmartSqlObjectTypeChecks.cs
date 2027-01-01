using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;

namespace WDE.TrinitySmartScriptEditor.Sql;

/// <summary>
/// Conditions which ask for the type of an object. The newest core has other numbers for the types, but only in new
/// conditions: the old ones still take the old numbers. The cores skip a condition with a type which they do not expect.
/// </summary>
public static class SmartSqlObjectTypeChecks
{
    /// <param name="Creature">number of the type</param>
    /// <param name="Player">number of the type</param>
    /// <param name="GameObject">number of the type</param>
    /// <param name="Corpse">number of the type</param>
    private readonly record struct TypeNumbers(int Creature, int Player, int GameObject, int Corpse)
    {
        public bool Has(long type) => type == Creature || type == Player || type == GameObject || type == Corpse;
        public long Mask => 1L << Creature | 1L << Player | 1L << GameObject | 1L << Corpse;
        public string Types => $"{Creature} creature, {Player} player, {GameObject} gameobject, {Corpse} corpse";
        public string Masks => $"{1 << Creature} creature, {1 << Player} player, {1 << GameObject} gameobject, {1 << Corpse} corpse";
    }

    private const int ObjectEntryGuid = 31, TypeMask = 32, NewObjectEntryGuid = 51, NewTypeMask = 52;
    private static readonly TypeNumbers Old = new(3, 4, 5, 7), New = new(5, 6, 8, 10);

    /// <param name="conditions">of the SQL</param>
    public static IEnumerable<string> ProblemsOf(IEnumerable<IConditionLine> conditions) =>
        from condition in conditions
        let allowed = AllowedOf(condition)
        where allowed != null
        group condition by (Type: condition.ConditionType, Value: condition.ConditionValue1, Allowed: allowed) into same
        select $"The condition type {same.Key.Type} has the value {same.Key.Value}, which the core does not accept there: it skips the condition. Values: {same.Key.Allowed}. " +
               $"Conditions with it: {string.Join(", ", same.Select(NameOf).Distinct())}";

    private static string NameOf(IConditionLine condition) => $"(source type {condition.SourceType}, group {condition.SourceGroup}, entry {condition.SourceEntry})";

    /// <summary>Conditions for one creature or object which the database doesn't have: the cores skip them, too.</summary>
    /// <param name="conditions">of the SQL</param>
    /// <param name="database">with the templates</param>
    public static async Task<IReadOnlyList<string>> ProblemsOfEntries(IEnumerable<IConditionLine> conditions, IDatabaseProvider database)
    {
        List<string> problems = [];
        foreach (var same in conditions.Where(c => c.ConditionValue2 > 0).GroupBy(c => (Type: KindOf(c), Entry: (uint)c.ConditionValue2)))
        {
            bool exists = same.Key.Type switch
            {
                ObjectKind.Creature => await database.GetCreatureTemplate(same.Key.Entry) != null,
                ObjectKind.GameObject => await database.GetGameObjectTemplate(same.Key.Entry) != null,
                _ => true
            };
            if (!exists)
                problems.Add($"There is no {same.Key.Type.ToString().ToLowerInvariant()} {same.Key.Entry}: the core skips the conditions which ask for it: {string.Join(", ", same.Select(NameOf).Distinct())}. Check the number of the type, too");
        }
        return problems;
    }

    private enum ObjectKind { Other, Creature, GameObject }

    private static ObjectKind KindOf(IConditionLine condition) => (condition.ConditionType, condition.ConditionValue1) switch
    {
        (ObjectEntryGuid, var type) => KindOf(Old, type),
        (NewObjectEntryGuid, var type) => KindOf(New, type),
        _ => ObjectKind.Other
    };

    private static ObjectKind KindOf(TypeNumbers numbers, long type) => type == numbers.Creature ? ObjectKind.Creature : type == numbers.GameObject ? ObjectKind.GameObject : ObjectKind.Other;

    /// <returns>null = nothing is wrong</returns>
    private static string? AllowedOf(IConditionLine condition) => condition.ConditionType switch
    {
        ObjectEntryGuid => OfType(Old, condition.ConditionValue1),
        NewObjectEntryGuid => OfType(New, condition.ConditionValue1),
        TypeMask => OfMask(Old, condition.ConditionValue1),
        NewTypeMask => OfMask(New, condition.ConditionValue1),
        _ => null
    };

    private static string? OfType(TypeNumbers numbers, long type) => numbers.Has(type) ? null : numbers.Types;

    private static string? OfMask(TypeNumbers numbers, long mask) => mask != 0 && (mask & ~numbers.Mask) == 0 ? null : numbers.Masks;
}
