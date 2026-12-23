using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using MuroPlayer.Audio;
using MuroPlayer.Settings;

namespace MuroPlayer;

/// <summary>Окно репетиции: звук открывается как в обычном плеере и играет на выбранное устройство.</summary>
public partial class RehearsalWindow : Window
{
    private readonly DispatcherTimer _timer;
    private readonly PositionSmoother _smoother = new();
    private FilePlayer? _player;
    private CancellationTokenSource? _waveCts;
    private string? _filePath;
    private AudioDeviceInfo? _device;
    private bool _ready;
    private bool _updatingUi;
    private double _loopA = -1;
    private double _loopB = -1;
    private double _lastShown = -1;

    public RehearsalWindow()
    {
        InitializeComponent();
        WindowChromeHelper.Apply(this, allowMinimize: true);

        var s = AppSettings.Current;
        VolumeSlider.Value = Math.Clamp(s.Volume, 0, 1) * 100;
        PreserveCheck.IsChecked = s.PreservePitch;
        FadeInBox.Text = s.FadeInMs.ToString();
        FadeOutBox.Text = s.FadeOutMs.ToString();
        LoadDevices();

        Wave.SeekRequested += OnSeekRequested;
        Wave.LoopSelected += OnLoopSelected;

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(10) };
        _timer.Tick += (_, _) => OnTick();
        _timer.Start();
        CompositionTarget.Rendering += OnFrame;

        _ready = true;
        UpdateVolumeText();
        UpdateSpeedText();
        UpdateTransportUi();
        ApplyLoop();
    }

    // ---------- устройства ----------

    private static readonly AudioDeviceInfo NoneDevice = new(0, "Не используется", false);

    private void LoadDevices()
    {
        _updatingUi = true;
        var devices = new List<AudioDeviceInfo> { NoneDevice };
        devices.AddRange(AudioEngine.GetOutputDevices());
        DeviceCombo.ItemsSource = devices;
        string saved = AppSettings.Current.RehearsalDevice;
        _device = saved == AppSettings.NoDevice
                  ? NoneDevice
                  : devices.FirstOrDefault(d => d.Index > 0 && d.Name == saved)
                    ?? devices.FirstOrDefault(d => d.IsDefault)
                    ?? devices.FirstOrDefault(d => d.Index > 0)
                    ?? NoneDevice;
        DeviceCombo.SelectedItem = _device;
        _updatingUi = false;
    }

    private void RefreshDevicesButton_Click(object sender, RoutedEventArgs e) => LoadDevices();

    private void DeviceCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready || _updatingUi) return;
        _device = DeviceCombo.SelectedItem as AudioDeviceInfo;
        if (_device != null)
            AppSettings.Current.RehearsalDevice = _device.Index == 0 ? AppSettings.NoDevice : _device.Name;
        RebuildPlayer();
    }

    // ---------- открытие файла ----------

    private void OpenButton_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Выберите звуковой файл",
            Filter = "Звуковые файлы|*.mp3;*.wav;*.flac;*.ogg;*.opus;*.m4a;*.aac;*.wma;*.aif;*.aiff|Все файлы|*.*",
            InitialDirectory = Directory.Exists(AppSettings.Current.LastDirectory)
                ? AppSettings.Current.LastDirectory
                : "",
        };
        if (dlg.ShowDialog(this) == true)
        {
            AppSettings.Current.LastDirectory = Path.GetDirectoryName(dlg.FileName) ?? "";
            OpenFile(dlg.FileName);
        }
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop) &&
            e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0 &&
            File.Exists(files[0]))
        {
            OpenFile(files[0]);
        }
    }

    private FilePlayer? CreatePlayer(string path)
    {
        if (_device == null || _device.Index < 1)
        {
            AppDialog.Show(this, "Сначала выберите устройство вывода (сейчас выбрано «Не используется»).", "Репетиция",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return null;
        }
        try
        {
            return FilePlayer.Open(path, _device.Index, PreserveCheck.IsChecked == true,
                SpeedSlider.Value / 100.0, (float)(VolumeSlider.Value / 100.0));
        }
        catch (AudioException ex)
        {
            AppDialog.Show(this, ex.Message, "Не удалось открыть файл",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return null;
        }
    }

    private void TakeStart_Click(object sender, RoutedEventArgs e) => Take(true);

    private void TakeEnd_Click(object sender, RoutedEventArgs e) => Take(false);

    private void Take(bool isStart)
    {
        if (_player != null) (Owner as MainWindow)?.TakeFromRehearsal(_filePath, _player.Position, isStart);
    }

    internal void OpenBlock(string path, int startMs, int endMs)
    {
        OpenFile(path);
        if (_player == null) return;

        double startSec = Math.Clamp(startMs / 1000.0, 0, _player.Length);
        double endSec = endMs > startMs ? Math.Min(endMs / 1000.0, _player.Length) : 0;

        if (startSec > 0)
        {
            _player.Position = startSec;
            _smoother.Reset(startSec);
            Wave.Position = startSec;
        }
        if (startMs > 0 || endMs > 0)
        {
            _loopA = startSec;
            _loopB = endSec > startSec ? endSec : _player.Length;
            ApplyLoop();
        }
    }

    internal void OpenFile(string path)
    {
        var np = CreatePlayer(path);
        if (np == null) return;

        _player?.Dispose();
        _player = np;
        _filePath = path;
        _loopA = _loopB = -1;
        _lastShown = -1;
        _smoother.Reset(0);

        FileNameText.Text = Path.GetFileName(path);
        Wave.Peaks = null;
        Wave.Duration = np.Length;
        Wave.Position = 0;
        ApplyLoop();
        StartWaveform(path);
        UpdateTransportUi();
    }

    /// <summary>Пересоздаёт плеер на том же файле и позиции (смена устройства или режима сохранения тона).</summary>
    private void RebuildPlayer()
    {
        if (_player == null || _filePath == null) return;

        double pos = _player.Position;
        bool wasPlaying = _player.IsPlaying;
        _player.Dispose();
        _player = null;

        var np = CreatePlayer(_filePath);
        if (np == null)
        {
            UpdateTransportUi();
            return;
        }

        _player = np;
        _player.Position = pos;
        _smoother.Reset(pos);
        ApplyLoop();
        if (wasPlaying) _player.Play();
        UpdateTransportUi();
    }

    private async void StartWaveform(string path)
    {
        var prev = _waveCts;
        _waveCts = null;
        if (prev != null)
        {
            prev.Cancel();
            prev.Dispose();
        }
        var cts = new CancellationTokenSource();
        var token = cts.Token;
        _waveCts = cts;

        float[] peaks;
        try
        {
            peaks = await Task.Run(() => WaveformBuilder.Build(path, 2400, token), token);
        }
        catch (Exception)
        {
            return; // отмена или не удалось построить волну: играть можно и без неё
        }

        if (token.IsCancellationRequested || path != _filePath) return;
        Wave.Peaks = peaks;
    }

    // ---------- управление воспроизведением ----------

    private static int ReadMs(TextBox box) =>
        int.TryParse(box.Text.Trim(), out int v) ? Math.Clamp(v, 0, 10000) : 0;

    /// <summary>Кнопка «Играть»: всегда с нарастанием (значение из поля), в том числе после паузы.</summary>
    private void StartPlayback()
    {
        if (_player == null || _player.IsPlaying) return;
        _player.Play(ReadMs(FadeInBox));
        UpdateTransportUi();
    }

    /// <summary>Пробел и кнопка «Пауза»: пауза или продолжение. Продолжение после паузы идёт без нарастания.</summary>
    private void TogglePause()
    {
        if (_player == null) return;
        if (_player.IsPlaying) _player.Pause();
        else if (_player.IsPaused) _player.Play(0);
        else _player.Play(ReadMs(FadeInBox));
        UpdateTransportUi();
    }

    private void SeekBy(double delta)
    {
        if (_player == null) return;
        _player.Position = _player.Position + delta;
        _smoother.Reset(_player.Position);
    }

    private void PlayButton_Click(object sender, RoutedEventArgs e) => StartPlayback();
    private void PauseButton_Click(object sender, RoutedEventArgs e) => TogglePause();
    private void StopButton_Click(object sender, RoutedEventArgs e) { _player?.Stop(0); UpdateTransportUi(); }
    private void StopFadeButton_Click(object sender, RoutedEventArgs e) { _player?.Stop(ReadMs(FadeOutBox)); UpdateTransportUi(); }
    private void SeekBack5_Click(object sender, RoutedEventArgs e) => SeekBy(-5);
    private void SeekBack1_Click(object sender, RoutedEventArgs e) => SeekBy(-1);
    private void SeekForward1_Click(object sender, RoutedEventArgs e) => SeekBy(1);
    private void SeekForward5_Click(object sender, RoutedEventArgs e) => SeekBy(5);

    private void OnSeekRequested(double seconds)
    {
        if (_player == null) return;
        _player.Position = seconds;
        _smoother.Reset(_player.Position);
    }

    /// <summary>Выделение фрагмента правой кнопкой мыши на волне задаёт метки A и B.</summary>
    private void OnLoopSelected(double a, double b)
    {
        _loopA = a;
        _loopB = b;
        ApplyLoop();
    }

    /// <summary>Логика воспроизведения (фейды, повтор, конец звука): часто, независимо от отрисовки.</summary>
    private void OnTick()
    {
        if (_player == null) return;
        _player.Update();
        UpdateTransportUi();
    }

    /// <summary>Отрисовка курсора и времени: на каждый кадр, с плавным движением.</summary>
    private void OnFrame(object? sender, EventArgs e)
    {
        if (_player == null) return;
        bool playing = _player.IsPlaying;
        double pos = _player.Position;
        if (!playing && Math.Abs(pos - _lastShown) < 1e-4) return;

        double shown = _smoother.Update(pos, playing, SpeedSlider.Value / 100.0);
        _lastShown = shown;
        Wave.Position = shown;

        string text = $"{Fmt(shown)} / {Fmt(_player.Length)}";
        if (TimeText.Text != text) TimeText.Text = text;
    }

    private static string Fmt(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return $"{(int)t.TotalMinutes}:{t.Seconds:00}.{t.Milliseconds:000}";
    }

    private void UpdateTransportUi()
    {
        bool hasPlayer = _player != null;
        bool playing = hasPlayer && _player!.IsPlaying;
        bool paused = hasPlayer && _player!.IsPaused;

        PlayButton.IsEnabled = hasPlayer && !playing;
        PauseButton.IsEnabled = playing || paused;
        StopButton.IsEnabled = hasPlayer;
        StopFadeButton.IsEnabled = hasPlayer;

        string pauseText = paused ? "Продолжить" : "Пауза";
        if ((PauseButton.Content as string) != pauseText)
            PauseButton.Content = pauseText;
    }

    // ---------- повтор A-B ----------

    private void SetA_Click(object sender, RoutedEventArgs e)
    {
        if (_player == null) return;
        _loopA = _player.Position;
        ApplyLoop();
    }

    private void SetB_Click(object sender, RoutedEventArgs e)
    {
        if (_player == null) return;
        _loopB = _player.Position;
        ApplyLoop();
    }

    private void ClearLoop_Click(object sender, RoutedEventArgs e)
    {
        _loopA = _loopB = -1;
        LoopCheck.IsChecked = false;
        ApplyLoop();
    }

    private void LoopCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_ready) ApplyLoop();
    }

    private void ApplyLoop()
    {
        bool valid = _loopA >= 0 && _loopB > _loopA;
        if (_player != null)
        {
            _player.LoopStart = _loopA;
            _player.LoopEnd = _loopB;
            _player.LoopEnabled = LoopCheck.IsChecked == true && valid;
        }
        Wave.LoopA = _loopA;
        Wave.LoopB = _loopB;

        string a = _loopA >= 0 ? Fmt(_loopA) : "–";
        string b = _loopB >= 0 ? Fmt(_loopB) : "–";
        LoopText.Text = $"A: {a}   B: {b}" + (valid ? "" : "   (нужно A < B)");
    }

    // ---------- скорость, громкость ----------

    private void SpeedSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_ready) return;
        UpdateSpeedText();
        if (_player != null) _player.Speed = SpeedSlider.Value / 100.0;
    }

    private void SpeedReset_Click(object sender, RoutedEventArgs e) => SpeedSlider.Value = 100;

    private void UpdateSpeedText() => SpeedText.Text = $"{SpeedSlider.Value:0}%";

    private void PreserveCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        AppSettings.Current.PreservePitch = PreserveCheck.IsChecked == true;
        RebuildPlayer();
    }

    private void VolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_ready) return;
        UpdateVolumeText();
        if (_player != null) _player.Volume = (float)(VolumeSlider.Value / 100.0);
    }

    private void UpdateVolumeText() => VolumeText.Text = $"{VolumeSlider.Value:0}%";

    // ---------- клавиши и закрытие ----------

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.FocusedElement is TextBox) return;
        if (DeviceCombo.IsDropDownOpen) return;

        bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        switch (e.Key)
        {
            case Key.A:
            case Key.B:
                // Курсор на метку A или B, если она поставлена.
                double mark = e.Key == Key.A ? _loopA : _loopB;
                if (_player != null && mark >= 0)
                {
                    _player.Position = mark;
                    _smoother.Reset(mark);
                }
                e.Handled = true;
                break;
            case Key.Space:
                TogglePause();
                e.Handled = true;
                break;
            case Key.Left:
                SeekBy(shift ? -5 : -1);
                e.Handled = true;
                break;
            case Key.Right:
                SeekBy(shift ? 5 : 1);
                e.Handled = true;
                break;
            case Key.Home:
                if (_player != null)
                {
                    _player.Position = 0;
                    _smoother.Reset(0);
                }
                e.Handled = true;
                break;
        }
    }

    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        var s = AppSettings.Current;
        s.Volume = VolumeSlider.Value / 100.0;
        s.PreservePitch = PreserveCheck.IsChecked == true;
        s.FadeInMs = ReadMs(FadeInBox);
        s.FadeOutMs = ReadMs(FadeOutBox);
        s.Save();

        _timer.Stop();
        CompositionTarget.Rendering -= OnFrame;
        if (_waveCts != null)
        {
            _waveCts.Cancel();
            _waveCts.Dispose();
            _waveCts = null;
        }
        _player?.Dispose();
        _player = null;
    }
}
