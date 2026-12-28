using System.Text.Json.Serialization;

namespace MuroPlayer.Model;

/// <summary>Один звук на карте. Координаты и размеры в шагах сетки.</summary>
public sealed class SoundBlock
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public string FilePath { get; set; } = "";

    public int X { get; set; }
    public int Y { get; set; }
    public int Width { get; set; } = 14;
    public int Height { get; set; } = 4;

    /// <summary>Цвет блока "#RRGGBB". Пусто = цвет по умолчанию.</summary>
    public string Color { get; set; } = "";

    /// <summary>Индивидуальная громкость блока (множитель 0.0..2.0, по умолчанию 1.0 = 100%).</summary>
    public double Volume { get; set; } = 1.0;

    /// <summary>Начало и конец воспроизведения в миллисекундах (обрезка). EndMs = 0 означает до конца файла.</summary>
    public int StartMs { get; set; }
    public int EndMs { get; set; }

    /// <summary>Плавное нарастание и затухание в миллисекундах. null = значение по умолчанию для потока.</summary>
    public int? FadeInMs { get; set; }
    public int? FadeOutMs { get; set; }

    /// <summary>Кэш фонового анализа громкости (ITU-R BS.1770 LUFS и линейный пик) для нормализации.</summary>
    public double? LoudnessLufs { get; set; }
    public double? PeakLevel { get; set; }

    public void InvalidateLoudness()
    {
        LoudnessLufs = null;
        PeakLevel = null;
    }

    public SoundBlock Clone()
    {
        var copy = (SoundBlock)MemberwiseClone();
        copy.Id = Guid.NewGuid();
        return copy;
    }
}

/// <summary>Визуальная рамка-зона с подписью для группировки блоков на карте (не кликается в режиме плеера).</summary>
public sealed class MapZone
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Title { get; set; } = "Секция";

    public int X { get; set; }
    public int Y { get; set; }
    public int Width { get; set; } = 20;
    public int Height { get; set; } = 12;

    /// <summary>Цвет рамки и заголовка "#RRGGBB". Пусто = цвет по умолчанию.</summary>
    public string Color { get; set; } = "";

    public MapZone Clone()
    {
        var copy = (MapZone)MemberwiseClone();
        copy.Id = Guid.NewGuid();
        return copy;
    }
}

/// <summary>Страница проекта (вкладка) со своей картой звуков.</summary>
public sealed class SoundPage
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "Страница";
    public List<SoundBlock> Blocks { get; set; } = new();
    public List<MapZone> Zones { get; set; } = new();

    /// <summary>Положение и масштаб карты на этой странице.</summary>
    public double ViewX { get; set; }
    public double ViewY { get; set; }
    public double Zoom { get; set; } = 1.0;

    public SoundPage Clone(string newName)
    {
        var copy = new SoundPage
        {
            Name = newName,
            ViewX = ViewX,
            ViewY = ViewY,
            Zoom = Zoom,
        };
        foreach (var block in Blocks)
            copy.Blocks.Add(block.Clone());
        foreach (var zone in Zones)
            copy.Zones.Add(zone.Clone());
        return copy;
    }
}

/// <summary>Проект: набор страниц. Один проект = один файл в папке PROJECT.</summary>
public sealed class Project
{
    public const int CurrentFormat = 1;

    public int FormatVersion { get; set; } = CurrentFormat;
    public string Name { get; set; } = "Новый проект";
    public List<SoundPage> Pages { get; set; } = new();

    /// <summary>Путь к файлу проекта (не сохраняется внутри файла).</summary>
    [JsonIgnore] public string FilePath { get; set; } = "";

    /// <summary>Есть несохранённые изменения (не сохраняется внутри файла).</summary>
    [JsonIgnore] public bool IsDirty { get; set; }
}

/// <summary>Список горячих клавиш страниц: страница номер N получает N-ю клавишу из списка.</summary>
public static class HotkeyList
{
    public const string Default = "1234567QWERTYUASDFGHJZXCVBNM";

    public static string? LabelFor(string list, int pageIndex) =>
        pageIndex >= 0 && pageIndex < list.Length ? list[pageIndex].ToString() : null;

    /// <summary>Номер страницы для нажатой клавиши или -1.</summary>
    public static int PageIndexFor(string list, char key) =>
        key == '\0' ? -1 : list.IndexOf(char.ToUpperInvariant(key));

    /// <summary>Нормализует список горячих клавиш: только A–Z и 0–9, верхний регистр, без повторов.</summary>
    public static string Normalize(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var seen = new HashSet<char>();
        var result = new System.Text.StringBuilder(raw.Length);
        foreach (char c in raw)
        {
            char up = char.ToUpperInvariant(c);
            bool valid = (up >= '0' && up <= '9') || (up >= 'A' && up <= 'Z');
            if (valid && seen.Add(up))
                result.Append(up);
        }
        return result.ToString();
    }
}
