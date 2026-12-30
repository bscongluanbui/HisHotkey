using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace HisStats
{
    public class StatsConfig
    {
        public static readonly string[] DefaultHisImagingGroupKeys = new string[]
        {
            "SA", "SA_TIM", "XQ_KTS", "XQ", "CT", "MRI"
        };

        private static readonly object _saveLock = new object();

        public bool ShowFloatingButton { get; set; }
        public bool IncludeUnapproved { get; set; }
        public bool AutoReturnToPreviousTab { get; set; }
        public bool EnableHiddenFastExport { get; set; }
        public bool FilterImagingGroupsOnHis { get; set; }
        public List<string> SelectedHisImagingGroups { get; set; }
        public bool RunAtStartup { get; set; }
        public bool StartMinimizedToTray { get; set; }
        public string LastExcelPath { get; set; }
        public string ExportTempFolder { get; set; }

        // Custom floating button offset stored in DPI-independent (96-DPI logical) pixels relative to (tabChuaRect.Right, tabChuaRect.Top)
        public bool HasCustomButtonPosition { get; set; }
        public int ButtonOffsetX { get; set; }
        public int ButtonOffsetY { get; set; }

        public StatsConfig()
        {
            ShowFloatingButton = true;
            IncludeUnapproved = false;
            AutoReturnToPreviousTab = true;
            EnableHiddenFastExport = true;
            FilterImagingGroupsOnHis = true;
            SelectedHisImagingGroups = new List<string>(DefaultHisImagingGroupKeys);
            RunAtStartup = false;
            StartMinimizedToTray = false;
            LastExcelPath = "";
            ExportTempFolder = "";
            HasCustomButtonPosition = false;
            ButtonOffsetX = 0;
            ButtonOffsetY = 0;
        }

        public void ClampValues()
        {
            if (LastExcelPath == null) LastExcelPath = "";
            if (ExportTempFolder == null) ExportTempFolder = "";
            if (ButtonOffsetX < -1200) ButtonOffsetX = -1200;
            if (ButtonOffsetX > 2000) ButtonOffsetX = 2000;
            if (ButtonOffsetY < -400) ButtonOffsetY = -400;
            if (ButtonOffsetY > 1000) ButtonOffsetY = 1000;

            List<string> cleaned = new List<string>();
            if (SelectedHisImagingGroups != null)
            {
                for (int i = 0; i < DefaultHisImagingGroupKeys.Length; i++)
                {
                    string key = DefaultHisImagingGroupKeys[i];
                    for (int j = 0; j < SelectedHisImagingGroups.Count; j++)
                    {
                        string cand = SelectedHisImagingGroups[j];
                        if (!string.IsNullOrEmpty(cand) &&
                            string.Equals(cand.Trim(), key, StringComparison.OrdinalIgnoreCase))
                        {
                            cleaned.Add(key);
                            break;
                        }
                    }
                }
            }
            if (cleaned.Count == 0)
                cleaned.AddRange(DefaultHisImagingGroupKeys);
            SelectedHisImagingGroups = cleaned;
        }

        public void ResetCustomButtonPosition()
        {
            HasCustomButtonPosition = false;
            ButtonOffsetX = 0;
            ButtonOffsetY = 0;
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
                    return Deserialize(json);
                }
            }
            catch
            {
            }
            return new StatsConfig();
        }

        public static StatsConfig Deserialize(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
                return new StatsConfig();
            JavaScriptSerializer ser = new JavaScriptSerializer();
            StatsConfig cfg = ser.Deserialize<StatsConfig>(json);
            if (cfg == null)
                return new StatsConfig();
            if (json.IndexOf("\"EnableHiddenFastExport\"", StringComparison.OrdinalIgnoreCase) < 0)
                cfg.EnableHiddenFastExport = true;
            if (json.IndexOf("\"FilterImagingGroupsOnHis\"", StringComparison.OrdinalIgnoreCase) < 0)
                cfg.FilterImagingGroupsOnHis = true;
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
                    ClampValues();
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
