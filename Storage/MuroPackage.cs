using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using MuroPlayer.Model;

namespace MuroPlayer.Storage;

/// <summary>Результат экспорта проекта в однофайловый архив .muro.</summary>
public sealed record MuroExportResult(
    string OutputPath,
    int PackedAudioCount,
    int DeduplicatedAudioCount,
    int MissingAudioCount,
    long OutputBytes);

/// <summary>Результат импорта проекта из архива .muro.</summary>
public sealed record MuroImportResult(
    Project Project,
    string ProjectFilePath,
    int PageCount,
    int BlockCount,
    int ExtractedAudioCount);

/// <summary>
/// Однофайловый переносимый формат проекта MuroPlayer (.muro):
/// стандартный ZIP-контейнер с project.padproj, manifest.json и дедуплицированной папкой media/.
/// Уже сжатые форматы (MP3/OGG/Opus/FLAC/M4A/AAC/WMA) сохраняются без повторного сжатия (быстро и без раздувания),
/// а JSON и несжатые WAV/AIFF — с оптимальным сжатием Deflate.
/// </summary>
public static class MuroPackage
{
    public const string Extension = ".muro";
    private const string ProjectEntryName = "project.padproj";
    private const string ManifestEntryName = "manifest.json";
    private const string MediaPrefix = "media/";

    private static readonly HashSet<string> AlreadyCompressedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp3", ".mp2", ".mp1", ".ogg", ".opus", ".flac", ".m4a", ".aac", ".wma",
    };

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static bool IsPackageFile(string path) =>
        !string.IsNullOrWhiteSpace(path) &&
        Path.GetExtension(path).Equals(Extension, StringComparison.OrdinalIgnoreCase);

    /// <summary>Упаковывает проект и все найденные на диске аудиофайлы в один файл .muro.</summary>
    public static MuroExportResult Export(Project project, string destPath, IProgress<string>? progress = null)
    {
        if (project == null) throw new ArgumentNullException(nameof(project));
        if (string.IsNullOrWhiteSpace(destPath)) throw new ArgumentException("Не указан путь сохранения.", nameof(destPath));

        string? destDir = Path.GetDirectoryName(destPath);
        if (!string.IsNullOrEmpty(destDir))
            Directory.CreateDirectory(destDir);

        string tempPath = destPath + ".tmp";
        if (File.Exists(tempPath)) File.Delete(tempPath);

        int totalBlocks = project.Pages.Sum(p => p.Blocks.Count);
        int processed = 0;
        int packed = 0;
        int deduplicated = 0;
        int missing = 0;

        try
        {
            var exportProject = new Project { Name = project.Name };
            var entryBySourcePath = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var entryByHash = new Dictionary<string, string>(StringComparer.Ordinal);
            var usedEntryNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Create, leaveOpen: false, Encoding.UTF8))
            {
                foreach (var srcPage in project.Pages)
                {
                    var dstPage = new SoundPage
                    {
                        Id = srcPage.Id,
                        Name = srcPage.Name,
                        ViewX = srcPage.ViewX,
                        ViewY = srcPage.ViewY,
                        Zoom = srcPage.Zoom,
                    };
                    foreach (var srcZone in srcPage.Zones)
                    {
                        dstPage.Zones.Add(new MapZone
                        {
                            Id = srcZone.Id,
                            Title = srcZone.Title,
                            X = srcZone.X,
                            Y = srcZone.Y,
                            Width = srcZone.Width,
                            Height = srcZone.Height,
                            Color = srcZone.Color,
                        });
                    }

                    foreach (var srcBlock in srcPage.Blocks)
                    {
                        var dstBlock = new SoundBlock
                        {
                            Id = srcBlock.Id,
                            Name = srcBlock.Name,
                            FilePath = srcBlock.FilePath,
                            X = srcBlock.X,
                            Y = srcBlock.Y,
                            Width = srcBlock.Width,
                            Height = srcBlock.Height,
                            Color = srcBlock.Color,
                            Volume = srcBlock.Volume,
                            StartMs = srcBlock.StartMs,
                            EndMs = srcBlock.EndMs,
                            FadeInMs = srcBlock.FadeInMs,
                            FadeOutMs = srcBlock.FadeOutMs,
                            LoudnessLufs = srcBlock.LoudnessLufs,
                            PeakLevel = srcBlock.PeakLevel,
                        };

                        if (string.IsNullOrWhiteSpace(srcBlock.FilePath) || !File.Exists(srcBlock.FilePath))
                        {
                            missing++;
                        }
                        else
                        {
                            string fullSrc = Path.GetFullPath(srcBlock.FilePath);
                            if (entryBySourcePath.TryGetValue(fullSrc, out string? cachedEntry))
                            {
                                dstBlock.FilePath = cachedEntry;
                                deduplicated++;
                            }
                            else
                            {
                                string hash = ComputeFileSha256(fullSrc);
                                if (entryByHash.TryGetValue(hash, out string? dupEntry))
                                {
                                    entryBySourcePath[fullSrc] = dupEntry;
                                    dstBlock.FilePath = dupEntry;
                                    deduplicated++;
                                }
                                else
                                {
                                    string safeFile = PickUniqueMediaName(Path.GetFileName(fullSrc), usedEntryNames);
                                    string entryName = MediaPrefix + safeFile;
                                    var level = AlreadyCompressedExtensions.Contains(Path.GetExtension(safeFile))
                                        ? CompressionLevel.NoCompression
                                        : CompressionLevel.Optimal;

                                    var entry = zip.CreateEntry(entryName, level);
                                    using (var srcStream = new FileStream(fullSrc, FileMode.Open, FileAccess.Read, FileShare.Read, 65536))
                                    using (var dstStream = entry.Open())
                                        srcStream.CopyTo(dstStream, 65536);

                                    entryBySourcePath[fullSrc] = entryName;
                                    entryByHash[hash] = entryName;
                                    dstBlock.FilePath = entryName;
                                    packed++;
                                }
                            }
                        }

                        dstPage.Blocks.Add(dstBlock);
                        processed++;
                        if (processed == totalBlocks || processed % 5 == 0)
                            progress?.Report($"Экспорт .muro: {processed}/{totalBlocks}…");
                    }

                    exportProject.Pages.Add(dstPage);
                }

                // Записываем project.padproj (сжатый JSON с относительными путями media/...).
                var projEntry = zip.CreateEntry(ProjectEntryName, CompressionLevel.Optimal);
                using (var writer = new StreamWriter(projEntry.Open(), new UTF8Encoding(false)))
                    writer.Write(JsonSerializer.Serialize(exportProject, JsonOptions));

                // Метаданные пакета.
                var manifest = new
                {
                    format = "muro-package",
                    version = 1,
                    appVersion = AboutWindow.GetAppVersion(),
                    projectName = exportProject.Name,
                    pages = exportProject.Pages.Count,
                    blocks = totalBlocks,
                    mediaFiles = packed,
                };
                var manifestEntry = zip.CreateEntry(ManifestEntryName, CompressionLevel.Optimal);
                using (var writer = new StreamWriter(manifestEntry.Open(), new UTF8Encoding(false)))
                    writer.Write(JsonSerializer.Serialize(manifest, JsonOptions));
            }

            File.Move(tempPath, destPath, overwrite: true);
            long size = new FileInfo(destPath).Length;
            return new MuroExportResult(destPath, packed, deduplicated, missing, size);
        }
        catch
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
            throw;
        }
    }

    /// <summary>Распаковывает переносимый архив .muro в папку проектов и сохраняет новый .padproj.</summary>
    public static MuroImportResult Import(string sourcePath, string? targetRootDirectory = null, IProgress<string>? progress = null)
    {
        if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
            throw new FileNotFoundException("Файл проекта .muro не найден.", sourcePath);

        string rootDir = string.IsNullOrWhiteSpace(targetRootDirectory)
            ? ProjectStore.RootDirectory
            : targetRootDirectory;
        Directory.CreateDirectory(rootDir);

        progress?.Report("Чтение архива .muro…");

        using var zip = ZipFile.Open(sourcePath, ZipArchiveMode.Read, Encoding.UTF8);
        var projEntry = zip.GetEntry(ProjectEntryName)
            ?? throw new InvalidDataException("Архив не содержит файла проекта project.padproj (повреждён или не формат .muro).");

        Project project;
        using (var reader = new StreamReader(projEntry.Open(), Encoding.UTF8))
        {
            string json = reader.ReadToEnd();
            project = JsonSerializer.Deserialize<Project>(json, JsonOptions)
                ?? throw new InvalidDataException("Не удалось прочитать структуру проекта из архива .muro.");
        }

        string fallbackName = Path.GetFileNameWithoutExtension(sourcePath);
        string baseName = string.IsNullOrWhiteSpace(project.Name) ? fallbackName : project.Name.Trim();
        string uniqueName = PickUniqueProjectName(rootDir, baseName);
        string safeProject = ProjectStore.SanitizeFileName(uniqueName);
        string projectPath = Path.Combine(rootDir, safeProject + ProjectStore.Extension);
        string mediaDir = Path.Combine(rootDir, safeProject + "_media");

        project.Name = uniqueName;
        project.FilePath = projectPath;

        var mediaEntries = zip.Entries
            .Where(e => e.FullName.StartsWith(MediaPrefix, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(e.Name))
            .ToList();

        var extractedMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (mediaEntries.Count > 0)
        {
            Directory.CreateDirectory(mediaDir);
            for (int i = 0; i < mediaEntries.Count; i++)
            {
                var entry = mediaEntries[i];
                // Защита от path traversal: берём только безопасное имя файла.
                string fileName = PickUniqueMediaName(Path.GetFileName(entry.FullName.Replace('\\', '/')), usedNames);
                string destFile = Path.Combine(mediaDir, fileName);
                using (var src = entry.Open())
                using (var dst = new FileStream(destFile, FileMode.Create, FileAccess.Write, FileShare.None, 65536))
                    src.CopyTo(dst, 65536);

                extractedMap[entry.FullName.Replace('\\', '/')] = destFile;
                if (i + 1 == mediaEntries.Count || (i + 1) % 5 == 0)
                    progress?.Report($"Распаковка .muro: {i + 1}/{mediaEntries.Count}…");
            }
        }

        int totalBlocks = 0;
        foreach (var page in project.Pages)
        {
            foreach (var block in page.Blocks)
            {
                totalBlocks++;
                if (string.IsNullOrWhiteSpace(block.FilePath)) continue;
                string key = block.FilePath.Replace('\\', '/');
                if (extractedMap.TryGetValue(key, out string? localPath))
                    block.FilePath = localPath;
            }
        }

        if (project.Pages.Count == 0)
            project.Pages.Add(new SoundPage { Name = "Страница 1" });

        ProjectStore.Save(project);
        return new MuroImportResult(project, projectPath, project.Pages.Count, totalBlocks, extractedMap.Count);
    }

    private static string ComputeFileSha256(string path)
    {
        using var sha = SHA256.Create();
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536);
        return Convert.ToHexString(sha.ComputeHash(fs));
    }

    private static string PickUniqueMediaName(string rawName, HashSet<string> usedNames)
    {
        string ext = Path.GetExtension(rawName);
        string stem = Path.GetFileNameWithoutExtension(rawName);
        string safeStem = ProjectStore.SanitizeFileName(string.IsNullOrWhiteSpace(stem) ? "sound" : stem);
        string safeExt = string.IsNullOrWhiteSpace(ext) ? ".mp3" : ext;
        if (safeExt.Length > 10) safeExt = ".mp3";

        string candidate = safeStem + safeExt;
        int n = 2;
        while (!usedNames.Add(candidate))
        {
            candidate = $"{safeStem}_{n}{safeExt}";
            n++;
        }
        return candidate;
    }

    private static string PickUniqueProjectName(string rootDir, string baseName)
    {
        string clean = string.IsNullOrWhiteSpace(baseName) ? "Импорт" : baseName;
        string candidate = clean;
        int n = 2;
        while (File.Exists(Path.Combine(rootDir, ProjectStore.SanitizeFileName(candidate) + ProjectStore.Extension)))
        {
            candidate = $"{clean} ({n})";
            n++;
        }
        return candidate;
    }
}
