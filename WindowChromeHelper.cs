using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shell;
using MuroPlayer.Settings;

namespace MuroPlayer;

/// <summary>
/// Единая тёмная верхняя строка (WindowChrome) для дополнительных окон:
/// название окна по центру, справа кнопки «Свернуть» (опционально) и «Закрыть», без иконки и анализаторов.
/// </summary>
public static class WindowChromeHelper
{
    private const double HeaderHeight = 30;

    /// <summary>
    /// Оборачивает текущее содержимое окна в рамку и кастомный заголовок.
    /// Вызывать после задания Content и ResizeMode.
    /// </summary>
    public static void Apply(Window window, bool allowMinimize, bool closeOnEscape = false)
    {
        bool canResize = window.ResizeMode is ResizeMode.CanResize or ResizeMode.CanResizeWithGrip;

        if (canResize)
        {
            WindowChrome.SetWindowChrome(window, new WindowChrome
            {
                CaptionHeight = HeaderHeight,
                ResizeBorderThickness = new Thickness(6),
                GlassFrameThickness = new Thickness(0),
                UseAeroCaptionButtons = false,
            });
        }
        else
        {
            // Для окон фиксированного размера (в т.ч. SizeToContent) WindowStyle.None
            // исключает артефакт Win32/WindowChrome с чёрной «тенью» справа и снизу.
            window.WindowStyle = WindowStyle.None;
        }

        var header = new Grid
        {
            Height = HeaderHeight,
            Background = ColorUtil.FrozenBrush(Color.FromRgb(0x14, 0x17, 0x1C)),
        };

        var title = new TextBlock
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = ColorUtil.FrozenBrush(Color.FromRgb(0xE6, 0xE6, 0xE6)),
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(allowMinimize ? 90 : 48, 0, allowMinimize ? 90 : 48, 0),
        };
        title.SetBinding(TextBlock.TextProperty, new Binding(nameof(Window.Title)) { Source = window });
        header.Children.Add(title);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
        };

        var captionStyle = Application.Current?.TryFindResource("CaptionButton") as Style;
        var closeStyle = Application.Current?.TryFindResource("CloseCaptionButton") as Style;

        if (allowMinimize)
        {
            var minBtn = new Button
            {
                Content = "\uE921",
                ToolTip = "Свернуть",
                Style = captionStyle,
            };
            if (canResize) WindowChrome.SetIsHitTestVisibleInChrome(minBtn, true);
            minBtn.Click += (_, _) => window.WindowState = WindowState.Minimized;
            buttons.Children.Add(minBtn);
        }

        var closeBtn = new Button
        {
            Content = "\uE8BB",
            ToolTip = "Закрыть",
            Style = closeStyle,
        };
        if (canResize) WindowChrome.SetIsHitTestVisibleInChrome(closeBtn, true);
        closeBtn.Click += (_, _) => window.Close();
        buttons.Children.Add(closeBtn);

        header.Children.Add(buttons);

        if (!canResize)
        {
            header.MouseLeftButtonDown += (_, e) =>
            {
                if (e.ChangedButton != MouseButton.Left || e.ButtonState != MouseButtonState.Pressed) return;
                if (IsInsideType<Button>(e.OriginalSource as DependencyObject)) return;
                try { window.DragMove(); } catch { }
            };
        }

        var headerBorder = new Border
        {
            BorderBrush = ColorUtil.FrozenBrush(Color.FromRgb(0x2E, 0x36, 0x41)),
            BorderThickness = new Thickness(0, 0, 0, 1),
            SnapsToDevicePixels = true,
            Child = header,
        };
        DockPanel.SetDock(headerBorder, Dock.Top);

        var originalContent = window.Content;
        window.Content = null;

        var layout = new DockPanel();
        layout.Children.Add(headerBorder);
        if (originalContent is UIElement element)
            layout.Children.Add(element);
        else if (originalContent != null)
            layout.Children.Add(new ContentPresenter { Content = originalContent });

        var frame = new Border
        {
            BorderBrush = ColorUtil.FrozenBrush(Color.FromRgb(0x2E, 0x36, 0x41)),
            BorderThickness = new Thickness(1),
            SnapsToDevicePixels = true,
            Background = window.Background,
            Child = layout,
        };

        window.Content = frame;
        AppCursors.ApplyTo(window);

        if (canResize)
        {
            window.StateChanged += (_, _) =>
                frame.Margin = window.WindowState == WindowState.Maximized
                    ? SystemParameters.WindowResizeBorderThickness
                    : new Thickness(0);
        }

        // Клик вне TextBox снимает фокус с поля ввода, чтобы сразу работали горячие клавиши (Пробел, стрелки и др.).
        window.PreviewMouseDown += (_, e) =>
        {
            if (Keyboard.FocusedElement is not TextBox) return;
            if (IsInsideType<TextBox>(e.OriginalSource as DependencyObject)) return;
            Keyboard.ClearFocus();
            FocusManager.SetFocusedElement(window, null);
        };

        // В немодальных окнах: Enter/Esc в поле ввода снимают фокус; Esc вне поля и списков закрывает окно (если включено).
        if (allowMinimize || closeOnEscape)
        {
            window.PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape)
                {
                    if (IsOpenComboBox(Keyboard.FocusedElement as DependencyObject)) return;
                    if (allowMinimize && Keyboard.FocusedElement is TextBox)
                    {
                        Keyboard.ClearFocus();
                        FocusManager.SetFocusedElement(window, null);
                        e.Handled = true;
                        return;
                    }
                    if (closeOnEscape && Keyboard.Modifiers == ModifierKeys.None)
                    {
                        window.Close();
                        e.Handled = true;
                    }
                    return;
                }

                if (allowMinimize && e.Key == Key.Enter && Keyboard.FocusedElement is TextBox)
                {
                    Keyboard.ClearFocus();
                    FocusManager.SetFocusedElement(window, null);
                    e.Handled = true;
                }
            };
        }
    }

    private static bool IsInsideType<T>(DependencyObject? source) where T : DependencyObject
    {
        while (source != null)
        {
            if (source is T) return true;
            source = source is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(source)
                : LogicalTreeHelper.GetParent(source);
        }
        return false;
    }

    private static bool IsOpenComboBox(DependencyObject? source)
    {
        if (source is ComboBoxItem item &&
            ItemsControl.ItemsControlFromItemContainer(item) is ComboBox parentCb &&
            parentCb.IsDropDownOpen)
            return true;
        while (source != null)
        {
            if (source is ComboBox cb && cb.IsDropDownOpen) return true;
            source = source is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(source)
                : LogicalTreeHelper.GetParent(source);
        }
        return false;
    }
}
