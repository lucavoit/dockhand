namespace Dockhand.Core.Configuration;

/// <summary>
/// The first start: puts the example profile in place and leaves a mark, so that the editor shows
/// the getting-started wizard once. Someone who has a profile already never gets the mark.
/// </summary>
public static class FirstRun
{
    /// <summary>Returns true if there was no profile yet and the example was copied.</summary>
    public static bool Seed(DeckPaths paths, string example)
    {
        Directory.CreateDirectory(paths.ConfigDirectory);
        if (File.Exists(paths.ProfilePath) || !File.Exists(example))
            return false;
        File.Copy(example, paths.ProfilePath);
        Directory.CreateDirectory(paths.DataDirectory);
        File.WriteAllText(paths.FirstRunPath, "");
        return true;
    }

    public static bool IsPending(DeckPaths paths) => File.Exists(paths.FirstRunPath);

    public static void Done(DeckPaths paths)
    {
        try
        {
            File.Delete(paths.FirstRunPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Then the wizard shows once more.
        }
    }
}
