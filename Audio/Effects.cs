using System.Text.Json.Serialization;

namespace MuroPlayer.Audio;

public sealed record FxParam(string Name, float Min, float Max, float Default, bool Integer = false);

/// <summary>Эффект DX8: номер типа BASS и параметры в порядке полей его структуры.</summary>
public sealed record FxKind(uint Type, string Name, FxParam[] Params)
{
    public static readonly FxKind[] All =
    {
        new(7, "Эквалайзер", [new("Частота, Гц", 80, 16000, 1000), new("Ширина, полутоны", 1, 36, 12), new("Усиление, дБ", -15, 15, 0)]),
        new(3, "Эхо", [new("Доля эффекта, %", 0, 100, 50), new("Повторы, %", 0, 100, 50), new("Задержка слева, мс", 1, 2000, 500),
            new("Задержка справа, мс", 1, 2000, 500), new("Менять каналы", 0, 1, 0, true)]),
        new(8, "Реверберация", [new("Вход, дБ", -96, 0, 0), new("Уровень, дБ", -96, 0, 0), new("Время, мс", 1, 3000, 1000), new("Высокие частоты", 0.001f, 0.999f, 0.001f)]),
        new(1, "Компрессор", [new("Усиление, дБ", -60, 60, 0), new("Атака, мс", 0.01f, 500, 10), new("Восстановление, мс", 50, 3000, 200),
            new("Порог, дБ", -60, 0, -20), new("Степень", 1, 100, 3), new("Опережение, мс", 0, 4, 4)]),
        new(0, "Хорус", [new("Доля эффекта, %", 0, 100, 50), new("Глубина, %", 0, 100, 10), new("Обратная связь, %", -99, 99, 25),
            new("Частота, Гц", 0, 10, 1.1f), new("Форма волны", 0, 1, 1, true), new("Задержка, мс", 0, 20, 16)]),
        new(2, "Дисторшн", [new("Усиление, дБ", -60, 0, -18), new("Жёсткость, %", 0, 100, 15), new("Центр, Гц", 100, 8000, 2400),
            new("Полоса, Гц", 100, 8000, 2400), new("Срез, Гц", 100, 8000, 8000)]),
        new(4, "Флэнжер", [new("Доля эффекта, %", 0, 100, 50), new("Глубина, %", 0, 100, 100), new("Обратная связь, %", -99, 99, -50),
            new("Частота, Гц", 0, 10, 0.25f), new("Форма волны", 0, 1, 1, true), new("Задержка, мс", 0, 4, 2)]),
        new(5, "Гаргл", [new("Частота, Гц", 1, 1000, 20, true), new("Форма волны", 0, 1, 0, true)]),
    };
}

public sealed class Effect
{
    public uint Type { get; set; }
    public bool Enabled { get; set; } = true;
    public float[] Values { get; set; } = [];

    [JsonIgnore] public FxKind? Kind => FxKind.All.FirstOrDefault(k => k.Type == Type);
    public static Effect Of(FxKind kind) => new() { Type = kind.Type, Values = kind.Params.Select(p => p.Default).ToArray() };
    public Effect Copy() => new() { Type = Type, Enabled = Enabled, Values = (float[])Values.Clone() };
}

/// <summary>Цепочка эффектов одного потока. Version растёт при каждом изменении.</summary>
public sealed class EffectChain
{
    public List<Effect> Items { get; set; } = new();
    [JsonIgnore] public int Version { get; set; }
}
