using System.Globalization;
using System.Net;
using System.Reflection;
using System.Windows;
using CPALauncher.Models;
using CPALauncher.Services;
using CPALauncher.ViewModels;
using CPALauncher.Views;
using Xunit;

namespace CPALauncher.Wpf.Tests;

public sealed class LauncherExperienceTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "cpa-view-" + Guid.NewGuid().ToString("N"));
    private LauncherSettingsStore Store => new(root);
    private string Config => Path.Combine(root, "config.yaml");
    private string Exe => Path.Combine(root, "cli-proxy-api.exe");
    private sealed class ViewModel(LauncherSettingsStore store) : MainViewModel(true, store);
    private const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;

    [Theory]
    [InlineData("200  POST  /v1/responses", "POST  /v1/responses", "200 OK")]
    [InlineData("401 GET /", "GET /", "401")]
    [InlineData("200 items", "200 items", "")]
    [InlineData("启动失败", "启动失败", "")]
    public void Overview_SplitsOnlyHttpResponsesWithoutChangingOriginal(string message, string summary, string status)
    {
        var line = new LogLineConverter.Row("10:42:42", "stdout", message, false);
        Assert.Equal(summary, line.Summary);
        Assert.Equal(status, line.Result);
        Assert.Equal(message, line.Message);
    }

    [Fact]
    public void Overview_ExpandsLatestLineToFourAndCollapsesToNewest()
    {
        var vm = new ViewModel(Store);
        foreach (var line in new[] { "one", "two", "three", "four", "five" }) vm.DiagnosticLines.Add(line);
        Assert.False(vm.IsRecentExpanded);
        Assert.Equal(["five"], vm.RecentActivityLines);
        vm.IsRecentExpanded = true;
        Assert.Equal(["two", "three", "four", "five"], vm.RecentActivityLines);
        vm.DiagnosticLines.Add("six");
        vm.IsRecentExpanded = false;
        Assert.Equal(["six"], vm.RecentActivityLines);
    }

    [Theory]
    [InlineData(200, true)]
    [InlineData(204, true)]
    [InlineData(302, false)]
    [InlineData(401, false)]
    [InlineData(503, false)]
    public async Task Probe_DistinguishesOccupiedAddressFromReadyService(int status, bool ready)
    {
        using var client = new HttpClient(new Handler(() => new HttpResponseMessage((HttpStatusCode)status)));
        var result = await ServiceProbe.CheckAsync(client, "http://127.0.0.1:8317");
        Assert.True(result.HasResponse);
        Assert.Equal(ready, result.Ready);
        Assert.Equal(status, result.StatusCode);
        Assert.StartsWith(status.ToString(), result.Description);
    }

    [Theory]
    [InlineData(HttpRequestError.ConnectionError, "未能连接")]
    [InlineData(HttpRequestError.NameResolutionError, "域名解析失败")]
    [InlineData(HttpRequestError.SecureConnectionError, "TLS 连接失败")]
    public async Task Probe_DoesNotExposeExceptionOrDestination(HttpRequestError error, string label)
    {
        using var client = new HttpClient(new Handler(() => throw new HttpRequestException(error, "internal details")));
        var result = await ServiceProbe.CheckAsync(client, "https://example.invalid");
        Assert.False(result.HasResponse);
        Assert.False(result.Ready);
        Assert.Equal(label, result.Description);
        Assert.Equal(ServiceProbe.Pending, await ServiceProbe.CheckAsync(client, null));
    }

    [Fact]
    public void MissingInstallation_OffersRepairWithoutDiscardingSettings()
    {
        var vm = new ViewModel(Store);
        Assert.Equal(Visibility.Visible, vm.FirstRunVisibility);
        Assert.Equal(Visibility.Collapsed, vm.RepairVisibility);
        vm.ExecutablePath = Exe;
        vm.ConfigPath = Config;
        vm.RefreshCommand.Execute(null);
        Assert.Equal(Visibility.Collapsed, vm.FirstRunVisibility);
        Assert.Equal(Visibility.Visible, vm.RepairVisibility);
        Assert.False(vm.StartCommand.CanExecute(null));
        Assert.Contains("找不到", vm.RepairHint);
        Assert.Equal(Config, Store.Load().ConfigPath);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("sample-value-1234")]
    public void SwitchingConfigurations_NeverDisplaysOrCopiesPreviousSecret(string key)
    {
        Store.Save(new LauncherSettings { ConfigPath = Config, ExecutablePath = Exe,
            ManagementSecretKey = key, LastInstalledCpaVersion = "v1.0" });
        var vm = new ViewModel(Store);
        Assert.Equal("••••••••", vm.ManagementSecretKeyDisplay);
        Assert.DoesNotContain(key, vm.ManagementSecretKeyToolTip);
        vm.DiagnosticLines.Add($"sample {key} {root}");
        Assert.DoesNotContain(root, vm.DiagnosticReport);
        Assert.DoesNotContain(key, vm.DiagnosticReport);
        vm.ConfigPath = Config + ".other";
        Assert.False(vm.CopyManagementSecretKeyCommand.CanExecute(null));
        var reloaded = new ViewModel(Store);
        Assert.False(reloaded.HasManagementSecretKey);
        reloaded.ConfigPath = Config;
        Assert.True(reloaded.CopyManagementSecretKeyCommand.CanExecute(null));
        reloaded.ExecutablePath = Exe + ".other";
        Assert.Null(Store.Load().LastInstalledCpaVersion);
        Assert.Equal(key, Store.Load().ManagementSecretKey);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OccupiedAddress_AndDisabledPanel_AreNotActionable(bool disabled)
    {
        Store.Save(new LauncherSettings { ConfigPath = Config, ExecutablePath = Exe });
        File.WriteAllText(Exe, "");
        File.WriteAllText(Config, $"remote-management:\n  disable-control-panel: {disabled.ToString().ToLowerInvariant()}");
        var vm = new ViewModel(Store);
        typeof(MainViewModel).GetMethod("InspectConfiguration", Private)!.Invoke(vm, [true]);
        var apply = typeof(MainViewModel).GetMethod("ApplyProbe", Private)!.CreateDelegate<Action<ServiceProbe>>(vm);
        apply(new ServiceProbe(false, "401 · 检查未通过", 401));
        Assert.Equal("地址已有响应", vm.StatusText);
        Assert.Same(vm.OpenServiceSettingsCommand, vm.Overview.Primary);
        Assert.Same(vm.GoDiagnosticsCommand, vm.Overview.Secondary);
        Assert.Contains("401", vm.Overview.Metadata);
        Assert.False(vm.StartCommand.CanExecute(null));
        Assert.False(vm.OpenManagementCommand.CanExecute(null));
        apply(new ServiceProbe(true, "200 · 响应正常", 200));
        Assert.Equal("外部运行", vm.StatusText);
        Assert.True(vm.Overview.External);
        Assert.False(vm.Overview.OpensBrowser);
        Assert.False(vm.StopCommand.CanExecute(null));
        Assert.False(vm.StartCommand.CanExecute(null));
        Assert.Equal(!disabled, vm.OpenManagementCommand.CanExecute(null));
        apply(new ServiceProbe(false, "未能连接"));
        Assert.True(vm.StartCommand.CanExecute(null));
        Assert.False(vm.OpenManagementCommand.CanExecute(null));
    }

    [Theory]
    [InlineData("localhost", true)]
    [InlineData("::1", true)]
    [InlineData("127.0.0.1:8317", false)]
    [InlineData("https://localhost", false)]
    [InlineData("", false)]
    public void Wizard_RequiresHostWithoutPort(string input, bool valid) =>
        Assert.Equal(valid, LauncherSetupDefaults.IsValidHost(input));

    [Theory]
    [InlineData(null, true)]
    [InlineData("socks5://localhost:1080", true)]
    [InlineData("http://localhost:7890", true)]
    [InlineData("localhost:7890", false)]
    [InlineData("file:///example", false)]
    public void Wizard_ValidatesOptionalProxy(string? input, bool valid) =>
        Assert.Equal(valid, LauncherSetupDefaults.IsValidProxy(input));

    [Fact]
    public void Wizard_RoundTripsQuotesAndIpv6()
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(Exe, "");
        const string secret = "a\"b\\c#测试";
        CpaConfigGenerator.WriteDefaultConfig(Config, "[::1]", 8317, null, secret);
        var line = File.ReadLines(Config).Single(l => l.StartsWith("  secret-key: "));
        Assert.Equal(secret, System.Text.Json.JsonSerializer.Deserialize<string>(line.Split(": ", 2)[1]));
        var runtime = new CpaConfigInspector().Inspect(Exe, Config);
        Assert.Equal("http://[::1]:8317", runtime.BaseUrl);
        Assert.True(runtime.ManagementSecretConfigured);
    }

    [Theory]
    [InlineData("bad")]
    [InlineData("65536")]
    [InlineData("-1")]
    public void Inspector_DoesNotGuessThePortWhenItIsInvalid(string port)
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(Exe, "");
        File.WriteAllText(Config, "port: " + port);
        Assert.Throws<InvalidDataException>(() => new CpaConfigInspector().Inspect(Exe, Config));
    }

    [Theory]
    [InlineData("[launcher] 安装完成", "", "启动器", "安装完成", false)]
    [InlineData("[12:00:01] stderr | 端口占用", "12:00:01", "stderr", "端口占用", true)]
    [InlineData("[12:00:01] stdout | a | b", "12:00:01", "stdout", "a | b", false)]
    [InlineData("原始信息", "", "", "原始信息", false)]
    public void LogRow_SeparatesMetadataWithoutTruncatingMessage(string line, string time, string source, string message, bool error)
    {
        var row = new LogLineConverter().Convert(line, typeof(object), null!, CultureInfo.InvariantCulture);
        Assert.Equal(new LogLineConverter.Row(time, source, message, error), row);
    }

    private sealed class Handler(Func<HttpResponseMessage> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(send());
    }

    public void Dispose()
    {
        if (Directory.Exists(root)) Directory.Delete(root, true);
    }
}
