using System.Text.Json;
using CPALauncher.Models;
using CPALauncher.Services;
using CPALauncher.ViewModels;
using Xunit;

namespace CPALauncher.Wpf.Tests;

public sealed class InstallationSettingsTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("cpa-settings-");
    private readonly LauncherSettingsStore store;
    private readonly LauncherSettings original;
    private readonly string newExecutable;
    private readonly string newConfig;

    private sealed class Harness(LauncherSettingsStore store) : MainViewModel(skipInitialization: true, settingsStore: store)
    {
        public bool Commit() => TryCommitInstallation();
    }

    public InstallationSettingsTests()
    {
        store = new LauncherSettingsStore(root.FullName);
        original = new LauncherSettings
        {
            ExecutablePath = CreateFile("old.exe", "fixture"),
            ConfigPath = CreateFile("old.yaml", "port: 8317"),
            LastInstalledCpaVersion = "v1.0",
            ManagementSecretKey = "fixture",
            AutoStartDelaySeconds = 24,
        };
        store.Save(original);
        newExecutable = CreateFile("new.exe", "fixture");
        newConfig = CreateFile("config.yml", "host: 127.0.0.1\nport: 9542");
    }

    private string CreateFile(string name, string text)
    {
        var path = Path.Combine(root.FullName, name);
        File.WriteAllText(path, text);
        return path;
    }

    [Fact]
    public void FirstSelection_RequiresBothFiles_AndCancelDoesNotCreateSettings()
    {
        var fresh = new LauncherSettingsStore(Path.Combine(root.FullName, "empty"));
        var vm = new Harness(fresh);
        vm.EditInstallationCommand.Execute(null);
        Assert.Equal(2, vm.SelectedPage);
        Assert.Equal(1, vm.SettingsPage);
        Assert.True(vm.IsEditingInstallation);
        vm.DraftExecutablePath = newExecutable;
        Assert.False(vm.SaveInstallationCommand.CanExecute(null));
        vm.DraftConfigPath = newConfig;
        Assert.True(vm.SaveInstallationCommand.CanExecute(null));
        vm.CancelInstallationCommand.Execute(null);
        Assert.False(vm.IsEditingInstallation);
        Assert.Equal(0, vm.SelectedPage);
        Assert.Empty(vm.ExecutablePath);
        Assert.Empty(vm.ConfigPath);
        Assert.False(File.Exists(fresh.SettingsFilePath));
    }

    [Fact]
    public void PendingPair_RespectsPrivacyAndDoesNotReplaceActivePathsWhenLeaving()
    {
        var vm = new Harness(store);
        vm.OpenServiceSettingsCommand.Execute(null);
        vm.EditInstallationCommand.Execute(null);
        vm.DraftExecutablePath = newExecutable;
        vm.DraftConfigPath = newConfig;
        vm.IsConfigurationInfoHidden = true;
        Assert.DoesNotContain(newExecutable, vm.DraftExecutableDisplay);
        Assert.DoesNotContain(newConfig, vm.DraftConfigDisplay);
        vm.IsConfigurationInfoHidden = false;
        Assert.Equal(newConfig, vm.DraftConfigDisplay);
        vm.OpenVersionSettingsCommand.Execute(null);
        Assert.False(vm.IsEditingInstallation);
        Assert.Equal(2, vm.SettingsPage);
        AssertOriginal(vm);
    }

    [Fact]
    public void Save_StoresThePairTogether_AndKeepsTheOldKeyScopedToItsOriginalFile()
    {
        var vm = new Harness(store);
        vm.OpenServiceSettingsCommand.Execute(null);
        vm.EditInstallationCommand.Execute(null);
        vm.DraftExecutablePath = newExecutable;
        vm.DraftConfigPath = newConfig;
        AssertOriginal(vm);
        Assert.True(vm.Commit(), vm.InstallationError);
        Assert.False(vm.IsEditingInstallation);
        Assert.Equal(2, vm.SelectedPage);
        Assert.False(vm.HasManagementSecretKey);
        Assert.Equal("http://127.0.0.1:9542", vm.ProbeUrl);
        var saved = store.Load();
        Assert.Equal(newExecutable, saved.ExecutablePath);
        Assert.Equal(newConfig, saved.ConfigPath);
        Assert.Null(saved.LastInstalledCpaVersion);
        Assert.Equal(original.AutoStartDelaySeconds, saved.AutoStartDelaySeconds);
        Assert.Equal(original.ConfigPath, saved.ManagementKeyConfigPath);

        var backup = JsonSerializer.Deserialize<LauncherSettings>(File.ReadAllText(store.BackupFilePath))!;
        Assert.Equal(original.ExecutablePath, backup.ExecutablePath);
        Assert.Equal(original.ConfigPath, backup.ConfigPath);
    }

    [Fact]
    public void InvalidConfigOrBlockedSave_KeepsBothActivePathsAndAllowsRetry()
    {
        var vm = new Harness(store);
        vm.EditInstallationCommand.Execute(null);
        vm.DraftExecutablePath = newExecutable;
        vm.DraftConfigPath = CreateFile("invalid.yaml", "port: 99999");
        Assert.False(vm.Commit());
        Assert.Contains("端口", vm.InstallationError);
        AssertOriginal(vm);
        vm.DraftConfigPath = newConfig;
        Assert.Empty(vm.InstallationError);
        using (File.Open(store.SettingsFilePath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.False(vm.Commit());
            Assert.NotEmpty(vm.InstallationError);
            Assert.True(vm.IsEditingInstallation);
            AssertOriginal(vm);
        }
        vm.IsUpdateInProgress = true;
        Assert.False(vm.Commit());
        vm.IsUpdateInProgress = false;
        Assert.True(vm.Commit(), vm.InstallationError);
        Assert.Equal(0, vm.SelectedPage);
    }

    private void AssertOriginal(Harness vm)
    {
        Assert.Equal(original.ExecutablePath, vm.ExecutablePath);
        Assert.Equal(original.ConfigPath, vm.ConfigPath);
        Assert.True(vm.HasManagementSecretKey);
        var saved = store.Load();
        Assert.Equal(original.ExecutablePath, saved.ExecutablePath);
        Assert.Equal(original.ConfigPath, saved.ConfigPath);
        Assert.Equal(original.LastInstalledCpaVersion, saved.LastInstalledCpaVersion);
    }

    public void Dispose() => root.Delete(recursive: true);
}
