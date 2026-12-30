using System;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace HisStats
{
    public class StatsConfig
    {
        private static readonly object _saveLock = new object();

        public bool ShowFloatingButton { get; set; }
        public bool IncludeUnapproved { get; set; }
        public bool AutoReturnToPreviousTab { get; set; }
        public bool RunAtStartup { get; set; }
        public bool StartMinimizedToTray { get; set; }
        public string LastExcelPath { get; set; }
        public string ExportTempFolder { get; set; }

        public StatsConfig()
        {
            ShowFloatingButton = true;
            IncludeUnapproved = false;
            AutoReturnToPreviousTab = true;
            RunAtStartup = false;
            StartMinimizedToTray = false;
            LastExcelPath = "";
            ExportTempFolder = "";
        }

        public static string ConfigPath
        {
            get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "hisstats_config.json"); }
        }

        public string GetEffectiveExportFolder()
        {
            if (!string.IsNullOrEmpty(ExportTempFolder))
            {
                try
                {
                    if (!Directory.Exists(ExportTempFolder))
                        Directory.CreateDirectory(ExportTempFolder);
                    return ExportTempFolder;
                }
                catch
                {
                }
            }
            string fallback = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "HisStats",
                "Exports");
            if (!Directory.Exists(fallback))
                Directory.CreateDirectory(fallback);
            return fallback;
        }

        public static StatsConfig Load()
        {
            try
            {
                string path = ConfigPath;
                if (File.Exists(path))
                {
                    string json = File.ReadAllText(path, Encoding.UTF8);
                    JavaScriptSerializer ser = new JavaScriptSerializer();
                    StatsConfig cfg = ser.Deserialize<StatsConfig>(json);
                    if (cfg != null)
                    {
                        if (cfg.LastExcelPath == null) cfg.LastExcelPath = "";
                        if (cfg.ExportTempFolder == null) cfg.ExportTempFolder = "";
                        return cfg;
                    }
                }
            }
            catch
            {
            }
            return new StatsConfig();
        }

        public void Save()
        {
            lock (_saveLock)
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
