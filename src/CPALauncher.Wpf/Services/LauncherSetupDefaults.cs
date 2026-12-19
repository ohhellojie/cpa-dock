namespace CPALauncher.Services;

public static class LauncherSetupDefaults
{
    public const string DefaultHost = "127.0.0.1";
    public const int DefaultPort = 8317;
    public const string DefaultProxyUrl = "";
    public const string DefaultPanelGitHubRepository = "https://github.com/router-for-me/Cli-Proxy-API-Management-Center";

    public static bool IsValidHost(string host) =>
        Uri.CheckHostName(host) is UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6;

    public static bool IsValidProxy(string? proxy) =>
        string.IsNullOrWhiteSpace(proxy) || (Uri.TryCreate(proxy, UriKind.Absolute, out var uri)
            && uri.Scheme is "http" or "https" or "socks5" or "socks5h"
            && !string.IsNullOrEmpty(uri.Host) && uri.Port != 0);
}
