using System.IO;
using MuroPlayer.Model;
using MuroPlayer.Settings;

namespace MuroPlayer.Audio;

public enum CheckSeverity
{
    Ok,
    Info,
    Warning,
    Error,
}

public sealed record PreConcertIssue(
    CheckSeverity Severity,
    string Title,
    string Detail,
    SoundPage? Page = null,
    SoundBlock? Block = null,
    bool IsMissingFile = false);

public sealed record PreConcertReport(
    int TotalBlocks,
    int DecodedFiles,
    int LoudnessFilled,
    int MissingFileCount,
    int ErrorCount,
    int WarningCount,
    List<PreConcertIssue> SystemChecks,
    List<PreConcertIssue> BlockIssues);

/// <summary>
/// Глубокая предконцертная проверка проекта и аудиосистемы:
/// — проверяет устройство вывода, разделение выходов (зал/наушники) и плагины BASS;
/// — реально открывает каждый уникальный аудиофайл в decode-потоке BASS, проверяет длину,
///   границы обрезки StartMs/EndMs, нулевую громкость и тишину в файле;
/// — попутно заполняет кэш LUFS/пика для всех блоков проекта.
/// </summary>
public static class PreConcertChecker
{
    public static PreConcertReport Run(
        Project project,
        int activeOutputDevice,
        CancellationToken token,
        IProgress<(int Done, int Total, string Current)>? progress = null,
        Func<string, int, int, CancellationToken, AudioInspectResult>? customInspector = null)
    {
        var systemChecks = new List<PreConcertIssue>();
        var blockIssues = new List<PreConcertIssue>();

        // 1. Проверка устройств и плагинов BASS (если не запущено из юнит-теста без инициализации BASS).
        if (customInspector == null)
        {
            var s = AppSettings.Current;
            var devices = AudioEngine.GetOutputDevices();
            var mainDev = s.OutputDevice == AppSettings.NoDevice
                ? null
                : devices.FirstOrDefault(d => d.Name == s.OutputDevice)
                  ?? devices.FirstOrDefault(d => d.IsDefault)
                  ?? devices.FirstOrDefault();

            if (activeOutputDevice < 1 || mainDev == null || !AudioEngine.IsDeviceAvailable(activeOutputDevice))
            {
                systemChecks.Add(new PreConcertIssue(
                    CheckSeverity.Error,
                    "Устройство вывода (зал)",
                    "Не выбрано или отключено. Выберите активную звуковую карту в «Настройках»."));
            }
            else
            {
                systemChecks.Add(new PreConcertIssue(
                    CheckSeverity.Ok,
                    "Устройство вывода (зал)",
                    mainDev.Name));
            }

            if (s.RehearsalDevice == AppSettings.NoDevice)
            {
                systemChecks.Add(new PreConcertIssue(
                    CheckSeverity.Info,
                    "Редактор и наушники",
                    "Отключено («Не используется») — звуки интерфейса и превью молчат."));
            }
            else
            {
                var editDev = devices.FirstOrDefault(d => d.Name == s.RehearsalDevice)
                              ?? devices.FirstOrDefault(d => d.IsDefault)
                              ?? devices.FirstOrDefault();
                if (editDev != null && mainDev != null && editDev.Index != mainDev.Index)
                {
                    systemChecks.Add(new PreConcertIssue(
                        CheckSeverity.Ok,
                        "Редактор и наушники",
                        $"Раздельные выходы ({editDev.Name}) — звуки интерфейса идут только в наушники."));
                }
                else
                {
                    systemChecks.Add(new PreConcertIssue(
                        CheckSeverity.Info,
                        "Редактор и наушники",
                        "Совпадает с основным выходом — в режиме плеера звуки интерфейса автоматически заглушаются."));
                }
            }

            bool pluginsOk = AudioEngine.FlacLoaded && AudioEngine.OpusLoaded;
            systemChecks.Add(new PreConcertIssue(
                pluginsOk ? CheckSeverity.Ok : CheckSeverity.Warning,
                "Кодеки BASS",
                $"BASS {AudioEngine.BassVersion}, BASS_FX {AudioEngine.FxVersion}, FLAC: {(AudioEngine.FlacLoaded ? "да" : "нет")}, Opus: {(AudioEngine.OpusLoaded ? "да" : "нет")}"));
        }

        // 2. Глубокая проверка всех блоков на всех страницах проекта.
        var inspect = customInspector ?? LoudnessAnalyzer.InspectFile;
        var allBlocks = new List<(SoundPage Page, SoundBlock Block)>();
        foreach (var page in project.Pages)
            foreach (var block in page.Blocks)
                allBlocks.Add((page, block));

        int total = allBlocks.Count;
        int done = 0;
        int decodedFiles = 0;
        int loudnessFilled = 0;
        int missingFiles = 0;

        var cache = new Dictionary<string, AudioInspectResult>(StringComparer.OrdinalIgnoreCase);

        foreach (var (page, block) in allBlocks)
        {
            if (token.IsCancellationRequested) break;

            progress?.Report((done, total, $"[{page.Name}] {block.Name}"));
            string label = $"[{page.Name}] {block.Name}";

            if (block.Volume <= 0.001)
            {
                blockIssues.Add(new PreConcertIssue(
                    CheckSeverity.Warning,
                    label,
                    "Громкость блока 0% — при клике звука не будет.",
                    page, block));
            }

            if (string.IsNullOrWhiteSpace(block.FilePath))
            {
                missingFiles++;
                blockIssues.Add(new PreConcertIssue(
                    CheckSeverity.Error,
                    label,
                    "Не указан путь к аудиофайлу.",
                    page, block, IsMissingFile: true));
                done++;
                continue;
            }

            if (!File.Exists(block.FilePath))
            {
                missingFiles++;
                blockIssues.Add(new PreConcertIssue(
                    CheckSeverity.Error,
                    label,
                    $"Файл не найден на диске: {block.FilePath}",
                    page, block, IsMissingFile: true));
                done++;
                continue;
            }

            if (block.EndMs > 0 && block.EndMs <= block.StartMs)
            {
                blockIssues.Add(new PreConcertIssue(
                    CheckSeverity.Error,
                    label,
                    $"Некорректная обрезка: конец ({block.EndMs} мс) раньше или равен началу ({block.StartMs} мс) — при клике будет тишина.",
                    page, block));
                done++;
                continue;
            }

            string key = $"{block.FilePath}|{block.StartMs}|{block.EndMs}";
            if (!cache.TryGetValue(key, out var result))
            {
                result = inspect(block.FilePath, block.StartMs, block.EndMs, token);
                if (token.IsCancellationRequested) break;
                cache[key] = result;
                decodedFiles++;
            }

            if (!result.Opened)
            {
                blockIssues.Add(new PreConcertIssue(
                    CheckSeverity.Error,
                    label,
                    $"Не открывается в BASS ({Bass.ErrorText(result.BassErrorCode)}): {Path.GetFileName(block.FilePath)}",
                    page, block));
            }
            else if (result.LengthSeconds <= 0.01)
            {
                blockIssues.Add(new PreConcertIssue(
                    CheckSeverity.Error,
                    label,
                    $"Файл пуст или нулевой длительности: {Path.GetFileName(block.FilePath)}",
                    page, block));
            }
            else if (block.StartMs > 0 && block.StartMs / 1000.0 >= result.LengthSeconds - 0.01)
            {
                blockIssues.Add(new PreConcertIssue(
                    CheckSeverity.Error,
                    label,
                    $"Начало обрезки ({block.StartMs / 1000.0:0.0} с) позже конца файла ({result.LengthSeconds:0.0} с) — при клике будет тишина.",
                    page, block));
            }
            else if (result.Loudness == null || result.Loudness.Value.Peak <= 1e-4)
            {
                blockIssues.Add(new PreConcertIssue(
                    CheckSeverity.Warning,
                    label,
                    $"В файле (или выбранном отрезке) обнаружена тишина — при клике звука не будет.",
                    page, block));
            }
            else
            {
                if (!block.LoudnessLufs.HasValue || !block.PeakLevel.HasValue)
                {
                    block.LoudnessLufs = result.Loudness.Value.Lufs;
                    block.PeakLevel = result.Loudness.Value.Peak;
                    loudnessFilled++;
                }
            }

            done++;
        }

        progress?.Report((done, total, "Готово"));

        int errors = systemChecks.Count(i => i.Severity == CheckSeverity.Error) +
                     blockIssues.Count(i => i.Severity == CheckSeverity.Error);
        int warnings = systemChecks.Count(i => i.Severity == CheckSeverity.Warning) +
                       blockIssues.Count(i => i.Severity == CheckSeverity.Warning);

        return new PreConcertReport(total, decodedFiles, loudnessFilled, missingFiles, errors, warnings, systemChecks, blockIssues);
    }
}
