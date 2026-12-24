using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Styling;

namespace Dockhand.Editor;

/// <summary>
/// The editor's look: Dockhand amber on deep slate. Colours come from the brand (docs/brand);
/// everything else is the Fluent theme with a few class-based styles on top.
/// </summary>
internal static class Ui
{
    // Brand
    public static readonly Color AmberColor = Color.Parse("#F59E0B");
    /// <summary>Immutable, so it belongs to no thread: whoever uses this class first may be off the UI thread.</summary>
    private static ImmutableSolidColorBrush Paint(string color) => new(Color.Parse(color));

    public static readonly IBrush Amber = new ImmutableSolidColorBrush(AmberColor);
    public static readonly IBrush AmberHover = Paint("#FBBF24");
    public static readonly IBrush AmberPressed = Paint("#D97706");
    public static readonly IBrush AmberSoft = Paint("#1FF59E0B");   // 12% amber, for selected/hover fills
    public static readonly IBrush OnAmber = Paint("#1C1206");

    // Surfaces, darkest first
    public static readonly IBrush Bg = Paint("#0A0D14");
    public static readonly IBrush Surface = Paint("#0F131C");
    public static readonly IBrush Card = Paint("#151A25");
    public static readonly IBrush Raised = Paint("#1B2130");
    public static readonly IBrush Line = Paint("#222A3A");
    public static readonly IBrush LineSoft = Paint("#181E2B");

    // Device
    public static readonly IBrush DeckBody = new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
        GradientStops = { new GradientStop(Color.Parse("#1C2230"), 0), new GradientStop(Color.Parse("#141925"), 1) },
    }.ToImmutable();
    public static readonly IBrush Bezel = Paint("#07090E");

    // Text
    public static readonly IBrush Text = Paint("#E7EAF0");
    public static readonly IBrush Dim = Paint("#97A1B3");
    public static readonly IBrush Faint = Paint("#8A94A8");

    // State
    public static readonly IBrush Ok = Paint("#34D399");
    public static readonly IBrush Warn = Paint("#F59E0B");
    public static readonly IBrush Error = Paint("#F87171");

    public static readonly FontFamily Font = new("Segoe UI Variable Text, Segoe UI, Inter, Noto Sans, DejaVu Sans");
    public static readonly FontFamily DisplayFont = new("Segoe UI Variable Display, Segoe UI, Inter Display, Inter, Noto Sans");

    public static void Apply(Application app)
    {
        var r = app.Resources;
        r["SystemAccentColor"] = AmberColor;
        r["SystemAccentColorLight1"] = Color.Parse("#FBBF24");
        r["SystemAccentColorLight2"] = Color.Parse("#FCD34D");
        r["SystemAccentColorLight3"] = Color.Parse("#FDE68A");
        r["SystemAccentColorDark1"] = Color.Parse("#D97706");
        r["SystemAccentColorDark2"] = Color.Parse("#B45309");
        r["SystemAccentColorDark3"] = Color.Parse("#92400E");
        r["ControlCornerRadius"] = new CornerRadius(8);
        r["OverlayCornerRadius"] = new CornerRadius(12);
        // Inputs: one step lighter than cards, amber focus line from the accent.
        r["TextControlBackground"] = Color.Parse("#0E121B");
        r["TextControlBackgroundPointerOver"] = Color.Parse("#111623");
        r["TextControlBackgroundFocused"] = Color.Parse("#0E121B");
        r["TextControlBorderBrush"] = Color.Parse("#263044");
        r["TextControlBorderBrushPointerOver"] = Color.Parse("#334059");
        r["ComboBoxBackground"] = Color.Parse("#0E121B");
        r["ComboBoxBackgroundPointerOver"] = Color.Parse("#111623");
        r["ComboBoxBorderBrush"] = Color.Parse("#263044");
        r["ComboBoxBorderBrushPointerOver"] = Color.Parse("#334059");
        r["ComboBoxDropDownBackground"] = Color.Parse("#151A25");
        r["ButtonBackground"] = Color.Parse("#1B2130");
        r["ButtonBackgroundPointerOver"] = Color.Parse("#232B3D");
        r["ButtonBackgroundPressed"] = Color.Parse("#151A25");
        r["ButtonBorderBrush"] = Colors.Transparent;
        r["ButtonBorderBrushPointerOver"] = Colors.Transparent;
        r["FlyoutPresenterBackground"] = Color.Parse("#151A25");
        r["FlyoutBorderThemeBrush"] = Color.Parse("#263044");
        // Right-click menus: the same slate as everything else.
        r["MenuFlyoutPresenterBackground"] = Color.Parse("#1B2130");
        r["MenuFlyoutPresenterBorderBrush"] = Color.Parse("#263044");
        r["MenuFlyoutItemBackgroundPointerOver"] = Color.Parse("#2A3346");
        r["MenuFlyoutItemBackgroundPressed"] = Color.Parse("#232B3D");
        r["ToolTipBackground"] = Color.Parse("#1B2130");
        r["ToolTipBorderBrush"] = Color.Parse("#263044");

        app.Styles.Add(new Style(x => x.OfType<Window>())
        {
            Setters = { new Setter(Avalonia.Controls.Primitives.TemplatedControl.FontFamilyProperty, Font), new Setter(Avalonia.Controls.Primitives.TemplatedControl.ForegroundProperty, Text) },
        });

        // Primary: amber fill, dark text.
        AddButton(app, "primary", Amber, AmberHover, AmberPressed, OnAmber);
        // Ghost: no fill until hovered.
        AddButton(app, "ghost", Brushes.Transparent, Raised, Card, Dim);
        // Tab: page pills in the header; "selected" makes it amber.
        AddButton(app, "tab", Brushes.Transparent, Raised, Card, Dim);
        AddButton(app, "tab.selected", AmberSoft, AmberSoft, AmberSoft, Amber);
        // Quiet: a filled button next to a primary one, or alone on a card.
        AddButton(app, "quiet", Raised, Brush.Parse("#232B3D"), Card, Text);
        // Card: a picture to choose, with a border that shows the choice.
        AddButton(app, "card", Card, Raised, Card, Text);
        app.Styles.Add(new Style(x => x.OfType<Button>().Class("card"))
        {
            Setters =
            {
                new Setter(Layoutable.HorizontalAlignmentProperty, HorizontalAlignment.Stretch),
                new Setter(ContentControl.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch),
                new Setter(Avalonia.Controls.Primitives.TemplatedControl.BorderThicknessProperty, new Thickness(1.5)),
                new Setter(Avalonia.Controls.Primitives.TemplatedControl.CornerRadiusProperty, new CornerRadius(12)),
            },
        });
        // Bare: only its content, such as a color.
        AddButton(app, "bare", Brushes.Transparent, Brushes.Transparent, Brushes.Transparent, Text);
    }

    private static void AddButton(Application app, string classes, IBrush bg, IBrush hover, IBrush pressed, IBrush fg)
    {
        Selector Base(Selector? x)
        {
            var s = x!.OfType<Button>();
            foreach (var c in classes.Split('.'))
                s = s.Class(c);
            return s;
        }
        Selector Part(Selector s) => s.Template().OfType<ContentPresenter>().Name("PART_ContentPresenter");

        app.Styles.Add(new Style(x => Base(x))
        {
            Setters = { new Setter(Avalonia.Controls.Button.BackgroundProperty, bg), new Setter(Avalonia.Controls.Button.ForegroundProperty, fg) },
        });
        app.Styles.Add(new Style(x => Part(Base(x).Class(":pointerover")))
        {
            Setters =
            {
                new Setter(ContentPresenter.BackgroundProperty, hover),
                new Setter(ContentPresenter.ForegroundProperty, classes == "ghost" || classes == "tab" ? Text : fg),
                new Setter(ContentPresenter.BorderBrushProperty, classes == "card" ? Brush.Parse("#3A465F") : Brushes.Transparent),
            },
        });
        app.Styles.Add(new Style(x => Part(Base(x).Class(":pressed")))
        {
            Setters = { new Setter(ContentPresenter.BackgroundProperty, pressed), new Setter(ContentPresenter.ForegroundProperty, fg) },
        });
        if (classes is "ghost" or "tab") // the theme would give a quiet button a gray box while it is off
            app.Styles.Add(new Style(x => Part(Base(x).Class(":disabled")))
            {
                Setters = { new Setter(ContentPresenter.BackgroundProperty, Brushes.Transparent), new Setter(ContentPresenter.BorderBrushProperty, Brushes.Transparent) },
            });
    }

    public static Button Button(string text, string kind = "ghost", string? tip = null)
    {
        var b = new Button { Content = text, Padding = new Thickness(12, 6), FontSize = 13, FontWeight = FontWeight.Medium };
        b.Classes.Add(kind);
        if (tip is not null)
            ToolTip.SetTip(b, tip);
        return b;
    }

    /// <summary>Small caps section label.</summary>
    public static TextBlock Label(string text) => new()
    {
        Text = text.ToUpperInvariant(), FontSize = 11, FontWeight = FontWeight.SemiBold, Foreground = Faint, LetterSpacing = 0.8,
    };

    /// <summary>A link-like button for a small step inside a form.</summary>
    public static Button Link(string text, string name, string? tip = null)
    {
        var b = Button(text, "ghost", tip);
        b.Name = name;
        b.Foreground = Amber;
        b.Padding = new Thickness(8, 5);
        b.HorizontalAlignment = HorizontalAlignment.Left;
        return b;
    }

    /// <summary>A rounded card that groups inspector fields.</summary>
    public static Border CardOf(Control content) => new()
    {
        Background = Card,
        BorderBrush = LineSoft,
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(14),
        Padding = new Thickness(16, 14, 16, 16),
        Child = content,
    };
}
