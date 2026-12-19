using System.Windows;
using System.Windows.Input;
using CPALauncher.Models;
using CPALauncher.Services;

namespace CPALauncher.ViewModels;

public partial class MainViewModel
{
    private int _settingsPage;
    private bool _editingInstallation;
    private bool _returnToOverview;
    private string _draftExecutablePath = "";
    private string _draftConfigPath = "";
    private string _installationError = "";

    public bool IsLightMode => !IsDarkMode;

    public int SettingsPage
    {
        get => _settingsPage;
        set
        {
            if (SetProperty(ref _settingsPage, value) && value != 1 && _editingInstallation)
                EndInstallationEdit();
        }
    }

    public bool IsEditingInstallation
    {
        get => _editingInstallation;
        private set
        {
            if (!SetProperty(ref _editingInstallation, value)) return;
            OnPropertyChanged(nameof(InstallationSummaryVisibility));
            OnPropertyChanged(nameof(InstallationEditorVisibility));
            CommandManager.InvalidateRequerySuggested();
        }
    }

    public Visibility InstallationSummaryVisibility => _editingInstallation ? Visibility.Collapsed : Visibility.Visible;
    public Visibility InstallationEditorVisibility => _editingInstallation ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ChangeInstallationVisibility => CanChangeFiles() ? Visibility.Visible : Visibility.Collapsed;
    public string InstallationLockHint => CanChangeFiles() ? "" : _processManager.IsManagedProcessRunning
        ? "停止服务后可更换程序和配置。" : "当前无法切换安装。";
    public string DraftExecutablePath
    {
        get => _draftExecutablePath;
        set
        {
            if (SetProperty(ref _draftExecutablePath, value)) DraftChanged();
        }
    }

    public string DraftConfigPath
    {
        get => _draftConfigPath;
        set
        {
            if (SetProperty(ref _draftConfigPath, value)) DraftChanged();
        }
    }

    public string DraftExecutableDisplay => _draftExecutablePath.Length == 0 ? "尚未选择" : FormatConfigurationValue(_draftExecutablePath);
    public string DraftConfigDisplay => _draftConfigPath.Length == 0 ? "尚未选择" : FormatConfigurationValue(_draftConfigPath);
    public string InstallationError
    {
        get => _installationError;
        private set => SetProperty(ref _installationError, value);
    }

    public ICommand EditInstallationCommand { get; private set; } = null!;
    public ICommand SaveInstallationCommand { get; private set; } = null!;
    public ICommand CancelInstallationCommand { get; private set; } = null!;
    public ICommand OpenServiceSettingsCommand { get; private set; } = null!;
    public ICommand OpenVersionSettingsCommand { get; private set; } = null!;

    private void InitializeSettingsPage()
    {
        EditInstallationCommand = new RelayCommand(BeginInstallationEdit, CanChangeFiles);
        CancelInstallationCommand = new RelayCommand(CancelInstallationEdit);
        SaveInstallationCommand = new RelayCommand(SaveInstallationAsync, CanSaveInstallation);
        OpenServiceSettingsCommand = new RelayCommand(() => OpenSettingsPage(1));
        OpenVersionSettingsCommand = new RelayCommand(() => OpenSettingsPage(2));
        PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(SelectedPage) && SelectedPage != 2 && IsEditingInstallation)
                EndInstallationEdit();
            if (args.PropertyName == nameof(IsDarkMode)) OnPropertyChanged(nameof(IsLightMode));
            if (args.PropertyName == nameof(IsConfigurationInfoHidden))
            {
                OnPropertyChanged(nameof(DraftExecutableDisplay));
                OnPropertyChanged(nameof(DraftConfigDisplay));
            }
            if (args.PropertyName == nameof(IsLauncherUpdateInProgress)) NotifySettingsPage();
        };
    }

    private void NotifySettingsPage()
    {
        OnPropertyChanged(nameof(ChangeInstallationVisibility));
        OnPropertyChanged(nameof(InstallationLockHint));
    }

    private void OpenSettingsPage(int page)
    {
        SettingsPage = page;
        SelectedPage = 2;
    }

    private bool CanChangeFiles() => CanSwitchInstallation() && !IsLauncherUpdateInProgress
        && _currentStatus != LauncherStatus.Stopping;

    private bool CanSaveInstallation() => IsEditingInstallation && CanChangeFiles()
        && !string.IsNullOrWhiteSpace(DraftExecutablePath) && !string.IsNullOrWhiteSpace(DraftConfigPath);

    private void BeginInstallationEdit()
    {
        _returnToOverview = SelectedPage != 2;
        DraftExecutablePath = ExecutablePath;
        DraftConfigPath = ConfigPath;
        InstallationError = "";
        IsEditingInstallation = true;
        OpenSettingsPage(1);
    }

    private void DraftChanged()
    {
        InstallationError = "";
        OnPropertyChanged(nameof(DraftExecutableDisplay));
        OnPropertyChanged(nameof(DraftConfigDisplay));
        CommandManager.InvalidateRequerySuggested();
    }

    private void CancelInstallationEdit()
    {
        EndInstallationEdit();
        if (_returnToOverview) SelectedPage = 0;
    }

    private void EndInstallationEdit()
    {
        IsEditingInstallation = false;
        DraftExecutablePath = "";
        DraftConfigPath = "";
        InstallationError = "";
    }

    private async Task SaveInstallationAsync()
    {
        if (!TryCommitInstallation()) return;
        ShowNotice("已保存程序和配置");
        await RefreshAsync(forceConfiguration: _isRefreshing);
    }

    // The existing property setters save immediately. Persist the pair once, before publishing either path.
    protected bool TryCommitInstallation()
    {
        if (!CanSaveInstallation()) return false;
        CpaRuntimeInfo candidate;
        try
        {
            if (!string.Equals(Path.GetExtension(DraftExecutablePath), ".exe", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("请选择 CPA 的 .exe 程序。");
            if (Path.GetExtension(DraftConfigPath).ToLowerInvariant() is not (".yaml" or ".yml"))
                throw new InvalidDataException("请选择 .yaml 或 .yml 配置文件。");
            candidate = _configurationCache.Inspect(DraftExecutablePath, DraftConfigPath, force: true);
        }
        catch (Exception ex)
        {
            InstallationError = ex is InvalidDataException or FileNotFoundException
                ? ex.Message : "无法读取所选文件，请检查路径和访问权限。";
            return false;
        }

        var previous = (_settings.ExecutablePath, _settings.ConfigPath, _settings.ManagementKeyConfigPath, _settings.LastInstalledCpaVersion);
        if (_settings.ManagementSecretKey is not null)
            _settings.ManagementKeyConfigPath ??= _settings.ConfigPath ?? "";
        if (!string.Equals(_settings.ExecutablePath, candidate.ExecutablePath, StringComparison.OrdinalIgnoreCase))
            _settings.LastInstalledCpaVersion = null;
        _settings.ExecutablePath = candidate.ExecutablePath;
        _settings.ConfigPath = candidate.ConfigPath;
        try
        {
            _settingsStore.Save(_settings);
        }
        catch (Exception ex)
        {
            (_settings.ExecutablePath, _settings.ConfigPath, _settings.ManagementKeyConfigPath, _settings.LastInstalledCpaVersion) = previous;
            InstallationError = "设置未保存，请检查设置目录权限或文件占用。";
            AddDiagnosticLine($"[launcher] 保存安装路径失败：{ex.Message}");
            return false;
        }

        _serviceRevision++;
        _probeResult = ServiceProbe.Pending;
        _currentStatus = LauncherStatus.Unconfigured;
        _startupTimedOut = false;
        _executablePath = candidate.ExecutablePath;
        _configPath = candidate.ConfigPath;
        OnPropertyChanged(nameof(ExecutablePath));
        OnPropertyChanged(nameof(ConfigPath));
        OnPropertyChanged(nameof(CurrentCpaVersionDisplay));
        NotifyManagementSecretKeyChanged();
        NotifyConfigurationInfoChanged();
        UpdateStatusText = "";
        _statusPalette = StatusPalette.Neutral;
        ApplyStatusPalette();
        InspectConfiguration();
        StatusText = "检查中";
        StatusDetail = "正在检查所选配置";
        NotifyExperienceState();
        EndInstallationEdit();
        if (_returnToOverview) SelectedPage = 0;
        return true;
    }
}
