using System.Diagnostics;

namespace MuroPlayer.Audio;

/// <summary>
/// BASS отдаёт позицию порциями (особенно у потока с сохранением тона), из-за чего курсор дёргается.
/// Здесь курсор двигается по часам между обновлениями и мягко подтягивается к реальной позиции.
/// При перемотке или переходе повтора A-B (разница больше 0,3 с) сразу встаёт на новое место.
/// </summary>
public sealed class PositionSmoother
{
    private double _shown;
    private long _lastTicks;
    private bool _init;

    public void Reset(double position)
    {
        _shown = position;
        _lastTicks = Stopwatch.GetTimestamp();
        _init = true;
    }

    /// <param name="reported">Позиция от BASS, секунды.</param>
    /// <param name="playing">Идёт ли воспроизведение.</param>
    /// <param name="rate">Скорость воспроизведения (1.0 = нормальная).</param>
    public double Update(double reported, bool playing, double rate)
    {
        long now = Stopwatch.GetTimestamp();
        if (!_init || !playing)
        {
            _shown = reported;
            _lastTicks = now;
            _init = true;
            return _shown;
        }

        double dt = (now - _lastTicks) / (double)Stopwatch.Frequency;
        _lastTicks = now;
        _shown += dt * rate;

        double error = reported - _shown;
        if (Math.Abs(error) > 0.3)
            _shown = reported;
        else
            _shown += error * 0.08;

        return _shown;
    }
}
