using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

namespace HisHotkey
{
    public class AppConfig
    {
        public const string DefaultUpdateManifestUrl = "https://github.com/bscongluanbui/HisHotkey/releases/latest/download/version.json";
        public const string DefaultGithubReleasesApiUrl = "https://api.github.com/repos/bscongluanbui/HisHotkey/releases/latest";

        private static readonly object _saveLock = new object();

        public bool MasterEnabled { get; set; }
        public bool HotkeyEnabled { get; set; }
        public bool FastMode { get; set; }
        public bool SaveAssistEnabled { get; set; }
        public int HotkeySignPrintKey { get; set; }
        public int HotkeySignPrintModifiers { get; set; }
        public int HotkeySignOnlyKey { get; set; }
        public int HotkeySignOnlyModifiers { get; set; }
        public int HotkeySignKeepPopupKey { get; set; }
        public int HotkeySignKeepPopupModifiers { get; set; }
        public bool DefaultDeviceEnabled { get; set; }
        public string SelectedDevice { get; set; }
        public List<string> CachedDevices { get; set; }
        public bool RunAtStartup { get; set; }
        public bool StartMinimizedToTray { get; set; }
        public bool AutoUpdateEnabled { get; set; }
        public string UpdateManifestUrl { get; set; }
        public bool AutoReturnToListEnabled { get; set; }
        public bool AutoAbnormalStatusEnabled { get; set; }

        public AppConfig()
        {
            MasterEnabled = true;
            HotkeyEnabled = true;
            FastMode = true;
            SaveAssistEnabled = true;
            HotkeySignPrintKey = (int)Keys.D1;
            HotkeySignPrintModifiers = (int)Keys.Control;
            HotkeySignOnlyKey = (int)Keys.D2;
            HotkeySignOnlyModifiers = (int)Keys.Control;
            HotkeySignKeepPopupKey = (int)Keys.F3;
            HotkeySignKeepPopupModifiers = (int)Keys.None;
            DefaultDeviceEnabled = true;
            SelectedDevice = "";
            CachedDevices = new List<string>();
            RunAtStartup = false;
            StartMinimizedToTray = true;
            AutoUpdateEnabled = true;
            UpdateManifestUrl = DefaultUpdateManifestUrl;
            AutoReturnToListEnabled = true;
            AutoAbnormalStatusEnabled = false;
        }

        public static string ConfigPath
        {
            get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "config.json"); }
        }

        public static AppConfig Load()
        {
            try
            {
                string path = ConfigPath;
                if (File.Exists(path))
                {
                    string json = File.ReadAllText(path, Encoding.UTF8);
                    JavaScriptSerializer ser = new JavaScriptSerializer();
                    AppConfig cfg = ser.Deserialize<AppConfig>(json);
                    if (cfg != null)
                    {
                        if (cfg.CachedDevices == null)
                            cfg.CachedDevices = new List<string>();
                        if (cfg.SelectedDevice == null)
                            cfg.SelectedDevice = "";
                        if (cfg.HotkeySignPrintKey == 0)
                        {
                            cfg.HotkeySignPrintKey = (int)Keys.D1;
                            cfg.HotkeySignPrintModifiers = (int)Keys.Control;
                        }
                        if (cfg.HotkeySignOnlyKey == 0)
                        {
                            cfg.HotkeySignOnlyKey = (int)Keys.D2;
                            cfg.HotkeySignOnlyModifiers = (int)Keys.Control;
                        }
                        if (cfg.HotkeySignKeepPopupKey == 0)
                        {
                            cfg.HotkeySignKeepPopupKey = (int)Keys.F3;
                            cfg.HotkeySignKeepPopupModifiers = (int)Keys.None;
                        }
                        if (string.IsNullOrWhiteSpace(cfg.UpdateManifestUrl))
                        {
                            cfg.UpdateManifestUrl = DefaultUpdateManifestUrl;
                        }
                        return cfg;
                    }
                }
            }
            catch
            {
            }
            return new AppConfig();
        }

        public void UpdateCachedDevices(List<string> devices)
        {
            lock (_saveLock)
            {
                CachedDevices = (devices != null) ? new List<string>(devices) : new List<string>();
                SaveUnlocked();
            }
        }

        public void Save()
        {
            lock (_saveLock)
            {
                SaveUnlocked();
            }
        }

        private void SaveUnlocked()
        {
            try
            {
                JavaScriptSerializer ser = new JavaScriptSerializer();
                string raw = ser.Serialize(this);
                string formatted = FormatJson(raw);
                string path = ConfigPath;
                string tmp = path + ".tmp";
                File.WriteAllText(tmp, formatted, Encoding.UTF8);
                if (File.Exists(path))
                {
                    try
                    {
                        File.Replace(tmp, path, null, true);
                    }
                    catch
                    {
                        File.Copy(tmp, path, true);
                        try { File.Delete(tmp); } catch { }
                    }
                }
                else
                {
                    File.Move(tmp, path);
                }
            }
            catch
            {
            }
        }

        public static string FormatHotkey(Keys modifiers, Keys key)
        {
            List<string> parts = new List<string>();
            if ((modifiers & Keys.Control) == Keys.Control) parts.Add("Ctrl");
            if ((modifiers & Keys.Alt) == Keys.Alt) parts.Add("Alt");
            if ((modifiers & Keys.Shift) == Keys.Shift) parts.Add("Shift");

            string keyName = key.ToString();
            if (key >= Keys.D0 && key <= Keys.D9)
                keyName = ((int)(key - Keys.D0)).ToString();
            else if (key >= Keys.NumPad0 && key <= Keys.NumPad9)
                keyName = "Num" + ((int)(key - Keys.NumPad0)).ToString();
            else if (key == Keys.Oemtilde) keyName = "`";
            else if (key == Keys.OemMinus) keyName = "-";
            else if (key == Keys.Oemplus) keyName = "=";

            parts.Add(keyName);
            return string.Join(" + ", parts.ToArray());
        }

        private static string FormatJson(string json)
        {
            if (string.IsNullOrEmpty(json)) return json;
            StringBuilder sb = new StringBuilder();
            bool inQuotes = false;
            bool escaped = false;
            int indent = 0;

            for (int i = 0; i < json.Length; i++)
            {
                char ch = json[i];
                if (escaped)
                {
                    sb.Append(ch);
                    escaped = false;
                    continue;
                }
                if (ch == '\\' && inQuotes)
                {
                    sb.Append(ch);
                    escaped = true;
                    continue;
                }
                if (ch == '"')
                {
                    inQuotes = !inQuotes;
                    sb.Append(ch);
                    continue;
                }
                if (inQuotes)
                {
                    sb.Append(ch);
                    continue;
                }
                if (ch == '{' || ch == '[')
                {
                    sb.Append(ch);
                    sb.Append(Environment.NewLine);
                    indent++;
                    sb.Append(new string(' ', indent * 2));
                }
                else if (ch == '}' || ch == ']')
                {
                    sb.Append(Environment.NewLine);
                    indent = Math.Max(0, indent - 1);
                    sb.Append(new string(' ', indent * 2));
                    sb.Append(ch);
                }
                else if (ch == ',')
                {
                    sb.Append(ch);
                    sb.Append(Environment.NewLine);
                    sb.Append(new string(' ', indent * 2));
                }
                else if (ch == ':')
                {
                    sb.Append(": ");
                }
                else if (!char.IsWhiteSpace(ch))
                {
                    sb.Append(ch);
                }
            }
            return sb.ToString();
        }
    }

    public static class StartupManager
    {
        private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string ValueName = "HisHotkey";

        public static bool IsEnabled()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKeyPath, false))
                {
                    if (key == null) return false;
                    object val = key.GetValue(ValueName);
                    return val != null && !string.IsNullOrEmpty(val.ToString());
                }
            }
            catch
            {
                return false;
            }
        }

        public static void SetStartup(bool enable, string exePath)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKeyPath, true))
                {
                    if (key == null) return;
                    if (enable)
                    {
                        key.SetValue(ValueName, "\"" + exePath + "\" --minimized");
                    }
                    else
                    {
                        if (key.GetValue(ValueName) != null)
                            key.DeleteValue(ValueName, false);
                    }
                }
            }
            catch
            {
            }
        }
    }
}
