using System.Windows;
using MuroPlayer.Settings;

namespace MuroPlayer;

/// <summary>Положение окна и клавиши редактора под курсором.</summary>
public partial class MainWindow
{
    private void SetupWindowPlace()
    {
        var s = AppSettings.Current;
        // Восстанавливаем место, только если окно окажется на видимом экране (второй монитор могли отключить).
        var screen = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
            SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        if (s.WindowWidth >= 400 && s.WindowHeight >= 300 &&
            screen.IntersectsWith(new Rect(s.WindowLeft + 50, s.WindowTop, s.WindowWidth - 100, 30)))
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            (Left, Top, Width, Height) = (s.WindowLeft, s.WindowTop, s.WindowWidth, s.WindowHeight);
        }
        if (s.WindowMaximized) WindowState = WindowState.Maximized;

        Closing += (_, e) =>
        {
            if (e.Cancel) return;
            var place = RestoreBounds;
            if (place.IsEmpty) return;
            (s.WindowLeft, s.WindowTop, s.WindowWidth, s.WindowHeight) = (place.Left, place.Top, place.Width, place.Height);
            s.WindowMaximized = WindowState == WindowState.Maximized;
            s.Save();
        };
    }
}
