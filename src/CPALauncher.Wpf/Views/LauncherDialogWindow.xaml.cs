using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace CPALauncher.Views;

public partial class LauncherDialogWindow
{
    public MessageBoxResult Result { get; private set; }

    public LauncherDialogWindow(string caption, string message, MessageBoxButton button, MessageBoxImage image,
        string? yesText = null, string? noText = null, string? cancelText = null,
        IReadOnlyList<(string Label, string Value)>? details = null, bool destructive = false,
        bool? focusCancel = null, bool monospace = false)
    {
        InitializeComponent();
        Title = caption;
        MessageText.Text = message;
        Width = 24 + (button == MessageBoxButton.YesNoCancel ? 572 : monospace ? 536 : 504);
        if (details is { Count: > 0 })
        {
            DetailBox.Visibility = Visibility.Visible;
            foreach (var (label, value) in details) AddDetail(label, value, monospace);
        }

        var initial = BuildButtons(button, yesText, noText, cancelText, destructive, focusCancel ?? true);
        WindowThemeResources.ConfigureModal(this, initial);
    }

    private void AddDetail(string label, string value, bool monospace)
    {
        var row = new Grid { MinHeight = 31 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(101) });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        var key = new TextBlock { Text = label, FontSize = 14, Margin = new Thickness(0, 6, 8, 6), TextWrapping = TextWrapping.Wrap };
        key.SetResourceReference(TextBlock.ForegroundProperty, "ModalMuted");
        var text = new TextBlock
        {
            Text = value, FontSize = 14, TextWrapping = TextWrapping.Wrap,
            FontFamily = monospace ? new FontFamily("Consolas, Microsoft YaHei UI") : FontFamily,
            Margin = new Thickness(0, 6, 0, 6), VerticalAlignment = VerticalAlignment.Center
        };
        text.SetResourceReference(TextBlock.ForegroundProperty, "ModalInk");
        Grid.SetColumn(text, 1);
        row.Children.Add(key);
        row.Children.Add(text);
        DetailRows.Children.Add(row);
    }

    private Button BuildButtons(MessageBoxButton type, string? yes, string? no, string? cancel,
        bool destructive, bool focusCancel)
    {
        var actionStyle = destructive ? "ModalDanger" : "ModalPrimary";
        Button? safe = null;
        Button primary;
        switch (type)
        {
            case MessageBoxButton.OKCancel:
                safe = AddButton(cancel ?? no ?? "取消", MessageBoxResult.Cancel);
                primary = AddButton(yes ?? "确定", MessageBoxResult.OK, actionStyle);
                break;
            case MessageBoxButton.YesNo:
                safe = AddButton(no ?? "否", MessageBoxResult.No);
                primary = AddButton(yes ?? "是", MessageBoxResult.Yes, actionStyle);
                break;
            case MessageBoxButton.YesNoCancel:
                safe = AddButton(cancel ?? "取消", MessageBoxResult.Cancel);
                AddButton(yes ?? "是", MessageBoxResult.Yes, destructive ? "ModalDanger" : "ModalButton");
                primary = AddButton(no ?? "否", MessageBoxResult.No, "ModalPrimary");
                break;
            default:
                primary = AddButton(yes ?? "确定", MessageBoxResult.OK, "ModalPrimary");
                break;
        }

        // Closing with Esc, Alt+F4 or the title button always chooses the non-destructive result.
        var dismiss = safe ?? primary;
        Result = (MessageBoxResult)dismiss.Tag;
        dismiss.IsCancel = true;
        var initial = destructive || focusCancel ? dismiss : primary;
        initial.IsDefault = true;
        return initial;
    }

    private Button AddButton(string text, MessageBoxResult result, string style = "ModalButton")
    {
        var button = new Button
        {
            Content = text,
            Tag = result,
            Style = (Style)FindResource(style),
            Margin = new Thickness(ButtonPanel.Children.Count == 0 ? 0 : 12, 6, 0, 6),
            Padding = new Thickness(18, 0, 18, 0)
        };
        button.Click += (_, _) =>
        {
            Result = result;
            Close();
        };
        ButtonPanel.Children.Add(button);
        return button;
    }

    private void OnDragTitle(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
