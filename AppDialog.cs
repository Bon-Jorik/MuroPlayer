using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MuroPlayer.Audio;
using MuroPlayer.Settings;

namespace MuroPlayer;

/// <summary>Тёмный диалог сообщений и подтверждений в едином стиле MuroPlayer (замена системному MessageBox).</summary>
public sealed class AppDialog : Window
{
    private MessageBoxResult _result;

    private AppDialog(string message, string title, MessageBoxButton buttons, MessageBoxImage icon)
    {
        Title = title;
        Icon = App.AppIcon;
        MinWidth = 340;
        MaxWidth = 540;
        SizeToContent = SizeToContent.WidthAndHeight;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Background = ColorUtil.FrozenBrush(Color.FromRgb(0x1B, 0x20, 0x28));
        Foreground = ColorUtil.FrozenBrush(Color.FromRgb(0xE6, 0xE6, 0xE6));

        _result = buttons switch
        {
            MessageBoxButton.OK => MessageBoxResult.OK,
            MessageBoxButton.YesNo => MessageBoxResult.No,
            _ => MessageBoxResult.Cancel,
        };

        var root = new StackPanel { Margin = new Thickness(16) };

        var body = new DockPanel { Margin = new Thickness(0, 0, 0, 16) };
        var (glyph, color) = icon switch
        {
            MessageBoxImage.Error => ("\uEA39", Color.FromRgb(0xE0, 0x52, 0x52)),
            MessageBoxImage.Warning => ("\uE7BA", Color.FromRgb(0xF0, 0x9A, 0x3E)),
            MessageBoxImage.Question => ("\uE897", Color.FromRgb(0x4A, 0x90, 0xE2)),
            MessageBoxImage.Information => ("\uE946", Color.FromRgb(0x4A, 0x90, 0xE2)),
            _ => ("", Colors.Transparent),
        };
        if (glyph.Length > 0)
        {
            var iconBlock = new TextBlock
            {
                Text = glyph,
                FontFamily = new FontFamily("Segoe MDL2 Assets"),
                FontSize = 24,
                Foreground = ColorUtil.FrozenBrush(color),
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 0, 14, 0),
            };
            DockPanel.SetDock(iconBlock, Dock.Left);
            body.Children.Add(iconBlock);
        }

        var messageText = new TextBlock
        {
            Text = message,
            TextWrapping = TextWrapping.Wrap,
            Foreground = Foreground,
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 13,
        };

        var scroll = new ScrollViewer
        {
            MaxHeight = 360,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = messageText,
        };
        body.Children.Add(scroll);
        root.Children.Add(body);

        var buttonRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
        };

        void AddButton(string text, MessageBoxResult res, bool isDefault = false, bool isCancel = false)
        {
            var btn = new Button
            {
                Content = text,
                MinWidth = 84,
                IsDefault = isDefault,
                IsCancel = isCancel,
            };
            btn.Click += (_, _) =>
            {
                _result = res;
                DialogResult = true;
            };
            buttonRow.Children.Add(btn);
        }

        switch (buttons)
        {
            case MessageBoxButton.OK:
                AddButton("ОК", MessageBoxResult.OK, isDefault: true, isCancel: true);
                break;
            case MessageBoxButton.OKCancel:
                AddButton("ОК", MessageBoxResult.OK, isDefault: true);
                AddButton("Отмена", MessageBoxResult.Cancel, isCancel: true);
                break;
            case MessageBoxButton.YesNo:
                AddButton("Да", MessageBoxResult.Yes, isDefault: true);
                AddButton("Нет", MessageBoxResult.No, isCancel: true);
                break;
            case MessageBoxButton.YesNoCancel:
                AddButton("Да", MessageBoxResult.Yes, isDefault: true);
                AddButton("Нет", MessageBoxResult.No);
                AddButton("Отмена", MessageBoxResult.Cancel, isCancel: true);
                break;
        }

        root.Children.Add(buttonRow);
        Content = root;
        WindowChromeHelper.Apply(this, allowMinimize: false);
    }

    public static MessageBoxResult Show(
        Window? owner,
        string message,
        string title,
        MessageBoxButton buttons = MessageBoxButton.OK,
        MessageBoxImage icon = MessageBoxImage.None)
    {
        var dlg = new AppDialog(message, title, buttons, icon);
        if (owner is { IsLoaded: true })
        {
            dlg.Owner = owner;
            dlg.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        else
        {
            dlg.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            dlg.ShowInTaskbar = true;
        }
        if (icon == MessageBoxImage.Error) UiSounds.Play(UiSoundKind.Error);
        else if (icon is MessageBoxImage.Warning or MessageBoxImage.Question) UiSounds.Play(UiSoundKind.Warning);
        dlg.ShowDialog();
        return dlg._result;
    }

    public static MessageBoxResult Show(
        string message,
        string title,
        MessageBoxButton buttons = MessageBoxButton.OK,
        MessageBoxImage icon = MessageBoxImage.None) =>
        Show(Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? Application.Current?.MainWindow,
            message, title, buttons, icon);
}
