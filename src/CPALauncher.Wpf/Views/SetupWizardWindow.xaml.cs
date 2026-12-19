using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using CPALauncher.Services;

namespace CPALauncher.Views;

public partial class SetupWizardWindow
{
    public string Host => HostTextBox.Text.Trim();
    public int Port => int.TryParse(PortTextBox.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var port)
        ? port : 0;
    public string? ProxyUrl => string.IsNullOrWhiteSpace(ProxyUrlTextBox.Text) ? null : ProxyUrlTextBox.Text.Trim();
    public string? SecretKey
    {
        get
        {
            var password = SecretKeyPasswordBox.Password;
            return string.IsNullOrWhiteSpace(password) ? null : password;
        }
    }

    public SetupWizardWindow()
    {
        InitializeComponent();
        WindowThemeResources.ConfigureModal(this);
        HostTextBox.Text = LauncherSetupDefaults.DefaultHost;
        PortTextBox.Text = LauncherSetupDefaults.DefaultPort.ToString(CultureInfo.InvariantCulture);
        ProxyUrlTextBox.Text = LauncherSetupDefaults.DefaultProxyUrl;
        UpdateProxyHint();
        HostTextBox.TextChanged += (_, _) => SetError(HostTextBox, HostError, null);
        PortTextBox.TextChanged += (_, _) => SetError(PortTextBox, PortError, null);
        ProxyUrlTextBox.TextChanged += (_, _) =>
        {
            UpdateProxyHint();
            SetError(ProxyUrlTextBox, ProxyError, null);
        };
        SecretKeyPasswordBox.PasswordChanged += (_, _) =>
        {
            using var password = SecretKeyPasswordBox.SecurePassword;
            SecretHint.Visibility = password.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        };
    }

    private void UpdateProxyHint() =>
        ProxyHint.Visibility = ProxyUrlTextBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

    private static void SetError(TextBox field, TextBlock error, string? message)
    {
        error.Text = message ?? "";
        AutomationProperties.SetHelpText(field, error.Text);
        if (message is null) field.ClearValue(BorderBrushProperty);
        else field.SetResourceReference(BorderBrushProperty, "ModalInvalid");
    }

    private void OnFinishClick(object sender, RoutedEventArgs e)
    {
        var hostValid = LauncherSetupDefaults.IsValidHost(Host);
        var portValid = Port is >= 1 and <= 65535;
        var proxy = ProxyUrl;
        var proxyValid = LauncherSetupDefaults.IsValidProxy(proxy);
        SetError(HostTextBox, HostError, hostValid ? null : "请填写主机名或 IP，端口请另填。");
        SetError(PortTextBox, PortError, portValid ? null : "请输入 1 到 65535。");
        SetError(ProxyUrlTextBox, ProxyError, proxyValid ? null :
            proxy?.Contains("://", StringComparison.Ordinal) == true
                ? "请检查代理地址，支持 http、https、socks5 和 socks5h。"
                : "请补上协议，例如 http://127.0.0.1:7890。");

        if (!hostValid) HostTextBox.Focus();
        else if (!portValid) PortTextBox.Focus();
        else if (!proxyValid) ProxyUrlTextBox.Focus();
        else DialogResult = true;
    }

    private void OnDragTitle(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
