namespace MuroPlayer.Audio;

/// <summary>Звук, которым управляет поток воспроизведения. Нужен, чтобы логику потоков можно было проверять без BASS.</summary>
public interface IPlayable
{
    bool IsPlaying { get; }
    bool IsPaused { get; }

    /// <summary>Играет или затухает (ещё не остановлен окончательно).</summary>
    bool IsBusy { get; }

    /// <summary>Звук сейчас затухает перед остановкой.</summary>
    bool IsFadingOut { get; }

    /// <summary>Звук сейчас затухает перед паузой.</summary>
    bool IsPausing { get; }

    /// <summary>Играть по кругу между началом и концом.</summary>
    bool Loop { get; set; }

    double Position { get; }
    double Length { get; }

    /// <summary>Начало и конец воспроизведения в секундах. EndPosition = 0 означает до конца файла.</summary>
    double StartPosition { get; }
    double EndPosition { get; }

    float Volume { get; set; }

    /// <summary>Индивидуальный множитель громкости блока (0..2, по умолчанию 1).</summary>
    float Gain { get; set; }

    double Speed { get; set; }

    void Play(int fadeInMs);
    void Pause(int fadeOutMs);
    void Stop(int fadeOutMs);
    void HardStop();
    void Update();
}

/// <summary>Состояние играющего блока для отрисовки на карте. Позиция и длина считаются в пределах начала и конца блока.</summary>
public readonly record struct PlayingInfo(Guid BlockId, double Position, double Length, bool FadingOut, bool Paused, StreamKind Kind = StreamKind.Main);

/// <summary>Тип потока.</summary>
public enum StreamKind { Main, Extra, Loop }
