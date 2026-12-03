using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.EventAiEditor.Models;
using WDE.SqlQueryGenerator;

namespace WDE.EventAiEditor.Editor.UserControls
{
    public interface IEventAiExporter
    {
        IEventAiLine[] ToDatabaseCompatibleEventAi(EventAiScript script);
        Task<IQuery> GenerateSql(IEventAiSolutionItem item, EventAiScript script);
        /// <summary>The rows with the ids the save gives them (the database's numbering, not just entry * 100 + n):
        /// for whatever else writes the script, like the ACID file.</summary>
        Task<IEventAiLine[]> ToDatabaseLinesAsync(IEventAiSolutionItem item, EventAiScript script) =>
            Task.FromResult(ToDatabaseCompatibleEventAi(script));
    }
}