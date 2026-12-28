using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using MuroPlayer.Settings;

namespace MuroPlayer;

/// <summary>Правая панель инструментов режима редактирования.</summary>
public partial class MainWindow
{
    private readonly StackPanel _toolbar = new() { Margin = new Thickness(6, 0, 0, 0), Visibility = Visibility.Collapsed };
    private Button _cursorTool = null!, _brushTool = null!, _colorTool = null!, _alignTool = null!;
    private Popup? _alignPopup;
    private string _brushColor = "#2F5A8E";

    private void SetupTools()
    {
        _toolbar.Margin = new Thickness(0, 0, 0, 16);
        AppTools.Children.Insert(0, _toolbar);

        Button Tool(string text, string tip, Action action)
        {
            var button = new Button { Content = text, FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 16, ToolTip = tip, Focusable = false, Margin = new Thickness(0, 0, 0, 4) };
            button.Click += (_, _) => action();
            _toolbar.Children.Add(button);
            return button;
        }

        _cursorTool = Tool("\uE8B0", "Курсор: Обычное редактирование", () => SetBrush(false));
        _brushTool = Tool("\uE771", "Кисть: Красить блоки кликом или протяжкой", () => SetBrush(true));
        _colorTool = Tool("\uE790", "Цвет кисти", () =>
        {
            if (ColorWindow.Ask(this, _brushColor) is not { } color) return;
            _brushColor = color;
            SetBrush(true);
        });
        Tool("\uE8B3", "Выделить все (Ctrl+A)", () => { SetBrush(false); Map.SelectAll(); });
        Tool("\uE8E5", "Добавить файлы", () => AddFilesButton_Click(this, new RoutedEventArgs()));
        Tool("\uE8F4", "Добавить папку", () => AddFolderButton_Click(this, new RoutedEventArgs()));
        _alignTool = Tool("\uE8FD", "Выравнивание выделенных (нажмите для выбора варианта)", ToggleAlignPopup);
        Tool("\uE740", "Единый размер: как у верхнего выделенного", () =>
        {
            if (CurrentPage is not { } page || Map.Selected.Count == 0) return;
            var first = Map.Selected.OrderBy(b => b.Y).ThenBy(b => b.X).First();
            var (w, h) = (first.Width, first.Height);
            Change(page, b => (b.Width, b.Height) = (w, h));
        });
        Tool("\uE739", "Добавить рамку-зону с подписью (обводит выделенные блоки)", () =>
        {
            if (CurrentPage is not { } page) return;
            SetBrush(false);
            AddZoneWrappingSelection(page);
        });

        Map.Painted += old =>
        {
            if (CurrentPage is not { } page) return;
            _history.Colors(page, old);
            MarkDirty();
        };
        Map.ZonePainted += (zone, oldColor) =>
        {
            if (CurrentPage is not { } page) return;
            string nextColor = zone.Color;
            zone.Color = oldColor;
            ChangeZone(page, zone, () => zone.Color = nextColor);
        };
        SetBrush(false);
        ShowTools(_editMode);
    }

    private void SetBrush(bool on)
    {
        Map.BrushColor = on ? _brushColor : null;
        _cursorTool.BorderBrush = on ? Brushes.Transparent : Brushes.White;
        _brushTool.BorderBrush = on ? Brushes.White : Brushes.Transparent;
        _colorTool.Background = ColorUtil.ParseBrushOr(_brushColor, "#2F5A8E");
    }

    private void UpdateSaveButtonVisibility()
    {
        var vis = _editMode ? Visibility.Visible : Visibility.Collapsed;
        SaveButton.Visibility = vis;
        AppTools.Visibility = vis;
    }

    private void ToggleAlignPopup()
    {
        if (_alignPopup is { IsOpen: true })
        {
            _alignPopup.IsOpen = false;
            return;
        }
        EnsureAlignPopup();
        if (_alignPopup == null) return;
        _alignPopup.IsOpen = true;
        if (_alignPopup.Child is FrameworkElement panel)
        {
            var tx = new TranslateTransform();
            panel.RenderTransform = tx;
            tx.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(18, 0, TimeSpan.FromMilliseconds(110)));
            FadeIn(panel);
        }
    }

    private void EnsureAlignPopup()
    {
        if (_alignPopup != null) return;

        var iconBrush = ColorUtil.FrozenBrush(Color.FromRgb(0xE6, 0xE6, 0xE6));
        var accentBrush = ColorUtil.FrozenBrush(Color.FromRgb(0xF0, 0x8A, 0x3A));

        Button MakeAlignBtn(string guidePath, string barsPath, bool strokeBars, string tip, Action<Model.SoundPage> action)
        {
            var canvas = new Grid { Width = 16, Height = 16 };
            canvas.Children.Add(new Path
            {
                Data = Geometry.Parse(guidePath),
                Stroke = accentBrush,
                StrokeThickness = 1.5,
                SnapsToDevicePixels = true,
            });
            canvas.Children.Add(new Path
            {
                Data = Geometry.Parse(barsPath),
                Fill = strokeBars ? null : iconBrush,
                Stroke = strokeBars ? iconBrush : null,
                StrokeThickness = strokeBars ? 1.5 : 0,
                SnapsToDevicePixels = true,
            });

            var btn = new Button
            {
                Content = canvas,
                Width = 30,
                Height = 28,
                Padding = new Thickness(0),
                Margin = new Thickness(2, 0, 2, 0),
                ToolTip = tip,
                Focusable = false,
            };
            btn.Click += (_, _) =>
            {
                _alignPopup!.IsOpen = false;
                if (CurrentPage is not { } page) return;
                if (Map.Selected.Count == 0)
                {
                    SetStatus("Сначала выделите блоки на карте.");
                    return;
                }
                action(page);
            };
            return btn;
        }

        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(MakeAlignBtn(
            "M 2,1.5 V 14.5",
            "M 4.5,2.5 H 14 V 5 H 4.5 Z M 4.5,6.75 H 10.5 V 9.25 H 4.5 Z M 4.5,11 H 12.5 V 13.5 H 4.5 Z",
            strokeBars: false,
            "Столбиком по левому краю",
            AlignSelectedColumnLeft));
        row.Children.Add(MakeAlignBtn(
            "M 8,1 V 15",
            "M 2.5,2.5 H 13.5 V 5 H 2.5 Z M 4.5,6.75 H 11.5 V 9.25 H 4.5 Z M 3.5,11 H 12.5 V 13.5 H 3.5 Z",
            strokeBars: false,
            "Столбиком по центру",
            AlignSelectedColumnCenter));
        row.Children.Add(MakeAlignBtn(
            "M 14,1.5 V 14.5",
            "M 2,2.5 H 11.5 V 5 H 2 Z M 5.5,6.75 H 11.5 V 9.25 H 5.5 Z M 3.5,11 H 11.5 V 13.5 H 3.5 Z",
            strokeBars: false,
            "Столбиком по правому краю",
            AlignSelectedColumnRight));
        row.Children.Add(new Border
        {
            Width = 1,
            Background = ColorUtil.FrozenBrush(Color.FromRgb(0x2E, 0x36, 0x41)),
            Margin = new Thickness(3, 3, 3, 3),
            SnapsToDevicePixels = true,
        });
        row.Children.Add(MakeAlignBtn(
            "M 1.5,2 V 14 M 14.5,2 V 14",
            "M 4,8 H 12 M 6.2,5.5 L 3.7,8 L 6.2,10.5 M 9.8,5.5 L 12.3,8 L 9.8,10.5",
            strokeBars: true,
            "Выровнять ширину по самому широкому из выделенных",
            MatchSelectedMaxWidth));

        var box = new Border
        {
            Background = ColorUtil.FrozenBrush(Color.FromRgb(0x1B, 0x20, 0x28)),
            BorderBrush = ColorUtil.FrozenBrush(Color.FromRgb(0x3A, 0x44, 0x52)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(4),
            SnapsToDevicePixels = true,
            Child = row,
        };
        box.Cursor = AppCursors.Default;

        _alignPopup = new Popup
        {
            PlacementTarget = _alignTool,
            Placement = PlacementMode.Left,
            HorizontalOffset = -4,
            StaysOpen = false,
            AllowsTransparency = true,
            Child = box,
        };
    }

    private void ShowTools(bool editing)
    {
        _toolbar.Visibility = editing ? Visibility.Visible : Visibility.Collapsed;
        UpdateSaveButtonVisibility();
        if (!editing)
        {
            if (_alignPopup != null) _alignPopup.IsOpen = false;
            SetBrush(false);
            _preview.Stop();
        }
    }

    private void CloseProjectsPanel()
    {
        if (ProjectsPanel.Visibility != Visibility.Visible) return;
        ProjectsPanel.Visibility = Visibility.Collapsed;
        ProjectsTab.IsActive = false;
    }

    private void ProjectsTab_Click(object sender, RoutedEventArgs e)
    {
        if (ProjectsPanel.Visibility == Visibility.Visible)
        {
            CloseProjectsPanel();
            return;
        }
        ProjectsPanel.Visibility = Visibility.Visible;
        ProjectsTab.IsActive = true;
        FadeIn(ProjectsPanel);
        var slide = new System.Windows.Media.TranslateTransform();
        ProjectsPanel.RenderTransform = slide;
        slide.BeginAnimation(System.Windows.Media.TranslateTransform.XProperty,
            new System.Windows.Media.Animation.DoubleAnimation(-40, 0, TimeSpan.FromMilliseconds(140)));
    }
}
