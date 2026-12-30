using System;
using System.IO;

namespace Zhaoyue;

// Only the local native-dist layout can opt into its sibling profile.
// Extracted builds, tests and Studio never inherit the developer's profile.
internal static class PetPaths
{
    static readonly string Home = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
    internal static readonly string Private = Profile();
    internal static readonly string Cat = Path.Combine(Home, "Assets", "CrescentCat");
    internal static readonly string CatSprite = Path.Combine(Cat,"sprite","pet.sprite.json");
    internal static readonly bool CatInstalled = File.Exists(Path.Combine(Cat,"desk","skin.json")) &&
        File.Exists(Path.Combine(Cat,"gamepad","skin.json")) && Directory.Exists(Path.Combine(Cat,"vpet","Default"));
    internal static readonly string Q01 = Folder("Q01");
    internal static readonly string Desk = Folder("DeskArt");

    static string Profile()
    {
        string sibling = Path.GetFullPath(Path.Combine(Home,"..","private"));
        if (Path.GetFileName(Home).Equals("native-dist", StringComparison.OrdinalIgnoreCase) &&
            File.Exists(Path.Combine(sibling,"zhaoyue.profile")) &&
            !Environment.GetCommandLineArgs().Contains("--studio") &&
            !Environment.GetCommandLineArgs().Contains("--lite-preview")) return sibling;
        return Path.Combine(Home,"private");
    }

    internal static string Folder(string name)
    {
        string current = Path.Combine(Private,name);
        string previous = Path.Combine(Home,name);
        return !Directory.Exists(current) && Directory.Exists(previous) ? previous : current;
    }
}
