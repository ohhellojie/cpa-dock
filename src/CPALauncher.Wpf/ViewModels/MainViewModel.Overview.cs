using System.Windows;
using System.Windows.Input;
using CPALauncher.Services;
using CPALauncher.Models;

namespace CPALauncher.ViewModels;

public partial class MainViewModel
{
    public bool IsRecentExpanded
    {
        get => _recentLogCapacity > 1;
        set
        {
            if (value == IsRecentExpanded) return;
            SetRecentLogCapacity(value ? 4 : 1);
        }
    }

    public Visibility OverviewCredentialsVisibility =>
        _currentStatus == LauncherStatus.Running || (_currentStatus == LauncherStatus.Starting && _startupTimedOut)
            ? Visibility.Visible : Visibility.Collapsed;
    public string TrayStatus => _runtimeInfo is null ? StatusText : Overview.State;

    public string RepairTitle => !_settingsStore.CanSave ? "无法保存设置"
        : _updateRecoveryBlocked ? "上次更新未完成"
        : CanResumeSetup() ? "还差一份配置文件"
        : !string.IsNullOrWhiteSpace(_executablePath) && !LauncherSetupDecider.HasInstalledExecutable(_settings)
            ? "找不到 CPA 程序" : "请检查服务配置";

    public string SetupPath => FormatConfigurationValue(IsUpdateInProgress
        ? Path.Combine(AppContext.BaseDirectory, "cpa") : _executablePath);

    public sealed record OverviewPresentation(string State, string Help, string PrimaryLabel, ICommand Primary,
        string SecondaryLabel, ICommand Secondary, string Metadata, bool External = false, bool OpensBrowser = false);

    public OverviewPresentation Overview
    {
        get
        {
            var managed = _processManager.IsManagedProcessRunning;
            var http = _probeResult.StatusCode is { } status ? $"     ·     HTTP {status}" : "";
            var owner = managed ? $"CPA Dock 托管     ·     PID {ManagedProcessId}" : "";
            if (_statusPalette == StatusPalette.External || _currentStatus == LauncherStatus.AddressInUse)
            {
                var conflict = _currentStatus == LauncherStatus.AddressInUse;
                return new(conflict ? "请核对服务和端口" : "地址有响应，未托管",
                    conflict ? $"端口 {_runtimeInfo?.Port} 返回 HTTP {_probeResult.StatusCode}。请确认该端口上运行的是 CPA，避免重复启动。"
                        : "请先确认服务来源。如需交给 CPA Dock 管理，请先在原程序中停止服务。",
                    "核对连接", OpenServiceSettingsCommand, "查看诊断", GoDiagnosticsCommand, "未托管" + http, External: true);
            }

            return _currentStatus switch
            {
                LauncherStatus.Running when _runtimeInfo?.ControlPanelDisabled == true =>
                    new("运行中", "管理页已在配置中关闭。服务地址仍有响应。", "查看配置", OpenServiceSettingsCommand,
                        "停止服务", StopCommand, owner + http),
                LauncherStatus.Running => new("运行中", "", "打开管理页", OpenManagementCommand,
                    "停止服务", StopCommand, owner + http, OpensBrowser: true),
                LauncherStatus.StartFailed => new("启动失败", _startupProcessExited
                    ? "CPA 在就绪前已退出。请查看启动日志，排除错误后重试。"
                    : "无法启动 CPA。请查看诊断日志，排除错误后重试。", "查看诊断", GoDiagnosticsCommand,
                    "重新启动", StartCommand, _startupProcessExited ? "进程已退出" : ""),
                LauncherStatus.Starting => new(_startupTimedOut ? "服务尚未就绪" : "正在启动",
                    _startupTimedOut ? "服务未通过就绪检查。进程还在运行，请核对地址和端口。" : "正在等待服务响应。",
                    "查看诊断", GoDiagnosticsCommand, "停止服务", StopCommand, owner + http),
                LauncherStatus.Stopping => new("正在停止", "正在等待 CPA 退出。", "查看诊断", GoDiagnosticsCommand,
                    "停止中", StopCommand, owner),
                _ => new("已停止", "启动服务后，就可以打开管理页。", "启动服务", StartCommand,
                    "检查配置", OpenServiceSettingsCommand, "")
            };
        }
    }


    private bool NeedsRepair => _runtimeInfo is null && (!string.IsNullOrWhiteSpace(_executablePath)
        || !string.IsNullOrWhiteSpace(_configPath) || !_settingsStore.CanSave || _updateRecoveryBlocked);

    public Visibility FirstRunVisibility => !NeedsRepair && _runtimeInfo is null ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ReinstallVisibility => NeedsRepair && !LauncherSetupDecider.HasInstalledExecutable(_settings)
        && _settingsStore.CanSave && !_updateRecoveryBlocked && !_processManager.IsManagedProcessRunning
        ? Visibility.Visible : Visibility.Collapsed;
    public Visibility RepairVisibility => NeedsRepair ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ActivityVisibility => _runtimeInfo is not null || NeedsRepair || DiagnosticLines.Count > 0
        ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ManagedVisibility => _processManager.IsManagedProcessRunning ? Visibility.Visible : Visibility.Collapsed;
    public Visibility TroubleshootVisibility => _statusPalette is StatusPalette.External or StatusPalette.Failed || _startupTimedOut
        ? Visibility.Visible : Visibility.Collapsed;
    public string RepairHint => !_settingsStore.CanSave ? "设置无法保存，请在诊断中查看恢复提示。"
        : _updateRecoveryBlocked ? "上次更新未完成，请在诊断中查看恢复提示。"
        : CanResumeSetup() ? "CPA 已安装。继续创建配置，或在设置中选择已有的 YAML 文件。" : StatusDetail;

    public ICommand ResumeSetupCommand { get; }
    public Visibility ResumeVisibility => CanResumeSetup() ? Visibility.Visible : Visibility.Collapsed;

    private bool CanResumeSetup() => NeedsRepair && CanSwitchInstallation()
        && string.IsNullOrWhiteSpace(_configPath) && LauncherSetupDecider.HasInstalledExecutable(_settings)
        && string.Equals(Path.GetDirectoryName(_executablePath), Path.Combine(AppContext.BaseDirectory, "cpa"),
            StringComparison.OrdinalIgnoreCase);

    private async Task ResumeSetupAsync()
    {
        var directory = Path.Combine(AppContext.BaseDirectory, "cpa");
        var config = Path.Combine(directory, "config.yaml");
        try
        {
            if (File.Exists(config)) ConfigPath = config;
            else ConfigureNewInstallation(directory);
            await RefreshAsync(forceConfiguration: true);
        }
        catch (Exception ex)
        {
            AddDiagnosticLine($"[launcher] 配置失败：{ex.Message}");
            Views.LauncherDialog.Show("未能保存配置，请查看诊断。", "配置 CPA", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    public ICommand CopyReportCommand { get; }

    // Only include predefined states. Never copy raw exception messages, paths, addresses or logs.
    public string DiagnosticReport => string.Join(Environment.NewLine,
        $"CPA Dock {LauncherCurrentVersionDisplay} · CLIProxyAPI {CurrentCpaVersionDisplay}",
        $"{StatusText} · {LastCheckedText}",
        $"进程　{ProcessCheckText}",
        $"配置　{(_runtimeInfo is null ? NeedsRepair ? "待检查" : "未配置" : "可读取")}",
        $"HTTP　{HttpCheckText}",
        $"管理页配置　{(_runtimeInfo is null ? "未知" : _runtimeInfo.ControlPanelDisabled ? "已关闭" : "未关闭")}");

    private void CopyReport() => CopyText(DiagnosticReport, "已复制诊断摘要，不含地址、路径、密钥和日志。");

    private void NotifyOverviewState()
    {
        OnPropertyChanged(nameof(ResumeVisibility));
        OnPropertyChanged(nameof(FirstRunVisibility));
        OnPropertyChanged(nameof(RepairVisibility));
        OnPropertyChanged(nameof(ReinstallVisibility));
        OnPropertyChanged(nameof(ActivityVisibility));
        OnPropertyChanged(nameof(ManagedVisibility));
        OnPropertyChanged(nameof(TroubleshootVisibility));
        OnPropertyChanged(nameof(RepairHint));
        OnPropertyChanged(nameof(RepairTitle));
        OnPropertyChanged(nameof(SetupPath));
        OnPropertyChanged(nameof(OverviewCredentialsVisibility));
        OnPropertyChanged(nameof(TrayStatus));
        OnPropertyChanged(nameof(Overview));
    }
}
