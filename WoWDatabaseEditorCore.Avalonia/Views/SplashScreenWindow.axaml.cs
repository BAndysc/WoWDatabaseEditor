using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using AvaloniaStyles;
using Classic.Avalonia.Theme;
using WDE.Common.Types;

namespace WoWDatabaseEditorCore.Avalonia.Views;

public partial class SplashScreenWindow : Window
{
    public SplashScreenWindow()
    {
        InitializeComponent();
        DataContext = this;
        if (SystemTheme.EffectiveTheme == SystemThemeOptions.Windows9x)
        {
            PART_Classic.IsVisible = true;
            PART_Modern.IsVisible = false;
            this.Width = 400;
            this.Height = 247;
            Win32Properties.SetWindowCornerPreference(this, Win32Properties.WindowCornerPreference.DoNotRound);
            this.WindowDecorations = WindowDecorations.None;
        }
        else
        {
            PART_Classic.IsVisible = false;
            PART_Modern.IsVisible = true;
            this.Width = 512;
            this.Height = 512;
            this.WindowDecorations = WindowDecorations.BorderOnly;
        }
    }
}
