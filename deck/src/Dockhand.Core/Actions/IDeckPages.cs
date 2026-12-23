using Dockhand.Core.Configuration;

namespace Dockhand.Core.Actions;

/// <summary>The deck's pages, without those of extra pads. The editor has its own, for previews.</summary>
public interface IDeckPages
{
    IReadOnlyList<string> Pages { get; }
    string CurrentPage { get; }

    /// <summary>A page by its name, or null if there is none.</summary>
    Page? FindPage(string name);

    void GoToPage(string page);
}
