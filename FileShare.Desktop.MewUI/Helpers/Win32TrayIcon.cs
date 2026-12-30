using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading;
using Shyd.Prism.Localization;

namespace FileShare.Desktop.MewUI.Helpers;

/// <summary>
/// Windows 7 兼容的系统托盘实现（纯 Win32 Shell_NotifyIcon，不依赖 MewUI 的
/// Win32TrayIconBackend）。
/// <para>
/// MewUI 0.23 的 Win32TrayIconBackend 会直接 P/Invoke <c>user32!GetDpiForWindow</c> 与
/// <c>user32!GetSystemMetricsForDpi</c>，这两个 API 直到 Windows 10 1607 才提供，
/// 在 Windows 7 上会抛 EntryPointNotFoundException 导致启动崩溃。
/// 这里改用 Win7 就有的经典接口（<see cref="GetSystemMetrics"/> + NOTIFYICONDATAW V1 +
/// Shell_NotifyIconW 默认消息版本），同时支持任务栏重建（Explorer 重启）后自动恢复图标。
/// </para>
/// <para>
/// 托盘窗口和消息循环放在独立的后台 STA 线程上，不占用/不影响 MewUI 的 UI 消息循环；
/// 菜单动作通过回调回到 <see cref="Services.IAppHost"/> 投递到 UI 线程。
/// </para>
/// </summary>
internal sealed partial class Win32TrayIcon : IDisposable
{
    private const uint WM_NULL = 0x0000;
    private const uint WM_CLOSE = 0x0010;
    private const uint WM_DESTROY = 0x0002;
    private const uint WM_CONTEXTMENU = 0x007B;
    private const uint WM_LBUTTONUP = 0x0202;
    private const uint WM_LBUTTONDBLCLK = 0x0203;
    private const uint WM_RBUTTONUP = 0x0205;
    private const uint WM_APP = 0x8000;
    private const uint WM_TRAY_CALLBACK = WM_APP + 1;
    private const uint NIN_SELECT = 0x0400;
    private const uint NIN_KEYSELECT = 0x0401;

    private const uint NIM_ADD = 0x0000;
    private const uint NIM_DELETE = 0x0002;
    private const uint NIF_MESSAGE = 0x01;
    private const uint NIF_ICON = 0x02;
    private const uint NIF_TIP = 0x04;
    private const uint ICON_ID = 1;
    private const int GWLP_USERDATA = -21;
    private const int SM_CXSMICON = 49;
    private const int IDI_APPLICATION = 32512;
    private const int ERROR_CLASS_ALREADY_EXISTS = 1410;

    private const uint MF_STRING = 0x0000;
    private const uint MF_SEPARATOR = 0x0800;
    private const uint TPM_RIGHTBUTTON = 0x0002;
    private const uint TPM_RETURNCMD = 0x0100;
    private const uint TPM_NONOTIFY = 0x0080;

    private const uint CMD_SHOW = 1;
    private const uint CMD_HIDE = 2;
    private const uint CMD_EXIT = 3;

    private const string WindowClassName = "FileShareMewUITrayWindow";
    private const int TipCapacity = 128;

    private static readonly Lock ClassGate = new();
    private static bool s_classRegistered;
    private static WndProcDelegate? s_wndProc;

    private readonly Action _showAction;
    private readonly Action _hideAction;
    private readonly Action _exitAction;
    private readonly string _toolTip;
    private readonly Lock _gate = new();
    private readonly ManualResetEventSlim _ready = new(false);

    private Thread? _thread;
    private GCHandle _self;
    private nint _hwnd;
    private nint _icon;
    private bool _ownsIcon;
    private bool _visible;
    private bool _iconAdded;
    private bool _disposed;
    private uint _taskbarCreatedMessage;
    private Exception? _startError;

    public Win32TrayIcon(Action showAction, Action hideAction, Action exitAction, string toolTip)
    {
        _showAction = showAction ?? throw new ArgumentNullException(nameof(showAction));
        _hideAction = hideAction ?? throw new ArgumentNullException(nameof(hideAction));
        _exitAction = exitAction ?? throw new ArgumentNullException(nameof(exitAction));
        _toolTip = string.IsNullOrEmpty(toolTip) ? "FileShare" : toolTip;

        _thread = new Thread(TrayThreadMain)
        {
            IsBackground = true,
            Name = "FileShare.Win32Tray"
        };
        try
        {
            if (OperatingSystem.IsWindows())
            {
                _thread.SetApartmentState(ApartmentState.STA);
            }
        }
        catch (Exception)
        {
            // 个别环境不允许设置 ApartmentState：托盘仍可工作
        }

        _thread.Start();
        if (!_ready.Wait(3000))
        {
            Dispose();
            throw new TimeoutException("创建 Win32 托盘窗口超时");
        }

        if (_startError is not null)
        {
            Dispose();
            throw new InvalidOperationException("创建 Win32 托盘窗口失败", _startError);
        }

        if (_hwnd == 0)
        {
            Dispose();
            throw new InvalidOperationException("创建 Win32 托盘窗口失败");
        }
    }

    /// <summary>显示或隐藏托盘图标；返回最终是否处于可见状态。</summary>
    public bool SetVisible(bool visible)
    {
        lock (_gate)
        {
            if (_disposed || _hwnd == 0)
            {
                return false;
            }

            if (visible)
            {
                _visible = true;
                if (!_iconAdded)
                {
                    _iconAdded = AddIconCore();
                }

                return _iconAdded;
            }

            _visible = false;
            if (_iconAdded)
            {
                NotifyDeleteCore();
                _iconAdded = false;
            }

            return true;
        }
    }

    private void TrayThreadMain()
    {
        try
        {
            nint hInstance = GetModuleHandleW(null);
            EnsureWindowClass(hInstance);
            _taskbarCreatedMessage = RegisterWindowMessageW("TaskbarCreated");

            // 顶层但不可见的窗口：能收到 Explorer 重启后的 TaskbarCreated 广播；
            // 不能用 HWND_MESSAGE（message-only 窗口收不到广播）。
            nint hwnd = CreateWindowExW(
                0,
                WindowClassName,
                WindowClassName,
                0,
                0, 0, 0, 0,
                nint.Zero,
                nint.Zero,
                hInstance,
                nint.Zero);
            if (hwnd == 0)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateWindowExW 失败");
            }

            _self = GCHandle.Alloc(this);
            SetWindowLongPtr(hwnd, GWLP_USERDATA, GCHandle.ToIntPtr(_self));
            _hwnd = hwnd;

            LoadIcon();

            _ready.Set();

            while (GetMessageW(out var msg, nint.Zero, 0, 0) > 0)
            {
                TranslateMessage(ref msg);
                DispatchMessageW(ref msg);
            }
        }
        catch (Exception ex)
        {
            _startError = ex;
        }
        finally
        {
            _ready.Set();
        }
    }

    private static void EnsureWindowClass(nint hInstance)
    {
        lock (ClassGate)
        {
            if (s_classRegistered)
            {
                return;
            }

            s_wndProc = StaticWndProc;
            nint classNamePointer = Marshal.StringToCoTaskMemUni(WindowClassName);
            try
            {
                var wndClass = new WNDCLASSEXW
                {
                    cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
                    style = 0,
                    lpfnWndProc = Marshal.GetFunctionPointerForDelegate(s_wndProc),
                    cbClsExtra = 0,
                    cbWndExtra = 0,
                    hInstance = hInstance,
                    hIcon = nint.Zero,
                    hCursor = nint.Zero,
                    hbrBackground = nint.Zero,
                    lpszMenuName = nint.Zero,
                    lpszClassName = classNamePointer,
                    hIconSm = nint.Zero
                };

                if (RegisterClassExW(ref wndClass) == 0)
                {
                    int err = Marshal.GetLastWin32Error();
                    if (err != ERROR_CLASS_ALREADY_EXISTS)
                    {
                        throw new Win32Exception(err, "RegisterClassExW 失败");
                    }
                }
            }
            finally
            {
                Marshal.FreeCoTaskMem(classNamePointer);
            }

            s_classRegistered = true;
        }
    }

    private void LoadIcon()
    {
        string? processPath = Environment.ProcessPath;
        if (!string.IsNullOrEmpty(processPath))
        {
            try
            {
                if (ExtractIconExW(processPath, 0, out nint large, out nint small, 1) > 0)
                {
                    if (small != 0)
                    {
                        _icon = small;
                        _ownsIcon = true;
                        if (large != 0)
                        {
                            DestroyIcon(large);
                        }

                        return;
                    }

                    if (large != 0)
                    {
                        _icon = large;
                        _ownsIcon = true;
                        return;
                    }
                }
            }
            catch (Exception)
            {
                // 继续用系统默认图标兜底
            }
        }

        _icon = LoadIconW(nint.Zero, (nint)IDI_APPLICATION);
        _ownsIcon = false;
    }

    private bool AddIconCore()
    {
        if (_hwnd == 0 || _icon == 0)
        {
            return false;
        }

        var data = new NOTIFYICONDATAW
        {
            cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(),
            hWnd = _hwnd,
            uID = ICON_ID,
            // 只使用 Win7 就支持的经典字段；不调用 NIM_SETVERSION，避免各版本消息协议差异
            uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP,
            uCallbackMessage = WM_TRAY_CALLBACK,
            hIcon = _icon
        };
        data.SetTip(Truncate(_toolTip, TipCapacity - 1));

        return Shell_NotifyIconW(NIM_ADD, ref data);
    }

    private void NotifyDeleteCore()
    {
        if (_hwnd == 0)
        {
            return;
        }

        var data = new NOTIFYICONDATAW
        {
            cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(),
            hWnd = _hwnd,
            uID = ICON_ID
        };
        _ = Shell_NotifyIconW(NIM_DELETE, ref data);
    }

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..maxLength];

    private static nint StaticWndProc(nint hwnd, uint msg, nint wParam, nint lParam)
    {
        try
        {
            nint data = GetWindowLongPtr(hwnd, GWLP_USERDATA);
            if (data != nint.Zero)
            {
                var target = GCHandle.FromIntPtr(data).Target as Win32TrayIcon;
                if (target is not null)
                {
                    return target.HandleMessage(hwnd, msg, wParam, lParam);
                }
            }
        }
        catch (Exception)
        {
            // WndProc 内绝不能把托管异常抛过原生边界
        }

        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    private nint HandleMessage(nint hwnd, uint msg, nint wParam, nint lParam)
    {
        if (msg == WM_TRAY_CALLBACK)
        {
            uint mouseMessage = (uint)(lParam.ToInt64() & 0xFFFF);
            switch (mouseMessage)
            {
                case WM_LBUTTONUP:
                case WM_LBUTTONDBLCLK:
                case NIN_SELECT:
                case NIN_KEYSELECT:
                    InvokeSafely(_showAction);
                    return nint.Zero;

                case WM_RBUTTONUP:
                case WM_CONTEXTMENU:
                    ShowContextMenu(hwnd);
                    return nint.Zero;

                default:
                    return nint.Zero;
            }
        }

        if (_taskbarCreatedMessage != 0 && msg == _taskbarCreatedMessage)
        {
            // Explorer 重启后图标会消失，需要重新添加
            lock (_gate)
            {
                if (!_disposed && _visible && !_iconAdded)
                {
                    _iconAdded = AddIconCore();
                }
            }

            return nint.Zero;
        }

        if (msg == WM_CLOSE)
        {
            _ = DestroyWindow(hwnd);
            return nint.Zero;
        }

        if (msg == WM_DESTROY)
        {
            PostQuitMessage(0);
            return nint.Zero;
        }

        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    private void ShowContextMenu(nint hwnd)
    {
        nint menu = CreatePopupMenu();
        if (menu == nint.Zero)
        {
            return;
        }

        try
        {
            AppendMenuW(menu, MF_STRING, CMD_SHOW, Loc.Get("显示主窗口"));
            AppendMenuW(menu, MF_STRING, CMD_HIDE, Loc.Get("隐藏到托盘"));
            AppendMenuW(menu, MF_SEPARATOR, 0, null);
            AppendMenuW(menu, MF_STRING, CMD_EXIT, Loc.Get("退出"));

            GetCursorPos(out POINT pt);
            // 不先设前台，点击菜单外部时菜单可能不会自动关闭
            SetForegroundWindow(hwnd);
            int command = TrackPopupMenuEx(
                menu,
                TPM_RIGHTBUTTON | TPM_RETURNCMD | TPM_NONOTIFY,
                pt.X,
                pt.Y,
                hwnd,
                nint.Zero);
            PostMessageW(hwnd, WM_NULL, nint.Zero, nint.Zero);

            switch ((uint)command)
            {
                case CMD_SHOW:
                    InvokeSafely(_showAction);
                    break;
                case CMD_HIDE:
                    InvokeSafely(_hideAction);
                    break;
                case CMD_EXIT:
                    InvokeSafely(_exitAction);
                    break;
            }
        }
        finally
        {
            DestroyMenu(menu);
        }
    }

    private static void InvokeSafely(Action action)
    {
        try
        {
            action();
        }
        catch (Exception)
        {
            // 托盘回调异常不应打崩托盘线程
        }
    }

    public void Dispose()
    {
        Thread? thread;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _visible = false;
            if (_iconAdded)
            {
                NotifyDeleteCore();
                _iconAdded = false;
            }

            if (_hwnd != 0)
            {
                PostMessageW(_hwnd, WM_CLOSE, nint.Zero, nint.Zero);
            }

            thread = _thread;
        }

        bool exited = true;
        if (thread is not null && thread.IsAlive && thread != Thread.CurrentThread)
        {
            exited = thread.Join(1500);
        }

        lock (_gate)
        {
            // 托盘线程未退出时不释放 GCHandle，避免 WndProc 再访问到已释放的句柄
            if (exited)
            {
                if (_self.IsAllocated)
                {
                    _self.Free();
                }

                if (_icon != 0 && _ownsIcon)
                {
                    DestroyIcon(_icon);
                }

                _icon = nint.Zero;
                _ownsIcon = false;
                _hwnd = nint.Zero;
                _thread = null;
            }
        }

        if (exited)
        {
            try
            {
                _ready.Dispose();
            }
            catch (Exception)
            {
                // 忽略重复释放
            }
        }
    }

    // ---------------- Win32 interop ----------------

    private delegate nint WndProcDelegate(nint hwnd, uint msg, nint wParam, nint lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEXW
    {
        public uint cbSize;
        public uint style;
        public nint lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public nint hInstance;
        public nint hIcon;
        public nint hCursor;
        public nint hbrBackground;
        public nint lpszMenuName;
        public nint lpszClassName;
        public nint hIconSm;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private unsafe struct NOTIFYICONDATAW
    {
        public uint cbSize;
        public nint hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public nint hIcon;
        public fixed char szTip[TipCapacity];

        public void SetTip(string value)
        {
            fixed (char* tip = szTip)
            {
                int length = Math.Min(value.Length, TipCapacity - 1);
                for (int i = 0; i < length; i++)
                {
                    tip[i] = value[i];
                }
                tip[length] = '\0';
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public nint hwnd;
        public uint message;
        public nint wParam;
        public nint lParam;
        public uint time;
        public POINT pt;
        public uint lPrivate;
    }

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint GetModuleHandleW(string? lpModuleName);

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial ushort RegisterClassExW(ref WNDCLASSEXW lpwcx);

    [LibraryImport("user32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateWindowExW(
        uint dwExStyle,
        string lpClassName,
        string lpWindowName,
        uint dwStyle,
        int x,
        int y,
        int nWidth,
        int nHeight,
        nint hWndParent,
        nint hMenu,
        nint hInstance,
        nint lpParam);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyWindow(nint hWnd);

    [LibraryImport("user32.dll")]
    private static partial nint DefWindowProcW(nint hWnd, uint msg, nint wParam, nint lParam);

    // 32 位 user32.dll 并不导出 SetWindowLongPtrW / GetWindowLongPtrW（它们只是 64 位下的宏名），
    // 在 win-x86 上直接 P/Invoke 会抛 EntryPointNotFoundException；按进程位数选择真正存在的导出。
    private static nint GetWindowLongPtr(nint hWnd, int nIndex) =>
        IntPtr.Size == 8
            ? GetWindowLongPtrW(hWnd, nIndex)
            : GetWindowLongW(hWnd, nIndex);

    private static nint SetWindowLongPtr(nint hWnd, int nIndex, nint dwNewLong) =>
        IntPtr.Size == 8
            ? SetWindowLongPtrW(hWnd, nIndex, dwNewLong)
            : SetWindowLongW(hWnd, nIndex, (int)dwNewLong);

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static partial nint GetWindowLongPtrW(nint hWnd, int nIndex);

    [LibraryImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static partial nint SetWindowLongPtrW(nint hWnd, int nIndex, nint dwNewLong);

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static partial int GetWindowLongW(nint hWnd, int nIndex);

    [LibraryImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static partial int SetWindowLongW(nint hWnd, int nIndex, int dwNewLong);

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint RegisterWindowMessageW(string lpString);

    [LibraryImport("user32.dll")]
    private static partial int GetMessageW(out MSG lpMsg, nint hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool TranslateMessage(ref MSG lpMsg);

    [LibraryImport("user32.dll")]
    private static partial nint DispatchMessageW(ref MSG lpMsg);

    [LibraryImport("user32.dll")]
    private static partial void PostQuitMessage(int nExitCode);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PostMessageW(nint hWnd, uint msg, nint wParam, nint lParam);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(nint hWnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetCursorPos(out POINT lpPoint);

    [LibraryImport("user32.dll")]
    private static partial int GetSystemMetrics(int nIndex);

    [LibraryImport("user32.dll")]
    private static partial nint LoadIconW(nint hInstance, nint lpIconName);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyIcon(nint hIcon);

    [LibraryImport("user32.dll")]
    private static partial nint CreatePopupMenu();

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AppendMenuW(nint hMenu, uint uFlags, nuint uIDNewItem, string? lpNewItem);

    [LibraryImport("user32.dll")]
    private static partial int TrackPopupMenuEx(
        nint hMenu,
        uint uFlags,
        int x,
        int y,
        nint hwnd,
        nint lptpm);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyMenu(nint hMenu);

    [LibraryImport("shell32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool Shell_NotifyIconW(uint dwMessage, ref NOTIFYICONDATAW lpData);

    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint ExtractIconExW(
        string lpszFile,
        int nIconIndex,
        out nint phiconLarge,
        out nint phiconSmall,
        uint nIcons);
}