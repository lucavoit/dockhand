using System.Text.Json.Serialization;

namespace Dockhand.Core.Configuration;

/// <summary>For the holiday themes: how much they move, and when they come on by themselves.</summary>
public sealed class HolidaySettings
{
    public const string Full = "full", Calm = "calm", None = "none";

    /// <summary>"full", "calm" (only when something passes by) or "none".</summary>
    public string Movement { get; set; } = Full;

    /// <summary>null = the usual font.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Font { get; set; }

    /// <summary>By the name of the holiday. One that is missing doesn't come on by itself.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, HolidayDates>? Dates { get; set; }

    /// <summary>The day of a holiday whose theme the user replaced by another while it was on. It stays away until next year.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateOnly? Skip { get; set; }

    public HolidayDates DatesOf(Holiday holiday) =>
        Dates?.FirstOrDefault(d => Themes.Same(d.Key, holiday.Name)).Value ?? new HolidayDates { Before = holiday.Before, After = holiday.After };
}

/// <summary>From how many days before a holiday until how many after it the theme shows.</summary>
public sealed class HolidayDates
{
    public const int Most = 60;

    public bool On { get; set; }
    public int Before { get; set; }
    public int After { get; set; }

    public (DateOnly From, DateOnly Until) Around(DateOnly day) => (day.AddDays(-Math.Clamp(Before, 0, Most)), day.AddDays(Math.Clamp(After, 0, Most)));
}

/// <summary>A holiday with a theme of the same name.</summary>
public sealed record Holiday(string Name, int Before, int After, Func<int, DateOnly> In)
{
    public const string Halloween = "Halloween", Christmas = "Christmas", NewYear = "New Year", Easter = "Easter";

    public static readonly IReadOnlyList<Holiday> All =
    [
        new(Halloween, 14, 1, y => new DateOnly(y, 10, 31)),
        new(Christmas, 24, 4, y => new DateOnly(y, 12, 25)),
        new(NewYear, 2, 1, y => new DateOnly(y, 1, 1)),
        new(Easter, 14, 1, EasterSunday),
    ];

    public static Holiday? Find(string? name) => All.FirstOrDefault(h => Themes.Same(h.Name, name));

    /// <summary>The holiday whose theme shows on a day, and its date. Where two overlap it is the nearer one, and of two equally near the one to come.</summary>
    public static (Holiday Holiday, DateOnly Day)? On(HolidaySettings? settings, DateOnly today)
    {
        if (settings?.Dates is null)
            return null;
        return All.SelectMany(h => Enumerable.Range(today.Year - 1, 3).Select(y => (Holiday: h, Day: h.In(y))))
            .Where(o => settings.DatesOf(o.Holiday) is { On: true } dates && dates.Around(o.Day) is var (from, until) && from <= today && today <= until && o.Day != settings.Skip)
            .OrderBy(o => Math.Abs(o.Day.DayNumber - today.DayNumber)).ThenByDescending(o => o.Day)
            .Select(o => ((Holiday, DateOnly)?)o).FirstOrDefault();
    }

    /// <summary>The range that is on now, or else the next one.</summary>
    public (DateOnly From, DateOnly Until) Next(HolidayDates dates, DateOnly today) =>
        Enumerable.Range(today.Year - 1, 4).Select(y => dates.Around(In(y))).First(r => r.Until >= today);

    /// <summary>The first Sunday after the first full moon of spring, by the usual (Gregorian) rule.</summary>
    internal static DateOnly EasterSunday(int year)
    {
        var (a, b, c) = (year % 19, year / 100, year % 100);
        var h = (19 * a + b - b / 4 - (b - (b + 8) / 25 + 1) / 3 + 15) % 30;
        var l = (32 + 2 * (b % 4) + 2 * (c / 4) - h - c % 4) % 7;
        var m = (a + 11 * h + 22 * l) / 451;
        var n = h + l - 7 * m + 114;
        return new DateOnly(year, n / 31, n % 31 + 1);
    }
}
