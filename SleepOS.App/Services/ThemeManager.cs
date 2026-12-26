using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Color = System.Windows.Media.Color;
using Application = System.Windows.Application;

namespace SleepOS.App.Services;

public static class ThemeManager
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwaSystemBackdropType = 38;
    private const int DwmwcpRound = 2;
    private const int DwmsbtNone = 1;
    private const int DwmsbtMainWindow = 2; // Mica
    private const int DwmsbtTransientWindow = 3; // Acrylic

    public static void Apply(Window? window, string colorMode, string accentTheme, bool glassBackdropEnabled)
    {
        var app = Application.Current;
        if (app is null)
        {
            return;
        }

        var isLight = string.Equals(colorMode, "Light", StringComparison.OrdinalIgnoreCase);
        var paletteUri = new Uri(isLight ? "Themes/Palette.Light.xaml" : "Themes/Palette.Dark.xaml", UriKind.Relative);

        var merged = app.Resources.MergedDictionaries;
        var existingPalette = merged.FirstOrDefault(dict =>
            dict.Source is not null &&
            (dict.Source.OriginalString.Contains("Palette.Dark.xaml", StringComparison.OrdinalIgnoreCase) ||
             dict.Source.OriginalString.Contains("Palette.Light.xaml", StringComparison.OrdinalIgnoreCase)));

        var newPalette = new ResourceDictionary { Source = paletteUri };
        if (existingPalette is not null)
        {
            var index = merged.IndexOf(existingPalette);
            merged[index] = newPalette;
        }
        else
        {
            merged.Insert(0, newPalette);
        }

        ApplyAccentOverrides(app.Resources, isLight, accentTheme, glassBackdropEnabled);

        if (window is not null)
        {
            ApplyDwmAttributes(window, !isLight, glassBackdropEnabled);
        }
    }

    private static void ApplyAccentOverrides(ResourceDictionary resources, bool isLight, string accentTheme, bool glassBackdropEnabled)
    {
        var normalized = accentTheme?.Trim() switch
        {
            "Blue" => "Blue",
            "Mint" => "Mint",
            _ => "Violet"
        };

        var palette = (isLight, normalized) switch
        {
            (true, "Blue") => (
                Primary: Color.FromRgb(0x1D, 0x4E, 0xD8),
                Soft: Color.FromRgb(0x25, 0x63, 0xEB),
                Text: Color.FromRgb(0x1E, 0x40, 0xAF),
                Muted: Color.FromRgb(0xE6, 0xEE, 0xFD),
                Border: Color.FromRgb(0x9E, 0xBE, 0xF7),
                HeroStart: Color.FromRgb(0xE5, 0xEE, 0xFD),
                HeroMid: Color.FromRgb(0xF1, 0xF5, 0xFE)),
            (true, "Mint") => (
                Primary: Color.FromRgb(0x04, 0x78, 0x57),
                Soft: Color.FromRgb(0x05, 0x96, 0x69),
                Text: Color.FromRgb(0x06, 0x5F, 0x46),
                Muted: Color.FromRgb(0xE2, 0xF6, 0xEE),
                Border: Color.FromRgb(0x8E, 0xD9, 0xBC),
                HeroStart: Color.FromRgb(0xE2, 0xF6, 0xEE),
                HeroMid: Color.FromRgb(0xF0, 0xFA, 0xF6)),
            (true, _) => (
                Primary: Color.FromRgb(0x8B, 0x1A, 0xD1),
                Soft: Color.FromRgb(0xA0, 0x20, 0xF0),
                Text: Color.FromRgb(0x75, 0x12, 0xB8),
                Muted: Color.FromRgb(0xF2, 0xE5, 0xFC),
                Border: Color.FromRgb(0xCC, 0xA1, 0xEA),
                HeroStart: Color.FromRgb(0xF1, 0xE7, 0xFB),
                HeroMid: Color.FromRgb(0xF6, 0xF2, 0xFC)),
            (false, "Blue") => (
                Primary: Color.FromRgb(0x25, 0x63, 0xEB),
                Soft: Color.FromRgb(0x60, 0xA5, 0xFA),
                Text: Color.FromRgb(0x8A, 0xBE, 0xFF),
                Muted: Color.FromRgb(0x14, 0x22, 0x3B),
                Border: Color.FromRgb(0x28, 0x52, 0x96),
                HeroStart: Color.FromRgb(0x10, 0x20, 0x3A),
                HeroMid: Color.FromRgb(0x11, 0x16, 0x24)),
            (false, "Mint") => (
                Primary: Color.FromRgb(0x05, 0x96, 0x69),
                Soft: Color.FromRgb(0x34, 0xD3, 0x99),
                Text: Color.FromRgb(0x6E, 0xE7, 0xB7),
                Muted: Color.FromRgb(0x10, 0x2A, 0x22),
                Border: Color.FromRgb(0x1E, 0x61, 0x4A),
                HeroStart: Color.FromRgb(0x0D, 0x29, 0x20),
                HeroMid: Color.FromRgb(0x10, 0x18, 0x1A)),
            _ => (
                Primary: Color.FromRgb(0xA0, 0x20, 0xF0),
                Soft: Color.FromRgb(0xC0, 0x6B, 0xFF),
                Text: Color.FromRgb(0xD4, 0x96, 0xFF),
                Muted: Color.FromRgb(0x23, 0x13, 0x32),
                Border: Color.FromRgb(0x61, 0x29, 0x91),
                HeroStart: Color.FromRgb(0x21, 0x10, 0x33),
                HeroMid: Color.FromRgb(0x15, 0x12, 0x20))
        };

        resources["AccentPrimaryColor"] = palette.Primary;
        resources["AccentSoftColor"] = palette.Soft;
        resources["AccentTextColor"] = palette.Text;
        resources["OnAccentColor"] = Color.FromRgb(0xFF, 0xFF, 0xFF);
        resources["AccentMutedColor"] = palette.Muted;
        resources["AccentBorderColor"] = palette.Border;
        resources["HeroStartColor"] = palette.HeroStart;
        resources["HeroMiddleColor"] = palette.HeroMid;
        resources["AccentPrimaryBrush"] = CreateFrozenBrush(palette.Primary);
        resources["AccentSoftBrush"] = CreateFrozenBrush(palette.Soft);
        resources["AccentTextBrush"] = CreateFrozenBrush(palette.Text);
        resources["OnAccentBrush"] = CreateFrozenBrush(Color.FromRgb(0xFF, 0xFF, 0xFF));
        resources["AccentMutedBrush"] = CreateFrozenBrush(palette.Muted);
        resources["AccentBorderBrush"] = CreateFrozenBrush(palette.Border);

        var glassCardColor = isLight
            ? Color.FromArgb(glassBackdropEnabled ? (byte)0xEB : (byte)0xFF, 0xFF, 0xFF, 0xFF)
            : Color.FromArgb(glassBackdropEnabled ? (byte)0xD8 : (byte)0xFF, 0x12, 0x12, 0x1B);
        resources["SurfaceGlassColor"] = glassCardColor;
        resources["SurfaceGlassBrush"] = CreateFrozenBrush(glassCardColor);
    }

    public static void ApplyDwmAttributes(Window window, bool darkMode, bool glassBackdropEnabled)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero)
        {
            return;
        }

        try
        {
            var useDark = darkMode ? 1 : 0;
            DwmSetWindowAttribute(handle, DwmwaUseImmersiveDarkMode, ref useDark, sizeof(int));

            var build = Environment.OSVersion.Version.Build;
            if (build >= 22000)
            {
                var corner = DwmwcpRound;
                DwmSetWindowAttribute(handle, DwmwaWindowCornerPreference, ref corner, sizeof(int));
            }

            if (build >= 22621)
            {
                var backdrop = glassBackdropEnabled ? DwmsbtMainWindow : DwmsbtNone;
                DwmSetWindowAttribute(handle, DwmwaSystemBackdropType, ref backdrop, sizeof(int));
            }
            else if (glassBackdropEnabled && build >= 19041)
            {
                // Fallback gently via opaque-compatible layered SurfaceGlassBrush on Windows 10.
                _ = DwmsbtTransientWindow;
            }
        }
        catch (DllNotFoundException)
        {
            // Non-DWM environments remain functional with solid dark anthracite surfaces.
        }
        catch (EntryPointNotFoundException)
        {
            // Older Windows builds ignore unsupported DWM attributes gracefully.
        }
    }

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
