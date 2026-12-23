using System.Windows;
using System.Windows.Media.Animation;
using MuroPlayer.Audio;
using MuroPlayer.Settings;

namespace MuroPlayer;

/// <summary>Эффекты потоков и короткие анимации интерфейса.</summary>
public partial class MainWindow
{
    private EffectsWindow? _effects;

    private void SetupEffects()
    {
        static Action<IPlayable> With(Func<EffectChain> chain) => p => (p as FilePlayer)?.ApplyEffects(chain());
        _main.Prepare = With(() => AppSettings.Current.MainEffects);
        _extra.Prepare = With(() => AppSettings.Current.ExtraEffects);
        _loop.Prepare = With(() => AppSettings.Current.LoopEffects);
        PageTabs.SelectionChanged += (_, _) => FadeIn(Map, 0.35);
    }

    private void EffectsTab_Click(object sender, RoutedEventArgs e)
    {
        if (_effects != null)
        {
            _effects.Activate();
            return;
        }
        _effects = new EffectsWindow(() =>
        {
            // Сразу применяем к тому, что уже играет.
            foreach (var p in _main.Players) _main.Prepare?.Invoke(p);
            foreach (var p in _extra.Players) _extra.Prepare?.Invoke(p);
            foreach (var p in _loop.Players) _loop.Prepare?.Invoke(p);
        }) { Owner = this };
        _effects.Closed += (_, _) =>
        {
            _effects = null;
            EffectsTab.IsActive = false;
        };
        EffectsTab.IsActive = true;
        _effects.Show();
    }

    private static void FadeIn(UIElement element, double from = 0) =>
        element.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(from, 1, TimeSpan.FromMilliseconds(140)));
}
