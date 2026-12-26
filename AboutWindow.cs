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
        });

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
