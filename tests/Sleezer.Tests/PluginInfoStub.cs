namespace NzbDrone.Plugin.Sleezer;

// The plugin's PluginInfo is generated at build (src/Sleezer/PluginInfo.targets); these are the members the compiled sources read.
public static class PluginInfo
{
    public const string Version = "0.0.0-test";
    public const string RepoUrl = "https://example.invalid/sleezer";
    public const string Author = "test";
    public const string Name = "Sleezer";
}

// The plugin class pulls in the host and stays out of the test build; this is the member the compiled sources read.
public static class SleezerPlugin
{
    public const string UserAgent = "Sleezer-test";
}
