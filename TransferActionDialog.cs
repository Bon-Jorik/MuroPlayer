using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MuroPlayer.Settings;

namespace MuroPlayer;

/// <summary>Компактное диалоговое окно выбора способа экспорта или импорта проекта (2 кнопки с подсказками).</summary>
public sealed class TransferActionDialog : Window
{
    private int _choice;

    private TransferActionDialog(
        string title,
        string firstText, string firstTip,
        string secondText, string secondTip)
    {
        Title = title;
        Icon = App.AppIcon;
        Width = 340;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = ColorUtil.FrozenBrush(Color.FromRgb(0x1B, 0x20, 0x28));
        Foreground = ColorUtil.FrozenBrush(Color.FromRgb(0xE6, 0xE6, 0xE6));

        var stack = new StackPanel { Margin = new Thickness(16) };

        Button MakeChoice(string text, string tip, int value, Thickness margin)
        {
            var btn = new Button
            {
                Content = text,
                ToolTip = tip,
                FontSize = 13.5,
                Padding = new Thickness(14, 10, 14, 10),
                Margin = margin,
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            btn.Click += (_, _) =>
            {
                _choice = value;
                DialogResult = true;
            };
            return btn;
        }

        stack.Children.Add(MakeChoice(firstText, firstTip, 1, new Thickness(0, 0, 0, 8)));
        stack.Children.Add(MakeChoice(secondText, secondTip, 2, new Thickness(0)));

        Content = stack;
        WindowChromeHelper.Apply(this, allowMinimize: false, closeOnEscape: true);
    }

    /// <summary>Возвращает 1 (верхняя кнопка), 2 (нижняя кнопка) или 0 (отмена / закрытие).</summary>
    public static int Ask(
        Window owner,
        string title,
        string firstText, string firstTip,
        string secondText, string secondTip)
    {
        var dlg = new TransferActionDialog(title, firstText, firstTip, secondText, secondTip) { Owner = owner };
        return dlg.ShowDialog() == true ? dlg._choice : 0;
    }
}
