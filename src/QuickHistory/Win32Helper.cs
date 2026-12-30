using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Accessibility;

namespace HisQuickHistory
{
    public class ControlInfo
    {
        public IntPtr Hwnd;
        public IntPtr ParentHwnd;
        public string ControlName;
        public string Text;
        public string ClassName;
        public int CtrlId;
        public bool Visible;
        public bool Enabled;
        public Win32Helper.RECT Rect;
    }

    public class HisTabItem
    {
        public int Index;
        public string Name;
        public int Role;
        public Win32Helper.RECT Rect;
        public bool IsActive;
    }

    public static class Win32Helper
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;

            public int Width { get { return Right - Left; } }
            public int Height { get { return Bottom - Top; } }

            public Rectangle ToRectangle()
            {
                return new Rectangle(Left, Top, Width, Height);
            }

            public bool IntersectsWith(RECT other)
            {
                return Left < other.Right && Right > other.Left && Top < other.Bottom && Bottom > other.Top;
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct SIZE
        {
            public int cx;
            public int cy;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        public struct BLENDFUNCTION
        {
            public byte BlendOp;
            public byte BlendFlags;
            public byte SourceConstantAlpha;
            public byte AlphaFormat;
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

        [StructLayout(LayoutKind.Sequential)]
        public struct GUITHREADINFO
        {
            public int cbSize;
            public uint flags;
            public IntPtr hwndActive;
            public IntPtr hwndFocus;
            public IntPtr hwndCapture;
            public IntPtr hwndMenuOwner;
            public IntPtr hwndMoveSize;
            public IntPtr hwndCaret;
            public RECT rcCaret;
        }

        public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
        public delegate void WinEventDelegate(IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime);

        public const uint PM_NOREMOVE = 0x0000;
        public const uint WM_NULL = 0x0000;
        public const uint WM_SETTEXT = 0x000C;
        public const uint WM_GETTEXT = 0x000D;
        public const uint WM_GETTEXTLENGTH = 0x000E;
        public const uint WM_CLOSE = 0x0010;
        public const uint WM_QUIT = 0x0012;
        public const uint WM_KEYDOWN = 0x0100;
        public const uint WM_KEYUP = 0x0101;
        public const uint WM_LBUTTONDOWN = 0x0201;
        public const uint WM_LBUTTONUP = 0x0202;
        public const uint WM_MOUSEWHEEL = 0x020A;
        public const uint BM_CLICK = 0x00F5;
        public const int VK_RETURN = 0x0D;
        public const uint GA_ROOT = 2;
        public const uint GW_HWNDPREV = 3;
        public const uint SMTO_BLOCK = 0x0001;
        public const uint SMTO_ABORTIFHUNG = 0x0002;
        public const int GWL_EXSTYLE = -20;
        public const int WS_EX_TOOLWINDOW = 0x00000080;
        public const int WS_EX_LAYERED = 0x00080000;
        public const int WS_EX_NOACTIVATE = 0x08000000;
        public const uint LWA_ALPHA = 0x00000002;
        public const byte AC_SRC_OVER = 0x00;
        public const byte AC_SRC_ALPHA = 0x01;
        public const uint ULW_ALPHA = 0x00000002;
        public const uint SWP_NOSIZE = 0x0001;
        public const uint SWP_NOMOVE = 0x0002;
        public const uint SWP_NOZORDER = 0x0004;
        public const uint SWP_NOACTIVATE = 0x0010;
        public const uint SWP_SHOWWINDOW = 0x0040;
        public const uint SWP_HIDEWINDOW = 0x0080;
        public const int SW_HIDE = 0;
        public const int SW_SHOWNOACTIVATE = 4;
        public const uint EVENT_OBJECT_SHOW = 0x8002;
        public const uint WINEVENT_OUTOFCONTEXT = 0x0000;
        public const uint PROCESS_VM_OPERATION = 0x0008;
        public const uint PROCESS_VM_READ = 0x0010;
        public const uint PROCESS_VM_WRITE = 0x0020;
        public const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
        public const uint GUI_INMENUMODE = 0x00000004;
        public const uint STILL_ACTIVE = 259;
        public const uint MEM_COMMIT = 0x1000;
        public const uint MEM_RELEASE = 0x8000;
        public const uint PAGE_READWRITE = 0x04;
        public const uint OBJID_CLIENT = 0xFFFFFFFCu;
        public const int ROLE_SYSTEM_PAGETAB = 37;
        public const int STATE_SYSTEM_CHECKED = 0x00000010;
        public const int STATE_SYSTEM_SELECTED = 0x00000002;
        public const uint MB_OK = 0x00000000;
        public const uint MB_ICONINFORMATION = 0x00000040;
        public const uint MB_TOPMOST = 0x00040000;
        public const uint MB_SETFOREGROUND = 0x00010000;
        public const uint MONITOR_DEFAULTTONEAREST = 2;
        public const int MDT_EFFECTIVE_DPI = 0;
        public const int VK_LBUTTON = 0x01;
        public const int VK_RBUTTON = 0x02;
        public const int VK_ESCAPE = 0x1B;

        public static readonly IntPtr HWND_BROADCAST = (IntPtr)0xFFFF;
        public static readonly IntPtr HWND_TOPMOST = (IntPtr)(-1);
        public static readonly Guid IID_IAccessible = new Guid("618736E0-3C3D-11CF-810C-00AA00389B71");
        public static readonly uint WM_GETCONTROLNAME = RegisterWindowMessage("WM_GETCONTROLNAME");
        public static readonly uint WM_SHOW_EXISTING_INSTANCE = RegisterWindowMessage("WM_HISQUICKHISTORY_SHOW_EXISTING");

        private static readonly ConcurrentDictionary<int, bool> _hisPidCache = new ConcurrentDictionary<int, bool>();
        private static readonly ConcurrentDictionary<int, RemoteBufferEntry> _remoteBuffers = new ConcurrentDictionary<int, RemoteBufferEntry>();
        private static readonly int _currentPid = Process.GetCurrentProcess().Id;

        private class RemoteBufferEntry
        {
            public readonly object SyncRoot = new object();
            public int Pid;
            public IntPtr ProcessHandle;
            public IntPtr RemoteBuffer;
            public bool Tainted;
        }

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        public static extern uint RegisterWindowMessage(string lpString);

        [DllImport("user32.dll")]
        public static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll")]
        public static extern bool EnumChildWindows(IntPtr hWndParent, EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll")]
        public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll")]
        public static extern bool IsWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool IsWindowEnabled(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern IntPtr GetParent(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern IntPtr GetAncestor(IntPtr hWnd, uint gaFlags);

        [DllImport("user32.dll")]
        public static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

        [DllImport("user32.dll")]
        public static extern int GetDlgCtrlID(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll")]
        public static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll")]
        public static extern bool ScreenToClient(IntPtr hWnd, ref POINT lpPoint);

        [DllImport("user32.dll")]
        public static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        public static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool PeekMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax, uint wRemoveMsg);

        [DllImport("user32.dll")]
        public static extern int GetMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

        [DllImport("user32.dll")]
        public static extern bool TranslateMessage(ref MSG lpMsg);

        [DllImport("user32.dll")]
        public static extern IntPtr DispatchMessage(ref MSG lpMsg);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool PostThreadMessage(uint idThread, uint Msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool GetGUIThreadInfo(uint idThread, ref GUITHREADINFO lpgui);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool SetLayeredWindowAttributes(IntPtr hWnd, uint crKey, byte bAlpha, uint dwFlags);

        [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
        public static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref POINT pptDst, ref SIZE psize, IntPtr hdcSrc, ref POINT pptSrc, uint crKey, ref BLENDFUNCTION pblend, uint dwFlags);

        [DllImport("user32.dll")]
        public static extern IntPtr GetDC(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

        [DllImport("gdi32.dll", SetLastError = true)]
        public static extern IntPtr CreateCompatibleDC(IntPtr hDC);

        [DllImport("gdi32.dll", SetLastError = true)]
        public static extern bool DeleteDC(IntPtr hdc);

        [DllImport("gdi32.dll")]
        public static extern IntPtr SelectObject(IntPtr hDC, IntPtr hObject);

        [DllImport("gdi32.dll", SetLastError = true)]
        public static extern bool DeleteObject(IntPtr hObject);

        [DllImport("user32.dll")]
        public static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr hmodWinEventProc, WinEventDelegate lpfnWinEventProc, uint idProcess, uint idThread, uint dwFlags);

        [DllImport("user32.dll")]
        public static extern bool UnhookWinEvent(IntPtr hWinEventHook);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam, uint fuFlags, uint uTimeout, out IntPtr lpdwResult);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint Msg, IntPtr wParam, StringBuilder lParam, uint fuFlags, uint uTimeout, out IntPtr lpdwResult);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint Msg, IntPtr wParam, string lParam, uint fuFlags, uint uTimeout, out IntPtr lpdwResult);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll")]
        public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int MessageBox(IntPtr hWnd, string text, string caption, uint type);

        [DllImport("kernel32.dll")]
        public static extern uint GetCurrentThreadId();

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr VirtualAllocEx(IntPtr hProcess, IntPtr lpAddress, uint dwSize, uint flAllocationType, uint flProtect);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool VirtualFreeEx(IntPtr hProcess, IntPtr lpAddress, uint dwSize, uint dwFreeType);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool ReadProcessMemory(IntPtr hProcess, IntPtr lpBaseAddress, byte[] lpBuffer, int nSize, out int lpNumberOfBytesRead);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool CloseHandle(IntPtr hObject);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool QueryFullProcessImageName(IntPtr hProcess, uint dwFlags, StringBuilder lpExeName, ref uint lpdwSize);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool GetExitCodeProcess(IntPtr hProcess, out uint lpExitCode);

        [DllImport("oleacc.dll")]
        public static extern int AccessibleObjectFromWindow(IntPtr hwnd, uint dwObjectID, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object ppvObject);

        [DllImport("user32.dll")]
        public static extern bool SetCursorPos(int X, int Y);

        [DllImport("user32.dll")]
        public static extern bool GetCursorPos(out POINT lpPoint);

        [DllImport("user32.dll")]
        public static extern void mouse_event(uint dwFlags, int dx, int dy, uint dwData, UIntPtr dwExtraInfo);

        [DllImport("user32.dll")]
        public static extern bool SetProcessDpiAwarenessContext(IntPtr value);

        [DllImport("user32.dll")]
        public static extern bool SetProcessDPIAware();

        [DllImport("user32.dll")]
        public static extern uint GetDpiForSystem();

        [DllImport("user32.dll")]
        public static extern uint GetDpiForWindow(IntPtr hwnd);

        [DllImport("user32.dll")]
        public static extern IntPtr GetWindowDpiAwarenessContext(IntPtr hwnd);

        [DllImport("user32.dll")]
        public static extern int GetAwarenessFromDpiAwarenessContext(IntPtr value);

        [DllImport("user32.dll")]
        public static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

        [DllImport("shcore.dll")]
        public static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

        [DllImport("user32.dll")]
        public static extern short GetAsyncKeyState(int vKey);

        public static void EnablePerMonitorDpiAwareness()
        {
            try
            {
                // DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = -4
                if (SetProcessDpiAwarenessContext(new IntPtr(-4)))
                    return;
            }
            catch { }
            try
            {
                // DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE = -3
                if (SetProcessDpiAwarenessContext(new IntPtr(-3)))
                    return;
            }
            catch { }
            try
            {
                SetProcessDPIAware();
            }
            catch { }
        }

        public static float GetMonitorDpiForWindow(IntPtr hwnd)
        {
            try
            {
                if (hwnd != IntPtr.Zero && IsWindow(hwnd))
                {
                    IntPtr hMon = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
                    if (hMon != IntPtr.Zero)
                    {
                        uint dpiX, dpiY;
                        if (GetDpiForMonitor(hMon, MDT_EFFECTIVE_DPI, out dpiX, out dpiY) == 0 && dpiX >= 72 && dpiX <= 480)
                            return (float)dpiX;
                    }
                }
            }
            catch { }
            try
            {
                uint sysDpi = GetDpiForSystem();
                if (sysDpi >= 72 && sysDpi <= 480)
                    return (float)sysDpi;
            }
            catch { }
            return 96f;
        }

        public static float GetDpiScaleForWindow(IntPtr hwnd)
        {
            return GetMonitorDpiForWindow(hwnd) / 96f;
        }

        public static float GetSystemDpiScale()
        {
            try
            {
                uint sysDpi = GetDpiForSystem();
                if (sysDpi >= 72 && sysDpi <= 480)
                    return sysDpi / 96f;
            }
            catch { }
            return 1f;
        }

        public static float GetTargetWindowCoordinateScale(IntPtr targetHwnd)
        {
            if (targetHwnd == IntPtr.Zero || !IsWindow(targetHwnd))
                return 1f;
            try
            {
                IntPtr ctx = GetWindowDpiAwarenessContext(targetHwnd);
                int awareness = GetAwarenessFromDpiAwarenessContext(ctx);
                // DPI_AWARENESS_UNAWARE == 0 (e.g. eHospital): MSAA accLocation & PostMessage lParam use 96-DPI logical coords
                if (awareness == 0)
                {
                    float scale = GetDpiScaleForWindow(targetHwnd);
                    return scale > 0.1f ? scale : 1f;
                }
            }
            catch { }
            return 1f;
        }

        public static void EnsureGuiThread()
        {
            MSG msg;
            PeekMessage(out msg, IntPtr.Zero, 0, 0, PM_NOREMOVE);
        }

        public static bool ApplyLayeredBitmap(IntPtr hwnd, Bitmap argbBitmap, Point screenLocation)
        {
            if (hwnd == IntPtr.Zero || argbBitmap == null || !IsWindow(hwnd))
                return false;

            IntPtr screenDc = IntPtr.Zero;
            IntPtr memDc = IntPtr.Zero;
            IntPtr hBitmap = IntPtr.Zero;
            IntPtr oldBitmap = IntPtr.Zero;
            try
            {
                screenDc = GetDC(IntPtr.Zero);
                memDc = CreateCompatibleDC(screenDc);
                hBitmap = argbBitmap.GetHbitmap(Color.FromArgb(0));
                oldBitmap = SelectObject(memDc, hBitmap);

                SIZE size = new SIZE { cx = argbBitmap.Width, cy = argbBitmap.Height };
                POINT ptSrc = new POINT { X = 0, Y = 0 };
                POINT ptDst = new POINT { X = screenLocation.X, Y = screenLocation.Y };
                BLENDFUNCTION blend = new BLENDFUNCTION
                {
                    BlendOp = AC_SRC_OVER,
                    BlendFlags = 0,
                    SourceConstantAlpha = 255,
                    AlphaFormat = AC_SRC_ALPHA
                };

                return UpdateLayeredWindow(hwnd, screenDc, ref ptDst, ref size, memDc, ref ptSrc, 0, ref blend, ULW_ALPHA);
            }
            catch
            {
                return false;
            }
            finally
            {
                if (oldBitmap != IntPtr.Zero && memDc != IntPtr.Zero)
                    SelectObject(memDc, oldBitmap);
                if (hBitmap != IntPtr.Zero)
                    DeleteObject(hBitmap);
                if (memDc != IntPtr.Zero)
                    DeleteDC(memDc);
                if (screenDc != IntPtr.Zero)
                    ReleaseDC(IntPtr.Zero, screenDc);
            }
        }

        public static string GetProcessImagePathFast(int pid)
        {
            if (pid <= 0) return "";
            IntPtr hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (hProc == IntPtr.Zero) return "";
            try
            {
                StringBuilder sb = new StringBuilder(512);
                uint size = (uint)sb.Capacity;
                if (QueryFullProcessImageName(hProc, 0, sb, ref size) && size > 0)
                    return sb.ToString();
            }
            catch
            {
            }
            finally
            {
                CloseHandle(hProc);
            }
            return "";
        }

        public static bool IsProcessAlive(int pid)
        {
            return IsProcessAliveFast(pid);
        }

        private static bool IsProcessAliveFast(int pid)
        {
            if (pid <= 0) return false;
            IntPtr hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (hProc == IntPtr.Zero) return false;
            try
            {
                uint exitCode;
                if (GetExitCodeProcess(hProc, out exitCode))
                    return exitCode == STILL_ACTIVE;
            }
            catch
            {
            }
            finally
            {
                CloseHandle(hProc);
            }
            return false;
        }

        private static bool NameMatchesHis(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            return name.IndexOf("BINHTHANH", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("eHospital", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public static bool IsHisProcess(int pid)
        {
            return IsHisProcess(pid, true);
        }

        public static bool IsHisProcess(int pid, bool allowVersionInfoFallback)
        {
            if (pid <= 0 || pid == _currentPid)
                return false;

            bool cached;
            if (_hisPidCache.TryGetValue(pid, out cached))
                return cached;

            string imgPath = GetProcessImagePathFast(pid);
            if (string.IsNullOrEmpty(imgPath))
                return false;

            bool match = false;
            try
            {
                string fileName = Path.GetFileNameWithoutExtension(imgPath) ?? "";
                if (NameMatchesHis(fileName))
                {
                    match = true;
                }
                else if (allowVersionInfoFallback)
                {
                    try
                    {
                        FileVersionInfo fvi = FileVersionInfo.GetVersionInfo(imgPath);
                        if (fvi != null)
                        {
                            string prod = fvi.ProductName ?? "";
                            string desc = fvi.FileDescription ?? "";
                            if (prod.IndexOf("eHospital", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                desc.IndexOf("eHospital", StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                match = true;
                            }
                        }
                    }
                    catch
                    {
                    }
                }
            }
            catch
            {
                return false;
            }

            if (match || allowVersionInfoFallback)
                _hisPidCache[pid] = match;
            return match;
        }

        public static List<int> GetRunningHisPids()
        {
            List<int> pids = new List<int>();
            Dictionary<int, bool> visiblePids = new Dictionary<int, bool>();
            try
            {
                EnumWindows(delegate(IntPtr hWnd, IntPtr lParam)
                {
                    if (!IsWindowVisible(hWnd)) return true;
                    uint wpid;
                    GetWindowThreadProcessId(hWnd, out wpid);
                    int pid = unchecked((int)wpid);
                    if (pid <= 0 || pid == _currentPid) return true;

                    bool isWinForms = false;
                    string cls = GetWindowClassName(hWnd);
                    if (!string.IsNullOrEmpty(cls) && cls.StartsWith("WindowsForms10.", StringComparison.OrdinalIgnoreCase))
                        isWinForms = true;

                    bool existing;
                    if (visiblePids.TryGetValue(pid, out existing))
                    {
                        if (isWinForms && !existing)
                            visiblePids[pid] = true;
                    }
                    else
                    {
                        visiblePids[pid] = isWinForms;
                    }
                    return true;
                }, IntPtr.Zero);

                foreach (KeyValuePair<int, bool> kv in visiblePids)
                {
                    if (IsHisProcess(kv.Key, kv.Value))
                        pids.Add(kv.Key);
                }
            }
            catch
            {
            }

            List<int> staleCache = new List<int>();
            foreach (int key in _hisPidCache.Keys)
            {
                if (!visiblePids.ContainsKey(key) && !IsProcessAliveFast(key))
                    staleCache.Add(key);
            }
            for (int i = 0; i < staleCache.Count; i++)
            {
                bool removed;
                _hisPidCache.TryRemove(staleCache[i], out removed);
                ReleaseRemoteBufferForPid(staleCache[i], true);
            }

            return pids;
        }

        public static int GetWindowPid(IntPtr hWnd)
        {
            if (hWnd == IntPtr.Zero) return 0;
            uint pid;
            GetWindowThreadProcessId(hWnd, out pid);
            return unchecked((int)pid);
        }

        public static string GetWindowClassName(IntPtr hWnd)
        {
            if (hWnd == IntPtr.Zero) return "";
            StringBuilder sb = new StringBuilder(256);
            GetClassName(hWnd, sb, sb.Capacity);
            return sb.ToString();
        }

        public static string GetWindowTextFast(IntPtr hWnd)
        {
            bool timedOut;
            return GetWindowTextFast(hWnd, out timedOut);
        }

        private static string GetWindowTextFast(IntPtr hWnd, out bool timedOut)
        {
            timedOut = false;
            if (hWnd == IntPtr.Zero) return "";
            IntPtr lenPtr;
            IntPtr ok = SendMessageTimeout(hWnd, WM_GETTEXTLENGTH, IntPtr.Zero, IntPtr.Zero, SMTO_ABORTIFHUNG, 50, out lenPtr);
            if (ok == IntPtr.Zero)
            {
                timedOut = true;
                return "";
            }
            int len = unchecked((int)lenPtr.ToInt64());
            if (len <= 0) return "";
            if (len > 4096) len = 4096;
            StringBuilder sb = new StringBuilder(len + 2);
            IntPtr ok2 = SendMessageTimeout(hWnd, WM_GETTEXT, (IntPtr)(len + 2), sb, SMTO_ABORTIFHUNG, 50, out lenPtr);
            if (ok2 == IntPtr.Zero)
            {
                timedOut = true;
                return "";
            }
            return sb.ToString();
        }

        public static List<IntPtr> GetTopLevelWindowsForPid(int pid)
        {
            List<IntPtr> result = new List<IntPtr>();
            EnumWindows(delegate(IntPtr hWnd, IntPtr lParam)
            {
                if (!IsWindowVisible(hWnd)) return true;
                uint wpid;
                GetWindowThreadProcessId(hWnd, out wpid);
                if (unchecked((int)wpid) == pid)
                {
                    RECT rc;
                    GetWindowRect(hWnd, out rc);
                    if (rc.Width > 0 && rc.Height > 0)
                        result.Add(hWnd);
                }
                return true;
            }, IntPtr.Zero);
            return result;
        }

        private static RemoteBufferEntry GetOrCreateRemoteBuffer(int pid)
        {
            RemoteBufferEntry entry;
            if (!_remoteBuffers.TryGetValue(pid, out entry))
            {
                RemoteBufferEntry created = new RemoteBufferEntry();
                created.Pid = pid;
                entry = _remoteBuffers.GetOrAdd(pid, created);
            }
            return entry;
        }

        private static bool EnsureRemoteBufferLocked(RemoteBufferEntry entry, bool targetConfirmedResponsive)
        {
            if (entry == null) return false;
            if (entry.ProcessHandle != IntPtr.Zero)
            {
                uint exitCode;
                if (!GetExitCodeProcess(entry.ProcessHandle, out exitCode) || exitCode != STILL_ACTIVE)
                {
                    try { CloseHandle(entry.ProcessHandle); } catch { }
                    entry.ProcessHandle = IntPtr.Zero;
                    entry.RemoteBuffer = IntPtr.Zero;
                    entry.Tainted = false;
                }
            }
            if (entry.ProcessHandle == IntPtr.Zero)
            {
                entry.ProcessHandle = OpenProcess(PROCESS_VM_OPERATION | PROCESS_VM_READ | PROCESS_VM_WRITE | PROCESS_QUERY_LIMITED_INFORMATION, false, entry.Pid);
                if (entry.ProcessHandle == IntPtr.Zero)
                    return false;
            }
            if (entry.Tainted)
            {
                if (!targetConfirmedResponsive)
                    return false;
                entry.Tainted = false;
            }
            if (entry.RemoteBuffer == IntPtr.Zero)
            {
                entry.RemoteBuffer = VirtualAllocEx(entry.ProcessHandle, IntPtr.Zero, 1024, MEM_COMMIT, PAGE_READWRITE);
                if (entry.RemoteBuffer == IntPtr.Zero)
                    return false;
            }
            return true;
        }

        public static void PruneDeadProcesses()
        {
            List<int> deadHis = new List<int>();
            foreach (int pid in _hisPidCache.Keys)
            {
                if (!IsProcessAliveFast(pid))
                    deadHis.Add(pid);
            }
            for (int i = 0; i < deadHis.Count; i++)
            {
                bool removed;
                _hisPidCache.TryRemove(deadHis[i], out removed);
                ReleaseRemoteBufferForPid(deadHis[i], true);
            }

            List<int> deadBufs = new List<int>();
            foreach (int pid in _remoteBuffers.Keys)
            {
                if (!IsProcessAliveFast(pid))
                    deadBufs.Add(pid);
            }
            for (int i = 0; i < deadBufs.Count; i++)
            {
                ReleaseRemoteBufferForPid(deadBufs[i], true);
            }
        }

        public static void SafeReleaseCom(object comObj)
        {
            if (comObj != null && Marshal.IsComObject(comObj))
            {
                try { Marshal.ReleaseComObject(comObj); } catch { }
            }
        }

        private static void ReleaseRemoteBufferForPid(int pid, bool processDead)
        {
            RemoteBufferEntry entry;
            if (!_remoteBuffers.TryRemove(pid, out entry) || entry == null)
                return;
            lock (entry.SyncRoot)
            {
                if (!entry.Tainted && !processDead && entry.RemoteBuffer != IntPtr.Zero && entry.ProcessHandle != IntPtr.Zero)
                {
                    try { VirtualFreeEx(entry.ProcessHandle, entry.RemoteBuffer, 0, MEM_RELEASE); } catch { }
                }
                entry.RemoteBuffer = IntPtr.Zero;
                if (entry.ProcessHandle != IntPtr.Zero)
                {
                    try { CloseHandle(entry.ProcessHandle); } catch { }
                    entry.ProcessHandle = IntPtr.Zero;
                }
            }
        }

        public static void CleanupRemoteBuffers()
        {
            List<int> pids = new List<int>(_remoteBuffers.Keys);
            for (int i = 0; i < pids.Count; i++)
            {
                int pid = pids[i];
                ReleaseRemoteBufferForPid(pid, !IsProcessAliveFast(pid));
            }
        }

        public static List<ControlInfo> ScanWindowControls(IntPtr rootHwnd, int pid, int maxControls, bool visibleOnly)
        {
            List<ControlInfo> list = new List<ControlInfo>();
            if (rootHwnd == IntPtr.Zero || !IsWindow(rootHwnd))
                return list;

            if (pid != _currentPid && !IsWindowResponsive(rootHwnd, 90))
                return list;

            bool isSameProcess = (pid == _currentPid);
            byte[] localBuf = new byte[1024];

            if (isSameProcess)
            {
                int consecutiveTimeouts = 0;
                EnumChildWindows(rootHwnd, delegate(IntPtr hWnd, IntPtr lParam)
                {
                    bool vis = IsWindowVisible(hWnd);
                    if (visibleOnly && !vis) return true;

                    ControlInfo info = new ControlInfo();
                    info.Hwnd = hWnd;
                    info.ParentHwnd = GetParent(hWnd);
                    info.ClassName = GetWindowClassName(hWnd);
                    info.CtrlId = GetDlgCtrlID(hWnd);
                    info.Visible = vis;
                    info.Enabled = IsWindowEnabled(hWnd);
                    GetWindowRect(hWnd, out info.Rect);

                    bool textTimedOut;
                    info.Text = GetWindowTextFast(hWnd, out textTimedOut);
                    if (textTimedOut)
                    {
                        info.ControlName = "";
                        consecutiveTimeouts++;
                    }
                    else
                    {
                        bool nameTimedOut;
                        info.ControlName = ReadControlName(hWnd, true, IntPtr.Zero, IntPtr.Zero, localBuf, out nameTimedOut);
                        if (nameTimedOut) consecutiveTimeouts++;
                        else consecutiveTimeouts = 0;
                    }

                    list.Add(info);
                    if (consecutiveTimeouts >= 2) return false;
                    if (maxControls > 0 && list.Count >= maxControls) return false;
                    return true;
                }, IntPtr.Zero);
                return list;
            }

            RemoteBufferEntry entry = GetOrCreateRemoteBuffer(pid);
            lock (entry.SyncRoot)
            {
                bool hasRemote = EnsureRemoteBufferLocked(entry, true);
                IntPtr hProc = hasRemote ? entry.ProcessHandle : IntPtr.Zero;
                IntPtr remoteBuf = hasRemote ? entry.RemoteBuffer : IntPtr.Zero;
                int consecutiveTimeouts = 0;

                EnumChildWindows(rootHwnd, delegate(IntPtr hWnd, IntPtr lParam)
                {
                    bool vis = IsWindowVisible(hWnd);
                    if (visibleOnly && !vis) return true;

                    ControlInfo info = new ControlInfo();
                    info.Hwnd = hWnd;
                    info.ParentHwnd = GetParent(hWnd);
                    info.ClassName = GetWindowClassName(hWnd);
                    info.CtrlId = GetDlgCtrlID(hWnd);
                    info.Visible = vis;
                    info.Enabled = IsWindowEnabled(hWnd);
                    GetWindowRect(hWnd, out info.Rect);

                    bool textTimedOut;
                    info.Text = GetWindowTextFast(hWnd, out textTimedOut);
                    if (textTimedOut)
                    {
                        info.ControlName = "";
                        consecutiveTimeouts++;
                    }
                    else if (!entry.Tainted && hProc != IntPtr.Zero && remoteBuf != IntPtr.Zero)
                    {
                        bool nameTimedOut;
                        info.ControlName = ReadControlName(hWnd, false, hProc, remoteBuf, localBuf, out nameTimedOut);
                        if (nameTimedOut)
                        {
                            entry.Tainted = true;
                            consecutiveTimeouts++;
                        }
                        else
                        {
                            consecutiveTimeouts = 0;
                        }
                    }
                    else
                    {
                        info.ControlName = "";
                        consecutiveTimeouts = 0;
                    }

                    list.Add(info);
                    if (consecutiveTimeouts >= 2) return false;
                    if (maxControls > 0 && list.Count >= maxControls) return false;
                    return true;
                }, IntPtr.Zero);
            }
            return list;
        }

        private static string ReadControlName(IntPtr hWnd, bool isSameProcess, IntPtr hProc, IntPtr remoteBuf, byte[] localBuf, out bool timedOut)
        {
            timedOut = false;
            try
            {
                if (isSameProcess)
                {
                    StringBuilder sb = new StringBuilder(512);
                    IntPtr res;
                    IntPtr ok = SendMessageTimeout(hWnd, WM_GETCONTROLNAME, (IntPtr)512, sb, SMTO_ABORTIFHUNG, 60, out res);
                    if (ok == IntPtr.Zero)
                    {
                        timedOut = true;
                        return "";
                    }
                    return sb.ToString();
                }

                if (hProc == IntPtr.Zero || remoteBuf == IntPtr.Zero)
                    return "";

                IntPtr res2;
                IntPtr ok2 = SendMessageTimeout(hWnd, WM_GETCONTROLNAME, (IntPtr)512, remoteBuf, SMTO_ABORTIFHUNG, 60, out res2);
                if (ok2 == IntPtr.Zero)
                {
                    timedOut = true;
                    return "";
                }

                int bytesRead;
                if (ReadProcessMemory(hProc, remoteBuf, localBuf, localBuf.Length, out bytesRead) && bytesRead >= 2)
                {
                    string s = Encoding.Unicode.GetString(localBuf, 0, bytesRead);
                    int nul = s.IndexOf('\0');
                    if (nul >= 0) s = s.Substring(0, nul);
                    return s;
                }
            }
            catch
            {
            }
            return "";
        }

        public static bool SetEditTextSilent(IntPtr editHwnd, string text)
        {
            if (editHwnd == IntPtr.Zero || !IsWindow(editHwnd))
                return false;
            IntPtr res;
            IntPtr ok = SendMessageTimeout(editHwnd, WM_SETTEXT, IntPtr.Zero, text ?? "", SMTO_ABORTIFHUNG, 250, out res);
            return ok != IntPtr.Zero;
        }

        public static void PostEnterKey(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero || !IsWindow(hwnd))
                return;
            PostMessage(hwnd, WM_KEYDOWN, (IntPtr)VK_RETURN, (IntPtr)0x001C0001);
            PostMessage(hwnd, WM_KEYUP, (IntPtr)VK_RETURN, unchecked((IntPtr)(int)0xC01C0001));
        }

        public static void PostClientClick(IntPtr hwnd, int clientX, int clientY)
        {
            if (hwnd == IntPtr.Zero || !IsWindow(hwnd))
                return;
            IntPtr lp = MakeLParam(clientX, clientY);
            PostMessage(hwnd, WM_LBUTTONDOWN, (IntPtr)1, lp);
            Thread.Sleep(25);
            PostMessage(hwnd, WM_LBUTTONUP, IntPtr.Zero, lp);
        }

        public static void ClickControlAsync(IntPtr hWnd)
        {
            if (hWnd == IntPtr.Zero || !IsWindow(hWnd)) return;
            string cls = GetWindowClassName(hWnd);
            if (cls.IndexOf("BUTTON", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                PostMessage(hWnd, BM_CLICK, IntPtr.Zero, IntPtr.Zero);
            }
            else
            {
                RECT rc;
                GetClientRect(hWnd, out rc);
                int cx = Math.Max(1, rc.Width / 2);
                int cy = Math.Max(1, rc.Height / 2);
                PostClientClick(hWnd, cx, cy);
            }
        }

        public static bool IsUserInMenuMode(IntPtr rootHwnd)
        {
            if (rootHwnd == IntPtr.Zero || !IsWindow(rootHwnd)) return false;
            uint wpid;
            uint tid = GetWindowThreadProcessId(rootHwnd, out wpid);
            if (tid == 0) return false;
            GUITHREADINFO gti = new GUITHREADINFO();
            gti.cbSize = Marshal.SizeOf(typeof(GUITHREADINFO));
            if (GetGUIThreadInfo(tid, ref gti))
            {
                if ((gti.flags & GUI_INMENUMODE) != 0)
                    return true;
                if (gti.hwndCapture != IntPtr.Zero)
                    return true;
                if (gti.hwndMenuOwner != IntPtr.Zero)
                    return true;
            }
            return false;
        }

        public static List<HisTabItem> GetHisTabs(IntPtr tabNavHwnd)
        {
            List<HisTabItem> tabs = new List<HisTabItem>();
            if (tabNavHwnd == IntPtr.Zero || !IsWindow(tabNavHwnd) || !IsWindowResponsive(tabNavHwnd, 80))
                return tabs;

            object obj = null;
            try
            {
                Guid iid = IID_IAccessible;
                int hr = AccessibleObjectFromWindow(tabNavHwnd, OBJID_CLIENT, ref iid, out obj);
                if (hr != 0 || !(obj is IAccessible))
                    return tabs;

                IAccessible acc = (IAccessible)obj;
                int count = 0;
                try { count = acc.accChildCount; } catch { count = 0; }
                for (int i = 1; i <= count; i++)
                {
                    object childObj = null;
                    try
                    {
                        childObj = acc.get_accChild(i);
                        IAccessible child = childObj as IAccessible;
                        if (child == null) continue;

                        int role = 0;
                        try
                        {
                            object roleObj = child.get_accRole(0);
                            if (roleObj != null) role = Convert.ToInt32(roleObj);
                        }
                        catch { }

                        if (role != ROLE_SYSTEM_PAGETAB) continue;

                        string name = "";
                        try { name = child.get_accName(0) ?? ""; } catch { }

                        int state = 0;
                        try
                        {
                            object stObj = child.get_accState(0);
                            if (stObj != null) state = Convert.ToInt32(stObj);
                        }
                        catch { }

                        int x = 0, y = 0, w = 0, h = 0;
                        try { child.accLocation(out x, out y, out w, out h, 0); } catch { }

                        HisTabItem item = new HisTabItem();
                        item.Index = i;
                        item.Name = name;
                        item.Role = role;
                        item.IsActive = (state & STATE_SYSTEM_SELECTED) != 0;
                        item.Rect = new RECT { Left = x, Top = y, Right = x + w, Bottom = y + h };
                        tabs.Add(item);
                    }
                    catch
                    {
                    }
                    finally
                    {
                        SafeReleaseCom(childObj);
                    }
                }
            }
            catch
            {
            }
            finally
            {
                SafeReleaseCom(obj);
            }
            return tabs;
        }

        public static HisTabItem FindMatchingTab(List<HisTabItem> tabs, string targetName, bool allowSubstringFallback)
        {
            if (tabs == null || tabs.Count == 0 || string.IsNullOrEmpty(targetName))
                return null;

            string trimmed = targetName.Trim();
            for (int i = 0; i < tabs.Count; i++)
            {
                string tname = (tabs[i].Name ?? "").Trim();
                if (string.Equals(tname, trimmed, StringComparison.OrdinalIgnoreCase))
                    return tabs[i];
            }

            if (allowSubstringFallback)
            {
                for (int i = 0; i < tabs.Count; i++)
                {
                    string tname = (tabs[i].Name ?? "").Trim();
                    if (tname.IndexOf(trimmed, StringComparison.OrdinalIgnoreCase) >= 0)
                        return tabs[i];
                }
            }
            return null;
        }

        public static bool ActivateHisTabExact(IntPtr tabNavHwnd, string exactTabName, bool allowSubstringFallback)
        {
            return ActivateHisTabExact(tabNavHwnd, exactTabName, allowSubstringFallback, true);
        }

        public static bool ComputeAccClientOffset(int rootAccX, int rootAccY, int hitAccX, int hitAccY, float coordScale, out int clientX, out int clientY)
        {
            float sc = (coordScale >= 0.5f && coordScale <= 4.0f) ? coordScale : 1f;
            clientX = (int)Math.Round((hitAccX - rootAccX) * sc);
            clientY = (int)Math.Round((hitAccY - rootAccY) * sc);
            return clientX >= 0 && clientY >= 0;
        }

        public static bool AccScreenPointToClient(IntPtr hwnd, IAccessible rootAcc, int accX, int accY, out int clientX, out int clientY)
        {
            clientX = 0;
            clientY = 0;
            if (hwnd == IntPtr.Zero || !IsWindow(hwnd))
                return false;

            float coordScale = GetTargetWindowCoordinateScale(hwnd);
            if (coordScale < 0.5f || coordScale > 4.0f) coordScale = 1f;

            if (rootAcc != null)
            {
                try
                {
                    int rx = 0, ry = 0, rw = 0, rh = 0;
                    rootAcc.accLocation(out rx, out ry, out rw, out rh, 0);
                    if (rw > 0 && rh > 0)
                    {
                        return ComputeAccClientOffset(rx, ry, accX, accY, coordScale, out clientX, out clientY);
                    }
                }
                catch
                {
                }
            }

            POINT pt = new POINT
            {
                X = (int)Math.Round(accX * coordScale),
                Y = (int)Math.Round(accY * coordScale)
            };
            if (!ScreenToClient(hwnd, ref pt))
                return false;
            clientX = pt.X;
            clientY = pt.Y;
            return true;
        }

        public static bool ActivateHisTabExact(IntPtr tabNavHwnd, string exactTabName, bool allowSubstringFallback, bool allowPhysicalMouseFallback)
        {
            if (tabNavHwnd == IntPtr.Zero || !IsWindow(tabNavHwnd) || string.IsNullOrEmpty(exactTabName))
                return false;

            if (!IsWindowResponsive(tabNavHwnd, 150))
                return false;

            List<HisTabItem> tabs = GetHisTabs(tabNavHwnd);
            HisTabItem target = FindMatchingTab(tabs, exactTabName, allowSubstringFallback);
            if (target == null) return false;

            if (target.IsActive) return true;

            // Preferred: MSAA accDoDefaultAction ("Switch") — 100% DPI-independent and immune to WM_LBUTTONDOWN virtualization
            object obj = null;
            object childObj = null;
            try
            {
                Guid iid = IID_IAccessible;
                if (AccessibleObjectFromWindow(tabNavHwnd, OBJID_CLIENT, ref iid, out obj) == 0 && obj is IAccessible)
                {
                    IAccessible acc = (IAccessible)obj;
                    childObj = acc.get_accChild(target.Index);
                    IAccessible child = childObj as IAccessible;
                    if (child != null)
                    {
                        child.accDoDefaultAction(0);
                        Thread.Sleep(150);
                        List<HisTabItem> check = GetHisTabs(tabNavHwnd);
                        HisTabItem verified = FindMatchingTab(check, target.Name, false);
                        if (verified != null && verified.IsActive)
                            return true;
                    }
                }
            }
            catch
            {
            }
            finally
            {
                SafeReleaseCom(childObj);
                SafeReleaseCom(obj);
            }

            if (target.Rect.Width > 0 && target.Rect.Height > 0)
            {
                int sx = target.Rect.Left + target.Rect.Width / 2;
                int sy = target.Rect.Top + target.Rect.Height / 2;
                int cx, cy;
                if (AccScreenPointToClient(tabNavHwnd, null, sx, sy, out cx, out cy))
                {
                    PostClientClick(tabNavHwnd, cx, cy);
                    Thread.Sleep(160);
                    return true;
                }
            }

            if (allowPhysicalMouseFallback && target.Rect.Width > 0 && target.Rect.Height > 0)
            {
                float coordScale = GetTargetWindowCoordinateScale(tabNavHwnd);
                if (coordScale < 0.5f || coordScale > 4.0f) coordScale = 1f;
                int px = (int)Math.Round((target.Rect.Left + target.Rect.Width / 2) * coordScale);
                int py = (int)Math.Round((target.Rect.Top + target.Rect.Height / 2) * coordScale);
                POINT oldPt;
                GetCursorPos(out oldPt);
                SetCursorPos(px, py);
                Thread.Sleep(15);
                mouse_event(0x0002, 0, 0, 0, UIntPtr.Zero);
                Thread.Sleep(20);
                mouse_event(0x0004, 0, 0, 0, UIntPtr.Zero);
                Thread.Sleep(15);
                SetCursorPos(oldPt.X, oldPt.Y);
                Thread.Sleep(160);
                return true;
            }
            return false;
        }

        public static bool TryGetControlAccCheckedState(IntPtr hwnd, out bool isChecked)
        {
            isChecked = false;
            if (hwnd == IntPtr.Zero || !IsWindow(hwnd) || !IsWindowResponsive(hwnd, 60))
                return false;

            object obj = null;
            try
            {
                Guid iid = IID_IAccessible;
                if (AccessibleObjectFromWindow(hwnd, OBJID_CLIENT, ref iid, out obj) == 0 && obj is IAccessible)
                {
                    IAccessible acc = (IAccessible)obj;
                    object stObj = acc.get_accState(0);
                    if (stObj != null)
                    {
                        int state = Convert.ToInt32(stObj);
                        isChecked = (state & STATE_SYSTEM_CHECKED) != 0;
                        return true;
                    }
                }
            }
            catch
            {
            }
            finally
            {
                SafeReleaseCom(obj);
            }
            return false;
        }

        public static bool TryDoControlAccDefaultAction(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero || !IsWindow(hwnd) || !IsWindowResponsive(hwnd, 100))
                return false;

            object obj = null;
            try
            {
                Guid iid = IID_IAccessible;
                if (AccessibleObjectFromWindow(hwnd, OBJID_CLIENT, ref iid, out obj) == 0 && obj is IAccessible)
                {
                    IAccessible acc = (IAccessible)obj;
                    acc.accDoDefaultAction(0);
                    return true;
                }
            }
            catch
            {
            }
            finally
            {
                SafeReleaseCom(obj);
            }
            return false;
        }

        public static IntPtr MakeWParam(int low, int high)
        {
            return (IntPtr)((low & 0xFFFF) | ((high & 0xFFFF) << 16));
        }

        public static IntPtr MakeLParam(int low, int high)
        {
            return (IntPtr)((low & 0xFFFF) | ((high & 0xFFFF) << 16));
        }

        public static bool IsWindowResponsive(IntPtr hWnd, uint timeoutMs)
        {
            if (hWnd == IntPtr.Zero || !IsWindow(hWnd)) return false;
            IntPtr res;
            IntPtr ok = SendMessageTimeout(hWnd, WM_NULL, IntPtr.Zero, IntPtr.Zero, SMTO_BLOCK | SMTO_ABORTIFHUNG, timeoutMs, out res);
            return ok != IntPtr.Zero;
        }

        public static bool IsWindowAbove(IntPtr upperHwnd, IntPtr lowerHwnd)
        {
            if (upperHwnd == IntPtr.Zero || lowerHwnd == IntPtr.Zero || upperHwnd == lowerHwnd)
                return false;
            IntPtr cur = lowerHwnd;
            for (int i = 0; i < 512; i++)
            {
                cur = GetWindow(cur, GW_HWNDPREV);
                if (cur == IntPtr.Zero) return false;
                if (cur == upperHwnd) return true;
            }
            return false;
        }

        public static void ShowTopMostInfo(string title, string message)
        {
            MessageBox(IntPtr.Zero, message, title, MB_OK | MB_ICONINFORMATION | MB_TOPMOST | MB_SETFOREGROUND);
        }

        public static void NotifyExistingInstanceToShow()
        {
            PostMessage(HWND_BROADCAST, WM_SHOW_EXISTING_INSTANCE, IntPtr.Zero, IntPtr.Zero);
        }
    }

    public sealed class ScopedAutocompleteCloak : IDisposable
    {
        private class CloakedState
        {
            public int OriginalExStyle;
            public bool IsPopup;
            public Win32Helper.RECT Rect;
        }

        private readonly int _pid;
        private readonly Win32Helper.RECT _anchorRect;
        private readonly float _scale;
        private readonly object _lock = new object();
        private readonly Dictionary<IntPtr, CloakedState> _cloaked = new Dictionary<IntPtr, CloakedState>();
        private readonly Win32Helper.WinEventDelegate _hookProc;
        private readonly Thread _hookThread;
        private readonly ManualResetEventSlim _hookQueueReady = new ManualResetEventSlim(false);
        private volatile bool _active = true;
        private volatile bool _ready = false;
        private volatile bool _detectedPopup = false;
        private IntPtr _lastPopupHwnd = IntPtr.Zero;
        private uint _hookThreadId = 0;
        private bool _disposed = false;

        public bool HasDetectedAutocompletePopup { get { return _detectedPopup; } }
        public IntPtr LastAutocompleteHwnd { get { return _lastPopupHwnd; } }

        public ScopedAutocompleteCloak(int pid, Win32Helper.RECT txtMaYTeRect)
            : this(pid, IntPtr.Zero, txtMaYTeRect)
        {
        }

        public ScopedAutocompleteCloak(int pid, IntPtr hisHwnd, Win32Helper.RECT txtMaYTeRect)
        {
            _pid = pid;
            _anchorRect = txtMaYTeRect;
            _scale = (hisHwnd != IntPtr.Zero) ? Win32Helper.GetDpiScaleForWindow(hisHwnd) : Win32Helper.GetSystemDpiScale();
            _hookProc = delegate(IntPtr hHook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint dwThread, uint dwTime)
            {
                if (!_active || eventType != Win32Helper.EVENT_OBJECT_SHOW || hwnd == IntPtr.Zero || idObject != 0 || idChild != 0)
                    return;
                TryCloakCandidate(hwnd);
            };

            _hookThread = new Thread(RunHookLoop);
            _hookThread.IsBackground = true;
            _hookThread.Name = "ScopedAutocompleteCloak_" + pid;
            _hookThread.Start();

            int waited = 0;
            while (!_ready && _active && waited < 150)
            {
                Thread.Sleep(5);
                waited += 5;
            }
        }

        private void RunHookLoop()
        {
            Win32Helper.EnsureGuiThread();
            _hookThreadId = Win32Helper.GetCurrentThreadId();
            try { _hookQueueReady.Set(); } catch { }

            if (!_active)
            {
                _ready = true;
                return;
            }

            IntPtr hHook = Win32Helper.SetWinEventHook(
                Win32Helper.EVENT_OBJECT_SHOW,
                Win32Helper.EVENT_OBJECT_SHOW,
                IntPtr.Zero,
                _hookProc,
                unchecked((uint)_pid),
                0,
                Win32Helper.WINEVENT_OUTOFCONTEXT);
            _ready = true;
            try
            {
                if (!_active) return;
                Win32Helper.MSG msg;
                while (_active && Win32Helper.GetMessage(out msg, IntPtr.Zero, 0, 0) > 0)
                {
                    Win32Helper.TranslateMessage(ref msg);
                    Win32Helper.DispatchMessage(ref msg);
                }
            }
            finally
            {
                if (hHook != IntPtr.Zero)
                    Win32Helper.UnhookWinEvent(hHook);
            }
        }

        public void SweepNow()
        {
            if (!_active) return;
            List<IntPtr> wins = Win32Helper.GetTopLevelWindowsForPid(_pid);
            List<Win32Helper.RECT> popupRects = new List<Win32Helper.RECT>();

            for (int i = 0; i < wins.Count; i++)
            {
                IntPtr w = wins[i];
                string cls = Win32Helper.GetWindowClassName(w);
                if (cls.StartsWith("WindowsForms10.Window.20808.", StringComparison.OrdinalIgnoreCase))
                {
                    Win32Helper.RECT rc;
                    if (Win32Helper.GetWindowRect(w, out rc) && IsAutocompleteRect(rc))
                    {
                        popupRects.Add(rc);
                        CloakWindow(w, true, rc);
                    }
                }
            }

            for (int i = 0; i < wins.Count; i++)
            {
                IntPtr w = wins[i];
                string cls = Win32Helper.GetWindowClassName(w);
                if (cls.Equals("SysShadow", StringComparison.OrdinalIgnoreCase))
                {
                    Win32Helper.RECT rc;
                    if (Win32Helper.GetWindowRect(w, out rc))
                    {
                        bool overlaps = false;
                        for (int p = 0; p < popupRects.Count; p++)
                        {
                            if (rc.IntersectsWith(popupRects[p]))
                            {
                                overlaps = true;
                                break;
                            }
                        }
                        if (overlaps || IsNearAnchor(rc))
                        {
                            CloakWindow(w, false, rc);
                        }
                    }
                }
            }
        }

        private void TryCloakCandidate(IntPtr hwnd)
        {
            if (!Win32Helper.IsWindow(hwnd) || !Win32Helper.IsWindowVisible(hwnd))
                return;
            string cls = Win32Helper.GetWindowClassName(hwnd);
            if (string.IsNullOrEmpty(cls)) return;

            Win32Helper.RECT rc;
            if (!Win32Helper.GetWindowRect(hwnd, out rc)) return;

            if (cls.StartsWith("WindowsForms10.Window.20808.", StringComparison.OrdinalIgnoreCase))
            {
                if (IsAutocompleteRect(rc))
                    CloakWindow(hwnd, true, rc);
            }
            else if (cls.Equals("SysShadow", StringComparison.OrdinalIgnoreCase))
            {
                bool matchesKnown = false;
                lock (_lock)
                {
                    foreach (CloakedState st in _cloaked.Values)
                    {
                        if (st.IsPopup && rc.IntersectsWith(st.Rect))
                        {
                            matchesKnown = true;
                            break;
                        }
                    }
                }
                if (matchesKnown || IsNearAnchor(rc))
                    CloakWindow(hwnd, false, rc);
            }
        }

        private bool IsAutocompleteRect(Win32Helper.RECT rc)
        {
            bool sizeOk = rc.Width > (int)(200 * _scale) &&
                          rc.Height >= (int)(15 * _scale) &&
                          rc.Height <= (int)(450 * _scale);
            if (!sizeOk) return false;
            if (_anchorRect.Width > 0 && _anchorRect.Height > 0)
            {
                int dx = Math.Abs(rc.Left - _anchorRect.Left);
                bool nearY = rc.Top >= _anchorRect.Top - (int)(60 * _scale) &&
                             rc.Top <= _anchorRect.Bottom + (int)(220 * _scale);
                return dx <= (int)(280 * _scale) && nearY;
            }
            return true;
        }

        private bool IsNearAnchor(Win32Helper.RECT rc)
        {
            if (_anchorRect.Width <= 0) return false;
            int dx = Math.Abs(rc.Left - _anchorRect.Left);
            int dy = Math.Abs(rc.Top - _anchorRect.Bottom);
            return dx <= (int)(160 * _scale) && dy <= (int)(120 * _scale);
        }

        private void CloakWindow(IntPtr hwnd, bool isPopup, Win32Helper.RECT rc)
        {
            if (hwnd == IntPtr.Zero || !Win32Helper.IsWindow(hwnd)) return;
            lock (_lock)
            {
                if (!_active) return;
                if (!_cloaked.ContainsKey(hwnd))
                {
                    int origEx = Win32Helper.GetWindowLong(hwnd, Win32Helper.GWL_EXSTYLE);
                    CloakedState st = new CloakedState
                    {
                        OriginalExStyle = origEx,
                        IsPopup = isPopup,
                        Rect = rc
                    };
                    _cloaked[hwnd] = st;
                    int newEx = (origEx | Win32Helper.WS_EX_LAYERED | Win32Helper.WS_EX_TOOLWINDOW);
                    Win32Helper.SetWindowLong(hwnd, Win32Helper.GWL_EXSTYLE, newEx);
                }
                Win32Helper.SetLayeredWindowAttributes(hwnd, 0, 0, Win32Helper.LWA_ALPHA);
                if (isPopup)
                {
                    _lastPopupHwnd = hwnd;
                    _detectedPopup = true;
                }
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _active = false;

            try { _hookQueueReady.Wait(150); } catch { }

            if (_hookThreadId != 0)
            {
                for (int i = 0; i < 3; i++)
                {
                    if (Win32Helper.PostThreadMessage(_hookThreadId, Win32Helper.WM_QUIT, IntPtr.Zero, IntPtr.Zero))
                        break;
                    Thread.Sleep(10);
                }
            }
            try
            {
                if (_hookThread != null && _hookThread != Thread.CurrentThread)
                    _hookThread.Join(300);
            }
            catch { }
            try { _hookQueueReady.Dispose(); } catch { }

            List<KeyValuePair<IntPtr, CloakedState>> restoreList = new List<KeyValuePair<IntPtr, CloakedState>>();
            lock (_lock)
            {
                foreach (KeyValuePair<IntPtr, CloakedState> kv in _cloaked)
                    restoreList.Add(kv);
                _cloaked.Clear();
            }

            for (int i = 0; i < restoreList.Count; i++)
            {
                IntPtr h = restoreList[i].Key;
                CloakedState st = restoreList[i].Value;
                if (Win32Helper.IsWindow(h))
                {
                    try
                    {
                        Win32Helper.SetLayeredWindowAttributes(h, 0, 255, Win32Helper.LWA_ALPHA);
                        Win32Helper.SetWindowLong(h, Win32Helper.GWL_EXSTYLE, st.OriginalExStyle);
                    }
                    catch { }
                }
            }
        }
    }
}
