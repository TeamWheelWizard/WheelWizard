using System.Runtime.InteropServices;
using Avalonia.Controls;

namespace WheelWizard.Views.Shell;

/// <summary>Hides an open window on Windows while it keeps drawing, so it appears with its content already in place.</summary>
internal static class WindowCloak
{
    private const int DwmCloakAttribute = 13;

    public static void Set(Window window, bool cloaked)
    {
        if (window.TryGetPlatformHandle() is not { HandleDescriptor: "HWND" } platform)
            return;

        var value = cloaked ? 1 : 0;
        _ = DwmSetWindowAttribute(platform.Handle, DwmCloakAttribute, ref value, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);
}
