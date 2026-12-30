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
        private static readonly Regex _colLettersRegex = new Regex(@"^([A-Za-z]+)\d+$", RegexOptions.Compiled);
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

                XmlDocument sheetDoc = new XmlDocument();
                using (Stream ss = sheetEntry.Open())
                {
                    sheetDoc.Load(ss);
                }

                XmlNodeList rowNodes = sheetDoc.SelectNodes("//*[local-name()='sheetData']/*[local-name()='row']");
                if (rowNodes == null || rowNodes.Count == 0)
                {
                    result.Warnings.Add("File Excel không có dòng dữ liệu nào.");
                    return result;
                }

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

                for (int rIdx = 0; rIdx < rowNodes.Count; rIdx++)
                {
                    XmlNode rowNode = rowNodes[rIdx];
                    Dictionary<string, string> cells = ReadRowCells(rowNode, sharedStrings);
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

        private static List<string> ReadSharedStrings(ZipArchive zip)
        {
            List<string> list = new List<string>();
            ZipArchiveEntry entry = zip.GetEntry("xl/sharedStrings.xml");
            if (entry == null) return list;

            XmlDocument doc = new XmlDocument();
            using (Stream s = entry.Open())
            {
                doc.Load(s);
            }

            XmlNodeList siNodes = doc.SelectNodes("//*[local-name()='si']");
            if (siNodes == null) return list;

            for (int i = 0; i < siNodes.Count; i++)
            {
                XmlNode si = siNodes[i];
                StringBuilder sb = new StringBuilder();
                XmlNodeList tNodes = si.SelectNodes(".//*[local-name()='t']");
                if (tNodes != null)
                {
                    for (int j = 0; j < tNodes.Count; j++)
                    {
                        sb.Append(tNodes[j].InnerText);
                    }
                }
                list.Add(sb.ToString());
            }
            return list;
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

        private static Dictionary<string, string> ReadRowCells(XmlNode rowNode, List<string> sharedStrings)
        {
            Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            XmlNodeList cNodes = rowNode.SelectNodes("*[local-name()='c']");
            if (cNodes == null) return map;

            for (int i = 0; i < cNodes.Count; i++)
            {
                XmlNode cNode = cNodes[i];
                if (cNode.Attributes == null) continue;
                XmlAttribute refAttr = cNode.Attributes["r"];
                if (refAttr == null || string.IsNullOrEmpty(refAttr.Value)) continue;

                Match m = _colLettersRegex.Match(refAttr.Value);
                if (!m.Success) continue;
                string col = m.Groups[1].Value.ToUpperInvariant();

                string t = cNode.Attributes["t"] != null ? cNode.Attributes["t"].Value : "";
                string val = "";
                if (t == "s")
                {
                    XmlNode vNode = cNode.SelectSingleNode("*[local-name()='v']");
                    int idx;
                    if (vNode != null && int.TryParse(vNode.InnerText, out idx) && idx >= 0 && idx < sharedStrings.Count)
                        val = sharedStrings[idx];
                }
                else if (t == "inlineStr")
                {
                    XmlNode isNode = cNode.SelectSingleNode("*[local-name()='is']");
                    if (isNode != null) val = isNode.InnerText;
                }
                else if (t == "str")
                {
                    XmlNode vNode = cNode.SelectSingleNode("*[local-name()='v']");
                    if (vNode != null) val = vNode.InnerText;
                }
                else
                {
                    XmlNode vNode = cNode.SelectSingleNode("*[local-name()='v']");
                    if (vNode != null) val = vNode.InnerText;
                }

                map[col] = val ?? "";
            }
            return map;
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
    }
}
