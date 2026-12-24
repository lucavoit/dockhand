using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Dockhand.Core.Configuration;

namespace Dockhand.Editor;

/// <summary>The holiday themes under Deck: choosing one, how much it moves, and when it comes on by itself.</summary>
internal sealed partial class Inspector
{
    private static string DayName(DateOnly day) => day.ToString("d MMMM", CultureInfo.InvariantCulture);

    private void BuildHolidayCards()
    {
        _panel.Children.Add(new TextBlock { Text = "Holidays", FontSize = 15, FontWeight = FontWeight.SemiBold, FontFamily = Ui.DisplayFont, Margin = new Thickness(2, 8, 0, 0) });
        var cards = new UniformGrid { Columns = 2, ColumnSpacing = 10, RowSpacing = 10 };
        foreach (var (name, theme) in Themes.Holidays)
            cards.Children.Add(ThemeCard("Theme_" + name.Replace(" ", ""), name, theme, Themes.Same(name, _session.ThemeName), () => _session.UseTheme(name)));
        _panel.Children.Add(cards);
        var on = Holiday.All.Where(h => _session.Holidays.DatesOf(h).On).Select(h => h.Name).ToList();
        Section(null).Children.Add(new StackPanel { Margin = new Thickness(-8, -6), Children = { ScreenRow(DeckScreen.Dates, "Switch on by date", on.Count == 0 ? "Off" : string.Join(", ", on)) } });
    }

    private void BuildHoliday()
    {
        DeckHead(_session.ThemeName);
        var holiday = Holiday.Find(_session.Theme.Scene)!;

        var movement = Section(null);
        movement.Children.Add(Strong("Movement"));
        movement.Children.Add(Choice("Movement", [(HolidaySettings.Full, "Full"), (HolidaySettings.Calm, "Now and then"), (HolidaySettings.None, "None")], _session.Holidays.Movement, v =>
        {
            _session.SetHolidays(h => h.Movement = v);
            Dispatcher.UIThread.Post(Reload);
        }));
        movement.Children.Add(Note(_session.Holidays.Movement switch
        {
            HolidaySettings.Calm => "Something passes by every few seconds.",
            HolidaySettings.None => "A still picture.",
            _ => "Everything moves. If your deck can't keep up, it shows fewer pictures.",
        }));

        if (_session.Holidays.Movement != HolidaySettings.None)
        {
            var press = Section(null);
            press.Children.Add(Strong("Press a key"));
            press.Children.Add(Note(holiday.Name switch
            {
                Holiday.Halloween => "A ghost looks out.",
                Holiday.Christmas => "The snow falls off the key.",
                Holiday.NewYear => "A firework goes off.",
                _ => "A chick hatches.",
            }));
            var show = Step("ShowPress", "play", "Show me");
            show.HorizontalAlignment = HorizontalAlignment.Left;
            show.Click += (_, _) => _session.Poke();
            press.Children.Add(show);
        }

        AddDates(holiday, "Switch on by date");

        var font = Section(null);
        font.Children.Add(Strong("Font"));
        AddFonts(font, "Usual font", _session.Holidays.Font, chosen => _session.SetHolidays(h => h.Font = chosen));
        _panel.Children.Add(Note("Movement and font count for all holiday themes. The colors belong to the picture."));
    }

    private void BuildDates()
    {
        _panel.Children.Add(Note("Each theme comes and goes by itself, then your own returns. If two overlap, the nearer holiday shows."));
        foreach (var holiday in Holiday.All)
            AddDates(holiday, holiday.Name == Holiday.Easter ? "Easter Sunday" : $"{holiday.Name}, {DayName(holiday.In(2000))}");
    }

    /// <summary>A holiday's switch, and from how many days before until how many after its theme shows.</summary>
    private void AddDates(Holiday holiday, string title)
    {
        var id = holiday.Name.Replace(" ", "");
        var dates = _session.Holidays.DatesOf(holiday);
        var card = Section(null);
        var toggle = new ToggleSwitch { Name = "Dates_" + id, IsChecked = dates.On, OnContent = "", OffContent = "", Margin = new Thickness(0, -6) };
        Avalonia.Automation.AutomationProperties.SetName(toggle, title);
        Grid.SetColumn(toggle, 1);
        card.Children.Add(new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { Strong(title), toggle } });
        toggle.IsCheckedChanged += (_, _) =>
        {
            if (_building)
                return;
            _session.SetDates(holiday, new HolidayDates { On = toggle.IsChecked == true, Before = dates.Before, After = dates.After });
            Dispatcher.UIThread.Post(() =>
            {
                if (_session.ThemeScreen == DeckScreen.EditTheme && !Themes.Same(_session.Theme.Scene, holiday.Name))
                    _session.CloseScreen(); // it was only on by date, so another theme is back
                else
                    Reload();
            });
        };
        if (!dates.On)
            return;

        var range = Note("");
        range.Name = "Range_" + id;
        var reset = Ui.Link("Reset", "Reset_" + id, $"{holiday.Before} days before, {holiday.After} after");
        void Show()
        {
            var (from, until) = holiday.Next(dates, _session.Today);
            range.Text = $"On from {DayName(from)} until {DayName(until)}{(holiday.Name == Holiday.Easter ? $" {until.Year}" : "")}.";
            reset.IsVisible = (dates.Before, dates.After) != (holiday.Before, holiday.After);
        }
        NumericUpDown Days(string side, string label, int value, Action<int> set)
        {
            var box = new NumericUpDown { Name = $"{side}_{id}", Value = value, Minimum = 0, Maximum = HolidayDates.Most, Increment = 1, FormatString = "0", Width = 128 };
            Avalonia.Automation.AutomationProperties.SetName(box, label);
            box.ValueChanged += (_, e) =>
            {
                if (_building || e.NewValue is not { } now)
                    return;
                set((int)now);
                _session.SetDates(holiday, dates);
                Show();
            };
            Grid.SetColumn(box, 1);
            card.Children.Add(new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                Children = { new TextBlock { Text = label, FontSize = 13, Foreground = Ui.Dim, VerticalAlignment = VerticalAlignment.Center }, box },
            });
            return box;
        }
        dates = new HolidayDates { On = true, Before = dates.Before, After = dates.After };
        var before = Days("Before", "Days before", dates.Before, v => dates = new HolidayDates { On = true, Before = v, After = dates.After });
        var after = Days("After", "Days after", dates.After, v => dates = new HolidayDates { On = true, Before = dates.Before, After = v });
        reset.Click += (_, _) => (before.Value, after.Value) = (holiday.Before, holiday.After);
        Grid.SetColumn(reset, 1);
        range.VerticalAlignment = VerticalAlignment.Center;
        card.Children.Add(new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, -2, -8, -6), Children = { range, reset } });
        Show();
    }
}
