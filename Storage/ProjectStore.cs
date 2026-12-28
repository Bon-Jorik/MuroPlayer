using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using MuroPlayer.Model;

namespace MuroPlayer.Storage;

public sealed record ProjectInfo(string FilePath, string Name)
{
    public override string ToString() => Name;
}

public sealed record MissingSoundInfo(string PageName, string BlockName, string FilePath);

public sealed class ProjectLoadException : Exception
{
    public ProjectLoadException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>
/// Хранение проектов в папке PROJECT: один проект = один JSON-файл.
/// Запись безопасная: во временный файл с Flush(true), проверка, затем атомарная замена с резервной копией .bak.
/// Поддерживает относительные пути к аудиофайлам внутри папки проекта для переноса между ПК.
/// </summary>
public static class ProjectStore
{
    public const string Extension = ".padproj";

    public static string RootDirectory { get; set; } = Path.Combine(AppContext.BaseDirectory, "PROJECT");

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    // Набор запрещённых символов Windows фиксирован, чтобы проекты были переносимы между системами.
    private static readonly char[] InvalidNameChars = "\\/:*?\"<>|".ToCharArray();

    private static readonly HashSet<string> ReservedWindowsNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    public static void EnsureDirectory() => Directory.CreateDirectory(RootDirectory);

    public static IReadOnlyList<ProjectInfo> List()
    {
        if (!Directory.Exists(RootDirectory))
            return Array.Empty<ProjectInfo>();

        return Directory.EnumerateFiles(RootDirectory, "*" + Extension)
            .Select(f => new ProjectInfo(f, Path.GetFileNameWithoutExtension(f)))
            .OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    // ---------- имена и пути ----------

    public static string SanitizeFileName(string name)
    {
        var sb = new StringBuilder();
        foreach (char c in name.Trim())
            sb.Append(Array.IndexOf(InvalidNameChars, c) >= 0 || c < ' ' ? '_' : c);

        string result = sb.ToString().Trim().TrimEnd('.');
        if (result.Length > 100) result = result.Substring(0, 100).TrimEnd();
        if (result.Length == 0) return "project";
        if (ReservedWindowsNames.Contains(result)) result = "_" + result;
        return result;
    }

    public static string PathFor(string projectName) =>
        Path.Combine(RootDirectory, SanitizeFileName(projectName) + Extension);

    /// <summary>Название, которого ещё нет среди проектов: "Имя", "Имя (2)", "Имя (3)"...</summary>
    public static string UniqueName(string baseName)
    {
        string name = string.IsNullOrWhiteSpace(baseName) ? "Проект" : baseName.Trim();
        if (!File.Exists(PathFor(name))) return name;
        for (int i = 2; ; i++)
        {
            string candidate = $"{name} ({i})";
            if (!File.Exists(PathFor(candidate))) return candidate;
        }
    }

    private static string ResolveBlockPath(string projectDir, string storedPath)
    {
        if (string.IsNullOrWhiteSpace(storedPath) || Path.IsPathRooted(storedPath))
            return storedPath;
        try
        {
            return Path.GetFullPath(Path.Combine(projectDir, storedPath));
        }
        catch
        {
            return storedPath;
        }
    }

    private static string ToStoredPath(string projectDir, string fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath) || !Path.IsPathRooted(fullPath))
            return fullPath;
        try
        {
            string normalizedDir = Path.GetFullPath(projectDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                                   + Path.DirectorySeparatorChar;
            string normalizedFile = Path.GetFullPath(fullPath);
            if (normalizedFile.StartsWith(normalizedDir, StringComparison.OrdinalIgnoreCase))
                return Path.GetRelativePath(projectDir, normalizedFile);
        }
        catch
        {
            // оставляем исходный путь
        }
        return fullPath;
    }

    // ---------- чтение ----------

    private static Project Read(string path, string? baseDirOverride = null)
    {
        string text = File.ReadAllText(path, Encoding.UTF8);
        Project project = JsonSerializer.Deserialize<Project>(text, Options)
                          ?? throw new InvalidDataException("Файл проекта пуст.");

        if (project.FormatVersion > Project.CurrentFormat)
            throw new InvalidDataException("Проект создан более новой версией программы.");

        string projectDir = baseDirOverride ?? Path.GetDirectoryName(path) ?? RootDirectory;
        project.Pages ??= new List<SoundPage>();
        foreach (var page in project.Pages)
        {
            page.Blocks ??= new List<SoundBlock>();
            page.Zones ??= new List<MapZone>();
            if (string.IsNullOrWhiteSpace(page.Name)) page.Name = "Страница";
            foreach (var block in page.Blocks)
            {
                block.FilePath = ResolveBlockPath(projectDir, block.FilePath ?? "");
                block.Volume = Math.Clamp(block.Volume, 0.0, 2.0);
            }
        }
        if (string.IsNullOrWhiteSpace(project.Name))
            project.Name = Path.GetFileNameWithoutExtension(path);

        project.FilePath = path;
        project.IsDirty = false;
        return project;
    }

    /// <summary>Загружает проект. Если основной файл повреждён, пробует резервную копию (.bak).</summary>
    public static Project Load(string path, out bool fromBackup)
    {
        fromBackup = false;
        try
        {
            return Read(path);
        }
        catch (Exception ex) when (ex is JsonException or IOException or InvalidDataException or UnauthorizedAccessException)
        {
            string backup = path + ".bak";
            if (File.Exists(backup))
            {
                try
                {
                    Project fromBak = Read(backup, Path.GetDirectoryName(path));
                    fromBak.FilePath = path;
                    fromBak.IsDirty = true; // чтобы восстановленное можно было сразу сохранить
                    fromBackup = true;
                    return fromBak;
                }
                catch (Exception)
                {
                    // резервная копия тоже не читается: сообщаем про основной файл
                }
            }
            throw new ProjectLoadException($"Не удалось открыть проект: {ex.Message}", ex);
        }
    }

    // ---------- запись ----------

    private static Project BuildSerializableCopy(Project project, string projectDir)
    {
        var copy = new Project
        {
            FormatVersion = project.FormatVersion,
            Name = project.Name,
            Pages = new List<SoundPage>(project.Pages.Count),
        };
        foreach (var page in project.Pages)
        {
            var pageCopy = new SoundPage
            {
                Id = page.Id,
                Name = page.Name,
                ViewX = page.ViewX,
                ViewY = page.ViewY,
                Zoom = page.Zoom,
                Blocks = new List<SoundBlock>(page.Blocks.Count),
                Zones = new List<MapZone>(page.Zones.Count),
            };
            foreach (var b in page.Blocks)
            {
                pageCopy.Blocks.Add(new SoundBlock
                {
                    Id = b.Id,
                    Name = b.Name,
                    FilePath = ToStoredPath(projectDir, b.FilePath),
                    X = b.X,
                    Y = b.Y,
                    Width = b.Width,
                    Height = b.Height,
                    Color = b.Color,
                    Volume = b.Volume,
                    StartMs = b.StartMs,
                    EndMs = b.EndMs,
                    FadeInMs = b.FadeInMs,
                    FadeOutMs = b.FadeOutMs,
                    LoudnessLufs = b.LoudnessLufs,
                    PeakLevel = b.PeakLevel,
                });
            }
            foreach (var z in page.Zones)
            {
                pageCopy.Zones.Add(new MapZone
                {
                    Id = z.Id,
                    Title = z.Title,
                    X = z.X,
                    Y = z.Y,
                    Width = z.Width,
                    Height = z.Height,
                    Color = z.Color,
                });
            }
            copy.Pages.Add(pageCopy);
        }
        return copy;
    }

    public static void Save(Project project)
    {
        if (string.IsNullOrEmpty(project.FilePath))
            project.FilePath = PathFor(project.Name);

        string path = project.FilePath;
        string dir = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(dir);

        var serializable = BuildSerializableCopy(project, dir);
        string json = JsonSerializer.Serialize(serializable, Options);
        string tmp = path + ".tmp";

        byte[] bytes = new UTF8Encoding(false).GetBytes(json);
        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
        {
            fs.Write(bytes, 0, bytes.Length);
            fs.Flush(true);
        }

        // Проверяем, что записанное читается, до замены рабочего файла.
        try
        {
            var check = JsonSerializer.Deserialize<Project>(File.ReadAllText(tmp, Encoding.UTF8), Options);
            if (check == null || check.Pages.Count != project.Pages.Count)
                throw new InvalidDataException("проверка записанного файла не прошла");
        }
        catch
        {
            try { File.Delete(tmp); } catch { }
            throw;
        }

        if (File.Exists(path))
            File.Replace(tmp, path, path + ".bak");
        else
            File.Move(tmp, path);

        project.IsDirty = false;
    }

    // ---------- операции над проектами ----------

    public static Project CreateNew(string name)
    {
        name = name.Trim();
        if (name.Length == 0) throw new ArgumentException("Название не может быть пустым.");
        string path = PathFor(name);
        if (File.Exists(path)) throw new IOException($"Проект «{name}» уже существует.");

        var project = new Project { Name = name, FilePath = path };
        project.Pages.Add(new SoundPage { Name = "Страница 1" });
        Save(project);
        return project;
    }

    public static void Rename(Project project, string newName)
    {
        newName = newName.Trim();
        if (newName.Length == 0) throw new ArgumentException("Название не может быть пустым.");

        string oldName = project.Name;
        string oldPath = project.FilePath;
        string newPath = PathFor(newName);
        bool sameIgnoringCase = string.Equals(oldPath, newPath, StringComparison.OrdinalIgnoreCase);

        if (!sameIgnoringCase && File.Exists(newPath))
            throw new IOException($"Проект «{newName}» уже существует.");

        bool moved = false;
        if (!string.IsNullOrEmpty(oldPath) && File.Exists(oldPath) && oldPath != newPath)
        {
            if (sameIgnoringCase)
            {
                // На Windows переименование только регистра выполняем через промежуточное имя.
                string tempPath = oldPath + ".rename.tmp";
                File.Move(oldPath, tempPath);
                File.Move(tempPath, newPath);
                if (File.Exists(oldPath + ".bak"))
                {
                    string tempBak = oldPath + ".bak.rename.tmp";
                    File.Move(oldPath + ".bak", tempBak);
                    File.Move(tempBak, newPath + ".bak");
                }
            }
            else
            {
                File.Move(oldPath, newPath);
                if (File.Exists(oldPath + ".bak"))
                    File.Move(oldPath + ".bak", newPath + ".bak", overwrite: true);
            }
            moved = true;
        }

        project.Name = newName;
        project.FilePath = newPath;
        try
        {
            Save(project);
        }
        catch
        {
            project.Name = oldName;
            project.FilePath = oldPath;
            if (moved && File.Exists(newPath) && !File.Exists(oldPath))
            {
                try { File.Move(newPath, oldPath); } catch { }
            }
            throw;
        }
    }

    /// <summary>Сохраняет копию проекта под новым названием. Открытый проект не меняется.</summary>
    public static Project Copy(Project project, string newName)
    {
        newName = newName.Trim();
        if (newName.Length == 0) throw new ArgumentException("Название не может быть пустым.");
        string path = PathFor(newName);
        if (File.Exists(path)) throw new IOException($"Проект «{newName}» уже существует.");

        string json = JsonSerializer.Serialize(project, Options);
        var copy = JsonSerializer.Deserialize<Project>(json, Options)!;
        copy.Name = newName;
        copy.FilePath = path;
        Save(copy);
        return copy;
    }

    /// <summary>Удаление в папку _trash (не навсегда), чтобы случайное удаление можно было отменить.</summary>
    public static void Delete(string path)
    {
        string trash = Path.Combine(RootDirectory, "_trash");
        Directory.CreateDirectory(trash);
        string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        string baseName = Path.GetFileNameWithoutExtension(path);

        string dest = Path.Combine(trash, $"{baseName}.{stamp}{Extension}");
        for (int i = 2; File.Exists(dest) || File.Exists(dest + ".bak"); i++)
            dest = Path.Combine(trash, $"{baseName}.{stamp}.{i}{Extension}");

        if (File.Exists(path))
            File.Move(path, dest);
        if (File.Exists(path + ".bak"))
            File.Move(path + ".bak", dest + ".bak");
    }

    // ---------- переносимость проекта ----------

    /// <summary>Проверяет все звуки проекта на всех страницах и возвращает список отсутствующих файлов.</summary>
    public static (int TotalBlocks, List<MissingSoundInfo> Missing) AuditFiles(Project project)
    {
        int total = 0;
        var missing = new List<MissingSoundInfo>();
        foreach (var page in project.Pages)
        {
            foreach (var block in page.Blocks)
            {
                total++;
                if (string.IsNullOrWhiteSpace(block.FilePath) || !File.Exists(block.FilePath))
                    missing.Add(new MissingSoundInfo(page.Name, block.Name, block.FilePath ?? ""));
            }
        }
        return (total, missing);
    }

    /// <summary>Ищет отсутствующие аудиофайлы проекта в указанной папке (включая подпапки) по имени файла.</summary>
    public static int RelinkMissingFiles(Project project, string searchRoot)
    {
        if (!Directory.Exists(searchRoot)) return 0;

        var index = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (string file in Directory.EnumerateFiles(searchRoot, "*", SearchOption.AllDirectories))
            {
                string fileName = Path.GetFileName(file);
                index.TryAdd(fileName, file);
            }
        }
        catch
        {
            // Пропускаем недоступные подпапки.
        }

        int relinked = 0;
        foreach (var page in project.Pages)
        {
            foreach (var block in page.Blocks)
            {
                if (string.IsNullOrWhiteSpace(block.FilePath) || File.Exists(block.FilePath)) continue;
                string name = Path.GetFileName(block.FilePath);
                if (!string.IsNullOrEmpty(name) && index.TryGetValue(name, out string? found))
                {
                    block.FilePath = found;
                    relinked++;
                }
            }
        }
        return relinked;
    }

    /// <summary>Копирует внешние звуки проекта в подпапку &lt;Проект&gt;_media рядом с .padproj для переноса на другой ПК.</summary>
    public static (int Copied, int Missing) CollectMedia(Project project)
    {
        if (string.IsNullOrEmpty(project.FilePath))
            project.FilePath = PathFor(project.Name);

        string projectDir = Path.GetDirectoryName(project.FilePath)!;
        string mediaDir = Path.Combine(projectDir, SanitizeFileName(project.Name) + "_media");
        Directory.CreateDirectory(mediaDir);

        string normalizedMediaDir = Path.GetFullPath(mediaDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var mappedSources = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        int copied = 0, missing = 0;

        foreach (var page in project.Pages)
        {
            foreach (var block in page.Blocks)
            {
                if (string.IsNullOrWhiteSpace(block.FilePath)) continue;
                if (!File.Exists(block.FilePath))
                {
                    missing++;
                    continue;
                }

                string srcFull = Path.GetFullPath(block.FilePath);
                if (srcFull.StartsWith(normalizedMediaDir, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (mappedSources.TryGetValue(srcFull, out string? existingTarget))
                {
                    block.FilePath = existingTarget;
                    continue;
                }

                string fileName = Path.GetFileName(srcFull);
                string stem = Path.GetFileNameWithoutExtension(fileName);
                string ext = Path.GetExtension(fileName);
                string dest = Path.Combine(mediaDir, fileName);
                for (int i = 2; File.Exists(dest); i++)
                    dest = Path.Combine(mediaDir, $"{stem} ({i}){ext}");

                File.Copy(srcFull, dest);
                mappedSources[srcFull] = dest;
                block.FilePath = dest;
                copied++;
            }
        }

        return (copied, missing);
    }
}
