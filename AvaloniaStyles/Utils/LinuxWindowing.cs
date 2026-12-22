using System;
using Avalonia.Controls;

namespace AvaloniaStyles.Utils;

public static class LinuxWindowing
{
    /// <summary>Whether the window runs on Avalonia's Wayland backend. It exposes no window handle, unlike X11.</summary>
    public static bool IsWayland(Window window) => OperatingSystem.IsLinux() && window.TryGetPlatformHandle() == null;
}
