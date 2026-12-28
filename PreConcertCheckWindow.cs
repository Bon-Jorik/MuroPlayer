using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MuroPlayer.Audio;
using MuroPlayer.Model;
using MuroPlayer.Settings;

namespace MuroPlayer;

/// <summary>
/// Окно «Предконцертная проверка»:
/// диагностика аудиоустройств и плагинов BASS + глубокая декод-проверка всех звуков проекта
/// с поиском битых файлов, кривой обрезки, нулевой громкости и тишины, плюс переход к проблемному блоку.
/// </summary>
public sealed class PreConcertCheckWindow : Window
{
    private readonly Project _project;
    private readonly int _outputDevice;
    private readonly bool _canRelink;
    private readonly Action<SoundPage, SoundBlock> _jumpToBlock;
    private readonly Action _relinkRequested;
    private readonly Action _loudnessUpdated;

    private readonly Border _summaryCard;
    private readonly TextBlock _summaryTitle;
    private readonly TextBlock _summaryDetails;
    private readonly ProgressBar _progress;
    private readonly StackPanel _systemPanel;
    private readonly ListBox _issueList;
    private readonly TextBlock _emptyIssuesHint;
    private readonly Button _rerunBtn;
    private readonly Button _jumpBtn;
    private readonly Button _relinkBtn;

    private CancellationTokenSource? _cts;

    private sealed class IssueRow
    {
        public required PreConcertIssue Issue { get; init; }
        public string Badge => Issue.Severity switch
        {
            CheckSeverity.Error => "[ОШИБКА]",
            CheckSeverity.Warning => "[ВНИМАНИЕ]",
            _ => "[ИНФО]",
        };
        public Brush BadgeBrush => Issue.Severity switch
        {
            CheckSeverity.Error => ColorUtil.FrozenBrush(Color.FromRgb(0xE0, 0x52, 0x52)),
            CheckSeverity.Warning => ColorUtil.FrozenBrush(Color.FromRgb(0xF0, 0x9A, 0x3E)),
            _ => ColorUtil.FrozenBrush(Color.FromRgb(0x4A, 0x90, 0xE2)),
        };
        public override string ToString() => $"{Badge} {Issue.Title} — {Issue.Detail}";
    }

    public PreConcertCheckWindow(
        Project project,
        int outputDevice,
        bool canRelink,
        Action<SoundPage, SoundBlock> jumpToBlock,
        Action relinkRequested,
        Action loudnessUpdated)
    {
        _project = project;
        _outputDevice = outputDevice;
        _canRelink = canRelink;
        _jumpToBlock = jumpToBlock;
        _relinkRequested = relinkRequested;
        _loudnessUpdated = loudnessUpdated;

        Title = $"Предконцертная проверка — {project.Name}";
        Icon = App.AppIcon;
        Width = 680;
        Height = 560;
        MinWidth = 540;
        MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = ColorUtil.FrozenBrush(Color.FromRgb(0x14, 0x17, 0x1C));
        Foreground = ColorUtil.FrozenBrush(Color.FromRgb(0xE6, 0xE6, 0xE6));

        var cardBg = ColorUtil.FrozenBrush(Color.FromRgb(0x1B, 0x20, 0x28));
        var cardBorder = ColorUtil.FrozenBrush(Color.FromRgb(0x2E, 0x36, 0x41));
        var muted = ColorUtil.FrozenBrush(Color.FromRgb(0x9A, 0xA5, 0xB1));

        var dock = new DockPanel { Margin = new Thickness(14) };

        // Сводка сверху
        _summaryTitle = new TextBlock
        {
            Text = "Идёт проверка…",
            FontSize = 15,
            FontWeight = FontWeights.Bold,
            Foreground = Brushes.White,
        };
        _summaryDetails = new TextBlock
        {
            Text = "Открытие и анализ аудиофайлов в BASS…",
            FontSize = 12.5,
            Foreground = muted,
            Margin = new Thickness(0, 4, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        _progress = new ProgressBar
        {
            Height = 6,
            Margin = new Thickness(0, 8, 0, 0),
            Background = ColorUtil.FrozenBrush(Color.FromRgb(0x10, 0x13, 0x18)),
            Foreground = ColorUtil.FrozenBrush(Color.FromRgb(0xF0, 0x8A, 0x3A)),
            BorderBrush = cardBorder,
            BorderThickness = new Thickness(1),
        };

        var summaryStack = new StackPanel();
        summaryStack.Children.Add(_summaryTitle);
        summaryStack.Children.Add(_summaryDetails);
        summaryStack.Children.Add(_progress);
        _summaryCard = new Border
        {
            Background = cardBg,
            BorderBrush = cardBorder,
            BorderThickness = new Thickness(1.5),
            Padding = new Thickness(12, 10, 12, 10),
            Margin = new Thickness(0, 0, 0, 10),
            Child = summaryStack,
        };
        DockPanel.SetDock(_summaryCard, Dock.Top);
        dock.Children.Add(_summaryCard);

        // Секция «Система и устройства»
        _systemPanel = new StackPanel();
        var sysCard = new Border
        {
            Background = cardBg,
            BorderBrush = cardBorder,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 8, 12, 8),
            Margin = new Thickness(0, 0, 0, 10),
            Child = _systemPanel,
        };
        DockPanel.SetDock(sysCard, Dock.Top);
        dock.Children.Add(sysCard);

        // Нижняя панель кнопок
        var btnBar = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        var rightBtns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var leftBtns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left };

        _rerunBtn = new Button { Content = "Повторить", IsEnabled = false };
        _rerunBtn.Click += (_, _) => StartCheck();

        _jumpBtn = new Button { Content = "Перейти к блоку", IsEnabled = false };
        _jumpBtn.Click += (_, _) => JumpToSelected();

        _relinkBtn = new Button
        {
            Content = "Найти звуки…",
            Visibility = Visibility.Collapsed,
            ToolTip = "Перепривязать отсутствующие аудиофайлы из выбранной папки",
        };
        _relinkBtn.Click += (_, _) =>
        {
            _relinkRequested();
            StartCheck();
        };

        var closeBtn = new Button { Content = "Закрыть" };
        closeBtn.Click += (_, _) => Close();

        leftBtns.Children.Add(_rerunBtn);
        leftBtns.Children.Add(_jumpBtn);
        leftBtns.Children.Add(_relinkBtn);
        rightBtns.Children.Add(closeBtn);

        DockPanel.SetDock(rightBtns, Dock.Right);
        btnBar.Children.Add(rightBtns);
        btnBar.Children.Add(leftBtns);
        DockPanel.SetDock(btnBar, Dock.Bottom);
        dock.Children.Add(btnBar);

        // Список проблемных блоков (центр)
        var issuesGrid = new Grid();
        _issueList = new ListBox
        {
            Background = cardBg,
            BorderBrush = cardBorder,
            BorderThickness = new Thickness(1),
            Foreground = Foreground,
            FontSize = 12.5,
        };
        if (Application.Current?.TryFindResource("RowItem") is Style rowStyle)
            _issueList.ItemContainerStyle = rowStyle;
        _issueList.SelectionChanged += (_, _) =>
            _jumpBtn.IsEnabled = _issueList.SelectedItem is IssueRow r && r.Issue.Page != null && r.Issue.Block != null;
        _issueList.MouseDoubleClick += (_, _) => JumpToSelected();

        _emptyIssuesHint = new TextBlock
        {
            Text = "",
            Foreground = muted,
            FontSize = 13,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
        };

        issuesGrid.Children.Add(_issueList);
        issuesGrid.Children.Add(_emptyIssuesHint);
        dock.Children.Add(issuesGrid);

        Content = dock;
        WindowChromeHelper.Apply(this, allowMinimize: true, closeOnEscape: true);

        Loaded += (_, _) => StartCheck();
        Closed += (_, _) =>
        {
            _cts?.Cancel();
            _cts?.Dispose();
            _cts = null;
        };
    }

    private void JumpToSelected()
    {
        if (_issueList.SelectedItem is not IssueRow { Issue: { Page: { } page, Block: { } block } }) return;
        _jumpToBlock(page, block);
    }

    private async void StartCheck()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        var cts = new CancellationTokenSource();
        _cts = cts;

        _rerunBtn.IsEnabled = false;
        _jumpBtn.IsEnabled = false;
        _relinkBtn.Visibility = Visibility.Collapsed;
        _issueList.ItemsSource = null;
        _emptyIssuesHint.Visibility = Visibility.Collapsed;
        _systemPanel.Children.Clear();
        _summaryCard.BorderBrush = ColorUtil.FrozenBrush(Color.FromRgb(0x2E, 0x36, 0x41));
        _summaryTitle.Text = "Выполняется глубокая проверка…";
        _summaryDetails.Text = "Декодирование аудиофайлов через BASS…";
        _progress.IsIndeterminate = true;
        _progress.Visibility = Visibility.Visible;

        var progress = new Progress<(int Done, int Total, string Current)>(p =>
        {
            if (cts.IsCancellationRequested) return;
            _progress.IsIndeterminate = false;
            _progress.Maximum = Math.Max(1, p.Total);
            _progress.Value = p.Done;
            _summaryDetails.Text = p.Total > 0 ? $"Проверка {p.Done}/{p.Total}: {p.Current}" : "В проекте нет звуков.";
        });

        try
        {
            var report = await Task.Run(() => PreConcertChecker.Run(_project, _outputDevice, cts.Token, progress), cts.Token);
            if (cts.IsCancellationRequested) return;

            RenderReport(report);
            if (report.LoudnessFilled > 0)
                _loudnessUpdated();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _summaryTitle.Text = "Ошибка проверки";
            _summaryDetails.Text = ex.Message;
            _summaryCard.BorderBrush = ColorUtil.FrozenBrush(Color.FromRgb(0xD6, 0x45, 0x45));
        }
        finally
        {
            _progress.Visibility = Visibility.Collapsed;
            _rerunBtn.IsEnabled = true;
        }
    }

    private void RenderReport(PreConcertReport report)
    {
        _systemPanel.Children.Clear();
        foreach (var item in report.SystemChecks)
        {
            var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
            var (glyph, color) = item.Severity switch
            {
                CheckSeverity.Ok => ("✓", Color.FromRgb(0x5F, 0xB3, 0x6A)),
                CheckSeverity.Warning => ("!", Color.FromRgb(0xF0, 0x9A, 0x3E)),
                CheckSeverity.Error => ("✕", Color.FromRgb(0xE0, 0x52, 0x52)),
                _ => ("i", Color.FromRgb(0x4A, 0x90, 0xE2)),
            };
            var icon = new TextBlock
            {
                Text = glyph,
                Width = 18,
                FontWeight = FontWeights.Bold,
                Foreground = ColorUtil.FrozenBrush(color),
            };
            var title = new TextBlock
            {
                Text = item.Title + ": ",
                FontWeight = FontWeights.SemiBold,
                Foreground = Foreground,
            };
            var detail = new TextBlock
            {
                Text = item.Detail,
                Foreground = ColorUtil.FrozenBrush(Color.FromRgb(0x9A, 0xA5, 0xB1)),
                TextWrapping = TextWrapping.Wrap,
            };
            DockPanel.SetDock(icon, Dock.Left);
            DockPanel.SetDock(title, Dock.Left);
            row.Children.Add(icon);
            row.Children.Add(title);
            row.Children.Add(detail);
            _systemPanel.Children.Add(row);
        }

        if (report.ErrorCount > 0)
        {
            _summaryCard.BorderBrush = ColorUtil.FrozenBrush(Color.FromRgb(0xD6, 0x45, 0x45));
            _summaryTitle.Text = $"Обнаружены критические проблемы ({report.ErrorCount})";
            UiSounds.Play(UiSoundKind.Error);
        }
        else if (report.WarningCount > 0)
        {
            _summaryCard.BorderBrush = ColorUtil.FrozenBrush(Color.FromRgb(0xF0, 0x9A, 0x3E));
            _summaryTitle.Text = $"Есть предупреждения ({report.WarningCount})";
            UiSounds.Play(UiSoundKind.Warning);
        }
        else
        {
            _summaryCard.BorderBrush = ColorUtil.FrozenBrush(Color.FromRgb(0x5F, 0xB3, 0x6A));
            _summaryTitle.Text = "Готово к концерту";
            UiSounds.Play(UiSoundKind.Save);
        }

        string lufsNote = report.LoudnessFilled > 0 ? $" · проанализировано LUFS: {report.LoudnessFilled}" : "";
        _summaryDetails.Text = $"Блоков: {report.TotalBlocks} (уникальных файлов: {report.DecodedFiles}) · ошибок: {report.ErrorCount} · предупреждений: {report.WarningCount}{lufsNote}";

        var rows = report.BlockIssues.Select(i => new IssueRow { Issue = i }).ToList();
        _issueList.ItemsSource = rows;

        if (rows.Count == 0)
        {
            _emptyIssuesHint.Text = report.TotalBlocks == 0
                ? "В проекте пока нет звуковых блоков."
                : "Все аудиофайлы открываются, обрезка корректна, тишины не обнаружено.";
            _emptyIssuesHint.Visibility = Visibility.Visible;
        }
        else
        {
            _emptyIssuesHint.Visibility = Visibility.Collapsed;
            _issueList.SelectedIndex = 0;
        }

        _relinkBtn.Visibility = report.MissingFileCount > 0 && _canRelink ? Visibility.Visible : Visibility.Collapsed;
    }
}
