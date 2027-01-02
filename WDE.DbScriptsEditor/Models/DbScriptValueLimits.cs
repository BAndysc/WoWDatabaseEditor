using System.Collections.Generic;
using System.Linq;

namespace WDE.DbScriptsEditor.Models
{
    /// <summary>Values which the server accepts when it loads a row. It skips the row when one is outside.</summary>
    public static class DbScriptValueLimits
    {
        private const uint RemoveAura = 14, Movement = 20, StandState = 28, SetEquipment = 42, InterruptSpell = 47, SetSheathe = 54, SetStringId = 55, RecallAccessories = 56, SetAnimTier = 57;

        /// <param name="Command">whose rows are limited</param>
        /// <param name="Column">with the value</param>
        /// <param name="Min">which is accepted</param>
        /// <param name="Max">which is accepted</param>
        /// <param name="Also">accepted ones above the max</param>
        private readonly record struct Limit(uint Command, DbScriptDestination Column, long Min, long Max, params long[] Also)
        {
            public bool Accepts(long value) => value >= Min && value <= Max || Also.Contains(value);

            public override string ToString() => (Max == long.MaxValue ? $"{Min} or more" : $"{Min} - {Max}") + string.Concat(Also.Select(a => $", {a}"));
        }

        private const long EffectMotion = 15, FallMotion = 18;

        private static readonly ILookup<uint, Limit> Limits = new Limit[]
        {
            new(RemoveAura, DbScriptDestination.DataLong2, 0, 2),
            new(Movement, DbScriptDestination.DataLong, 0, 4, EffectMotion, FallMotion),
            new(Movement, DbScriptDestination.DataInt, 0, 3),
            new(StandState, DbScriptDestination.DataLong, 0, 9),
            new(SetEquipment, DbScriptDestination.DataInt, 0, long.MaxValue),
            new(SetEquipment, DbScriptDestination.DataInt2, 0, long.MaxValue),
            new(SetEquipment, DbScriptDestination.DataInt3, 0, long.MaxValue),
            new(InterruptSpell, DbScriptDestination.DataLong, 0, 3),
            new(SetSheathe, DbScriptDestination.DataLong, 0, 2),
            new(SetStringId, DbScriptDestination.DataLong2, 0, 1),
            new(RecallAccessories, DbScriptDestination.DataLong, 0, 3),
            new(SetAnimTier, DbScriptDestination.DataLong, 0, 4)
        }.ToLookup(l => l.Command);

        public static IEnumerable<string> ProblemsOf(EditableDbScriptStep step)
        {
            foreach (var limit in Limits[step.CommandId])
                if (step.GetLongColumn(limit.Column) is var column && !limit.Accepts(column.Value))
                    yield return $"{column.Name} can't be {column.Value} (accepted: {limit}); the server skips this row at load.";
        }
    }
}
