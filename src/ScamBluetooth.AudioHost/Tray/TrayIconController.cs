using System.Runtime.InteropServices;

namespace ScamBluetooth.AudioHost.Tray;

/// <summary>
/// Lightweight native Win32 Shell_NotifyIconW tray controller so ScamBluetooth.AudioHost
/// runs headlessly in the user session without pulling in WinForms or WPF dependencies.
/// </summary>
public sealed class TrayIconController : IDisposable
{
    private const int WM_USER = 0x0400;
    private const int WM_TRAYICON = WM_USER + 42;
    private const int WM_DESTROY = 0x0002;
    private const int WM_RBUTTONUP = 0x0205;
    private const int WM_LBUTTONDBLCLK = 0x0203;

    private const uint NIM_ADD = 0x00000000;
    private const uint NIM_DELETE = 0x00000002;
    private const uint NIF_MESSAGE = 0x00000001;
    private const uint NIF_ICON = 0x00000002;
    private const uint NIF_TIP = 0x00000004;

    private const uint TPM_RETURNCMD = 0x0100;
    private const uint TPM_RIGHTBUTTON = 0x0002;

    private const int CMD_OPEN_UI = 1001;
    private const int CMD_STOP_AUDIO = 1002;
    private const int CMD_EXIT_HOST = 1003;

    private delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    private readonly Action _onOpenUi;
    private readonly Action _onStopAudio;
    private readonly Action _onExitHost;
    private WndProcDelegate? _wndProc;
    private IntPtr _hwnd;
    private Thread? _messageThread;
    private volatile bool _disposed;

    public TrayIconController(Action onOpenUi, Action onStopAudio, Action onExitHost)
    {
        _onOpenUi = onOpenUi;
        _onStopAudio = onStopAudio;
        _onExitHost = onExitHost;
    }

    public void Start()
    {
        if (_disposed || _messageThread is not null) return;

        _messageThread = new Thread(RunMessageLoop)
        {
            IsBackground = true,
            Name = "ScamBluetooth.TrayLoop"
        };
        _messageThread.SetApartmentState(ApartmentState.STA);
        _messageThread.Start();
    }

    private void RunMessageLoop()
    {
        try
        {
            _wndProc = WindowProc;
            var hInstance = GetModuleHandleW(null);
            var className = "ScamBluetoothTrayWindowClass";

            var wc = new WNDCLASSEXW
            {
                cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
                hInstance = hInstance,
                lpszClassName = className
            };
            RegisterClassExW(ref wc);

            _hwnd = CreateWindowExW(0, className, "ScamBluetooth.AudioHost", 0, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, hInstance, IntPtr.Zero);
            if (_hwnd == IntPtr.Zero) return;

            var nid = new NOTIFYICONDATAW
            {
                cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(),
                hWnd = _hwnd,
                uID = 1,
                uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP,
                uCallbackMessage = WM_TRAYICON,
                hIcon = LoadIconW(IntPtr.Zero, (IntPtr)32512), // IDI_APPLICATION
                szTip = "ScamBluetooth Audio-Engine (Aktiv)"
            };
            Shell_NotifyIconW(NIM_ADD, ref nid);

            while (!_disposed && GetMessageW(out var msg, IntPtr.Zero, 0, 0) > 0)
            {
                TranslateMessage(ref msg);
                DispatchMessageW(ref msg);
            }

            Shell_NotifyIconW(NIM_DELETE, ref nid);
            GC.KeepAlive(_wndProc);
        }
        catch
        {
            // Tray icon is convenience UI; failure must never terminate AudioHost
        }
    }

    private IntPtr WindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (msg == WM_TRAYICON)
            {
                int ev = unchecked((int)lParam.ToInt64());
                if (ev == WM_LBUTTONDBLCLK)
                {
                    InvokeSafely(_onOpenUi);
                }
                else if (ev == WM_RBUTTONUP)
                {
                    ShowContextMenu(hWnd);
                }
                return IntPtr.Zero;
            }
            if (msg == WM_DESTROY)
            {
                PostQuitMessage(0);
                return IntPtr.Zero;
            }
        }
        catch
        {
            // Never let managed exceptions cross native Win32 WndProc boundary
        }
        return DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    private void ShowContextMenu(IntPtr hWnd)
    {
        IntPtr menu = IntPtr.Zero;
        try
        {
            menu = CreatePopupMenu();
            if (menu == IntPtr.Zero) return;

            AppendMenuW(menu, 0, (UIntPtr)CMD_OPEN_UI, "ScamBluetooth öffnen");
            AppendMenuW(menu, 0, (UIntPtr)CMD_STOP_AUDIO, "Audio-Routing stoppen");
            AppendMenuW(menu, 0x0800, UIntPtr.Zero, null); // MF_SEPARATOR
            AppendMenuW(menu, 0, (UIntPtr)CMD_EXIT_HOST, "Hintergrunddienst beenden");

            GetCursorPos(out var pt);
            SetForegroundWindow(hWnd);
            uint selected = TrackPopupMenuEx(menu, TPM_RETURNCMD | TPM_RIGHTBUTTON, pt.X, pt.Y, hWnd, IntPtr.Zero);

            switch ((int)selected)
            {
                case CMD_OPEN_UI:
                    InvokeSafely(_onOpenUi);
                    break;
                case CMD_STOP_AUDIO:
                    InvokeSafely(_onStopAudio);
                    break;
                case CMD_EXIT_HOST:
                    InvokeSafely(_onExitHost);
                    break;
            }
        }
        catch
        {
            // Keep tray WndProc protected
        }
        finally
        {
            if (menu != IntPtr.Zero)
            {
                try { DestroyMenu(menu); } catch { }
            }
        }
    }

    private static void InvokeSafely(Action callback)
    {
        try
        {
            callback();
        }
        catch
        {
            // Callback failure must not crash Tray message thread
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_hwnd != IntPtr.Zero)
        {
            try { PostMessageW(_hwnd, WM_DESTROY, IntPtr.Zero, IntPtr.Zero); } catch { }
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEXW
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
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATAW
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public POINT pt;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string? lpModuleName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern ushort RegisterClassExW(ref WNDCLASSEXW lpwcx);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowExW(
        uint exStyle, string lpClassName, string lpWindowName, uint dwStyle,
        int x, int y, int nWidth, int nHeight, IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);

    [DllImport("user32.dll")]
    private static extern IntPtr DefWindowProcW(IntPtr hWnd, uint uMsg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern int GetMessageW(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(ref MSG lpMsg);

    [DllImport("user32.dll")]
    private static extern IntPtr DispatchMessageW(ref MSG lpMsg);

    [DllImport("user32.dll")]
    private static extern void PostQuitMessage(int nExitCode);

    [DllImport("user32.dll")]
    private static extern bool PostMessageW(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern IntPtr LoadIconW(IntPtr hInstance, IntPtr lpIconName);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIconW(uint dwMessage, ref NOTIFYICONDATAW lpData);

    [DllImport("user32.dll")]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool AppendMenuW(IntPtr hMenu, uint uFlags, UIntPtr uIDNewItem, string? lpNewItem);

    [DllImport("user32.dll")]
    private static extern bool DestroyMenu(IntPtr hMenu);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern uint TrackPopupMenuEx(IntPtr hMenu, uint uFlags, int x, int y, IntPtr hWnd, IntPtr lptpm);
}
