using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Net.Http;
using System.Reflection;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using CPALauncher.Models;
using CPALauncher.Services;
using HandyControl.Data;
using MessageBox = CPALauncher.Views.LauncherDialog;

namespace CPALauncher.ViewModels;

public partial class MainViewModel : ViewModelBase
{
    private const string LauncherGitHubRepo = "ohhellojie/cpa-dock";
    private const string ImportRestartingNotice = "凭证已导入，正在重启 CPA";
    private const string ImportRestartedNotice = "CPA 已重启，凭证已生效";
    private const string ImportRestartFailedNotice = "凭证已导入。自动重启失败，请手动重启 CPA";
    private const string ImportExternalRestartNotice = "凭证已导入，重启外部 CPA 后生效";
    private const string HiddenConfigurationValue = "**";
    private const string ImportStoppedNotice = "凭证已导入，下次启动 CPA 时生效";

    private readonly CpaProcessManager _processManager = new();
    private readonly CpaConfigInspector _configInspector = new();
    private readonly LauncherSettingsStore _settingsStore;
    private readonly CpaConfigurationCache _configurationCache;
    private bool _isRefreshing;
    private bool _forceConfigurationRefreshPending;
    private string? _lastConfigurationError;
    private ServiceProbe _probeResult = ServiceProbe.Pending;
    private bool _serviceReachable => _probeResult.Ready;
    private int _serviceRevision;
    private bool _waitingForStartup;
    private bool _updateRecoveryBlocked;
    public bool CanEditSettings => !IsUpdateInProgress && !_updateRecoveryBlocked && _settingsStore.CanSave;
    private bool _startupTimedOut;
    private bool _isLoadingSettings;
    private readonly WindowsStartupManager _startupManager = new();
    private readonly HttpClient _httpClient = new(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(2) };
    private readonly HttpClient _downloadHttpClient = new() { Timeout = TimeSpan.FromMinutes(10) };
    private readonly TokenImportService _tokenImportService = new();
    private readonly TokenDropEvaluator _tokenDropEvaluator = new();
    private readonly CpaUpdateService _updateService;
    private readonly LauncherHotUpdateService _launcherHotUpdateService;
    private readonly DispatcherTimer _refreshTimer;
    private readonly DispatcherTimer _importNoticeTimer;

    private LauncherStatus _currentStatus = LauncherStatus.Unconfigured;
    private StatusPalette _statusPalette = StatusPalette.Neutral;
    private LauncherSettings _settings = new();
    private CpaRuntimeInfo? _runtimeInfo;

    private string _statusText = "未配置";
    private string _statusDetail = "请先配置 CPA 可执行文件和配置文件路径。";
    private Brush _statusBackgroundBrush = new SolidColorBrush(Color.FromRgb(232, 236, 241));
    private Brush _statusForegroundBrush = new SolidColorBrush(Color.FromRgb(32, 31, 30));
    private string _statusGlyph = "\uE7BA";
    private string _footerStatusText = "服务状态未知";
    private string _managedProcessId = "无";

    private string _executablePath = "";
    private string _configPath = "";
    private string _managementUrl = "";
    private string _probeUrl = "";
    private string _configDirectory = "";
    private string _logDirectory = "";
    private string _authDirectory = "";
    private bool _isConfigurationInfoHidden;

    private bool _minimizeToTrayOnClose = true;
    private bool _autoStartService;
    private bool _launchOnWindowsStartup;
    private bool _openManagementPageAfterStart = true;
    private int _autoStartDelaySeconds;
    private bool _isDarkMode;
    private bool _checkForUpdatesOnStartup = true;

    private string _updateStatusText = "";
    private string _launcherUpdateStatusText = "";
    private int _updateProgress;
    private int _launcherUpdateProgress;
    private bool _isUpdateInProgress;
    private bool _isLauncherUpdateInProgress;
    private CpaUpdateInfo? _pendingLauncherUpdateInfo;
    private bool _isTokenDropOverlayVisible;
    private bool _isTokenDropValid;
    private string _tokenDropTitle = "";
    private string _tokenDropSubtitle = "";
    private Brush _tokenDropAccentBrush = new SolidColorBrush(Color.FromRgb(99, 102, 241));
    private bool _isImportNoticeVisible;
    private string _importNoticeText = "";

    public ObservableCollection<string> DiagnosticLines { get; } = new();

    // Status Properties
    public string StatusText
    {
        get => _statusText;
        set => SetProperty(ref _statusText, value);
    }

    public string StatusDetail
    {
        get => _statusDetail;
        set => SetProperty(ref _statusDetail, value);
    }

    public Brush StatusBackgroundBrush
    {
        get => _statusBackgroundBrush;
        set => SetProperty(ref _statusBackgroundBrush, value);
    }

    public Brush StatusForegroundBrush
    {
        get => _statusForegroundBrush;
        set => SetProperty(ref _statusForegroundBrush, value);
    }

    public string StatusGlyph
    {
        get => _statusGlyph;
        set => SetProperty(ref _statusGlyph, value);
    }

    public string FooterStatusText
    {
        get => _footerStatusText;
        set => SetProperty(ref _footerStatusText, value);
    }

    public string ManagedProcessId
    {
        get => _managedProcessId;
        set => SetProperty(ref _managedProcessId, value);
    }

    // Path Properties
    public string ExecutablePath
    {
        get => _executablePath;
        set
        {
            if (SetProperty(ref _executablePath, value))
            {
                if (!_isLoadingSettings && !string.Equals(_settings.ExecutablePath, value, StringComparison.OrdinalIgnoreCase))
                    _settings.LastInstalledCpaVersion = null;
                _settings.ExecutablePath = value;
                SaveSettings();
                OnPropertyChanged(nameof(CurrentCpaVersionDisplay));
                NotifyConfigurationInfoChanged();
            }
        }
    }

    public string ConfigPath
    {
        get => _configPath;
        set
        {
            if (SetProperty(ref _configPath, value))
            {
                // Remember the original path for older settings before switching configurations.
                if (!_isLoadingSettings && _settings.ManagementSecretKey is not null)
                    _settings.ManagementKeyConfigPath ??= _settings.ConfigPath ?? "";
                _settings.ConfigPath = value;
                NotifyManagementSecretKeyChanged();
                SaveSettings();
                NotifyConfigurationInfoChanged();
            }
        }
    }

    // Info Properties
    public string ManagementUrl
    {
        get => _managementUrl;
        set
        {
            if (SetProperty(ref _managementUrl, value))
            {
                NotifyConfigurationInfoChanged();
                CommandManager.InvalidateRequerySuggested();
            }
        }
    }

    public string ProbeUrl
    {
        get => _probeUrl;
        set
        {
            if (SetProperty(ref _probeUrl, value))
            {
                NotifyConfigurationInfoChanged();
            }
        }
    }

    public string ConfigDirectory
    {
        get => _configDirectory;
        set
        {
            if (SetProperty(ref _configDirectory, value))
            {
                NotifyConfigurationInfoChanged();
            }
        }
    }

    public string LogDirectory
    {
        get => _logDirectory;
        set
        {
            if (SetProperty(ref _logDirectory, value))
            {
                NotifyConfigurationInfoChanged();
                CommandManager.InvalidateRequerySuggested();
            }
        }
    }

    public string AuthDirectory
    {
        get => _authDirectory;
        set
        {
            if (SetProperty(ref _authDirectory, value))
            {
                NotifyConfigurationInfoChanged();
            }
        }
    }

    public bool IsConfigurationInfoHidden
    {
        get => _isConfigurationInfoHidden;
        set
        {
            if (SetProperty(ref _isConfigurationInfoHidden, value))
            {
                NotifyConfigurationInfoChanged();
            }
        }
    }

    public string ConfigurationInfoVisibilityGlyph => _isConfigurationInfoHidden ? "\uE890" : "\uE8F2";

    public string ConfigurationVisibilityActionText => _isConfigurationInfoHidden ? "显示信息" : "隐藏信息";

    public string ConfigurationInfoVisibilityToolTip =>
        _isConfigurationInfoHidden ? "显示配置区域信息" : "隐藏配置区域信息";

    public string ExecutablePathDisplay => string.IsNullOrWhiteSpace(_executablePath) ? "选择 cli-proxy-api.exe" : FormatConfigurationValue(_executablePath);

    public string ExecutablePathToolTip => FormatConfigurationToolTip(_executablePath);

    public string ConfigPathDisplay => string.IsNullOrWhiteSpace(_configPath) ? "选择 config.yaml 或 .yml 文件" : FormatConfigurationValue(_configPath);

    public string ConfigPathToolTip => FormatConfigurationToolTip(_configPath);

    public string ManagementUrlDisplay => FormatConfigurationValue(_managementUrl);

    public string ManagementUrlToolTip => FormatConfigurationToolTip(_managementUrl);

    public string ProbeUrlDisplay => FormatConfigurationValue(_probeUrl);

    public string ProbeUrlToolTip => FormatConfigurationToolTip(_probeUrl);

    public string ConfigDirectoryDisplay => FormatConfigurationValue(_configDirectory);

    public string ConfigDirectoryToolTip => FormatConfigurationToolTip(_configDirectory);

    public string LogDirectoryDisplay => FormatConfigurationValue(_logDirectory);

    public string LogDirectoryToolTip => FormatConfigurationToolTip(_logDirectory);

    public string AuthDirectoryDisplay => FormatConfigurationValue(_authDirectory);

    public string AuthDirectoryToolTip => FormatConfigurationToolTip(_authDirectory);

    public string ManagementSecretKeyDisplay => HasManagementSecretKey ? "••••••••" : "未保存";
    public string ManagementSecretKeyToolTip => HasManagementSecretKey ? "点击右侧按钮复制管理密钥" : "CPA Dock 未保存此配置的管理密钥";

    public bool HasManagementSecretKey => !string.IsNullOrWhiteSpace(_settings.ManagementSecretKey)
        && !string.IsNullOrWhiteSpace(_configPath)
        && string.Equals(_settings.ManagementKeyConfigPath ?? _settings.ConfigPath, _configPath, StringComparison.OrdinalIgnoreCase);

    public string CurrentCpaVersionDisplay =>
        FormatVersionForDisplay(ResolveCurrentCpaVersionForUpdateCheck());

    public string LauncherCurrentVersionDisplay =>
        FormatVersionForDisplay(GetLauncherVersion());

    // Settings Properties
    public bool MinimizeToTrayOnClose
    {
        get => _minimizeToTrayOnClose;
        set
        {
            if (SetProperty(ref _minimizeToTrayOnClose, value))
            {
                _settings.MinimizeToTrayOnClose = value;
                SaveSettings();
            }
        }
    }

    public bool AutoStartService
    {
        get => _autoStartService;
        set
        {
            if (SetProperty(ref _autoStartService, value))
            {
                _settings.AutoStartService = value;
                SaveSettings();
            }
        }
    }

    public bool LaunchOnWindowsStartup
    {
        get => _launchOnWindowsStartup;
        set
        {
            if (SetProperty(ref _launchOnWindowsStartup, value))
            {
                _settings.LaunchLauncherOnWindowsStartup = value;
                _startupManager.SetEnabled(value);
                SaveSettings();
            }
        }
    }

    public bool OpenManagementPageAfterStart
    {
        get => _openManagementPageAfterStart;
        set
        {
            if (SetProperty(ref _openManagementPageAfterStart, value))
            {
                _settings.OpenManagementPageAfterStart = value;
                SaveSettings();
            }
        }
    }

    public int AutoStartDelaySeconds
    {
        get => _autoStartDelaySeconds;
        set
        {
            if (SetProperty(ref _autoStartDelaySeconds, value))
            {
                _settings.AutoStartDelaySeconds = value;
                SaveSettings();
            }
        }
    }

    public bool IsDarkMode
    {
        get => _isDarkMode;
        set
        {
            if (SetProperty(ref _isDarkMode, value))
            {
                _settings.UseDarkTheme = value;
                SaveSettings();
                ApplyTheme(value);
                ApplyStatusPalette();
            }
        }
    }

    public bool CheckForUpdatesOnStartup
    {
        get => _checkForUpdatesOnStartup;
        set
        {
            if (SetProperty(ref _checkForUpdatesOnStartup, value))
            {
                _settings.CheckForUpdatesOnStartup = value;
                SaveSettings();
            }
        }
    }

    // Update Properties
    public string UpdateStatusText
    {
        get => _updateStatusText;
        set
        {
            if (SetProperty(ref _updateStatusText, value))
            {
                OnPropertyChanged(nameof(UpdateStatusVisibility));
                OnPropertyChanged(nameof(UpdateCardText));
                OnPropertyChanged(nameof(UpdateActionText));
                OnPropertyChanged(nameof(UpdateStateBrush));
            }
        }
    }

    public string LauncherUpdateStatusText
    {
        get => _launcherUpdateStatusText;
        set
        {
            if (SetProperty(ref _launcherUpdateStatusText, value))
            {
                OnPropertyChanged(nameof(LauncherUpdateCardText));
                OnPropertyChanged(nameof(LauncherUpdateActionText));
                OnPropertyChanged(nameof(LauncherUpdateStateBrush));
            }
        }
    }

    public int UpdateProgress
    {
        get => _updateProgress;
        set => SetProperty(ref _updateProgress, value);
    }

    public int LauncherUpdateProgress
    {
        get => _launcherUpdateProgress;
        set => SetProperty(ref _launcherUpdateProgress, value);
    }

    public bool IsUpdateInProgress
    {
        get => _isUpdateInProgress;
        set
        {
            if (SetProperty(ref _isUpdateInProgress, value))
            {
                OnPropertyChanged(nameof(UpdateCardText));
                OnPropertyChanged(nameof(UpdateActionText));
                OnPropertyChanged(nameof(CanEditSettings));
                OnPropertyChanged(nameof(UpdateProgressVisibility));
                NotifyExperienceState();
                CommandManager.InvalidateRequerySuggested();
            }
        }
    }

    public bool IsLauncherUpdateInProgress
    {
        get => _isLauncherUpdateInProgress;
        set
        {
            if (SetProperty(ref _isLauncherUpdateInProgress, value))
            {
                OnPropertyChanged(nameof(LauncherUpdateCardText));
                OnPropertyChanged(nameof(LauncherUpdateActionText));
                OnPropertyChanged(nameof(LauncherUpdateProgressVisibility));
                CommandManager.InvalidateRequerySuggested();
            }
        }
    }

    public string UpdateCardText
    {
        get
        {
            if (string.IsNullOrWhiteSpace(_updateStatusText))
            {
                return "未检查";
            }

            return _updateStatusText
                .Replace("：", " ", StringComparison.Ordinal)
                .Replace(":", " ", StringComparison.Ordinal);
        }
    }

    public string LauncherUpdateCardText
    {
        get
        {
            if (string.IsNullOrWhiteSpace(_launcherUpdateStatusText))
            {
                return "未检查";
            }

            return _launcherUpdateStatusText
                .Replace("：", " ", StringComparison.Ordinal)
                .Replace(":", " ", StringComparison.Ordinal);
        }
    }

    public string UpdateActionText
    {
        get
        {
            if (_isUpdateInProgress)
            {
                return "更新中";
            }

            return _updateStatusText.StartsWith("发现新版本", StringComparison.Ordinal)
                ? "查看更新"
                : "检查更新";
        }
    }

    public Brush UpdateStateBrush => ResolveUpdateStateBrush(_updateStatusText);

    public string LauncherUpdateActionText
    {
        get
        {
            if (_isLauncherUpdateInProgress)
            {
                return "更新中";
            }

            return _pendingLauncherUpdateInfo is not null
                   && _launcherUpdateStatusText.StartsWith("发现新版本", StringComparison.Ordinal)
                ? "查看更新"
                : "检查更新";
        }
    }

    public Brush LauncherUpdateStateBrush => ResolveUpdateStateBrush(_launcherUpdateStatusText);

    public bool IsTokenDropOverlayVisible
    {
        get => _isTokenDropOverlayVisible;
        set => SetProperty(ref _isTokenDropOverlayVisible, value);
    }

    public bool IsTokenDropValid
    {
        get => _isTokenDropValid;
        set => SetProperty(ref _isTokenDropValid, value);
    }

    public string TokenDropTitle
    {
        get => _tokenDropTitle;
        set => SetProperty(ref _tokenDropTitle, value);
    }

    public string TokenDropSubtitle
    {
        get => _tokenDropSubtitle;
        set => SetProperty(ref _tokenDropSubtitle, value);
    }

    public Brush TokenDropAccentBrush
    {
        get => _tokenDropAccentBrush;
        set => SetProperty(ref _tokenDropAccentBrush, value);
    }

    public bool IsImportNoticeVisible
    {
        get => _isImportNoticeVisible;
        set => SetProperty(ref _isImportNoticeVisible, value);
    }

    public Visibility CopyNoticeVisibility => ImportNoticeText.StartsWith("已复制", StringComparison.Ordinal)
        ? Visibility.Visible : Visibility.Collapsed;

    public string ImportNoticeText
    {
        get => _importNoticeText;
        set
        {
            if (SetProperty(ref _importNoticeText, value)) OnPropertyChanged(nameof(CopyNoticeVisibility));
        }
    }

    public Visibility UpdateProgressVisibility =>
        _isUpdateInProgress ? Visibility.Visible : Visibility.Collapsed;

    public Visibility LauncherUpdateProgressVisibility =>
        _isLauncherUpdateInProgress ? Visibility.Visible : Visibility.Collapsed;

    public Visibility UpdateStatusVisibility =>
        string.IsNullOrEmpty(_updateStatusText) ? Visibility.Collapsed : Visibility.Visible;

    // Commands
    public ICommand StartCommand { get; }
    public ICommand StopCommand { get; }
    public ICommand RefreshCommand { get; }
    public ICommand OpenManagementCommand { get; }
    public ICommand OpenRepositoryCommand { get; }
    public ICommand OpenCpaRepositoryCommand { get; }
    public ICommand OpenLogsCommand { get; }
    public ICommand CheckForUpdateCommand { get; }
    public ICommand CheckLauncherUpdateCommand { get; }
    public ICommand CheckAllUpdatesCommand { get; }
    public ICommand BrowseExecutableCommand { get; }
    public ICommand BrowseConfigCommand { get; }
    public ICommand OpenExecutableDirCommand { get; }
    public ICommand OpenConfigDirCommand { get; }
    public ICommand CopyManagementSecretKeyCommand { get; }
    public ICommand CopyLogsCommand { get; }
    public ICommand ExportLogsCommand { get; }
    public ICommand ClearLogsCommand { get; }
    public ICommand ToggleConfigurationInfoVisibilityCommand { get; }
    public ICommand ShowWindowCommand { get; }
    public ICommand ExitApplicationCommand { get; }

    public MainViewModel() : this(skipInitialization: false)
    {
    }

    protected MainViewModel(bool skipInitialization, LauncherSettingsStore? settingsStore = null)
    {
        _settingsStore = settingsStore ?? new LauncherSettingsStore();
        _configurationCache = new CpaConfigurationCache(_configInspector.Inspect);
        _updateService = new CpaUpdateService(_downloadHttpClient);
        _launcherHotUpdateService = new LauncherHotUpdateService(_downloadHttpClient);

        // Initialize commands
        StartCommand = new RelayCommand(StartServiceAsync, () => CanStart());
        StopCommand = new RelayCommand(ConfirmStopServiceAsync, CanStop);
        RefreshCommand = new RelayCommand(() => RefreshAsync(forceConfiguration: true), () => !_waitingForStartup && _currentStatus != LauncherStatus.Stopping);
        CopyReportCommand = new RelayCommand(CopyReport);
        ResumeSetupCommand = new RelayCommand(ResumeSetupAsync, CanResumeSetup);
        OpenManagementCommand = new RelayCommand(OpenManagementPage, CanOpenManagementPage);
        OpenRepositoryCommand = new RelayCommand(OpenRepositoryPage);
        OpenCpaRepositoryCommand = new RelayCommand(OpenCpaRepositoryPage);
        OpenLogsCommand = new RelayCommand(OpenLogsDirectory, () => !string.IsNullOrEmpty(_logDirectory));
        CheckForUpdateCommand = new RelayCommand(CheckForUpdateAsync, CanRunUpdateCommand);
        CheckLauncherUpdateCommand = new RelayCommand(CheckLauncherUpdateAsync, CanRunUpdateCommand);
        CheckAllUpdatesCommand = new RelayCommand(CheckAllUpdatesAsync, CanRunUpdateCommand);
        BrowseExecutableCommand = new RelayCommand(BrowseExecutable, CanSwitchInstallation);
        BrowseConfigCommand = new RelayCommand(BrowseConfig, CanSwitchInstallation);
        OpenExecutableDirCommand = new RelayCommand(OpenExecutableDirectory, () => !string.IsNullOrEmpty(_executablePath));
        OpenConfigDirCommand = new RelayCommand(OpenConfigDirectory, () => !string.IsNullOrEmpty(_configPath));
        CopyManagementSecretKeyCommand = new RelayCommand(CopyManagementSecretKey, () => HasManagementSecretKey);
        CopyLogsCommand = new RelayCommand(CopyLogs, () => DiagnosticLines.Count > 0);
        ExportLogsCommand = new RelayCommand(ExportLogs, () => DiagnosticLines.Count > 0);
        ClearLogsCommand = new RelayCommand(ClearLogs, () => DiagnosticLines.Count > 0);
        ToggleConfigurationInfoVisibilityCommand = new RelayCommand(ToggleConfigurationInfoVisibility);
        ShowWindowCommand = new RelayCommand(ShowWindow);
        ExitApplicationCommand = new RelayCommand(ExitApplication);
        InitializeExperience();
        InitializeSettingsPage();

        // Wire process manager events
        _processManager.OutputReceived += OnProcessOutput;
        _processManager.ProcessExited += OnProcessExited;

        // Setup refresh timer
        _refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2500) };
        _refreshTimer.Tick += async (_, _) =>
        {
            if (!_waitingForStartup && _currentStatus != LauncherStatus.Stopping) await RefreshAsync();
        };
        _importNoticeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2500) };
        _importNoticeTimer.Tick += (_, _) => HideImportNotice();

        // Load settings and initialize
        LoadSettings();
        if (!skipInitialization)
        {
            _ = InitializeAsync();
        }
    }

    private async Task InitializeAsync()
    {
        var resumeRecoveredService = false;
        try
        {
            if (!string.IsNullOrWhiteSpace(_settings.ExecutablePath))
            {
                var pending = CpaUpdateTransaction.OpenPending(_settings.ExecutablePath);
                if (pending is not null)
                {
                    pending.Rollback();
                    SaveCpaVersion(pending.PreviousVersion);
                    pending.FinishRollback();
                    resumeRecoveredService = pending.WasRunning;
                    AddDiagnosticLine("[launcher] 未完成的 CPA 更新已恢复到旧版。");
                }
            }
        }
        catch (Exception ex)
        {
            _updateRecoveryBlocked = true;
            OnPropertyChanged(nameof(CanEditSettings));
            AddDiagnosticLine($"[launcher] 更新恢复未完成：{ex.Message}");
            var directory = _settings.ExecutablePath + ".update";
            Application.Current?.Dispatcher.InvokeAsync(() => ShowUpdateFailure(ex.Message, directory), DispatcherPriority.Loaded);
        }
        if (_settings.LaunchLauncherOnWindowsStartup)
        {
            try { _startupManager.SetEnabled(true); }
            catch (Exception ex) { AddDiagnosticLine($"[launcher] 无法更新开机启动路径：{ex.Message}"); }
        }
        await RefreshAsync();
        _refreshTimer.Start();

        if (!_updateRecoveryBlocked && (resumeRecoveredService || _settings.AutoStartService) && _currentStatus == LauncherStatus.Stopped)
        {
            var autoStartTarget = (_executablePath, _configPath);
            if (_settings.AutoStartDelaySeconds > 0)
            {
                await Task.Delay(TimeSpan.FromSeconds(_settings.AutoStartDelaySeconds));
            }
            if (CanStart() && autoStartTarget == (_executablePath, _configPath) && (resumeRecoveredService || _settings.AutoStartService))
                await StartServiceAsync();
        }

        if (_settings.CheckForUpdatesOnStartup && LauncherSetupDecider.HasInstalledExecutable(_settings))
        {
            _ = CheckForUpdateSilentAsync();
        }
    }

    private async Task RunFirstTimeSetupAsync()
    {
        UpdateProgress = 0;
        IsUpdateInProgress = true;
        UpdateStatusText = "正在获取最新版本信息…";
        AddDiagnosticLine("[launcher] 首次安装：正在获取最新版本信息...");

        CpaUpdateCheckResult updateCheck;
        while (true)
        {
            updateCheck = await _updateService.CheckForUpdateAsync(_settings.CpaGitHubRepo, currentVersion: null);
            if (updateCheck.Status == CpaUpdateCheckStatus.UpdateAvailable && updateCheck.UpdateInfo is not null) break;
            AddDiagnosticLine($"[launcher] {updateCheck.FailureReason ?? "无法获取 CPA 版本信息，请稍后手动配置。"}");
            var answer = MessageBox.Show(
                "请检查网络连接后重试。如果电脑上已经安装了 CPA，可以直接选择已有程序和配置。",
                "暂时无法获取 CPA 版本", MessageBoxButton.YesNo, MessageBoxImage.Warning,
                "重试", "选择已有安装", focusCancel: false);
            if (answer == MessageBoxResult.Yes) continue;
            UpdateStatusText = "";
            IsUpdateInProgress = false;
            if (EditInstallationCommand.CanExecute(null)) EditInstallationCommand.Execute(null);
            return;
        }

        var info = updateCheck.UpdateInfo;

        // Determine install directory
        var launcherDir = AppContext.BaseDirectory;
        var cpaDir = Path.Combine(launcherDir, "cpa");

        AddDiagnosticLine($"[launcher] 发现最新版本 {info.TagName}（{info.AssetSize / 1024.0 / 1024.0:F1} MB），开始下载...");

        // Download with progress
        UpdateStatusText = "正在下载 CPA...";

        var progress = new Progress<(long downloaded, long total)>(p =>
        {
            if (!IsUpdateInProgress) return;
            if (p.total > 0)
                UpdateProgress = (int)(p.downloaded * 100 / p.total);
            UpdateStatusText = p.total > 0
                ? $"正在下载 CPA · {p.downloaded / 1024.0 / 1024.0:F1} / {p.total / 1024.0 / 1024.0:F1} MB"
                : $"正在下载 CPA · {p.downloaded / 1024.0 / 1024.0:F1} MB";
        });

        var result = await _updateService.InstallLatestAsync(cpaDir, info, progress);

        IsUpdateInProgress = false;
        OnPropertyChanged(nameof(UpdateProgressVisibility));

        if (!result.Success || result.ExePath is null)
        {
            UpdateStatusText = "安装失败";
            AddDiagnosticLine($"[launcher] {result.Message}");
            MessageBox.Show(result.Message, "安装失败", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        // Set executable path
        ExecutablePath = result.ExePath;
        _settings.LastInstalledCpaVersion = info.TagName;
        SaveSettings();
        OnPropertyChanged(nameof(CurrentCpaVersionDisplay));

        UpdateStatusText = $"CPA {info.TagName} 安装完成";
        AddDiagnosticLine($"[launcher] {result.Message}");

        // Show setup wizard
        var existingConfig = Path.Combine(cpaDir, "config.yaml");
        if (File.Exists(existingConfig))
        {
            ConfigPath = existingConfig;
            AddDiagnosticLine("[launcher] 已保留现有 config.yaml。");
            return;
        }
        ConfigureNewInstallation(cpaDir);
    }

    private void ConfigureNewInstallation(string cpaDir)
    {
        var wizard = new Views.SetupWizardWindow
        {
            Owner = Application.Current.MainWindow
        };

        if (wizard.ShowDialog() == true)
        {
            var configFilePath = Path.Combine(cpaDir, "config.yaml");
            if (File.Exists(configFilePath))
            {
                ConfigPath = configFilePath;
                AddDiagnosticLine("[launcher] 已选用刚创建的 config.yaml，未覆盖文件。");
                return;
            }
            var effectiveSecretKey = Services.CpaConfigGenerator.WriteDefaultConfig(
                configFilePath,
                wizard.Host,
                wizard.Port,
                wizard.ProxyUrl,
                wizard.SecretKey);
            ConfigPath = configFilePath;
            UpdateStoredManagementSecretKey(effectiveSecretKey);
            AddDiagnosticLine($"[launcher] 配置文件已生成：{configFilePath}");

            if (string.IsNullOrWhiteSpace(wizard.SecretKey))
            {
                AddDiagnosticLine("[launcher] 已生成管理密钥，可在概览中复制。");
            }
            else
            {
                AddDiagnosticLine("[launcher] 已保存管理密钥，可在概览中复制。");
            }
            ShowNotice("已保存配置。可在概览中复制管理密钥。");
        }
        else
        {
            AddDiagnosticLine("[launcher] 已暂停配置，可在概览中继续。");
            ShowNotice("稍后可在概览中继续配置");
        }
    }

    private void LoadSettings()
    {
        _isLoadingSettings = true;
        try
        {
            _settings = _settingsStore.Load();
            ExecutablePath = _settings.ExecutablePath ?? "";
            ConfigPath = _settings.ConfigPath ?? "";
            MinimizeToTrayOnClose = _settings.MinimizeToTrayOnClose;
            AutoStartService = _settings.AutoStartService;
            LaunchOnWindowsStartup = _settings.LaunchLauncherOnWindowsStartup;
            OpenManagementPageAfterStart = _settings.OpenManagementPageAfterStart;
            AutoStartDelaySeconds = _settings.AutoStartDelaySeconds;

            // 不触发 setter 以避免重复保存，直接赋值并应用主题
            _isDarkMode = _settings.UseDarkTheme;
            OnPropertyChanged(nameof(IsDarkMode));
            ApplyTheme(_isDarkMode);
            ApplyStatusPalette();

            _checkForUpdatesOnStartup = _settings.CheckForUpdatesOnStartup;
            OnPropertyChanged(nameof(CheckForUpdatesOnStartup));
            OnPropertyChanged(nameof(CurrentCpaVersionDisplay));
            NotifyManagementSecretKeyChanged();
        }
        finally { _isLoadingSettings = false; }
        if (_settingsStore.RecoveryNotice is { } notice)
        {
            AddDiagnosticLine($"[launcher] {notice}");
            UpdateStatusText = notice;
        }
    }

    private void SaveSettings()
    {
        if (_isLoadingSettings) return;
        try
        {
            _settingsStore.Save(_settings);
        }
        catch (Exception ex)
        {
            AddDiagnosticLine($"[launcher] 保存设置失败：{ex.Message}");
            ShowImportNotice("设置未保存，详情见诊断");
        }
    }

    private void UpdateStoredManagementSecretKey(string? secretKey)
    {
        _settings.ManagementKeyConfigPath = _configPath;
        _settings.ManagementSecretKey = string.IsNullOrWhiteSpace(secretKey) ? null : secretKey.Trim();
        SaveSettings();
        NotifyManagementSecretKeyChanged();
    }

    private void NotifyManagementSecretKeyChanged()
    {
        OnPropertyChanged(nameof(ManagementSecretKeyDisplay));
        OnPropertyChanged(nameof(ManagementSecretKeyToolTip));
        OnPropertyChanged(nameof(EndpointDisplay));
        OnPropertyChanged(nameof(SetupPath));
        OnPropertyChanged(nameof(ListenerDisplay));
        OnPropertyChanged(nameof(HasManagementSecretKey));
        CommandManager.InvalidateRequerySuggested();
    }

    private void NotifyConfigurationInfoChanged()
    {
        OnPropertyChanged(nameof(EndpointDisplay));
        OnPropertyChanged(nameof(SetupPath));
        OnPropertyChanged(nameof(ListenerDisplay));
        OnPropertyChanged(nameof(ConfigurationInfoVisibilityGlyph));
        OnPropertyChanged(nameof(ConfigurationInfoVisibilityToolTip));
        OnPropertyChanged(nameof(ConfigurationVisibilityActionText));
        OnPropertyChanged(nameof(ExecutablePathDisplay));
        OnPropertyChanged(nameof(ExecutablePathToolTip));
        OnPropertyChanged(nameof(ConfigPathDisplay));
        OnPropertyChanged(nameof(ConfigPathToolTip));
        OnPropertyChanged(nameof(ManagementUrlDisplay));
        OnPropertyChanged(nameof(ManagementUrlToolTip));
        OnPropertyChanged(nameof(ProbeUrlDisplay));
        OnPropertyChanged(nameof(ProbeUrlToolTip));
        OnPropertyChanged(nameof(ConfigDirectoryDisplay));
        OnPropertyChanged(nameof(ConfigDirectoryToolTip));
        OnPropertyChanged(nameof(LogDirectoryDisplay));
        OnPropertyChanged(nameof(LogDirectoryToolTip));
        OnPropertyChanged(nameof(AuthDirectoryDisplay));
        OnPropertyChanged(nameof(AuthDirectoryToolTip));
        OnPropertyChanged(nameof(ManagementSecretKeyDisplay));
        OnPropertyChanged(nameof(ManagementSecretKeyToolTip));
    }

    private Task ToggleConfigurationInfoVisibility()
    {
        IsConfigurationInfoHidden = !IsConfigurationInfoHidden;
        return Task.CompletedTask;
    }

    private async Task RefreshAsync(bool forceConfiguration = false)
    {
        if (_isRefreshing)
        {
            _forceConfigurationRefreshPending |= forceConfiguration;
            return;
        }
        _isRefreshing = true;
        try
        {
            InspectConfiguration(forceConfiguration);
            RefreshCredentialSummary(forceConfiguration);
            var revision = _serviceRevision;
            var result = await ProbeServiceAsync();
            if (revision == _serviceRevision && !_forceConfigurationRefreshPending)
                ApplyProbe(result);
        }
        catch (Exception ex)
        {
            AddDiagnosticLine($"[launcher] 刷新状态失败：{ex.Message}");
        }
        finally
        {
            _isRefreshing = false;
            NotifyExperienceState();
            CommandManager.InvalidateRequerySuggested();
        }
        if (_forceConfigurationRefreshPending)
        {
            _forceConfigurationRefreshPending = false;
            await RefreshAsync(forceConfiguration: true);
        }
    }

    private void InspectConfiguration(bool force = false)
    {
        if (string.IsNullOrWhiteSpace(_settings.ExecutablePath) || string.IsNullOrWhiteSpace(_settings.ConfigPath))
        {
            ClearDerivedConfigurationState();
            _lastConfigurationError = null;
            return;
        }

        try
        {
            _runtimeInfo = _configurationCache.Inspect(_settings.ExecutablePath, _settings.ConfigPath, force);
            _lastConfigurationError = null;
            ManagementUrl = _runtimeInfo.ManagementUrl;
            ProbeUrl = _runtimeInfo.ServiceProbeUrl;
            ConfigDirectory = _runtimeInfo.ConfigDirectory;
            LogDirectory = _runtimeInfo.LogDirectory;
            AuthDirectory = _runtimeInfo.AuthDirectory ?? "";
        }
        catch (Exception ex)
        {
            ClearDerivedConfigurationState();
            if (_lastConfigurationError != ex.Message)
                AddDiagnosticLine($"[launcher] 配置检查失败：{ex.Message}");
            _lastConfigurationError = ex.Message;
        }
    }

    private void UpdateProcessInfo()
    {
        ManagedProcessId = _processManager.ManagedProcessId?.ToString() ?? "无";
    }

    private Task<ServiceProbe> ProbeServiceAsync(CancellationToken cancellationToken = default) =>
        ServiceProbe.CheckAsync(_httpClient, _runtimeInfo?.ServiceProbeUrl, cancellationToken);

    private void ApplyProbe(ServiceProbe result)
    {
        _probeResult = result;
        UpdateProcessInfo();
        UpdateStatusDisplay(result.Ready);
        LastCheckedText = $"检查于 {DateTime.Now:HH:mm:ss}";
    }

    private bool CanOpenManagementPage() =>
        _serviceReachable && _runtimeInfo is { ControlPanelDisabled: false } && !string.IsNullOrEmpty(_managementUrl);

    private void UpdateStatusDisplay(bool serviceReachable)
    {
        if (_runtimeInfo == null)
        {
            _currentStatus = LauncherStatus.Unconfigured;
            _statusPalette = NeedsRepair ? StatusPalette.Failed : StatusPalette.Neutral;
            StatusText = NeedsRepair ? "配置待检查" : "未配置";
            StatusDetail = GetUnconfiguredStatusDetail();
            ApplyStatusPalette();
            StatusGlyph = "\uE783";
            FooterStatusText = "等待完成配置";
            return;
        }

        var isManaged = _processManager.IsManagedProcessRunning;
        if (!isManaged) _startupTimedOut = false;
        else if (!serviceReachable && _currentStatus == LauncherStatus.Running) _startupTimedOut = true;

        if (isManaged && serviceReachable)
        {
            _currentStatus = LauncherStatus.Running;
            _statusPalette = StatusPalette.Running;
            StatusText = "运行中";
            StatusDetail = _runtimeInfo.ControlPanelDisabled
                ? "管理页已在配置中关闭"
                : $"由 CPA Dock 管理 · PID {ManagedProcessId}";
            _startupTimedOut = false;
            ApplyStatusPalette();
            StatusGlyph = "\uE73E";
            FooterStatusText = "服务运行正常";
        }
        else if (isManaged && !serviceReachable)
        {
            _currentStatus = LauncherStatus.Starting;
            _statusPalette = StatusPalette.Starting;
            StatusText = _startupTimedOut ? "服务未就绪" : "启动中";
            StatusDetail = _startupTimedOut
                ? "HTTP 检查未通过，请查看诊断"
                : "正在等待 HTTP 响应";
            ApplyStatusPalette();
            StatusGlyph = "\uE895";
            FooterStatusText = _startupTimedOut ? "HTTP 检查未通过" : "服务正在启动";
        }
        else if (!isManaged && serviceReachable)
        {
            _currentStatus = LauncherStatus.Running;
            _statusPalette = StatusPalette.External;
            StatusText = "外部运行";
            StatusDetail = _runtimeInfo.ControlPanelDisabled ? "管理页已关闭，请在原程序中管理" : "地址已有响应，请在原程序中管理";
            ApplyStatusPalette();
            StatusGlyph = "\uE8A7";
            FooterStatusText = "检测到外部 CPA 实例";
        }
        else if (_probeResult.HasResponse)
        {
            _currentStatus = LauncherStatus.AddressInUse;
            _statusPalette = StatusPalette.Failed;
            StatusText = "地址已有响应";
            StatusDetail = $"HTTP {_probeResult.StatusCode} · 请核对端口和服务，避免重复启动";
            FooterStatusText = StatusDetail;
            ApplyStatusPalette();
        }
        else
        {
            var failed = _currentStatus == LauncherStatus.StartFailed;
            _currentStatus = failed ? LauncherStatus.StartFailed : LauncherStatus.Stopped;
            _statusPalette = failed ? StatusPalette.Failed : StatusPalette.Stopped;
            StatusText = failed ? "启动失败" : "已停止";
            if (!failed) StatusDetail = "点击“启动 CPA”开始运行";
            ApplyStatusPalette();
            StatusGlyph = "\uE71A";
            FooterStatusText = failed ? "启动失败，请查看诊断" : "服务已停止";
        }
    }

    private void ApplyStatusPalette()
    {
        var (background, foreground) = (_statusPalette, _isDarkMode) switch
        {
            (StatusPalette.Neutral, false) => ("#E8ECF1", "#201F1E"),
            (StatusPalette.Neutral, true) => ("#243247", "#AEBED1"),
            (StatusPalette.Stopped, false) => ("#EEEEEE", "#424242"),
            (StatusPalette.Stopped, true) => ("#263448", "#AEBED1"),
            (StatusPalette.Running, false) => ("#D1F1E0", "#079748"),
            (StatusPalette.Running, true) => ("#173827", "#4FCB86"),
            (StatusPalette.Starting, false) => ("#FFF2CC", "#784F00"),
            (StatusPalette.Starting, true) => ("#3A2E17", "#E5AE4F"),
            (StatusPalette.External, false) => ("#FFF2CC", "#96500A"),
            (StatusPalette.External, true) => ("#3A2E17", "#F1B65D"),
            (StatusPalette.Failed, false) => ("#FFE2E2", "#A30000"),
            (StatusPalette.Failed, true) => ("#3F2024", "#FF7A7A"),
            _ => ("#E8ECF1", "#201F1E"),
        };

        StatusBackgroundBrush = CreateBrush(background);
        StatusForegroundBrush = CreateBrush(foreground);
    }

    private static SolidColorBrush CreateBrush(string color)
        => new((Color)ColorConverter.ConvertFromString(color));

    private bool CanStart() => _runtimeInfo is not null && !_waitingForStartup && !IsUpdateInProgress
        && !_updateRecoveryBlocked && _settingsStore.CanSave && !_processManager.IsManagedProcessRunning &&
        string.Equals(_runtimeInfo.ExecutablePath, _executablePath, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(_runtimeInfo.ConfigPath, _configPath, StringComparison.OrdinalIgnoreCase) &&
        (_currentStatus == LauncherStatus.Stopped || _currentStatus == LauncherStatus.StartFailed);
    private bool CanStop() => !IsUpdateInProgress && _processManager.IsManagedProcessRunning &&
        _currentStatus != LauncherStatus.Stopping;

    private async Task StartServiceAsync()
    {
        if (_runtimeInfo == null)
        {
            MessageBox.Show("请先配置 CPA 可执行文件和配置文件路径。", "无法启动", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!CanStart()) return;
        _serviceRevision++;
        _probeResult = ServiceProbe.Pending;
        _startupTimedOut = false;
        _currentStatus = LauncherStatus.Starting;
        _statusPalette = StatusPalette.Starting;
        StatusText = "启动中";
        StatusDetail = "等待服务响应";
        FooterStatusText = "服务正在启动";
        ApplyStatusPalette();
        NotifyExperienceState();

        var result = await _processManager.StartAsync(_settings.ExecutablePath!, _settings.ConfigPath!);

        if (!result.Success)
        {
            _startupProcessExited = false;
            _currentStatus = LauncherStatus.StartFailed;
            _statusPalette = StatusPalette.Failed;
            StatusText = "启动失败";
            StatusDetail = result.Message;
            ApplyStatusPalette();
            StatusGlyph = "\uE783";
            FooterStatusText = "启动失败";
            AddDiagnosticLine($"[launcher] {result.Message}");
            NotifyExperienceState();
            MessageBox.Show(result.Message, "启动失败", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        var ready = await WaitForServiceReadyAsync();

        if (ready && _settings.OpenManagementPageAfterStart && CanOpenManagementPage())
        {
            OpenManagementPage();
        }
    }

    private async Task<bool> WaitForServiceReadyAsync()
    {
        var revision = ++_serviceRevision;
        _waitingForStartup = true;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try
        {
            while (!deadline.IsCancellationRequested && revision == _serviceRevision)
            {
                var probe = _processManager.IsManagedProcessRunning
                    ? await ProbeServiceAsync(deadline.Token) : ServiceProbe.Pending;
                if (revision != _serviceRevision) return false;
                if (!_processManager.IsManagedProcessRunning)
                {
                    _currentStatus = LauncherStatus.StartFailed;
                    _startupProcessExited = true;
                    StatusDetail = "进程已退出，请查看诊断";
                    AddDiagnosticLine("[launcher] 启动失败，CPA 在就绪前退出。");
                    ApplyProbe(ServiceProbe.Pending);
                    return false;
                }
                if (deadline.IsCancellationRequested) break;
                ApplyProbe(probe);
                if (probe.Ready) return true;
                NotifyExperienceState();
                try { await Task.Delay(500, deadline.Token); }
                catch (OperationCanceledException) { break; }
            }
            if (revision != _serviceRevision) return false;
            _startupTimedOut = true;
            AddDiagnosticLine("[launcher] 等待服务就绪超时（15 秒），请检查配置和诊断日志。");
            ApplyProbe(new ServiceProbe(false, "就绪检查超时"));
            return false;
        }
        finally
        {
            if (revision == _serviceRevision) _waitingForStartup = false;
            NotifyExperienceState();
            CommandManager.InvalidateRequerySuggested();
        }
    }

    private async Task ConfirmStopServiceAsync()
    {
        if (!CanStop() || Application.Current?.MainWindow is null) return;
        var pid = _processManager.ManagedProcessId;
        var answer = MessageBox.Show(
            "当前请求会中断。CPA Dock 将保持打开，你可以随时在概览中重新启动服务。",
            "停止 CPA 服务？", MessageBoxButton.YesNo, MessageBoxImage.Warning,
            "停止服务", "取消", destructive: true);
        if (answer != MessageBoxResult.Yes || !CanStop() || _processManager.ManagedProcessId != pid) return;
        await StopServiceAsync();
        if (_processManager.IsManagedProcessRunning) ShowNotice("服务未停止，请查看诊断");
    }

    private async Task StopServiceAsync()
    {
        if (!_processManager.IsManagedProcessRunning) return;
        _currentStatus = LauncherStatus.Stopping;
        _statusPalette = StatusPalette.Starting;
        StatusText = "停止中";
        StatusDetail = "正在停止";
        FooterStatusText = "正在停止 CPA";
        _serviceRevision++;
        _waitingForStartup = false;
        _probeResult = ServiceProbe.Pending;
        ApplyStatusPalette();
        NotifyExperienceState();

        var result = await _processManager.StopAsync();
        AddDiagnosticLine($"[launcher] {result.Message}");
        await RefreshAsync(forceConfiguration: true);
    }

    private void OpenManagementPage()
    {
        if (!CanOpenManagementPage()) return;
        try
        {
            Process.Start(new ProcessStartInfo(_managementUrl) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show($"无法打开管理页：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void OpenRepositoryPage()
    {
        OpenUrl($"https://github.com/{LauncherGitHubRepo}", "仓库");
    }

    private void OpenCpaRepositoryPage()
    {
        OpenUrl($"https://github.com/{_settings.CpaGitHubRepo}", "CPA 源项目");
    }

    private void OpenUrl(string url, string title)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show($"无法打开{title}：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void OpenLogsDirectory()
    {
        if (string.IsNullOrEmpty(_logDirectory)) return;
        try
        {
            Process.Start(new ProcessStartInfo(_logDirectory) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show($"无法打开日志目录：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    // --- Update logic ---

    private bool CanRunUpdateCommand()
    {
        return !_waitingForStartup && _currentStatus != LauncherStatus.Stopping && !_isUpdateInProgress && !_isLauncherUpdateInProgress && !_updateRecoveryBlocked && _settingsStore.CanSave;
    }

    private async Task CheckAllUpdatesAsync()
    {
        await CheckForUpdateAsync();
        await CheckLauncherUpdateAsync();
    }

    private async Task CheckLauncherUpdateAsync()
    {
        if (_pendingLauncherUpdateInfo is not null
            && _launcherUpdateStatusText.StartsWith("发现新版本", StringComparison.Ordinal))
        {
            await PromptAndPerformLauncherHotUpdateAsync(_pendingLauncherUpdateInfo);
            return;
        }

        _pendingLauncherUpdateInfo = null;
        OnPropertyChanged(nameof(LauncherUpdateActionText));
        LauncherUpdateStatusText = "正在检查启动器更新...";
        AddDiagnosticLine("[launcher] 正在检查 CPA Dock 更新...");

        var currentVersion = GetLauncherVersion();
        var updateCheck = await _updateService.CheckForUpdateAsync(
            LauncherGitHubRepo,
            currentVersion,
            requireWindowsAsset: true,
            productName: "CPA Dock",
            assetNamePredicate: IsLauncherWindowsPackageAsset,
            assetDescription: "CPA Dock win-x64 self-contained 更新包");

        if (updateCheck.Status == CpaUpdateCheckStatus.UpToDate)
        {
            _pendingLauncherUpdateInfo = null;
            OnPropertyChanged(nameof(LauncherUpdateActionText));
            LauncherUpdateStatusText = $"已是最新版本：{updateCheck.LatestTagName}";
            AddDiagnosticLine($"[launcher] CPA Dock 已是最新版本：{updateCheck.LatestTagName}。");
            return;
        }

        if (updateCheck.Status == CpaUpdateCheckStatus.CheckFailed || updateCheck.UpdateInfo is null)
        {
            _pendingLauncherUpdateInfo = null;
            OnPropertyChanged(nameof(LauncherUpdateActionText));
            LauncherUpdateStatusText = "检查失败";
            AddDiagnosticLine($"[launcher] {updateCheck.FailureReason ?? "检查 CPA Dock 更新失败。"}");
            MessageBox.Show(
                updateCheck.FailureReason ?? "检查 CPA Dock 更新失败。",
                "检查启动器更新失败",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        var info = updateCheck.UpdateInfo;
        _pendingLauncherUpdateInfo = info;
        LauncherUpdateStatusText = $"发现新版本：{info.TagName}";
        OnPropertyChanged(nameof(LauncherUpdateActionText));
        AddDiagnosticLine($"[launcher] 发现 CPA Dock 新版本：{info.TagName}");

        await PromptAndPerformLauncherHotUpdateAsync(info);
    }

    private async Task PromptAndPerformLauncherHotUpdateAsync(CpaUpdateInfo info)
    {
        var answer = MessageBox.Show(
            "安装完成后，CPA Dock 会重新打开。正在运行的 CPA 服务会继续处理请求。",
            "更新并重启 CPA Dock？", MessageBoxButton.YesNo, MessageBoxImage.Question, "更新并重启", "稍后",
            details: [("启动器版本", $"{LauncherCurrentVersionDisplay}  →  {info.TagName}")], focusCancel: false);

        if (answer == MessageBoxResult.Yes && CanRunUpdateCommand())
        {
            await PerformLauncherHotUpdateAsync(info);
        }
    }

    private async Task PerformLauncherHotUpdateAsync(CpaUpdateInfo info)
    {
        IsLauncherUpdateInProgress = true;
        LauncherUpdateProgress = 0;
        LauncherUpdateStatusText = "正在下载启动器更新...";
        AddDiagnosticLine($"[launcher] 正在下载 CPA Dock {info.TagName} 更新包...");

        var progress = new Progress<(long downloaded, long total)>(p =>
        {
            if (p.total > 0)
            {
                LauncherUpdateProgress = (int)(p.downloaded * 100 / p.total);
                LauncherUpdateStatusText =
                    $"正在下载启动器更新... {p.downloaded / 1024.0 / 1024.0:F1} / {p.total / 1024.0 / 1024.0:F1} MB";
                return;
            }

            LauncherUpdateStatusText = $"正在下载启动器更新... {p.downloaded / 1024.0 / 1024.0:F1} MB";
        });

        var launcherExecutablePath = LauncherExecutablePathResolver.ResolveCurrentProcessPath();
        var preparation = await _launcherHotUpdateService.PrepareHotUpdateAsync(info, launcherExecutablePath, progress);

        if (!preparation.Success || preparation.Package is null)
        {
            IsLauncherUpdateInProgress = false;
            LauncherUpdateStatusText = "更新失败";
            AddDiagnosticLine($"[launcher] {preparation.Message}");
            ShowUpdateFailure(preparation.Message);
            return;
        }

        LauncherUpdateStatusText = "正在启动热更新...";
        AddDiagnosticLine("[launcher] 更新包已准备完成，正在启动热更新辅助进程。");

        var startResult = _launcherHotUpdateService.StartHotUpdate(preparation.Package);
        if (!startResult.Success)
        {
            IsLauncherUpdateInProgress = false;
            LauncherUpdateStatusText = "更新失败";
            AddDiagnosticLine($"[launcher] {startResult.Message}");
            ShowUpdateFailure(startResult.Message);
            return;
        }

        _pendingLauncherUpdateInfo = null;
        LauncherUpdateStatusText = "正在重启以完成热更新...";
        AddDiagnosticLine($"[launcher] CPA Dock {info.TagName} 热更新已就绪，启动器即将重启。");
        ShutdownForLauncherHotUpdate();
    }

    private void ShutdownForLauncherHotUpdate()
    {
        _refreshTimer.Stop();
        _processManager.Dispose();

        if (Application.Current?.MainWindow is Views.MainWindow mainWindow)
        {
            mainWindow.MarkExiting();
        }

        Application.Current?.Shutdown();
    }

    private async Task CheckForUpdateSilentAsync()
    {
        UpdateStatusText = "正在检查 CPA 更新...";
        AddDiagnosticLine("[launcher] 正在检查 CPA 更新...");

        var currentVersion = ResolveCurrentCpaVersionForUpdateCheck();
        if (currentVersion is null)
        {
            await HandleUnknownCurrentVersionAsync(showMessageBox: false);
            return;
        }

        var updateCheck = await _updateService.CheckForUpdateAsync(_settings.CpaGitHubRepo, currentVersion);
        if (updateCheck.Status == CpaUpdateCheckStatus.UpToDate)
        {
            UpdateStatusText = $"已是最新版本：{updateCheck.LatestTagName}";
            AddDiagnosticLine($"[launcher] CPA 已是最新版本：{updateCheck.LatestTagName}。");
            return;
        }

        if (updateCheck.Status == CpaUpdateCheckStatus.CheckFailed || updateCheck.UpdateInfo is null)
        {
            UpdateStatusText = "";
            AddDiagnosticLine($"[launcher] {updateCheck.FailureReason ?? "检查更新失败。"}");
            return;
        }

        var info = updateCheck.UpdateInfo;

        UpdateStatusText = $"发现新版本：{info.TagName}";
        AddDiagnosticLine($"[launcher] 发现 CPA 新版本：{info.TagName}（{info.AssetSize / 1024.0 / 1024.0:F1} MB）");

        await PromptAndPerformUpdateAsync(info);
    }

    private async Task CheckForUpdateAsync()
    {
        if (!LauncherSetupDecider.HasInstalledExecutable(_settings))
        {
            MessageBox.Show("未找到 CPA 程序，请安装 CPA 或重新选择程序路径。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        UpdateStatusText = "正在检查 CPA 更新...";
        AddDiagnosticLine("[launcher] 正在检查 CPA 更新...");

        var currentVersion = ResolveCurrentCpaVersionForUpdateCheck();
        if (currentVersion is null)
        {
            await HandleUnknownCurrentVersionAsync(showMessageBox: true);
            return;
        }

        var updateCheck = await _updateService.CheckForUpdateAsync(_settings.CpaGitHubRepo, currentVersion);
        if (updateCheck.Status == CpaUpdateCheckStatus.UpToDate)
        {
            UpdateStatusText = $"已是最新版本：{updateCheck.LatestTagName}";
            AddDiagnosticLine($"[launcher] CPA 已是最新版本：{updateCheck.LatestTagName}。");
            return;
        }

        if (updateCheck.Status == CpaUpdateCheckStatus.CheckFailed || updateCheck.UpdateInfo is null)
        {
            UpdateStatusText = "";
            AddDiagnosticLine($"[launcher] {updateCheck.FailureReason ?? "检查更新失败。"}");
            MessageBox.Show(
                updateCheck.FailureReason ?? "检查更新失败。",
                "检查更新失败",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        var info = updateCheck.UpdateInfo;

        UpdateStatusText = $"发现新版本：{info.TagName}";
        AddDiagnosticLine($"[launcher] 发现 CPA 新版本：{info.TagName}（{info.AssetSize / 1024.0 / 1024.0:F1} MB）");

        await PromptAndPerformUpdateAsync(info);
    }

    private void SaveCpaVersion(string? version)
    {
        _settings.LastInstalledCpaVersion = version;
        _settingsStore.Save(_settings);
        OnPropertyChanged(nameof(CurrentCpaVersionDisplay));
    }

    private async Task PromptAndPerformUpdateAsync(CpaUpdateInfo info)
    {
        if (!CanRunUpdateCommand() || Application.Current?.MainWindow is not { IsVisible: true }) return;
        var running = _processManager.IsManagedProcessRunning;
        if (!running && _probeResult.HasResponse)
        {
            ShowNotice("服务地址已有响应，请先停止未托管的服务");
            return;
        }
        var answer = MessageBox.Show(running
                ? "更新会重启 CPA，当前请求可能中断。建议等请求结束后再继续。新版启动检查未通过时，会尝试恢复旧版。"
                : "CPA Dock 会短暂启动新版 CPA。确认服务可以响应后，会再次停止服务。",
            running ? "更新 CLIProxyAPI？" : "更新已停止的 CPA 服务？",
            MessageBoxButton.YesNo, MessageBoxImage.Question, running ? "更新并重启服务" : "更新并检查", "稍后",
            details: [("服务版本", $"{CurrentCpaVersionDisplay}  →  {info.TagName}")]);
        if (answer != MessageBoxResult.Yes) return;
        if (running != _processManager.IsManagedProcessRunning)
        {
            ShowNotice("服务状态已变化，请重新检查更新");
            return;
        }
        await PerformUpdateAsync(info);
    }

    private void ShowUpdateFailure(string reason, string? recoveryDirectory = null)
    {
        var mismatch = reason.Contains("SHA256 校验失败", StringComparison.OrdinalIgnoreCase);
        var recovering = !string.IsNullOrWhiteSpace(recoveryDirectory);
        var title = recovering ? "旧版尚未恢复" : mismatch ? "更新包校验失败" : "更新未完成";
        var message = recovering
            ? "请保留下方目录和诊断日志，先核对程序文件及运行中的进程。恢复完成前，请勿再次更新。"
            : mismatch ? "下载文件的 SHA-256 与发布值不一致。更新已停止，当前版本未更改。请重新下载后再试。"
            : DiagnosticLogRedactor.Redact(reason, _settings.ManagementSecretKey);
        if (Application.Current?.MainWindow is not { IsVisible: true })
        {
            ShowNotice($"{title}，请查看诊断");
            return;
        }
        var answer = MessageBox.Show(message, title, MessageBoxButton.YesNo, MessageBoxImage.Warning,
            "查看诊断", recovering ? "关闭" : "返回设置",
            details: recovering ? [("恢复目录", FormatConfigurationValue(recoveryDirectory!))] : null,
            focusCancel: false, monospace: recovering);
        if (answer == MessageBoxResult.Yes) SelectedPage = 1;
        else if (!recovering) OpenSettingsPage(2);
    }

    private async Task PerformUpdateAsync(CpaUpdateInfo info)
    {
        if (!CanRunUpdateCommand()) return;
        if (_runtimeInfo is null)
        {
            MessageBox.Show("请先在设置中选好程序和配置文件，更新后需要启动 CPA 进行检查。", "无法更新", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var installation = _runtimeInfo;
        if (!_processManager.IsManagedProcessRunning && (await ProbeServiceAsync()).HasResponse)
        {
            MessageBox.Show("服务地址已有响应，请先确认并停止占用该地址的服务。", "无法更新", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (!CanRunUpdateCommand() || _runtimeInfo is null || installation.ServiceProbeUrl != _runtimeInfo.ServiceProbeUrl ||
            !string.Equals(installation.ExecutablePath, _executablePath, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(installation.ConfigPath, _configPath, StringComparison.OrdinalIgnoreCase))
        {
            UpdateStatusText = "服务状态或配置已变化，请重新检查更新";
            return;
        }
        UpdateProgress = 0;
        IsUpdateInProgress = true;
        var target = installation.ExecutablePath;
        var config = installation.ConfigPath;
        var wasRunning = _processManager.IsManagedProcessRunning;
        CpaUpdateTransaction? transaction = null;
        var downloading = true;
        try
        {
            UpdateStatusText = "正在下载更新";
            var progress = new Progress<(long downloaded, long total)>(p =>
            {
                if (!downloading) return;
                if (p.total > 0) UpdateProgress = (int)(p.downloaded * 100 / p.total);
                UpdateStatusText = $"正在下载更新 · {p.downloaded / 1024.0 / 1024.0:F1} MB";
            });
            var prepared = await _updateService.PrepareUpdateAsync(info, target,
                _settings.LastInstalledCpaVersion, wasRunning, progress);
            downloading = false;
            if (!prepared.Success) throw new IOException(prepared.Message);
            transaction = prepared.Transaction!;
            UpdateStatusText = "正在验证新版";
            await CpaUpdateCoordinator.ApplyAsync(transaction,
                async () =>
                {
                    var stopped = await _processManager.StopAsync();
                    if (!stopped.Success) throw new IOException(stopped.Message);
                },
                async isNewVersion =>
                {
                    _startupTimedOut = false;
                    _currentStatus = LauncherStatus.Starting;
                    _probeResult = ServiceProbe.Pending;
                    var started = await _processManager.StartAsync(target, config);
                    if (!started.Success) throw new IOException(started.Message);
                    if (isNewVersion)
                        transaction.RecordProcess(_processManager.ManagedProcessId ?? throw new IOException("新版 CPA 已退出。"));
                },
                WaitForServiceReadyAsync, SaveCpaVersion);
            UpdateStatusText = $"已更新到 {info.TagName}";
            AddDiagnosticLine($"[launcher] CPA {info.TagName} 已通过启动检查，更新完成。");
        }
        catch (Exception ex)
        {
            UpdateStatusText = "更新未完成";
            AddDiagnosticLine($"[launcher] {ex.Message}");
            // A remaining journal must be recovered before another start or update.
            if (transaction is not null && Directory.Exists(transaction.DirectoryPath))
            {
                _updateRecoveryBlocked = true;
                OnPropertyChanged(nameof(CanEditSettings));
            }
            ShowUpdateFailure(ex.Message, _updateRecoveryBlocked ? transaction?.DirectoryPath : null);
        }
        finally
        {
            downloading = false;
            IsUpdateInProgress = false;
            OnPropertyChanged(nameof(UpdateProgressVisibility));
            await RefreshAsync(forceConfiguration: true);
        }
    }

    private async Task HandleUnknownCurrentVersionAsync(bool showMessageBox)
    {
        var latestCheck = await _updateService.CheckForUpdateAsync(_settings.CpaGitHubRepo, currentVersion: null);
        UpdateStatusText = "";

        if (latestCheck.Status == CpaUpdateCheckStatus.UpdateAvailable && latestCheck.UpdateInfo is not null)
        {
            var message = $"当前 CPA 版本未识别，最新版本为 {latestCheck.UpdateInfo.TagName}。";
            AddDiagnosticLine($"[launcher] {message}");

            if (showMessageBox)
            {
                MessageBox.Show(
                    $"{message}\n请确认当前版本后更新，或通过启动器重新安装 CPA。",
                    "检查更新",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }

            return;
        }

        var failureMessage = latestCheck.FailureReason ?? "当前 CPA 版本未识别，获取最新版本失败。";
        AddDiagnosticLine($"[launcher] {failureMessage}");

        if (showMessageBox)
        {
            MessageBox.Show(
                failureMessage,
                "检查更新失败",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private string? ResolveCurrentCpaVersionForUpdateCheck()
    {
        var configuredVersion = NormalizeVersionString(_settings.LastInstalledCpaVersion);
        if (!string.IsNullOrWhiteSpace(configuredVersion))
        {
            return configuredVersion;
        }

        if (string.IsNullOrWhiteSpace(_settings.ExecutablePath) || !File.Exists(_settings.ExecutablePath))
        {
            return null;
        }

        try
        {
            var fileVersionInfo = FileVersionInfo.GetVersionInfo(_settings.ExecutablePath);
            return NormalizeVersionString(fileVersionInfo.ProductVersion)
                ?? NormalizeVersionString(fileVersionInfo.FileVersion);
        }
        catch
        {
            return null;
        }
    }

    private static string? GetLauncherVersion()
    {
        var assembly = Assembly.GetExecutingAssembly();
        var informationalVersion = assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion;

        return NormalizeVersionString(informationalVersion)
            ?? NormalizeVersionString(assembly.GetName().Version?.ToString());
    }

    private static string? NormalizeVersionString(string? rawVersion)
    {
        if (string.IsNullOrWhiteSpace(rawVersion))
        {
            return null;
        }

        var trimmed = rawVersion.Trim();
        if (Version.TryParse(trimmed.TrimStart('v'), out _))
        {
            return trimmed;
        }

        var simplified = trimmed.Split(['+', '-', ' '], 2, StringSplitOptions.RemoveEmptyEntries)[0];
        return Version.TryParse(simplified.TrimStart('v'), out _) ? simplified : null;
    }

    private static bool IsLauncherWindowsPackageAsset(string name)
    {
        return (name.StartsWith("CPA-Dock-", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("CPALauncher-", StringComparison.OrdinalIgnoreCase))
               && name.Contains("win-x64", StringComparison.OrdinalIgnoreCase)
               && name.Contains("self-contained", StringComparison.OrdinalIgnoreCase)
               && name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);
    }

    private static Brush ResolveUpdateStateBrush(string statusText)
    {
        if (statusText.StartsWith("已是最新版本", StringComparison.Ordinal)
            || statusText.StartsWith("已更新到", StringComparison.Ordinal))
        {
            return new SolidColorBrush(Color.FromRgb(68, 163, 110));
        }

        if (statusText.Contains("失败", StringComparison.Ordinal))
        {
            return new SolidColorBrush(Color.FromRgb(210, 75, 75));
        }

        if (statusText.StartsWith("发现新版本", StringComparison.Ordinal))
        {
            return new SolidColorBrush(Color.FromRgb(221, 138, 31));
        }

        if (statusText.StartsWith("正在", StringComparison.Ordinal))
        {
            return new SolidColorBrush(Color.FromRgb(64, 132, 196));
        }

        return new SolidColorBrush(Color.FromRgb(112, 128, 146));
    }

    private static string FormatVersionForDisplay(string? version)
    {
        if (string.IsNullOrWhiteSpace(version))
        {
            return "未知";
        }

        return version.StartsWith('v') ? version : $"v{version}";
    }

    // --- File browsing ---

    private bool CanSwitchInstallation() => CanEditSettings && !_processManager.IsManagedProcessRunning && !_waitingForStartup;

    private Task BrowseExecutable()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "可执行文件 (*.exe)|*.exe|所有文件 (*.*)|*.*",
            Title = "选择 cli-proxy-api.exe"
        };

        if (dialog.ShowDialog(Application.Current.MainWindow) == true)
        {
            if (!CanSwitchInstallation()) return Task.CompletedTask;
            DraftExecutablePath = dialog.FileName;
        }

        return Task.CompletedTask;
    }

    private Task BrowseConfig()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "YAML 配置文件 (*.yaml;*.yml)|*.yaml;*.yml|所有文件 (*.*)|*.*",
            Title = "选择 config.yaml"
        };

        if (dialog.ShowDialog(Application.Current.MainWindow) == true)
        {
            if (!CanSwitchInstallation()) return Task.CompletedTask;
            DraftConfigPath = dialog.FileName;
        }

        return Task.CompletedTask;
    }

    private Task OpenExecutableDirectory()
    {
        if (string.IsNullOrEmpty(_executablePath)) return Task.CompletedTask;
        try
        {
            var dir = Path.GetDirectoryName(_executablePath);
            if (!string.IsNullOrEmpty(dir))
                Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show($"无法打开目录：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        return Task.CompletedTask;
    }

    private Task OpenConfigDirectory()
    {
        if (string.IsNullOrEmpty(_configPath)) return Task.CompletedTask;
        try
        {
            var dir = Path.GetDirectoryName(_configPath);
            if (!string.IsNullOrEmpty(dir))
                Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show($"无法打开目录：{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        return Task.CompletedTask;
    }

    // --- Log operations ---

    private Task CopyLogs()
    {
        CopyText(string.Join(Environment.NewLine, PrepareLogsForSharing(DiagnosticLines)),
            $"已复制全部 {DiagnosticLines.Count} 行。分享前请复核内容。");
        return Task.CompletedTask;
    }

    private Task CopyManagementSecretKey()
    {
        while (HasManagementSecretKey)
        {
            try
            {
                Clipboard.SetText(_settings.ManagementSecretKey!);
                ShowNotice("已复制管理密钥，请勿分享。");
                break;
            }
            catch (Exception)
            {
                if (Application.Current?.MainWindow is null || MessageBox.Show(
                    "暂时无法写入剪贴板。请稍后重试，或检查其他程序是否正在使用剪贴板。",
                    "未能复制管理密钥", MessageBoxButton.YesNo, MessageBoxImage.Warning, "重新复制", "取消",
                    focusCancel: false) != MessageBoxResult.Yes) break;
            }
        }
        return Task.CompletedTask;
    }

    private Task ExportLogs()
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "文本文件 (*.txt)|*.txt|所有文件 (*.*)|*.*",
            FileName = $"cpa-dock-log-{DateTime.Now:yyyyMMdd-HHmmss}.txt"
        };

        if (dialog.ShowDialog(Application.Current.MainWindow) == true)
        {
            try
            {
                File.WriteAllLines(dialog.FileName, PrepareLogsForSharing(DiagnosticLines));
                ShowNotice($"已导出全部 {DiagnosticLines.Count} 行。分享前请复核内容。");
            }
            catch (Exception ex)
            {
                AddDiagnosticLine($"[launcher] 导出日志失败：{ex.Message}");
                ShowNotice("导出失败，请检查文件权限或更换保存位置");
            }
        }

        return Task.CompletedTask;
    }

    private Task ClearLogs()
    {
        if (DiagnosticLines.Count == 0 || Application.Current?.MainWindow is null) return Task.CompletedTask;
        var answer = MessageBox.Show(
            "这会清空启动器中保留的全部日志，包括筛选后看不到的行。磁盘上的日志文件会保留。",
            $"清空这 {DiagnosticLines.Count} 行日志？", MessageBoxButton.YesNo, MessageBoxImage.Warning,
            "清空全部日志", "取消", destructive: true);
        if (answer != MessageBoxResult.Yes) return Task.CompletedTask;
        _pendingOutput.Clear();
        DiagnosticLines.Clear();
        LatestActivityText = "无";
        _processManager.ClearRecentOutput();
        return Task.CompletedTask;
    }

    public void PreviewTokenDrop(IReadOnlyList<string> filePaths)
    {
        var result = _tokenDropEvaluator.Evaluate(_authDirectory, filePaths);

        IsTokenDropOverlayVisible = true;
        IsTokenDropValid = result.IsValid;
        TokenDropTitle = result.Title;
        TokenDropSubtitle = result.Subtitle;
        TokenDropAccentBrush = result.IsValid
            ? new SolidColorBrush(Color.FromRgb(34, 197, 94))
            : new SolidColorBrush(Color.FromRgb(239, 68, 68));
    }

    public void ClearTokenDropPreview()
    {
        IsTokenDropOverlayVisible = false;
        IsTokenDropValid = false;
        TokenDropTitle = "";
        TokenDropSubtitle = "";
        TokenDropAccentBrush = new SolidColorBrush(Color.FromRgb(99, 102, 241));
    }

    public Task ImportDroppedTokensAsync(IReadOnlyList<string> filePaths)
    {
        return ImportDroppedTokensCoreAsync(filePaths);
    }

    public void ImportDroppedTokens(IReadOnlyList<string> filePaths)
    {
        _ = ImportDroppedTokensAsync(filePaths);
    }

    private async Task ImportDroppedTokensCoreAsync(IReadOnlyList<string> filePaths)
    {
        if (IsUpdateInProgress || IsLauncherUpdateInProgress || _updateRecoveryBlocked) return;
        ClearTokenDropPreview();
        var evaluation = _tokenDropEvaluator.Evaluate(_authDirectory, filePaths);
        if (evaluation.IsValid)
        {
            var directory = _authDirectory;
            var candidates = filePaths
                .Where(path => !string.Equals(Path.GetFullPath(path),
                    Path.GetFullPath(Path.Combine(directory, Path.GetFileName(path))), StringComparison.OrdinalIgnoreCase))
                .Select(path => Path.GetFileName(path)!).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            string[] FindConflicts() => candidates.Where(name => File.Exists(Path.Combine(directory, name))).ToArray();
            var overwritten = FindConflicts();
            var restarting = IsManagedServiceRunningForActivation();
            if (candidates.Length > 0 && (restarting || overwritten.Length > 0))
            {
                var pid = _processManager.ManagedProcessId;
                if (Application.Current?.MainWindow is null ||
                    !ConfirmTokenImport(directory, candidates.Length, overwritten, restarting)) return;
                // The modal runs a nested dispatcher. A refresh can change the service or target in the meantime.
                if (IsUpdateInProgress || IsLauncherUpdateInProgress || _updateRecoveryBlocked ||
                    !string.Equals(directory, _authDirectory, StringComparison.OrdinalIgnoreCase) ||
                    pid != _processManager.ManagedProcessId || restarting != IsManagedServiceRunningForActivation() ||
                    !overwritten.SequenceEqual(FindConflicts(), StringComparer.OrdinalIgnoreCase))
                {
                    ShowNotice("服务状态或目标文件已变化，请重新导入");
                    return;
                }
            }
        }

        var result = _tokenImportService.ImportJsonFiles(_authDirectory, filePaths);
        RefreshCredentialSummary(force: true);

        ClearTokenDropPreview();

        if (result.Status != TokenImportStatus.Rejected)
        {
            AddDiagnosticLine($"[token] 目标目录：{_authDirectory}");
            if (!string.IsNullOrWhiteSpace(result.SummaryMessage))
            {
                AddDiagnosticLine($"[token] {result.SummaryMessage}");
            }
        }

        if (result.OverwrittenFiles.Count > 0)
        {
            AddDiagnosticLine($"[token] 已覆盖同名凭证：{string.Join("、", result.OverwrittenFiles)}");
        }

        foreach (var error in result.Errors)
        {
            AddDiagnosticLine($"[token] 导入凭证失败：{error}");
        }

        if (result.Status is TokenImportStatus.Failed or TokenImportStatus.Rejected)
        {
            var reason = result.Errors.FirstOrDefault() ?? result.SummaryMessage;
            if (Application.Current?.MainWindow is not { IsVisible: true } owner)
            {
                ShowImportNotice(reason);
                return;
            }
            var title = filePaths.Count == 1 ? $"无法导入 {Path.GetFileName(filePaths[0])}" : "未能导入凭证";
            if (reason.Contains("凭证内容必须是 JSON 对象", StringComparison.Ordinal))
                reason = "请选择以对象开头的 JSON 文件，扩展名需为 .json。";
            var answer = MessageBox.Show(DiagnosticLogRedactor.Redact(reason, _settings.ManagementSecretKey),
                title, MessageBoxButton.YesNo, MessageBoxImage.Warning, "重新选择…", "取消", focusCancel: false);
            // Let the original file-picker command finish before invoking it again.
            if (answer == MessageBoxResult.Yes)
                _ = owner.Dispatcher.InvokeAsync(() => ImportCredentialsCommand.Execute(null), DispatcherPriority.Background);
            return;
        }

        ShowImportNotice(BuildImportNoticeText(result));
        await HandleTokenImportActivationAsync(result);
        if (result.Status == TokenImportStatus.PartiallySucceeded && ImportNoticeText != ImportRestartFailedNotice)
            ShowNotice($"已导入 {result.ImportedCount} 个，{result.FailedCount} 个失败。请查看诊断。");
    }

    private bool ConfirmTokenImport(string directory, int count, string[] overwritten, bool restarting)
    {
        var details = new List<(string Label, string Value)>
        {
            (restarting ? "导入到" : "目标目录", FormatConfigurationValue(directory))
        };
        var message = "";
        if (overwritten.Length > 0)
        {
            message = $"将备份并覆盖 {overwritten.Length} 个同名文件。";
            details.Add(("将覆盖", string.Join(Environment.NewLine, overwritten)));
            details.Add(("备份为", string.Join(Environment.NewLine, overwritten.Select(name => name + ".bak"))));
        }
        message += restarting ? "重启可能中断当前请求。" : IsExternallyRunningForActivation()
            ? "请在原程序中重启 CPA 以加载新凭证。" : "新凭证在下次启动 CPA 时生效。";
        var answer = MessageBox.Show(message, restarting ? $"导入 {count} 个凭证文件并重启 CPA？" : "覆盖同名凭证？",
            MessageBoxButton.YesNo, MessageBoxImage.Question, restarting ? "导入并重启" : "覆盖并导入", "取消",
            details: details, monospace: true);
        return answer == MessageBoxResult.Yes;
    }

    // --- Events ---

    private void OnProcessOutput(object? sender, string line)
    {
        QueueProcessOutput(line);
    }

    private void OnProcessExited(object? sender, int exitCode)
    {
        Application.Current?.Dispatcher.InvokeAsync(async () =>
        {
            if (!_waitingForStartup && _currentStatus != LauncherStatus.Stopping && !_processManager.IsManagedProcessRunning)
                await RefreshAsync(forceConfiguration: true);
        });
    }

    private void AddDiagnosticLine(string line)
    {
        line = DiagnosticLogRedactor.MaskManagementKey(line, _settings.ManagementSecretKey);
        if (line.StartsWith("[launcher] ", StringComparison.Ordinal))
            line = $"[{DateTime.Now:HH:mm:ss}] launcher | {line[11..]}";
        LatestActivityText = line;
        DiagnosticLines.Add(line);
        while (DiagnosticLines.Count > 400)
            DiagnosticLines.RemoveAt(0);
    }

    private void ClearDerivedConfigurationState()
    {
        _runtimeInfo = null;
        ManagementUrl = "";
        ProbeUrl = "";
        ConfigDirectory = "";
        LogDirectory = "";
        AuthDirectory = "";
    }

    private void ShowNotice(string text) => ShowImportNotice(text);

    private void ShowImportNotice(string text)
    {
        ImportNoticeText = text;
        IsImportNoticeVisible = true;
        _importNoticeTimer.Stop();
        _importNoticeTimer.Start();
    }

    private void HideImportNotice()
    {
        _importNoticeTimer.Stop();
        IsImportNoticeVisible = false;
        ImportNoticeText = "";
    }

    private static string BuildImportNoticeText(TokenImportResult result)
    {
        if (result.OverwrittenFiles.Count == 0)
        {
            return result.SummaryMessage;
        }

        return string.IsNullOrWhiteSpace(result.SummaryMessage)
            ? $"已覆盖同名凭证：{string.Join("、", result.OverwrittenFiles)}。"
            : $"{result.SummaryMessage}（已覆盖同名凭证：{string.Join("、", result.OverwrittenFiles)}）";
    }

    protected virtual async Task HandleTokenImportActivationAsync(TokenImportResult result)
    {
        if (!ShouldActivateImportedTokens(result))
        {
            return;
        }

        if (IsManagedServiceRunningForActivation())
        {
            AddDiagnosticLine("[launcher] 检测到当前 CPA 由启动器托管，正在自动重启以使凭证生效");
            ShowImportNotice(ImportRestartingNotice);

            var restartSucceeded = await RestartManagedServiceAfterTokenImportAsync();
            if (restartSucceeded)
            {
                AddDiagnosticLine("[launcher] 凭证导入后自动重启完成");
                ShowImportNotice(ImportRestartedNotice);
            }
            else
            {
                AddDiagnosticLine("[launcher] 凭证导入后自动重启失败，请手动重启 CPA");
                ShowImportNotice(ImportRestartFailedNotice);
                if (Application.Current?.MainWindow is { IsVisible: true })
                {
                    var saved = result.FailedCount == 0 ? $"{result.ImportedCount} 个文件已保存，无需重新导入。"
                        : $"已保存 {result.ImportedCount} 个文件，{result.FailedCount} 个导入失败。";
                    var answer = MessageBox.Show(saved + "请先查看启动日志，排除错误后手动启动 CPA。",
                        "凭证已导入，CPA 未能重启", MessageBoxButton.YesNo, MessageBoxImage.Warning,
                        "查看诊断", "返回概览", focusCancel: false);
                    SelectedPage = answer == MessageBoxResult.Yes ? 1 : 0;
                }
            }

            return;
        }

        if (IsExternallyRunningForActivation())
        {
            AddDiagnosticLine("[launcher] 凭证已导入，重启外部 CPA 后生效");
            ShowImportNotice(ImportExternalRestartNotice);
            return;
        }

        AddDiagnosticLine("[launcher] 当前 CPA 未运行，导入的凭证将在下次启动时生效");
        ShowImportNotice(ImportStoppedNotice);
    }

    protected virtual async Task<bool> RestartManagedServiceAfterTokenImportAsync()
    {
        try
        {
            await StopServiceAsync();
            if (_currentStatus != LauncherStatus.Stopped)
            {
                AddDiagnosticLine("[launcher] 凭证导入后自动重启失败：停止 CPA 后未进入已停止状态");
                return false;
            }

            await StartServiceAsync();
            await RefreshAsync();

            if (IsManagedServiceRunningForActivation())
            {
                return true;
            }

            AddDiagnosticLine("[launcher] 凭证导入后自动重启失败：CPA 启动后未进入托管运行状态");
            return false;
        }
        catch (Exception ex)
        {
            AddDiagnosticLine($"[launcher] 凭证导入后自动重启失败：{ex.Message}");
            return false;
        }
    }

    private static bool ShouldActivateImportedTokens(TokenImportResult result)
    {
        return result.ImportedCount > 0
               && (result.Status == TokenImportStatus.Succeeded
                   || result.Status == TokenImportStatus.PartiallySucceeded);
    }

    private bool IsManagedServiceRunningForActivation()
    {
        return IsManagedProcessRunningForActivation() && _currentStatus == LauncherStatus.Running;
    }

    private bool IsExternallyRunningForActivation()
    {
        return !IsManagedProcessRunningForActivation() && _currentStatus == LauncherStatus.Running;
    }

    protected virtual bool IsManagedProcessRunningForActivation()
    {
        return _processManager.IsManagedProcessRunning;
    }

    // --- Window management ---

    private Task ShowWindow()
    {
        var window = Application.Current.MainWindow;
        if (window != null)
        {
            window.Show();
            window.WindowState = WindowState.Normal;
            window.Activate();
        }
        return Task.CompletedTask;
    }

    private async Task ExitApplication()
    {
        if (IsUpdateInProgress || IsLauncherUpdateInProgress)
        {
            MessageBox.Show("正在安装或更新程序。请保持 CPA Dock 打开，等待操作结束。",
                "更新完成后才能退出", MessageBoxButton.OK, MessageBoxImage.Information, "返回更新页面");
            await ShowWindow();
            if (_runtimeInfo is null && !IsLauncherUpdateInProgress) SelectedPage = 0;
            else OpenSettingsPage(2);
            return;
        }
        if (_processManager.IsManagedProcessRunning)
        {
            var pid = _processManager.ManagedProcessId;
            var result = MessageBox.Show(
                "停止 CPA 会中断当前请求。如果保留运行，服务将脱离 CPA Dock 的管理，下次打开时可能显示「未托管」。",
                "退出 CPA Dock 后，继续运行 CPA 吗？", MessageBoxButton.YesNoCancel, MessageBoxImage.Question,
                "停止服务并退出", "保留服务并退出", "取消");
            if (result == MessageBoxResult.Cancel || IsUpdateInProgress || IsLauncherUpdateInProgress) return;
            if (_processManager.ManagedProcessId is { } currentPid && pid != currentPid) return;
            if (result == MessageBoxResult.Yes)
            {
                var stop = await _processManager.StopAsync();
                if (!stop.Success)
                {
                    MessageBox.Show(stop.Message, "停止失败", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
            }
        }
        _serviceRevision++;
        _refreshTimer.Stop();
        _importNoticeTimer.Stop();
        _processManager.Dispose();
        _httpClient.Dispose();
        _downloadHttpClient.Dispose();
        if (Application.Current.MainWindow is Views.MainWindow mainWindow) mainWindow.MarkExiting();
        Application.Current.Shutdown();
    }

    public Task ExitFromMainWindowCloseAsync() => ExitApplication();

    private static void ApplyTheme(bool isDark)
    {
        var app = Application.Current;
        if (app == null) return;

        var mergedDicts = app.Resources.MergedDictionaries;

        var skinUri = isDark
            ? new Uri("pack://application:,,,/HandyControl;component/Themes/SkinDark.xaml")
            : new Uri("pack://application:,,,/HandyControl;component/Themes/SkinDefault.xaml");
        var themeUri = new Uri("pack://application:,,,/HandyControl;component/Themes/Theme.xaml");

        mergedDicts.Clear();
        mergedDicts.Add(new ResourceDictionary { Source = skinUri });
        mergedDicts.Add(new ResourceDictionary { Source = themeUri });
    }

    private string FormatConfigurationValue(string value)
    {
        return _isConfigurationInfoHidden && !string.IsNullOrWhiteSpace(value)
            ? HiddenConfigurationValue
            : value;
    }

    private string FormatConfigurationToolTip(string value)
    {
        return _isConfigurationInfoHidden && !string.IsNullOrWhiteSpace(value)
            ? HiddenConfigurationValue
            : value;
    }

    private string GetUnconfiguredStatusDetail()
    {
        if (!LauncherSetupDecider.HasInstalledExecutable(_settings))
        {
            return string.IsNullOrWhiteSpace(_settings.ExecutablePath)
                ? "请安装 CPA 或选择已有程序。"
                : "找不到原来的 CPA 程序。如果移动过文件，请在设置中重新选择。";
        }

        if (string.IsNullOrWhiteSpace(_settings.ConfigPath))
        {
            return "已找到 CPA 程序，请在设置中选择对应的 config.yaml。";
        }

        if (!File.Exists(_settings.ConfigPath))
        {
            return "找不到原来的配置文件，请在设置中重新选择。";
        }

        return "配置检查未通过，请在诊断中查看原因。";
    }

    private enum StatusPalette
    {
        Neutral,
        Stopped,
        Running,
        Starting,
        External,
        Failed,
    }
}
