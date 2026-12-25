using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MuroPlayer.Audio;
using MuroPlayer.Settings;

namespace MuroPlayer;

/// <summary>Цепочки эффектов. Изменения слышны сразу; «Отмена» возвращает прежние.</summary>
public sealed class EffectsWindow : Window
{
    private readonly EffectChain[] _chains;
    private readonly List<Effect>[] _backup;
    private readonly ComboBox _stream = new() { ItemsSource = new[] { "Основной поток", "Дополнительный", "Цикличный" } };
    private readonly ComboBox _add = new() { ItemsSource = FxKind.All.Select(k => k.Name).ToArray() };
    private readonly ListBox _list = new()
    {
        Height = 140,
        Background = ColorUtil.FrozenBrush(Color.FromRgb(0x14, 0x17, 0x1C)),
        BorderBrush = ColorUtil.FrozenBrush(Color.FromRgb(0x2E, 0x36, 0x41)),
        Foreground = ColorUtil.FrozenBrush(Color.FromRgb(0xE6, 0xE6, 0xE6)),
    };
    private readonly StackPanel _params = new();
    private readonly Action _changed;
    private bool _applied;

    private EffectChain Chain => _chains[Math.Clamp(_stream.SelectedIndex, 0, _chains.Length - 1)];
    private Effect? Current => _list.SelectedIndex >= 0 && _list.SelectedIndex < Chain.Items.Count ? Chain.Items[_list.SelectedIndex] : null;

    public EffectsWindow(Action changed)
    {
        var s = AppSettings.Current;
        _chains = [s.MainEffects, s.ExtraEffects, s.LoopEffects];
        _backup = _chains.Select(c => c.Items.Select(e => e.Copy()).ToList()).ToArray();
        _changed = changed;
        Title = "Эффекты";
        Icon = App.AppIcon;
        Width = 420;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = ColorUtil.FrozenBrush(Color.FromRgb(0x1B, 0x20, 0x28));

        if (Application.Current?.TryFindResource("RowItem") is Style rowStyle)
            _list.ItemContainerStyle = rowStyle;

        var root = new StackPanel { Margin = new Thickness(12) };
        WrapPanel Row(params (string Text, Action Do)[] buttons)
        {
            var row = new WrapPanel { Margin = new Thickness(0, 6, 0, 6) };
            foreach (var (text, action) in buttons)
            {
                var button = new Button { Content = text, Margin = new Thickness(0, 0, 6, 0) };
                button.Click += (_, _) => action();
                row.Children.Add(button);
            }
            root.Children.Add(row);
            return row;
        }
        root.Children.Add(_stream);
        _add.Margin = new Thickness(0, 6, 0, 6);
        root.Children.Add(_add);
        root.Children.Add(_list);
        Row(("Добавить", () =>
            {
                if (_add.SelectedIndex < 0) return;
                Chain.Items.Add(MuroPlayer.Audio.Effect.Of(FxKind.All[_add.SelectedIndex]));
                Refresh(Chain.Items.Count - 1);
                Changed();
            }),
            ("Убрать", () => { if (Current is { } e) { Chain.Items.Remove(e); Refresh(0); Changed(); } }),
            ("↑", () => Move(-1)), ("↓", () => Move(1)),
            ("Восстановить значения", () =>
            {
                if (Current?.Kind is not { } kind) return;
                Current.Values = MuroPlayer.Audio.Effect.Of(kind).Values;
                ShowParams();
                Changed();
            }));
        root.Children.Add(_params);
        Row(("Применить", () => { _applied = true; Close(); }), ("Отмена", Close));
        Content = root;
        WindowChromeHelper.Apply(this, allowMinimize: true, closeOnEscape: true);

        _stream.SelectionChanged += (_, _) => Refresh(0);
        _list.SelectionChanged += (_, _) => ShowParams();
        _stream.SelectedIndex = 0;
        _add.SelectedIndex = 0;
        Closed += (_, _) =>
        {
            if (!_applied)
            {
                for (int i = 0; i < _chains.Length; i++) { _chains[i].Items = _backup[i]; _chains[i].Version++; }
                _changed();
            }
            else
            {
                _changed();
                AppSettings.Current.Save();
            }
        };
    }

    private void Changed()
    {
        Chain.Version++;
        _changed();
    }

    private void Move(int step)
    {
        int i = _list.SelectedIndex, j = i + step;
        if (i < 0 || j < 0 || j >= Chain.Items.Count) return;
        (Chain.Items[i], Chain.Items[j]) = (Chain.Items[j], Chain.Items[i]);
        Refresh(j);
        Changed();
    }

    private void Refresh(int select)
    {
        _list.Items.Clear();
        foreach (var effect in Chain.Items)
        {
            var box = new CheckBox { Content = effect.Kind?.Name ?? $"Эффект #{effect.Type}", IsChecked = effect.Enabled };
            box.Click += (_, _) => { effect.Enabled = box.IsChecked == true; Changed(); };
            _list.Items.Add(box);
        }
        _list.SelectedIndex = Chain.Items.Count == 0 ? -1 : Math.Clamp(select, 0, Chain.Items.Count - 1);
        ShowParams();
    }

    private void ShowParams()
    {
        _params.Children.Clear();
        if (Current is not { Kind: { } kind } effect) return;
        for (int i = 0; i < kind.Params.Length && i < effect.Values.Length; i++)
        {
            int index = i;
            var info = kind.Params[i];
            var label = new TextBlock { Foreground = Brushes.White };
            void Label() => label.Text = $"{info.Name}: {effect.Values[index]:0.###}";
            var slider = new Slider
            {
                Minimum = info.Min, Maximum = info.Max, Value = Math.Clamp(effect.Values[i], info.Min, info.Max),
                IsSnapToTickEnabled = info.Integer, TickFrequency = 1,
                ToolTip = $"ПКМ — ввести точное значение ({info.Min:0.###} .. {info.Max:0.###})",
            };
            slider.ValueChanged += (_, _) => { effect.Values[index] = (float)slider.Value; Label(); Changed(); };
            slider.PreviewMouseRightButtonDown += (_, e) =>
            {
                e.Handled = true;
                string initial = effect.Values[index].ToString("0.###", CultureInfo.CurrentCulture);
                string? raw = InputDialog.Ask(this, info.Name,
                    $"Точное значение ({info.Min:0.###} .. {info.Max:0.###}):", initial);
                if (raw == null) return;
                if (!double.TryParse(raw.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed))
                {
                    AppDialog.Show(this, "Введите число.", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                double clamped = Math.Clamp(parsed, info.Min, info.Max);
                if (info.Integer) clamped = Math.Round(clamped);
                slider.Value = clamped;
            };
            Label();
            _params.Children.Add(label);
            _params.Children.Add(slider);
        }
    }
}
