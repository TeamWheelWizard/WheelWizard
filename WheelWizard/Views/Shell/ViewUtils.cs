using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using WheelWizard.RrRooms;
using WheelWizard.Settings.Types;
using WheelWizard.Views.Shell;
using WheelWizard.WheelWizardData;

namespace WheelWizard.Views.Shell;

public static class ViewUtils
{
    public const string WheelWizardFlathubUrl = "https://flathub.org/apps/io.github.TeamWheelWizard.WheelWizard";

    public enum SnackbarType
    {
        Success,
        Warning,
        Danger,
    }

    public static void OpenLink(string link)
    {
        Process.Start(new ProcessStartInfo { FileName = link, UseShellExecute = true });
        ShowSnackbar(t("snackbar_success.link_opened"));
    }

    public static void OpenRwfcPlayer(string? friendCode)
    {
        var digits = new string((friendCode ?? string.Empty).Where(char.IsAsciiDigit).ToArray());
        if (digits.Length != 12)
            return;

        OpenLink($"https://rwfc.net/player/{digits[..4]}-{digits[4..8]}-{digits[8..]}");
    }

    public static void ShowSnackbar(string message, SnackbarType type = SnackbarType.Success) => GetLayout().ShowSnackbar(message, type);

    public static Layout GetLayout() =>
        (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow as Layout
        ?? throw new InvalidOperationException("The main window is not available.");

    public static double GetUsableWindowScale(double requestedScale, Size unscaledSize, Window window, double unscaledChromeHeight = 0)
    {
        var maxScale = SettingValues.MaxWindowScale;
        var screen = window.Screens.ScreenFromWindow(window) ?? window.Screens.Primary;
        if (screen != null)
        {
            var screenScale = screen.Scaling <= 0 ? 1 : screen.Scaling;
            var availableWidth = screen.WorkingArea.Width / screenScale;
            var availableHeight = screen.WorkingArea.Height / screenScale;
            maxScale = Math.Min(
                maxScale,
                Math.Min(availableWidth / unscaledSize.Width, (availableHeight - unscaledChromeHeight) / unscaledSize.Height)
            );
        }

        maxScale = Math.Max(double.Epsilon, maxScale);
        return Math.Clamp(requestedScale, Math.Min(SettingValues.MinWindowScale, maxScale), maxScale);
    }

    public static T? FindParent<T>(object? child, int maxSearchDepth = 10)
    {
        StyledElement? currentParent = null;
        if (child is StyledElement childElement)
            currentParent = childElement.Parent;
        if (currentParent == null)
            return default;

        var currentDepth = 1;
        while (currentDepth < maxSearchDepth)
        {
            if (currentParent is T parentElement)
                return parentElement;
            if (currentParent?.Parent != null)
                currentParent = currentParent.Parent;
            currentDepth++;
        }

        return default;
    }

    public static void IfChecked(object? sender, Action action)
    {
        if (sender is ToggleButton { IsChecked: true })
        {
            action();
        }
    }

    #region Colors

    public static class Colors
    {
        public static Color Warning50 = GetColor("Warning50");
        public static Color Warning100 = GetColor("Warning100");
        public static Color Warning200 = GetColor("Warning200");
        public static Color Warning300 = GetColor("Warning300");
        public static Color Warning400 = GetColor("Warning400");
        public static Color Warning500 = GetColor("Warning500");
        public static Color Warning600 = GetColor("Warning600");
        public static Color Warning700 = GetColor("Warning700");
        public static Color Warning800 = GetColor("Warning800");
        public static Color Warning900 = GetColor("Warning900");
        public static Color Warning950 = GetColor("Warning950");

        public static Color Danger50 = GetColor("Danger50");
        public static Color Danger100 = GetColor("Danger100");
        public static Color Danger200 = GetColor("Danger200");
        public static Color Danger300 = GetColor("Danger300");
        public static Color Danger400 = GetColor("Danger400");
        public static Color Danger500 = GetColor("Danger500");
        public static Color Danger600 = GetColor("Danger600");
        public static Color Danger700 = GetColor("Danger700");
        public static Color Danger800 = GetColor("Danger800");
        public static Color Danger900 = GetColor("Danger900");
        public static Color Danger950 = GetColor("Danger950");

        public static Color Brand50 = GetColor("Brand50");
        public static Color Brand100 = GetColor("Brand100");
        public static Color Brand200 = GetColor("Brand200");
        public static Color Brand300 = GetColor("Brand300");
        public static Color Brand400 = GetColor("Brand400");
        public static Color Brand500 = GetColor("Brand500");
        public static Color Brand600 = GetColor("Brand600");
        public static Color Brand700 = GetColor("Brand700");
        public static Color Brand800 = GetColor("Brand800");
        public static Color Brand900 = GetColor("Brand900");
        public static Color Brand950 = GetColor("Brand950");

        public static Color Neutral50 = GetColor("Neutral50");
        public static Color Neutral100 = GetColor("Neutral100");
        public static Color Neutral200 = GetColor("Neutral200");
        public static Color Neutral300 = GetColor("Neutral300");
        public static Color Neutral400 = GetColor("Neutral400");
        public static Color Neutral500 = GetColor("Neutral500");
        public static Color Neutral600 = GetColor("Neutral600");
        public static Color Neutral700 = GetColor("Neutral700");
        public static Color Neutral800 = GetColor("Neutral800");
        public static Color Neutral900 = GetColor("Neutral900");
        public static Color Neutral950 = GetColor("Neutral950");

        public static Color Black = GetColor("Black");

        private static Color GetColor(string name) => (Color)Application.Current!.FindResource(name)!;
    }

    #endregion
}
