using System;
using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Platform;
using AvaloniaStyles;
using WDE.WhatsNew.ViewModels;

namespace WDE.WhatsNew.Views;

public partial class WhatsNewView : UserControl
{
    private NativeWebView? webView;

    public WhatsNewView()
    {
        InitializeComponent();
    }

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (webView == null && DataContext is WhatsNewViewModel vm)
            CreateWebView(vm);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (webView == null && DataContext is WhatsNewViewModel vm && VisualRoot != null)
            CreateWebView(vm);
    }

    private static WebViewAdapterType? SystemAdapter()
    {
        if (OperatingSystem.IsWindows())
            return WebViewAdapterType.WebView2;
        if (OperatingSystem.IsMacOS())
            return WebViewAdapterType.WkWebView;
        if (OperatingSystem.IsLinux())
            return WebViewAdapterType.WebKitGtk;
        return null;
    }

    private void ShowFallback(string reason)
    {
        this.FindControl<StackPanel>("Fallback")!.IsVisible = true;
        this.FindControl<TextBlock>("FallbackReason")!.Text = reason;
    }

    private void CreateWebView(WhatsNewViewModel vm)
    {
        var adapter = SystemAdapter();
        if (adapter == null)
        {
            ShowFallback("The page can't be shown inside the editor on this system.");
            return;
        }

        try
        {
            var info = WebViewAdapterInfo.GetAdapterInfo(adapter.Value);
            if (!info.IsSupported || !info.IsInstalled)
            {
                var reason = OperatingSystem.IsLinux()
                    ? "Showing the page inside the editor needs WebKitGTK (libwebkit2gtk-4.1), which is not installed."
                    : OperatingSystem.IsWindows()
                        ? "Showing the page inside the editor needs the Microsoft Edge WebView2 runtime, which is not installed."
                        : "The page can't be shown inside the editor on this system.";
                if (!string.IsNullOrEmpty(info.UnavailableReason))
                    Console.WriteLine("What's new: web view unavailable: " + info.UnavailableReason);
                ShowFallback(reason);
                return;
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine("What's new: couldn't check the web view: " + ex);
        }

        bool isDark = SystemTheme.EffectiveThemeIsDark;
        webView = new NativeWebView
        {
            // no white flash while the page loads in a dark theme
            Background = new SolidColorBrush(isDark ? Color.FromRgb(0x16, 0x18, 0x1d) : Color.FromRgb(0xf6, 0xf7, 0xf9)),
        };
        webView.EnvironmentRequested += (_, args) =>
        {
            // WebView2 keeps its profile next to the exe by default - not writable in Program Files
            if (args is WindowsWebView2EnvironmentRequestedEventArgs webView2)
                webView2.UserDataFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WoWDatabaseEditor", "WebView2");
        };
        webView.NavigationStarted += (_, args) =>
        {
            // the page itself (and its anchors) stays in the tab, everything else opens in the system browser
            if (args.Request is { } uri && !uri.IsFile && uri.Scheme != "about")
            {
                args.Cancel = true;
                vm.OpenExternal(uri);
            }
        };
        webView.NewWindowRequested += (_, args) =>
        {
            args.Handled = true;
            if (args.Request is { } uri)
                vm.OpenExternal(uri);
        };
        webView.NavigationCompleted += (_, args) =>
        {
            if (!args.IsSuccess)
                Console.WriteLine("What's new: the page didn't load: " + args.Request);
        };
        webView.Source = vm.PageUri(isDark);
        this.FindControl<Panel>("Host")!.Children.Add(webView);
    }
}
