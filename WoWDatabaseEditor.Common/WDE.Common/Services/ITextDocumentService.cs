using System.Threading.Tasks;
using WDE.Common.Managers;
using WDE.Module.Attributes;

namespace WDE.Common.Services
{
    [UniqueProvider]
    public interface ITextDocumentService
    {
        IDocument CreateDocument(string title, string text, string extension, bool inspectQuery = false);
        /// <returns>false = it failed, the user was told why</returns>
        Task<bool> ExecuteSqlSaveSession(string sql, bool inspectQuery);
        Task ExecuteSql(string sql);
    }
}