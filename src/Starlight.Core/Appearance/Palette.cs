using System.Globalization;
using Starlight.Settings;

namespace Starlight.Appearance;

/// <summary>
/// The colours of one scheme, as #rrggbb. Background, surface and panel make up most of the screen; the accent is
/// for the orb, lines and selection only; Done, Running and Failed are status colours with a hue apart from the accent.
/// </summary>
public sealed record Palette(
    string Background, string Surface, string Panel, string Accent,
    string Title, string Text, string Label, string Done, string Running, string Failed)
{
    /// <summary>How opaque a card is over the background, used for the contrast check and by the window.</summary>
    public const double SurfaceOpacity = 0.85;

    public static Palette For(ColourScheme scheme) => scheme switch
    {
        ColourScheme.Crimson => new("#0f0607", "#200d10", "#140809", "#ff5d62", "#fff0f0", "#f3caca", "#b98a8c", "#5fe0a4", "#ffd166", "#ffa25c"),
        ColourScheme.Graphite => new("#0c0d0f", "#191b20", "#111215", "#e4e7ec", "#ffffff", "#cdd2da", "#8f96a3", "#5fe0a4", "#ffd166", "#ff7b7b"),
        ColourScheme.Synthwave => new("#0d0612", "#1d0f26", "#12081a", "#ff6ad5", "#fff0fb", "#f2cde8", "#b08aa8", "#5fe0c0", "#ffd166", "#ff8a7a"),
        _ => new("#03100d", "#08231b", "#041510", "#3ee8b0", "#e6fff7", "#bdeedd", "#7fb3a2", "#8fc7ff", "#ffcf5c", "#ff8080"),
    };

    /// <summary>A card's colour as seen on screen: the surface laid over the background.</summary>
    public string CardOnScreen => Blend(Surface, Background, SurfaceOpacity);

    /// <summary>WCAG 2 contrast ratio of two #rrggbb colours, from 1 to 21.</summary>
    public static double Contrast(string a, string b)
    {
        var (la, lb) = (Luminance(a), Luminance(b));
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    internal static string Blend(string top, string bottom, double alpha)
    {
        var (t, b) = (Rgb(top), Rgb(bottom));
        int Mix(int i) => (int)Math.Round(t[i] * alpha + b[i] * (1 - alpha));
        return string.Create(CultureInfo.InvariantCulture, $"#{Mix(0):x2}{Mix(1):x2}{Mix(2):x2}");
    }

    private static int[] Rgb(string hex) =>
        [int.Parse(hex.AsSpan(1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture),
         int.Parse(hex.AsSpan(3, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture),
         int.Parse(hex.AsSpan(5, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture)];

    private static double Luminance(string hex)
    {
        static double Channel(int v)
        {
            var c = v / 255.0;
            return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }
        var c = Rgb(hex);
        return 0.2126 * Channel(c[0]) + 0.7152 * Channel(c[1]) + 0.0722 * Channel(c[2]);
    }
}
