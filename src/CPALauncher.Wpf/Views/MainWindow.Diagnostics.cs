using System.Windows;
using System.Windows.Threading;

namespace CPALauncher.Views;

public partial class MainWindow
{
    private void OnClearLogSearch(object sender, RoutedEventArgs e)
    {
        LogSearchBox.Clear();
        LogSearchBox.Focus();
    }

    private void OnFollowLogsChecked(object sender, RoutedEventArgs e) =>
        Dispatcher.BeginInvoke(ScrollToLatestDiagnostic, DispatcherPriority.Background);
}
