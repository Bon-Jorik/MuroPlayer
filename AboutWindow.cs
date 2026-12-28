using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using MuroPlayer.Audio;
using MuroPlayer.Settings;

namespace MuroPlayer;

/// <summary>Окно «О нас», открывается по клику на иконку приложения в верхней строке.</summary>
public sealed class AboutWindow : Window
{
    private const string GitHubUrl = "https://github.com/Bon-Jorik";
    private const string GitHubLabel = "scaff.walker (Bon-Jorik)";

    public AboutWindow()
    {
        Title = "О нас";
        Icon = App.AppIcon;
        Width = 380;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = ColorUtil.FrozenBrush(Color.FromRgb(0x1B, 0x20, 0x28));
        Foreground = ColorUtil.FrozenBrush(Color.FromRgb(0xE6, 0xE6, 0xE6));

        var root = new StackPanel
        {
            Margin = new Thickness(24, 20, 24, 20),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };

        var icon = new Image
        {
            Source = App.AppIconLarge,
            Width = 192,
            Height = 192,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 14),
        };
        RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.HighQuality);
        root.Children.Add(icon);

        root.Children.Add(new TextBlock
        {
            Text = "Красна девица, добрый молодец",
            FontSize = 14,
            FontStyle = FontStyles.Italic,
            Foreground = ColorUtil.FrozenBrush(Color.FromRgb(0xF0, 0x9A, 0x3E)),
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 0, 0, 4),
        });

        root.Children.Add(new TextBlock
        {
            Text = "Сделано с любовью, ОНД \"Илья Муромец\"",
            FontSize = 13.5,
            Foreground = Foreground,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 16),
        });

        root.Children.Add(new Border
        {
            Height = 1,
            Background = ColorUtil.FrozenBrush(Color.FromRgb(0x2E, 0x36, 0x41)),
            SnapsToDevicePixels = true,
            Margin = new Thickness(0, 0, 0, 14),
        });

        var linkBrush = ColorUtil.FrozenBrush(Color.FromRgb(0x4A, 0x90, 0xE2));
        var linkHoverBrush = ColorUtil.FrozenBrush(Color.FromRgb(0x78, 0xB4, 0xF5));
        var link = new Hyperlink(new Run(GitHubLabel))
        {
            NavigateUri = new Uri(GitHubUrl),
            Foreground = linkBrush,
            TextDecorations = null,
            ToolTip = GitHubUrl,
        };
        link.SetResourceReference(CursorProperty, "HandCursor");
        link.MouseEnter += (_, _) => { link.Foreground = linkHoverBrush; link.TextDecorations = TextDecorations.Underline; };
        link.MouseLeave += (_, _) => { link.Foreground = linkBrush; link.TextDecorations = null; };
        link.RequestNavigate += (_, e) =>
        {
            try
            {
                UiSounds.Play(UiSoundKind.Click);
                Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                AppLogger.Error("AboutWindow.OpenGitHub", ex);
            }
            e.Handled = true;
        };

        var githubBlock = new TextBlock
        {
            FontSize = 13,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 8),
        };
        githubBlock.Inlines.Add(new Run("GitHub: ") { Foreground = ColorUtil.FrozenBrush(Color.FromRgb(0x9A, 0xA5, 0xB1)) });
        githubBlock.Inlines.Add(link);
        root.Children.Add(githubBlock);

        root.Children.Add(new TextBlock
        {
            Text = $"MuroPlayer v{GetAppVersion()}",
            FontSize = 12,
            FontFamily = new FontFamily("Consolas"),
            Foreground = ColorUtil.FrozenBrush(Color.FromRgb(0x9A, 0xA5, 0xB1)),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 12),
        });

        var checkBtn = new Button
        {
            Content = "Проверить обновления",
            HorizontalAlignment = HorizontalAlignment.Center,
            Padding = new Thickness(14, 5, 14, 5),
            Margin = new Thickness(0),
        };
        var updateStatus = new TextBlock
        {
            FontSize = 12,
            Foreground = ColorUtil.FrozenBrush(Color.FromRgb(0x9A, 0xA5, 0xB1)),
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 8, 0, 0),
            Visibility = Visibility.Collapsed,
        };

        CancellationTokenSource? updateCts = null;
        checkBtn.Click += async (_, _) =>
        {
            updateCts?.Cancel();
            updateCts?.Dispose();
            var cts = new CancellationTokenSource();
            updateCts = cts;

            checkBtn.IsEnabled = false;
            updateStatus.Inlines.Clear();
            updateStatus.Foreground = ColorUtil.FrozenBrush(Color.FromRgb(0x9A, 0xA5, 0xB1));
            updateStatus.Text = "Проверка обновлений…";
            updateStatus.Visibility = Visibility.Visible;

            try
            {
                var res = await UpdateChecker.CheckAsync(GetAppVersion(), cts.Token);
                if (cts.IsCancellationRequested) return;

                updateStatus.Inlines.Clear();
                if (res.Status == UpdateCheckStatus.UpToDate)
                {
                    updateStatus.Foreground = ColorUtil.FrozenBrush(Color.FromRgb(0x5F, 0xB3, 0x6A));
                    updateStatus.Text = $"Установлена актуальная версия (v{res.LatestVersion})";
                }
                else if (res.Status == UpdateCheckStatus.UpdateAvailable && res.ReleaseUrl != null)
                {
                    updateStatus.Foreground = ColorUtil.FrozenBrush(Color.FromRgb(0xF0, 0x9A, 0x3E));
                    updateStatus.Inlines.Add(new Run($"Доступна версия v{res.LatestVersion} — "));
                    var relLink = new Hyperlink(new Run("открыть релиз"))
                    {
                        NavigateUri = new Uri(res.ReleaseUrl),
                        Foreground = linkBrush,
                        ToolTip = res.ReleaseUrl,
                    };
                    relLink.SetResourceReference(CursorProperty, "HandCursor");
                    relLink.MouseEnter += (_, _) => relLink.Foreground = linkHoverBrush;
                    relLink.MouseLeave += (_, _) => relLink.Foreground = linkBrush;
                    relLink.RequestNavigate += (_, args) =>
                    {
                        try
                        {
                            UiSounds.Play(UiSoundKind.Click);
                            Process.Start(new ProcessStartInfo(args.Uri.AbsoluteUri) { UseShellExecute = true });
                        }
                        catch (Exception ex) { AppLogger.Error("AboutWindow.OpenRelease", ex); }
                        args.Handled = true;
                    };
                    updateStatus.Inlines.Add(relLink);
                }
                else
                {
                    updateStatus.Foreground = ColorUtil.FrozenBrush(Color.FromRgb(0x9A, 0xA5, 0xB1));
                    updateStatus.Text = "Не удалось связаться с GitHub (нет сети или таймаут)";
                }
            }
            catch (OperationCanceledException) { }
            finally
            {
                if (!cts.IsCancellationRequested) checkBtn.IsEnabled = true;
            }
        };

        Closed += (_, _) =>
        {
            updateCts?.Cancel();
            updateCts?.Dispose();
            updateCts = null;
        };

        root.Children.Add(checkBtn);
        root.Children.Add(updateStatus);

        Content = root;
        WindowChromeHelper.Apply(this, allowMinimize: false, closeOnEscape: true);
    }

    public static string GetAppVersion()
    {
        var asm = Assembly.GetExecutingAssembly();
        string? info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(info))
        {
            int plus = info.IndexOf('+');
            return plus > 0 ? info[..plus] : info;
        }
        var v = asm.GetName().Version;
        return v != null ? $"{v.Major}.{v.Minor}.{v.Build}" : "1.0.0";
    }
}
