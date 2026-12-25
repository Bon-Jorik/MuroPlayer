using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MuroPlayer.Settings;

namespace MuroPlayer;

/// <summary>Правая панель инструментов режима редактирования.</summary>
public partial class MainWindow
{
    private readonly StackPanel _toolbar = new() { Margin = new Thickness(6, 0, 0, 0), Visibility = Visibility.Collapsed };
    private Button _cursorTool = null!, _brushTool = null!, _colorTool = null!;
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
        Tool("\uE8FD", "Выровнять выделенные столбиком", () =>
        {
            if (CurrentPage is not { } page) return;
            AlignSelectedColumn(page);
        });
        Tool("\uE740", "Единый размер: как у верхнего выделенного", () =>
        {
            if (CurrentPage is not { } page || Map.Selected.Count == 0) return;
            var first = Map.Selected.OrderBy(b => b.Y).ThenBy(b => b.X).First();
            var (w, h) = (first.Width, first.Height);
            Change(page, b => (b.Width, b.Height) = (w, h));
        });

        Map.Painted += old =>
        {
            if (CurrentPage is not { } page) return;
            _history.Colors(page, old);
            MarkDirty();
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

    private void ShowTools(bool editing)
    {
        _toolbar.Visibility = editing ? Visibility.Visible : Visibility.Collapsed;
        UpdateSaveButtonVisibility();
        if (!editing)
        {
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
