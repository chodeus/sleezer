namespace Sleezer.Tests;

internal static class RepoPaths
{
    /// <summary>The checkout the tests were built from: the folder above them holding Sleezer.sln.</summary>
    public static string Root()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Sleezer.sln")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new DirectoryNotFoundException("Sleezer.sln not found above " + AppContext.BaseDirectory);
    }
}
