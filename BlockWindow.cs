using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using MuroPlayer.Audio;
using MuroPlayer.Model;
using MuroPlayer.Settings;

namespace MuroPlayer;

/// <summary>Окно блока. Блок меняется только по «Применить».</summary>
public sealed class BlockWindow : Window
{
    private const string AudioFilter =
        "Звуковые файлы|*.mp3;*.wav;*.flac;*.ogg;*.opus;*.m4a;*.aac;*.wma;*.aif;*.aiff;*.mp2;*.mp1|Все файлы|*.*";

    private readonly TextBox _name = new(), _start = new(), _end = new(), _fadeIn = new(), _fadeOut = new();
    private readonly Slider _blockVolume = new() { Minimum = 0, Maximum = 200, TickFrequency = 5, IsSnapToTickEnabled = true };
    private readonly TextBlock _blockVolumeText = new() { Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _file = new() { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.Gray };
    private readonly TextBlock _silenceInfo = new() { Foreground = Brushes.Gray, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 4, 0, 0) };
    private CancellationTokenSource? _silenceCts;
    private string _path;
    private (int Start, int End, int? FadeIn, int? FadeOut, double Volume) _parsed;

    private BlockWindow(SoundBlock block, EditorPreview preview, int defaultFadeInMs)
    {
        Title = "Блок";
        Icon = App.AppIcon;
        Width = 430;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = ColorUtil.FrozenBrush(Color.FromRgb(0x1B, 0x20, 0x28));
        Foreground = Brushes.White;

        var root = new StackPanel { Margin = new Thickness(12) };
        void Label(string text) => root.Children.Add(new TextBlock { Text = text, Margin = new Thickness(0, 8, 0, 2) });
        Button Make(Panel panel, string text, Action action)
        {
            var button = new Button { Content = text, Margin = new Thickness(0, 4, 6, 0) };
            button.Click += (_, _) => action();
            panel.Children.Add(button);
            return button;
        }
        WrapPanel Row()
        {
            var row = new WrapPanel();
            root.Children.Add(row);
            return row;
        }

        _path = block.FilePath;
        (_name.Text, _file.Text) = (block.Name, _path);
        (_start.Text, _end.Text) = (block.StartMs.ToString(), block.EndMs.ToString());
        (_fadeIn.Text, _fadeOut.Text) = (block.FadeInMs?.ToString() ?? "", block.FadeOutMs?.ToString() ?? "");
        _blockVolume.Value = Math.Clamp(Math.Round(block.Volume * 100), 0, 200);
        void UpdateBlockVolLabel() => _blockVolumeText.Text = $"{_blockVolume.Value:0}%";
        UpdateBlockVolLabel();
        _blockVolume.ValueChanged += (_, _) => UpdateBlockVolLabel();

        Label("Название");
        root.Children.Add(_name);
        Make(Row(), "Название из файла", () => _name.Text = Path.GetFileNameWithoutExtension(_path));
        Label("Файл");
        root.Children.Add(_file);
        Make(Row(), "Заменить файл…", () =>
        {
            string? dir = Path.GetDirectoryName(_path);
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
                dir = Directory.Exists(AppSettings.Current.LastDirectory) ? AppSettings.Current.LastDirectory : "";
            var dialog = new OpenFileDialog
            {
                Title = "Выберите звуковой файл",
                Filter = AudioFilter,
                InitialDirectory = dir ?? "",
            };
            if (dialog.ShowDialog(this) == true)
            {
                _file.Text = _path = dialog.FileName;
                _silenceInfo.Text = "";
                AppSettings.Current.LastDirectory = Path.GetDirectoryName(dialog.FileName) ?? "";
            }
        });

        Label("Громкость блока (100% = без поправки)");
        var volRow = new DockPanel();
        var resetVol = new Button { Content = "100%", Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(8, 2, 8, 2) };
        resetVol.Click += (_, _) => _blockVolume.Value = 100;
        DockPanel.SetDock(resetVol, Dock.Right);
        DockPanel.SetDock(_blockVolumeText, Dock.Right);
        volRow.Children.Add(resetVol);
        volRow.Children.Add(_blockVolumeText);
        volRow.Children.Add(_blockVolume);
        root.Children.Add(volRow);

        Label("Начало, мс");
        root.Children.Add(_start);
        var silenceRow = Row();
        Button? trimSilenceBtn = null;
        trimSilenceBtn = Make(silenceRow, "Убрать тишину в начале", async () =>
        {
            _silenceCts?.Cancel();
            _silenceCts?.Dispose();
            var cts = new CancellationTokenSource();
            _silenceCts = cts;

            string targetPath = _path;
            trimSilenceBtn!.IsEnabled = false;
            _silenceInfo.Foreground = Brushes.Gray;
            _silenceInfo.Text = "Поиск…";

            LeadingSilenceResult result;
            try
            {
                result = await Task.Run(() => LoudnessAnalyzer.DetectLeadingSilence(targetPath, token: cts.Token), cts.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            finally
            {
                if (!cts.IsCancellationRequested) trimSilenceBtn.IsEnabled = true;
            }

            if (cts.IsCancellationRequested) return;

            if (!result.Opened)
            {
                _silenceInfo.Text = "";
                if (!string.IsNullOrWhiteSpace(result.Error))
                    AppDialog.Show(this, result.Error, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (result.IsAllSilent)
            {
                _silenceInfo.Foreground = ColorUtil.FrozenBrush(Color.FromRgb(0xF0, 0x9A, 0x3E));
                _silenceInfo.Text = "Весь файл тише −45 dBFS";
                return;
            }

            if (int.TryParse(_end.Text.Trim(), out int endMs) && endMs > 0 && result.SilenceMs >= endMs)
            {
                _silenceInfo.Foreground = ColorUtil.FrozenBrush(Color.FromRgb(0xF0, 0x9A, 0x3E));
                _silenceInfo.Text = $"Найдено {result.SilenceMs} мс ≥ конца ({endMs} мс)";
                return;
            }

            _start.Text = result.SilenceMs.ToString();
            _silenceInfo.Foreground = result.SilenceMs > 0
                ? ColorUtil.FrozenBrush(Color.FromRgb(0x5F, 0xB3, 0x6A))
                : Brushes.Gray;
            _silenceInfo.Text = result.SilenceMs > 0
                ? $"Найдено: {result.SilenceMs} мс"
                : "Тишины в начале нет";
        });
        trimSilenceBtn.ToolTip = "Найти тишину в начале файла (−45 dBFS, отступ 10 мс до атаки) и подставить в «Начало, мс»";
        silenceRow.Children.Add(_silenceInfo);
        Label("Конец, мс (0 = до конца файла)");
        root.Children.Add(_end);
        Label("Нарастание, мс (пусто = по умолчанию)");
        root.Children.Add(_fadeIn);
        Label("Затухание, мс (пусто = по умолчанию)");
        root.Children.Add(_fadeOut);

        Label("Проверка на устройстве редактора");
        var test = Row();
        void Listen(double fromEnd)
        {
            if (!Read(out var v)) return;
            string? error = preview.Play(_path, v.Start, v.End, v.FadeIn ?? defaultFadeInMs, fromEnd, v.Volume);
            if (error != null) AppDialog.Show(this, error, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        Make(test, "С начала", () => Listen(0));
        Make(test, "Последние 3 с", () => Listen(3));
        Make(test, "Стоп", preview.Stop);
        Label("Громкость проверки");
        var volume = new Slider { Minimum = 0, Maximum = 1, Value = preview.Volume };
        volume.ValueChanged += (_, _) => preview.Volume = (float)volume.Value;
        root.Children.Add(volume);

        var buttons = Row();
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        Make(buttons, "Применить", () =>
        {
            if (!Read(out var v)) return;
            _parsed = v;
            DialogResult = true;
        }).IsDefault = true;
        Make(buttons, "Отмена", () => { }).IsCancel = true;
        Content = root;
        WindowChromeHelper.Apply(this, allowMinimize: false);
        Closed += (_, _) =>
        {
            _silenceCts?.Cancel();
            _silenceCts?.Dispose();
            _silenceCts = null;
            preview.Stop();
        };
    }

    private bool Read(out (int Start, int End, int? FadeIn, int? FadeOut, double Volume) value)
    {
        value = default;
        static bool Number(TextBox box, out int? n)
        {
            n = null;
            if (string.IsNullOrWhiteSpace(box.Text)) return true;
            if (!int.TryParse(box.Text.Trim(), out int parsed) || parsed < 0) return false;
            n = parsed;
            return true;
        }
        if (!Number(_start, out var start) || !Number(_end, out var end) ||
            !Number(_fadeIn, out var fadeIn) || !Number(_fadeOut, out var fadeOut) ||
            (end > 0 && end <= (start ?? 0)))
        {
            AppDialog.Show(this, "Нужны целые числа миллисекунд, конец должен быть позже начала.", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        value = (start ?? 0, end ?? 0, fadeIn, fadeOut, Math.Round(_blockVolume.Value / 100.0, 2));
        return true;
    }

    /// <summary>true, если нажали «Применить»; apply вносит изменения в блок.</summary>
    public static bool Ask(Window owner, SoundBlock block, EditorPreview preview, int defaultFadeInMs, out Action apply)
    {
        var w = new BlockWindow(block, preview, defaultFadeInMs) { Owner = owner };
        apply = () => { };
        if (w.ShowDialog() != true) return false;
        var v = w._parsed;
        string name = w._name.Text.Trim();
        string path = w._path;
        apply = () =>
        {
            (block.Name, block.FilePath, block.Volume) = (name, path, v.Volume);
            (block.StartMs, block.EndMs, block.FadeInMs, block.FadeOutMs) = (v.Start, v.End, v.FadeIn, v.FadeOut);
        };
        return true;
    }
}
