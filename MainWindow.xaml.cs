using System.ComponentModel;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using MuroPlayer.Audio;
using MuroPlayer.Model;
using MuroPlayer.Settings;
using MuroPlayer.Storage;

namespace MuroPlayer;

public partial class MainWindow : Window
{
    private static readonly string[] AudioExtensions =
        { ".mp3", ".wav", ".flac", ".ogg", ".opus", ".m4a", ".aac", ".wma", ".aif", ".aiff", ".mp2", ".mp1" };

    private sealed class PageEntry : INotifyPropertyChanged
    {
        private bool _isPlaying;
        public SoundPage Page { get; }
        public string? Hotkey { get; }
        public bool IsPlaying
        {
            get => _isPlaying;
            set
            {
                if (_isPlaying == value) return;
                _isPlaying = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsPlaying)));
            }
        }
        public PageEntry(SoundPage page, string? hotkey) { Page = page; Hotkey = hotkey; }
        public event PropertyChangedEventHandler? PropertyChanged;
        public override string ToString() => Hotkey != null ? $"[{Hotkey}] {Page.Name}" : Page.Name;
    }

    private const string PageDragFormat = "MuroPlayer.PageEntry";

    private readonly DispatcherTimer _autosaveTimer;
    private readonly DispatcherTimer _audioTimer;
    private readonly DispatcherTimer _deviceTimer;
    private readonly MainStream _main = new();
    private readonly SoundCache _cache = new();
    private readonly StringBuilder _statusBuilder = new(160);
    private readonly List<PlayingInfo> _playingBuffer = new(8);
    private readonly HashSet<Guid> _playingIds = new();
    private List<PageEntry> _pageEntries = new();
    private Point _dragStart;
    private PageEntry? _dragEntry;
    private bool _rehearsalPressed;
    private bool _rehearsalDragging;
    private Point _rehearsalDragStart;
    private System.Windows.Controls.Primitives.Popup? _dragBadge;
    private Border? _dragBadgeBorder;
    private TextBlock? _dragBadgeIcon;
    private TextBlock? _dragBadgeText;
    private string _lastNowPlaying = "";
    private int _lastErrorVersion = -1;
    private IReadOnlyList<ProjectInfo> _projects = Array.Empty<ProjectInfo>();
    private Project? _project;
    private bool _editMode;
    private bool _initialized;
    private readonly EditHistory _history = new();
    private bool _refreshing;
    private DateTime _dirtySince = DateTime.Now;
    private RehearsalWindow? _rehearsal;
    private AudioSettingsWindow? _audio;
    private HelpWindow? _help;

    public MainWindow()
    {
        InitializeComponent();
        AppCursors.ApplyTo(this);

        string customDir = AppSettings.Current.ProjectsDirectory;
        if (!string.IsNullOrWhiteSpace(customDir))
            ProjectStore.RootDirectory = customDir;
        try { ProjectStore.EnsureDirectory(); }
        catch (Exception ex) { ShowError("Не удалось создать папку проектов", ex); }

        _autosaveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _autosaveTimer.Tick += (_, _) => AutoSave();
        _autosaveTimer.Start();

        // Звук: основной поток, фоновая загрузка звуков страницы, кадровая отрисовка подсветки.
        _main.SetVolume((float)AppSettings.Current.MainVolume);
        ApplyAudioSettings();
        _audioTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(10) };
        _audioTimer.Tick += (_, _) => { _main.Update(); _extra.Update(); _loop.Update(); };
        _audioTimer.Start();

        _deviceTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _deviceTimer.Tick += (_, _) => CheckOutputDevice();
        _deviceTimer.Start();

        CompositionTarget.Rendering += OnFrame;

        Map.BlockClicked += OnMapBlockClicked;
        Map.EmptyClicked += OnMapEmptyClicked;
        Map.RightPressed += OnMapRightPressed;
        Map.GeometryChanged += OnMapGeometryChanged;
        Map.MenuRequested += ShowMapMenu;
        SetupTools();
        SetupHeader();
        SetupEffects();
        SetupWindowPlace();
        Map.ViewChanged += OnMapViewChanged;

        SetEditMode(false);
        _initialized = true;
        RefreshProjectList();
        OpenInitialProject();
    }

    private SoundPage? CurrentPage => (PageTabs.SelectedItem as PageEntry)?.Page;

    private static bool SamePath(string? a, string? b) =>
        a != null && b != null && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private void SetStatus(string text) => StatusText.Text = text;

    private void ShowError(string what, Exception ex) =>
        AppDialog.Show(this, $"{what}:\n{ex.Message}", "Ошибка", MessageBoxButton.OK, MessageBoxImage.Warning);

    // =====================================================================
    // Режим редактирования
    // =====================================================================

    private void EditModeButton_Click(object sender, RoutedEventArgs e) => SetEditMode(!_editMode);

    private void SetEditMode(bool on)
    {
        if (_initialized)
        {
            // При выходе из редактирования успеваем проиграть подтверждающий щелчок, затем включаем тишину плеера.
            if (on)
            {
                UiSounds.IsEditMode = true;
                UiSounds.Play(UiSoundKind.ModeEdit);
            }
            else
            {
                UiSounds.Play(UiSoundKind.ModePlayer);
                UiSounds.IsEditMode = false;
            }
        }
        else
        {
            UiSounds.IsEditMode = on;
        }

        _editMode = on;
        if (on)
            EditModeButton.Background = ColorUtil.FrozenBrush(Color.FromRgb(0xC0, 0x60, 0x1A));
        else
            EditModeButton.ClearValue(BackgroundProperty);
        ShowModePopup(on ? "РЕЖИМ РЕДАКТИРОВАНИЯ" : "РЕЖИМ ПЛЕЕРА");
        Map.ShowOrigin = on;
        ShowTools(on);
        Map.TriggerOnPress = !on; // в плеере звук стартует сразу при нажатии
        UpdateButtons();
        UpdateHint();
    }

    private void UpdateButtons()
    {
        bool hasProject = _project != null;
        NewProjectButton.IsEnabled = _editMode;
        RenameProjectButton.IsEnabled = _editMode && hasProject;
        CopyProjectButton.IsEnabled = _editMode && hasProject;
        DeleteProjectButton.IsEnabled = _editMode && hasProject;
        AuditProjectButton.IsEnabled = hasProject;
        RelinkProjectButton.IsEnabled = _editMode && hasProject;
        CollectMediaButton.IsEnabled = _editMode && hasProject;
        AddPageButton.Visibility = _editMode ? Visibility.Visible : Visibility.Collapsed;
        AddPageButton.IsEnabled = _editMode && hasProject;
        _toolbar.IsEnabled = CurrentPage != null;
        SaveButton.IsEnabled = hasProject;
        UpdateSaveButtonVisibility();
    }

    private void UpdateHint()
    {
        if (_project == null)
            HintText.Text = _editMode
                ? "Нет проекта. Нажмите «Новый», чтобы создать."
                : "Нет проекта. Включите режим редактирования (кнопка P или клавиша ~) и создайте проект.";
        else if (_project.Pages.Count == 0)
            HintText.Text = _editMode ? "В проекте нет страниц. Нажмите «+ Страница»." : "В проекте нет страниц.";
        else
            HintText.Text = "";
    }

    // =====================================================================
    // Проекты
    // =====================================================================

    private void OpenInitialProject()
    {
        string last = AppSettings.Current.LastProject;
        var info = _projects.FirstOrDefault(p => Path.GetFileName(p.FilePath) == last) ?? _projects.FirstOrDefault();
        if (info != null)
            OpenProject(info.FilePath);
        else
            ShowProject(null);
    }

    private void RefreshProjectList()
    {
        _refreshing = true;
        _projects = ProjectStore.List();
        ProjectList.ItemsSource = _projects;
        ProjectList.SelectedItem = _projects.FirstOrDefault(p => SamePath(p.FilePath, _project?.FilePath));
        _refreshing = false;
    }

    private void ShowProject(Project? project)
    {
        _project = project;
        _history.Clear();
        _preview.Stop();
        Map.ClearPlayed();
        _dirtySince = DateTime.Now;
        if (project != null)
            AppSettings.Current.LastProject = Path.GetFileName(project.FilePath);
        RefreshProjectList();
        RefreshPages(0);
        UpdateTitle();
        UpdateButtons();
        UpdateHint();
    }

    private bool OpenProject(string path)
    {
        if (!ConfirmLeaveProject()) return false;

        Project project;
        try
        {
            project = ProjectStore.Load(path, out bool fromBackup);
            if (fromBackup)
                AppDialog.Show(this,
                    "Основной файл проекта повреждён. Открыта резервная копия (.bak).\nСохраните проект, чтобы восстановить файл.",
                    "Проект восстановлен", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            ShowError("Не удалось открыть проект", ex);
            return false;
        }

        ShowProject(project);
        SetStatus($"Открыт проект «{project.Name}»");
        return true;
    }

    private void ProjectList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshing) return;
        if (ProjectList.SelectedItem is not ProjectInfo info) return;
        if (SamePath(info.FilePath, _project?.FilePath)) return;
        if (!OpenProject(info.FilePath))
            RefreshProjectList(); // вернуть выделение на открытый проект
    }

    private void SelectProjectByIndex(int index)
    {
        if (index < 0 || index >= _projects.Count) return;
        if (SamePath(_projects[index].FilePath, _project?.FilePath)) return;
        if (!OpenProject(_projects[index].FilePath))
            RefreshProjectList();
    }

    /// <summary>Спрашивает про несохранённые изменения. false = пользователь отменил действие.</summary>
    private bool ConfirmLeaveProject()
    {
        if (_project is not { IsDirty: true }) return true;

        var answer = AppDialog.Show(this, $"Сохранить изменения в проекте «{_project.Name}»?",
            "Несохранённые изменения", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        if (answer == MessageBoxResult.Cancel) return false;
        if (answer == MessageBoxResult.Yes) return SaveProject();
        return true;
    }

    private bool SaveProject(bool silent = false)
    {
        if (_project == null) return true;
        try
        {
            ProjectStore.Save(_project);
        }
        catch (Exception ex)
        {
            if (silent) SetStatus("Не удалось сохранить: " + ex.Message);
            else ShowError("Не удалось сохранить проект", ex);
            return false;
        }
        UpdateTitle();
        UpdateSaveButtonVisibility();
        if (!silent)
        {
            UiSounds.Play(UiSoundKind.Save);
            SetStatus($"Сохранено в {DateTime.Now:HH:mm:ss}");
        }
        return true;
    }

    private void AutoSave()
    {
        int seconds = AppSettings.Current.AutoSaveSeconds;
        if (seconds <= 0 || _project is not { IsDirty: true }) return;
        if ((DateTime.Now - _dirtySince).TotalSeconds < seconds) return;
        if (SaveProject(silent: true))
            SetStatus($"Автосохранено в {DateTime.Now:HH:mm:ss}");
    }

    private void MarkDirty()
    {
        if (_project == null) return;
        if (!_project.IsDirty) _dirtySince = DateTime.Now;
        _project.IsDirty = true;
        UpdateTitle();
        UpdateSaveButtonVisibility();
    }

    private void UpdateTitle()
    {
        if (_project == null)
        {
            ProjectTitle.Text = "Проект не выбран";
            Title = "MuroPlayer";
            return;
        }
        string star = _project.IsDirty ? " *" : "";
        ProjectTitle.Text = $"Проект: {_project.Name}{star}";
        Title = $"MuroPlayer: {_project.Name}{star}";
    }

    private void SaveButton_Click(object sender, RoutedEventArgs e) => SaveProject();

    private void NewProjectButton_Click(object sender, RoutedEventArgs e) => NewProject();
    private void RenameProjectButton_Click(object sender, RoutedEventArgs e) => RenameProject();
    private void CopyProjectButton_Click(object sender, RoutedEventArgs e) => CopyProject();
    private void DeleteProjectButton_Click(object sender, RoutedEventArgs e) => DeleteProject();
    private void ResetPlayedButton_Click(object sender, RoutedEventArgs e) => ResetPlayed();

    private void ResetPlayed()
    {
        Map.ClearPlayed();
        ResetPlayedButton.IsEnabled = false;
        SetStatus("Отметки сыгранных блоков сброшены");
    }

    private void AuditProjectButton_Click(object sender, RoutedEventArgs e)
    {
        if (_project == null) return;
        var (total, missing) = ProjectStore.AuditFiles(_project);
        if (missing.Count == 0)
        {
            AppDialog.Show(this, $"Проверено звуков на всех страницах: {total}.\nВсе файлы найдены.",
                "Проверка звуков", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var sb = new StringBuilder();
        sb.AppendLine($"Проверено звуков: {total}. Не найдено: {missing.Count}.");
        sb.AppendLine();
        int shown = Math.Min(missing.Count, 20);
        for (int i = 0; i < shown; i++)
        {
            var m = missing[i];
            sb.AppendLine($"• [{m.PageName}] {m.BlockName}: {(string.IsNullOrEmpty(m.FilePath) ? "(путь пуст)" : m.FilePath)}");
        }
        if (missing.Count > shown)
            sb.AppendLine($"… и ещё {missing.Count - shown}.");
        sb.AppendLine();
        sb.Append("В режиме редактирования используйте «Найти звуки…», чтобы перепривязать файлы из новой папки.");

        AppDialog.Show(this, sb.ToString(), "Проверка звуков", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private void RelinkProjectButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_editMode || _project == null) return;
        var dlg = new OpenFolderDialog { Title = "Выберите папку для поиска отсутствующих звуков" };
        if (dlg.ShowDialog(this) != true) return;

        int found = ProjectStore.RelinkMissingFiles(_project, dlg.FolderName);
        if (found == 0)
        {
            SetStatus("Отсутствующих файлов в выбранной папке не найдено.");
            return;
        }
        MarkDirty();
        RefreshBlocks();
        SetStatus($"Перепривязано звуков: {found}");
    }

    private void CollectMediaButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_editMode || _project == null) return;
        var answer = AppDialog.Show(this,
            $"Скопировать все звуки проекта «{_project.Name}» в подпапку рядом с файлом проекта?\n" +
            "Пути станут относительными, и проект можно будет переносить на другой ПК.",
            "Собрать звуки", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return;

        try
        {
            var (copied, missing) = ProjectStore.CollectMedia(_project);
            if (copied > 0) MarkDirty();
            SaveProject();
            RefreshBlocks();
            SetStatus(missing > 0
                ? $"Скопировано: {copied}, не найдено на диске: {missing}"
                : $"Звуки собраны (скопировано: {copied}) и проект сохранён");
        }
        catch (Exception ex)
        {
            ShowError("Не удалось собрать звуки", ex);
        }
    }

    private void NewProject()
    {
        if (!_editMode) return;
        if (!ConfirmLeaveProject()) return;

        string? name = InputDialog.Ask(this, "Новый проект", "Название проекта:", ProjectStore.UniqueName("Новый проект"));
        if (name == null) return;

        Project project;
        try { project = ProjectStore.CreateNew(name); }
        catch (Exception ex) { ShowError("Не удалось создать проект", ex); return; }

        ShowProject(project);
        SetStatus($"Создан проект «{project.Name}»");
    }

    private void RenameProject()
    {
        if (!_editMode || _project == null) return;
        string? name = InputDialog.Ask(this, "Переименовать проект", "Новое название проекта:", _project.Name);
        if (name == null || name == _project.Name) return;

        try { ProjectStore.Rename(_project, name); }
        catch (Exception ex) { ShowError("Не удалось переименовать проект", ex); return; }

        AppSettings.Current.LastProject = Path.GetFileName(_project.FilePath);
        RefreshProjectList();
        UpdateTitle();
        SetStatus("Проект переименован и сохранён");
    }

    private void CopyProject()
    {
        if (!_editMode || _project == null) return;
        string? name = InputDialog.Ask(this, "Копия проекта", "Название копии:", ProjectStore.UniqueName(_project.Name + " (копия)"));
        if (name == null) return;

        try { ProjectStore.Copy(_project, name); }
        catch (Exception ex) { ShowError("Не удалось создать копию", ex); return; }

        RefreshProjectList();
        SetStatus($"Создана копия «{name}» (с текущим состоянием проекта)");
    }

    private void DeleteProject()
    {
        if (!_editMode || _project == null) return;
        var answer = AppDialog.Show(this,
            $"Удалить проект «{_project.Name}»?\nФайл будет перемещён в папку PROJECT\\_trash.",
            "Удаление проекта", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (answer != MessageBoxResult.Yes) return;

        StopEverything();
        try { ProjectStore.Delete(_project.FilePath); }
        catch (Exception ex) { ShowError("Не удалось удалить проект", ex); return; }

        string name = _project.Name;
        _project = null;
        AppSettings.Current.LastProject = "";
        RefreshProjectList();

        var next = _projects.FirstOrDefault();
        if (next != null) OpenProject(next.FilePath);
        else ShowProject(null);
        SetStatus($"Проект «{name}» удалён");
    }

    // =====================================================================
    // Страницы
    // =====================================================================

    private void RefreshPages(int selectIndex)
    {
        _refreshing = true;
        var entries = new List<PageEntry>();
        if (_project != null)
        {
            for (int i = 0; i < _project.Pages.Count; i++)
                entries.Add(new PageEntry(_project.Pages[i], HotkeyList.LabelFor(AppSettings.Current.PageHotkeys, i)));
        }
        _pageEntries = entries;
        PageTabs.ItemsSource = entries;
        if (entries.Count > 0)
        {
            PageTabs.SelectedIndex = Math.Clamp(selectIndex, 0, entries.Count - 1);
            PageTabs.ScrollIntoView(PageTabs.SelectedItem);
        }
        _refreshing = false;

        RefreshBlocks();
        UpdateButtons();
        UpdateHint();
    }

    private void PageTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshing) return;
        UiSounds.Play(UiSoundKind.Tab);
        RefreshBlocks();
        UpdateButtons();
    }

    private void SelectPage(int index)
    {
        if (_project == null || index < 0 || index >= _project.Pages.Count) return;
        PageTabs.SelectedIndex = index;
    }

    private void PageTabs_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source &&
            ItemsControl.ContainerFromElement(PageTabs, source) is ListBoxItem item)
        {
            item.IsSelected = true;
        }
    }

    private void PageTabs_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (!_editMode || _project == null)
            e.Handled = true; // меню только в режиме редактирования
    }

    private void NewPage_Click(object sender, RoutedEventArgs e) => NewPage();
    private void RenamePage_Click(object sender, RoutedEventArgs e) => RenamePage();
    private void DuplicatePage_Click(object sender, RoutedEventArgs e) => DuplicatePage();
    private void MovePageLeft_Click(object sender, RoutedEventArgs e) => MovePage(-1);
    private void MovePageRight_Click(object sender, RoutedEventArgs e) => MovePage(1);
    private void DeletePage_Click(object sender, RoutedEventArgs e) => DeletePage();

    private void NewPage()
    {
        if (!_editMode || _project == null) return;
        string? name = InputDialog.Ask(this, "Новая страница", "Название страницы:", $"Страница {_project.Pages.Count + 1}");
        if (name == null) return;

        _project.Pages.Add(new SoundPage { Name = name });
        MarkDirty();
        RefreshPages(_project.Pages.Count - 1);
    }

    private void RenamePage()
    {
        var page = CurrentPage;
        if (!_editMode || _project == null || page == null) return;
        string? name = InputDialog.Ask(this, "Переименовать страницу", "Новое название страницы:", page.Name);
        if (name == null || name == page.Name) return;

        page.Name = name;
        MarkDirty();
        RefreshPages(PageTabs.SelectedIndex);
    }

    private void DuplicatePage()
    {
        var page = CurrentPage;
        if (!_editMode || _project == null || page == null) return;

        int index = PageTabs.SelectedIndex;
        _project.Pages.Insert(index + 1, page.Clone(page.Name + " (копия)"));
        MarkDirty();
        RefreshPages(index + 1);
    }

    private void MovePage(int delta)
    {
        if (!_editMode || _project == null) return;
        int index = PageTabs.SelectedIndex;
        int target = index + delta;
        if (index < 0 || target < 0 || target >= _project.Pages.Count) return;

        (_project.Pages[index], _project.Pages[target]) = (_project.Pages[target], _project.Pages[index]);
        MarkDirty();
        RefreshPages(target);
    }

    private void DeletePage()
    {
        var page = CurrentPage;
        if (!_editMode || _project == null || page == null) return;

        if (page.Blocks.Count > 0)
        {
            var answer = AppDialog.Show(this,
                $"Удалить страницу «{page.Name}» вместе со звуками ({page.Blocks.Count})?",
                "Удаление страницы", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (answer != MessageBoxResult.Yes) return;
        }

        int index = PageTabs.SelectedIndex;
        _project.Pages.Remove(page);
        _history.RemovePage(page);
        MarkDirty();
        RefreshPages(index);
    }

    // =====================================================================
    // Звуки на странице
    // =====================================================================

    /// <summary>Перерисовывает карту без перезапуска фоновой загрузки звуков (для сдвига, цвета, выравнивания).</summary>
    private void RefreshMapOnly()
    {
        var page = CurrentPage;
        PageHeader.Text = page == null ? "" : $"{page.Name}: звуков {page.Blocks.Count}";
        Map.InvalidateBlocks();
    }

    private void RefreshBlocks()
    {
        var page = CurrentPage;
        PageHeader.Text = page == null ? "" : $"{page.Name}: звуков {page.Blocks.Count}";
        Map.SetBlocks(page?.Blocks, page?.ViewX ?? 0, page?.ViewY ?? 0, page?.Zoom ?? 1.0);
        PrepareCurrentPage();
    }

    // =====================================================================
    // Воспроизведение
    // =====================================================================

    private static AudioDeviceInfo? ResolveOutputDevice(string name)
    {
        if (name == AppSettings.NoDevice) return null;
        var devices = AudioEngine.GetOutputDevices();
        return devices.FirstOrDefault(d => d.Name == name)
               ?? devices.FirstOrDefault(d => d.IsDefault)
               ?? devices.FirstOrDefault();
    }

    /// <summary>Применяет настройки основного потока и устройства. При смене устройства или тона звуки открываются заново.</summary>
    private void ApplyAudioSettings(bool forceReinit = false)
    {
        var s = AppSettings.Current;
        _main.DefaultFadeInMs = s.MainFadeInMs;
        _main.DefaultFadeOutMs = s.MainFadeOutMs;
        _main.Crossfade = s.Crossfade;
        ApplyStreamSettings();
        ApplyHeader();
        Map.ApplyAppearance();
        AppCursors.ApplyAll();

        int device = ResolveOutputDevice(s.OutputDevice)?.Index ?? 0;
        if (forceReinit)
        {
            StopEverything();
            UiSounds.InvalidateDevice();
            if (_cache.Device > 0) AudioEngine.ResetDevice(_cache.Device);
            if (device > 0) AudioEngine.ResetDevice(device);
            _cache.Reset();
            _cache.SetDevice(device);
        }
        else if (device != _cache.Device)
        {
            StopEverything();
            _cache.SetDevice(device);
        }
        if (s.MainPreservePitch != _cache.PreservePitch)
        {
            _main.HardStopAll();
            _cache.SetPreservePitch(s.MainPreservePitch);
        }
        CheckOutputDevice();
    }

    private void CheckOutputDevice()
    {
        string configured = AppSettings.Current.OutputDevice;
        if (configured == AppSettings.NoDevice)
        {
            DeviceWarningText.Text = "Устройство вывода плеера не используется. Выберите устройство в «Настройки».";
            DeviceWarningBanner.Visibility = Visibility.Visible;
            return;
        }
        if (_cache.Device < 1 || !AudioEngine.IsDeviceAvailable(_cache.Device))
        {
            DeviceWarningText.Text = "Устройство вывода недоступно или отключено. Нажмите «Переподключить» или выберите другое.";
            DeviceWarningBanner.Visibility = Visibility.Visible;
            return;
        }
        DeviceWarningBanner.Visibility = Visibility.Collapsed;
    }

    private void ReconnectDevice_Click(object sender, RoutedEventArgs e)
    {
        ApplyAudioSettings(forceReinit: true);
        PrepareCurrentPage();
        SetStatus(_cache.Device > 0 && AudioEngine.IsDeviceAvailable(_cache.Device)
            ? "Устройство вывода переподключено"
            : "Не удалось найти доступное устройство вывода");
    }

    /// <summary>Открывает звуки текущей страницы заранее в фоне, чтобы клик не ждал диск.</summary>
    private void PrepareCurrentPage()
    {
        var page = CurrentPage;
        if (page == null)
        {
            _cache.Retain(Array.Empty<Guid>());
            return;
        }
        _cache.Retain(page.Blocks.Select(b => b.Id));
        _cache.Prepare(page.Blocks);
    }

    private void PlayBlock(SoundBlock block)
    {
        var player = _cache.Get(block, out string? error);
        if (player == null)
        {
            UiSounds.Play(UiSoundKind.Error);
            SetStatus($"Не удалось запустить «{block.Name}»: {error}");
            return;
        }
        _main.Play(block, player);
        Map.MarkPlayed(block.Id);
    }

    private void OnMapBlockClicked(SoundBlock block)
    {
        if (_editMode) return;
        if (StreamFor(Keyboard.Modifiers) is { } stream)
        {
            PlayIn(stream, block);
            return;
        }
        PlayBlock(block);
    }

    private void OnMapEmptyClicked()
    {
        if (_editMode)
        {
            _preview.Stop();
            return;
        }
        if (StreamFor(Keyboard.Modifiers) is { } stream) stream.Stop();
        else _main.Stop();
    }

    private void OnMapRightPressed(SoundBlock? block)
    {
        if (_editMode) return;
        if (StreamFor(Keyboard.Modifiers) is { } stream)
        {
            // По ТЗ: Shift+ПКМ и Ctrl+ПКМ останавливают блок (или весь поток при клике мимо) с фейдом.
            stream.Stop(block);
            return;
        }
        if (block == null) return;
        // Обычный ПКМ: только по блоку, который сейчас играет или стоит на паузе.
        if (block.Id != _main.CurrentBlock?.Id) return;
        _main.TogglePause(withFade: false);
    }

    private void OnMapGeometryChanged(IReadOnlyList<(SoundBlock Block, BlockRect Old)> changed)
    {
        if (CurrentPage is not { } page) return;
        _history.Geometry(page, changed);
        MarkDirty();
        RefreshMapOnly();
    }

    private void Undo()
    {
        if (CurrentPage is not { } page) return;
        if (!_history.Undo(page))
        {
            SetStatus("Отменять нечего");
            return;
        }
        MarkDirty();
        RefreshBlocks();
    }

    private void Redo()
    {
        if (CurrentPage is not { } page) return;
        if (!_history.Redo(page))
        {
            SetStatus("Повторять нечего");
            return;
        }
        MarkDirty();
        RefreshBlocks();
    }

    private void OnMapViewChanged()
    {
        var page = CurrentPage;
        if (page == null) return;
        // Положение карты запоминается в странице и сохраняется вместе с проектом, но не считается правкой.
        page.ViewX = Map.ViewX;
        page.ViewY = Map.ViewY;
        page.Zoom = Map.Zoom;
    }

    /// <summary>Каждый кадр: подсветка играющих блоков, индикация ошибок и строка состояния.</summary>
    private void OnFrame(object? sender, EventArgs e)
    {
        UpdateHeader();

        int errVer = _cache.ErrorVersion;
        if (errVer != _lastErrorVersion)
        {
            _lastErrorVersion = errVer;
            Map.SetErrorIds(_cache.GetErrorIds());
        }

        _playingIds.Clear();
        if (_main.ActiveCount == 0 && _extra.Count == 0 && _loop.Count == 0)
        {
            Map.SetPlaying(Array.Empty<PlayingInfo>());
        }
        else
        {
            _playingBuffer.Clear();
            _playingBuffer.AddRange(_main.Snapshot());
            _playingBuffer.AddRange(_extra.Snapshot());
            _playingBuffer.AddRange(_loop.Snapshot());
            for (int i = 0; i < _playingBuffer.Count; i++)
                _playingIds.Add(_playingBuffer[i].BlockId);
            Map.SetPlaying(_playingBuffer);
        }

        // Подсветка вкладок страниц, на которых сейчас играет хотя бы один блок.
        for (int i = 0; i < _pageEntries.Count; i++)
        {
            var entry = _pageEntries[i];
            bool pagePlaying = false;
            if (_playingIds.Count > 0)
            {
                var blocks = entry.Page.Blocks;
                for (int b = 0; b < blocks.Count; b++)
                {
                    if (_playingIds.Contains(blocks[b].Id)) { pagePlaying = true; break; }
                }
            }
            entry.IsPlaying = pagePlaying;
        }

        Map.TickPlayed();

        bool hasPlayed = Map.HasPlayedMarks;
        if (ResetPlayedButton.IsEnabled != hasPlayed)
            ResetPlayedButton.IsEnabled = hasPlayed;

        _statusBuilder.Clear();
        if (_cache.IsLoading) _statusBuilder.Append($"Загрузка звуков {_cache.Loaded}/{_cache.Total}   ");
        int failed = _cache.FailedCount;
        if (failed > 0) _statusBuilder.Append($"Не открылось: {failed}   ");
        if (_main.CurrentBlock is { } block)
            _statusBuilder.Append(_main.IsPaused ? "ПАУЗА: " : "Играет: ").Append(block.Name).Append("   ");
        _statusBuilder.Append($"Громкость {_main.Volume * 100:0}%   Скорость {_main.Speed * 100:0}%");
        if (_extra.Count > 0) _statusBuilder.Append($"   Доп ({_extra.Count}): {_extra.Volume * 100:0}% / {_extra.Speed * 100:0}%");
        if (_loop.Count > 0) _statusBuilder.Append($"   Цикл ({_loop.Count}): {_loop.Volume * 100:0}% / {_loop.Speed * 100:0}%");

        string text = _statusBuilder.ToString();
        if (text != _lastNowPlaying)
        {
            _lastNowPlaying = text;
            NowPlayingText.Text = text;
        }
    }

    // =====================================================================
    // Перетаскивание вкладок страниц
    // =====================================================================

    private void PageTabs_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragEntry = null;
        if (!_editMode) return;
        if (e.OriginalSource is DependencyObject source &&
            ItemsControl.ContainerFromElement(PageTabs, source) is ListBoxItem item &&
            item.Content is PageEntry entry)
        {
            _dragStart = e.GetPosition(null);
            _dragEntry = entry;
        }
    }

    private void PageTabs_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragEntry == null || e.LeftButton != MouseButtonState.Pressed) return;

        Point pos = e.GetPosition(null);
        if (Math.Abs(pos.X - _dragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(pos.Y - _dragStart.Y) < SystemParameters.MinimumVerticalDragDistance)
            return;

        var entry = _dragEntry;
        _dragEntry = null;
        DragDrop.DoDragDrop(PageTabs, new DataObject(PageDragFormat, entry), DragDropEffects.Move);
    }

    private void PageTabs_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = _editMode && e.Data.GetDataPresent(PageDragFormat) ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    private void PageTabs_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (!_editMode || _project == null || !e.Data.GetDataPresent(PageDragFormat) ||
            e.Data.GetData(PageDragFormat) is not PageEntry dragged)
            return;

        int from = _project.Pages.IndexOf(dragged.Page);
        if (from < 0) return;

        // Бросили на вкладку: страница встаёт на её место. Бросили на пустое место: в конец.
        int to = _project.Pages.Count - 1;
        if (e.OriginalSource is DependencyObject source &&
            ItemsControl.ContainerFromElement(PageTabs, source) is ListBoxItem item &&
            item.Content is PageEntry target)
        {
            to = _project.Pages.IndexOf(target.Page);
        }
        if (to < 0 || to == from) return;

        var page = _project.Pages[from];
        _project.Pages.RemoveAt(from);
        _project.Pages.Insert(to, page);
        MarkDirty();
        RefreshPages(to);
    }

    private static bool IsAudio(string path) =>
        Array.IndexOf(AudioExtensions, Path.GetExtension(path).ToLowerInvariant()) >= 0;

    private static List<string> CollectAudioFiles(IEnumerable<string> items)
    {
        var files = new List<string>();
        foreach (string item in items)
        {
            try
            {
                if (Directory.Exists(item))
                    files.AddRange(Directory.EnumerateFiles(item, "*", SearchOption.AllDirectories).Where(IsAudio));
                else if (File.Exists(item) && IsAudio(item))
                    files.Add(item);
            }
            catch (Exception)
            {
                // недоступную папку или файл просто пропускаем
            }
        }
        return files
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(f => f, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>Раскладка новых блоков сеткой в 4 столбца.</summary>
    private static List<SoundBlock> AppendBlocks(SoundPage page, IReadOnlyList<string> files, (int X, int Y)? at)
    {
        const int width = 14, height = 4, gapX = 0, gapY = 1, columns = 4;
        // Под курсором, а без курсора (кнопки сверху) ниже уже имеющихся.
        int baseX = at?.X ?? 0;
        int baseY = at?.Y ?? (page.Blocks.Count == 0 ? 0 : page.Blocks.Max(b => b.Y + b.Height) + gapY);
        int first = page.Blocks.Count;

        for (int i = 0; i < files.Count; i++)
        {
            page.Blocks.Add(new SoundBlock
            {
                Name = Path.GetFileNameWithoutExtension(files[i]),
                FilePath = files[i],
                X = baseX + (i % columns) * (width + gapX),
                Y = baseY + (i / columns) * (height + gapY),
                Width = width,
                Height = height,
            });
        }
        return page.Blocks.Skip(first).ToList();
    }

    private void AddFiles(List<string> files)
    {
        var page = CurrentPage;
        if (!_editMode || page == null) return;

        if (files.Count == 0)
        {
            SetStatus("Звуковые файлы не найдены.");
            return;
        }
        if (files.Count >= 100)
        {
            var answer = AppDialog.Show(this, $"Добавить {files.Count} звуков на страницу «{page.Name}»?",
                "Подтверждение", MessageBoxButton.OKCancel, MessageBoxImage.Question);
            if (answer != MessageBoxResult.OK) return;
        }

        var added = AppendBlocks(page, files, _addAt);
        _history.Add(page, added);
        MarkDirty();
        RefreshBlocks();
        SetStatus($"Добавлено звуков: {files.Count}");
    }

    private void AddFilesButton_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Выберите звуковые файлы",
            Multiselect = true,
            Filter = "Звуковые файлы|*.mp3;*.wav;*.flac;*.ogg;*.opus;*.m4a;*.aac;*.wma;*.aif;*.aiff;*.mp2;*.mp1|Все файлы|*.*",
            InitialDirectory = Directory.Exists(AppSettings.Current.LastDirectory) ? AppSettings.Current.LastDirectory : "",
        };
        if (dlg.ShowDialog(this) != true) return;

        AppSettings.Current.LastDirectory = Path.GetDirectoryName(dlg.FileNames[0]) ?? "";
        AddFiles(CollectAudioFiles(dlg.FileNames));
    }

    private void AddFolderButton_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "Выберите папку со звуками" };
        if (dlg.ShowDialog(this) != true) return;

        AppSettings.Current.LastDirectory = dlg.FolderName;
        AddFiles(CollectAudioFiles(new[] { dlg.FolderName }));
    }

    private void Content_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void Content_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (!e.Data.GetDataPresent(DataFormats.FileDrop) || e.Data.GetData(DataFormats.FileDrop) is not string[] items)
            return;

        if (!_editMode || CurrentPage == null)
        {
            SetStatus("Чтобы добавить звуки, включите режим редактирования (P или ~) и выберите страницу.");
            return;
        }
        var files = CollectAudioFiles(items);
        AddAt(Map.CellAt(e.GetPosition(Map)), () => AddFiles(files));
    }

    // =====================================================================
    // Клавиши
    // =====================================================================

    private static char KeyToChar(Key key)
    {
        if (key >= Key.D0 && key <= Key.D9) return (char)('0' + (key - Key.D0));
        if (key >= Key.NumPad0 && key <= Key.NumPad9) return (char)('0' + (key - Key.NumPad0));
        if (key >= Key.A && key <= Key.Z) return (char)('A' + (key - Key.A));
        return '\0';
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.FocusedElement is TextBox) return;

        var mods = Keyboard.Modifiers;
        bool ctrl = (mods & ModifierKeys.Control) != 0;
        bool shift = (mods & ModifierKeys.Shift) != 0;
        bool alt = (mods & ModifierKeys.Alt) != 0;
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (alt) return;

        // Если открыт список проектов и фокус в нём — отдаём стрелки ↑↓ навигации по списку.
        if (ProjectsPanel.Visibility == Visibility.Visible && ProjectList.IsKeyboardFocusWithin &&
            mods == ModifierKeys.None && (key == Key.Up || key == Key.Down))
            return;

        bool isToggleKey = (key == Key.Oem3 && (mods == ModifierKeys.None || mods == ModifierKeys.Shift)) ||
                           (key == Key.P && mods == ModifierKeys.None && HotkeyList.PageIndexFor(AppSettings.Current.PageHotkeys, 'P') < 0);

        if (isToggleKey)
        {
            if (!e.IsRepeat) SetEditMode(!_editMode);
            e.Handled = true;
        }
        else if (_editMode && ctrl && !shift && key == Key.Z)
        {
            if (!Map.IsDragging) Undo();
            e.Handled = true;
        }
        else if (_editMode && ctrl && ((shift && key == Key.Z) || (!shift && key == Key.Y)))
        {
            if (!Map.IsDragging) Redo();
            e.Handled = true;
        }
        else if (_editMode && mods == ModifierKeys.None && key == Key.Delete)
        {
            if (!Map.IsDragging) DeleteSelected();
            e.Handled = true;
        }
        else if (_editMode && ctrl && !shift && EditShortcut(key))
        {
            e.Handled = true;
        }
        else if (_editMode && mods == ModifierKeys.None && key == Key.Space && (Map.IsMouseOver || _preview.IsPlaying))
        {
            // Пробел в редакторе: звук под курсором, над пустым местом (или вне карты при игре) — стоп.
            if (!e.IsRepeat)
            {
                if (Map.UnderMouse is { } under) PreviewBlock(under);
                else _preview.Stop();
            }
            e.Handled = true;
        }
        else if (_editMode && mods == ModifierKeys.None && (key == Key.Up || key == Key.Down))
        {
            _preview.AdjustVolume(key == Key.Up ? 0.05f : -0.05f);
            SetStatus($"Громкость редактора: {_preview.Volume * 100:0}%");
            e.Handled = true;
        }
        else if (_editMode && mods == ModifierKeys.None && key == Key.Tab && Map.UnderMouse is { } target)
        {
            if (!e.IsRepeat) ShowFile(target);
            e.Handled = true;
        }
        else if (ctrl && !shift && key == Key.S)
        {
            SaveProject();
            e.Handled = true;
        }
        else if (ctrl && !shift && key == Key.R)
        {
            ResetPlayed();
            e.Handled = true;
        }
        else if (ctrl && !shift && key == Key.N)
        {
            if (_editMode) NewProject();
            e.Handled = true;
        }
        else if (ctrl && !shift && key == Key.T)
        {
            if (_editMode) NewPage();
            e.Handled = true;
        }
        else if (shift && !ctrl && key >= Key.D1 && key <= Key.D5)
        {
            SelectProjectByIndex(key - Key.D1);
            e.Handled = true;
        }
        else if (!_editMode && PlayerKey(key, mods, e.IsRepeat))
        {
            e.Handled = true;
        }
        else if (mods == ModifierKeys.None)
        {
            int index = HotkeyList.PageIndexFor(AppSettings.Current.PageHotkeys, KeyToChar(key));
            if (index >= 0 && _project != null && index < _project.Pages.Count)
            {
                SelectPage(index);
                e.Handled = true;
            }
        }
    }

    // =====================================================================
    // Другие окна и закрытие
    // =====================================================================

    private void RehearsalButton_Click(object sender, RoutedEventArgs e)
    {
        if (_rehearsal != null)
        {
            _rehearsal.Activate();
            return;
        }
        _rehearsal = new RehearsalWindow { Owner = this };
        _rehearsal.Closed += (_, _) => _rehearsal = null;
        _rehearsal.Show();
    }

    private void RehearsalButton_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _rehearsalPressed = true;
        _rehearsalDragging = false;
        _rehearsalDragStart = e.GetPosition(this);
    }

    private void RehearsalButton_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (!_rehearsalPressed) return;
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            CancelRehearsalDrag();
            return;
        }

        Point pos = e.GetPosition(this);
        if (!_rehearsalDragging)
        {
            if ((pos - _rehearsalDragStart).Length < 5) return;
            _rehearsalDragging = true;
            RehearsalButton.BorderBrush = ColorUtil.FrozenBrush(Color.FromRgb(0xC0, 0x60, 0x1A));
            RehearsalButton.CaptureMouse();
            Mouse.OverrideCursor = AppCursors.Hand;
            EnsureDragBadge();
        }

        Point mapPos = e.GetPosition(Map);
        bool overMap = mapPos.X >= 0 && mapPos.Y >= 0 && mapPos.X <= Map.ActualWidth && mapPos.Y <= Map.ActualHeight;
        var target = overMap ? Map.BlockAtPoint(mapPos) : null;
        Map.DropTarget = target;
        UpdateDragBadge(pos, target);
        SetStatus(target != null
            ? $"Отпустите, чтобы открыть «{target.Name}» в окне репетиции"
            : "Перетащите кнопку «Репетиция» на нужный блок");
    }

    private void EnsureDragBadge()
    {
        if (_dragBadge != null) return;
        _dragBadgeIcon = new TextBlock
        {
            Text = "\uE7F6", // наушники (Segoe MDL2 Assets)
            FontFamily = new FontFamily("Segoe MDL2 Assets"),
            FontSize = 14,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0),
        };
        _dragBadgeText = new TextBlock
        {
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = Brushes.White,
            VerticalAlignment = VerticalAlignment.Center,
            MaxWidth = 220,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(_dragBadgeIcon);
        row.Children.Add(_dragBadgeText);

        _dragBadgeBorder = new Border
        {
            Background = ColorUtil.FrozenBrush(Color.FromArgb(0xEE, 0x14, 0x17, 0x1C)),
            BorderThickness = new Thickness(1.5),
            Padding = new Thickness(8, 4, 9, 4),
            IsHitTestVisible = false,
            Child = row,
        };
        _dragBadge = new System.Windows.Controls.Primitives.Popup
        {
            PlacementTarget = this,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Relative,
            AllowsTransparency = true,
            IsHitTestVisible = false,
            StaysOpen = true,
            Child = _dragBadgeBorder,
        };
    }

    private void UpdateDragBadge(Point windowPos, SoundBlock? target)
    {
        if (_dragBadge == null || _dragBadgeBorder == null || _dragBadgeIcon == null || _dragBadgeText == null) return;
        var accent = target != null
            ? ColorUtil.FrozenBrush(Color.FromRgb(0x4A, 0x90, 0xE2))
            : ColorUtil.FrozenBrush(Color.FromRgb(0xF0, 0x8A, 0x2E));
        _dragBadgeBorder.BorderBrush = accent;
        _dragBadgeIcon.Foreground = accent;
        _dragBadgeText.Text = target != null ? target.Name : "Репетиция";
        _dragBadge.HorizontalOffset = windowPos.X + 3;
        _dragBadge.VerticalOffset = windowPos.Y - 32;
        if (!_dragBadge.IsOpen) _dragBadge.IsOpen = true;
    }

    private void RehearsalButton_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_rehearsalDragging)
        {
            _rehearsalPressed = false;
            return;
        }

        var target = Map.DropTarget;
        CancelRehearsalDrag();
        e.Handled = true; // не вызываем обычный Click

        if (target != null)
        {
            if (OpenInRehearsal(target))
                UiSounds.Play(UiSoundKind.Tab);
        }
        else
        {
            SetStatus("");
        }
    }

    private void RehearsalButton_LostMouseCapture(object sender, MouseEventArgs e)
    {
        if (_rehearsalDragging) CancelRehearsalDrag();
    }

    private void CancelRehearsalDrag()
    {
        _rehearsalPressed = false;
        _rehearsalDragging = false;
        Map.DropTarget = null;
        if (_dragBadge != null) _dragBadge.IsOpen = false;
        RehearsalButton.ClearValue(BorderBrushProperty);
        Mouse.OverrideCursor = null;
        if (RehearsalButton.IsMouseCaptured) RehearsalButton.ReleaseMouseCapture();
    }

    private void AudioButton_Click(object sender, RoutedEventArgs e)
    {
        if (_audio != null)
        {
            _audio.Activate();
            return;
        }
        _audio = new AudioSettingsWindow { Owner = this };
        _audio.Closed += (_, _) =>
        {
            _audio = null;
            AudioButton.IsActive = false;
            ApplyAudioSettings();
            RefreshPageLabels();
            PrepareCurrentPage();
        };
        AudioButton.IsActive = true;
        _audio.Show();
    }

    private void RefreshPageLabels()
    {
        if (_project == null) return;
        int selected = PageTabs.SelectedIndex;
        _refreshing = true;
        var entries = new List<PageEntry>(_project.Pages.Count);
        for (int i = 0; i < _project.Pages.Count; i++)
            entries.Add(new PageEntry(_project.Pages[i], HotkeyList.LabelFor(AppSettings.Current.PageHotkeys, i)));
        _pageEntries = entries;
        PageTabs.ItemsSource = entries;
        if (entries.Count > 0)
            PageTabs.SelectedIndex = Math.Clamp(selected, 0, entries.Count - 1);
        _refreshing = false;
    }

    private void HelpTab_Click(object sender, RoutedEventArgs e)
    {
        if (_help != null)
        {
            _help.Activate();
            return;
        }
        _help = new HelpWindow { Owner = this };
        _help.Closed += (_, _) =>
        {
            _help = null;
            HelpTab.IsActive = false;
        };
        HelpTab.IsActive = true;
        _help.Show();
    }

    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!ConfirmLeaveProject())
        {
            e.Cancel = true;
            return;
        }
        _autosaveTimer.Stop();
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        CompositionTarget.Rendering -= OnFrame;
        _audioTimer.Stop();
        _deviceTimer.Stop();
        StopEverything();
        _cache.Dispose();
    }
}
