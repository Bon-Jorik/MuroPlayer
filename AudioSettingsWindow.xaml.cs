using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MuroPlayer.Audio;
using MuroPlayer.Model;
using MuroPlayer.Settings;

namespace MuroPlayer;

/// <summary>Устройства вывода, фейды и кроссфейд основного потока, настройки карты и клавиш, отчёт о звуковой системе.</summary>
public partial class AudioSettingsWindow : Window
{
    private static readonly AudioDeviceInfo NoneDevice = new(0, "Не используется", false);
    private bool _loading;

    public AudioSettingsWindow()
    {
        InitializeComponent();
        WindowChromeHelper.Apply(this, allowMinimize: true, closeOnEscape: true);

        var s = AppSettings.Current;
        FadeInBox.Text = s.MainFadeInMs.ToString();
        FadeOutBox.Text = s.MainFadeOutMs.ToString();
        CrossfadeCheck.IsChecked = s.Crossfade;
        MainPreservePitchCheck.IsChecked = s.MainPreservePitch;
        AddStreamFields(s);
        LoadDevices();
    }

    private static AudioDeviceInfo Pick(IReadOnlyList<AudioDeviceInfo> devices, string savedName)
    {
        if (savedName == AppSettings.NoDevice) return NoneDevice;
        return devices.FirstOrDefault(d => d.Index > 0 && d.Name == savedName)
               ?? devices.FirstOrDefault(d => d.IsDefault)
               ?? devices.FirstOrDefault(d => d.Index > 0)
               ?? NoneDevice;
    }

    private void LoadDevices()
    {
        _loading = true;
        var devices = new List<AudioDeviceInfo> { NoneDevice };
        devices.AddRange(AudioEngine.GetOutputDevices());
        var s = AppSettings.Current;

        OutputCombo.ItemsSource = devices;
        OutputCombo.SelectedItem = Pick(devices, s.OutputDevice);
        DeviceCombo.ItemsSource = devices;
        DeviceCombo.SelectedItem = Pick(devices, s.RehearsalDevice);

        _loading = false;
        UpdateInfo();
    }

    private void UpdateInfo()
    {
        var selected = OutputCombo.SelectedItem as AudioDeviceInfo;
        InfoText.Text = AudioEngine.Describe(selected is { Index: > 0 } ? selected : null);
    }

    private void OutputCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        if (OutputCombo.SelectedItem is AudioDeviceInfo d)
            AppSettings.Current.OutputDevice = d.Index == 0 ? AppSettings.NoDevice : d.Name;
        UpdateInfo();
    }

    private void DeviceCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        if (DeviceCombo.SelectedItem is AudioDeviceInfo d)
        {
            AppSettings.Current.RehearsalDevice = d.Index == 0 ? AppSettings.NoDevice : d.Name;
            UiSounds.InvalidateDevice();
        }
    }

    private void RefreshButton_Click(object sender, RoutedEventArgs e) => LoadDevices();

    private static int ReadMs(TextBox box) =>
        int.TryParse(box.Text.Trim(), out int v) ? Math.Clamp(v, 0, 10000) : 0;

    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        var s = AppSettings.Current;
        s.MainFadeInMs = ReadMs(FadeInBox);
        s.MainFadeOutMs = ReadMs(FadeOutBox);
        s.Crossfade = CrossfadeCheck.IsChecked == true;
        s.MainPreservePitch = MainPreservePitchCheck.IsChecked == true;
        (s.ExtraFadeInMs, s.ExtraFadeOutMs) = (ReadMs(_extraIn), ReadMs(_extraOut));
        (s.LoopFadeInMs, s.LoopFadeOutMs) = (ReadMs(_loopIn), ReadMs(_loopOut));
        (s.ExtraPreservePitch, s.LoopPreservePitch) = (_extraPitch.IsChecked == true, _loopPitch.IsChecked == true);
        (s.MainNormalize, s.ExtraNormalize, s.LoopNormalize) = (_mainNorm.IsChecked == true, _extraNorm.IsChecked == true, _loopNorm.IsChecked == true);
        s.NormalizeTargetLufs = Math.Round(Math.Clamp(_normTargetSlider.Value, LoudnessAnalyzer.MinTargetLufs, LoudnessAnalyzer.MaxTargetLufs), 1);
        if (int.TryParse(_limit.Text.Trim(), out int limit)) s.MaxStreams = Math.Clamp(limit, 16, 32);
        if (int.TryParse(_playedDim.Text.Trim(), out int dimSec)) s.PlayedDimSeconds = Math.Clamp(dimSec, 0, 3600);
        s.PageHotkeys = HotkeyList.Normalize(_hotkeys.Text);
        s.HeaderText = _headerText.Text.Trim();
        bool On(int i) => _headerChecks[i].IsChecked == true;
        (s.ShowTitle, s.ShowLogo, s.ShowTimer, s.ShowMeters, s.ShowSpectrum) = (On(0), On(1), On(2), On(3), On(4));
        s.Save();
    }

    private readonly TextBox _extraIn = new(), _extraOut = new(), _loopIn = new(), _loopOut = new(), _limit = new();
    private readonly TextBox _playedDim = new(), _hotkeys = new();
    private readonly CheckBox _extraPitch = new() { Content = "сохранять тон" }, _loopPitch = new() { Content = "сохранять тон" };
    private readonly CheckBox _mainNorm = new() { Content = "Основной" }, _extraNorm = new() { Content = "Доп." }, _loopNorm = new() { Content = "Цикл" };
    private readonly Slider _normTargetSlider = new()
    {
        Minimum = LoudnessAnalyzer.MinTargetLufs,
        Maximum = LoudnessAnalyzer.MaxTargetLufs,
        TickFrequency = 0.5,
        IsSnapToTickEnabled = true,
        Width = 190,
        VerticalAlignment = VerticalAlignment.Center,
    };

    private readonly TextBox _headerText = new();
    private CheckBox[] _headerChecks = Array.Empty<CheckBox>();

    private void AddStreamFields(AppSettings s)
    {
        var hintBrush = ColorUtil.FrozenBrush(Color.FromRgb(0x9A, 0xA5, 0xB1));

        // Звуки интерфейса в секции устройств (выводятся на устройство редактора).
        var uiSoundCheck = new CheckBox
        {
            Content = "Звуки интерфейса (кнопки, вкладки, смена режима, сохранение, ошибки)",
            IsChecked = s.UiSoundsEnabled,
            Margin = new Thickness(0, 2, 0, 6),
        };
        uiSoundCheck.Click += (_, _) => s.UiSoundsEnabled = uiSoundCheck.IsChecked == true;
        DevicePanel.Children.Add(uiSoundCheck);

        var uiVolRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 4) };
        var uiVolText = new TextBlock
        {
            Text = $"{Math.Clamp(s.UiSoundsVolume, 0, 1) * 100:0}%",
            Width = 44, VerticalAlignment = VerticalAlignment.Center, Foreground = hintBrush,
        };
        var uiVolSlider = new Slider
        {
            Minimum = 0, Maximum = 100, Width = 200,
            Value = Math.Round(Math.Clamp(s.UiSoundsVolume, 0, 1) * 100),
            IsSnapToTickEnabled = true, TickFrequency = 5,
            Margin = new Thickness(0, 0, 8, 0),
        };
        uiVolSlider.ValueChanged += (_, _) =>
        {
            s.UiSoundsVolume = Math.Round(uiVolSlider.Value / 100.0, 2);
            uiVolText.Text = $"{uiVolSlider.Value:0}%";
        };
        var uiTestBtn = new Button
        {
            Content = "Проверить", Tag = "SilentUi", Padding = new Thickness(10, 3, 10, 3),
        };
        uiTestBtn.Click += (_, _) => UiSounds.Play(UiSoundKind.Save, forcePreview: true);
        uiVolRow.Children.Add(new TextBlock { Text = "Громкость звуков интерфейса", Width = 210, VerticalAlignment = VerticalAlignment.Center });
        uiVolRow.Children.Add(uiVolSlider);
        uiVolRow.Children.Add(uiVolText);
        uiVolRow.Children.Add(uiTestBtn);
        DevicePanel.Children.Add(uiVolRow);
        DevicePanel.Children.Add(new TextBlock
        {
            Text = "Выводятся на устройство редактора. Если оно совпадает с основным выходом, в режиме плеера звуки автоматически отключаются.",
            Foreground = hintBrush, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0),
        });

        void Row(Panel panel, string title, params UIElement[] items)
        {
            var row = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
            row.Children.Add(new TextBlock { Text = title, Width = 210, VerticalAlignment = VerticalAlignment.Center });
            foreach (var item in items)
            {
                if (item is TextBox box && double.IsNaN(box.Width)) box.Width = 56;
                ((FrameworkElement)item).Margin = new Thickness(0, 0, 8, 0);
                row.Children.Add(item);
            }
            panel.Children.Add(row);
        }

        (_extraIn.Text, _extraOut.Text) = (s.ExtraFadeInMs.ToString(), s.ExtraFadeOutMs.ToString());
        (_loopIn.Text, _loopOut.Text) = (s.LoopFadeInMs.ToString(), s.LoopFadeOutMs.ToString());
        (_extraPitch.IsChecked, _loopPitch.IsChecked) = (s.ExtraPreservePitch, s.LoopPreservePitch);
        _limit.Text = s.MaxStreams.ToString();
        Row(StreamPanel, "Доп. поток: фейды вход/выход, мс", _extraIn, _extraOut, _extraPitch);
        Row(StreamPanel, "Цикл: фейды вход/выход, мс", _loopIn, _loopOut, _loopPitch);
        Row(StreamPanel, "Лимит одновременных звуков", _limit,
            new TextBlock { Text = "(16–32)", Foreground = hintBrush, VerticalAlignment = VerticalAlignment.Center });

        (_mainNorm.IsChecked, _extraNorm.IsChecked, _loopNorm.IsChecked) = (s.MainNormalize, s.ExtraNormalize, s.LoopNormalize);
        Row(StreamPanel, "Нормализация громкости", _mainNorm, _extraNorm, _loopNorm);

        _normTargetSlider.Value = Math.Clamp(s.NormalizeTargetLufs, LoudnessAnalyzer.MinTargetLufs, LoudnessAnalyzer.MaxTargetLufs);
        var normTargetText = new TextBlock
        {
            Text = $"{_normTargetSlider.Value:0.0} LUFS",
            Width = 74,
            FontFamily = new FontFamily("Consolas"),
            Foreground = hintBrush,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _normTargetSlider.ValueChanged += (_, _) =>
        {
            s.NormalizeTargetLufs = Math.Round(_normTargetSlider.Value, 1);
            normTargetText.Text = $"{s.NormalizeTargetLufs:0.0} LUFS";
        };
        Row(StreamPanel, "Целевой уровень (LUFS)", _normTargetSlider, normTargetText);
        StreamPanel.Children.Add(new TextBlock
        {
            Text = "Анализ громкости (LUFS + пик) идёт в фоне с защитой от клиппинга до -1 dBFS. -14 LUFS — стандарт, -12 — громче, -16 — мягче.",
            Foreground = hintBrush,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 0),
        });

        _headerText.Width = 160;
        _headerText.Text = s.HeaderText;
        var flags = new (string Title, bool On)[]
        {
            ("название", s.ShowTitle), ("надпись", s.ShowLogo), ("таймер", s.ShowTimer),
            ("шкала громкости", s.ShowMeters), ("анализатор", s.ShowSpectrum),
        };
        _headerChecks = flags.Select(f => new CheckBox { Content = f.Title, IsChecked = f.On }).ToArray();
        Row(HeaderPanel, "Надпись по центру", _headerText);
        Row(HeaderPanel, "Показывать вверху", _headerChecks);

        void ColorRow(string title, string current, string fallback, Action<string> set)
        {
            var button = new Button { Width = 56, Height = 22 };
            void Paint(string hex) => button.Background = ColorUtil.ParseBrushOr(hex, fallback);
            Paint(current);
            button.Click += (_, _) =>
            {
                if (ColorWindow.Ask(this, current) is not { } color) return;
                current = color;
                set(color);
                Paint(color);
            };
            Row(MapPanel, title, button);
        }

        ColorRow("Фон карты", s.MapBackground, "#101318", c => s.MapBackground = c);
        ColorRow("Сетка", s.GridColor, "#1A2028", c => s.GridColor = c);
        ColorRow("Рамка основного потока", s.MainFrameColor, "#5FB36A", c => s.MainFrameColor = c);
        ColorRow("Рамка дополнительного", s.ExtraFrameColor, "#4A90E2", c => s.ExtraFrameColor = c);
        ColorRow("Рамка цикличного", s.LoopFrameColor, "#9B6BDF", c => s.LoopFrameColor = c);

        var autoFitCheck = new CheckBox
        {
            Content = "Автоподбор шрифта под размер блока (вписывать название целиком)",
            IsChecked = s.AutoFitBlockFont,
            Margin = new Thickness(0, 8, 0, 2),
        };
        MapPanel.Children.Add(autoFitCheck);

        var fontTitle = new TextBlock { Width = 210, VerticalAlignment = VerticalAlignment.Center };
        var fontValue = new TextBlock { Width = 44, VerticalAlignment = VerticalAlignment.Center, Foreground = hintBrush };
        var fontSlider = new Slider { Width = 200, IsSnapToTickEnabled = true, TickFrequency = 1 };
        bool syncingFont = false;
        void SyncFontControls()
        {
            syncingFont = true;
            if (s.AutoFitBlockFont)
            {
                fontTitle.Text = "Макс. размер шрифта";
                fontSlider.Minimum = 12;
                fontSlider.Maximum = 64;
                fontSlider.Value = Math.Clamp(s.MaxBlockFontSize, 12, 64);
            }
            else
            {
                fontTitle.Text = "Размер подписей на блоках";
                fontSlider.Minimum = 9;
                fontSlider.Maximum = 28;
                fontSlider.Value = Math.Clamp(s.BlockFontSize, 9, 28);
            }
            fontValue.Text = $"{fontSlider.Value:0} pt";
            syncingFont = false;
        }
        autoFitCheck.Click += (_, _) =>
        {
            s.AutoFitBlockFont = autoFitCheck.IsChecked == true;
            SyncFontControls();
        };
        fontSlider.ValueChanged += (_, _) =>
        {
            if (syncingFont) return;
            if (s.AutoFitBlockFont) s.MaxBlockFontSize = fontSlider.Value;
            else s.BlockFontSize = fontSlider.Value;
            fontValue.Text = $"{fontSlider.Value:0} pt";
        };
        SyncFontControls();
        var fontRow = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        fontRow.Children.Add(fontTitle);
        fontSlider.Margin = new Thickness(0, 0, 8, 0);
        fontRow.Children.Add(fontSlider);
        fontRow.Children.Add(fontValue);
        MapPanel.Children.Add(fontRow);

        _playedDim.Text = s.PlayedDimSeconds.ToString();
        Row(MapPanel, "Затемнение сыгранных, с", _playedDim,
            new TextBlock { Text = "(0 = держать до сброса Ctrl+R)", Foreground = hintBrush, VerticalAlignment = VerticalAlignment.Center });

        var customCursor = new CheckBox
        {
            Content = "Фирменный курсор MuroPlayer",
            IsChecked = s.UseCustomCursor,
            Margin = new Thickness(0, 8, 0, 0),
        };
        customCursor.Click += (_, _) =>
        {
            s.UseCustomCursor = customCursor.IsChecked == true;
            AppCursors.ApplyAll();
        };
        MapPanel.Children.Add(customCursor);

        _hotkeys.Width = 260;
        _hotkeys.FontFamily = new FontFamily("Consolas");
        _hotkeys.Text = s.PageHotkeys;
        var resetHotkeys = new Button { Content = "По умолчанию", Padding = new Thickness(8, 3, 8, 3) };
        resetHotkeys.Click += (_, _) => _hotkeys.Text = HotkeyList.Default;
        Row(MapPanel, "Горячие клавиши страниц", _hotkeys, resetHotkeys);
        MapPanel.Children.Add(new TextBlock
        {
            Text = "Порядок важен: страница N получает N-ю клавишу (только 0–9 и латинские A–Z, без повторов).",
            Foreground = hintBrush, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0),
        });
    }
}
