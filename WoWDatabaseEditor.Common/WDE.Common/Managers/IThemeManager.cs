using System.Collections.Generic;

namespace WDE.Common.Managers
{
    public interface IThemeManager
    {
        Theme CurrentTheme { get; }
        IEnumerable<Theme> Themes { get; }
        void SetTheme(Theme theme);
        void UpdateCustomScaling(double? value);
    }

    public struct Theme
    {
        public string Name { get; }

        public Theme(string name)
        {
            Name = name;
        }

        // what the settings show ("Windows9x" read like an identifier); Name stays the stored/compared key
        public override string ToString()
        {
            return Name switch
            {
                "Auto" => "Auto (follows the system)",
                "DarkWindows10" => "Windows 10 dark",
                "LightWindows10" => "Windows 10 light",
                "DarkWindows11" => "Windows 11 dark",
                "LightWindows11" => "Windows 11 light",
                "Windows9x" => "Windows 9x",
                _ => Name
            };
        }
    }
}