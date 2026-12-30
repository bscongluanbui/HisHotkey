using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace HisHotkey
{
    public class HisControlInfo
    {
        public IntPtr Hwnd;
        public IntPtr ParentHwnd;
        public string ControlName;
        public string Text;
        public string ClassName;
        public bool Visible;
        public bool Enabled;
        public Win32Interop.RECT Rect;
    }

    public static class Win32Interop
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
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT
        {
            public int X;
            public int Y;
        }

        public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        public const uint PM_NOREMOVE = 0x0000;
        public const uint WM_NULL = 0x0000;
        public const uint WM_CLOSE = 0x0010;
        public const uint WM_QUIT = 0x0012;
        public const uint WM_GETTEXT = 0x000D;
        public const uint WM_GETTEXTLENGTH = 0x000E;
        public const uint WM_SETTEXT = 0x000C;
        public const uint WM_CHAR = 0x0102;
        public const uint WM_COMMAND = 0x0111;
        public const uint WM_CLEAR = 0x0303;
        public const uint WM_LBUTTONDOWN = 0x0201;
        public const uint WM_LBUTTONUP = 0x0202;
        public const uint BM_GETCHECK = 0x00F0;
        public const uint BM_CLICK = 0x00F5;
        public const uint EM_SETSEL = 0x00B1;
        public const uint CB_GETCOUNT = 0x0146;
        public const uint CB_GETCURSEL = 0x0147;
        public const uint CB_GETLBTEXT = 0x0148;
        public const uint CB_GETLBTEXTLEN = 0x0149;
        public const uint CB_SETCURSEL = 0x014E;
        public const int CBN_SELCHANGE = 1;
        public const int CBN_SELENDOK = 9;
        public const uint GA_ROOT = 2;
        public const uint SMTO_BLOCK = 0x0001;
        public const uint SMTO_ABORTIFHUNG = 0x0002;
        public const int GWL_STYLE = -16;
        public const int GWL_EXSTYLE = -20;
        public const int ES_PASSWORD = 0x0020;
        public const int WS_EX_LAYERED = 0x00080000;
        public const int WS_EX_TRANSPARENT = 0x00000020;
        public const int WS_EX_TOOLWINDOW = 0x00000080;
        public const int WS_EX_APPWINDOW = 0x00040000;
        public const uint LWA_ALPHA = 0x00000002;
        public const uint SWP_NOSIZE = 0x0001;
        public const uint SWP_NOZORDER = 0x0004;
        public const uint SWP_NOACTIVATE = 0x0010;
        public const uint SWP_NOSENDCHANGING = 0x0400;
        public const uint SWP_ASYNCWINDOWPOS = 0x4000;
        public const uint EVENT_SYSTEM_FOREGROUND = 0x0003;
        public const uint EVENT_OBJECT_CREATE = 0x8000;
        public const uint EVENT_OBJECT_SHOW = 0x8002;
        public const uint EVENT_OBJECT_LOCATIONCHANGE = 0x800B;
        public const uint WINEVENT_OUTOFCONTEXT = 0x0000;
        public const int NULLREGION = 1;
        public const uint PROCESS_VM_OPERATION = 0x0008;
        public const uint PROCESS_VM_READ = 0x0010;
        public const uint PROCESS_VM_WRITE = 0x0020;
        public const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
        public const uint GUI_INMENUMODE = 0x00000004;
        public const uint STILL_ACTIVE = 259;
        public const uint MEM_COMMIT = 0x1000;
        public const uint MEM_RELEASE = 0x8000;
        public const uint PAGE_READWRITE = 0x04;
        public const uint GW_OWNER = 4;
        public const uint MB_OK = 0x00000000;
        public const uint MB_ICONERROR = 0x00000010;
        public const uint MB_ICONINFORMATION = 0x00000040;
        public const uint MB_TOPMOST = 0x00040000;
        public const uint MB_SETFOREGROUND = 0x00010000;

        public static readonly IntPtr HWND_BROADCAST = (IntPtr)0xFFFF;
        public static readonly uint WM_GETCONTROLNAME = RegisterWindowMessage("WM_GETCONTROLNAME");
        public static readonly uint WM_SHOW_EXISTING_INSTANCE = RegisterWindowMessage("WM_HISHOTKEY_SHOW_EXISTING");

        private static readonly ConcurrentDictionary<int, bool> _hisPidCache = new ConcurrentDictionary<int, bool>();
        private static readonly ConcurrentDictionary<int, long> _nonHisFastCache = new ConcurrentDictionary<int, long>();
        private static readonly ConcurrentDictionary<int, RemoteBufferEntry> _remoteBuffers = new ConcurrentDictionary<int, RemoteBufferEntry>();
        private static readonly int _currentPid = Process.GetCurrentProcess().Id;
        private static readonly object _focusWorkerLock = new object();
        private static long _focusWorkerGen = 0;
        private static bool _focusWorkerActive = false;
        private static uint _focusWorkerTargetThread = 0;
        private static int _focusWorkerTargetPid = 0;

        private class RemoteBufferEntry
        {
            public readonly object SyncRoot = new object();
            public int Pid;
            public IntPtr ProcessHandle;
            public IntPtr RemoteBuffer;
            public bool Tainted;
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
        public static extern IntPtr GetParent(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern IntPtr GetAncestor(IntPtr hWnd, uint gaFlags);

        [DllImport("user32.dll")]
        public static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

        public static IntPtr GetOwnerRootWindow(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero || !IsWindow(hwnd)) return IntPtr.Zero;
            IntPtr owner = GetWindow(hwnd, GW_OWNER);
            if (owner == IntPtr.Zero || !IsWindow(owner)) return IntPtr.Zero;
            IntPtr root = GetAncestor(owner, GA_ROOT);
            return (root != IntPtr.Zero && IsWindow(root)) ? root : owner;
        }

        [DllImport("user32.dll")]
        public static extern int GetDlgCtrlID(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll")]
        public static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll")]
        public static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        public static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool BringWindowToTop(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool AllowSetForegroundWindow(int dwProcessId);

        [DllImport("user32.dll")]
        public static extern IntPtr SetFocus(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern IntPtr GetFocus();

        [DllImport("user32.dll")]
        public static extern IntPtr GetActiveWindow();

        [DllImport("user32.dll")]
        public static extern IntPtr SetActiveWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool PeekMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax, uint wRemoveMsg);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool GetGUIThreadInfo(uint idThread, ref GUITHREADINFO lpgui);

        [DllImport("user32.dll")]
        public static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

        [DllImport("user32.dll")]
        public static extern bool SetCursorPos(int X, int Y);

        [DllImport("user32.dll")]
        public static extern bool GetCursorPos(out POINT lpPoint);

        [DllImport("user32.dll")]
        public static extern void mouse_event(uint dwFlags, int dx, int dy, uint dwData, UIntPtr dwExtraInfo);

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

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int MessageBox(IntPtr hWnd, string text, string caption, uint type);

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

        [DllImport("user32.dll")]
        public static extern bool IsZoomed(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern int GetMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

        [DllImport("user32.dll")]
        public static extern bool TranslateMessage(ref MSG lpMsg);

        [DllImport("user32.dll")]
        public static extern IntPtr DispatchMessage(ref MSG lpMsg);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool PostThreadMessage(uint idThread, uint Msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool SetLayeredWindowAttributes(IntPtr hWnd, uint crKey, byte bAlpha, uint dwFlags);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        public delegate void WinEventDelegate(IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime);

        [DllImport("user32.dll")]
        public static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr hmodWinEventProc, WinEventDelegate lpfnWinEventProc, uint idProcess, uint idThread, uint dwFlags);

        [DllImport("user32.dll")]
        public static extern bool UnhookWinEvent(IntPtr hWinEventHook);

        [DllImport("gdi32.dll")]
        public static extern IntPtr CreateRectRgn(int nLeftRect, int nTopRect, int nRightRect, int nBottomRect);

        [DllImport("gdi32.dll")]
        public static extern bool DeleteObject(IntPtr hObject);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern int SetWindowRgn(IntPtr hWnd, IntPtr hRgn, bool bRedraw);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern int GetWindowRgnBox(IntPtr hWnd, out RECT lprc);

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

        public static void ClearPidCache()
        {
            _hisPidCache.Clear();
            _nonHisFastCache.Clear();
        }

        public static bool HasPidCacheEntry(int pid)
        {
            return _hisPidCache.ContainsKey(pid);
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

        public static bool IsHisProcessFast(int pid)
        {
            if (pid <= 0 || pid == _currentPid)
                return false;

            bool cached;
            if (_hisPidCache.TryGetValue(pid, out cached))
                return cached;

            long nowTicks = DateTime.UtcNow.Ticks;
            long nonHisExp;
            if (_nonHisFastCache.TryGetValue(pid, out nonHisExp) && nowTicks < nonHisExp)
                return false;

            string imgPath = GetProcessImagePathFast(pid);
            if (string.IsNullOrEmpty(imgPath))
                return false;

            bool match = false;
            try
            {
                string fileName = Path.GetFileNameWithoutExtension(imgPath) ?? "";
                match = NameMatchesHis(fileName);
            }
            catch
            {
                return false;
            }

            // Never cache false into _hisPidCache: IsHisProcess(pid, true) may still match via FileVersionInfo.
            if (match)
            {
                _hisPidCache[pid] = true;
                long dummy;
                _nonHisFastCache.TryRemove(pid, out dummy);
            }
            else
            {
                if (_nonHisFastCache.Count >= 64)
                    _nonHisFastCache.Clear();
                _nonHisFastCache[pid] = nowTicks + TimeSpan.FromSeconds(10).Ticks;
            }
            return match;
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

            // Never cache false when allowVersionInfoFallback is false: IsHisProcess(pid, true) may still match via FileVersionInfo.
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

            List<int> staleBufs = new List<int>();
            foreach (int key in _remoteBuffers.Keys)
            {
                if (!visiblePids.ContainsKey(key) && !IsProcessAliveFast(key))
                    staleBufs.Add(key);
            }
            for (int i = 0; i < staleBufs.Count; i++)
            {
                ReleaseRemoteBufferForPid(staleBufs[i], true);
            }

            return pids;
        }

        public static int GetWindowPid(IntPtr hWnd)
        {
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
            return GetWindowTextWithTimeout(hWnd, 40, out timedOut);
        }

        private static string GetWindowTextFast(IntPtr hWnd, out bool timedOut)
        {
            return GetWindowTextWithTimeout(hWnd, 40, out timedOut);
        }

        public static string GetWindowTextWithTimeout(IntPtr hWnd, uint timeoutMs, out bool timedOut)
        {
            timedOut = false;
            if (hWnd == IntPtr.Zero) return "";
            uint tm = timeoutMs < 20u ? 20u : timeoutMs;
            IntPtr lenPtr;
            IntPtr ok = SendMessageTimeout(hWnd, WM_GETTEXTLENGTH, IntPtr.Zero, IntPtr.Zero, SMTO_ABORTIFHUNG, tm, out lenPtr);
            if (ok == IntPtr.Zero)
            {
                timedOut = true;
                return "";
            }
            int len = unchecked((int)lenPtr.ToInt64());
            if (len <= 0) return "";
            if (len > 4096) len = 4096;
            StringBuilder sb = new StringBuilder(len + 2);
            IntPtr ok2 = SendMessageTimeout(hWnd, WM_GETTEXT, (IntPtr)(len + 2), sb, SMTO_ABORTIFHUNG, tm, out lenPtr);
            if (ok2 == IntPtr.Zero)
            {
                timedOut = true;
                return "";
            }
            return sb.ToString();
        }

        public static void BringDialogToFrontPriority(IntPtr dialogHwnd)
        {
            if (dialogHwnd == IntPtr.Zero || !IsWindow(dialogHwnd))
                return;
            try
            {
                AllowSetForegroundWindow(-1);
                SetWindowPos(
                    dialogHwnd,
                    HisQuickHistory.Win32Helper.HWND_TOPMOST,
                    0, 0, 0, 0,
                    HisQuickHistory.Win32Helper.SWP_NOMOVE | SWP_NOSIZE | HisQuickHistory.Win32Helper.SWP_SHOWWINDOW);

                IntPtr fg = GetForegroundWindow();
                uint fgPid;
                uint fgThread = (fg != IntPtr.Zero) ? GetWindowThreadProcessId(fg, out fgPid) : 0;
                uint curThread = GetCurrentThreadId();

                bool canAttach = false;
                if (fg != IntPtr.Zero && IsWindow(fg) && fgThread != 0 && fgThread != curThread && IsWindowResponsive(fg, 100))
                {
                    IntPtr fgFocus;
                    bool fgInMenu;
                    if (!GetWindowGuiFocusAndMenuState(fg, out fgFocus, out fgInMenu) || !fgInMenu)
                        canAttach = true;
                }

                if (canAttach)
                {
                    bool attached = false;
                    try
                    {
                        attached = AttachThreadInput(curThread, fgThread, true);
                        SetForegroundWindow(dialogHwnd);
                        BringWindowToTop(dialogHwnd);
                    }
                    finally
                    {
                        if (attached)
                            AttachThreadInput(curThread, fgThread, false);
                    }
                }
                else
                {
                    SetForegroundWindow(dialogHwnd);
                    BringWindowToTop(dialogHwnd);
                }
            }
            catch
            {
            }
        }

        public static List<IntPtr> GetTopLevelWindowsForPid(int pid)
        {
            return GetAllTopLevelWindowsForPid(pid, false);
        }

        public static List<IntPtr> GetAllTopLevelWindowsForPid(int pid, bool includeHidden)
        {
            List<IntPtr> result = new List<IntPtr>();
            EnumWindows(delegate(IntPtr hWnd, IntPtr lParam)
            {
                if (!includeHidden && !IsWindowVisible(hWnd)) return true;
                uint wpid;
                GetWindowThreadProcessId(hWnd, out wpid);
                if (unchecked((int)wpid) == pid)
                {
                    if (includeHidden)
                    {
                        result.Add(hWnd);
                    }
                    else
                    {
                        RECT rc;
                        GetWindowRect(hWnd, out rc);
                        if (rc.Width > 0 && rc.Height > 0)
                            result.Add(hWnd);
                    }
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
                // Because WM_NULL (SMTO_BLOCK) just completed on the target UI thread,
                // any earlier synchronous WM_GETCONTROLNAME call has finished — safe to reuse the same buffer.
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

        public static List<HisControlInfo> ScanWindowControls(IntPtr rootHwnd, int pid)
        {
            return ScanWindowControls(rootHwnd, pid, 0);
        }

        public static List<HisControlInfo> ScanWindowControls(IntPtr rootHwnd, int pid, int maxControls)
        {
            List<HisControlInfo> list = new List<HisControlInfo>();
            if (rootHwnd == IntPtr.Zero || !IsWindow(rootHwnd))
                return list;

            // Fast-exit when target window is busy so we never stall on 180 x timeout cascades
            if (pid != _currentPid && !IsWindowResponsive(rootHwnd, 60))
                return list;

            bool isSameProcess = (pid == _currentPid);
            byte[] localBuf = new byte[1024];

            if (isSameProcess)
            {
                int consecutiveTimeouts = 0;
                EnumChildWindows(rootHwnd, delegate(IntPtr hWnd, IntPtr lParam)
                {
                    HisControlInfo info = new HisControlInfo();
                    info.Hwnd = hWnd;
                    info.ParentHwnd = GetParent(hWnd);
                    info.ClassName = GetWindowClassName(hWnd);
                    info.Visible = IsWindowVisible(hWnd);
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
                        if (nameTimedOut)
                            consecutiveTimeouts++;
                        else
                            consecutiveTimeouts = 0;
                    }

                    list.Add(info);
                    if (consecutiveTimeouts >= 2)
                        return false;
                    if (maxControls > 0 && list.Count >= maxControls)
                        return false;
                    return true;
                }, IntPtr.Zero);
                return list;
            }

            RemoteBufferEntry entry = GetOrCreateRemoteBuffer(pid);
            lock (entry.SyncRoot)
            {
                // IsWindowResponsive(rootHwnd, 60) already returned true above for remote PIDs
                bool hasRemote = EnsureRemoteBufferLocked(entry, true);
                IntPtr hProc = hasRemote ? entry.ProcessHandle : IntPtr.Zero;
                IntPtr remoteBuf = hasRemote ? entry.RemoteBuffer : IntPtr.Zero;
                int consecutiveTimeouts = 0;

                EnumChildWindows(rootHwnd, delegate(IntPtr hWnd, IntPtr lParam)
                {
                    HisControlInfo info = new HisControlInfo();
                    info.Hwnd = hWnd;
                    info.ParentHwnd = GetParent(hWnd);
                    info.ClassName = GetWindowClassName(hWnd);
                    info.Visible = IsWindowVisible(hWnd);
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
                    if (consecutiveTimeouts >= 2)
                        return false;
                    if (maxControls > 0 && list.Count >= maxControls)
                        return false;
                    return true;
                }, IntPtr.Zero);
            }

            return list;
        }

        public static string GetSingleControlName(IntPtr hWnd, int pid)
        {
            if (hWnd == IntPtr.Zero || !IsWindow(hWnd)) return "";
            if (pid == _currentPid)
            {
                StringBuilder sb = new StringBuilder(512);
                IntPtr res;
                SendMessageTimeout(hWnd, WM_GETCONTROLNAME, (IntPtr)512, sb, SMTO_ABORTIFHUNG, 120, out res);
                return sb.ToString();
            }

            RemoteBufferEntry entry = GetOrCreateRemoteBuffer(pid);
            byte[] localBuf = new byte[1024];
            IntPtr root = GetAncestor(hWnd, GA_ROOT);
            if (root == IntPtr.Zero) root = hWnd;
            bool responsive = IsWindowResponsive(root, 60);
            lock (entry.SyncRoot)
            {
                if (!EnsureRemoteBufferLocked(entry, responsive))
                    return "";
                bool timedOut;
                string name = ReadControlName(hWnd, false, entry.ProcessHandle, entry.RemoteBuffer, localBuf, out timedOut);
                if (timedOut)
                    entry.Tainted = true;
                return name;
            }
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
                IntPtr lParam = MakeLParam(cx, cy);
                PostMessage(hWnd, WM_LBUTTONDOWN, (IntPtr)1, lParam);
                Thread.Sleep(25);
                PostMessage(hWnd, WM_LBUTTONUP, IntPtr.Zero, lParam);
            }
        }

        public static void ClickControlMouseAsync(IntPtr hWnd)
        {
            if (hWnd == IntPtr.Zero || !IsWindow(hWnd)) return;
            RECT rc;
            GetClientRect(hWnd, out rc);
            int cx = Math.Max(1, rc.Width / 2);
            int cy = Math.Max(1, rc.Height / 2);
            IntPtr lParam = MakeLParam(cx, cy);
            PostMessage(hWnd, WM_LBUTTONDOWN, (IntPtr)1, lParam);
            Thread.Sleep(25);
            PostMessage(hWnd, WM_LBUTTONUP, IntPtr.Zero, lParam);
        }

        public static void PhysicalClickScreenPoint(int x, int y)
        {
            POINT oldPt;
            GetCursorPos(out oldPt);
            SetCursorPos(x, y);
            Thread.Sleep(20);
            mouse_event(0x0002, 0, 0, 0, UIntPtr.Zero); // MOUSEEVENTF_LEFTDOWN
            Thread.Sleep(25);
            mouse_event(0x0004, 0, 0, 0, UIntPtr.Zero); // MOUSEEVENTF_LEFTUP
            Thread.Sleep(20);
            SetCursorPos(oldPt.X, oldPt.Y);
        }

        public static List<string> ReadComboItems(IntPtr comboHwnd)
        {
            List<string> items = new List<string>();
            if (comboHwnd == IntPtr.Zero || !IsWindow(comboHwnd)) return items;

            IntPtr res;
            IntPtr ok = SendMessageTimeout(comboHwnd, CB_GETCOUNT, IntPtr.Zero, IntPtr.Zero, SMTO_ABORTIFHUNG, 150, out res);
            if (ok == IntPtr.Zero) return items;
            int count = unchecked((int)res.ToInt64());
            if (count <= 0 || count > 2000) return items;

            int consecutiveTimeouts = 0;
            for (int i = 0; i < count; i++)
            {
                IntPtr lenPtr;
                ok = SendMessageTimeout(comboHwnd, CB_GETLBTEXTLEN, (IntPtr)i, IntPtr.Zero, SMTO_ABORTIFHUNG, 120, out lenPtr);
                if (ok == IntPtr.Zero)
                {
                    consecutiveTimeouts++;
                    if (consecutiveTimeouts >= 2)
                        return new List<string>();
                    continue;
                }
                int len = unchecked((int)lenPtr.ToInt64());
                if (len < 0)
                {
                    consecutiveTimeouts = 0;
                    continue;
                }
                StringBuilder sb = new StringBuilder(len + 4);
                IntPtr okText = SendMessageTimeout(comboHwnd, CB_GETLBTEXT, (IntPtr)i, sb, SMTO_ABORTIFHUNG, 120, out lenPtr);
                if (okText == IntPtr.Zero)
                {
                    consecutiveTimeouts++;
                    if (consecutiveTimeouts >= 2)
                        return new List<string>();
                    continue;
                }
                consecutiveTimeouts = 0;
                items.Add(sb.ToString());
            }
            return items;
        }

        public static bool TryGetComboSelectedIndex(IntPtr comboHwnd, out int selectedIndex)
        {
            selectedIndex = -1;
            if (comboHwnd == IntPtr.Zero || !IsWindow(comboHwnd)) return false;
            IntPtr res;
            IntPtr ok = SendMessageTimeout(comboHwnd, CB_GETCURSEL, IntPtr.Zero, IntPtr.Zero, SMTO_ABORTIFHUNG, 120, out res);
            if (ok == IntPtr.Zero) return false;
            selectedIndex = unchecked((int)res.ToInt64());
            return true;
        }

        public static int GetComboSelectedIndex(IntPtr comboHwnd)
        {
            int idx;
            return TryGetComboSelectedIndex(comboHwnd, out idx) ? idx : -1;
        }

        public static bool SelectComboItem(IntPtr comboHwnd, int index)
        {
            if (comboHwnd == IntPtr.Zero || !IsWindow(comboHwnd) || index < 0)
                return false;

            IntPtr res;
            IntPtr ok = SendMessageTimeout(comboHwnd, CB_SETCURSEL, (IntPtr)index, IntPtr.Zero, SMTO_ABORTIFHUNG, 200, out res);
            if (ok == IntPtr.Zero) return false;
            int setRes = unchecked((int)res.ToInt64());
            if (setRes < 0) return false;

            IntPtr parent = GetParent(comboHwnd);
            if (parent != IntPtr.Zero)
            {
                int ctrlId = GetDlgCtrlID(comboHwnd);
                IntPtr wParamOk = MakeWParam(ctrlId, CBN_SELENDOK);
                IntPtr wParamChg = MakeWParam(ctrlId, CBN_SELCHANGE);
                SendMessageTimeout(parent, WM_COMMAND, wParamOk, comboHwnd, SMTO_ABORTIFHUNG, 200, out res);
                SendMessageTimeout(parent, WM_COMMAND, wParamChg, comboHwnd, SMTO_ABORTIFHUNG, 200, out res);
            }
            return true;
        }

        public static void EnsureGuiThread()
        {
            MSG msg;
            PeekMessage(out msg, IntPtr.Zero, 0, 0, PM_NOREMOVE);
        }

        private static bool TrySetFocusCrossThread(IntPtr rootHwnd, IntPtr targetFocusHwnd, out bool focusChanged)
        {
            focusChanged = false;
            if (rootHwnd == IntPtr.Zero || targetFocusHwnd == IntPtr.Zero || !IsWindow(rootHwnd) || !IsWindow(targetFocusHwnd))
                return false;

            uint targetPid;
            uint targetThread = GetWindowThreadProcessId(targetFocusHwnd, out targetPid);
            if (targetThread == 0)
                targetThread = GetWindowThreadProcessId(rootHwnd, out targetPid);

            uint curThread = GetCurrentThreadId();
            if (targetThread == curThread)
            {
                if (GetActiveWindow() != rootHwnd)
                    SetActiveWindow(rootHwnd);
                if (GetFocus() != targetFocusHwnd)
                {
                    SetFocus(targetFocusHwnd);
                    focusChanged = true;
                }
                return true;
            }

            if (!IsWindowResponsive(rootHwnd, 150))
                return false;

            GUITHREADINFO gti = new GUITHREADINFO();
            gti.cbSize = Marshal.SizeOf(typeof(GUITHREADINFO));
            if (GetGUIThreadInfo(targetThread, ref gti))
            {
                if (gti.hwndFocus == targetFocusHwnd)
                {
                    focusChanged = false;
                    return true;
                }
                if (gti.hwndCapture != IntPtr.Zero || (gti.flags & GUI_INMENUMODE) != 0)
                {
                    focusChanged = false;
                    return false;
                }
            }

            // Never allow two FocusAttachWorker threads to attach to the same UI thread concurrently;
            // auto-recover if a previously stuck target process has exited or restarted.
            long myGen;
            lock (_focusWorkerLock)
            {
                if (_focusWorkerActive)
                {
                    if (_focusWorkerTargetPid > 0 && !IsProcessAliveFast(_focusWorkerTargetPid))
                    {
                        _focusWorkerActive = false;
                    }
                    else
                    {
                        return false;
                    }
                }
                myGen = ++_focusWorkerGen;
                _focusWorkerActive = true;
                _focusWorkerTargetThread = targetThread;
                _focusWorkerTargetPid = unchecked((int)targetPid);
            }

            bool changed = false;
            bool done = false;
            Thread focusWorker = new Thread(delegate()
            {
                EnsureGuiThread();
                uint workerThread = GetCurrentThreadId();
                bool attached = false;
                try
                {
                    if (targetThread != 0 && targetThread != workerThread)
                        attached = AttachThreadInput(workerThread, targetThread, true);

                    if (GetActiveWindow() != rootHwnd)
                        SetActiveWindow(rootHwnd);

                    if (GetFocus() != targetFocusHwnd)
                    {
                        SetFocus(targetFocusHwnd);
                        changed = true;
                    }
                    done = true;
                }
                catch
                {
                }
                finally
                {
                    if (attached)
                        AttachThreadInput(workerThread, targetThread, false);
                    lock (_focusWorkerLock)
                    {
                        if (_focusWorkerGen == myGen)
                            _focusWorkerActive = false;
                    }
                }
            });
            focusWorker.IsBackground = true;
            focusWorker.Name = "FocusAttachWorker";
            focusWorker.Start();

            bool joined = focusWorker.Join(1500);
            if (joined && done)
            {
                focusChanged = changed;
                return true;
            }
            return false;
        }

        public static bool CommitFocusedEditor(IntPtr rootHwnd, IntPtr targetFocusHwnd, int settleMs)
        {
            bool changed;
            bool ok = TrySetFocusCrossThread(rootHwnd, targetFocusHwnd, out changed);

            if (changed && settleMs > 0)
                Thread.Sleep(settleMs);
            if (changed || !ok)
                IsWindowResponsive(rootHwnd, 500);
            return changed;
        }

        public static bool EnsureEditorCommitted(IntPtr rootHwnd, IntPtr targetFocusHwnd, int settleMs)
        {
            bool changed;
            bool ok = TrySetFocusCrossThread(rootHwnd, targetFocusHwnd, out changed);
            if (!ok)
            {
                Thread.Sleep(100);
                ok = TrySetFocusCrossThread(rootHwnd, targetFocusHwnd, out changed);
            }

            if (changed && settleMs > 0)
                Thread.Sleep(settleMs);
            if (changed || !ok)
                IsWindowResponsive(rootHwnd, 500);
            return ok;
        }

        public static bool GetWindowGuiFocusAndMenuState(IntPtr rootHwnd, out IntPtr focusedHwnd, out bool inMenuOrCapture)
        {
            focusedHwnd = IntPtr.Zero;
            inMenuOrCapture = false;
            if (rootHwnd == IntPtr.Zero || !IsWindow(rootHwnd))
                return false;

            uint pid;
            uint tid = GetWindowThreadProcessId(rootHwnd, out pid);
            if (tid == 0)
                return false;

            GUITHREADINFO gti = new GUITHREADINFO();
            gti.cbSize = Marshal.SizeOf(typeof(GUITHREADINFO));
            if (!GetGUIThreadInfo(tid, ref gti))
                return false;

            focusedHwnd = gti.hwndFocus;
            inMenuOrCapture = ((gti.flags & GUI_INMENUMODE) != 0 ||
                               gti.hwndCapture != IntPtr.Zero ||
                               gti.hwndMenuOwner != IntPtr.Zero);
            return true;
        }

        public static bool IsButtonChecked(IntPtr btnHwnd)
        {
            if (btnHwnd == IntPtr.Zero || !IsWindow(btnHwnd))
                return false;
            IntPtr res;
            IntPtr ok = SendMessageTimeout(btnHwnd, BM_GETCHECK, IntPtr.Zero, IntPtr.Zero, SMTO_ABORTIFHUNG, 40, out res);
            return ok != IntPtr.Zero && res.ToInt64() == 1;
        }

        public static bool TryParseHisDateTime(string text, out DateTime parsed, out bool hasSeconds)
        {
            parsed = DateTime.MinValue;
            hasSeconds = true;
            if (string.IsNullOrWhiteSpace(text))
                return false;

            string trimmed = text.Trim();
            string[] formats = new string[] {
                "dd/MM/yyyy HH:mm:ss",
                "d/M/yyyy HH:mm:ss",
                "dd/MM/yyyy HH:mm",
                "d/M/yyyy HH:mm",
                "dd/MM/yyyy H:mm:ss",
                "dd/MM/yyyy H:mm"
            };
            bool ok = DateTime.TryParseExact(trimmed, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out parsed);
            if (!ok)
            {
                ok = DateTime.TryParse(trimmed, new CultureInfo("vi-VN"), DateTimeStyles.None, out parsed);
            }
            if (!ok) return false;
            hasSeconds = (trimmed.Length > 16);
            return true;
        }

        public static bool TrySetApprovalDateTime(IntPtr dateEntryHwnd, DateTime newDt, bool hasSeconds, IntPtr focusAfterHwnd, out string oldVal, out string newVal)
        {
            oldVal = "";
            newVal = "";
            if (dateEntryHwnd == IntPtr.Zero || !IsWindow(dateEntryHwnd))
                return false;

            oldVal = (GetWindowTextFast(dateEntryHwnd) ?? "").Trim();
            newVal = hasSeconds ? newDt.ToString("dd/MM/yyyy HH:mm:ss", CultureInfo.InvariantCulture)
                                : newDt.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture);
            string digits = hasSeconds ? newDt.ToString("ddMMyyyyHHmmss", CultureInfo.InvariantCulture)
                                       : newDt.ToString("ddMMyyyyHHmm", CultureInfo.InvariantCulture);

            IntPtr rootHwnd = GetAncestor(dateEntryHwnd, GA_ROOT);
            if (rootHwnd == IntPtr.Zero) rootHwnd = dateEntryHwnd;

            bool focused1;
            TrySetFocusCrossThread(rootHwnd, dateEntryHwnd, out focused1);
            Thread.Sleep(35);

            // For WinForms MaskedTextBox, WM_SETTEXT desyncs native window text from MaskedTextProvider.
            // Using EM_SETSEL(0, -1) + WM_CLEAR + WM_CHAR(digits) updates both reliably without touching Clipboard.
            // All sleeps and SendMessageTimeout calls run completely detached from AttachThreadInput.
            IntPtr res;
            if (SendMessageTimeout(dateEntryHwnd, EM_SETSEL, IntPtr.Zero, (IntPtr)(-1), SMTO_ABORTIFHUNG, 150, out res) == IntPtr.Zero)
                return false;
            if (SendMessageTimeout(dateEntryHwnd, WM_CLEAR, IntPtr.Zero, IntPtr.Zero, SMTO_ABORTIFHUNG, 150, out res) == IntPtr.Zero)
                return false;
            Thread.Sleep(20);
            for (int i = 0; i < digits.Length; i++)
            {
                if (SendMessageTimeout(dateEntryHwnd, WM_CHAR, (IntPtr)digits[i], IntPtr.Zero, SMTO_ABORTIFHUNG, 120, out res) == IntPtr.Zero)
                    return false;
            }
            Thread.Sleep(35);
            string readBack = (GetWindowTextFast(dateEntryHwnd) ?? "").Trim();

            if (focusAfterHwnd != IntPtr.Zero && IsWindow(focusAfterHwnd))
            {
                bool focused2;
                TrySetFocusCrossThread(rootHwnd, focusAfterHwnd, out focused2);
                Thread.Sleep(60);
            }

            return MatchesDateMinute(readBack, newDt);
        }

        public static bool TryIncrementApprovalMinute(IntPtr dateEntryHwnd, IntPtr focusAfterHwnd, out string oldVal, out string newVal)
        {
            oldVal = "";
            newVal = "";
            if (dateEntryHwnd == IntPtr.Zero || !IsWindow(dateEntryHwnd))
                return false;

            oldVal = (GetWindowTextFast(dateEntryHwnd) ?? "").Trim();
            DateTime dt;
            bool hasSeconds;
            if (!TryParseHisDateTime(oldVal, out dt, out hasSeconds))
                return false;

            return TrySetApprovalDateTime(dateEntryHwnd, dt.AddMinutes(1), hasSeconds, focusAfterHwnd, out oldVal, out newVal);
        }

        private static bool MatchesDateMinute(string text, DateTime expected)
        {
            if (string.IsNullOrEmpty(text)) return false;
            string[] formats = new string[] {
                "dd/MM/yyyy HH:mm:ss",
                "d/M/yyyy HH:mm:ss",
                "dd/MM/yyyy HH:mm",
                "d/M/yyyy HH:mm",
                "dd/MM/yyyy H:mm:ss",
                "dd/MM/yyyy H:mm"
            };
            DateTime parsed;
            if (!DateTime.TryParseExact(text.Trim(), formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out parsed))
                return false;
            return parsed.Year == expected.Year &&
                   parsed.Month == expected.Month &&
                   parsed.Day == expected.Day &&
                   parsed.Hour == expected.Hour &&
                   parsed.Minute == expected.Minute;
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

        public static bool IsSensitivePinOrPasswordDialog(IntPtr hWnd)
        {
            if (hWnd == IntPtr.Zero || !IsWindow(hWnd)) return false;

            string title = (GetWindowTextFast(hWnd) ?? "").Trim();
            if (!string.IsNullOrEmpty(title) &&
                title.IndexOf("RPT09", StringComparison.OrdinalIgnoreCase) < 0 &&
                title.IndexOf("Xem phiếu", StringComparison.OrdinalIgnoreCase) < 0)
            {
                if (title.IndexOf("PIN", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    title.IndexOf("Token", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    title.IndexOf("Mật khẩu", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    title.IndexOf("Password", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    title.IndexOf("SmartCard", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    title.IndexOf("Chứng thư", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    title.IndexOf("Đăng nhập", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
            }

            bool hasPasswordEdit = false;
            int inspected = 0;
            try
            {
                EnumChildWindows(hWnd, delegate(IntPtr child, IntPtr lParam)
                {
                    inspected++;
                    if (IsWindowVisible(child))
                    {
                        string cls = GetWindowClassName(child);
                        if (cls.IndexOf("EDIT", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            int style = GetWindowLong(child, GWL_STYLE);
                            if ((style & ES_PASSWORD) != 0)
                            {
                                hasPasswordEdit = true;
                                return false;
                            }
                        }
                    }
                    return inspected < 64;
                }, IntPtr.Zero);
            }
            catch { }
            return hasPasswordEdit;
        }

        public static void ShowTopMostError(string title, string message)
        {
            ModernAlertDialog.ShowPriorityModal(title, message, ModernAlertKind.Error);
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

    public static class WindowCloakManager
    {
        private class CloakedWindowState
        {
            public int OriginalExStyle;
            public int OriginalLeft;
            public int OriginalTop;
            public bool HasOriginalPos;
            public bool MovedOffscreen;
            public bool AlphaApplied;
        }

        private class CloakSession
        {
            public int Pid;
            public IntPtr MainHwnd;
            public HashSet<IntPtr> IgnoreWindows;
            public HashSet<IntPtr> PreExistingHidden;
            public Dictionary<IntPtr, CloakedWindowState> Cloaked;
            public volatile bool Active;
            public volatile bool HookReady;
            public ManualResetEventSlim HookQueueReady;
            public uint HookThreadId;
            public Thread HookThread;
            public Win32Interop.WinEventDelegate HookProc;
        }

        private static readonly object _lock = new object();
        private static readonly Dictionary<int, CloakSession> _sessions = new Dictionary<int, CloakSession>();
        private static readonly Dictionary<IntPtr, CloakedWindowState> _standaloneStates = new Dictionary<IntPtr, CloakedWindowState>();

        public static void InstallHook()
        {
            // No-op: hooks are scoped strictly to active Fast-Mode sessions (zero idle overhead).
        }

        public static void UninstallHook()
        {
            List<int> activePids = new List<int>();
            lock (_lock)
            {
                foreach (int pid in _sessions.Keys)
                    activePids.Add(pid);
            }
            for (int i = 0; i < activePids.Count; i++)
                EndSession(activePids[i], true);
        }

        private static bool ShouldSkipSystemClass(string cls)
        {
            if (string.IsNullOrEmpty(cls)) return false;
            return cls.IndexOf("IME", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   cls.IndexOf("MSCTFIME", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   cls.IndexOf("GDI+ Hook", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   cls.IndexOf(".NET-Broadcast", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   cls.IndexOf("SysShadow", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   cls.IndexOf("tooltips_class", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   cls.IndexOf("ComboLBox", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   cls.IndexOf("#32768", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   cls.IndexOf("OleMainThreadWnd", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   cls.IndexOf("CicMarshalWnd", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   cls.IndexOf("CiceroUIWnd", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   cls.IndexOf("WindowsForms10.Window.20808.", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   cls.IndexOf("WindowsForms10.Window.0.", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public static void BeginSession(int pid, IntPtr mainHwnd, IEnumerable<IntPtr> ignoreWindows)
        {
            CloakSession oldSession = null;
            CloakSession session = new CloakSession();
            session.Pid = pid;
            session.MainHwnd = mainHwnd;
            session.IgnoreWindows = new HashSet<IntPtr>();
            session.PreExistingHidden = new HashSet<IntPtr>();
            if (ignoreWindows != null)
            {
                foreach (IntPtr h in ignoreWindows)
                    session.IgnoreWindows.Add(h);
            }
            session.IgnoreWindows.Add(mainHwnd);

            List<IntPtr> allNow = Win32Interop.GetAllTopLevelWindowsForPid(pid, true);
            for (int i = 0; i < allNow.Count; i++)
            {
                IntPtr h = allNow[i];
                if (h == mainHwnd || session.IgnoreWindows.Contains(h)) continue;
                if (!Win32Interop.IsWindowVisible(h))
                {
                    session.PreExistingHidden.Add(h);
                }
            }

            session.Cloaked = new Dictionary<IntPtr, CloakedWindowState>();
            session.Active = true;
            session.HookQueueReady = new ManualResetEventSlim(false);
            session.HookProc = delegate(IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
            {
                HandleSessionWinEvent(session, eventType, hwnd, idObject, idChild);
            };

            lock (_lock)
            {
                if (_sessions.TryGetValue(pid, out oldSession))
                {
                    oldSession.Active = false;
                }
                _sessions[pid] = session;
            }
            if (oldSession != null)
            {
                StopSessionHookThread(oldSession);
            }

            // Dedicated event-driven hook thread strictly scoped to target HIS PID & EVENT_OBJECT_SHOW only
            Thread hookThread = new Thread(delegate()
            {
                Win32Interop.EnsureGuiThread();
                session.HookThreadId = Win32Interop.GetCurrentThreadId();
                try { session.HookQueueReady.Set(); } catch { }

                if (!session.Active)
                {
                    session.HookReady = true;
                    return;
                }

                IntPtr hHook = Win32Interop.SetWinEventHook(
                    Win32Interop.EVENT_OBJECT_SHOW,
                    Win32Interop.EVENT_OBJECT_SHOW,
                    IntPtr.Zero,
                    session.HookProc,
                    unchecked((uint)pid),
                    0,
                    Win32Interop.WINEVENT_OUTOFCONTEXT);
                session.HookReady = true;

                try
                {
                    if (!session.Active) return;
                    Win32Interop.MSG msg;
                    while (session.Active && Win32Interop.GetMessage(out msg, IntPtr.Zero, 0, 0) > 0)
                    {
                        Win32Interop.TranslateMessage(ref msg);
                        Win32Interop.DispatchMessage(ref msg);
                    }
                }
                finally
                {
                    if (hHook != IntPtr.Zero)
                        Win32Interop.UnhookWinEvent(hHook);
                }
            });
            hookThread.IsBackground = true;
            hookThread.Name = "ScopedCloakHook_" + pid;
            session.HookThread = hookThread;
            hookThread.Start();

            int waited = 0;
            while (!session.HookReady && session.Active && waited < 150)
            {
                Thread.Sleep(5);
                waited += 5;
            }
        }

        private static void StopSessionHookThread(CloakSession session)
        {
            if (session == null) return;
            try
            {
                if (session.HookQueueReady != null)
                    session.HookQueueReady.Wait(150);
            }
            catch { }

            if (session.HookThreadId != 0)
            {
                for (int i = 0; i < 3; i++)
                {
                    if (Win32Interop.PostThreadMessage(session.HookThreadId, Win32Interop.WM_QUIT, IntPtr.Zero, IntPtr.Zero))
                        break;
                    Thread.Sleep(10);
                }
            }
            if (session.HookThread != null && session.HookThread != Thread.CurrentThread)
            {
                try { session.HookThread.Join(300); } catch { }
            }
            try
            {
                if (session.HookQueueReady != null)
                    session.HookQueueReady.Dispose();
            }
            catch { }
        }

        private static void HandleSessionWinEvent(CloakSession session, uint eventType, IntPtr hwnd, int idObject, int idChild)
        {
            if (!session.Active || eventType != Win32Interop.EVENT_OBJECT_SHOW || hwnd == IntPtr.Zero || idObject != 0 || idChild != 0)
                return;

            if (!Win32Interop.IsWindowVisible(hwnd))
                return;

            IntPtr parent = Win32Interop.GetParent(hwnd);
            IntPtr root = Win32Interop.GetAncestor(hwnd, Win32Interop.GA_ROOT);
            if (parent != IntPtr.Zero && root != hwnd)
                return;

            Win32Interop.RECT rc;
            Win32Interop.GetWindowRect(hwnd, out rc);
            if (rc.Width <= 20 || rc.Height <= 20)
                return;

            bool shouldCloak = false;
            lock (_lock)
            {
                if (session.Active && hwnd != session.MainHwnd && !session.IgnoreWindows.Contains(hwnd))
                {
                    if (session.Cloaked.ContainsKey(hwnd) || !session.PreExistingHidden.Contains(hwnd))
                    {
                        shouldCloak = true;
                    }
                }
            }

            if (shouldCloak)
            {
                string cls = Win32Interop.GetWindowClassName(hwnd);
                if (!ShouldSkipSystemClass(cls))
                    CloakWindowInternal(hwnd, session);
            }
        }

        public static void SweepPid(int pid)
        {
            CloakSession session;
            lock (_lock)
            {
                if (!_sessions.TryGetValue(pid, out session) || !session.Active)
                    return;
            }

            // Visible top-level windows only — never mutate hidden system/WinForms helper windows
            List<IntPtr> visibleWins = Win32Interop.GetAllTopLevelWindowsForPid(pid, false);
            for (int i = 0; i < visibleWins.Count; i++)
            {
                IntPtr h = visibleWins[i];
                if (h == IntPtr.Zero || h == session.MainHwnd) continue;

                Win32Interop.RECT rc;
                Win32Interop.GetWindowRect(h, out rc);
                if (rc.Width <= 20 || rc.Height <= 20) continue;

                bool shouldEnforce = false;
                lock (_lock)
                {
                    if (!_sessions.ContainsKey(pid) || !session.Active)
                        return;
                    if (session.IgnoreWindows.Contains(h))
                        continue;

                    shouldEnforce = true;
                }

                if (shouldEnforce)
                {
                    string cls = Win32Interop.GetWindowClassName(h);
                    if (ShouldSkipSystemClass(cls))
                        continue;
                    CloakWindowInternal(h, session);
                }
            }
        }

        public static bool CloakWindow(IntPtr hWnd)
        {
            return CloakWindowInternal(hWnd, null);
        }

        private static bool CloakWindowInternal(IntPtr hWnd, CloakSession session)
        {
            if (hWnd == IntPtr.Zero || !Win32Interop.IsWindow(hWnd) || !Win32Interop.IsWindowVisible(hWnd))
                return false;

            string cls = Win32Interop.GetWindowClassName(hWnd);
            if (ShouldSkipSystemClass(cls))
                return false;

            // Never cloak USB Token PIN / password dialogs (would freeze eHospital invisibly!)
            if (Win32Interop.IsSensitivePinOrPasswordDialog(hWnd))
                return false;

            Win32Interop.RECT rc;
            Win32Interop.GetWindowRect(hWnd, out rc);
            if (rc.Width <= 20 || rc.Height <= 20)
                return false;

            int curEx = Win32Interop.GetWindowLong(hWnd, Win32Interop.GWL_EXSTYLE);
            CloakedWindowState state = null;
            bool needAlpha = false;
            bool needMove = false;

            lock (_lock)
            {
                Dictionary<IntPtr, CloakedWindowState> map = (session != null) ? session.Cloaked : _standaloneStates;
                if (!map.TryGetValue(hWnd, out state))
                {
                    state = new CloakedWindowState();
                    state.OriginalExStyle = curEx;
                    if (rc.Left > -5000 && rc.Top > -5000)
                    {
                        state.OriginalLeft = rc.Left;
                        state.OriginalTop = rc.Top;
                        state.HasOriginalPos = true;
                    }
                    map[hWnd] = state;
                }
                else if (!state.HasOriginalPos && rc.Left > -5000 && rc.Top > -5000)
                {
                    state.OriginalLeft = rc.Left;
                    state.OriginalTop = rc.Top;
                    state.HasOriginalPos = true;
                }

                needAlpha = !state.AlphaApplied ||
                    (curEx & Win32Interop.WS_EX_LAYERED) == 0 ||
                    (curEx & Win32Interop.WS_EX_TOOLWINDOW) == 0 ||
                    (curEx & Win32Interop.WS_EX_APPWINDOW) != 0;
                if (needAlpha) state.AlphaApplied = true;

                needMove = !state.MovedOffscreen && !Win32Interop.IsZoomed(hWnd) && rc.Left > -5000;
                if (needMove) state.MovedOffscreen = true;
            }

            // 1. Enforce layered zero-opacity + hide from taskbar (no SetWindowRgn / no WS_EX_TRANSPARENT
            //    so custom WinForms/DevExpress button hit-testing and painting never glitch or stall)
            bool alphaOk = true;
            if (needAlpha)
            {
                int newEx = (curEx | Win32Interop.WS_EX_LAYERED | Win32Interop.WS_EX_TOOLWINDOW) & ~Win32Interop.WS_EX_APPWINDOW;
                Win32Interop.SetWindowLong(hWnd, Win32Interop.GWL_EXSTYLE, newEx);
                alphaOk = Win32Interop.SetLayeredWindowAttributes(hWnd, 0, 0, Win32Interop.LWA_ALPHA);
                if (!alphaOk)
                {
                    lock (_lock) { state.AlphaApplied = false; }
                }
            }

            // 2. Push non-maximized windows off-screen AT MOST ONCE using SWP_ASYNCWINDOWPOS to avoid cross-process deadlock
            if (needMove)
            {
                Win32Interop.SetWindowPos(
                    hWnd,
                    IntPtr.Zero,
                    -16000,
                    -16000,
                    0,
                    0,
                    Win32Interop.SWP_NOSIZE | Win32Interop.SWP_NOZORDER | Win32Interop.SWP_NOACTIVATE | Win32Interop.SWP_NOSENDCHANGING | Win32Interop.SWP_ASYNCWINDOWPOS);
            }

            return alphaOk;
        }

        public static void UncloakWindow(IntPtr hWnd)
        {
            if (hWnd == IntPtr.Zero) return;
            CloakedWindowState st = null;
            lock (_lock)
            {
                if (_standaloneStates.TryGetValue(hWnd, out st))
                {
                    _standaloneStates.Remove(hWnd);
                }
                else
                {
                    foreach (CloakSession session in _sessions.Values)
                    {
                        if (session.Cloaked.TryGetValue(hWnd, out st))
                        {
                            session.Cloaked.Remove(hWnd);
                            break;
                        }
                    }
                }
            }
            RestoreWindowState(hWnd, st);
        }

        public static void UncloakAllForPid(int pid)
        {
            List<KeyValuePair<IntPtr, CloakedWindowState>> items = new List<KeyValuePair<IntPtr, CloakedWindowState>>();
            lock (_lock)
            {
                CloakSession session;
                if (_sessions.TryGetValue(pid, out session))
                {
                    foreach (KeyValuePair<IntPtr, CloakedWindowState> kv in session.Cloaked)
                        items.Add(kv);
                    session.Cloaked.Clear();
                }
            }
            for (int i = 0; i < items.Count; i++)
            {
                RestoreWindowState(items[i].Key, items[i].Value);
            }
        }

        public static void EndSession(int pid, bool uncloakRemaining)
        {
            CloakSession session = null;
            List<KeyValuePair<IntPtr, CloakedWindowState>> items = new List<KeyValuePair<IntPtr, CloakedWindowState>>();
            lock (_lock)
            {
                if (_sessions.TryGetValue(pid, out session))
                {
                    session.Active = false;
                    // Always collect every cloaked window so live modal popups can never stay invisibly stuck
                    foreach (KeyValuePair<IntPtr, CloakedWindowState> kv in session.Cloaked)
                        items.Add(kv);
                    session.Cloaked.Clear();
                    _sessions.Remove(pid);
                }
            }
            if (session != null)
            {
                StopSessionHookThread(session);
            }
            for (int i = 0; i < items.Count; i++)
            {
                IntPtr h = items[i].Key;
                if (Win32Interop.IsWindow(h) && (uncloakRemaining || Win32Interop.IsWindowVisible(h)))
                {
                    RestoreWindowState(h, items[i].Value);
                }
            }
        }

        private static void RestoreWindowState(IntPtr hWnd, CloakedWindowState st)
        {
            if (hWnd == IntPtr.Zero || !Win32Interop.IsWindow(hWnd))
                return;

            Win32Interop.SetLayeredWindowAttributes(hWnd, 0, 255, Win32Interop.LWA_ALPHA);
            if (st != null)
            {
                Win32Interop.SetWindowLong(hWnd, Win32Interop.GWL_EXSTYLE, st.OriginalExStyle);
                if (st.MovedOffscreen && !Win32Interop.IsZoomed(hWnd))
                {
                    int targetX = (st.HasOriginalPos && st.OriginalLeft > -3000) ? st.OriginalLeft : 120;
                    int targetY = (st.HasOriginalPos && st.OriginalTop > -3000) ? st.OriginalTop : 80;
                    Win32Interop.SetWindowPos(
                        hWnd,
                        IntPtr.Zero,
                        targetX,
                        targetY,
                        0,
                        0,
                        Win32Interop.SWP_NOSIZE | Win32Interop.SWP_NOZORDER | Win32Interop.SWP_NOACTIVATE | Win32Interop.SWP_ASYNCWINDOWPOS);
                }
            }
        }
    }
}
