using System.Windows.Input;
using System.Windows.Media;
using MuroPlayer.Model;
using MuroPlayer.Settings;

namespace MuroPlayer.Controls;

public sealed partial class MapControl
{
    /// <summary>Блок под курсором мыши или null.</summary>
    public SoundBlock? UnderMouse => IsMouseOver ? BlockAt(Mouse.GetPosition(this)) : null;

    /// <summary>Берёт цвета и размер подписи из настроек.</summary>
    public void ApplyAppearance()
    {
        var s = AppSettings.Current;
        Color mainColor = ColorUtil.ParseOr(s.MainFrameColor, "#5FB36A");
        Color extraColor = ColorUtil.ParseOr(s.ExtraFrameColor, "#4A90E2");
        Color loopColor = ColorUtil.ParseOr(s.LoopFrameColor, "#9B6BDF");

        BgBrush = MakeBrush(ColorUtil.ParseOr(s.MapBackground, "#101318"));
        GridPen = MakePen(ColorUtil.ParseOr(s.GridColor, "#1A2028"));
        PlayPen = MakePen(mainColor, 2);
        ExtraPen = MakePen(extraColor, 2);
        LoopPen = MakePen(loopColor, 2);
        MainProgressBrush = MakeBrush(WithAlpha(mainColor, 0x78));
        ExtraProgressBrush = MakeBrush(WithAlpha(extraColor, 0x78));
        LoopProgressBrush = MakeBrush(WithAlpha(loopColor, 0x78));

        if (System.Windows.Application.Current is { } app)
        {
            app.Resources["MainStreamBrush"] = MakeBrush(mainColor);
            app.Resources["ExtraStreamBrush"] = MakeBrush(extraColor);
            app.Resources["LoopStreamBrush"] = MakeBrush(loopColor);
        }

        _fontSize = Math.Clamp(s.BlockFontSize, 9, 28);
        _autoFitFont = s.AutoFitBlockFont;
        _maxFontSize = Math.Clamp(s.MaxBlockFontSize, 12, 64);
        _playedDimSeconds = Math.Clamp(s.PlayedDimSeconds, 0, 3600);
        _world = null;
        InvalidateVisual();
    }

    private double _fontSize = 13;
    private bool _autoFitFont = true;
    private double _maxFontSize = 28;
}
