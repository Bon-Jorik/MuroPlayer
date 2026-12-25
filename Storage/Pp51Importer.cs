using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using MuroPlayer.Controls;
using MuroPlayer.Model;

namespace MuroPlayer.Storage;

/// <summary>Результат импорта проекта из a51PrankPlayer (.mpj51 / .pj51).</summary>
public sealed record Pp51ImportResult(
    Project Project,
    string ProjectFilePath,
    int PageCount,
    int BlockCount,
    int ExtractedAudioCount,
    int DeduplicatedAudioCount,
    bool IsPortableArchive);

/// <summary>
/// Импорт проектов a51PrankPlayer (pp51):
/// — .mpj51 (переносимый архив MFX3 kind=9 с встроенным проектом и сырыми аудиофайлами);
/// — .pj51 (обычный проект MFX3 kind=5 со ссылками на аудиофайлы на диске).
/// </summary>
public static class Pp51Importer
{
    private const uint ChunkMagic = 0x1001464D; // "MF\x01\x10" в little-endian
    private const uint ChunkArchiveHeader = 0x6CBDF8D0;
    private const uint ChunkAudio = 0xB4E1E486;
    private const uint ChunkProjectMeta = 0xAAE5F7B2;
    private const uint ChunkPage = 0xAA2EBB21;

    private const ushort KindProject = 5;
    private const ushort KindPortable = 9;

    public static bool IsSupportedFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        string ext = Path.GetExtension(path);
        return ext.Equals(".mpj51", StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(".pj51", StringComparison.OrdinalIgnoreCase);
    }

    private sealed record RawBlock(
        int Left, int Top, int Right, int Bottom,
        uint ColorRef, string Name, string OriginalPath,
        int StartMs, int EndMs, int FadeInMs);

    private sealed record RawPage(string Name, List<RawBlock> Blocks);

    private sealed record RawProject(string Name, List<RawPage> Pages);

    private sealed record AudioEntry(int PageIndex, int BlockIndex, long Offset, int Length);

    /// <summary>
    /// Импортирует .mpj51 или .pj51 в целевую папку проектов (обычно ProjectStore.RootDirectory),
    /// сохраняет новый .padproj и для .mpj51 распаковывает аудиофайлы в &lt;Проект&gt;_media с дедупликацией.
    /// </summary>
    public static Pp51ImportResult Import(
        string sourcePath,
        string? targetRootDirectory = null,
        IProgress<string>? progress = null)
    {
        if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
            throw new FileNotFoundException("Файл проекта pp51 не найден.", sourcePath);

        string rootDir = string.IsNullOrWhiteSpace(targetRootDirectory)
            ? ProjectStore.RootDirectory
            : targetRootDirectory;
        Directory.CreateDirectory(rootDir);

        using var fs = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536);
        if (fs.Length < 64)
            throw new InvalidDataException("Файл слишком мал для формата pp51 (MFX3).");

        var (kind, _) = ReadMfx3Header(fs, 0);
        RawProject raw;
        List<AudioEntry> audioEntries = new();
        bool isPortable;

        if (kind == KindPortable)
        {
            isPortable = true;
            progress?.Report("Чтение структуры .mpj51…");
            raw = ParsePortableArchive(fs, fs.Length, audioEntries);
        }
        else if (kind == KindProject)
        {
            isPortable = false;
            progress?.Report("Чтение проекта .pj51…");
            raw = ParseProjectContainer(fs, 0, fs.Length);
        }
        else
        {
            throw new InvalidDataException($"Неизвестный тип контейнера MFX3: {kind}. Ожидался .mpj51 (9) или .pj51 (5).");
        }

        string fallbackName = Path.GetFileNameWithoutExtension(sourcePath);
        string baseName = string.IsNullOrWhiteSpace(raw.Name) ? fallbackName : raw.Name.Trim();
        string uniqueName = PickUniqueProjectName(rootDir, baseName);
        string projectPath = Path.Combine(rootDir, ProjectStore.SanitizeFileName(uniqueName) + ProjectStore.Extension);

        var project = new Project
        {
            Name = uniqueName,
            FilePath = projectPath,
        };

        // Строим карту аудиочанков по (pageIndex, blockIndex) для .mpj51.
        var audioBySlot = new Dictionary<(int Page, int Block), AudioEntry>(audioEntries.Count);
        foreach (var entry in audioEntries)
            audioBySlot[(entry.PageIndex, entry.BlockIndex)] = entry;

        string mediaDir = Path.Combine(rootDir, ProjectStore.SanitizeFileName(uniqueName) + "_media");
        string sourceDir = Path.GetDirectoryName(sourcePath) ?? "";

        int extracted = 0;
        int deduplicated = 0;
        int totalBlocks = raw.Pages.Sum(p => p.Blocks.Count);
        int doneBlocks = 0;

        // Дедупликация одинаковых файлов внутри .mpj51 по (размер + быстрый отпечаток содержимого).
        var extractedByFingerprint = new Dictionary<string, string>(StringComparer.Ordinal);
        var usedFileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (isPortable && audioBySlot.Count > 0)
            Directory.CreateDirectory(mediaDir);

        for (int pIdx = 0; pIdx < raw.Pages.Count; pIdx++)
        {
            var rawPage = raw.Pages[pIdx];
            var page = new SoundPage
            {
                Name = string.IsNullOrWhiteSpace(rawPage.Name) ? $"Страница {pIdx + 1}" : rawPage.Name.Trim(),
            };

            // Переводим пиксельные прямоугольники pp51 в клетки сетки MuroPlayer (14 px),
            // сохраняем реальные пропорции блоков и устраняем наложения, возникающие при округлении.
            var rects = new (int X, int Y, int W, int H)[rawPage.Blocks.Count];
            int minX = 0, minY = 0;
            for (int bIdx = 0; bIdx < rawPage.Blocks.Count; bIdx++)
            {
                var rb = rawPage.Blocks[bIdx];
                int gx1 = (int)Math.Round(rb.Left / MapControl.Cell, MidpointRounding.AwayFromZero);
                int gy1 = (int)Math.Round(rb.Top / MapControl.Cell, MidpointRounding.AwayFromZero);
                int w = Math.Max(2, (int)Math.Round((rb.Right - rb.Left) / MapControl.Cell, MidpointRounding.AwayFromZero));
                int h = Math.Max(1, (int)Math.Round((rb.Bottom - rb.Top) / MapControl.Cell, MidpointRounding.AwayFromZero));
                rects[bIdx] = (gx1, gy1, w, h);
                if (gx1 < minX) minX = gx1;
                if (gy1 < minY) minY = gy1;
            }
            int shiftX = minX < 0 ? -minX : 0;
            int shiftY = minY < 0 ? -minY : 0;
            if (shiftX > 0 || shiftY > 0)
            {
                for (int bIdx = 0; bIdx < rects.Length; bIdx++)
                    rects[bIdx] = (rects[bIdx].X + shiftX, rects[bIdx].Y + shiftY, rects[bIdx].W, rects[bIdx].H);
            }
            ResolveGridOverlaps(rects, rawPage.Blocks);

            for (int bIdx = 0; bIdx < rawPage.Blocks.Count; bIdx++)
            {
                var rb = rawPage.Blocks[bIdx];
                var r = rects[bIdx];
                string resolvedPath;

                if (isPortable && audioBySlot.TryGetValue((pIdx, bIdx), out var audio) && audio.Length > 0)
                {
                    string fp = ComputeChunkFingerprint(fs, audio.Offset, audio.Length);
                    if (extractedByFingerprint.TryGetValue(fp, out string? existingPath))
                    {
                        resolvedPath = existingPath;
                        deduplicated++;
                    }
                    else
                    {
                        string fileName = BuildMediaFileName(fs, audio.Offset, audio.Length, rb.OriginalPath, rb.Name, pIdx, bIdx, usedFileNames);
                        string destPath = Path.Combine(mediaDir, fileName);
                        ExtractRange(fs, audio.Offset, audio.Length, destPath);
                        extractedByFingerprint[fp] = destPath;
                        resolvedPath = destPath;
                        extracted++;
                    }
                }
                else
                {
                    resolvedPath = ResolveStandalonePath(rb.OriginalPath, sourceDir);
                }

                string blockName = string.IsNullOrWhiteSpace(rb.Name)
                    ? Path.GetFileNameWithoutExtension(resolvedPath)
                    : rb.Name.Trim();

                page.Blocks.Add(new SoundBlock
                {
                    Name = blockName,
                    FilePath = resolvedPath,
                    X = r.X,
                    Y = r.Y,
                    Width = r.W,
                    Height = r.H,
                    Color = ColorRefToHex(rb.ColorRef),
                    StartMs = Math.Max(0, rb.StartMs),
                    EndMs = Math.Max(0, rb.EndMs),
                    FadeInMs = rb.FadeInMs > 0 ? rb.FadeInMs : null,
                });

                doneBlocks++;
                if (isPortable && (doneBlocks == totalBlocks || doneBlocks % 5 == 0))
                    progress?.Report($"Импорт pp51: {doneBlocks}/{totalBlocks}…");
            }

            project.Pages.Add(page);
        }

        if (project.Pages.Count == 0)
            project.Pages.Add(new SoundPage { Name = "Страница 1" });

        // Сохраняем проект через ProjectStore — пути внутри mediaDir автоматически запишутся как относительные.
        ProjectStore.Save(project);

        return new Pp51ImportResult(
            project, projectPath, project.Pages.Count, totalBlocks,
            extracted, deduplicated, isPortable);
    }

    /// <summary>Преобразует Windows COLORREF (0x00BBGGRR) в "#RRGGBB". 0 = цвет по умолчанию ("").</summary>
    public static string ColorRefToHex(uint colorRef)
    {
        if (colorRef == 0) return "";
        byte r = (byte)(colorRef & 0xFF);
        byte g = (byte)((colorRef >> 8) & 0xFF);
        byte b = (byte)((colorRef >> 16) & 0xFF);
        return $"#{r:X2}{g:X2}{b:X2}";
    }

    private static void ResolveGridOverlaps((int X, int Y, int W, int H)[] rects, List<RawBlock> rawBlocks)
    {
        int n = rects.Length;
        if (n <= 1) return;

        int[] order = new int[n];
        for (int i = 0; i < n; i++) order[i] = i;
        Array.Sort(order, (a, b) =>
        {
            int cmp = rawBlocks[a].Top.CompareTo(rawBlocks[b].Top);
            return cmp != 0 ? cmp : rawBlocks[a].Left.CompareTo(rawBlocks[b].Left);
        });

        for (int pass = 0; pass < 16; pass++)
        {
            bool moved = false;
            for (int oi = 0; oi < n; oi++)
            {
                int i = order[oi];
                var a = rects[i];
                for (int oj = oi + 1; oj < n; oj++)
                {
                    int j = order[oj];
                    var b = rects[j];

                    int ox = Math.Min(a.X + a.W, b.X + b.W) - Math.Max(a.X, b.X);
                    int oy = Math.Min(a.Y + a.H, b.Y + b.H) - Math.Max(a.Y, b.Y);
                    if (ox <= 0 || oy <= 0) continue;

                    if (oy <= ox)
                        rects[j] = (b.X, a.Y + a.H, b.W, b.H);
                    else
                        rects[j] = (a.X + a.W, b.Y, b.W, b.H);
                    moved = true;
                }
            }
            if (!moved) break;
        }
    }

    // ---------- разбор MFX3 ----------

    private static long Align16(long rel) => (rel + 15L) & ~15L;

    private static (ushort Kind, uint Count) ReadMfx3Header(Stream stream, long baseOffset)
    {
        Span<byte> hdr = stackalloc byte[12];
        stream.Position = baseOffset;
        ReadExact(stream, hdr);
        if (hdr[0] != (byte)'M' || hdr[1] != (byte)'F' || hdr[2] != (byte)'X' || hdr[3] != (byte)'3')
            throw new InvalidDataException("Неверная сигнатура файла: ожидался заголовок MFX3.");
        ushort kind = BinaryPrimitives.ReadUInt16LittleEndian(hdr[6..8]);
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(hdr[8..12]);
        return (kind, count);
    }

    private static RawProject ParsePortableArchive(Stream stream, long length, List<AudioEntry> audioEntries)
    {
        RawProject? project = null;
        long rel = 64;
        Span<byte> ch = stackalloc byte[20];
        Span<byte> th = stackalloc byte[6];

        while (rel + 20 <= length)
        {
            stream.Position = rel;
            ReadExact(stream, ch);
            if (BinaryPrimitives.ReadUInt32LittleEndian(ch[0..4]) != ChunkMagic)
                break;

            uint sz = BinaryPrimitives.ReadUInt32LittleEndian(ch[8..12]);
            uint chunkType = BinaryPrimitives.ReadUInt32LittleEndian(ch[16..20]);
            if (sz < 4) break;

            long dataStart = rel + 20;
            long dataEnd = rel + 16L + sz;
            if (dataEnd > length) dataEnd = length;

            if (chunkType == ChunkArchiveHeader)
            {
                stream.Position = dataStart;
                while (stream.Position + 6 <= dataEnd)
                {
                    ReadExact(stream, th);
                    ushort tag = BinaryPrimitives.ReadUInt16LittleEndian(th[0..2]);
                    uint flen = BinaryPrimitives.ReadUInt32LittleEndian(th[2..6]);
                    long vpos = stream.Position;
                    if (vpos + flen > dataEnd) break;

                    if (tag == 0x0032 && flen >= 64)
                        project = ParseProjectContainer(stream, vpos, flen);

                    stream.Position = vpos + flen;
                }
            }
            else if (chunkType == ChunkAudio)
            {
                int blockIdx = -1;
                int pageIdx = -1;
                long audioOffset = -1;
                int audioLen = 0;

                stream.Position = dataStart;
                while (stream.Position + 6 <= dataEnd)
                {
                    ReadExact(stream, th);
                    ushort tag = BinaryPrimitives.ReadUInt16LittleEndian(th[0..2]);
                    uint flen = BinaryPrimitives.ReadUInt32LittleEndian(th[2..6]);
                    long vpos = stream.Position;
                    if (vpos + flen > dataEnd) break;

                    if (tag == 0x0001 && flen == 4)
                    {
                        blockIdx = ReadInt32(stream);
                    }
                    else if (tag == 0x0002 && flen == 4)
                    {
                        pageIdx = ReadInt32(stream);
                    }
                    else if (tag == 0x000A && flen <= int.MaxValue)
                    {
                        audioOffset = vpos;
                        audioLen = (int)flen;
                    }

                    stream.Position = vpos + flen;
                }

                if (pageIdx >= 0 && blockIdx >= 0 && audioOffset >= 0 && audioLen > 0)
                    audioEntries.Add(new AudioEntry(pageIdx, blockIdx, audioOffset, audioLen));
            }

            long nextRel = Align16(rel + 16L + sz);
            if (nextRel <= rel) break;
            rel = nextRel;
        }

        return project ?? throw new InvalidDataException("Внутри архива .mpj51 не найдена структура проекта.");
    }

    private static RawProject ParseProjectContainer(Stream stream, long baseOffset, long length)
    {
        var (kind, _) = ReadMfx3Header(stream, baseOffset);
        if (kind != KindProject)
            throw new InvalidDataException($"Неверный тип вложенного проекта MFX3: {kind}.");

        string projectName = "";
        var pages = new List<RawPage>();
        long rel = 64;
        Span<byte> ch = stackalloc byte[20];
        Span<byte> th = stackalloc byte[6];

        while (rel + 20 <= length)
        {
            stream.Position = baseOffset + rel;
            ReadExact(stream, ch);
            if (BinaryPrimitives.ReadUInt32LittleEndian(ch[0..4]) != ChunkMagic)
                break;

            uint sz = BinaryPrimitives.ReadUInt32LittleEndian(ch[8..12]);
            uint chunkType = BinaryPrimitives.ReadUInt32LittleEndian(ch[16..20]);
            if (sz < 4) break;

            long dataStart = baseOffset + rel + 20;
            long dataEnd = Math.Min(baseOffset + length, baseOffset + rel + 16L + sz);

            if (chunkType == ChunkProjectMeta)
            {
                stream.Position = dataStart;
                while (stream.Position + 6 <= dataEnd)
                {
                    ReadExact(stream, th);
                    ushort tag = BinaryPrimitives.ReadUInt16LittleEndian(th[0..2]);
                    uint flen = BinaryPrimitives.ReadUInt32LittleEndian(th[2..6]);
                    long vpos = stream.Position;
                    if (vpos + flen > dataEnd) break;

                    if (tag == 0x0001 && flen <= 4096)
                        projectName = ReadUtf16(stream, (int)flen);

                    stream.Position = vpos + flen;
                }
            }
            else if (chunkType == ChunkPage)
            {
                string pageName = "";
                var blocks = new List<RawBlock>();
                stream.Position = dataStart;

                while (stream.Position + 6 <= dataEnd)
                {
                    ReadExact(stream, th);
                    ushort tag = BinaryPrimitives.ReadUInt16LittleEndian(th[0..2]);
                    uint flen = BinaryPrimitives.ReadUInt32LittleEndian(th[2..6]);
                    long vpos = stream.Position;
                    if (vpos + flen > dataEnd) break;

                    if (tag == 0x0005 && flen <= 4096)
                    {
                        pageName = ReadUtf16(stream, (int)flen);
                    }
                    else if (tag == 0x0065 && flen >= 32 && flen <= 65536)
                    {
                        byte[] raw = new byte[flen];
                        ReadExact(stream, raw);
                        if (TryParseBlock(raw, out var block))
                            blocks.Add(block);
                    }

                    stream.Position = vpos + flen;
                }

                pages.Add(new RawPage(pageName, blocks));
            }

            long nextRel = Align16(rel + 16L + sz);
            if (nextRel <= rel) break;
            rel = nextRel;
        }

        return new RawProject(projectName, pages);
    }

    private static bool TryParseBlock(byte[] raw, out RawBlock block)
    {
        block = default!;
        if (raw.Length < 32) return false;

        int pos = 0;
        int _ = BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(pos, 4)); pos += 4; // version
        int left = BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(pos, 4)); pos += 4;
        int top = BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(pos, 4)); pos += 4;
        int right = BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(pos, 4)); pos += 4;
        int bottom = BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(pos, 4)); pos += 4;
        uint colorRef = BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(pos, 4)); pos += 4;

        int nameLen = BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(pos, 4)); pos += 4;
        if (nameLen < 0 || pos + nameLen + 4 > raw.Length) return false;
        string name = Encoding.Unicode.GetString(raw, pos, nameLen).TrimEnd('\0');
        pos += nameLen;

        int pathLen = BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(pos, 4)); pos += 4;
        if (pathLen < 0 || pos + pathLen > raw.Length) return false;
        string origPath = Encoding.Unicode.GetString(raw, pos, pathLen).TrimEnd('\0');
        pos += pathLen;

        int startMs = 0, endMs = 0, fadeInMs = 0;
        if (pos + 4 <= raw.Length) { startMs = BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(pos, 4)); pos += 4; }
        if (pos + 4 <= raw.Length) { endMs = BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(pos, 4)); pos += 4; }
        if (pos + 4 <= raw.Length) { fadeInMs = BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(pos, 4)); }

        block = new RawBlock(left, top, right, bottom, colorRef, name, origPath, startMs, endMs, fadeInMs);
        return true;
    }

    // ---------- распаковка и имена файлов ----------

    private static string PickUniqueProjectName(string rootDir, string baseName)
    {
        string clean = string.IsNullOrWhiteSpace(baseName) ? "Импорт pp51" : baseName;
        string candidate = clean;
        int n = 2;
        while (File.Exists(Path.Combine(rootDir, ProjectStore.SanitizeFileName(candidate) + ProjectStore.Extension)))
        {
            candidate = $"{clean} ({n})";
            n++;
        }
        return candidate;
    }

    private static string ComputeChunkFingerprint(Stream stream, long offset, int length)
    {
        // Для небольших файлов хэшируем целиком, для крупных — размер + начало + середина + конец (3×8 КБ).
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> lenBytes = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(lenBytes, length);
        sha.AppendData(lenBytes);

        const int sample = 8192;
        byte[] buf = new byte[sample];
        if (length <= sample * 3)
        {
            stream.Position = offset;
            int remaining = length;
            while (remaining > 0)
            {
                int n = stream.Read(buf, 0, Math.Min(buf.Length, remaining));
                if (n <= 0) break;
                sha.AppendData(buf, 0, n);
                remaining -= n;
            }
        }
        else
        {
            long[] offsets = [offset, offset + (length - sample) / 2, offset + length - sample];
            foreach (long pos in offsets)
            {
                stream.Position = pos;
                ReadExact(stream, buf);
                sha.AppendData(buf, 0, sample);
            }
        }

        return Convert.ToHexString(sha.GetHashAndReset());
    }

    private static string BuildMediaFileName(
        Stream stream, long offset, int length,
        string originalPath, string blockName, int pageIdx, int blockIdx,
        HashSet<string> usedNames)
    {
        string normalized = originalPath.Replace('/', '\\');
        string rawFile = Path.GetFileName(normalized);
        string ext = Path.GetExtension(rawFile);
        string stem = Path.GetFileNameWithoutExtension(rawFile);

        if (string.IsNullOrWhiteSpace(stem))
            stem = string.IsNullOrWhiteSpace(blockName) ? $"p{pageIdx + 1}_b{blockIdx + 1}" : blockName;
        if (string.IsNullOrWhiteSpace(ext))
            ext = SniffAudioExtension(stream, offset, length);

        string safeStem = ProjectStore.SanitizeFileName(stem);
        string safeExt = ext.StartsWith('.') ? ext : "." + ext;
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

    private static string SniffAudioExtension(Stream stream, long offset, int length)
    {
        Span<byte> head = stackalloc byte[Math.Min(12, length)];
        stream.Position = offset;
        ReadExact(stream, head);
        if (head.Length >= 4)
        {
            if (head[0] == (byte)'R' && head[1] == (byte)'I' && head[2] == (byte)'F' && head[3] == (byte)'F') return ".wav";
            if (head[0] == (byte)'f' && head[1] == (byte)'L' && head[2] == (byte)'a' && head[3] == (byte)'C') return ".flac";
            if (head[0] == (byte)'O' && head[1] == (byte)'g' && head[2] == (byte)'g' && head[3] == (byte)'S') return ".ogg";
            if (head[0] == (byte)'F' && head[1] == (byte)'O' && head[2] == (byte)'R' && head[3] == (byte)'M') return ".aiff";
            if (head.Length >= 8 && head[4] == (byte)'f' && head[5] == (byte)'t' && head[6] == (byte)'y' && head[7] == (byte)'p') return ".m4a";
        }
        return ".mp3";
    }

    private static void ExtractRange(Stream source, long offset, int length, string destPath)
    {
        source.Position = offset;
        using var dst = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536);
        byte[] buf = new byte[65536];
        int remaining = length;
        while (remaining > 0)
        {
            int n = source.Read(buf, 0, Math.Min(buf.Length, remaining));
            if (n <= 0) throw new EndOfStreamException("Неожиданный конец файла при распаковке аудио из .mpj51.");
            dst.Write(buf, 0, n);
            remaining -= n;
        }
    }

    private static string ResolveStandalonePath(string originalPath, string sourceDir)
    {
        if (string.IsNullOrWhiteSpace(originalPath)) return "";
        if (Path.IsPathRooted(originalPath) && !originalPath.StartsWith('\\') && File.Exists(originalPath))
            return originalPath;

        string trimmed = originalPath.TrimStart('\\', '/');
        if (!string.IsNullOrEmpty(sourceDir))
        {
            string rel = Path.Combine(sourceDir, trimmed);
            if (File.Exists(rel)) return rel;
            string byName = Path.Combine(sourceDir, Path.GetFileName(trimmed));
            if (File.Exists(byName)) return byName;
        }
        return originalPath;
    }

    private static int ReadInt32(Stream s)
    {
        Span<byte> b = stackalloc byte[4];
        ReadExact(s, b);
        return BinaryPrimitives.ReadInt32LittleEndian(b);
    }

    private static string ReadUtf16(Stream s, int byteLen)
    {
        if (byteLen <= 0) return "";
        byte[] buf = new byte[byteLen];
        ReadExact(s, buf);
        return Encoding.Unicode.GetString(buf).TrimEnd('\0');
    }

    private static void ReadExact(Stream s, Span<byte> buffer)
    {
        int total = 0;
        while (total < buffer.Length)
        {
            int n = s.Read(buffer[total..]);
            if (n <= 0) throw new EndOfStreamException("Неожиданный конец файла pp51.");
            total += n;
        }
    }
}
