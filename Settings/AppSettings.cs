using System.IO;
using System.Text;
using System.Text.Json;

namespace MuroPlayer.Settings;

/// <summary>Настройки программы. Хранятся в settings.json рядом с exe.</summary>
public sealed class AppSettings
{
    /// <summary>Специальное значение настройки устройства: «Не используется».</summary>
    public const string NoDevice = "__NONE__";

    /// <summary>Устройство вывода для режима плеера (название).</summary>
    public string OutputDevice { get; set; } = "";
    /// <summary>Устройство для редактора и окна репетиции (название).</summary>
    public string RehearsalDevice { get; set; } = "";

    /// <summary>Основной поток: громкость 0..1, фейды по умолчанию (мс), кроссфейд, сохранение тона.</summary>
    public double MainVolume { get; set; } = 0.5;
    public int MainFadeInMs { get; set; } = 0;
    public int MainFadeOutMs { get; set; } = 500;
    public bool Crossfade { get; set; }
    public bool MainPreservePitch { get; set; }

    public double Volume { get; set; } = 0.8;
    public double EditorVolume { get; set; } = 0.5;
    /// <summary>Звуки интерфейса программы (выводятся на устройство редактора; громкость по умолчанию 75%).</summary>
    public bool UiSoundsEnabled { get; set; } = true;
    public double UiSoundsVolume { get; set; } = 0.75;
    public bool PreservePitch { get; set; }
    public int FadeInMs { get; set; } = 0;
    public int FadeOutMs { get; set; } = 500;

    /// <summary>Буфер потока, мс. Меньше значение, быстрее реакция на смену скорости и эффектов.</summary>
    public int BufferMs { get; set; } = 100;
    /// <summary>Период обновления BASS, мс (5-100).</summary>
    public int UpdatePeriodMs { get; set; } = 10;
    /// <summary>Буфер устройства, мс. 0 = по умолчанию.</summary>
    public int DeviceBufferMs { get; set; } = 0;

    public string LastDirectory { get; set; } = "";

    /// <summary>Имя файла последнего открытого проекта.</summary>
    public string LastProject { get; set; } = "";
    public List<string> RecentColors { get; set; } = new();
    public double ExtraVolume { get; set; } = 0.5;
    public int ExtraFadeInMs { get; set; }
    public int ExtraFadeOutMs { get; set; } = 500;
    public bool ExtraPreservePitch { get; set; }
    public double LoopVolume { get; set; } = 0.5;
    public int LoopFadeInMs { get; set; }
    public int LoopFadeOutMs { get; set; } = 500;
    public bool LoopPreservePitch { get; set; }
    /// <summary>Авто-нормализация громкости по потокам (оффлайн-анализ LUFS + защита по пику).</summary>
    public bool MainNormalize { get; set; }
    public bool ExtraNormalize { get; set; }
    public bool LoopNormalize { get; set; }
    /// <summary>Целевой уровень нормализации в LUFS (-20 .. -8, по умолчанию -14).</summary>
    public double NormalizeTargetLufs { get; set; } = -14.0;
    public int MaxStreams { get; set; } = 16;
    public string HeaderText { get; set; } = "МУР";
    public bool ShowTitle { get; set; } = true;
    public bool ShowLogo { get; set; } = true;
    public bool ShowTimer { get; set; } = true;
    public bool ShowMeters { get; set; } = true;
    public bool ShowSpectrum { get; set; } = true;
    public MuroPlayer.Audio.EffectChain MainEffects { get; set; } = new();
    public MuroPlayer.Audio.EffectChain ExtraEffects { get; set; } = new();
    public MuroPlayer.Audio.EffectChain LoopEffects { get; set; } = new();
    public string MapBackground { get; set; } = "#101318";
    public string GridColor { get; set; } = "#1A2028";
    public string MainFrameColor { get; set; } = "#5FB36A";
    public string ExtraFrameColor { get; set; } = "#4A90E2";
    public string LoopFrameColor { get; set; } = "#9B6BDF";
    public double BlockFontSize { get; set; } = 13;
    /// <summary>Автоподбор размера шрифта под размеры каждого блока (цель — вписать название целиком).</summary>
    public bool AutoFitBlockFont { get; set; } = true;
    /// <summary>Максимальный размер шрифта при автоподборе (12..64).</summary>
    public double MaxBlockFontSize { get; set; } = 28;
    /// <summary>Время затемнения сыгранного блока, секунды. 0 = держать до ручного сброса (Ctrl+R).</summary>
    public int PlayedDimSeconds { get; set; } = 10;
    /// <summary>Использовать фирменный курсор MuroPlayer вместо стандартного Windows.</summary>
    public bool UseCustomCursor { get; set; } = true;
    public double WindowLeft { get; set; }
    public double WindowTop { get; set; }
    public double WindowWidth { get; set; }
    public double WindowHeight { get; set; }
    public bool WindowMaximized { get; set; }
    /// <summary>Папка проектов. Пусто = папка PROJECT рядом с exe.</summary>
    public string ProjectsDirectory { get; set; } = "";
    /// <summary>Автосохранение, секунды после изменения. 0 = выключено.</summary>
    public int AutoSaveSeconds { get; set; } = 60;
    /// <summary>Горячие клавиши страниц по порядку.</summary>
    public string PageHotkeys { get; set; } = "1234567QWERTYUASDFGHJZXCVBNM";

    private static string FilePath => Path.Combine(AppContext.BaseDirectory, "settings.json");

    public static AppSettings Current { get; } = Load();

    private static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath, Encoding.UTF8)) ?? new AppSettings();
        }
        catch (Exception ex)
        {
            // Повреждённый файл настроек не должен ронять программу, но пишем в лог.
            AppLogger.Error("AppSettings.Load", ex);
        }
        return new AppSettings();
    }

    public bool Save()
    {
        try
        {
            string json = JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });
            string tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, json, new UTF8Encoding(false));
            File.Move(tmp, FilePath, overwrite: true);
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Error("AppSettings.Save", ex);
            return false;
        }
    }
}
