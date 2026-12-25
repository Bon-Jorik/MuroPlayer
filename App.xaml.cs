using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MuroPlayer.Audio;
using MuroPlayer.Settings;

namespace MuroPlayer;

public partial class App : Application
{
    public static ImageSource AppIcon { get; } = CreateAppIcon();
    public static ImageSource AppIconLarge { get; } = CreateAppIconLarge();

    private static ImageSource CreateAppIcon()
    {
        var bmp = new BitmapImage(new Uri("pack://application:,,,/Assets/app.ico", UriKind.Absolute));
        bmp.Freeze();
        return bmp;
    }

    private static ImageSource CreateAppIconLarge()
    {
        try
        {
            var info = GetResourceStream(new Uri("pack://application:,,,/Assets/app.ico", UriKind.Absolute));
            if (info?.Stream != null)
            {
                using var stream = info.Stream;
                var decoder = new IconBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                var best = decoder.Frames.OrderByDescending(f => f.PixelWidth).FirstOrDefault();
                if (best != null)
                {
                    best.Freeze();
                    return best;
                }
            }
        }
        catch { }
        return AppIcon;
    }
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        AppCursors.RefreshResources();

        EventManager.RegisterClassHandler(typeof(Button), ButtonBase.ClickEvent,
            new RoutedEventHandler((sender, _) =>
            {
                if (sender is Button b && (b.Name is "EditModeButton" or "SaveButton" || b.Tag as string == "SilentUi"))
                    return;
                UiSounds.Play(UiSoundKind.Click);
            }));
        EventManager.RegisterClassHandler(typeof(CheckBox), ButtonBase.ClickEvent,
            new RoutedEventHandler((_, _) => UiSounds.Play(UiSoundKind.Click)));

        // Непойманная ошибка в интерфейсе логируется и не роняет программу посреди выступления.
        DispatcherUnhandledException += (_, args) =>
        {
            AppLogger.Error("DispatcherUnhandledException", args.Exception);
            AppDialog.Show(args.Exception.Message, "Ошибка", MessageBoxButton.OK, MessageBoxImage.Warning);
            args.Handled = true;
        };

        try
        {
            var s = AppSettings.Current;
            AudioEngine.Startup(s.BufferMs, s.UpdatePeriodMs, s.DeviceBufferMs);
        }
        catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException)
        {
            AppLogger.Error("Startup.DllLoad", ex);
            AppDialog.Show(null,
                "Не удалось загрузить библиотеки BASS (bass.dll, bass_fx.dll).\n" +
                "Они должны лежать рядом с программой и быть 32-битными.\n\n" + ex.Message,
                "Ошибка запуска", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }
        catch (AudioException ex)
        {
            AppLogger.Error("Startup.Audio", ex);
            AppDialog.Show(null, ex.Message, "Ошибка запуска", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        new MainWindow().Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        AppSettings.Current.Save();
        UiSounds.Shutdown();
        AudioEngine.Shutdown();
        base.OnExit(e);
    }
}
