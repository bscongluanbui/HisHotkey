using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Accessibility;

namespace HisStats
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
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT
        {
            public int X;
            public int Y;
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

        public const uint PM_NOREMOVE = 0x0000;
        public const uint WM_NULL = 0x0000;
        public const uint WM_SETTEXT = 0x000C;
        public const uint WM_GETTEXT = 0x000D;
        public const uint WM_GETTEXTLENGTH = 0x000E;
        public const uint WM_CLOSE = 0x0010;
        public const uint WM_CANCELMODE = 0x001F;
        public const uint WM_KEYDOWN = 0x0100;
        public const uint WM_KEYUP = 0x0101;
        public const uint WM_CHAR = 0x0102;
        public const uint WM_COMMAND = 0x0111;
        public const uint WM_LBUTTONDOWN = 0x0201;
        public const uint WM_LBUTTONUP = 0x0202;
        public const uint WM_CLEAR = 0x0303;
        public const uint BM_CLICK = 0x00F5;
        public const uint EM_SETSEL = 0x00B1;
        public const uint CB_GETCOUNT = 0x0146;
        public const uint CB_GETCURSEL = 0x0147;
        public const uint CB_GETLBTEXT = 0x0148;
        public const uint CB_GETLBTEXTLEN = 0x0149;
        public const uint CB_SETCURSEL = 0x014E;
        public const int CBN_SELCHANGE = 1;
        public const int CBN_EDITCHANGE = 5;
        public const int CBN_SELENDOK = 9;
        public const int EN_CHANGE = 0x0300;
        public const int VK_RETURN = 0x0D;
        public const int VK_ESCAPE = 0x1B;
        public const int VK_DELETE = 0x2E;
        public const uint GA_ROOT = 2;
        public const uint GW_HWNDPREV = 3;
        public const uint SMTO_BLOCK = 0x0001;
        public const uint SMTO_ABORTIFHUNG = 0x0002;
        public const int GWL_EXSTYLE = -20;
        public const int WS_EX_TOOLWINDOW = 0x00000080;
        public const int WS_EX_LAYERED = 0x00080000;
        public const int WS_EX_NOACTIVATE = 0x08000000;
        public const uint LWA_ALPHA = 0x00000002;
        public const uint SWP_NOSIZE = 0x0001;
        public const uint SWP_NOMOVE = 0x0002;
        public const uint SWP_NOZORDER = 0x0004;
        public const uint SWP_NOACTIVATE = 0x0010;
        public const uint SWP_SHOWWINDOW = 0x0040;
        public const uint SWP_HIDEWINDOW = 0x0080;
        public const int SW_SHOWNOACTIVATE = 4;
        public const int SW_HIDE = 0;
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
        public const int STATE_SYSTEM_SELECTED = 0x00000002;
        public const uint MB_OK = 0x00000000;
        public const uint MB_ICONINFORMATION = 0x00000040;
        public const uint MB_TOPMOST = 0x00040000;
        public const uint MB_SETFOREGROUND = 0x00010000;

        public static readonly IntPtr HWND_BROADCAST = (IntPtr)0xFFFF;
        public static readonly IntPtr HWND_TOPMOST = (IntPtr)(-1);
        public static readonly IntPtr HWND_NOTOPMOST = (IntPtr)(-2);
        public static readonly Guid IID_IAccessible = new Guid("618736E0-3C3D-11CF-810C-00AA00389B71");
        public static readonly uint WM_GETCONTROLNAME = RegisterWindowMessage("WM_GETCONTROLNAME");
        public static readonly uint WM_SHOW_EXISTING_INSTANCE = RegisterWindowMessage("WM_HISSTATS_SHOW_EXISTING");

        private static readonly ConcurrentDictionary<int, bool> _hisPidCache = new ConcurrentDictionary<int, bool>();
        private static readonly ConcurrentDictionary<int, RemoteBufferEntry> _remoteBuffers = new ConcurrentDictionary<int, RemoteBufferEntry>();
        private static readonly int _currentPid = Process.GetCurrentProcess().Id;
        private static long _lastPidPruneTicks = 0;
        private static int _pidPruning = 0;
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

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        public static extern uint RegisterWindowMessage(string lpString);

        [DllImport("user32.dll")]
        public static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll")]
        public static extern bool EnumChildWindows(IntPtr hWndParent, EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint crKey, byte bAlpha, uint dwFlags);

        [DllImport("user32.dll", EntryPoint = "GetWindowLong", SetLastError = true)]
        private static extern int GetWindowLong32(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr", SetLastError = true)]
        private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", EntryPoint = "SetWindowLong", SetLastError = true)]
        private static extern int SetWindowLong32(IntPtr hWnd, int nIndex, int dwNewLong);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtr", SetLastError = true)]
        private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

        public static IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex)
        {
            if (IntPtr.Size == 8)
                return GetWindowLongPtr64(hWnd, nIndex);
            return new IntPtr(GetWindowLong32(hWnd, nIndex));
        }

        public static IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong)
        {
            if (IntPtr.Size == 8)
                return SetWindowLongPtr64(hWnd, nIndex, dwNewLong);
            return new IntPtr(SetWindowLong32(hWnd, nIndex, dwNewLong.ToInt32()));
        }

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
        public static extern IntPtr WindowFromPoint(POINT pt);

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
        public static extern bool SetProcessDpiAwarenessContext(IntPtr value);

        [DllImport("user32.dll")]
        public static extern bool SetProcessDPIAware();

        public static void EnablePerMonitorDpiAwareness()
        {
            try
            {
                if (SetProcessDpiAwarenessContext(new IntPtr(-4)))
                    return;
            }
            catch { }
            try
            {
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

        public static void SafeReleaseCom(object obj)
        {
            if (obj != null && Marshal.IsComObject(obj))
            {
                try { Marshal.ReleaseComObject(obj); } catch { }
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

        public static bool IsProcessAliveFast(int pid)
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

        private static void PruneDeadPidCacheIfDue()
        {
            long nowTicks = DateTime.UtcNow.Ticks;
            bool dueBySize = _hisPidCache.Count > 32;
            bool dueByTime = (nowTicks - Interlocked.Read(ref _lastPidPruneTicks)) >= TimeSpan.FromSeconds(60).Ticks;
            if (!dueBySize && !dueByTime)
                return;
            if (Interlocked.CompareExchange(ref _pidPruning, 1, 0) != 0)
                return;
            try
            {
                List<int> keys = new List<int>(_hisPidCache.Keys);
                for (int i = 0; i < keys.Count; i++)
                {
                    int k = keys[i];
                    if (!IsProcessAliveFast(k))
                    {
                        bool removed;
                        _hisPidCache.TryRemove(k, out removed);
                        ReleaseRemoteBufferForPid(k, true);
                    }
                }
                Interlocked.Exchange(ref _lastPidPruneTicks, nowTicks);
            }
            catch
            {
            }
            finally
            {
                Interlocked.Exchange(ref _pidPruning, 0);
            }
        }

        public static bool IsHisProcess(int pid, bool allowVersionInfoFallback)
        {
            if (pid <= 0 || pid == _currentPid)
                return false;

            PruneDeadPidCacheIfDue();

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

        public static List<ControlInfo> ScanWindowControls(IntPtr rootHwnd, int pid)
        {
            return ScanWindowControls(rootHwnd, pid, 0, false);
        }

        public static List<ControlInfo> ScanWindowControls(IntPtr rootHwnd, int pid, int maxControls)
        {
            return ScanWindowControls(rootHwnd, pid, maxControls, false);
        }

        public static List<ControlInfo> ScanWindowControls(IntPtr rootHwnd, int pid, int maxControls, bool visibleOnly)
        {
            List<ControlInfo> list = new List<ControlInfo>();
            if (rootHwnd == IntPtr.Zero || !IsWindow(rootHwnd))
                return list;

            if (pid != _currentPid && !IsWindowResponsive(rootHwnd, 80))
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

        public static void PhysicalClickScreenPoint(int x, int y)
        {
            POINT oldPt;
            GetCursorPos(out oldPt);
            SetCursorPos(x, y);
            Thread.Sleep(20);
            mouse_event(0x0002, 0, 0, 0, UIntPtr.Zero);
            Thread.Sleep(25);
            mouse_event(0x0004, 0, 0, 0, UIntPtr.Zero);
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
                    if (consecutiveTimeouts >= 2) return new List<string>();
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
                    if (consecutiveTimeouts >= 2) return new List<string>();
                    continue;
                }
                consecutiveTimeouts = 0;
                items.Add(sb.ToString());
            }
            return items;
        }

        public static int GetComboSelectedIndex(IntPtr comboHwnd)
        {
            if (comboHwnd == IntPtr.Zero || !IsWindow(comboHwnd)) return -1;
            IntPtr res;
            IntPtr ok = SendMessageTimeout(comboHwnd, CB_GETCURSEL, IntPtr.Zero, IntPtr.Zero, SMTO_ABORTIFHUNG, 120, out res);
            if (ok == IntPtr.Zero) return -1;
            return unchecked((int)res.ToInt64());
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
                SendMessageTimeout(parent, WM_COMMAND, MakeWParam(ctrlId, CBN_SELENDOK), comboHwnd, SMTO_ABORTIFHUNG, 200, out res);
                SendMessageTimeout(parent, WM_COMMAND, MakeWParam(ctrlId, CBN_SELCHANGE), comboHwnd, SMTO_ABORTIFHUNG, 200, out res);
            }
            return true;
        }

        public static void EnsureGuiThread()
        {
            MSG msg;
            PeekMessage(out msg, IntPtr.Zero, 0, 0, PM_NOREMOVE);
        }

        public static bool TrySetFocusCrossThread(IntPtr rootHwnd, IntPtr targetFocusHwnd, out bool focusChanged)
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

            long myGen;
            lock (_focusWorkerLock)
            {
                if (_focusWorkerActive)
                {
                    // Auto-recover if the stuck target process has exited/restarted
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

        public static bool SetDateEntryText(IntPtr dateEntryHwnd, IntPtr focusAfterHwnd, DateTime date)
        {
            if (dateEntryHwnd == IntPtr.Zero || !IsWindow(dateEntryHwnd))
                return false;

            string expected = date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
            string digits = date.ToString("ddMMyyyy", CultureInfo.InvariantCulture);

            IntPtr rootHwnd = GetAncestor(dateEntryHwnd, GA_ROOT);
            if (rootHwnd == IntPtr.Zero) rootHwnd = dateEntryHwnd;

            bool focused1;
            TrySetFocusCrossThread(rootHwnd, dateEntryHwnd, out focused1);
            Thread.Sleep(35);

            IntPtr res;
            SendMessageTimeout(dateEntryHwnd, EM_SETSEL, IntPtr.Zero, (IntPtr)(-1), SMTO_ABORTIFHUNG, 150, out res);
            SendMessageTimeout(dateEntryHwnd, WM_CLEAR, IntPtr.Zero, IntPtr.Zero, SMTO_ABORTIFHUNG, 150, out res);
            Thread.Sleep(20);
            for (int i = 0; i < digits.Length; i++)
            {
                SendMessageTimeout(dateEntryHwnd, WM_CHAR, (IntPtr)digits[i], IntPtr.Zero, SMTO_ABORTIFHUNG, 120, out res);
            }
            Thread.Sleep(35);

            string readBack = (GetWindowTextFast(dateEntryHwnd) ?? "").Trim();
            if (!MatchesDateDay(readBack, date))
            {
                // Fallback: WM_SETTEXT + notify EN_CHANGE
                SendMessageTimeout(dateEntryHwnd, WM_SETTEXT, IntPtr.Zero, expected, SMTO_ABORTIFHUNG, 150, out res);
                IntPtr parent = GetParent(dateEntryHwnd);
                if (parent != IntPtr.Zero)
                    SendMessageTimeout(parent, WM_COMMAND, MakeWParam(GetDlgCtrlID(dateEntryHwnd), EN_CHANGE), dateEntryHwnd, SMTO_ABORTIFHUNG, 150, out res);
                Thread.Sleep(35);
                readBack = (GetWindowTextFast(dateEntryHwnd) ?? "").Trim();
            }

            if (focusAfterHwnd != IntPtr.Zero && IsWindow(focusAfterHwnd))
            {
                bool focused2;
                TrySetFocusCrossThread(rootHwnd, focusAfterHwnd, out focused2);
                Thread.Sleep(50);
            }

            return MatchesDateDay(readBack, date);
        }

        public static bool MatchesDateDay(string text, DateTime expected)
        {
            if (string.IsNullOrEmpty(text)) return false;
            string[] formats = new string[] {
                "dd/MM/yyyy",
                "d/M/yyyy",
                "dd/MM/yyyy HH:mm:ss",
                "dd/MM/yyyy HH:mm",
                "d/M/yyyy H:mm:ss",
                "d/M/yyyy H:mm"
            };
            DateTime parsed;
            if (!DateTime.TryParseExact(text.Trim(), formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out parsed))
                return false;
            return parsed.Year == expected.Year &&
                   parsed.Month == expected.Month &&
                   parsed.Day == expected.Day;
        }

        public static bool ClearComboAndEdit(IntPtr comboHwnd, IntPtr editHwnd, IntPtr focusAfterHwnd)
        {
            if (comboHwnd == IntPtr.Zero || !IsWindow(comboHwnd))
                return false;

            IntPtr rootHwnd = GetAncestor(comboHwnd, GA_ROOT);
            if (rootHwnd == IntPtr.Zero) rootHwnd = comboHwnd;

            IntPtr targetEdit = editHwnd;
            if (targetEdit == IntPtr.Zero || !IsWindow(targetEdit))
            {
                EnumChildWindows(comboHwnd, delegate(IntPtr ch, IntPtr lp)
                {
                    if (string.Equals(GetWindowClassName(ch), "Edit", StringComparison.OrdinalIgnoreCase))
                    {
                        targetEdit = ch;
                        return false;
                    }
                    return true;
                }, IntPtr.Zero);
            }

            IntPtr res;
            if (targetEdit != IntPtr.Zero && IsWindow(targetEdit))
            {
                bool f1;
                TrySetFocusCrossThread(rootHwnd, targetEdit, out f1);
                Thread.Sleep(30);
                SendMessageTimeout(targetEdit, EM_SETSEL, IntPtr.Zero, (IntPtr)(-1), SMTO_ABORTIFHUNG, 150, out res);
                SendMessageTimeout(targetEdit, WM_KEYDOWN, (IntPtr)VK_DELETE, IntPtr.Zero, SMTO_ABORTIFHUNG, 120, out res);
                SendMessageTimeout(targetEdit, WM_KEYUP, (IntPtr)VK_DELETE, IntPtr.Zero, SMTO_ABORTIFHUNG, 120, out res);
                SendMessageTimeout(targetEdit, WM_CLEAR, IntPtr.Zero, IntPtr.Zero, SMTO_ABORTIFHUNG, 150, out res);
                SendMessageTimeout(targetEdit, WM_SETTEXT, IntPtr.Zero, "", SMTO_ABORTIFHUNG, 150, out res);
                SendMessageTimeout(comboHwnd, WM_COMMAND, MakeWParam(GetDlgCtrlID(targetEdit), EN_CHANGE), targetEdit, SMTO_ABORTIFHUNG, 150, out res);
                Thread.Sleep(25);
            }

            SendMessageTimeout(comboHwnd, CB_SETCURSEL, (IntPtr)(-1), IntPtr.Zero, SMTO_ABORTIFHUNG, 150, out res);
            SendMessageTimeout(comboHwnd, WM_SETTEXT, IntPtr.Zero, "", SMTO_ABORTIFHUNG, 150, out res);

            IntPtr parent = GetParent(comboHwnd);
            if (parent != IntPtr.Zero)
            {
                // Do NOT send CBN_SELCHANGE after CB_SETCURSEL(-1): on DataSource-bound WinForms ComboBoxes,
                // CBN_SELCHANGE makes CurrencyManager snap SelectedIndex back to 0!
                int ctrlId = GetDlgCtrlID(comboHwnd);
                SendMessageTimeout(parent, WM_COMMAND, MakeWParam(ctrlId, CBN_EDITCHANGE), comboHwnd, SMTO_ABORTIFHUNG, 150, out res);
            }

            if (focusAfterHwnd != IntPtr.Zero && IsWindow(focusAfterHwnd))
            {
                bool f2;
                TrySetFocusCrossThread(rootHwnd, focusAfterHwnd, out f2);
                Thread.Sleep(50);
            }

            string comboTxt = (GetWindowTextFast(comboHwnd) ?? "").Trim();
            string editTxt = (targetEdit != IntPtr.Zero && IsWindow(targetEdit)) ? (GetWindowTextFast(targetEdit) ?? "").Trim() : "";
            return string.IsNullOrEmpty(comboTxt) && string.IsNullOrEmpty(editTxt);
        }

        public static bool SetEditTextReliable(IntPtr editHwnd, string text)
        {
            if (editHwnd == IntPtr.Zero || !IsWindow(editHwnd))
                return false;
            string value = text ?? "";
            IntPtr res;
            SendMessageTimeout(editHwnd, WM_SETTEXT, IntPtr.Zero, value, SMTO_ABORTIFHUNG, 250, out res);
            IntPtr parent = GetParent(editHwnd);
            if (parent != IntPtr.Zero)
                SendMessageTimeout(parent, WM_COMMAND, MakeWParam(GetDlgCtrlID(editHwnd), EN_CHANGE), editHwnd, SMTO_ABORTIFHUNG, 200, out res);
            Thread.Sleep(35);
            string readBack = GetWindowTextFast(editHwnd) ?? "";
            return string.Equals(readBack.Trim(), value.Trim(), StringComparison.OrdinalIgnoreCase);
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

            // PMv2 -> DPI-unaware target: PostMessage(WM_LBUTTONDOWN) lParam must be in caller (PMv2 physical)
            // client coordinates because Windows divides lParam by coordScale on delivery.
            float coordScale = HisQuickHistory.Win32Helper.GetTargetWindowCoordinateScale(hwnd);
            if (coordScale < 0.5f || coordScale > 4.0f) coordScale = 1f;

            // Preferred path: root IAccessible accLocation shares the exact same 96-DPI logical space as hit node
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

            // Fallback when rootAcc is unavailable (e.g., cached HisTabItem.Rect from accLocation)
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

        public static List<HisTabItem> GetHisTabs(IntPtr tabNavHwnd)
        {
            List<HisTabItem> tabs = new List<HisTabItem>();
            if (tabNavHwnd == IntPtr.Zero || !IsWindow(tabNavHwnd) || !IsWindowResponsive(tabNavHwnd, 120))
                return tabs;

            IAccessible acc = null;
            try
            {
                Guid iid = IID_IAccessible;
                object obj;
                int hr = AccessibleObjectFromWindow(tabNavHwnd, OBJID_CLIENT, ref iid, out obj);
                if (hr != 0 || !(obj is IAccessible))
                    return tabs;

                acc = (IAccessible)obj;
                int count = 0;
                try { count = acc.accChildCount; } catch { count = 0; }
                for (int i = 1; i <= count; i++)
                {
                    IAccessible child = null;
                    try
                    {
                        object childObj = acc.get_accChild(i);
                        child = childObj as IAccessible;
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
                        SafeReleaseCom(child);
                    }
                }
            }
            catch
            {
            }
            finally
            {
                SafeReleaseCom(acc);
            }
            return tabs;
        }

        public static bool ActivateHisTab(IntPtr tabNavHwnd, string nameContains, bool exactTrim)
        {
            if (tabNavHwnd == IntPtr.Zero || !IsWindow(tabNavHwnd))
                return false;

            List<HisTabItem> tabs = GetHisTabs(tabNavHwnd);
            HisTabItem target = null;
            for (int i = 0; i < tabs.Count; i++)
            {
                string tname = (tabs[i].Name ?? "");
                if (exactTrim)
                {
                    if (string.Equals(tname.Trim(), (nameContains ?? "").Trim(), StringComparison.OrdinalIgnoreCase))
                    {
                        target = tabs[i];
                        break;
                    }
                }
                else
                {
                    if (tname.IndexOf(nameContains ?? "", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        target = tabs[i];
                        break;
                    }
                }
            }
            if (target == null) return false;

            if (target.Rect.Width > 0 && target.Rect.Height > 0)
            {
                int sx = target.Rect.Left + target.Rect.Width / 2;
                int sy = target.Rect.Top + target.Rect.Height / 2;
                int cx, cy;
                if (AccScreenPointToClient(tabNavHwnd, null, sx, sy, out cx, out cy))
                {
                    IntPtr lp = MakeLParam(cx, cy);
                    PostMessage(tabNavHwnd, WM_LBUTTONDOWN, (IntPtr)1, lp);
                    Thread.Sleep(30);
                    PostMessage(tabNavHwnd, WM_LBUTTONUP, IntPtr.Zero, lp);
                    Thread.Sleep(180);
                    return true;
                }
            }

            if (IsWindowResponsive(tabNavHwnd, 120))
            {
                IAccessible acc = null;
                IAccessible child = null;
                try
                {
                    Guid iid = IID_IAccessible;
                    object obj;
                    if (AccessibleObjectFromWindow(tabNavHwnd, OBJID_CLIENT, ref iid, out obj) == 0 && obj is IAccessible)
                    {
                        acc = (IAccessible)obj;
                        child = acc.get_accChild(target.Index) as IAccessible;
                        if (child != null)
                        {
                            child.accDoDefaultAction(0);
                            Thread.Sleep(180);
                            return true;
                        }
                    }
                }
                catch
                {
                }
                finally
                {
                    SafeReleaseCom(child);
                    SafeReleaseCom(acc);
                }
            }

            if (target.Rect.Width > 0 && target.Rect.Height > 0)
            {
                float coordScale = HisQuickHistory.Win32Helper.GetTargetWindowCoordinateScale(tabNavHwnd);
                if (coordScale < 0.5f || coordScale > 4.0f) coordScale = 1f;
                int px = (int)Math.Round((target.Rect.Left + target.Rect.Width / 2) * coordScale);
                int py = (int)Math.Round((target.Rect.Top + target.Rect.Height / 2) * coordScale);
                PhysicalClickScreenPoint(px, py);
                Thread.Sleep(180);
                return true;
            }
            return false;
        }

        public static bool ActivateHomeTab(IntPtr tabNavHwnd)
        {
            if (tabNavHwnd == IntPtr.Zero || !IsWindow(tabNavHwnd))
                return false;

            List<HisTabItem> tabs = GetHisTabs(tabNavHwnd);
            HisTabItem target = null;
            for (int i = 0; i < tabs.Count; i++)
            {
                if (((tabs[i].Name ?? "").Trim()).Length == 0)
                {
                    target = tabs[i];
                    break;
                }
            }
            if (target == null) return false;

            if (target.Rect.Width > 0 && target.Rect.Height > 0)
            {
                int sx = target.Rect.Left + target.Rect.Width / 2;
                int sy = target.Rect.Top + target.Rect.Height / 2;
                int cx, cy;
                if (AccScreenPointToClient(tabNavHwnd, null, sx, sy, out cx, out cy))
                {
                    IntPtr lp = MakeLParam(cx, cy);
                    PostMessage(tabNavHwnd, WM_LBUTTONDOWN, (IntPtr)1, lp);
                    Thread.Sleep(30);
                    PostMessage(tabNavHwnd, WM_LBUTTONUP, IntPtr.Zero, lp);
                    Thread.Sleep(180);
                    return true;
                }
            }

            if (IsWindowResponsive(tabNavHwnd, 120))
            {
                IAccessible acc = null;
                IAccessible child = null;
                try
                {
                    Guid iid = IID_IAccessible;
                    object obj;
                    if (AccessibleObjectFromWindow(tabNavHwnd, OBJID_CLIENT, ref iid, out obj) == 0 && obj is IAccessible)
                    {
                        acc = (IAccessible)obj;
                        child = acc.get_accChild(target.Index) as IAccessible;
                        if (child != null)
                        {
                            child.accDoDefaultAction(0);
                            Thread.Sleep(180);
                            return true;
                        }
                    }
                }
                catch
                {
                }
                finally
                {
                    SafeReleaseCom(child);
                    SafeReleaseCom(acc);
                }
            }

            if (target.Rect.Width > 0 && target.Rect.Height > 0)
            {
                float coordScale = HisQuickHistory.Win32Helper.GetTargetWindowCoordinateScale(tabNavHwnd);
                if (coordScale < 0.5f || coordScale > 4.0f) coordScale = 1f;
                int px = (int)Math.Round((target.Rect.Left + target.Rect.Width / 2) * coordScale);
                int py = (int)Math.Round((target.Rect.Top + target.Rect.Height / 2) * coordScale);
                PhysicalClickScreenPoint(px, py);
                Thread.Sleep(180);
                return true;
            }
            return false;
        }

        private static IAccessible FindAccessibleChildByNormName(IAccessible parent, string targetNorm)
        {
            if (parent == null || string.IsNullOrEmpty(targetNorm))
                return null;

            IAccessible containsMatch = null;
            int count = 0;
            try { count = parent.accChildCount; } catch { count = 0; }
            int limit = Math.Min(count, 200);
            for (int i = 1; i <= limit; i++)
            {
                IAccessible ch = null;
                bool keepChild = false;
                try
                {
                    object chObj = parent.get_accChild(i);
                    ch = chObj as IAccessible;
                    if (ch == null) continue;
                    string nm = "";
                    try { nm = ch.get_accName(0) ?? ""; } catch { }
                    string norm = UltrasoundClassifier.NormalizeText(nm);
                    if (norm == targetNorm)
                    {
                        SafeReleaseCom(containsMatch);
                        containsMatch = null;
                        keepChild = true;
                        return ch;
                    }
                    if (containsMatch == null && norm.IndexOf(targetNorm, StringComparison.Ordinal) >= 0)
                    {
                        containsMatch = ch;
                        keepChild = true;
                    }
                }
                catch
                {
                }
                finally
                {
                    if (!keepChild)
                        SafeReleaseCom(ch);
                }
            }
            return containsMatch;
        }

        public static bool TryFindToolStripTopItemReadOnly(IntPtr toolStripHwnd, string itemNorm)
        {
            if (toolStripHwnd == IntPtr.Zero || !IsWindow(toolStripHwnd) || !IsWindowResponsive(toolStripHwnd, 120))
                return false;

            IAccessible root = null;
            IAccessible found = null;
            try
            {
                Guid iid = IID_IAccessible;
                object obj;
                if (AccessibleObjectFromWindow(toolStripHwnd, OBJID_CLIENT, ref iid, out obj) != 0 || !(obj is IAccessible))
                    return false;

                root = (IAccessible)obj;
                found = FindAccessibleChildByNormName(root, itemNorm);
                return found != null;
            }
            catch
            {
                return false;
            }
            finally
            {
                if (found != null && !object.ReferenceEquals(found, root))
                    SafeReleaseCom(found);
                SafeReleaseCom(root);
            }
        }

        public static bool TryFindToolStripMenuPathReadOnly(IntPtr toolStripHwnd, string parentNorm, string childNorm)
        {
            if (toolStripHwnd == IntPtr.Zero || !IsWindow(toolStripHwnd) || !IsWindowResponsive(toolStripHwnd, 120))
                return false;

            IAccessible root = null;
            IAccessible parentItem = null;
            IAccessible subItem = null;
            try
            {
                Guid iid = IID_IAccessible;
                object obj;
                if (AccessibleObjectFromWindow(toolStripHwnd, OBJID_CLIENT, ref iid, out obj) != 0 || !(obj is IAccessible))
                    return false;

                root = (IAccessible)obj;
                parentItem = FindAccessibleChildByNormName(root, parentNorm);
                if (parentItem == null) return false;
                subItem = FindAccessibleChildByNormName(parentItem, childNorm);
                return subItem != null;
            }
            catch
            {
                return false;
            }
            finally
            {
                if (subItem != null && !object.ReferenceEquals(subItem, parentItem) && !object.ReferenceEquals(subItem, root))
                    SafeReleaseCom(subItem);
                if (parentItem != null && !object.ReferenceEquals(parentItem, root))
                    SafeReleaseCom(parentItem);
                SafeReleaseCom(root);
            }
        }

        public static bool TryInvokeToolStripMenuPath(IntPtr toolStripHwnd, string parentNorm, string childNorm)
        {
            if (toolStripHwnd == IntPtr.Zero || !IsWindow(toolStripHwnd) || !IsWindowResponsive(toolStripHwnd, 120))
                return false;

            IAccessible root = null;
            IAccessible parentItem = null;
            IAccessible subItem = null;
            IAccessible root2 = null;
            IAccessible parent2 = null;
            bool openedDropDown = false;
            try
            {
                Guid iid = IID_IAccessible;
                object obj;
                if (AccessibleObjectFromWindow(toolStripHwnd, OBJID_CLIENT, ref iid, out obj) != 0 || !(obj is IAccessible))
                    return false;

                root = (IAccessible)obj;
                parentItem = FindAccessibleChildByNormName(root, parentNorm);
                if (parentItem == null) return false;

                subItem = FindAccessibleChildByNormName(parentItem, childNorm);
                if (subItem == null)
                {
                    // WinForms ToolStripDropDownItem lazily creates its dropdown MSAA children on first open
                    try
                    {
                        parentItem.accDoDefaultAction(0);
                        openedDropDown = true;
                    }
                    catch { }
                    Thread.Sleep(200);

                    subItem = FindAccessibleChildByNormName(parentItem, childNorm);
                    if (subItem == null && IsWindowResponsive(toolStripHwnd, 120))
                    {
                        object obj2;
                        if (AccessibleObjectFromWindow(toolStripHwnd, OBJID_CLIENT, ref iid, out obj2) == 0 && obj2 is IAccessible)
                        {
                            root2 = (IAccessible)obj2;
                            parent2 = FindAccessibleChildByNormName(root2, parentNorm);
                            if (parent2 != null)
                                subItem = FindAccessibleChildByNormName(parent2, childNorm);
                        }
                    }
                }

                if (subItem == null)
                {
                    if (openedDropDown)
                    {
                        try
                        {
                            PostMessage(toolStripHwnd, WM_CANCELMODE, IntPtr.Zero, IntPtr.Zero);
                            PostMessage(toolStripHwnd, WM_KEYDOWN, (IntPtr)VK_ESCAPE, IntPtr.Zero);
                            PostMessage(toolStripHwnd, WM_KEYUP, (IntPtr)VK_ESCAPE, IntPtr.Zero);
                        }
                        catch { }
                    }
                    return false;
                }
                subItem.accDoDefaultAction(0);
                return true;
            }
            catch
            {
                return false;
            }
            finally
            {
                if (subItem != null &&
                    !object.ReferenceEquals(subItem, parent2) &&
                    !object.ReferenceEquals(subItem, root2) &&
                    !object.ReferenceEquals(subItem, parentItem) &&
                    !object.ReferenceEquals(subItem, root))
                    SafeReleaseCom(subItem);
                if (parent2 != null &&
                    !object.ReferenceEquals(parent2, root2) &&
                    !object.ReferenceEquals(parent2, parentItem) &&
                    !object.ReferenceEquals(parent2, root))
                    SafeReleaseCom(parent2);
                if (root2 != null &&
                    !object.ReferenceEquals(root2, parentItem) &&
                    !object.ReferenceEquals(root2, root))
                    SafeReleaseCom(root2);
                if (parentItem != null && !object.ReferenceEquals(parentItem, root))
                    SafeReleaseCom(parentItem);
                SafeReleaseCom(root);
            }
        }

        public static bool TryInvokeToolStripTopItem(IntPtr toolStripHwnd, string itemNorm)
        {
            if (toolStripHwnd == IntPtr.Zero || !IsWindow(toolStripHwnd) || !IsWindowResponsive(toolStripHwnd, 120))
                return false;

            IAccessible root = null;
            IAccessible item = null;
            try
            {
                Guid iid = IID_IAccessible;
                object obj;
                if (AccessibleObjectFromWindow(toolStripHwnd, OBJID_CLIENT, ref iid, out obj) != 0 || !(obj is IAccessible))
                    return false;

                root = (IAccessible)obj;
                item = FindAccessibleChildByNormName(root, itemNorm);
                if (item == null) return false;
                try
                {
                    item.accDoDefaultAction(0);
                    return true;
                }
                catch
                {
                    int x = 0, y = 0, w = 0, h = 0;
                    try { item.accLocation(out x, out y, out w, out h, 0); } catch { }
                    if (w > 0 && h > 0 && IsWindowVisible(toolStripHwnd))
                    {
                        int cx, cy;
                        if (AccScreenPointToClient(toolStripHwnd, root, x + w / 2, y + h / 2, out cx, out cy))
                        {
                            IntPtr lp = MakeLParam(cx, cy);
                            PostMessage(toolStripHwnd, WM_LBUTTONDOWN, (IntPtr)1, lp);
                            Thread.Sleep(25);
                            PostMessage(toolStripHwnd, WM_LBUTTONUP, IntPtr.Zero, lp);
                            return true;
                        }
                    }
                    return false;
                }
            }
            catch
            {
                return false;
            }
            finally
            {
                if (item != null && !object.ReferenceEquals(item, root))
                    SafeReleaseCom(item);
                SafeReleaseCom(root);
            }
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

    public sealed class ScopedSaveDialogCloak : IDisposable
    {
        private readonly IntPtr _hwnd;
        private readonly IntPtr _origExStyle;
        private readonly bool _hadLayered;
        private readonly bool _cloaked;
        private bool _disposed;

        public bool IsCloaked { get { return _cloaked && !_disposed; } }

        public ScopedSaveDialogCloak(IntPtr dialogHwnd, bool enabled)
        {
            _hwnd = dialogHwnd;
            _origExStyle = IntPtr.Zero;
            _hadLayered = false;
            _cloaked = false;
            _disposed = false;

            if (!enabled || dialogHwnd == IntPtr.Zero || !Win32Helper.IsWindow(dialogHwnd))
                return;

            try
            {
                _origExStyle = Win32Helper.GetWindowLongPtr(dialogHwnd, Win32Helper.GWL_EXSTYLE);
                long origVal = _origExStyle.ToInt64();
                _hadLayered = ((origVal & Win32Helper.WS_EX_LAYERED) != 0);
                if (!_hadLayered)
                {
                    Win32Helper.SetWindowLongPtr(dialogHwnd, Win32Helper.GWL_EXSTYLE, new IntPtr(origVal | Win32Helper.WS_EX_LAYERED));
                }
                if (Win32Helper.SetLayeredWindowAttributes(dialogHwnd, 0, 0, Win32Helper.LWA_ALPHA))
                {
                    _cloaked = true;
                }
                else if (!_hadLayered && Win32Helper.IsWindow(dialogHwnd))
                {
                    Win32Helper.SetWindowLongPtr(dialogHwnd, Win32Helper.GWL_EXSTYLE, _origExStyle);
                }
            }
            catch
            {
                _cloaked = false;
            }
        }

        public void Dispose()
        {
            if (!_cloaked || _disposed) return;
            _disposed = true;
            try
            {
                if (_hwnd != IntPtr.Zero && Win32Helper.IsWindow(_hwnd))
                {
                    Win32Helper.SetLayeredWindowAttributes(_hwnd, 0, 255, Win32Helper.LWA_ALPHA);
                    if (!_hadLayered)
                    {
                        Win32Helper.SetWindowLongPtr(_hwnd, Win32Helper.GWL_EXSTYLE, _origExStyle);
                    }
                }
            }
            catch
            {
            }
        }
    }
}
