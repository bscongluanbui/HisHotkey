using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace HisStats
{
    public class CaseRecord
    {
        public int Stt { get; set; }
        public string MaYTe { get; set; }
        public string TenBenhNhan { get; set; }
        public string NhomDichVu { get; set; }
        public string GroupBucket { get; set; }
        public string TenDichVu { get; set; }
        public bool IsUltrasound { get; set; }
        public string LoaiSieuAm { get; set; }
        public string LoaiXQuang { get; set; }
        public bool HasApprover { get; set; }
        public string NguoiDuyet { get; set; }
        public string BacSiChiDinh { get; set; }
        public string ThoiGianDuyetRaw { get; set; }
        public DateTime? ThoiGianDuyet { get; set; }
        public int LuotNgoaiTru { get; set; }
        public int LuotNoiTru { get; set; }
        public int TongLuot { get; set; }
    }

    public class ParsedReportResult
    {
        public string SourceFilePath { get; set; }
        public string DateRangeSubtitle { get; set; }
        public string LoggedInDoctor { get; set; }
        public DateTime? ExportedAt { get; set; }
        public DateTime LoadedAt { get; set; }
        public bool UsedHiddenFastExport { get; set; }
        public bool UsedFilteredCdhaExport { get; set; }
        public int FilteredGroupCount { get; set; }
        public List<CaseRecord> Records { get; set; }
        public int? ReportGrandTotal { get; set; }
        public int ParsedTotal { get; set; }
        public int TotalNgoaiTru { get; set; }
        public int TotalNoiTru { get; set; }
        public List<string> Warnings { get; set; }

        public ParsedReportResult()
        {
            SourceFilePath = "";
            DateRangeSubtitle = "";
            LoggedInDoctor = "";
            LoadedAt = DateTime.Now;
            Records = new List<CaseRecord>();
            Warnings = new List<string>();
        }
    }

    public static class RisExcelParser
    {
        private static readonly Regex _multiSpaceRegex = new Regex(@"\s+", RegexOptions.Compiled);

        public static ParsedReportResult ParseFile(string xlsxPath)
        {
            if (string.IsNullOrEmpty(xlsxPath) || !File.Exists(xlsxPath))
                throw new FileNotFoundException("Không tìm thấy file Excel: " + xlsxPath);

            ParsedReportResult result = new ParsedReportResult();
            result.SourceFilePath = xlsxPath;
            result.LoadedAt = DateTime.Now;
            try { result.ExportedAt = File.GetLastWriteTime(xlsxPath); }
            catch { result.ExportedAt = result.LoadedAt; }

            using (FileStream fs = new FileStream(xlsxPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (ZipArchive zip = new ZipArchive(fs, ZipArchiveMode.Read, false))
            {
                List<string> sharedStrings = ReadSharedStrings(zip);
                string sheetEntryPath = ResolveFirstWorksheetPath(zip);
                ZipArchiveEntry sheetEntry = zip.GetEntry(sheetEntryPath);
                if (sheetEntry == null)
                    sheetEntry = zip.GetEntry("xl/worksheets/sheet1.xml");
                if (sheetEntry == null)
                    throw new InvalidDataException("File Excel không có worksheet dữ liệu.");

                XmlReaderSettings readerSettings = CreateSafeXmlReaderSettings();
                bool anyRowSeen = false;
                bool headerFound = false;
                string colStt = "";
                string colMaYTe = "";
                string colTenBn = "";
                string colNhom = "";
                string colDichVu = "";
                string colNguoiDuyet = "";
                string colThoiGian = "";
                string colNgoaiTru = "";
                string colNoiTru = "";
                string colTongLuot = "";
                string currentOrderingDoctor = "";

                Dictionary<string, string> cells = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                StringBuilder cellSb = new StringBuilder(128);

                using (Stream ss = sheetEntry.Open())
                using (XmlReader reader = XmlReader.Create(ss, readerSettings))
                {
                    int sheetDataDepth = -1;
                    while (reader.Read())
                    {
                        if (reader.NodeType == XmlNodeType.Element)
                        {
                            if (sheetDataDepth < 0)
                            {
                                if (reader.LocalName == "sheetData" && !reader.IsEmptyElement)
                                    sheetDataDepth = reader.Depth;
                                continue;
                            }

                            if (reader.LocalName == "row")
                            {
                                anyRowSeen = true;
                                if (reader.IsEmptyElement)
                                    continue;

                                cells.Clear();
                                int rowDepth = reader.Depth;
                                while (reader.Read())
                                {
                                    if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "c")
                                    {
                                        string cellRef = reader.GetAttribute("r") ?? "";
                                        string cellType = reader.GetAttribute("t") ?? "";
                                        string col = ExtractColumnLetters(cellRef);
                                        if (!reader.IsEmptyElement)
                                        {
                                            ReadCellIntoMap(reader, reader.Depth, col, cellType, sharedStrings, cells, cellSb);
                                        }
                                        else if (!string.IsNullOrEmpty(col))
                                        {
                                            cells[col] = "";
                                        }
                                    }
                                    else if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == rowDepth && reader.LocalName == "row")
                                    {
                                        break;
                                    }
                                }

                                if (cells.Count == 0) continue;

                                string colA = GetCell(cells, "A").Trim();

                                if (!headerFound)
                                {
                                    foreach (KeyValuePair<string, string> kv in cells)
                                    {
                                        if (string.IsNullOrEmpty(result.DateRangeSubtitle) &&
                                            kv.Value.IndexOf("Từ ngày", StringComparison.OrdinalIgnoreCase) >= 0)
                                        {
                                            result.DateRangeSubtitle = NormalizeSpaces(kv.Value);
                                        }
                                        if (IsHeaderMatch(kv.Value, "Người duyệt"))
                                        {
                                            headerFound = true;
                                        }
                                    }

                                    if (headerFound)
                                    {
                                        foreach (KeyValuePair<string, string> kv in cells)
                                        {
                                            string norm = UltrasoundClassifier.NormalizeText(kv.Value);
                                            if (norm == "stt") colStt = kv.Key;
                                            else if (norm == "ma y te" || norm == "ma nguoi benh") colMaYTe = kv.Key;
                                            else if (norm == "ten benh nhan" || norm == "ho va ten") colTenBn = kv.Key;
                                            else if (norm == "nhom dich vu") colNhom = kv.Key;
                                            else if (norm == "ten dich vu") colDichVu = kv.Key;
                                            else if (norm == "nguoi duyet") colNguoiDuyet = kv.Key;
                                            else if (norm == "thoi gian duyet") colThoiGian = kv.Key;
                                            else if (norm == "ngoai tru") colNgoaiTru = kv.Key;
                                            else if (norm == "noi tru") colNoiTru = kv.Key;
                                            else if (norm == "tong luot") colTongLuot = kv.Key;
                                        }
                                    }
                                    continue;
                                }

                                // Check group / subtotal / grand total / footer rows
                                string colANorm = UltrasoundClassifier.NormalizeText(colA);
                                if (colANorm.StartsWith("bac si chi dinh", StringComparison.Ordinal))
                                {
                                    currentOrderingDoctor = ExtractOrderingDoctorName(colA);
                                    continue;
                                }
                                if (colANorm.StartsWith("cong theo bac si", StringComparison.Ordinal))
                                {
                                    continue;
                                }
                                if (colANorm.StartsWith("tong cong", StringComparison.Ordinal))
                                {
                                    int grandVal;
                                    if (TryParseInt(GetCell(cells, colTongLuot), out grandVal))
                                    {
                                        result.ReportGrandTotal = grandVal;
                                    }
                                    else
                                    {
                                        int oVal, iVal;
                                        bool hasO = TryParseInt(GetCell(cells, colNgoaiTru), out oVal);
                                        bool hasI = TryParseInt(GetCell(cells, colNoiTru), out iVal);
                                        if (hasO || hasI)
                                            result.ReportGrandTotal = (hasO ? oVal : 0) + (hasI ? iVal : 0);
                                    }
                                    continue;
                                }
                                if (colANorm == "nguoi lap" || ContainsCellText(cells, "nguoi lap"))
                                {
                                    continue;
                                }

                                // Detail row requires numeric positive STT + service or group text
                                string sttText = GetCell(cells, colStt).Trim();
                                int stt;
                                if (!TryParseInt(sttText, out stt) || stt <= 0)
                                    continue;

                                string nhom = NormalizeSpaces(GetCell(cells, colNhom));
                                string tenDv = NormalizeSpaces(GetCell(cells, colDichVu));
                                if (string.IsNullOrEmpty(nhom) && string.IsNullOrEmpty(tenDv))
                                    continue;

                                string rawNguoiDuyet = NormalizeSpaces(GetCell(cells, colNguoiDuyet));
                                bool hasApprover = !string.IsNullOrEmpty(rawNguoiDuyet);
                                string nguoiDuyet = hasApprover ? rawNguoiDuyet : "(Chưa duyệt)";

                                string tgRaw = NormalizeSpaces(GetCell(cells, colThoiGian));
                                DateTime? tgParsed = ParseDateTimeFlexible(tgRaw);

                                int ngoaiTru = 0;
                                int noiTru = 0;
                                int tongLuot = 0;
                                TryParseInt(GetCell(cells, colNgoaiTru), out ngoaiTru);
                                TryParseInt(GetCell(cells, colNoiTru), out noiTru);
                                bool hasTong = TryParseInt(GetCell(cells, colTongLuot), out tongLuot);
                                if (!hasTong || tongLuot <= 0)
                                {
                                    tongLuot = ngoaiTru + noiTru;
                                    if (tongLuot <= 0) tongLuot = 1;
                                }

                                CaseRecord rec = new CaseRecord();
                                rec.Stt = stt;
                                rec.MaYTe = GetCell(cells, colMaYTe).Trim();
                                rec.TenBenhNhan = NormalizeSpaces(GetCell(cells, colTenBn));
                                rec.NhomDichVu = nhom;
                                rec.TenDichVu = tenDv;
                                rec.GroupBucket = UltrasoundClassifier.ClassifyServiceGroupBucket(nhom, tenDv);
                                rec.IsUltrasound = UltrasoundClassifier.IsUltrasound(nhom, tenDv);
                                rec.LoaiSieuAm = rec.IsUltrasound ? UltrasoundClassifier.ClassifyUltrasoundType(nhom, tenDv) : "";
                                rec.LoaiXQuang = (rec.GroupBucket == "X-Quang") ? UltrasoundClassifier.ClassifyXQuangType(nhom, tenDv) : "";
                                rec.HasApprover = hasApprover;
                                rec.NguoiDuyet = nguoiDuyet;
                                rec.BacSiChiDinh = currentOrderingDoctor;
                                rec.ThoiGianDuyetRaw = tgRaw;
                                rec.ThoiGianDuyet = tgParsed;
                                rec.LuotNgoaiTru = ngoaiTru;
                                rec.LuotNoiTru = noiTru;
                                rec.TongLuot = tongLuot;

                                result.Records.Add(rec);
                                result.ParsedTotal += rec.TongLuot;
                                result.TotalNgoaiTru += rec.LuotNgoaiTru;
                                result.TotalNoiTru += rec.LuotNoiTru;
                            }
                        }
                        else if (reader.NodeType == XmlNodeType.EndElement && sheetDataDepth >= 0 &&
                                 reader.Depth == sheetDataDepth && reader.LocalName == "sheetData")
                        {
                            break;
                        }
                    }
                }

                if (!anyRowSeen)
                {
                    result.Warnings.Add("File Excel không có dòng dữ liệu nào.");
                    return result;
                }

                if (!headerFound)
                {
                    result.Warnings.Add("Không tìm thấy dòng tiêu đề chứa cột 'Người duyệt'. Hãy kiểm tra đúng báo cáo RIS00B0300302.");
                }
                else if (result.ReportGrandTotal.HasValue && result.ReportGrandTotal.Value != result.ParsedTotal)
                {
                    result.Warnings.Add("Tổng đọc được (" + result.ParsedTotal + ") khác TỔNG CỘNG trên báo cáo (" + result.ReportGrandTotal.Value + ").");
                }
            }

            return result;
        }

        private static XmlReaderSettings CreateSafeXmlReaderSettings()
        {
            XmlReaderSettings settings = new XmlReaderSettings();
            settings.DtdProcessing = DtdProcessing.Prohibit;
            settings.IgnoreComments = true;
            settings.IgnoreWhitespace = false;
            settings.IgnoreProcessingInstructions = true;
            settings.CloseInput = false;
            return settings;
        }

        private static string ExtractColumnLetters(string cellRef)
        {
            if (string.IsNullOrEmpty(cellRef)) return "";
            int i = 0;
            int len = cellRef.Length;
            while (i < len)
            {
                char ch = cellRef[i];
                if ((ch >= 'A' && ch <= 'Z') || (ch >= 'a' && ch <= 'z'))
                    i++;
                else
                    break;
            }
            if (i == 0 || i >= len) return "";
            int d = i;
            while (d < len)
            {
                char ch = cellRef[d];
                if (ch >= '0' && ch <= '9')
                    d++;
                else
                    return "";
            }
            return cellRef.Substring(0, i).ToUpperInvariant();
        }

        private static List<string> ReadSharedStrings(ZipArchive zip)
        {
            List<string> list = new List<string>();
            ZipArchiveEntry entry = zip.GetEntry("xl/sharedStrings.xml");
            if (entry == null) return list;

            XmlReaderSettings settings = CreateSafeXmlReaderSettings();
            StringBuilder sb = new StringBuilder(64);
            bool inSi = false;
            int siDepth = -1;
            int rPhDepth = -1;
            bool inT = false;
            int tDepth = -1;

            using (Stream s = entry.Open())
            using (XmlReader reader = XmlReader.Create(s, settings))
            {
                while (reader.Read())
                {
                    XmlNodeType nt = reader.NodeType;
                    if (nt == XmlNodeType.Element)
                    {
                        string ln = reader.LocalName;
                        if (!inSi && ln == "si")
                        {
                            if (reader.IsEmptyElement)
                            {
                                list.Add("");
                            }
                            else
                            {
                                sb.Length = 0;
                                inSi = true;
                                siDepth = reader.Depth;
                                rPhDepth = -1;
                                inT = false;
                                tDepth = -1;
                            }
                        }
                        else if (inSi && rPhDepth < 0 && ln == "rPh" && !reader.IsEmptyElement)
                        {
                            rPhDepth = reader.Depth;
                        }
                        else if (inSi && rPhDepth < 0 && ln == "t" && !reader.IsEmptyElement)
                        {
                            inT = true;
                            tDepth = reader.Depth;
                        }
                    }
                    else if (inSi && inT && rPhDepth < 0 &&
                             (nt == XmlNodeType.Text || nt == XmlNodeType.SignificantWhitespace || nt == XmlNodeType.Whitespace || nt == XmlNodeType.CDATA))
                    {
                        sb.Append(reader.Value);
                    }
                    else if (nt == XmlNodeType.EndElement)
                    {
                        int d = reader.Depth;
                        string ln = reader.LocalName;
                        if (inT && d == tDepth && ln == "t")
                        {
                            inT = false;
                            tDepth = -1;
                        }
                        else if (rPhDepth >= 0 && d == rPhDepth && ln == "rPh")
                        {
                            rPhDepth = -1;
                        }
                        else if (inSi && d == siDepth && ln == "si")
                        {
                            list.Add(sb.ToString());
                            inSi = false;
                            siDepth = -1;
                            rPhDepth = -1;
                            inT = false;
                            tDepth = -1;
                        }
                    }
                }
            }
            return list;
        }

        private static void ReadCellIntoMap(
            XmlReader reader,
            int cDepth,
            string col,
            string cellType,
            List<string> sharedStrings,
            Dictionary<string, string> cells,
            StringBuilder sb)
        {
            sb.Length = 0;
            bool isInline = (cellType == "inlineStr");
            bool inV = false;
            int vDepth = -1;
            bool inIs = false;
            int isDepth = -1;
            bool inT = false;
            int tDepth = -1;
            int rPhDepth = -1;

            while (reader.Read())
            {
                XmlNodeType nt = reader.NodeType;
                if (nt == XmlNodeType.Element)
                {
                    string ln = reader.LocalName;
                    if (isInline)
                    {
                        if (!inIs && ln == "is" && !reader.IsEmptyElement)
                        {
                            inIs = true;
                            isDepth = reader.Depth;
                        }
                        else if (inIs && rPhDepth < 0 && ln == "rPh" && !reader.IsEmptyElement)
                        {
                            rPhDepth = reader.Depth;
                        }
                        else if (inIs && rPhDepth < 0 && ln == "t" && !reader.IsEmptyElement)
                        {
                            inT = true;
                            tDepth = reader.Depth;
                        }
                    }
                    else
                    {
                        if (!inV && ln == "v" && !reader.IsEmptyElement)
                        {
                            inV = true;
                            vDepth = reader.Depth;
                        }
                    }
                }
                else if (nt == XmlNodeType.Text || nt == XmlNodeType.SignificantWhitespace || nt == XmlNodeType.Whitespace || nt == XmlNodeType.CDATA)
                {
                    if (inV || (inIs && inT && rPhDepth < 0))
                    {
                        sb.Append(reader.Value);
                    }
                }
                else if (nt == XmlNodeType.EndElement)
                {
                    int d = reader.Depth;
                    string ln = reader.LocalName;
                    if (inV && d == vDepth && ln == "v")
                    {
                        inV = false;
                        vDepth = -1;
                    }
                    else if (inT && d == tDepth && ln == "t")
                    {
                        inT = false;
                        tDepth = -1;
                    }
                    else if (rPhDepth >= 0 && d == rPhDepth && ln == "rPh")
                    {
                        rPhDepth = -1;
                    }
                    else if (inIs && d == isDepth && ln == "is")
                    {
                        inIs = false;
                        isDepth = -1;
                    }
                    else if (d == cDepth && ln == "c")
                    {
                        break;
                    }
                }
            }

            if (string.IsNullOrEmpty(col))
                return;

            string raw = sb.ToString();
            if (cellType == "s")
            {
                int idx;
                if (int.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out idx) &&
                    idx >= 0 && idx < sharedStrings.Count)
                    cells[col] = sharedStrings[idx];
                else
                    cells[col] = "";
            }
            else
            {
                cells[col] = raw;
            }
        }

        private static string ResolveFirstWorksheetPath(ZipArchive zip)
        {
            try
            {
                ZipArchiveEntry wbEntry = zip.GetEntry("xl/workbook.xml");
                ZipArchiveEntry relEntry = zip.GetEntry("xl/_rels/workbook.xml.rels");
                if (wbEntry == null || relEntry == null)
                    return "xl/worksheets/sheet1.xml";

                XmlDocument wbDoc = new XmlDocument();
                using (Stream s = wbEntry.Open()) wbDoc.Load(s);

                XmlNode firstSheet = wbDoc.SelectSingleNode("//*[local-name()='sheets']/*[local-name()='sheet'][1]");
                if (firstSheet == null || firstSheet.Attributes == null)
                    return "xl/worksheets/sheet1.xml";

                string rid = "";
                foreach (XmlAttribute attr in firstSheet.Attributes)
                {
                    if (attr.LocalName == "id")
                    {
                        rid = attr.Value;
                        break;
                    }
                }
                if (string.IsNullOrEmpty(rid))
                    return "xl/worksheets/sheet1.xml";

                XmlDocument relDoc = new XmlDocument();
                using (Stream s = relEntry.Open()) relDoc.Load(s);

                XmlNodeList rels = relDoc.SelectNodes("//*[local-name()='Relationship']");
                if (rels != null)
                {
                    for (int i = 0; i < rels.Count; i++)
                    {
                        XmlNode rn = rels[i];
                        if (rn.Attributes != null && rn.Attributes["Id"] != null && rn.Attributes["Id"].Value == rid)
                        {
                            string target = rn.Attributes["Target"] != null ? rn.Attributes["Target"].Value : "";
                            target = target.TrimStart('/').Replace('\\', '/');
                            if (!target.StartsWith("xl/", StringComparison.OrdinalIgnoreCase))
                                target = "xl/" + target;
                            return target;
                        }
                    }
                }
            }
            catch
            {
            }
            return "xl/worksheets/sheet1.xml";
        }

        private static string GetCell(Dictionary<string, string> cells, string col)
        {
            if (string.IsNullOrEmpty(col)) return "";
            string val;
            return cells.TryGetValue(col, out val) ? (val ?? "") : "";
        }

        private static bool IsHeaderMatch(string cellText, string expected)
        {
            return string.Equals(
                UltrasoundClassifier.NormalizeText(cellText),
                UltrasoundClassifier.NormalizeText(expected),
                StringComparison.Ordinal);
        }

        private static bool ContainsCellText(Dictionary<string, string> cells, string expectedNorm)
        {
            foreach (string v in cells.Values)
            {
                if (UltrasoundClassifier.NormalizeText(v) == expectedNorm)
                    return true;
            }
            return false;
        }

        private static string ExtractOrderingDoctorName(string raw)
        {
            string s = NormalizeSpaces(raw);
            int bullet = s.IndexOf('•');
            if (bullet >= 0) s = s.Substring(bullet + 1).Trim();
            else
            {
                int colon = s.IndexOf(':');
                if (colon >= 0) s = s.Substring(colon + 1).Trim();
            }
            int idPos = s.IndexOf("(ID", StringComparison.OrdinalIgnoreCase);
            if (idPos > 0) s = s.Substring(0, idPos).Trim();
            return s;
        }

        private static string NormalizeSpaces(string input)
        {
            if (string.IsNullOrEmpty(input)) return "";
            return _multiSpaceRegex.Replace(input.Trim(), " ");
        }

        private static bool TryParseInt(string raw, out int value)
        {
            value = 0;
            if (string.IsNullOrEmpty(raw)) return false;
            string s = raw.Trim();
            if (int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
                return true;
            double d;
            if (double.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out d))
            {
                value = (int)Math.Round(d);
                return true;
            }
            return false;
        }

        private static DateTime? ParseDateTimeFlexible(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return null;
            string s = raw.Trim();
            string[] formats = new string[] {
                "dd/MM/yyyy HH:mm:ss",
                "dd/MM/yyyy HH:mm",
                "d/M/yyyy H:mm:ss",
                "d/M/yyyy H:mm",
                "dd/MM/yyyy H:mm",
                "d/M/yyyy HH:mm",
                "dd/MM/yyyy"
            };
            DateTime dt;
            if (DateTime.TryParseExact(s, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out dt))
                return dt;

            double oaDate;
            if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out oaDate) && oaDate > 20000 && oaDate < 80000)
            {
                try { return DateTime.FromOADate(oaDate); } catch { }
            }

            if (DateTime.TryParse(s, new CultureInfo("vi-VN"), DateTimeStyles.None, out dt))
                return dt;

            return null;
        }

        public static ParsedReportResult MergeParsedReports(
            List<ParsedReportResult> parts,
            DateTime fromDate,
            DateTime toDate,
            string loggedInDoctor,
            bool usedHiddenFast,
            int requestedGroupCount)
        {
            ParsedReportResult merged = new ParsedReportResult();
            merged.LoggedInDoctor = loggedInDoctor ?? "";
            merged.UsedHiddenFastExport = usedHiddenFast;
            merged.UsedFilteredCdhaExport = true;
            merged.FilteredGroupCount = requestedGroupCount;
            merged.ExportedAt = DateTime.Now;
            merged.LoadedAt = DateTime.Now;

            string subtitle = "";
            int stt = 1;
            if (parts != null)
            {
                for (int p = 0; p < parts.Count; p++)
                {
                    ParsedReportResult part = parts[p];
                    if (part == null) continue;
                    if (string.IsNullOrEmpty(subtitle) && !string.IsNullOrEmpty(part.DateRangeSubtitle))
                        subtitle = part.DateRangeSubtitle;

                    if (part.Warnings != null)
                    {
                        for (int w = 0; w < part.Warnings.Count; w++)
                        {
                            if (!string.IsNullOrEmpty(part.Warnings[w]))
                                merged.Warnings.Add(part.Warnings[w]);
                        }
                    }

                    if (part.Records == null) continue;
                    for (int r = 0; r < part.Records.Count; r++)
                    {
                        CaseRecord rec = part.Records[r];
                        if (rec == null) continue;
                        rec.Stt = stt++;
                        merged.Records.Add(rec);
                        merged.ParsedTotal += rec.TongLuot;
                        merged.TotalNgoaiTru += rec.LuotNgoaiTru;
                        merged.TotalNoiTru += rec.LuotNoiTru;
                    }
                }
            }

            if (string.IsNullOrEmpty(subtitle))
            {
                subtitle = "Từ ngày " + fromDate.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) +
                           " đến ngày " + toDate.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
            }
            merged.DateRangeSubtitle = subtitle;
            merged.ReportGrandTotal = merged.ParsedTotal;
            return merged;
        }

        public static void WriteMergedRisReportXlsx(string targetPath, ParsedReportResult merged)
        {
            if (string.IsNullOrEmpty(targetPath))
                throw new ArgumentException("Đường dẫn file Excel không hợp lệ.", "targetPath");
            if (merged == null)
                throw new ArgumentNullException("merged");

            string dir = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                Directory.CreateDirectory(dir);

            string tmpPath = targetPath + ".tmp";
            if (File.Exists(tmpPath))
            {
                try { File.Delete(tmpPath); } catch { }
            }

            try
            {
                using (FileStream fs = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None))
                using (ZipArchive zip = new ZipArchive(fs, ZipArchiveMode.Create, false))
                {
                    WriteUtf8Entry(zip, "[Content_Types].xml",
                        "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                        "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">" +
                        "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>" +
                        "<Default Extension=\"xml\" ContentType=\"application/xml\"/>" +
                        "<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>" +
                        "<Override PartName=\"/xl/worksheets/sheet1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>" +
                        "<Override PartName=\"/xl/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml\"/>" +
                        "</Types>");

                    WriteUtf8Entry(zip, "_rels/.rels",
                        "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                        "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                        "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/>" +
                        "</Relationships>");

                    WriteUtf8Entry(zip, "xl/workbook.xml",
                        "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                        "<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\">" +
                        "<sheets><sheet name=\"RIS00B0300302\" sheetId=\"1\" r:id=\"rId1\"/></sheets>" +
                        "</workbook>");

                    WriteUtf8Entry(zip, "xl/_rels/workbook.xml.rels",
                        "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                        "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                        "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet1.xml\"/>" +
                        "<Relationship Id=\"rId2\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/>" +
                        "</Relationships>");

                    WriteUtf8Entry(zip, "xl/styles.xml",
                        "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                        "<styleSheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">" +
                        "<fonts count=\"1\"><font><sz val=\"10\"/><name val=\"Calibri\"/></font></fonts>" +
                        "<fills count=\"2\"><fill><patternFill patternType=\"none\"/></fill><fill><patternFill patternType=\"gray125\"/></fill></fills>" +
                        "<borders count=\"1\"><border><left/><right/><top/><bottom/><diagonal/></border></borders>" +
                        "<cellStyleXfs count=\"1\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\"/></cellStyleXfs>" +
                        "<cellXfs count=\"1\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\"/></cellXfs>" +
                        "</styleSheet>");

                    ZipArchiveEntry sheetEntry = zip.CreateEntry("xl/worksheets/sheet1.xml", CompressionLevel.Fastest);
                    XmlWriterSettings ws = new XmlWriterSettings();
                    ws.Encoding = new UTF8Encoding(false);
                    ws.Indent = false;
                    ws.CheckCharacters = true;

                    using (Stream sheetStream = sheetEntry.Open())
                    using (XmlWriter xw = XmlWriter.Create(sheetStream, ws))
                    {
                        const string ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
                        xw.WriteStartDocument(true);
                        xw.WriteStartElement("worksheet", ns);
                        xw.WriteStartElement("sheetData", ns);

                        int rowNum = 1;
                        xw.WriteStartElement("row", ns);
                        xw.WriteAttributeString("r", rowNum.ToString(CultureInfo.InvariantCulture));
                        WriteInlineStrCell(xw, ns, "A", rowNum, "CLS - 02 - THỐNG KÊ CHỈ ĐỊNH DỊCH VỤ THEO BÁC SĨ (Lọc nhóm CĐHA)");
                        xw.WriteEndElement();
                        rowNum++;

                        xw.WriteStartElement("row", ns);
                        xw.WriteAttributeString("r", rowNum.ToString(CultureInfo.InvariantCulture));
                        WriteInlineStrCell(xw, ns, "A", rowNum, merged.DateRangeSubtitle ?? "");
                        xw.WriteEndElement();
                        rowNum++;

                        string[] headers = new string[]
                        {
                            "STT", "Mã y tế", "Tên bệnh nhân", "Nhóm dịch vụ", "Tên dịch vụ",
                            "Người duyệt", "Thời gian duyệt", "Ngoại trú", "Nội trú", "Tổng lượt"
                        };
                        string[] cols = new string[] { "A", "B", "C", "D", "E", "F", "G", "H", "I", "J" };
                        xw.WriteStartElement("row", ns);
                        xw.WriteAttributeString("r", rowNum.ToString(CultureInfo.InvariantCulture));
                        for (int h = 0; h < headers.Length; h++)
                        {
                            WriteInlineStrCell(xw, ns, cols[h], rowNum, headers[h]);
                        }
                        xw.WriteEndElement();
                        rowNum++;

                        string lastOrderingDoc = "";
                        if (merged.Records != null)
                        {
                            for (int i = 0; i < merged.Records.Count; i++)
                            {
                                CaseRecord rec = merged.Records[i];
                                if (rec == null) continue;

                                string ordDoc = (rec.BacSiChiDinh ?? "").Trim();
                                if (!string.IsNullOrEmpty(ordDoc) &&
                                    !string.Equals(ordDoc, lastOrderingDoc, StringComparison.Ordinal))
                                {
                                    xw.WriteStartElement("row", ns);
                                    xw.WriteAttributeString("r", rowNum.ToString(CultureInfo.InvariantCulture));
                                    WriteInlineStrCell(xw, ns, "A", rowNum, "Bác sĩ chỉ định • " + ordDoc);
                                    xw.WriteEndElement();
                                    rowNum++;
                                    lastOrderingDoc = ordDoc;
                                }

                                xw.WriteStartElement("row", ns);
                                xw.WriteAttributeString("r", rowNum.ToString(CultureInfo.InvariantCulture));
                                WriteNumericCell(xw, ns, "A", rowNum, rec.Stt);
                                WriteInlineStrCell(xw, ns, "B", rowNum, rec.MaYTe ?? "");
                                WriteInlineStrCell(xw, ns, "C", rowNum, rec.TenBenhNhan ?? "");
                                WriteInlineStrCell(xw, ns, "D", rowNum, rec.NhomDichVu ?? "");
                                WriteInlineStrCell(xw, ns, "E", rowNum, rec.TenDichVu ?? "");
                                WriteInlineStrCell(xw, ns, "F", rowNum, rec.HasApprover ? (rec.NguoiDuyet ?? "") : "");
                                WriteInlineStrCell(xw, ns, "G", rowNum, rec.ThoiGianDuyetRaw ?? "");
                                WriteNumericCell(xw, ns, "H", rowNum, rec.LuotNgoaiTru);
                                WriteNumericCell(xw, ns, "I", rowNum, rec.LuotNoiTru);
                                WriteNumericCell(xw, ns, "J", rowNum, rec.TongLuot);
                                xw.WriteEndElement();
                                rowNum++;
                            }
                        }

                        xw.WriteStartElement("row", ns);
                        xw.WriteAttributeString("r", rowNum.ToString(CultureInfo.InvariantCulture));
                        WriteInlineStrCell(xw, ns, "A", rowNum, "TỔNG CỘNG");
                        WriteNumericCell(xw, ns, "H", rowNum, merged.TotalNgoaiTru);
                        WriteNumericCell(xw, ns, "I", rowNum, merged.TotalNoiTru);
                        WriteNumericCell(xw, ns, "J", rowNum, merged.ParsedTotal);
                        xw.WriteEndElement();

                        xw.WriteEndElement(); // sheetData
                        xw.WriteEndElement(); // worksheet
                        xw.WriteEndDocument();
                    }
                }

                if (File.Exists(targetPath))
                {
                    try
                    {
                        File.Replace(tmpPath, targetPath, null, true);
                    }
                    catch
                    {
                        File.Copy(tmpPath, targetPath, true);
                        try { File.Delete(tmpPath); } catch { }
                    }
                }
                else
                {
                    File.Move(tmpPath, targetPath);
                }
            }
            catch
            {
                try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
                throw;
            }
        }

        private static void WriteUtf8Entry(ZipArchive zip, string entryName, string content)
        {
            ZipArchiveEntry entry = zip.CreateEntry(entryName, CompressionLevel.Fastest);
            using (Stream s = entry.Open())
            {
                byte[] bytes = new UTF8Encoding(false).GetBytes(content);
                s.Write(bytes, 0, bytes.Length);
            }
        }

        private static void WriteInlineStrCell(XmlWriter xw, string ns, string col, int rowNum, string value)
        {
            xw.WriteStartElement("c", ns);
            xw.WriteAttributeString("r", col + rowNum.ToString(CultureInfo.InvariantCulture));
            xw.WriteAttributeString("t", "inlineStr");
            xw.WriteStartElement("is", ns);
            xw.WriteStartElement("t", ns);
            string clean = SanitizeXmlString(value);
            if (clean.Length > 0 && (char.IsWhiteSpace(clean[0]) || char.IsWhiteSpace(clean[clean.Length - 1])))
                xw.WriteAttributeString("xml", "space", null, "preserve");
            xw.WriteString(clean);
            xw.WriteEndElement();
            xw.WriteEndElement();
            xw.WriteEndElement();
        }

        private static void WriteNumericCell(XmlWriter xw, string ns, string col, int rowNum, int value)
        {
            xw.WriteStartElement("c", ns);
            xw.WriteAttributeString("r", col + rowNum.ToString(CultureInfo.InvariantCulture));
            xw.WriteStartElement("v", ns);
            xw.WriteString(value.ToString(CultureInfo.InvariantCulture));
            xw.WriteEndElement();
            xw.WriteEndElement();
        }

        public static string SanitizeXmlString(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            StringBuilder sb = null;
            for (int i = 0; i < s.Length; i++)
            {
                char ch = s[i];
                bool valid = true;
                if (ch < 0x20)
                {
                    valid = (ch == '\t' || ch == '\r' || ch == '\n');
                }
                else if (ch == 0xFFFE || ch == 0xFFFF)
                {
                    valid = false;
                }
                else if (char.IsHighSurrogate(ch))
                {
                    if (i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
                    {
                        if (sb != null)
                        {
                            sb.Append(ch);
                            sb.Append(s[i + 1]);
                        }
                        i++;
                        continue;
                    }
                    valid = false;
                }
                else if (char.IsLowSurrogate(ch))
                {
                    valid = false;
                }

                if (!valid)
                {
                    if (sb == null)
                    {
                        sb = new StringBuilder(s.Length);
                        if (i > 0) sb.Append(s, 0, i);
                    }
                }
                else if (sb != null)
                {
                    sb.Append(ch);
                }
            }
            return sb != null ? sb.ToString() : s;
        }
    }
}
