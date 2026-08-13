// Собственное окно-пункт, которое рисуется вплотную над системным меню панели задач.
//
// Системное меню — XAML-всплывашка explorer.exe, куда добавить пункт нельзя. Поэтому
// рисуем отдельное маленькое окно в том же стиле и ставим его над меню с небольшим
// зазором. Вся геометрия (ширина, высота пункта, отступы, положение текста) берётся
// из замеров самого системного меню, поэтому совпадает при любом масштабе экрана.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

// Замеры открытого системного меню панели задач.
internal sealed class SysMenu
{
    public IntPtr Popup;          // окно всплывашки
    public Native.RECT Flyout;    // видимые границы меню
    public Native.RECT Item;      // первый пункт
    public Native.RECT Text;      // текст первого пункта
    public int ItemCount;

    public int Pad { get { return Item.top - Flyout.top; } }              // поле сверху/снизу
    public int ItemHeight { get { return Item.bottom - Item.top; } }
    public int ItemInset { get { return Item.left - Flyout.left; } }      // отступ пункта от края
    public int TextInset { get { return Text.left - Item.left; } }        // отступ текста от края пункта
    public int TextHeight { get { return Text.bottom - Text.top; } }
    public int Width { get { return Flyout.right - Flyout.left; } }
}

internal static class Theme
{
    public static bool IsDark()
    {
        try
        {
            using (var k = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
            {
                if (k != null)
                {
                    object v = k.GetValue("AppsUseLightTheme");
                    if (v != null) return Convert.ToInt32(v) == 0;
                }
            }
        }
        catch { }
        return true;
    }

    // Оттенки серого, поэтому порядок каналов COLORREF значения не имеет.
    public static uint Background { get { return IsDark() ? 0x2C2C2Cu : 0xF9F9F9u; } }
    public static uint Hover { get { return IsDark() ? 0x3D3D3Du : 0xEDEDEDu; } }
    public static uint TextColor { get { return IsDark() ? 0xFFFFFFu : 0x1A1A1Au; } }
    public static uint Border { get { return IsDark() ? 0x454545u : 0xE0E0E0u; } }
}

internal static class MenuWindow
{
    private const string ClassName = "TaskbarLockMenu.ItemWindow";
    private const int GapAboveSystemMenu = 8;   // «совсем небольшой отступ»
    private const int TimerId = 1;              // слежение за системным меню
    private const int AnimTimerId = 2;          // проявление окна

    // Проявление: короткое затухание прозрачности с небольшим подъёмом снизу —
    // так же ведут себя всплывашки самой Windows 11.
    private const int AnimDurationMs = 140;
    private const int AnimSlidePx = 10;

    private static Stopwatch _anim;
    private static int _targetX, _targetY;

    // Цвета снимаются пиксельно с открытого системного меню, а не задаются константами:
    // так наш пункт не может оказаться ярче или тусклее системных, и это переживает
    // смену темы, акцента и подложки под полупрозрачным фоном меню.
    private static uint _bg, _fg, _hover;
    private static bool _sampled;

    // Галочка из шрифта значков Windows 11. Задана escape-последовательностью,
    // чтобы не зависеть от кодировки исходника.
    private const string CheckGlyph = "";

    private static Native.WndProc _proc;
    private static IntPtr _hwnd;
    private static SysMenu _sys;
    private static bool _hovered;
    private static bool _visible;

    public static string ItemText = "Скрывать панель";

    // Снять фон и цвет текста прямо с открытого системного меню.
    // Фон — самый частый цвет в области первого пункта; текст — цвет, сильнее всего
    // отличающийся от фона по яркости и встречающийся достаточно часто, чтобы это были
    // сами штрихи букв, а не пиксели сглаживания на их краях.
    private static void SampleColors(SysMenu sys)
    {
        // Область копируется в память одним BitBlt, а не читается по пикселю:
        // GetPixel на композитном экранном контексте вызывает чтение с видеопамяти
        // на каждый вызов и на нескольких тысячах пикселей вешает поток намертво.
        int w = sys.Item.right - sys.Item.left;
        int h = sys.Item.bottom - sys.Item.top;
        if (w <= 0 || h <= 0 || w > 4096 || h > 512) return;

        IntPtr screen = Native.GetDC(IntPtr.Zero);
        if (screen == IntPtr.Zero) return;

        IntPtr memDc = IntPtr.Zero, bmp = IntPtr.Zero, oldBmp = IntPtr.Zero;
        try
        {
            memDc = Native.CreateCompatibleDC(screen);
            bmp = Native.CreateCompatibleBitmap(screen, w, h);
            if (memDc == IntPtr.Zero || bmp == IntPtr.Zero) return;
            oldBmp = Native.SelectObject(memDc, bmp);

            if (!Native.BitBlt(memDc, 0, 0, w, h, screen, sys.Item.left, sys.Item.top, Native.SRCCOPY))
                return;

            var bi = new Native.BITMAPINFOHEADER();
            bi.biSize = (uint)Marshal.SizeOf(typeof(Native.BITMAPINFOHEADER));
            bi.biWidth = w;
            bi.biHeight = -h;          // сверху вниз
            bi.biPlanes = 1;
            bi.biBitCount = 32;
            bi.biCompression = 0;

            var bits = new byte[w * h * 4];
            if (Native.GetDIBits(memDc, bmp, 0, (uint)h, bits, ref bi, Native.DIB_RGB_COLORS) == 0)
                return;

            var counts = new Dictionary<uint, int>();
            for (int i = 0; i < w * h; i++)
            {
                // в буфере каналы лежат как BGRA, COLORREF — как 0x00BBGGRR
                uint c = (uint)(bits[i * 4] << 16 | bits[i * 4 + 1] << 8 | bits[i * 4 + 2]);
                int n;
                counts.TryGetValue(c, out n);
                counts[c] = n + 1;
            }
            if (counts.Count == 0) return;

            uint bg = 0;
            int best = -1;
            foreach (var kv in counts)
                if (kv.Value > best) { best = kv.Value; bg = kv.Key; }

            uint fg = bg;
            double maxDist = -1;
            foreach (var kv in counts)
            {
                if (kv.Value < 4) continue;              // отсечь сглаживание
                double d = Math.Abs(Luma(kv.Key) - Luma(bg));
                if (d > maxDist) { maxDist = d; fg = kv.Key; }
            }
            if (maxDist < 20) return;                    // текста не нашлось — не трогаем

            _bg = bg;
            _fg = fg;
            _hover = Blend(bg, fg, 0.08);
            _sampled = true;
            Log.Write(string.Format("  цвета сняты с системного меню: фон=#{0:X6} текст=#{1:X6}",
                ToRgb(bg), ToRgb(fg)));
        }
        catch (Exception ex) { Log.Write("  сбор цветов не удался: " + ex.GetType().Name); }
        finally
        {
            if (oldBmp != IntPtr.Zero) Native.SelectObject(memDc, oldBmp);
            if (bmp != IntPtr.Zero) Native.DeleteObject(bmp);
            if (memDc != IntPtr.Zero) Native.DeleteDC(memDc);
            Native.ReleaseDC(IntPtr.Zero, screen);
        }
    }

    private static double Luma(uint c)
    {
        return 0.2126 * (c & 0xFF) + 0.7152 * ((c >> 8) & 0xFF) + 0.0722 * ((c >> 16) & 0xFF);
    }

    // COLORREF хранит каналы как 0x00BBGGRR — для журнала переворачиваем в привычный RGB.
    private static uint ToRgb(uint c)
    {
        return ((c & 0xFF) << 16) | (c & 0xFF00) | ((c >> 16) & 0xFF);
    }

    private static uint Blend(uint a, uint b, double t)
    {
        uint r = (uint)((a & 0xFF) * (1 - t) + (b & 0xFF) * t);
        uint g = (uint)(((a >> 8) & 0xFF) * (1 - t) + ((b >> 8) & 0xFF) * t);
        uint bl = (uint)(((a >> 16) & 0xFF) * (1 - t) + ((b >> 16) & 0xFF) * t);
        return r | (g << 8) | (bl << 16);
    }

    private static uint Bg { get { return _sampled ? _bg : Theme.Background; } }
    private static uint Fg { get { return _sampled ? _fg : Theme.TextColor; } }
    private static uint HoverColor { get { return _sampled ? _hover : Theme.Hover; } }

    private static void EnsureWindow()
    {
        if (_hwnd != IntPtr.Zero) return;

        _proc = WindowProc;
        var wc = new Native.WNDCLASSEX();
        wc.cbSize = (uint)Marshal.SizeOf(typeof(Native.WNDCLASSEX));
        wc.lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_proc);
        wc.hInstance = Native.GetModuleHandle(null);
        wc.lpszClassName = ClassName;
        wc.hCursor = Native.LoadCursor(IntPtr.Zero, Native.IDC_ARROW);
        Native.RegisterClassEx(ref wc);

        // NOACTIVATE принципиален: окно не должно забирать активацию, иначе системное
        // меню сочтёт, что потеряло фокус, и закроется само.
        // LAYERED нужен для плавного проявления через альфа-канал окна.
        _hwnd = Native.CreateWindowEx(
            Native.WS_EX_TOOLWINDOW | Native.WS_EX_TOPMOST | Native.WS_EX_NOACTIVATE | Native.WS_EX_LAYERED,
            ClassName, "TaskbarLockMenu.Item", Native.WS_POPUP,
            0, 0, 10, 10, IntPtr.Zero, IntPtr.Zero, Native.GetModuleHandle(null), IntPtr.Zero);

        // Скругление и рамка как у системных всплывашек Windows 11.
        int round = Native.DWMWCP_ROUND;
        Native.DwmSetWindowAttribute(_hwnd, Native.DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int));
        int dark = Theme.IsDark() ? 1 : 0;
        Native.DwmSetWindowAttribute(_hwnd, Native.DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
        int border = unchecked((int)Theme.Border);
        Native.DwmSetWindowAttribute(_hwnd, Native.DWMWA_BORDER_COLOR, ref border, sizeof(int));
    }

    public static void Show(SysMenu sys)
    {
        EnsureWindow();
        _sys = sys;
        _hovered = false;

        int width = sys.Width;
        int height = sys.Pad * 2 + sys.ItemHeight;
        int x = sys.Flyout.left;
        int y = sys.Flyout.top - GapAboveSystemMenu - height;

        _targetX = x;
        _targetY = y;

        // Стартовое состояние: полностью прозрачно и чуть ниже конечного места.
        Native.SetLayeredWindowAttributes(_hwnd, 0, 0, Native.LWA_ALPHA);
        Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, x, y + AnimSlidePx, width, height,
            Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
        _visible = true;

        _anim = Stopwatch.StartNew();
        Native.SetTimer(_hwnd, (UIntPtr)AnimTimerId, 10, IntPtr.Zero);

        // Пока меню открыто, следим за ним: закроется оно — прячемся и мы.
        Native.SetTimer(_hwnd, (UIntPtr)TimerId, 100, IntPtr.Zero);
        Log.Write("  своё окно: [" + x + "," + y + " " + width + "x" + height + "]");

        // Цвета снимаем уже ПОСЛЕ показа. Порядок важен: замер идёт по чужому окну и в
        // принципе может оказаться медленным, но окно к этому моменту уже на экране.
        var sw = Stopwatch.StartNew();
        SampleColors(sys);
        Log.Write("  сбор цветов: " + sw.ElapsedMilliseconds + " мс");
        Native.InvalidateRect(_hwnd, IntPtr.Zero, true);
    }

    public static void Hide()
    {
        if (_hwnd == IntPtr.Zero || !_visible) return;
        Native.KillTimer(_hwnd, (UIntPtr)TimerId);
        Native.KillTimer(_hwnd, (UIntPtr)AnimTimerId);
        _anim = null;
        Native.ShowWindow(_hwnd, Native.SW_HIDE);
        _visible = false;
    }

    private static IntPtr WindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        switch (msg)
        {
            case Native.WM_PAINT:
                Paint(hWnd);
                return IntPtr.Zero;

            case Native.WM_ERASEBKGND:
                return (IntPtr)1;

            case Native.WM_MOUSEMOVE:
                if (!_hovered)
                {
                    _hovered = true;
                    Native.InvalidateRect(hWnd, IntPtr.Zero, true);
                    var tme = new Native.TRACKMOUSEEVENT();
                    tme.cbSize = (uint)Marshal.SizeOf(typeof(Native.TRACKMOUSEEVENT));
                    tme.dwFlags = Native.TME_LEAVE;
                    tme.hwndTrack = hWnd;
                    tme.dwHoverTime = 0;
                    Native.TrackMouseEvent(ref tme);
                }
                return IntPtr.Zero;

            case Native.WM_MOUSELEAVE:
                _hovered = false;
                Native.InvalidateRect(hWnd, IntPtr.Zero, true);
                return IntPtr.Zero;

            case Native.WM_LBUTTONUP:
                Activate();
                return IntPtr.Zero;

            // Окно не должно активироваться от клика — иначе системное меню закроется.
            case Native.WM_MOUSEACTIVATE:
                return (IntPtr)Native.MA_NOACTIVATE;

            case Native.WM_TIMER:
                if ((int)wParam == AnimTimerId) Animate();
                else if (!SystemMenuStillOpen()) Hide();
                return IntPtr.Zero;
        }
        return Native.DefWindowProc(hWnd, msg, wParam, lParam);
    }

    // Один шаг проявления. Замедление к концу (кубическое) — движение выглядит
    // естественнее равномерного и совпадает по ощущению с анимацией самой Windows.
    private static void Animate()
    {
        if (_anim == null) { Native.KillTimer(_hwnd, (UIntPtr)AnimTimerId); return; }

        double p = Math.Min(1.0, _anim.ElapsedMilliseconds / (double)AnimDurationMs);
        double eased = 1 - Math.Pow(1 - p, 3);

        Native.SetLayeredWindowAttributes(_hwnd, 0, (byte)Math.Round(255 * eased), Native.LWA_ALPHA);
        Native.SetWindowPos(_hwnd, IntPtr.Zero,
            _targetX, _targetY + (int)Math.Round(AnimSlidePx * (1 - eased)), 0, 0,
            Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);

        if (p >= 1.0)
        {
            Native.KillTimer(_hwnd, (UIntPtr)AnimTimerId);
            _anim = null;
        }
    }

    private static bool SystemMenuStillOpen()
    {
        if (_sys == null || _sys.Popup == IntPtr.Zero) return false;
        return Native.IsWindow(_sys.Popup) && Native.IsWindowVisible(_sys.Popup);
    }

    private static void Activate()
    {
        Log.Write("  клик по своему пункту, автоскрытие -> " + (!AutoHide.Enabled));
        AutoHide.Enabled = !AutoHide.Enabled;
        Hide();
        // Закрываем и системное меню, чтобы поведение совпадало с обычным выбором пункта.
        if (_sys != null && _sys.Popup != IntPtr.Zero && Native.IsWindow(_sys.Popup))
            Native.PostMessage(_sys.Popup, Native.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
    }

    private static void Paint(IntPtr hWnd)
    {
        Native.PAINTSTRUCT ps;
        IntPtr hdc = Native.BeginPaint(hWnd, out ps);
        try
        {
            Native.RECT rc;
            Native.GetClientRect(hWnd, out rc);

            IntPtr bg = Native.CreateSolidBrush(Bg);
            Native.FillRect(hdc, ref rc, bg);
            Native.DeleteObject(bg);

            if (_sys == null) return;

            var item = new Native.RECT
            {
                left = _sys.ItemInset,
                top = _sys.Pad,
                right = rc.right - _sys.ItemInset,
                bottom = _sys.Pad + _sys.ItemHeight,
            };

            if (_hovered)
            {
                IntPtr hb = Native.CreateSolidBrush(HoverColor);
                Native.FillRect(hdc, ref item, hb);
                Native.DeleteObject(hb);
            }

            Native.SetBkMode(hdc, Native.TRANSPARENT);
            Native.SetTextColor(hdc, Fg);

            int fontHeight = -(int)Math.Round(_sys.TextHeight * 0.74);

            // Галочка — тем же шрифтом значков, что использует сама Windows 11.
            if (AutoHide.Enabled)
            {
                IntPtr icon = Native.CreateFont(fontHeight, 0, 0, 0, 400, 0, 0, 0, 1, 0, 0, 5, 0,   // 5 = CLEARTYPE_QUALITY, как у системного меню
                    "Segoe Fluent Icons");
                IntPtr old = Native.SelectObject(hdc, icon);
                var check = new Native.RECT
                {
                    left = item.left,
                    top = item.top,
                    right = item.left + _sys.TextInset,
                    bottom = item.bottom,
                };
                Native.DrawText(hdc, CheckGlyph, -1, ref check,
                    Native.DT_CENTER | Native.DT_VCENTER | Native.DT_SINGLELINE);
                Native.SelectObject(hdc, old);
                Native.DeleteObject(icon);
            }

            IntPtr font = Native.CreateFont(fontHeight, 0, 0, 0, 400, 0, 0, 0, 1, 0, 0, 5, 0,   // 5 = CLEARTYPE_QUALITY, как у системного меню
                "Segoe UI Variable Text");
            IntPtr prev = Native.SelectObject(hdc, font);
            var text = new Native.RECT
            {
                left = item.left + _sys.TextInset,
                top = item.top,
                right = item.right,
                bottom = item.bottom,
            };
            Native.DrawText(hdc, ItemText, -1, ref text,
                Native.DT_LEFT | Native.DT_VCENTER | Native.DT_SINGLELINE | Native.DT_END_ELLIPSIS);
            Native.SelectObject(hdc, prev);
            Native.DeleteObject(font);
        }
        finally
        {
            Native.EndPaint(hWnd, ref ps);
        }
    }
}
