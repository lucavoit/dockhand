using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Layout;
using Avalonia.Media;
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
    public static readonly IBrush Amber = new SolidColorBrush(AmberColor);
    public static readonly IBrush AmberHover = Brush.Parse("#FBBF24");
    public static readonly IBrush AmberPressed = Brush.Parse("#D97706");
    public static readonly IBrush AmberSoft = Brush.Parse("#1FF59E0B");   // 12% amber, for selected/hover fills
    public static readonly IBrush OnAmber = Brush.Parse("#1C1206");

    // Surfaces, darkest first
    public static readonly IBrush Bg = Brush.Parse("#0A0D14");
    public static readonly IBrush Surface = Brush.Parse("#0F131C");
    public static readonly IBrush Card = Brush.Parse("#151A25");
    public static readonly IBrush Raised = Brush.Parse("#1B2130");
    public static readonly IBrush Line = Brush.Parse("#222A3A");
    public static readonly IBrush LineSoft = Brush.Parse("#181E2B");

    // Device
    public static readonly IBrush DeckBody = new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
        GradientStops = { new GradientStop(Color.Parse("#1C2230"), 0), new GradientStop(Color.Parse("#141925"), 1) },
    };
    public static readonly IBrush Bezel = Brush.Parse("#07090E");

    // Text
    public static readonly IBrush Text = Brush.Parse("#E7EAF0");
    public static readonly IBrush Dim = Brush.Parse("#97A1B3");
    public static readonly IBrush Faint = Brush.Parse("#8A94A8");

    // State
    public static readonly IBrush Ok = Brush.Parse("#34D399");
    public static readonly IBrush Warn = Brush.Parse("#F59E0B");
    public static readonly IBrush Error = Brush.Parse("#F87171");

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
                new Setter(ContentPresenter.BorderBrushProperty, Brushes.Transparent),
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

    /// <summary>One of the two halves of a key in the inspector: a picture, what it is for, and a name.</summary>
    public static Button Half(string name, string label, string text, Control picture, bool active, string tip)
    {
        var b = Button("", "ghost", tip);
        b.Name = name;
        b.HorizontalAlignment = HorizontalAlignment.Stretch;
        b.HorizontalContentAlignment = HorizontalAlignment.Center;
        b.Padding = new Thickness(8, 12);
        b.BorderThickness = new Thickness(1.5);
        b.CornerRadius = new CornerRadius(12);
        b.Background = active ? AmberSoft : Surface;
        b.BorderBrush = active ? Amber : Line;
        b.Classes.Set("active", active);
        b.Content = new StackPanel
        {
            Spacing = 7,
            Children =
            {
                new TextBlock { Text = label, FontSize = 12, Foreground = Dim, HorizontalAlignment = HorizontalAlignment.Center },
                picture,
                new TextBlock { Text = text, FontSize = 13, FontWeight = FontWeight.SemiBold, Foreground = Text, MaxWidth = 140, TextTrimming = TextTrimming.CharacterEllipsis, HorizontalAlignment = HorizontalAlignment.Center },
            },
        };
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
