using System.Windows;
using System.Windows.Media;
using Starlight.Appearance;
using Starlight.Settings;
using Wpf.Ui.Appearance;

namespace Starlight.App;

/// <summary>
/// Puts the colour scheme's brushes into the application's resources. Windows use them by key through
/// <see cref="FrameworkElement.SetResourceReference"/>, so a new scheme shows at once in every open window.
/// </summary>
internal static class Theme
{
    public const string Background = "Sl.Background";
    public const string Surface = "Sl.Surface";
    public const string Panel = "Sl.Panel";
    public const string Accent = "Sl.Accent";
    public const string AccentLine = "Sl.AccentLine";
    public const string AccentSoft = "Sl.AccentSoft";
    public const string Grid = "Sl.Grid";
    public const string Title = "Sl.Title";
    public const string Text = "Sl.Text";
    public const string Label = "Sl.Label";
    public const string Done = "Sl.Done";
    public const string Running = "Sl.Running";
    public const string Failed = "Sl.Failed";

    public static ColourScheme Current { get; private set; } = ColourScheme.Aurora;

    public static Palette Colours => Palette.For(Current);

    /// <summary>Raised after a new scheme is applied, for parts drawn from colours rather than brushes (the orb).</summary>
    public static event Action? Changed;

    public static void Apply(ColourScheme scheme)
    {
        Current = scheme;
        var p = Palette.For(scheme);
        var r = Application.Current.Resources;
        r[Background] = Brush(p.Background);
        r[Surface] = Brush(p.Surface, Palette.SurfaceOpacity);
        r[Panel] = Brush(p.Panel, 0.92);
        r[Accent] = Brush(p.Accent);
        r[AccentLine] = Brush(p.Accent, 0.45);
        r[AccentSoft] = Brush(p.Accent, 0.16);
        r[Grid] = Brush(p.Accent, 0.14);
        r[Title] = Brush(p.Title);
        r[Text] = Brush(p.Text);
        r[Label] = Brush(p.Label);
        r[Done] = Brush(p.Done);
        r[Running] = Brush(p.Running);
        r[Failed] = Brush(p.Failed);
        // The Fluent controls (buttons, toggles, text boxes) take the scheme's accent too.
        ApplicationAccentColorManager.Apply(ColorOf(p.Accent), ApplicationTheme.Dark);
        Changed?.Invoke();
    }

    public static Color ColorOf(string hex, double opacity = 1)
    {
        var c = (Color)ColorConverter.ConvertFromString(hex);
        c.A = (byte)Math.Round(255 * opacity);
        return c;
    }

    private static SolidColorBrush Brush(string hex, double opacity = 1)
    {
        var b = new SolidColorBrush(ColorOf(hex, opacity));
        b.Freeze();
        return b;
    }

    /// <summary>Sets a brush property from the scheme, so it follows a change of scheme.</summary>
    public static T Use<T>(this T element, DependencyProperty property, string key)
        where T : FrameworkElement
    {
        element.SetResourceReference(property, key);
        return element;
    }

    /// <summary>The dotted grid the canvas sits on.</summary>
    public static DrawingBrush DotGrid(Color dot)
    {
        var drawing = new GeometryDrawing(new SolidColorBrush(dot), null, new EllipseGeometry(new Point(1, 1), 1, 1));
        var b = new DrawingBrush(new DrawingGroup { Children = { new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, 28, 28))), drawing } })
        {
            TileMode = TileMode.Tile,
            Viewport = new Rect(0, 0, 28, 28),
            ViewportUnits = BrushMappingMode.Absolute,
            Stretch = Stretch.None,
        };
        b.Freeze();
        return b;
    }
}
