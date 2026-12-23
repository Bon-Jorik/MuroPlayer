using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using MuroPlayer.Settings;

namespace MuroPlayer;

/// <summary>Фирменный набор угловатых курсоров MuroPlayer с поддержкой кастомной верхней строки (WindowChrome).</summary>
public static class AppCursors
{
    private const int WM_SETCURSOR = 0x0020;
    private const int HTCAPTION = 2;

    private static readonly ConditionalWeakTable<Window, object> HookedWindows = new();

    private static readonly Lazy<Cursor> _default = new(() => Load("cursor_default.cur", Cursors.Arrow));
    private static readonly Lazy<Cursor> _hand = new(() => Load("cursor_hand.cur", Cursors.Hand));
    private static readonly Lazy<Cursor> _brush = new(() => Load("cursor_brush.cur", Cursors.Pen));
    private static readonly Lazy<Cursor> _resize = new(() => Load("cursor_resize.cur", Cursors.SizeNWSE));
    private static readonly Lazy<Cursor> _pan = new(() => Load("cursor_pan.cur", Cursors.SizeAll));
    private static readonly Lazy<IntPtr> _nativeDefault = new(() => LoadNativeHandle("cursor_default.cur"));

    [DllImport("user32.dll")]
    private static extern IntPtr SetCursor(IntPtr hCursor);

    [DllImport("user32.dll")]
    private static extern IntPtr CreateIconFromResourceEx(
        byte[] presbits, uint dwResSize, bool fIcon, uint dwVer, int cxDesired, int cyDesired, uint flags);

    private static bool Enabled => AppSettings.Current.UseCustomCursor;

    public static Cursor? Default => Enabled ? _default.Value : null;
    public static Cursor Hand => Enabled ? _hand.Value : Cursors.Hand;
    public static Cursor Brush => Enabled ? _brush.Value : Cursors.Pen;
    public static Cursor ResizeNWSE => Enabled ? _resize.Value : Cursors.SizeNWSE;
    public static Cursor Pan => Enabled ? _pan.Value : Cursors.SizeAll;

    private static Cursor Load(string fileName, Cursor fallback)
    {
        try
        {
            var info = Application.GetResourceStream(new Uri($"pack://application:,,,/Assets/{fileName}", UriKind.Absolute));
            if (info?.Stream == null) return fallback;
            using var stream = info.Stream;
            return new Cursor(stream);
        }
        catch (Exception ex)
        {
            AppLogger.Error($"AppCursors.Load({fileName})", ex);
            return fallback;
        }
    }

    private static IntPtr LoadNativeHandle(string fileName)
    {
        try
        {
            var info = Application.GetResourceStream(new Uri($"pack://application:,,,/Assets/{fileName}", UriKind.Absolute));
            if (info?.Stream == null) return IntPtr.Zero;
            using var ms = new MemoryStream();
            info.Stream.CopyTo(ms);
            byte[] raw = ms.ToArray();
            if (raw.Length < 22) return IntPtr.Zero;

            int dibOffset = (int)BitConverter.ToUInt32(raw, 18);
            int dibSize = (int)BitConverter.ToUInt32(raw, 14);
            if (dibOffset < 22 || dibOffset + dibSize > raw.Length) return IntPtr.Zero;

            // Формат RT_CURSOR для CreateIconFromResourceEx: 2 байта HotX + 2 байта HotY + DIB.
            byte[] rtCursor = new byte[4 + dibSize];
            rtCursor[0] = raw[10];
            rtCursor[1] = raw[11];
            rtCursor[2] = raw[12];
            rtCursor[3] = raw[13];
            Buffer.BlockCopy(raw, dibOffset, rtCursor, 4, dibSize);

            return CreateIconFromResourceEx(rtCursor, (uint)rtCursor.Length, fIcon: false, dwVer: 0x00030000, 0, 0, 0);
        }
        catch (Exception ex)
        {
            AppLogger.Error($"AppCursors.LoadNativeHandle({fileName})", ex);
            return IntPtr.Zero;
        }
    }

    public static void RefreshResources()
    {
        if (Application.Current != null)
            Application.Current.Resources["HandCursor"] = Hand;
    }

    public static void ApplyTo(Window window)
    {
        window.Cursor = Default;
        EnsureTitleBarHook(window);
    }

    private static void EnsureTitleBarHook(Window window)
    {
        if (HookedWindows.TryGetValue(window, out _)) return;
        HookedWindows.Add(window, new object());

        void Attach()
        {
            if (PresentationSource.FromVisual(window) is HwndSource source)
                source.AddHook(TitleBarCursorHook);
        }

        if (PresentationSource.FromVisual(window) is HwndSource)
            Attach();
        else
            window.SourceInitialized += (_, _) => Attach();
    }

    private static IntPtr TitleBarCursorHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_SETCURSOR && Enabled)
        {
            int hitTest = (short)(lParam.ToInt64() & 0xFFFF);
            if (hitTest == HTCAPTION)
            {
                IntPtr hCur = _nativeDefault.Value;
                if (hCur != IntPtr.Zero)
                {
                    SetCursor(hCur);
                    handled = true;
                    return new IntPtr(1);
                }
            }
        }
        return IntPtr.Zero;
    }

    public static void ApplyAll()
    {
        RefreshResources();
        if (Application.Current == null) return;
        foreach (Window w in Application.Current.Windows)
            ApplyTo(w);
    }
}
