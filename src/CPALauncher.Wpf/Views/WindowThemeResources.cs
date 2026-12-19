using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CPALauncher.ViewModels;

namespace CPALauncher.Views;

internal static class WindowThemeResources
{
    public static void ConfigureModal(Window window, Control? initialFocus = null)
    {
        var dark = Application.Current?.MainWindow?.DataContext is MainViewModel { IsDarkMode: true };
        void Set(string key, string lightColor, string darkColor)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(dark ? darkColor : lightColor));
            brush.Freeze();
            window.Resources[key] = brush;
        }

        Set("ModalBackground", "#FFFFFF", "#191D25");
        Set("ModalInk", "#10141B", "#F2F5FA");
        Set("ModalMuted", "#596273", "#BBC4D4");
        Set("ModalLine", "#DFE4EC", "#3F495C");
        Set("ModalControlLine", "#B7C2D6", "#627088");
        Set("ModalSubtle", "#F5F7FA", "#242B37");
        Set("ModalInput", "#FFFFFF", "#131821");
        Set("ModalFocus", "#0054ED", "#88B8FF");
        Set("ModalInvalid", "#BC2622", "#FF9893");
        Set("ModalHover", "#0C172238", "#18FFFFFF");
        Set("ModalPressed", "#19172238", "#27FFFFFF");

        window.SourceInitialized += (_, _) =>
        {
            var workArea = WindowPlacement.GetWorkArea(window.Owner is { IsVisible: true } owner ? owner : window);
            window.MaxHeight = Math.Min(window.MaxHeight, workArea.Height);
            window.MaxWidth = Math.Min(window.MaxWidth, workArea.Width);
            if (window.Owner?.FindName("ModalShade") is not UIElement shade) return;
            var previous = shade.Visibility;
            shade.Visibility = Visibility.Visible;
            window.Closed += (_, _) => shade.Visibility = previous;
        };
        window.ContentRendered += (_, _) =>
        {
            WindowPlacement.CenterOverOwner(window);
            initialFocus?.Focus();
        };
    }
}
