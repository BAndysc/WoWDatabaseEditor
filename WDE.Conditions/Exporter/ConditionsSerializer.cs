using System.Text.RegularExpressions;
using SmartFormat;
using WDE.Common.Database;
using WDE.Common.Utils;

namespace WDE.Conditions.Exporter
{
    public static class ConditionsSerializer
    {
        // conditions.Comment is varchar(255) on TrinityCore and AzerothCore; the generated sentence (long names, a
        // long target label) can be longer and a too long value fails the whole INSERT with it the save
        private const int MaxCommentLength = 255;

        private static string? FitComment(string? comment) =>
            comment == null || comment.Length <= MaxCommentLength ? comment : comment[..(MaxCommentLength - 1)].TrimEnd() + "\u2026";

        public static object ToSqlObject(this IConditionLine line, bool escapeComment = false)
        {
            return new
            {
                SourceTypeOrReferenceId = line.SourceType,
                SourceGroup = line.SourceGroup,
                SourceEntry = line.SourceEntry,
                SourceId = line.SourceId,
                ElseGroup = line.ElseGroup,
                ConditionTypeOrReference = line.ConditionType,
                ConditionTarget = line.ConditionTarget,
                ConditionValue1 = line.ConditionValue1,
                ConditionValue2 = line.ConditionValue2,
                ConditionValue3 = line.ConditionValue3,
                NegativeCondition = line.NegativeCondition,
                Comment = escapeComment ? FitComment(line.Comment)?.ToSqlEscapeString() : FitComment(line.Comment),
            };
        }
        
        public static object ToSqlObjectMaster(this IConditionLine line, bool escapeComment = false)
        {
            return new
            {
                SourceTypeOrReferenceId = line.SourceType,
                SourceGroup = line.SourceGroup,
                SourceEntry = line.SourceEntry,
                SourceId = line.SourceId,
                ElseGroup = line.ElseGroup,
                ConditionTypeOrReference = line.ConditionType,
                ConditionTarget = line.ConditionTarget,
                ConditionValue1 = line.ConditionValue1,
                ConditionValue2 = line.ConditionValue2,
                ConditionValue3 = line.ConditionValue3,
                ConditionStringValue1 = line.ConditionStringValue1,
                NegativeCondition = line.NegativeCondition,
                Comment = escapeComment ? FitComment(line.Comment)?.ToSqlEscapeString() : FitComment(line.Comment),
            };
        }
    }
    
}