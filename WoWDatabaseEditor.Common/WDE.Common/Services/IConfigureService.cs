using WDE.Module.Attributes;

namespace WDE.Common.Services
{
    [UniqueProvider]
    public interface IConfigureService
    {
        void ShowSettings();
        T? ShowSettings<T>() where T : IConfigurable;
        void ShowSettings(IConfigurable configurable);
        /// <summary>opens the settings on the first page the predicate accepts (or on the default page when none does)</summary>
        void ShowSettings(System.Func<IConfigurable, bool> pageMatcher);
    }
}