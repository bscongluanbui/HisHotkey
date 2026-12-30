using System;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace HisQuickHistory
{
    public enum HistoryDisplayMode
    {
        AlwaysOpen = 0,
        Collapsed = 1,
        Off = 2
    }

    public enum OverlayBackdropStyle
    {
        Transparent = 0,
        FrostedGlass = 1,
        Solid = 2
    }

    public class HistoryConfig
    {
        private static readonly object _saveLock = new object();

        public HistoryDisplayMode DisplayMode { get; set; }
        public OverlayBackdropStyle BackdropStyle { get; set; }
        public int BackgroundOpacityPercent { get; set; }
        public int HoverOpacityPercent { get; set; }
        public bool EnableSieuAm { get; set; }
        public bool EnableXQuang { get; set; }
        public bool EnableCT { get; set; }
        public bool EnableMRI { get; set; }
        public bool AutoBootstrapBenhSuTab { get; set; }
        public bool ExcludeCurrentExam { get; set; }
        public int DebounceMs { get; set; }
        public bool RunAtStartup { get; set; }
        public bool StartMinimizedToTray { get; set; }

        // Custom layout stored in DPI-independent (96-DPI logical) pixels
        public bool HasCustomBarPosition { get; set; }
        public int BarOffsetX { get; set; }
        public int BarOffsetY { get; set; }
        public int BarCustomWidth { get; set; }

        public bool HasCustomOverlayPosition { get; set; }
        public int OverlayOffsetX { get; set; }
        public int OverlayOffsetY { get; set; }
        public int OverlayCustomWidth { get; set; }
        public int OverlayCustomHeight { get; set; }

        public HistoryConfig()
        {
            DisplayMode = HistoryDisplayMode.AlwaysOpen;
            BackdropStyle = OverlayBackdropStyle.Transparent;
            BackgroundOpacityPercent = 28;
            HoverOpacityPercent = 90;
            EnableSieuAm = true;
            EnableXQuang = true;
            EnableCT = true;
            EnableMRI = true;
            AutoBootstrapBenhSuTab = true;
            ExcludeCurrentExam = true;
            DebounceMs = 100;
            RunAtStartup = false;
            StartMinimizedToTray = true;
            HasCustomBarPosition = false;
            BarOffsetX = 0;
            BarOffsetY = 0;
            BarCustomWidth = 0;
            HasCustomOverlayPosition = false;
            OverlayOffsetX = 0;
            OverlayOffsetY = 0;
            OverlayCustomWidth = 0;
            OverlayCustomHeight = 0;
        }

        public static string ConfigPath
        {
            get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "hisquickhistory_config.json"); }
        }

        public void ClampValues()
        {
            if (BackgroundOpacityPercent < 0) BackgroundOpacityPercent = 0;
            if (BackgroundOpacityPercent > 100) BackgroundOpacityPercent = 100;
            if (HoverOpacityPercent < 40) HoverOpacityPercent = 40;
            if (HoverOpacityPercent > 100) HoverOpacityPercent = 100;
            if (DebounceMs < 50) DebounceMs = 50;
            if (DebounceMs > 2000) DebounceMs = 2000;
            if ((int)DisplayMode < 0 || (int)DisplayMode > 2)
                DisplayMode = HistoryDisplayMode.AlwaysOpen;
            if ((int)BackdropStyle < 0 || (int)BackdropStyle > 2)
                BackdropStyle = OverlayBackdropStyle.Transparent;

            if (BarOffsetX < -2400) BarOffsetX = -2400;
            if (BarOffsetX > 1200) BarOffsetX = 1200;
            if (BarOffsetY < -600) BarOffsetY = -600;
            if (BarOffsetY > 1600) BarOffsetY = 1600;
            if (BarCustomWidth != 0)
            {
                if (BarCustomWidth < 125) BarCustomWidth = 125;
                if (BarCustomWidth > 520) BarCustomWidth = 520;
            }

            if (OverlayOffsetX < -2400) OverlayOffsetX = -2400;
            if (OverlayOffsetX > 1200) OverlayOffsetX = 1200;
            if (OverlayOffsetY < -600) OverlayOffsetY = -600;
            if (OverlayOffsetY > 1600) OverlayOffsetY = 1600;
            if (OverlayCustomWidth != 0)
            {
                if (OverlayCustomWidth < 220) OverlayCustomWidth = 220;
                if (OverlayCustomWidth > 760) OverlayCustomWidth = 760;
            }
            if (OverlayCustomHeight != 0)
            {
                if (OverlayCustomHeight < 80) OverlayCustomHeight = 80;
                if (OverlayCustomHeight > 420) OverlayCustomHeight = 420;
            }
        }

        public void ResetCustomLayout()
        {
            HasCustomBarPosition = false;
            BarOffsetX = 0;
            BarOffsetY = 0;
            BarCustomWidth = 0;
            HasCustomOverlayPosition = false;
            OverlayOffsetX = 0;
            OverlayOffsetY = 0;
            OverlayCustomWidth = 0;
            OverlayCustomHeight = 0;
        }

        public static string LegacyConfigPath
        {
            get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "HisQuickHistory", "hisquickhistory_config.json"); }
        }

        public static HistoryConfig Load()
        {
            try
            {
                string path = ConfigPath;
                if (File.Exists(path))
                {
                    string json = File.ReadAllText(path, Encoding.UTF8);
                    return Deserialize(json);
                }

                string legacyPath = LegacyConfigPath;
                if (File.Exists(legacyPath))
                {
                    string json = File.ReadAllText(legacyPath, Encoding.UTF8);
                    HistoryConfig migrated = Deserialize(json);
                    migrated.Save();
                    return migrated;
                }
            }
            catch
            {
            }
            return new HistoryConfig();
        }

        public static HistoryConfig Deserialize(string json)
        {
            if (string.IsNullOrEmpty(json))
                return new HistoryConfig();
            JavaScriptSerializer ser = new JavaScriptSerializer();
            HistoryConfig cfg = ser.Deserialize<HistoryConfig>(json);
            if (cfg == null)
                return new HistoryConfig();
            cfg.ClampValues();
            return cfg;
        }

        public string Serialize()
        {
            ClampValues();
            JavaScriptSerializer ser = new JavaScriptSerializer();
            return FormatJson(ser.Serialize(this));
        }

        public void Save()
        {
            lock (_saveLock)
            {
                try
                {
                    string path = ConfigPath;
                    string tmp = path + ".tmp";
                    File.WriteAllText(tmp, Serialize(), Encoding.UTF8);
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
}
