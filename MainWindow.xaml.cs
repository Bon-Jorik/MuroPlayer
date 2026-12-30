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
        private bool _hasMainPlaying;
        private bool _hasExtraPlaying;
        private bool _hasLoopPlaying;
        private StreamKind? _lastPlayingKind;
        public SoundPage Page { get; }
        public string? Hotkey { get; }
        public bool HasMainPlaying => _hasMainPlaying;
        public bool HasExtraPlaying => _hasExtraPlaying;
        public bool HasLoopPlaying => _hasLoopPlaying;
        public bool HasAnyPlaying => _hasMainPlaying || _hasExtraPlaying || _hasLoopPlaying;
        public StreamKind? LastPlayingKind => _lastPlayingKind;

        public void SetPlayingStreams(bool main, bool extra, bool loop, StreamKind? lastKind)
        {
            bool wasAny = HasAnyPlaying;
            if (_hasMainPlaying != main)
            {
                _hasMainPlaying = main;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasMainPlaying)));
            }
            if (_hasExtraPlaying != extra)
            {
                _hasExtraPlaying = extra;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasExtraPlaying)));
            }
            if (_hasLoopPlaying != loop)
            {
                _hasLoopPlaying = loop;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasLoopPlaying)));
            }
            if (HasAnyPlaying != wasAny)
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasAnyPlaying)));
            if (_lastPlayingKind != lastKind)
            {
                _lastPlayingKind = lastKind;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(LastPlayingKind)));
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
    private readonly LoudnessQueue _loudness = new();
    private readonly StringBuilder _statusBuilder = new(160);
    private readonly List<PlayingInfo> _playingBuffer = new(8);
    private readonly HashSet<Guid> _playingMainIds = new();
    private readonly HashSet<Guid> _playingExtraIds = new();
    private readonly HashSet<Guid> _playingLoopIds = new();
    private readonly Dictionary<(Guid BlockId, StreamKind Kind), long> _streamStartSeq = new();
    private long _playSeq;

    private void RecordStreamStart(Guid blockId, StreamKind kind) =>
        _streamStartSeq[(blockId, kind)] = ++_playSeq;
    private List<PageEntry> _pageEntries = new();
    private Point _dragStart;
    private PageEntry? _dragEntry;
    private bool _rehearsalPressed;
    private bool _rehearsalDragging;
    private bool _rehearsalCancelled;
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
    private bool _transferBusy;
    private bool _initialized;
    private readonly EditHistory _history = new();
    private bool _refreshing;
    private DateTime _dirtySince = DateTime.Now;
    private RehearsalWindow? _rehearsal;
    private AudioSettingsWindow? _audio;
    private HelpWindow? _help;
    private AboutWindow? _about;
    private MixerWindow? _mixer;
    private PreConcertCheckWindow? _checkWin;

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

        _loudness.BlockAnalyzed += _ => Dispatcher.BeginInvoke(() =>
        {
            _main.RefreshGains();
            _extra.RefreshGains();
            _loop.RefreshGains();
        });

        _deviceTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _deviceTimer.Tick += (_, _) => CheckOutputDevice();
        _deviceTimer.Start();

        CompositionTarget.Rendering += OnFrame;

        Map.BlockClicked += OnMapBlockClicked;
        Map.EmptyClicked += OnMapEmptyClicked;
        Map.RightPressed += OnMapRightPressed;
        Map.GeometryChanged += OnMapGeometryChanged;
        Map.ZoneGeometryChanged += OnMapZoneGeometryChanged;
        Map.ZoneDoubleClicked += zone => { if (CurrentPage is { } page) RenameZone(page, zone); };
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
        UpdateMapFrame();
        ShowTools(on);
        Map.TriggerOnPress = !on; // в плеере звук стартует сразу при нажатии
        UpdateButtons();
        UpdateHint();
    }

    private static readonly SolidColorBrush MapBorderNormal = ColorUtil.FrozenBrush(Color.FromRgb(0x2E, 0x36, 0x41));
    private static readonly SolidColorBrush MapBorderEdit = ColorUtil.FrozenBrush(Color.FromRgb(0xD9, 0x70, 0x24));

    private void UpdateMapFrame()
    {
        MapBorder.BorderBrush = _editMode ? MapBorderEdit : MapBorderNormal;
        MapOriginCorner.Visibility = !_editMode && Map.IsAtOrigin ? Visibility.Visible : Visibility.Collapsed;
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
        ExportProjectButton.IsEnabled = _editMode && hasProject && !_transferBusy;
        ImportProjectButton.IsEnabled = _editMode && !_transferBusy;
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
                ? "Нет проекта. Нажмите «Создать», чтобы создать."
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
        if (_checkWin != null)
        {
            _checkWin.Close();
        }
        _checkWin = new PreConcertCheckWindow(
            _project,
            _cache.Device,
            canRelink: _editMode,
            jumpToBlock: (page, block) =>
            {
                if (_project == null) return;
                int idx = _project.Pages.IndexOf(page);
                if (idx >= 0) SelectPage(idx);
                Map.CenterOn(block);
                if (_editMode) Map.Select(new[] { block });
                Activate();
            },
            relinkRequested: () => RelinkProjectButton_Click(this, new RoutedEventArgs()),
            loudnessUpdated: () =>
            {
                _main.RefreshGains();
                _extra.RefreshGains();
                _loop.RefreshGains();
            })
        { Owner = this };
        _checkWin.Closed += (_, _) => _checkWin = null;
        _checkWin.Show();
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

    private void ExportProjectButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_editMode || _project == null || _transferBusy) return;

        int choice = TransferActionDialog.Ask(
            this,
            "Экспорт",
            "Экспорт одним файлом (.muro)…",
            "Упаковать проект и все его звуки в один переносимый файл .muro (дубликаты сохраняются один раз, WAV и проект сжимаются). Удобно для отправки и переноса на другой ПК.",
            "Собрать звуки в папку",
            "Скопировать все звуки проекта в подпапку рядом с файлом .padproj и перевести пути на относительные.");

        if (choice == 1) _ = ExportMuroPackageAsync();
        else if (choice == 2) CollectProjectMedia();
    }

    private void CollectProjectMedia()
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

    private async Task ExportMuroPackageAsync()
    {
        if (!_editMode || _project == null || _transferBusy) return;

        var (_, missing) = ProjectStore.AuditFiles(_project);
        if (missing.Count > 0)
        {
            var preview = string.Join("\n", missing.Take(12).Select(m => $"• {m.PageName} / {m.BlockName}: {Path.GetFileName(m.FilePath)}"));
            if (missing.Count > 12) preview += $"\n…и ещё {missing.Count - 12}";
            var answer = AppDialog.Show(this,
                $"Не найдено аудиофайлов на диске: {missing.Count}.\n\n{preview}\n\nПродолжить экспорт без этих файлов?",
                "Отсутствуют аудиофайлы", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (answer != MessageBoxResult.Yes) return;
        }

        var dlg = new SaveFileDialog
        {
            Title = "Экспорт проекта одним файлом (.muro)",
            Filter = "Архив проекта MuroPlayer (*.muro)|*.muro",
            DefaultExt = MuroPackage.Extension,
            FileName = ProjectStore.SanitizeFileName(_project.Name) + MuroPackage.Extension,
            InitialDirectory = Directory.Exists(AppSettings.Current.LastDirectory) ? AppSettings.Current.LastDirectory : "",
        };
        if (dlg.ShowDialog(this) != true) return;

        AppSettings.Current.LastDirectory = Path.GetDirectoryName(dlg.FileName) ?? "";
        var projectToExport = _project;
        string destPath = dlg.FileName;

        _transferBusy = true;
        UpdateButtons();
        SetStatus("Экспорт проекта в .muro…");
        var progress = new Progress<string>(SetStatus);

        try
        {
            var result = await Task.Run(() => MuroPackage.Export(projectToExport, destPath, progress));
            UiSounds.Play(UiSoundKind.Save);

            double mb = result.OutputBytes / (1024.0 * 1024.0);
            string extra = result.DeduplicatedAudioCount > 0 ? $" (повторов объединено: {result.DeduplicatedAudioCount})" : "";
            string missNote = result.MissingAudioCount > 0 ? $"\nПропущено (не найдено на диске): {result.MissingAudioCount}." : "";
            SetStatus($"Экспортировано: {Path.GetFileName(result.OutputPath)} ({mb:0.0} МБ)");
            AppDialog.Show(this,
                $"Проект «{projectToExport.Name}» экспортирован в один файл.\n\n" +
                $"Файл: {Path.GetFileName(result.OutputPath)} ({mb:0.0} МБ)\n" +
                $"Упаковано аудиофайлов: {result.PackedAudioCount}{extra}.{missNote}",
                "Экспорт .muro", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            ShowError("Не удалось экспортировать проект", ex);
        }
        finally
        {
            _transferBusy = false;
            UpdateButtons();
        }
    }

    private void ImportProjectButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_editMode || _transferBusy) return;

        int choice = TransferActionDialog.Ask(
            this,
            "Импорт",
            "Импорт проекта MuroPlayer (.muro)…",
            "Распаковать переносимый файл .muro вместе со всеми аудиофайлами в папку проектов и сразу открыть его.",
            "Импорт из a51PrankPlayer (pp51)…",
            "Импортировать переносимый архив .mpj51 (с распаковкой звуков) или обычный проект .pj51 из a51PrankPlayer.");

        if (choice == 1)
        {
            var dlg = new OpenFileDialog
            {
                Title = "Импорт проекта MuroPlayer (.muro)",
                Filter = "Проекты MuroPlayer (*.muro)|*.muro|Все файлы|*.*",
                InitialDirectory = Directory.Exists(AppSettings.Current.LastDirectory) ? AppSettings.Current.LastDirectory : "",
            };
            if (dlg.ShowDialog(this) != true) return;
            AppSettings.Current.LastDirectory = Path.GetDirectoryName(dlg.FileName) ?? "";
            _ = ImportMuroPackageAsync(dlg.FileName);
        }
        else if (choice == 2)
        {
            var dlg = new OpenFileDialog
            {
                Title = "Импорт проекта a51PrankPlayer (pp51)",
                Filter = "Проекты pp51|*.mpj51;*.pj51|Переносимые проекты (*.mpj51)|*.mpj51|Проекты (*.pj51)|*.pj51|Все файлы|*.*",
                InitialDirectory = Directory.Exists(AppSettings.Current.LastDirectory) ? AppSettings.Current.LastDirectory : "",
            };
            if (dlg.ShowDialog(this) != true) return;
            AppSettings.Current.LastDirectory = Path.GetDirectoryName(dlg.FileName) ?? "";
            _ = ImportPp51Async(dlg.FileName);
        }
    }

    private async Task ImportMuroPackageAsync(string filePath)
    {
        if (_transferBusy) return;
        if (!ConfirmLeaveProject()) return;

        _transferBusy = true;
        UpdateButtons();
        SetStatus("Импорт проекта .muro…");
        var progress = new Progress<string>(SetStatus);

        try
        {
            var result = await Task.Run(() => MuroPackage.Import(filePath, ProjectStore.RootDirectory, progress));
            RefreshProjectList();
            OpenProject(result.ProjectFilePath);
            UiSounds.Play(UiSoundKind.Save);

            SetStatus($"Импортирован проект «{result.Project.Name}»: стр. {result.PageCount}, блоков {result.BlockCount}");
            AppDialog.Show(this,
                $"Проект «{result.Project.Name}» успешно импортирован.\n\n" +
                $"Страниц: {result.PageCount}, блоков: {result.BlockCount}.\n" +
                $"Распаковано аудиофайлов: {result.ExtractedAudioCount}.",
                "Импорт .muro", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            ShowError("Не удалось импортировать файл .muro", ex);
        }
        finally
        {
            _transferBusy = false;
            UpdateButtons();
        }
    }

    private async Task ImportPp51Async(string filePath)
    {
        if (_transferBusy) return;
        if (!ConfirmLeaveProject()) return;

        _transferBusy = true;
        UpdateButtons();
        SetStatus("Импорт проекта pp51…");
        var progress = new Progress<string>(SetStatus);

        try
        {
            var result = await Task.Run(() => Pp51Importer.Import(filePath, ProjectStore.RootDirectory, progress));
            RefreshProjectList();
            OpenProject(result.ProjectFilePath);
            UiSounds.Play(UiSoundKind.Save);

            string details = result.IsPortableArchive
                ? $"Распаковано аудиофайлов: {result.ExtractedAudioCount}" +
                  (result.DeduplicatedAudioCount > 0 ? $" (повторов объединено: {result.DeduplicatedAudioCount})" : "") + "."
                : "Обычный проект .pj51 не содержит аудиофайлов — если пути отличаются, нажмите «Найти звуки…».";

            SetStatus($"Импортирован проект «{result.Project.Name}»: стр. {result.PageCount}, блоков {result.BlockCount}");
            AppDialog.Show(this,
                $"Проект «{result.Project.Name}» успешно импортирован.\n\nСтраниц: {result.PageCount}, блоков: {result.BlockCount}.\n{details}",
                "Импорт pp51", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            ShowError("Не удалось импортировать проект pp51", ex);
        }
        finally
        {
            _transferBusy = false;
            UpdateButtons();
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
        Map.SetBlocks(page?.Blocks, page?.ViewX ?? 0, page?.ViewY ?? 0, page?.Zoom ?? 1.0, page?.Zones);
        UpdateMapFrame();
        PrepareCurrentPage();
        _main.RefreshGains();
        _extra.RefreshGains();
        _loop.RefreshGains();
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
        _main.SetNormalization(s.MainNormalize, s.NormalizeTargetLufs);
        ApplyStreamSettings();
        ApplyHeader();
        UiSounds.WarmUp();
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
        _loudness.Prepare(page.Blocks);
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
        RecordStreamStart(block.Id, StreamKind.Main);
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
        // В режиме плеера ЛКМ по пустому месту безопасен (возврат фокуса из других окон / промах мимо блока не глушит звук).
        if (_editMode)
            _preview.Stop();
    }

    private void OnMapRightPressed(SoundBlock? block)
    {
        if (_editMode) return;
        var mods = Keyboard.Modifiers;
        var stream = StreamFor(mods);
        if (mods != ModifierKeys.None && stream == null) return;

        if (stream != null)
        {
            if (block == null)
            {
                // Shift+ПКМ и Ctrl+ПКМ по пустому месту останавливают соответствующий поток с фейдом.
                stream.Stop(null);
            }
            else
            {
                // Shift+ПКМ и Ctrl+ПКМ по блоку ставят на паузу / продолжают этот блок с фейдом потока.
                stream.TogglePause(block, withFade: true);
            }
            return;
        }
        if (block == null)
        {
            // ПКМ по пустому месту останавливает основной поток с фейдом (единообразно с Shift/Ctrl+ПКМ).
            _main.Stop();
            return;
        }
        // ПКМ по играющему/на паузе блоку основного потока — пауза/продолжение с фейдом.
        if (block.Id != _main.CurrentBlock?.Id) return;
        _main.TogglePause(withFade: true);
    }

    private void OnMapGeometryChanged(IReadOnlyList<(SoundBlock Block, BlockRect Old)> changed)
    {
        if (CurrentPage is not { } page) return;
        _history.Geometry(page, changed);
        MarkDirty();
        RefreshMapOnly();
    }

    private void OnMapZoneGeometryChanged(MapZone zone, BlockRect oldZone, IReadOnlyList<(SoundBlock Block, BlockRect Old)> movedBlocks)
    {
        if (CurrentPage is not { } page) return;
        _history.ZoneGeometry(page, zone, oldZone, movedBlocks);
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
        UpdateMapFrame();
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

        _playingMainIds.Clear();
        _playingExtraIds.Clear();
        _playingLoopIds.Clear();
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
            {
                var info = _playingBuffer[i];
                switch (info.Kind)
                {
                    case StreamKind.Main: _playingMainIds.Add(info.BlockId); break;
                    case StreamKind.Extra: _playingExtraIds.Add(info.BlockId); break;
                    case StreamKind.Loop: _playingLoopIds.Add(info.BlockId); break;
                }
            }
            Map.SetPlaying(_playingBuffer);
        }

        // Индикаторы потоков на вкладках страниц (основной / доп. / цикл) и цвет обводки по последнему запущенному потоку.
        bool anyPlaying = _playingMainIds.Count > 0 || _playingExtraIds.Count > 0 || _playingLoopIds.Count > 0;
        for (int i = 0; i < _pageEntries.Count; i++)
        {
            var entry = _pageEntries[i];
            bool mainOn = false, extraOn = false, loopOn = false;
            StreamKind? lastKind = null;
            long bestSeq = -1;
            if (anyPlaying)
            {
                var blocks = entry.Page.Blocks;
                for (int b = 0; b < blocks.Count; b++)
                {
                    Guid id = blocks[b].Id;
                    if (_playingMainIds.Contains(id))
                    {
                        mainOn = true;
                        long seq = _streamStartSeq.GetValueOrDefault((id, StreamKind.Main));
                        if (seq >= bestSeq) { bestSeq = seq; lastKind = StreamKind.Main; }
                    }
                    if (_playingExtraIds.Contains(id))
                    {
                        extraOn = true;
                        long seq = _streamStartSeq.GetValueOrDefault((id, StreamKind.Extra));
                        if (seq >= bestSeq) { bestSeq = seq; lastKind = StreamKind.Extra; }
                    }
                    if (_playingLoopIds.Contains(id))
                    {
                        loopOn = true;
                        long seq = _streamStartSeq.GetValueOrDefault((id, StreamKind.Loop));
                        if (seq >= bestSeq) { bestSeq = seq; lastKind = StreamKind.Loop; }
                    }
                }
            }
            entry.SetPlayingStreams(mainOn, extraOn, loopOn, lastKind);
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

    private static bool IsImportableProjectFile(string path) =>
        MuroPackage.IsPackageFile(path) || Pp51Importer.IsSupportedFile(path);

    private void StartDroppedProjectImport(string path)
    {
        if (!_editMode)
        {
            SetStatus("Чтобы импортировать проект, включите режим редактирования (P или ~).");
            return;
        }
        if (MuroPackage.IsPackageFile(path)) _ = ImportMuroPackageAsync(path);
        else _ = ImportPp51Async(path);
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop) &&
            e.Data.GetData(DataFormats.FileDrop) is string[] items &&
            items.Any(IsImportableProjectFile))
        {
            e.Effects = _editMode && !_transferBusy ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop) ||
            e.Data.GetData(DataFormats.FileDrop) is not string[] items)
            return;

        string? projFile = items.FirstOrDefault(IsImportableProjectFile);
        if (projFile == null) return;

        e.Handled = true;
        StartDroppedProjectImport(projFile);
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

        string? projFile = items.FirstOrDefault(IsImportableProjectFile);
        if (projFile != null)
        {
            StartDroppedProjectImport(projFile);
            return;
        }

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

        // Esc во время перетаскивания кнопки «Репетиция» отменяет выбор блока, не останавливая звук.
        if ((_rehearsalDragging || _rehearsalPressed) && key == Key.Escape)
        {
            CancelRehearsalDrag();
            _rehearsalCancelled = true;
            SetStatus("Выбор блока для репетиции отменён");
            e.Handled = true;
            return;
        }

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
        else if (_editMode && mods == ModifierKeys.None && key == Key.Escape)
        {
            if (HasAnyPlayback)
            {
                StopEverything();
                SetStatus("Остановлено мгновенно");
                e.Handled = true;
            }
            else if (ProjectsPanel.Visibility == Visibility.Visible)
            {
                CloseProjectsPanel();
                e.Handled = true;
            }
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
        else if (_editMode && mods == ModifierKeys.None && key == Key.Space && (Map.IsMouseOver || HasAnyPlayback))
        {
            // Пробел в редакторе: звук под курсором (глушит прошлые потоки), над пустым местом — стоп всего.
            if (!e.IsRepeat)
            {
                if (Map.UnderMouse is { } under) PreviewBlock(under);
                else StopEverything();
            }
            e.Handled = true;
        }
        else if (_editMode && mods == ModifierKeys.None && (key == Key.Up || key == Key.Down))
        {
            _preview.AdjustVolume(key == Key.Up ? 0.05f : -0.05f);
            SetStatus($"Громкость редактора: {_preview.Volume * 100:0}%");
            ShowVolumePopup("Редактор", _preview.Volume, Color.FromRgb(0xF0, 0x8A, 0x3A));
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
        if (_rehearsalCancelled)
        {
            _rehearsalCancelled = false;
            return;
        }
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
        _rehearsalCancelled = false;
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
        if (_rehearsalCancelled)
        {
            _rehearsalCancelled = false;
            _rehearsalPressed = false;
            e.Handled = true;
            return;
        }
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

    private void OpenAboutWindow()
    {
        if (_about != null)
        {
            _about.Activate();
            return;
        }
        _about = new AboutWindow { Owner = this };
        _about.Closed += (_, _) => _about = null;
        _about.Show();
    }

    private void ToggleMixerWindow()
    {
        if (_mixer != null)
        {
            _mixer.Close();
            return;
        }

        static float MaxPeak(IEnumerable<IPlayable> players)
        {
            float sumSq = 0f;
            foreach (var fp in players.OfType<FilePlayer>())
            {
                float p = fp.PeakLevel();
                sumSq += p * p;
            }
            return MathF.Sqrt(sumSq);
        }

        var s = AppSettings.Current;
        var channels = new List<MixerWindow.ChannelSpec>
        {
            new()
            {
                Title = "Основной",
                Tooltip = "Основной поток (ЛКМ по блоку)",
                Accent = ColorUtil.ParseOr(s.MainFrameColor, "#5FB36A"),
                DefaultVolume = 0.5f,
                GetVolume = () => _main.Volume,
                SetVolume = v => { _main.SetVolume(v); s.MainVolume = _main.Volume; },
                GetMuted = () => _main.IsMuted,
                SetMuted = m => _main.SetMuted(m),
                GetPeak = () => MaxPeak(_main.Players),
                IsActive = () => _main.ActiveCount > 0,
                StopWithFade = () => _main.Stop(),
                GetSpeed = () => _main.Speed,
                ResetSpeed = () => _main.SetSpeed(1.0),
                GetNormalize = () => _main.Normalize,
                SetNormalize = on => { s.MainNormalize = on; _main.SetNormalization(on, s.NormalizeTargetLufs); },
                GetTargetLufs = () => s.NormalizeTargetLufs,
            },
            new()
            {
                Title = "Доп.",
                Tooltip = "Дополнительный поток (Shift + ЛКМ)",
                Accent = ColorUtil.ParseOr(s.ExtraFrameColor, "#4A90E2"),
                DefaultVolume = 0.5f,
                GetVolume = () => _extra.Volume,
                SetVolume = v => { _extra.SetVolume(v); s.ExtraVolume = _extra.Volume; },
                GetMuted = () => _extra.IsMuted,
                SetMuted = m => _extra.SetMuted(m),
                GetPeak = () => MaxPeak(_extra.Players),
                IsActive = () => _extra.Count > 0,
                StopWithFade = () => _extra.Stop(null),
                GetSpeed = () => _extra.Speed,
                ResetSpeed = () => _extra.SetSpeed(1.0),
                GetNormalize = () => _extra.Normalize,
                SetNormalize = on => { s.ExtraNormalize = on; _extra.SetNormalization(on, s.NormalizeTargetLufs); },
                GetTargetLufs = () => s.NormalizeTargetLufs,
            },
            new()
            {
                Title = "Цикл",
                Tooltip = "Цикличный поток (Ctrl + ЛКМ)",
                Accent = ColorUtil.ParseOr(s.LoopFrameColor, "#9B6BDF"),
                DefaultVolume = 0.5f,
                GetVolume = () => _loop.Volume,
                SetVolume = v => { _loop.SetVolume(v); s.LoopVolume = _loop.Volume; },
                GetMuted = () => _loop.IsMuted,
                SetMuted = m => _loop.SetMuted(m),
                GetPeak = () => MaxPeak(_loop.Players),
                IsActive = () => _loop.Count > 0,
                StopWithFade = () => _loop.Stop(null),
                GetSpeed = () => _loop.Speed,
                ResetSpeed = () => _loop.SetSpeed(1.0),
                GetNormalize = () => _loop.Normalize,
                SetNormalize = on => { s.LoopNormalize = on; _loop.SetNormalization(on, s.NormalizeTargetLufs); },
                GetTargetLufs = () => s.NormalizeTargetLufs,
            },
            new()
            {
                Title = "Редактор",
                Tooltip = "Громкость прослушивания в редакторе (Пробел)",
                Accent = Color.FromRgb(0xF0, 0x8A, 0x3A),
                DefaultVolume = 0.5f,
                GetVolume = () => _preview.Volume,
                SetVolume = v => _preview.Volume = v,
                GetMuted = () => _preview.IsMuted,
                SetMuted = m => _preview.IsMuted = m,
                GetPeak = () => _preview.PeakLevel(),
                IsActive = () => _preview.IsPlaying,
                StopWithFade = () => _preview.Stop(),
                StopTooltip = "Остановить прослушивание в редакторе",
            },
            new()
            {
                Title = "Интерф.",
                Tooltip = "Звуки интерфейса программы",
                Accent = Color.FromRgb(0x7A, 0x8A, 0x9E),
                DefaultVolume = 0.75f,
                GetVolume = () => (float)Math.Clamp(s.UiSoundsVolume, 0.0, 1.0),
                SetVolume = v => s.UiSoundsVolume = Math.Round(Math.Clamp(v, 0f, 1f), 2),
                GetMuted = () => UiSounds.IsMuted || !s.UiSoundsEnabled,
                SetMuted = m =>
                {
                    if (!m && !s.UiSoundsEnabled) s.UiSoundsEnabled = true;
                    UiSounds.IsMuted = m;
                },
                GetPeak = () => UiSounds.CurrentPeak,
                TestSound = () => UiSounds.Play(UiSoundKind.Save, forcePreview: true),
                TestTooltip = "Проверить громкость звуков интерфейса",
            },
        };

        if (SystemVolume.IsAvailable)
        {
            channels.Add(new MixerWindow.ChannelSpec
            {
                Title = "Система",
                Tooltip = "Системная громкость вывода Windows",
                Accent = Color.FromRgb(0x38, 0xB2, 0xAC),
                DefaultVolume = 1.0f,
                SeparatedLeft = true,
                GetVolume = () => SystemVolume.TryGet(out float v, out _) ? v : 0f,
                SetVolume = v => SystemVolume.SetVolume(v),
                GetMuted = () => SystemVolume.TryGet(out _, out bool m) && m,
                SetMuted = m => SystemVolume.SetMute(m),
                GetPeak = () => SystemVolume.GetPeakLevel(),
            });
        }

        _mixer = new MixerWindow(channels) { Owner = this };
        _mixer.Closed += (_, _) => _mixer = null;
        _mixer.Show();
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
        _loudness.Dispose();
        _cache.Dispose();
    }
}
