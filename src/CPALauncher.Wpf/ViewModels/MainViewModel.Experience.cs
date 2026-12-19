using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using CPALauncher.Models;
using CPALauncher.Services;
using MessageBox = CPALauncher.Views.LauncherDialog;

namespace CPALauncher.ViewModels;

public partial class MainViewModel
{
    private int _selectedPage;
    private int _recentLogCapacity = 1;
    private int _logScope;
    private string _logSearchText = "";
    private string _lastCheckedText = "尚未检查";
    private string _latestActivityText = "无";
    private string _credentialsSummary = "未配置";
    private string? _credentialDirectorySnapshot;
    private DateTime _lastCredentialCheck;
    private readonly ConcurrentQueue<string> _pendingOutput = new();
    private int _outputFlushScheduled;
    private bool _isFlushingOutput;
    private bool _startupProcessExited;

    public int SelectedPage { get => _selectedPage; set => SetProperty(ref _selectedPage, value); }
    public bool AutoScrollLogs { get; set; } = true;
    public string LastCheckedText { get => _lastCheckedText; private set => SetProperty(ref _lastCheckedText, value); }
    public string LatestActivityText { get => _latestActivityText; private set => SetProperty(ref _latestActivityText, value); }
    public IReadOnlyList<string> RecentActivityLines => DiagnosticLines.TakeLast(_recentLogCapacity).ToArray();
    public void SetRecentLogCapacity(int capacity)
    {
        capacity = Math.Clamp(capacity, 1, 100);
        if (_recentLogCapacity == capacity) return;
        _recentLogCapacity = capacity;
        OnPropertyChanged(nameof(IsRecentExpanded));
        OnPropertyChanged(nameof(RecentActivityLines));
    }
    public Visibility RecentEmptyVisibility => DiagnosticLines.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility RecentActivityVisibility => DiagnosticLines.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    public ICollectionView DiagnosticView { get; private set; } = null!;
    public string LogSearchText
    {
        get => _logSearchText;
        set { if (SetProperty(ref _logSearchText, value)) RefreshLogFilter(); }
    }
    public int LogScope
    {
        get => _logScope;
        set { if (SetProperty(ref _logScope, value)) RefreshLogFilter(); }
    }

    public Visibility WelcomeVisibility => _runtimeInfo is null ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ServiceVisibility => _runtimeInfo is null ? Visibility.Collapsed : Visibility.Visible;
    public Visibility StartActionVisibility => CanStart() ? Visibility.Visible : Visibility.Collapsed;
    public Visibility StopActionVisibility => CanStop() ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ReadyActionVisibility => CanOpenManagementPage() ? Visibility.Visible : Visibility.Collapsed;
    public string EndpointDisplay => FormatConfigurationValue(_runtimeInfo?.BaseUrl ?? "尚未配置");
    public string CredentialsSummary => _credentialsSummary;
    public string CredentialFileCount => CredentialsSummary.Replace(" 个文件", " 个");
    public string CredentialActivationHint => _processManager.IsManagedProcessRunning
        ? "导入后会自动重启 CPA，请避开正在使用的请求。"
        : _statusPalette == StatusPalette.External ? "导入后请在原程序中重启 CPA。"
        : "导入到当前认证目录，启动 CPA 后生效。";
    public string ProcessCheckText => _processManager.IsManagedProcessRunning ? $"运行中   •   PID {ManagedProcessId}"
        : _currentStatus == LauncherStatus.StartFailed ? (_startupProcessExited ? "已退出" : "启动失败")
        : _statusPalette == StatusPalette.External ? "外部运行" : "无托管进程";
    public string ConfigurationCheckText => _runtimeInfo is null ? _lastConfigurationError ?? "未配置" : "可读取";
    public string HttpCheckText => _runtimeInfo is null ? "未检查" : _probeResult.StatusCode == 200 ? "200 OK"
        : _probeResult.Description == "未能连接" ? "未收到响应" : _probeResult.Description;
    public string ListenerDisplay => FormatConfigurationValue(_runtimeInfo is null ? "等待配置" : $"{_runtimeInfo.BindHost}:{_runtimeInfo.Port}");

    public ICommand GoOverviewCommand { get; private set; } = null!;
    public ICommand GoDiagnosticsCommand { get; private set; } = null!;
    public ICommand GoSettingsCommand { get; private set; } = null!;
    public ICommand InstallCpaCommand { get; private set; } = null!;
    public ICommand ImportCredentialsCommand { get; private set; } = null!;
    public ICommand CopyServiceUrlCommand { get; private set; } = null!;
    public ICommand CopyVisibleLogsCommand { get; private set; } = null!;
    public ICommand OpenAuthDirectoryCommand { get; private set; } = null!;
    public ICommand OpenConfigurationFileCommand { get; private set; } = null!;
    public ICommand SetLightThemeCommand { get; private set; } = null!;
    public ICommand SetDarkThemeCommand { get; private set; } = null!;

    private void InitializeExperience()
    {
        DiagnosticView = CollectionViewSource.GetDefaultView(DiagnosticLines);
        DiagnosticView.Filter = item => item is string line && DiagnosticLogFilter.Matches(line, LogSearchText, LogScope);
        DiagnosticLines.CollectionChanged += (_, e) =>
        {
            if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset)
            {
                EmptyLogHint = "日志已清空。收到新记录后会自动显示在这里。";
                OnPropertyChanged(nameof(EmptyLogHint));
            }
            if (!_isFlushingOutput) NotifyRecentActivity();
        };
        SetLightThemeCommand = new RelayCommand(() => IsDarkMode = false);
        SetDarkThemeCommand = new RelayCommand(() => IsDarkMode = true);
        GoOverviewCommand = new RelayCommand(() => SelectedPage = 0);
        GoDiagnosticsCommand = new RelayCommand(() => SelectedPage = 1);
        GoSettingsCommand = new RelayCommand(() => SelectedPage = 2);
        InstallCpaCommand = new RelayCommand(async () =>
        {
            try { await RunFirstTimeSetupAsync(); await RefreshAsync(true); }
            catch (Exception ex)
            {
                UpdateStatusText = "安装未完成，请查看诊断";
                AddDiagnosticLine($"[launcher] 安装失败：{ex.Message}");
                MessageBox.Show(ex.Message, "安装失败", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally { IsUpdateInProgress = false; }
        }, () => CanRunUpdateCommand() && !_processManager.IsManagedProcessRunning && _runtimeInfo is null);
        ImportCredentialsCommand = new RelayCommand(async () =>
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = "导入 CPA 凭证", Filter = "JSON 凭证 (*.json)|*.json", Multiselect = true,
            };
            if (dialog.ShowDialog(Application.Current.MainWindow) == true) await ImportDroppedTokensAsync(dialog.FileNames);
        }, () => !string.IsNullOrWhiteSpace(_authDirectory) && !IsUpdateInProgress && !_updateRecoveryBlocked);
        CopyServiceUrlCommand = new RelayCommand(() => CopyText(_runtimeInfo?.BaseUrl ?? "", "已复制服务地址"), () => _runtimeInfo is not null);
        CopyVisibleLogsCommand = new RelayCommand(() =>
        {
            var lines = PrepareLogsForSharing(DiagnosticView.Cast<string>()).ToArray();
            CopyText(string.Join(Environment.NewLine, lines), $"已复制 {lines.Length} 行。分享前请复核内容。");
        }, () => !DiagnosticView.IsEmpty);
        ClearLogFiltersCommand = new RelayCommand(() => { LogSearchText = ""; LogScope = 0; });
        OpenAuthDirectoryCommand = new RelayCommand(() => OpenExistingPath(_authDirectory), () => Directory.Exists(_authDirectory));
        OpenConfigurationFileCommand = new RelayCommand(() =>
        {
            try
            {
                var editor = new ProcessStartInfo("notepad.exe") { UseShellExecute = false };
                editor.ArgumentList.Add(_configPath);
                Process.Start(editor);
            }
            catch (Exception ex) { MessageBox.Show(ex.Message, "无法打开配置文件", MessageBoxButton.OK, MessageBoxImage.Warning); }
        }, () => File.Exists(_configPath));
    }

    private IEnumerable<string> PrepareLogsForSharing(IEnumerable<string> lines)
        => lines.Select(line => DiagnosticLogRedactor.Redact(line, _settings.ManagementSecretKey));

    public string EmptyLogHint { get; private set; } = "收到新记录后会自动显示在这里。";
    public ICommand ClearLogFiltersCommand { get; private set; } = null!;

    private void RefreshLogFilter()
    {
        DiagnosticView.Refresh();
        CommandManager.InvalidateRequerySuggested();
    }

    private void CopyText(string text, string notice)
    {
        try
        {
            if (string.IsNullOrEmpty(text)) return;
            Clipboard.SetText(text);
            ShowNotice(notice);
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, "复制失败", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private static void OpenExistingPath(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception ex) { MessageBox.Show(ex.Message, "无法打开", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private void NotifyExperienceState()
    {
        NotifySettingsPage();
        NotifyOverviewState();
        foreach (var name in new[] { nameof(WelcomeVisibility), nameof(ServiceVisibility), nameof(StartActionVisibility),
                     nameof(StopActionVisibility), nameof(ReadyActionVisibility), nameof(EndpointDisplay),
                     nameof(CredentialsSummary), nameof(CredentialFileCount), nameof(CredentialActivationHint), nameof(ProcessCheckText),
                     nameof(ConfigurationCheckText), nameof(HttpCheckText), nameof(ListenerDisplay) })
            OnPropertyChanged(name);
    }

    private void RefreshCredentialSummary(bool force = false)
    {
        if (!force && _credentialDirectorySnapshot == _authDirectory
            && DateTime.UtcNow - _lastCredentialCheck < TimeSpan.FromSeconds(30)) return;
        _credentialDirectorySnapshot = _authDirectory;
        _lastCredentialCheck = DateTime.UtcNow;
        try
        {
            _credentialsSummary = string.IsNullOrEmpty(_authDirectory) ? "未配置"
                : $"{(Directory.Exists(_authDirectory) ? Directory.EnumerateFiles(_authDirectory, "*.json").Count() : 0)} 个文件";
        }
        catch { _credentialsSummary = "无法读取"; }
        OnPropertyChanged(nameof(CredentialsSummary));
        OnPropertyChanged(nameof(CredentialFileCount));
    }

    private void NotifyRecentActivity()
    {
        OnPropertyChanged(nameof(ActivityVisibility));
        OnPropertyChanged(nameof(RecentActivityLines));
        OnPropertyChanged(nameof(RecentEmptyVisibility));
        OnPropertyChanged(nameof(RecentActivityVisibility));
        CommandManager.InvalidateRequerySuggested();
    }

    private void QueueProcessOutput(string line)
    {
        _pendingOutput.Enqueue(DiagnosticLogRedactor.MaskManagementKey(line, _settings.ManagementSecretKey));
        // Bound the producer queue as well as the visible history during bursts.
        while (_pendingOutput.Count > 400) _pendingOutput.TryDequeue(out _);
        ScheduleOutputFlush();
    }

    private void ScheduleOutputFlush()
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.HasShutdownStarted ||
            Interlocked.CompareExchange(ref _outputFlushScheduled, 1, 0) != 0) return;
        dispatcher.BeginInvoke(() =>
        {
            try { FlushOutputBatch(); }
            finally
            {
                Interlocked.Exchange(ref _outputFlushScheduled, 0);
                if (!_pendingOutput.IsEmpty) ScheduleOutputFlush();
            }
        }, DispatcherPriority.Background);
    }

    private void FlushOutputBatch()
    {
        if (_pendingOutput.IsEmpty) return;
        // Keep individual changes for the filtered list, but rebuild the overview only once per batch.
        _isFlushingOutput = true;
        try
        {
            for (var i = 0; i < 200 && _pendingOutput.TryDequeue(out var line); i++) AddDiagnosticLine(line);
        }
        finally
        {
            _isFlushingOutput = false;
            NotifyRecentActivity();
        }
    }
}
