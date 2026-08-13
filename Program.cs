// TaskbarLockMenu — собственный пункт над контекстным меню панели задач Windows 11.
//
// Системное меню панели задач не трогаем: оно открывается само, как обычно.
// Программа лишь замечает правый клик по пустому месту панели, дожидается появления
// системного меню и пристраивает над ним своё маленькое окно с одним пунктом.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Automation;
using Microsoft.Win32;

internal static class Native
{
    // --- хуки ---
    public const int WH_MOUSE_LL = 14;
    public const int HC_ACTION = 0;

    public const int WM_RBUTTONUP = 0x0205;

    public const int WM_DESTROY = 0x0002;
    public const int WM_CLOSE = 0x0010;
    public const int WM_APP = 0x8000;
    public const int WM_APP_RCLICK = WM_APP + 1;
    public const int WM_APP_QUIT = WM_APP + 3;

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT { public int x; public int y; }

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int left, top, right, bottom; }

    [StructLayout(LayoutKind.Sequential)]
    public struct MSLLHOOKSTRUCT
    {
        public POINT pt;
        public uint mouseData;
        public uint flags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public POINT pt;
    }

    public delegate IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam);
    public delegate IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr SetWindowsHookEx(int idHook, HookProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    public static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr GetModuleHandle(string lpModuleName);

    // --- окна ---
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct WNDCLASSEX
    {
        public uint cbSize;
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern ushort RegisterClassEx(ref WNDCLASSEX lpwcx);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr CreateWindowEx(uint dwExStyle, string lpClassName, string lpWindowName,
        uint dwStyle, int x, int y, int nWidth, int nHeight, IntPtr hWndParent, IntPtr hMenu,
        IntPtr hInstance, IntPtr lpParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr DefWindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    public static extern bool DestroyWindow(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern int GetMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [DllImport("user32.dll")]
    public static extern bool TranslateMessage(ref MSG lpMsg);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr DispatchMessage(ref MSG lpMsg);

    [DllImport("user32.dll")]
    public static extern void PostQuitMessage(int nExitCode);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    public static extern IntPtr WindowFromPoint(POINT p);

    [DllImport("user32.dll")]
    public static extern IntPtr GetAncestor(IntPtr hwnd, uint gaFlags);
    public const uint GA_ROOT = 2;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll")]
    public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    public static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    public static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll", EntryPoint = "GetWindowThreadProcessId")]
    public static extern uint GetWindowPid(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    public static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);
    public const uint GW_OWNER = 4;

    [DllImport("user32.dll")]
    public static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll")]
    public static extern bool SetProcessDpiAwarenessContext(IntPtr value);
    public static readonly IntPtr DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = new IntPtr(-4);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr ShellExecute(IntPtr hwnd, string lpOperation, string lpFile,
        string lpParameters, string lpDirectory, int nShowCmd);

    [DllImport("kernel32.dll")]
    public static extern bool AttachConsole(int dwProcessId);

    // Оконный прямоугольник XAML-меню включает поле под тень, поэтому визуально
    // меню меньше окна. Настоящие границы даёт DWM.
    [DllImport("dwmapi.dll")]
    public static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out RECT pvAttribute, int cbAttribute);
    public const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;

    // --- автоскрытие панели ---
    [StructLayout(LayoutKind.Sequential)]
    public struct APPBARDATA
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uCallbackMessage;
        public uint uEdge;
        public RECT rc;
        public IntPtr lParam;
    }

    [DllImport("shell32.dll")]
    public static extern IntPtr SHAppBarMessage(uint dwMessage, ref APPBARDATA pData);

    public const uint ABM_GETSTATE = 0x00000004;
    public const uint ABM_SETSTATE = 0x0000000A;
    public const int ABS_AUTOHIDE = 0x01;

    // --- всё, что нужно окну собственного пункта ---
    public const uint WS_POPUP = 0x80000000;
    public const uint WS_EX_TOOLWINDOW = 0x00000080;
    public const uint WS_EX_TOPMOST = 0x00000008;
    public const uint WS_EX_NOACTIVATE = 0x08000000;

    public const int WM_PAINT = 0x000F;
    public const int WM_ERASEBKGND = 0x0014;
    public const int WM_MOUSEMOVE = 0x0200;
    public const int WM_LBUTTONUP = 0x0202;
    public const int WM_MOUSEACTIVATE = 0x0021;
    public const int WM_MOUSELEAVE = 0x02A3;
    public const int WM_TIMER = 0x0113;
    public const int MA_NOACTIVATE = 3;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr LoadCursor(IntPtr hInstance, int lpCursorName);
    public const int IDC_ARROW = 32512;

    [DllImport("user32.dll")]
    public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter,
        int X, int Y, int cx, int cy, uint uFlags);
    public static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
    public const uint SWP_NOSIZE = 0x0001;
    public const uint SWP_NOZORDER = 0x0004;
    public const uint SWP_NOACTIVATE = 0x0010;
    public const uint SWP_SHOWWINDOW = 0x0040;

    public const uint WS_EX_LAYERED = 0x00080000;

    [DllImport("user32.dll")]
    public static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint crKey, byte bAlpha, uint dwFlags);
    public const uint LWA_ALPHA = 0x02;

    [DllImport("user32.dll")]
    public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    public const int SW_HIDE = 0;

    [DllImport("user32.dll")]
    public static extern bool InvalidateRect(IntPtr hWnd, IntPtr lpRect, bool bErase);

    [DllImport("user32.dll")]
    public static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    public static extern UIntPtr SetTimer(IntPtr hWnd, UIntPtr nIDEvent, uint uElapse, IntPtr lpTimerFunc);

    [DllImport("user32.dll")]
    public static extern bool KillTimer(IntPtr hWnd, UIntPtr uIDEvent);

    [StructLayout(LayoutKind.Sequential)]
    public struct TRACKMOUSEEVENT
    {
        public uint cbSize;
        public uint dwFlags;
        public IntPtr hwndTrack;
        public uint dwHoverTime;
    }

    [DllImport("user32.dll")]
    public static extern bool TrackMouseEvent(ref TRACKMOUSEEVENT lpEventTrack);
    public const uint TME_LEAVE = 0x0002;

    [StructLayout(LayoutKind.Sequential)]
    public struct PAINTSTRUCT
    {
        public IntPtr hdc;
        public bool fErase;
        public RECT rcPaint;
        public bool fRestore;
        public bool fIncUpdate;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)]
        public byte[] rgbReserved;
    }

    [DllImport("user32.dll")]
    public static extern IntPtr BeginPaint(IntPtr hWnd, out PAINTSTRUCT lpPaint);

    [DllImport("user32.dll")]
    public static extern bool EndPaint(IntPtr hWnd, ref PAINTSTRUCT lpPaint);

    [DllImport("user32.dll")]
    public static extern int FillRect(IntPtr hDC, ref RECT lprc, IntPtr hbr);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern int DrawText(IntPtr hdc, string lpchText, int nCount, ref RECT lprc, uint format);

    public const uint DT_LEFT = 0x0000;
    public const uint DT_CENTER = 0x0001;
    public const uint DT_VCENTER = 0x0004;
    public const uint DT_SINGLELINE = 0x0020;
    public const uint DT_END_ELLIPSIS = 0x8000;

    [DllImport("user32.dll")]
    public static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("gdi32.dll")]
    public static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    public static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    public static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int cx, int cy);

    [DllImport("gdi32.dll")]
    public static extern bool BitBlt(IntPtr hdcDest, int x, int y, int cx, int cy,
        IntPtr hdcSrc, int x1, int y1, uint rop);
    public const uint SRCCOPY = 0x00CC0020;

    [StructLayout(LayoutKind.Sequential)]
    public struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [DllImport("gdi32.dll")]
    public static extern int GetDIBits(IntPtr hdc, IntPtr hbm, uint start, uint cLines,
        [Out] byte[] lpvBits, ref BITMAPINFOHEADER lpbmi, uint usage);
    public const uint DIB_RGB_COLORS = 0;

    [DllImport("gdi32.dll")]
    public static extern IntPtr CreateSolidBrush(uint crColor);

    [DllImport("gdi32.dll")]
    public static extern bool DeleteObject(IntPtr hObject);

    [DllImport("gdi32.dll")]
    public static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);

    [DllImport("gdi32.dll")]
    public static extern int SetBkMode(IntPtr hdc, int iBkMode);
    public const int TRANSPARENT = 1;

    [DllImport("gdi32.dll")]
    public static extern uint SetTextColor(IntPtr hdc, uint crColor);

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr CreateFont(int nHeight, int nWidth, int nEscapement, int nOrientation,
        int fnWeight, uint fdwItalic, uint fdwUnderline, uint fdwStrikeOut, uint fdwCharSet,
        uint fdwOutputPrecision, uint fdwClipPrecision, uint fdwQuality, uint fdwPitchAndFamily,
        string lpszFace);

    [DllImport("dwmapi.dll")]
    public static extern int DwmSetWindowAttribute(IntPtr hwnd, int dwAttribute, ref int pvAttribute, int cbAttribute);

    public const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    public const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    public const int DWMWA_BORDER_COLOR = 34;
    public const int DWMWCP_ROUND = 2;
}

// Диагностический журнал. Включается ключом --log; в обычном режиме не делает ничего.
internal static class Log
{
    private static string _path;
    private static readonly object Gate = new object();

    public static void Enable()
    {
        _path = Path.Combine(Path.GetTempPath(), "tblm-log.txt");
        try { File.WriteAllText(_path, "", Encoding.UTF8); } catch { }
    }

    public static void Write(string msg)
    {
        if (_path == null) return;
        lock (Gate)
        {
            try
            {
                File.AppendAllText(_path,
                    DateTime.Now.ToString("HH:mm:ss.fff") + "  " + msg + Environment.NewLine,
                    Encoding.UTF8);
            }
            catch { }
        }
    }
}

internal static class Settings
{
    private const string OwnKey = @"Software\TaskbarLockMenu";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValue = "TaskbarLockMenu";

    public static bool RunAtLogon
    {
        get
        {
            using (var k = Registry.CurrentUser.OpenSubKey(RunKey))
                return k != null && k.GetValue(RunValue) != null;
        }
        set
        {
            using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (value)
                    k.SetValue(RunValue, "\"" + Process.GetCurrentProcess().MainModule.FileName + "\"",
                        RegistryValueKind.String);
                else if (k.GetValue(RunValue) != null)
                    k.DeleteValue(RunValue);
            }
        }
    }

    public static bool FirstRun
    {
        get
        {
            using (var k = Registry.CurrentUser.OpenSubKey(OwnKey))
                return k == null || k.GetValue("Installed") == null;
        }
    }

    public static void MarkInstalled()
    {
        using (var k = Registry.CurrentUser.CreateSubKey(OwnKey))
            k.SetValue("Installed", 1, RegistryValueKind.DWord);
    }
}

// Автоскрытие панели задач. Управляется штатным ABM_SETSTATE — тем же путём, что и
// переключатель в Параметрах, поэтому применяется сразу, без перезапуска Explorer.
internal static class AutoHide
{
    private static int GetState()
    {
        var d = new Native.APPBARDATA();
        d.cbSize = (uint)Marshal.SizeOf(typeof(Native.APPBARDATA));
        return (int)Native.SHAppBarMessage(Native.ABM_GETSTATE, ref d);
    }

    public static bool Enabled
    {
        get { return (GetState() & Native.ABS_AUTOHIDE) != 0; }
        set
        {
            int state = GetState();
            int next = value ? (state | Native.ABS_AUTOHIDE)
                             : (state & ~Native.ABS_AUTOHIDE);   // бит «поверх окон» не трогаем
            var d = new Native.APPBARDATA();
            d.cbSize = (uint)Marshal.SizeOf(typeof(Native.APPBARDATA));
            d.lParam = (IntPtr)next;
            Native.SHAppBarMessage(Native.ABM_SETSTATE, ref d);
        }
    }
}

internal static class Taskbar
{
    public static bool IsTaskbarWindow(IntPtr hwnd, out IntPtr root)
    {
        root = IntPtr.Zero;
        if (hwnd == IntPtr.Zero) return false;

        IntPtr r = Native.GetAncestor(hwnd, Native.GA_ROOT);
        if (r == IntPtr.Zero) r = hwnd;
        string cls = ClassOf(r);
        if (cls == "Shell_TrayWnd" || cls == "Shell_SecondaryTrayWnd")
        {
            root = r;
            return true;
        }
        return false;
    }

    public static bool IsOnTaskbar(Native.POINT pt, out IntPtr root)
    {
        return IsTaskbarWindow(Native.WindowFromPoint(pt), out root);
    }

    public static string ClassOf(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return "";
        var sb = new StringBuilder(256);
        int n = Native.GetClassName(hwnd, sb, sb.Capacity);
        return n > 0 ? sb.ToString() : "";
    }

    // Определить, попал ли клик в пустое место панели.
    //
    // AutomationElement.FromPoint здесь бесполезен: содержимое панели Windows 11 живёт
    // в XAML-мосте (Windows.UI.Composition.DesktopWindowContentBridge), который прозрачен
    // для оконного hit-теста, поэтому и WindowFromPoint, и FromPoint возвращают
    // Shell_TrayWnd для любой точки панели — хоть над кнопкой приложения, хоть над часами.
    //
    // Зато прямоугольники элементов в UIA-дереве точные. Поэтому забираем все кнопки
    // поддерева одним запросом (с кэшированием BoundingRectangle, чтобы не делать
    // по межпроцессному вызову на элемент) и проверяем попадание точки в их границы.
    public static bool IsEmptySpace(Native.POINT pt, IntPtr root, out string debug)
    {
        debug = "";
        try
        {
            if (root == IntPtr.Zero) return false;
            var el = AutomationElement.FromHandle(root);
            if (el == null) { debug = "<no root element>"; return false; }

            var cond = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button);
            var req = new CacheRequest();
            req.Add(AutomationElement.BoundingRectangleProperty);
            req.Add(AutomationElement.ClassNameProperty);
            req.TreeScope = TreeScope.Element | TreeScope.Descendants;

            // Пустой список кнопок означает не пустую панель, а неготовое дерево:
            // на панели всегда есть хотя бы часы. Такое случается, когда клик приходит
            // во время анимации автоскрытия.
            AutomationElementCollection buttons = null;
            int attempts = 0;
            for (; attempts < 3; attempts++)
            {
                if (attempts > 0) Thread.Sleep(70);
                using (req.Activate())
                    buttons = el.FindAll(TreeScope.Descendants, cond);
                if (buttons.Count > 0) break;
            }
            if (buttons == null || buttons.Count == 0)
            {
                debug = "<no buttons after " + attempts + " attempts>";
                return false;
            }

            var p = new System.Windows.Point(pt.x, pt.y);
            foreach (AutomationElement b in buttons)
            {
                System.Windows.Rect r;
                string cls;
                try
                {
                    r = (System.Windows.Rect)b.GetCachedPropertyValue(AutomationElement.BoundingRectangleProperty);
                    cls = b.Cached.ClassName ?? "";
                }
                catch { continue; }

                if (r.IsEmpty || r.Width <= 0 || r.Height <= 0 || r.Width > 100000 || r.X < -100000)
                    continue;

                if (r.Contains(p))
                {
                    debug = "button " + cls;
                    return false;
                }
            }

            debug = "empty (" + buttons.Count + " buttons)";
            return true;
        }
        catch (Exception ex)
        {
            debug = "<uia error: " + ex.GetType().Name + ">";
            return false;
        }
    }
}

internal static class Program
{
    private const string WindowClass = "TaskbarLockMenu.MessageWindow";

    private static IntPtr _hook;
    private static Native.HookProc _hookProc;   // держим ссылку, иначе GC съест делегат
    private static Native.WndProc _wndProc;
    private static Native.EnumWindowsProc _enumProc;
    private static IntPtr _hwnd;

    [STAThread]
    private static int Main(string[] args)
    {
        Native.SetProcessDpiAwarenessContext(Native.DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);

        if (args.Length > 0 && args[0] == "--probe") return Probe(args);
        if (args.Length > 0 && args[0] == "--tree") return Tree();
        if (args.Length > 0 && args[0] == "--watch") return Watch(args);
        if (args.Length > 0 && args[0] == "--stop") return StopRunningInstance();

        if (args.Length > 0 && args[0] == "--autohide")
        {
            Native.AttachConsole(-1);
            if (args.Length > 1 && args[1] == "on") AutoHide.Enabled = true;
            else if (args.Length > 1 && args[1] == "off") AutoHide.Enabled = false;
            Console.WriteLine("autohide=" + AutoHide.Enabled);
            File.WriteAllText(Path.Combine(Path.GetTempPath(), "tblm-autohide.txt"),
                AutoHide.Enabled.ToString(), Encoding.UTF8);
            return 0;
        }

        foreach (string a in args)
            if (a == "--log") Log.Enable();

        bool createdNew;
        using (var mutex = new Mutex(true, @"Local\TaskbarLockMenu.SingleInstance", out createdNew))
        {
            if (!createdNew) return 0; // уже работает

            if (Settings.FirstRun)
            {
                Settings.RunAtLogon = true;
                Settings.MarkInstalled();
            }

            CreateMessageWindow();

            // Хук живёт в отдельном потоке: его обработчик обязан отвечать за миллисекунды,
            // иначе Windows молча снимет хук. Вся медленная работа — в главном потоке.
            var hookThread = new Thread(HookThreadMain);
            hookThread.IsBackground = true;
            hookThread.Start();

            MessageLoop();
            return 0;
        }
    }

    // ---------- поток хука ----------

    private static void HookThreadMain()
    {
        _hookProc = HookCallback;
        _hook = Native.SetWindowsHookEx(Native.WH_MOUSE_LL, _hookProc,
            Native.GetModuleHandle(null), 0);
        Log.Write("hook installed: " + _hook.ToInt64() + " err=" + Marshal.GetLastWin32Error()
                  + " hwnd=" + _hwnd.ToInt64());

        Native.MSG msg;
        while (Native.GetMessage(out msg, IntPtr.Zero, 0, 0) > 0)
        {
            Native.TranslateMessage(ref msg);
            Native.DispatchMessage(ref msg);
        }

        if (_hook != IntPtr.Zero) Native.UnhookWindowsHookEx(_hook);
    }

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    // Клик НИЧЕМ не перехватывается — системное меню должно открыться как обычно.
    // Хук только сообщает главному потоку координаты.
    private static IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode == Native.HC_ACTION && wParam.ToInt32() == Native.WM_RBUTTONUP)
        {
            var data = (Native.MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(Native.MSLLHOOKSTRUCT));
            IntPtr root;
            if (Taskbar.IsOnTaskbar(data.pt, out root))
                Native.PostMessage(_hwnd, Native.WM_APP_RCLICK, (IntPtr)data.pt.x, (IntPtr)data.pt.y);
        }
        return Native.CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    // ---------- главный поток ----------

    private static void CreateMessageWindow()
    {
        _wndProc = WindowProc;
        var wc = new Native.WNDCLASSEX();
        wc.cbSize = (uint)Marshal.SizeOf(typeof(Native.WNDCLASSEX));
        wc.lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc);
        wc.hInstance = Native.GetModuleHandle(null);
        wc.lpszClassName = WindowClass;
        Native.RegisterClassEx(ref wc);

        const uint WS_POPUP = 0x80000000;
        const uint WS_EX_TOOLWINDOW = 0x00000080;
        _hwnd = Native.CreateWindowEx(WS_EX_TOOLWINDOW, WindowClass, "TaskbarLockMenu",
            WS_POPUP, -32000, -32000, 1, 1, IntPtr.Zero, IntPtr.Zero,
            Native.GetModuleHandle(null), IntPtr.Zero);
    }

    private static IntPtr WindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        switch (msg)
        {
            case Native.WM_APP_RCLICK:
                OnRightClick(new Native.POINT { x = wParam.ToInt32(), y = lParam.ToInt32() });
                return IntPtr.Zero;

            case Native.WM_APP_QUIT:
            case Native.WM_CLOSE:
                Native.DestroyWindow(hWnd);
                return IntPtr.Zero;

            case Native.WM_DESTROY:
                Native.PostQuitMessage(0);
                return IntPtr.Zero;
        }
        return Native.DefWindowProc(hWnd, msg, wParam, lParam);
    }

    private static void MessageLoop()
    {
        Native.MSG msg;
        while (Native.GetMessage(out msg, IntPtr.Zero, 0, 0) > 0)
        {
            Native.TranslateMessage(ref msg);
            Native.DispatchMessage(ref msg);
        }
    }

    private static void OnRightClick(Native.POINT pt)
    {
        IntPtr root;
        if (!Taskbar.IsOnTaskbar(pt, out root)) return;
        Log.Write("OnRightClick " + pt.x + "," + pt.y);

        // Системное меню открывается с задержкой — дожидаемся его появления,
        // чтобы узнать, где именно рисовать свой пункт.
        SysMenu menu = WaitForTaskbarMenu(root, 1200);
        if (menu == null)
        {
            Log.Write("  меню панели задач не опознано");
            return;
        }

        Log.Write("  меню панели задач: flyout=[" + menu.Flyout.left + "," + menu.Flyout.top + " "
                  + menu.Width + "x" + (menu.Flyout.bottom - menu.Flyout.top) + "] пунктов=" + menu.ItemCount
                  + " пункт=" + menu.ItemHeight + "px отступ текста=" + menu.TextInset);
        MenuWindow.Show(menu);
    }

    private static SysMenu WaitForTaskbarMenu(IntPtr taskbar, int timeoutMs)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            SysMenu m = FindTaskbarMenu(taskbar);
            if (m != null) return m;
            Thread.Sleep(30);
        }
        return null;
    }

    // Опознаём именно меню панели задач, а не список переходов и не меню Win+X.
    // Признака два, оба не зависят от языка интерфейса: ровно два пункта и то, что
    // кромка меню примыкает к внутреннему краю панели.
    private static SysMenu FindTaskbarMenu(IntPtr taskbar)
    {
        Native.RECT tb;
        if (taskbar == IntPtr.Zero || !Native.GetWindowRect(taskbar, out tb)) return null;

        SysMenu found = null;
        _enumProc = delegate(IntPtr h, IntPtr l)
        {
            if (!Native.IsWindowVisible(h)) return true;
            if (Taskbar.ClassOf(h) != SystemMenuClass) return true;

            Native.RECT wr;
            if (!Native.GetWindowRect(h, out wr)) return true;
            if (wr.right - wr.left <= 0 || wr.bottom - wr.top <= 0) return true;

            SysMenu m = Measure(h);
            if (m == null) return true;
            if (m.ItemCount != 2) return true;

            bool adjacent = Math.Abs(m.Flyout.bottom - tb.top) <= 8
                         || Math.Abs(m.Flyout.top - tb.bottom) <= 8;
            if (!adjacent) return true;

            found = m;
            return false;
        };
        Native.EnumWindows(_enumProc, IntPtr.Zero);
        return found;
    }

    // Снять с открытого меню его настоящую геометрию. Оконный прямоугольник для этого
    // не годится: в него входит поле под тень, поэтому меню визуально меньше окна.
    // Точные границы даёт элемент MenuFlyout в дереве UIA.
    private static SysMenu Measure(IntPtr popup)
    {
        try
        {
            var el = AutomationElement.FromHandle(popup);
            if (el == null) return null;

            var menuEl = el.FindFirst(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Menu));
            if (menuEl == null) return null;

            var items = menuEl.FindAll(TreeScope.Children,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.MenuItem));
            if (items.Count == 0) return null;

            var first = items[0];
            var textEl = first.FindFirst(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text));

            var m = new SysMenu();
            m.Popup = popup;
            m.ItemCount = items.Count;
            if (!ToRect(menuEl, out m.Flyout)) return null;
            if (!ToRect(first, out m.Item)) return null;
            if (textEl == null || !ToRect(textEl, out m.Text)) return null;
            return m;
        }
        catch
        {
            return null;
        }
    }

    private static bool ToRect(AutomationElement el, out Native.RECT rect)
    {
        rect = new Native.RECT();
        try
        {
            System.Windows.Rect r = el.Current.BoundingRectangle;
            if (r.IsEmpty || r.Width <= 0 || r.Height <= 0 || r.X < -100000) return false;
            rect.left = (int)Math.Round(r.X);
            rect.top = (int)Math.Round(r.Y);
            rect.right = (int)Math.Round(r.X + r.Width);
            rect.bottom = (int)Math.Round(r.Y + r.Height);
            return true;
        }
        catch { return false; }
    }

    // Диагностика: перечислить окна, которыми Windows могла нарисовать меню.
    // Пишется в журнал по каждому правому клику, поэтому не требует ловить момент.
    private static void LogMenuCandidates(Native.POINT pt)
    {
        Thread.Sleep(250);   // дать меню отрисоваться
        var names = new Dictionary<uint, string>();

        _enumProc = delegate(IntPtr h, IntPtr l)
        {
            if (!Native.IsWindowVisible(h)) return true;

            Native.RECT r;
            if (!Native.GetWindowRect(h, out r)) return true;

            int w = r.right - r.left, ht = r.bottom - r.top;
            if (w <= 0 || ht <= 0 || w > 1200 || ht > 1200) return true;   // меню небольшое

            // интересуют окна рядом с точкой клика
            bool near = pt.x >= r.left - 500 && pt.x <= r.right + 500
                     && pt.y >= r.top - 700 && pt.y <= r.bottom + 700;
            if (!near) return true;

            uint pid;
            Native.GetWindowPid(h, out pid);
            string pname;
            if (!names.TryGetValue(pid, out pname))
            {
                try { pname = Process.GetProcessById((int)pid).ProcessName; }
                catch { pname = "?"; }
                names[pid] = pname;
            }

            var title = new StringBuilder(128);
            Native.GetWindowText(h, title, title.Capacity);

            string cls = Taskbar.ClassOf(h);
            Native.RECT vis;
            string visText = "";
            if (Native.DwmGetWindowAttribute(h, Native.DWMWA_EXTENDED_FRAME_BOUNDS,
                    out vis, Marshal.SizeOf(typeof(Native.RECT))) == 0)
                visText = " видимый=[" + vis.left + "," + vis.top + " "
                        + (vis.right - vis.left) + "x" + (vis.bottom - vis.top) + "]";

            Log.Write(string.Format("  кандидат: class={0,-32} окно=[{1},{2} {3}x{4}]{5} proc={6} title=\"{7}\"",
                cls, r.left, r.top, w, ht, visText, pname, title));

            // У всплывашки XAML заглядываем внутрь: по её пунктам можно понять,
            // меню это панели задач или, скажем, список переходов приложения.
            if (cls == SystemMenuClass)
            {
                var tree = new StringBuilder();
                try { Walk(AutomationElement.FromHandle(h), 2, tree); }
                catch (Exception ex) { tree.AppendLine("    <uia error: " + ex.Message + ">"); }
                Log.Write("  содержимое всплывашки:" + Environment.NewLine + tree.ToString().TrimEnd());
            }
            return true;
        };
        Native.EnumWindows(_enumProc, IntPtr.Zero);
    }

    // Ждём появления окна системного меню панели задач.
    private static IntPtr WaitForSystemMenu(int timeoutMs)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            IntPtr found = FindSystemMenuWindow();
            if (found != IntPtr.Zero) return found;
            Thread.Sleep(20);
        }
        return IntPtr.Zero;
    }

    private static IntPtr FindSystemMenuWindow()
    {
        IntPtr result = IntPtr.Zero;
        _enumProc = delegate(IntPtr h, IntPtr l)
        {
            if (!Native.IsWindowVisible(h)) return true;
            string cls = Taskbar.ClassOf(h);
            if (cls == SystemMenuClass)
            {
                result = h;
                return false;
            }
            return true;
        };
        Native.EnumWindows(_enumProc, IntPtr.Zero);
        return result;
    }

    // Класс окна системного меню. Уточняется режимом --watch.
    private const string SystemMenuClass = "Xaml_WindowedPopupClass";

    // ---------- служебные режимы ----------

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string lpClassName, string lpWindowName);

    private static int StopRunningInstance()
    {
        IntPtr h = FindWindow(WindowClass, null);
        if (h == IntPtr.Zero) return 1;
        Native.PostMessage(h, Native.WM_APP_QUIT, IntPtr.Zero, IntPtr.Zero);
        return 0;
    }

    // Диагностика: следим за тем, какие окна верхнего уровня появляются на экране.
    // Нужна, чтобы узнать класс и положение окна системного меню панели задач,
    // а не угадывать их.
    private static int Watch(string[] args)
    {
        Native.AttachConsole(-1);
        int seconds = 20;
        if (args.Length > 1) int.TryParse(args[1], out seconds);

        var sb = new StringBuilder();
        var visible = new HashSet<long>();
        var names = new Dictionary<uint, string>();

        Action<bool> scan = delegate(bool record)
        {
            var current = new HashSet<long>();
            _enumProc = delegate(IntPtr h, IntPtr l)
            {
                if (!Native.IsWindowVisible(h)) return true;
                current.Add(h.ToInt64());
                if (record && !visible.Contains(h.ToInt64()))
                {
                    uint pid;
                    Native.GetWindowPid(h, out pid);
                    string pname;
                    if (!names.TryGetValue(pid, out pname))
                    {
                        try { pname = Process.GetProcessById((int)pid).ProcessName; }
                        catch { pname = "?"; }
                        names[pid] = pname;
                    }

                    Native.RECT r;
                    Native.GetWindowRect(h, out r);
                    var title = new StringBuilder(128);
                    Native.GetWindowText(h, title, title.Capacity);

                    sb.AppendLine(string.Format(
                        "{0}  ПОЯВИЛОСЬ  class={1,-42} rect=[{2},{3} {4}x{5}] proc={6} title=\"{7}\" owner={8}",
                        DateTime.Now.ToString("HH:mm:ss.fff"), Taskbar.ClassOf(h),
                        r.left, r.top, r.right - r.left, r.bottom - r.top, pname, title,
                        Taskbar.ClassOf(Native.GetWindow(h, Native.GW_OWNER))));
                }
                return true;
            };
            Native.EnumWindows(_enumProc, IntPtr.Zero);
            visible.Clear();
            foreach (long v in current) visible.Add(v);
        };

        scan(false);   // исходный снимок
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < seconds * 1000)
        {
            Thread.Sleep(25);
            scan(true);
        }

        if (sb.Length == 0) sb.AppendLine("новых окон не появилось");
        string outText = sb.ToString();
        Console.Write(outText);
        File.WriteAllText(Path.Combine(Path.GetTempPath(), "tblm-watch.txt"), outText, Encoding.UTF8);
        return 0;
    }

    // Диагностика: полное UIA-дерево панели задач с прямоугольниками элементов.
    private static int Tree()
    {
        Native.AttachConsole(-1);
        var sb = new StringBuilder();

        foreach (string cls in new[] { "Shell_TrayWnd", "Shell_SecondaryTrayWnd" })
        {
            IntPtr h = FindWindow(cls, null);
            if (h == IntPtr.Zero) continue;
            sb.AppendLine("=== " + cls + " (hwnd " + h.ToInt64() + ") ===");
            try { Walk(AutomationElement.FromHandle(h), 0, sb); }
            catch (Exception ex) { sb.AppendLine("  <error: " + ex.Message + ">"); }
        }

        string outText = sb.ToString();
        Console.Write(outText);
        File.WriteAllText(Path.Combine(Path.GetTempPath(), "tblm-tree.txt"), outText, Encoding.UTF8);
        return 0;
    }

    private static void Walk(AutomationElement el, int depth, StringBuilder sb)
    {
        if (el == null || depth > 8) return;
        string cls = "", name = "", ct = "";
        System.Windows.Rect r = System.Windows.Rect.Empty;
        try { cls = el.Current.ClassName ?? ""; } catch { }
        try { name = el.Current.Name ?? ""; } catch { }
        try { ct = el.Current.ControlType.ProgrammaticName; } catch { }
        try { r = el.Current.BoundingRectangle; } catch { }

        sb.AppendLine(string.Format("{0}{1,-42} name=\"{2}\" type={3} rect=[{4},{5} {6}x{7}]",
            new string(' ', depth * 2), cls, name, ct,
            (int)r.X, (int)r.Y, (int)r.Width, (int)r.Height));

        var walker = TreeWalker.RawViewWalker;
        AutomationElement child = null;
        try { child = walker.GetFirstChild(el); } catch { }
        while (child != null)
        {
            Walk(child, depth + 1, sb);
            try { child = walker.GetNextSibling(child); } catch { break; }
        }
    }

    // Диагностика: как классифицируются точки экрана.
    private static int Probe(string[] args)
    {
        Native.AttachConsole(-1);
        var sb = new StringBuilder();
        var points = new List<Native.POINT>();

        for (int i = 1; i + 1 < args.Length; i += 2)
            points.Add(new Native.POINT { x = int.Parse(args[i]), y = int.Parse(args[i + 1]) });

        foreach (var pt in points)
        {
            IntPtr root;
            bool onTb = Taskbar.IsOnTaskbar(pt, out root);
            string dbg;
            bool empty = Taskbar.IsEmptySpace(pt, root, out dbg);
            sb.AppendLine(string.Format("({0,5},{1,5})  onTaskbar={2,-5} root={3,-24} empty={4,-5} {5}",
                pt.x, pt.y, onTb, Taskbar.ClassOf(root), empty, dbg));
        }

        string outText = sb.ToString();
        Console.Write(outText);
        File.WriteAllText(Path.Combine(Path.GetTempPath(), "tblm-probe.txt"), outText, Encoding.UTF8);
        return 0;
    }
}
