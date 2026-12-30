using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace HisHotkey
{
    public enum HotkeyAction
    {
        SignAndPrint = 0,
        SignOnly = 1,
        SignAndKeepPopup = 2
    }

    public class HotkeyEventArgs : EventArgs
    {
        public IntPtr ForegroundWindow { get; private set; }
        public int Pid { get; private set; }
        public HotkeyAction Action { get; private set; }
        public bool SignAndPrint { get { return Action == HotkeyAction.SignAndPrint; } }

        public HotkeyEventArgs(IntPtr hwnd, int pid, HotkeyAction action)
        {
            ForegroundWindow = hwnd;
            Pid = pid;
            Action = action;
        }
    }

    public class SaveAssistEventArgs : EventArgs
    {
        public IntPtr ForegroundWindow { get; private set; }
        public int Pid { get; private set; }

        public SaveAssistEventArgs(IntPtr hwnd, int pid)
        {
            ForegroundWindow = hwnd;
            Pid = pid;
        }
    }

    public class KeyboardHook : IDisposable
    {
        private const int WH_KEYBOARD_LL = 13;
        private const int WM_KEYDOWN = 0x0100;
        private const int WM_SYSKEYDOWN = 0x0104;
        private const int VK_CONTROL = 0x11;
        private const int VK_SHIFT = 0x10;
        private const int VK_MENU = 0x12;

        private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr GetModuleHandle(string lpModuleName);

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        [StructLayout(LayoutKind.Sequential)]
        private struct KBDLLHOOKSTRUCT
        {
            public uint vkCode;
            public uint scanCode;
            public uint flags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        private readonly AppConfig _config;
        private readonly LowLevelKeyboardProc _proc;
        private IntPtr _hookId = IntPtr.Zero;
        private bool _disposed = false;
        private int _lastSaveAssistTick = 0;

        public bool IsRecordingHotkey { get; set; }
        public bool IsInstalled { get { return _hookId != IntPtr.Zero; } }
        public int LastInstallError { get; private set; }
        public event EventHandler<HotkeyEventArgs> HotkeyTriggered;
        public event EventHandler<SaveAssistEventArgs> SaveAssistTriggered;

        public KeyboardHook(AppConfig config)
        {
            _config = config;
            _proc = HookCallback;
        }

        public void Install()
        {
            if (_hookId != IntPtr.Zero) return;
            using (Process curProcess = Process.GetCurrentProcess())
            using (ProcessModule curModule = curProcess.MainModule)
            {
                _hookId = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, GetModuleHandle(curModule.ModuleName), 0);
                LastInstallError = (_hookId == IntPtr.Zero) ? Marshal.GetLastWin32Error() : 0;
            }
        }

        public void Uninstall()
        {
            if (_hookId != IntPtr.Zero)
            {
                UnhookWindowsHookEx(_hookId);
                _hookId = IntPtr.Zero;
            }
        }

        public static int ExtractMessageId(IntPtr wParam)
        {
            return unchecked((int)wParam.ToInt64());
        }

        private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            try
            {
                if (nCode >= 0 && !_disposed && !IsRecordingHotkey && _config.MasterEnabled && (_config.HotkeyEnabled || _config.SaveAssistEnabled))
                {
                    int msg = ExtractMessageId(wParam);
                    if (msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN)
                    {
                        KBDLLHOOKSTRUCT kb = (KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(KBDLLHOOKSTRUCT));
                        Keys key = (Keys)kb.vkCode;

                        // Ignore bare modifiers
                        if (!IsModifierKey(key))
                        {
                            Keys mods = GetCurrentModifiers();
                            bool matchPrint = _config.HotkeyEnabled && (key == (Keys)_config.HotkeySignPrintKey && mods == (Keys)_config.HotkeySignPrintModifiers);
                            bool matchOnly = _config.HotkeyEnabled && (key == (Keys)_config.HotkeySignOnlyKey && mods == (Keys)_config.HotkeySignOnlyModifiers);
                            bool matchKeepPopup = _config.HotkeyEnabled && (key == (Keys)_config.HotkeySignKeepPopupKey && mods == (Keys)_config.HotkeySignKeepPopupModifiers);

                            if (matchPrint || matchOnly || matchKeepPopup)
                            {
                                IntPtr fg = Win32Interop.GetForegroundWindow();
                                if (fg != IntPtr.Zero)
                                {
                                    int pid = Win32Interop.GetWindowPid(fg);
                                    if (Win32Interop.IsHisProcessFast(pid))
                                    {
                                        EventHandler<HotkeyEventArgs> handler = HotkeyTriggered;
                                        if (handler != null)
                                        {
                                            HotkeyAction action = matchPrint
                                                ? HotkeyAction.SignAndPrint
                                                : (matchKeepPopup ? HotkeyAction.SignAndKeepPopup : HotkeyAction.SignOnly);
                                            HotkeyEventArgs args = new HotkeyEventArgs(fg, pid, action);
                                            ThreadPool.QueueUserWorkItem(delegate
                                            {
                                                try { handler(this, args); } catch { }
                                            });
                                        }
                                        return (IntPtr)1;
                                    }
                                }
                            }
                            else if (_config.SaveAssistEnabled && key == Keys.S && mods == Keys.Control)
                            {
                                int now = Environment.TickCount;
                                if (unchecked(now - _lastSaveAssistTick) >= 250)
                                {
                                    _lastSaveAssistTick = now;
                                    IntPtr fg = Win32Interop.GetForegroundWindow();
                                    if (fg != IntPtr.Zero)
                                    {
                                        int pid = Win32Interop.GetWindowPid(fg);
                                        if (Win32Interop.IsHisProcessFast(pid))
                                        {
                                            EventHandler<SaveAssistEventArgs> handler = SaveAssistTriggered;
                                            if (handler != null)
                                            {
                                                SaveAssistEventArgs args = new SaveAssistEventArgs(fg, pid);
                                                ThreadPool.QueueUserWorkItem(delegate
                                                {
                                                    try { handler(this, args); } catch { }
                                                });
                                            }
                                        }
                                    }
                                }
                                // Fall through to CallNextHookEx so eHospital receives Ctrl+S normally
                            }
                        }
                    }
                }
            }
            catch
            {
            }
            return CallNextHookEx(_hookId, nCode, wParam, lParam);
        }

        private static bool IsModifierKey(Keys key)
        {
            return key == Keys.ControlKey || key == Keys.LControlKey || key == Keys.RControlKey ||
                   key == Keys.ShiftKey || key == Keys.LShiftKey || key == Keys.RShiftKey ||
                   key == Keys.Menu || key == Keys.LMenu || key == Keys.RMenu ||
                   key == Keys.LWin || key == Keys.RWin;
        }

        private static Keys GetCurrentModifiers()
        {
            Keys mods = Keys.None;
            if ((GetAsyncKeyState(VK_CONTROL) & 0x8000) != 0) mods |= Keys.Control;
            if ((GetAsyncKeyState(VK_MENU) & 0x8000) != 0) mods |= Keys.Alt;
            if ((GetAsyncKeyState(VK_SHIFT) & 0x8000) != 0) mods |= Keys.Shift;
            return mods;
        }

        public void Dispose()
        {
            if (!_disposed)
            {
                _disposed = true;
                Uninstall();
            }
        }
    }
}
