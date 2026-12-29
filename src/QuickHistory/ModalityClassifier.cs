using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Text;

namespace HisQuickHistory
{
    public enum ModalityGroup
    {
        Unknown = 0,
        SieuAmTim = 1,
        SieuAmKhac = 2,
        XQuang = 3,
        CT = 4,
        MRI = 5,
        NoiSoi = 6,
        DienTim = 7,
        Other = 8
    }

    public class CdhaRecord
    {
        public string RequestDateRaw { get; set; }
        public DateTime? RequestDate { get; set; }
        public string GroupName { get; set; }
        public ModalityGroup Modality { get; set; }
        public string SubOrganKey { get; set; }
        public string ServiceName { get; set; }
        public string Conclusion { get; set; }
        public string DoctorName { get; set; }
        public string Suggestion { get; set; }
        public string Status { get; set; }
        public string ApproveTimeRaw { get; set; }
        public DateTime? ApproveTime { get; set; }
        public int PageNumber { get; set; }
        public int RowIndex { get; set; }
        public bool IsCurrentCase { get; set; }

        public DateTime SortDate
        {
            get
            {
                if (ApproveTime.HasValue) return ApproveTime.Value;
                if (RequestDate.HasValue) return RequestDate.Value;
                return DateTime.MinValue;
            }
        }

        public string ShortDateText
        {
            get
            {
                if (ApproveTime.HasValue) return ApproveTime.Value.ToString("dd/MM/yyyy");
                if (RequestDate.HasValue) return RequestDate.Value.ToString("dd/MM/yyyy");
                if (!string.IsNullOrEmpty(ApproveTimeRaw) && ApproveTimeRaw.Length >= 10)
                    return ApproveTimeRaw.Substring(0, 10);
                return "";
            }
        }

        public string DateTimeDisplayText
        {
            get
            {
                if (ApproveTime.HasValue) return ApproveTime.Value.ToString("dd/MM/yyyy HH:mm");
                if (RequestDate.HasValue) return RequestDate.Value.ToString("dd/MM/yyyy");
                return (ApproveTimeRaw ?? "").Trim();
            }
        }

        public bool HasNoResult
        {
            get
            {
                return string.IsNullOrWhiteSpace(ApproveTimeRaw) &&
                       string.IsNullOrWhiteSpace(Conclusion) &&
                       string.IsNullOrWhiteSpace(DoctorName);
            }
        }
    }

    public class ActiveCaseContext
    {
        public IntPtr HisHwnd;
        public int Pid;
        public IntPtr TabNavHwnd;
        public string ActiveTabName;
        public IntPtr BtnBenhSuHwnd;
        public string PatientCode;
        public string PatientName;
        public string PatientBirthYear;
        public string PatientGender;
        public string PatientAddress;
        public string OrderCode;
        public string HeaderText;
        public string ServiceName;
        public string RequestDateText;
        public bool IsApproved;
        public string ApproveDateText;
        public string CurrentConclusion;
        public ModalityGroup Modality;
        public string SubOrganKey
        {
            get { return ModalityClassifier.ExtractSubOrganKey(ServiceName); }
        }
        public Win32Helper.RECT AnchorBarRect;
        public Win32Helper.RECT OverlayCardRect;
        public Win32Helper.RECT PnlMoTaRect;
        public Win32Helper.RECT GhiNhanRect;
        public Win32Helper.RECT RichEditorRect;

        public string CaseKey
        {
            get
            {
                return (PatientCode ?? "") + "|" + (OrderCode ?? "") + "|" + (ServiceName ?? "") + "|" + ((int)Modality).ToString();
            }
        }
    }

    public class HistoryBuckets
    {
        public List<CdhaRecord> PrimaryMatches { get; set; }
        public List<CdhaRecord> RelatedUltrasound { get; set; }
        public List<CdhaRecord> AllRecords { get; set; }

        public HistoryBuckets()
        {
            PrimaryMatches = new List<CdhaRecord>();
            RelatedUltrasound = new List<CdhaRecord>();
            AllRecords = new List<CdhaRecord>();
        }
    }

    public static class ModalityClassifier
    {
        private static readonly string[] DateFormats = new string[]
        {
            "dd/MM/yyyy HH:mm:ss",
            "d/M/yyyy HH:mm:ss",
            "dd/MM/yyyy HH:mm",
            "d/M/yyyy HH:mm",
            "dd/MM/yyyy",
            "d/M/yyyy",
            "M/d/yyyy h:mm:ss tt",
            "M/d/yyyy hh:mm:ss tt",
            "MM/dd/yyyy HH:mm:ss",
            "M/d/yyyy",
            "yyyy-MM-dd HH:mm:ss",
            "yyyy-MM-dd"
        };

        public static string NormalizeText(string input)
        {
            if (string.IsNullOrEmpty(input)) return "";
            string s = input.Replace('đ', 'd').Replace('Đ', 'D');
            string formD = s.Normalize(NormalizationForm.FormD);
            StringBuilder sb = new StringBuilder(formD.Length);
            bool lastSpace = false;
            for (int i = 0; i < formD.Length; i++)
            {
                char ch = formD[i];
                UnicodeCategory cat = CharUnicodeInfo.GetUnicodeCategory(ch);
                if (cat == UnicodeCategory.NonSpacingMark)
                    continue;
                if (char.IsWhiteSpace(ch) || ch == '\r' || ch == '\n' || ch == '\t')
                {
                    if (!lastSpace && sb.Length > 0)
                    {
                        sb.Append(' ');
                        lastSpace = true;
                    }
                }
                else
                {
                    sb.Append(char.ToLowerInvariant(ch));
                    lastSpace = false;
                }
            }
            return sb.ToString().Trim();
        }

        private static bool ContainsWord(string normalized, string word)
        {
            if (string.IsNullOrEmpty(normalized) || string.IsNullOrEmpty(word))
                return false;
            int start = 0;
            while (start <= normalized.Length - word.Length)
            {
                int idx = normalized.IndexOf(word, start, StringComparison.Ordinal);
                if (idx < 0) return false;
                bool leftOk = (idx == 0) || !char.IsLetterOrDigit(normalized[idx - 1]);
                int end = idx + word.Length;
                bool rightOk = (end >= normalized.Length) || !char.IsLetterOrDigit(normalized[end]);
                if (leftOk && rightOk) return true;
                start = idx + 1;
            }
            return false;
        }

        private static bool ContainsAny(string text, params string[] needles)
        {
            if (string.IsNullOrEmpty(text) || needles == null) return false;
            for (int i = 0; i < needles.Length; i++)
            {
                if (!string.IsNullOrEmpty(needles[i]) && text.IndexOf(needles[i], StringComparison.Ordinal) >= 0)
                    return true;
            }
            return false;
        }

        public static string NormalizePatientCode(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            StringBuilder sb = new StringBuilder(raw.Length);
            for (int i = 0; i < raw.Length; i++)
            {
                char ch = raw[i];
                if (!char.IsWhiteSpace(ch) && !char.IsControl(ch))
                    sb.Append(char.ToUpperInvariant(ch));
            }
            return sb.ToString();
        }

        public static bool PatientCodesMatch(string a, string b)
        {
            string na = NormalizePatientCode(a);
            string nb = NormalizePatientCode(b);
            return !string.IsNullOrEmpty(na) && string.Equals(na, nb, StringComparison.Ordinal);
        }

        public static string ExtractBirthYear(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            int n = raw.Length;
            for (int i = 0; i <= n - 4; i++)
            {
                bool leftOk = (i == 0) || !char.IsDigit(raw[i - 1]);
                bool rightOk = (i + 4 >= n) || !char.IsDigit(raw[i + 4]);
                if (!leftOk || !rightOk) continue;

                char c0 = raw[i];
                char c1 = raw[i + 1];
                char c2 = raw[i + 2];
                char c3 = raw[i + 3];
                if (((c0 == '1' && c1 == '9') || (c0 == '2' && c1 == '0')) &&
                    char.IsDigit(c2) && char.IsDigit(c3))
                {
                    return raw.Substring(i, 4);
                }
            }
            return "";
        }

        public static bool NamesMatchExact(string a, string b)
        {
            string na = NormalizeText(a);
            string nb = NormalizeText(b);
            if (string.IsNullOrEmpty(nb)) return !string.IsNullOrEmpty(na);
            if (string.IsNullOrEmpty(na)) return false;
            return string.Equals(na, nb, StringComparison.Ordinal);
        }

        public static bool AddressesMatch(string a, string b)
        {
            string na = NormalizeText(a).TrimEnd('.', '…', ' ');
            string nb = NormalizeText(b).TrimEnd('.', '…', ' ');
            if (string.IsNullOrEmpty(na) || string.IsNullOrEmpty(nb)) return true;
            if (string.Equals(na, nb, StringComparison.Ordinal)) return true;

            int minLen = Math.Min(na.Length, nb.Length);
            if (minLen >= 12)
            {
                if (na.StartsWith(nb.Substring(0, minLen), StringComparison.Ordinal) ||
                    nb.StartsWith(na.Substring(0, minLen), StringComparison.Ordinal))
                {
                    return true;
                }
            }
            return false;
        }

        public static bool DemographicsMatchStrict(string bsName, string bsBirthYear, string bsGender, string bsAddress, ActiveCaseContext ctx)
        {
            if (ctx == null) return false;
            if (!NamesMatchExact(bsName, ctx.PatientName)) return false;

            string byA = ExtractBirthYear(bsBirthYear);
            string byB = ExtractBirthYear(ctx.PatientBirthYear);
            if (!string.IsNullOrEmpty(byA) && !string.IsNullOrEmpty(byB) &&
                !string.Equals(byA, byB, StringComparison.Ordinal))
            {
                return false;
            }

            string gA = NormalizeText(bsGender);
            string gB = NormalizeText(ctx.PatientGender);
            if (!string.IsNullOrEmpty(gA) && !string.IsNullOrEmpty(gB) &&
                !string.Equals(gA, gB, StringComparison.Ordinal))
            {
                return false;
            }

            if (!AddressesMatch(bsAddress, ctx.PatientAddress))
                return false;

            return true;
        }

        private static ModalityGroup ClassifyCombined(string normText)
        {
            if (string.IsNullOrEmpty(normText)) return ModalityGroup.Unknown;

            // Echo / Cardiac ultrasound first (most specific; exclude "tim thai" so it routes to SA thai)
            if (normText.IndexOf("tim thai", StringComparison.Ordinal) < 0 &&
                (normText.IndexOf("sieu am tim", StringComparison.Ordinal) >= 0 ||
                 normText.IndexOf("mang tim", StringComparison.Ordinal) >= 0 ||
                 normText.IndexOf("mang ngoai tim", StringComparison.Ordinal) >= 0 ||
                 normText.IndexOf("doppler mau tim", StringComparison.Ordinal) >= 0 ||
                 normText.IndexOf("doppler tim", StringComparison.Ordinal) >= 0 ||
                 normText.IndexOf("tim 2d", StringComparison.Ordinal) >= 0 ||
                 normText.IndexOf("tim doppler", StringComparison.Ordinal) >= 0 ||
                 ContainsWord(normText, "sa tim") ||
                 normText.IndexOf("sieu am doppler mau tim", StringComparison.Ordinal) >= 0))
            {
                return ModalityGroup.SieuAmTim;
            }

            if (normText.IndexOf("sieu am", StringComparison.Ordinal) >= 0 ||
                ContainsWord(normText, "sa"))
            {
                return ModalityGroup.SieuAmKhac;
            }

            if (normText.IndexOf("cong huong tu", StringComparison.Ordinal) >= 0 ||
                ContainsWord(normText, "mri") ||
                ContainsWord(normText, "cht"))
            {
                return ModalityGroup.MRI;
            }

            if (normText.IndexOf("cat lop vi tinh", StringComparison.Ordinal) >= 0 ||
                normText.IndexOf("clvt", StringComparison.Ordinal) >= 0 ||
                normText.IndexOf("ct scanner", StringComparison.Ordinal) >= 0 ||
                normText.IndexOf("ct-scanner", StringComparison.Ordinal) >= 0 ||
                normText.IndexOf("msct", StringComparison.Ordinal) >= 0 ||
                ContainsWord(normText, "ct"))
            {
                return ModalityGroup.CT;
            }

            if (normText.IndexOf("x-quang", StringComparison.Ordinal) >= 0 ||
                normText.IndexOf("x quang", StringComparison.Ordinal) >= 0 ||
                normText.IndexOf("xquang", StringComparison.Ordinal) >= 0 ||
                normText.IndexOf("(kts)", StringComparison.Ordinal) >= 0 ||
                normText.IndexOf("chup x", StringComparison.Ordinal) >= 0 ||
                normText.IndexOf("x-q", StringComparison.Ordinal) >= 0)
            {
                return ModalityGroup.XQuang;
            }

            if (normText.IndexOf("noi soi", StringComparison.Ordinal) >= 0)
                return ModalityGroup.NoiSoi;

            if (normText.IndexOf("dien tim", StringComparison.Ordinal) >= 0 ||
                normText.IndexOf("dien tam do", StringComparison.Ordinal) >= 0 ||
                ContainsWord(normText, "ecg"))
            {
                return ModalityGroup.DienTim;
            }

            return ModalityGroup.Other;
        }

        public static ModalityGroup ClassifyScreen(string headerText, string serviceText)
        {
            string normService = NormalizeText(serviceText);
            if (!string.IsNullOrEmpty(normService))
            {
                ModalityGroup svcGroup = ClassifyCombined(normService);
                if (svcGroup != ModalityGroup.Unknown && svcGroup != ModalityGroup.Other)
                    return svcGroup;
            }

            string normHeader = NormalizeText(headerText);
            if (!string.IsNullOrEmpty(normHeader))
            {
                ModalityGroup hdrGroup = ClassifyCombined(normHeader);
                if (hdrGroup != ModalityGroup.Unknown && hdrGroup != ModalityGroup.Other)
                    return hdrGroup;
            }

            return ModalityGroup.Unknown;
        }

        public static ModalityGroup ClassifyHistoryRow(string tenNhomDichVu, string tenDichVu)
        {
            string normSvc = NormalizeText(tenDichVu);
            string normGrp = NormalizeText(tenNhomDichVu);

            ModalityGroup svcGroup = ClassifyCombined(normSvc);
            if (svcGroup == ModalityGroup.SieuAmTim)
                return ModalityGroup.SieuAmTim;

            ModalityGroup grpGroup = ClassifyCombined(normGrp);
            if (grpGroup == ModalityGroup.SieuAmTim)
                return ModalityGroup.SieuAmTim;

            if (svcGroup != ModalityGroup.Unknown && svcGroup != ModalityGroup.Other)
                return svcGroup;

            if (grpGroup != ModalityGroup.Unknown && grpGroup != ModalityGroup.Other)
                return grpGroup;

            return ModalityGroup.Other;
        }

        public static string ExtractSubOrganKey(string serviceName)
        {
            string n = NormalizeText(serviceName);
            if (string.IsNullOrEmpty(n)) return "";

            // 1. Đàn hồi mô / Xơ gan (before obung because "đàn hồi mô gan" contains "gan")
            if (ContainsAny(n, "dan hoi", "xo gan", "elastography", "fibroscan", "arfi", "dinh luong"))
                return "xogan";

            // 2. Siêu âm tim (exclude "tìm dịch", "tìm sỏi", "tim thai")
            if (n.IndexOf("tim thai", StringComparison.Ordinal) < 0 &&
                n.IndexOf("tim dich", StringComparison.Ordinal) < 0 &&
                n.IndexOf("tim soi", StringComparison.Ordinal) < 0 &&
                (ContainsAny(n, "sieu am tim", "mang tim", "mang ngoai tim", "doppler tim", "doppler mau tim", "tim 2d", "tim doppler") ||
                 ContainsWord(n, "sa tim") ||
                 ContainsWord(n, "tim")))
            {
                return "tim";
            }

            // 3. Siêu âm thai (thai, nhau thai, nước ối, doppler thai nhi, 3D/4D, độ mờ da gáy)
            if (ContainsWord(n, "thai") ||
                ContainsAny(n, "do mo da gay", "hinh thai", "banh nhau", "nhau thai", "nuoc oi", "san khoa", "4d", "3d") ||
                ContainsWord(n, "san") ||
                ContainsWord(n, "oi"))
            {
                return "thai";
            }

            // 4. Siêu âm đầu dò / Tử cung buồng trứng qua đường âm đạo
            if (ContainsAny(n, "tu cung", "buong trung", "phan phu", "am dao", "dau do", "phu khoa"))
                return "daudo";

            // 5. FAV - Cầu nối động mạch tĩnh mạch (before vascular checks because it contains "dong mach" & "tinh mach")
            if (ContainsAny(n, "cau noi", "thong dong tinh mach") ||
                ContainsWord(n, "fav") ||
                ContainsWord(n, "avf"))
            {
                return "fav";
            }

            // 6. Mạch máu chi dưới
            if (ContainsAny(n, "chi duoi"))
                return "machchiduoi";

            // 7. Mạch máu chi trên
            if (ContainsAny(n, "chi tren"))
                return "machchitren";

            // 8. Mạch cảnh
            if (ContainsAny(n, "mach canh", "he canh", "canh dot song", "canh - dot song", "canh trong", "canh ngoai", "canh chung", "dot song"))
                return "machcanh";

            // 9. Explicit vascular Doppler fallback (other vessels)
            if (ContainsAny(n, "mach mau", "dong mach", "tinh mach", "mach than", "mach cua", "suy van", "huyet khoi"))
                return "machmau";

            // 10. Tuyến vú (before generic doppler so "Doppler tuyến vú" stays vu)
            if (ContainsAny(n, "tuyen vu", "hach nach") || ContainsWord(n, "vu"))
                return "vu";

            // 11. Tuyến giáp / Cổ (before generic doppler so "Doppler tuyến giáp" stays giap)
            if (ContainsAny(n, "tuyen giap", "hach co", "mang tai", "nuoc bot", "vung co", "tuyen duoi ham") || ContainsWord(n, "giap"))
                return "giap";

            // 12. Bìu / Tinh hoàn / Bẹn (DO NOT match bare word "ben" — collides with "hai bên"!)
            if (ContainsAny(n, "tinh hoan", "mao tinh", "ong ben", "thoat vi ben", "vung ben", "ben biu", "ben - biu") ||
                ContainsWord(n, "biu"))
            {
                return "biu";
            }

            // 13. Explicit phần mềm (before obung so "phần mềm thành bụng" stays phanmem)
            if (ContainsAny(n, "phan mem", "mo mem", "duoi da", "u phan mem"))
                return "phanmem";

            // 14. Ổ bụng / Gan mật / Tiết niệu
            if (ContainsAny(n, "o bung", "gan mat", "gan - mat", "duong mat", "tui mat", "tiet nieu", "he nieu", "bang quang", "tien liet", "ruot thua", "tong quat") ||
                ContainsWord(n, "bung") ||
                ContainsWord(n, "tuy") ||
                ContainsWord(n, "lach") ||
                ContainsWord(n, "than"))
            {
                return "obung";
            }

            // 15. Màng phổi / Lồng ngực
            if (ContainsAny(n, "mang phoi", "long nguc") || ContainsWord(n, "phoi") || ContainsWord(n, "nguc"))
                return "phoi";

            // 16. Cơ xương khớp / Gân / Hạch -> unified under SA phần mềm
            if (ContainsAny(n, "khop", "co xuong", "khuyu", "co tay", "co chan", "gan co", "gan got", "chop xoay", "ong co tay") ||
                ContainsWord(n, "vai") ||
                ContainsWord(n, "goi") ||
                ContainsWord(n, "hang") ||
                ContainsWord(n, "hach"))
            {
                return "phanmem";
            }

            // 17. Generic Doppler fallback
            if (n.IndexOf("doppler", StringComparison.Ordinal) >= 0)
                return "machmau";

            // 18. Standalone liver "gan"
            if (ContainsWord(n, "gan"))
                return "obung";

            // 19. Non-ultrasound regional keys (preserved for XQ/CT/MRI tie-breaking)
            if (ContainsWord(n, "nao") || ContainsWord(n, "so")) return "nao";
            if (n.IndexOf("cot song", StringComparison.Ordinal) >= 0) return "cotsong";

            return "";
        }

        public static bool IsUltrasoundModality(ModalityGroup g)
        {
            return g == ModalityGroup.SieuAmTim || g == ModalityGroup.SieuAmKhac;
        }

        public static string GetSubOrganShortLabel(ModalityGroup mod, string subOrganKey)
        {
            if (mod == ModalityGroup.SieuAmTim)
                return "SA tim";

            if (mod == ModalityGroup.SieuAmKhac)
            {
                switch (subOrganKey)
                {
                    case "obung": return "SA bụng";
                    case "daudo": return "SA đầu dò";
                    case "thai": return "SA thai";
                    case "fav": return "FAV";
                    case "machchiduoi": return "SA MM chi dưới";
                    case "machchitren": return "SA MM chi trên";
                    case "machcanh": return "SA mạch cảnh";
                    case "machmau": return "SA MM";
                    case "xogan": return "SA xơ gan";
                    case "phanmem": return "SA phần mềm";
                    case "giap": return "SA tuyến giáp";
                    case "vu": return "SA tuyến vú";
                    case "biu": return "SA bìu";
                    case "phoi": return "SA phổi";
                    case "tim": return "SA tim";
                    default: return "SA";
                }
            }

            return GetShortBadge(mod);
        }

        public static string GetRecordBadge(CdhaRecord rec)
        {
            if (rec == null) return "CLS";
            string sub = !string.IsNullOrEmpty(rec.SubOrganKey) ? rec.SubOrganKey : ExtractSubOrganKey(rec.ServiceName);
            return GetSubOrganShortLabel(rec.Modality, sub);
        }

        public static string GetContextBadge(ActiveCaseContext ctx)
        {
            if (ctx == null) return "CLS";
            return GetSubOrganShortLabel(ctx.Modality, ctx.SubOrganKey);
        }

        public static bool IsPrimaryMatch(CdhaRecord rec, ActiveCaseContext ctx)
        {
            if (rec == null || ctx == null || ctx.Modality == ModalityGroup.Unknown)
                return false;

            if (ctx.Modality == ModalityGroup.SieuAmTim)
                return rec.Modality == ModalityGroup.SieuAmTim;

            if (ctx.Modality == ModalityGroup.SieuAmKhac)
            {
                if (rec.Modality != ModalityGroup.SieuAmKhac)
                    return false;

                string activeSub = ExtractSubOrganKey(ctx.ServiceName);
                if (string.IsNullOrEmpty(activeSub))
                    return true;

                string recSub = !string.IsNullOrEmpty(rec.SubOrganKey) ? rec.SubOrganKey : ExtractSubOrganKey(rec.ServiceName);
                return string.Equals(recSub, activeSub, StringComparison.Ordinal);
            }

            return rec.Modality == ctx.Modality;
        }

        public static bool IsRelatedUltrasound(CdhaRecord rec, ActiveCaseContext ctx)
        {
            return rec != null && ctx != null &&
                   IsUltrasoundModality(ctx.Modality) &&
                   IsUltrasoundModality(rec.Modality) &&
                   !IsPrimaryMatch(rec, ctx);
        }

        public static bool IsIncludedInAll(ModalityGroup g)
        {
            switch (g)
            {
                case ModalityGroup.SieuAmTim:
                case ModalityGroup.SieuAmKhac:
                case ModalityGroup.XQuang:
                case ModalityGroup.CT:
                case ModalityGroup.MRI:
                case ModalityGroup.NoiSoi:
                    return true;
                default:
                    return false;
            }
        }

        public static bool IsModalityEnabled(ModalityGroup g, HistoryConfig cfg)
        {
            if (cfg == null) return false;
            switch (g)
            {
                case ModalityGroup.SieuAmTim:
                case ModalityGroup.SieuAmKhac:
                    return cfg.EnableSieuAm;
                case ModalityGroup.XQuang:
                    return cfg.EnableXQuang;
                case ModalityGroup.CT:
                    return cfg.EnableCT;
                case ModalityGroup.MRI:
                    return cfg.EnableMRI;
                default:
                    return false;
            }
        }

        public static string GetShortBadge(ModalityGroup g)
        {
            switch (g)
            {
                case ModalityGroup.SieuAmTim: return "SA tim";
                case ModalityGroup.SieuAmKhac: return "SA";
                case ModalityGroup.XQuang: return "XQ";
                case ModalityGroup.CT: return "CT";
                case ModalityGroup.MRI: return "MRI";
                case ModalityGroup.NoiSoi: return "Nội soi";
                case ModalityGroup.DienTim: return "ĐTM";
                default: return "CLS";
            }
        }

        public static Color GetBadgeColor(ModalityGroup g)
        {
            switch (g)
            {
                case ModalityGroup.SieuAmTim: return Color.FromArgb(190, 24, 93);
                case ModalityGroup.SieuAmKhac: return Color.FromArgb(3, 105, 161);
                case ModalityGroup.XQuang: return Color.FromArgb(71, 85, 105);
                case ModalityGroup.CT: return Color.FromArgb(124, 58, 237);
                case ModalityGroup.MRI: return Color.FromArgb(13, 148, 136);
                case ModalityGroup.NoiSoi: return Color.FromArgb(217, 119, 6);
                case ModalityGroup.DienTim: return Color.FromArgb(220, 38, 38);
                default: return Color.FromArgb(100, 116, 139);
            }
        }

        public static DateTime? TryParseHisDate(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return null;
            string s = raw.Trim();
            DateTime dt;
            if (DateTime.TryParseExact(s, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out dt))
                return dt;
            if (DateTime.TryParse(s, new CultureInfo("vi-VN"), DateTimeStyles.None, out dt))
                return dt;
            if (DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out dt))
                return dt;
            return null;
        }

        public static bool IsCurrentExam(CdhaRecord rec, ActiveCaseContext ctx)
        {
            if (rec == null || ctx == null) return false;

            string normCtxSvc = NormalizeText(ctx.ServiceName);
            string normRecSvc = NormalizeText(rec.ServiceName);
            bool svcMatches = !string.IsNullOrEmpty(normCtxSvc) && !string.IsNullOrEmpty(normRecSvc) &&
                              string.Equals(normCtxSvc, normRecSvc, StringComparison.Ordinal);

            // Case A: Approved active case (match approve timestamp within 5s + service or conclusion)
            if (ctx.IsApproved && !string.IsNullOrEmpty(ctx.ApproveDateText) && !string.IsNullOrWhiteSpace(rec.ApproveTimeRaw))
            {
                DateTime? ctxApprove = TryParseHisDate(ctx.ApproveDateText);
                DateTime? recApprove = rec.ApproveTime ?? TryParseHisDate(rec.ApproveTimeRaw);
                if (ctxApprove.HasValue && recApprove.HasValue)
                {
                    double diffSeconds = Math.Abs((ctxApprove.Value - recApprove.Value).TotalSeconds);
                    if (diffSeconds <= 5.0)
                    {
                        if (svcMatches)
                            return true;

                        string normCtxConcl = NormalizeText(ctx.CurrentConclusion);
                        string normRecConcl = NormalizeText(rec.Conclusion);
                        if (!string.IsNullOrEmpty(normCtxConcl) && !string.IsNullOrEmpty(normRecConcl) &&
                            string.Equals(normCtxConcl, normRecConcl, StringComparison.Ordinal))
                        {
                            return true;
                        }
                    }
                }
            }

            // Case B: Unapproved / in-progress active case (empty ApproveTimeRaw + exact same service name)
            if (!ctx.IsApproved && string.IsNullOrWhiteSpace(rec.ApproveTimeRaw) && svcMatches)
            {
                DateTime? ctxReq = TryParseHisDate(ctx.RequestDateText);
                DateTime? recReq = rec.RequestDate ?? TryParseHisDate(rec.RequestDateRaw);
                if (ctxReq.HasValue && recReq.HasValue)
                {
                    return ctxReq.Value.Date == recReq.Value.Date;
                }
                return true;
            }

            return false;
        }

        public static HistoryBuckets BuildDisplayBuckets(List<CdhaRecord> allRecords, ActiveCaseContext ctx, bool excludeCurrent)
        {
            HistoryBuckets buckets = new HistoryBuckets();
            if (allRecords == null || allRecords.Count == 0)
                return buckets;

            string activeSubOrgan = (ctx != null) ? ExtractSubOrganKey(ctx.ServiceName) : "";

            for (int i = 0; i < allRecords.Count; i++)
            {
                CdhaRecord r = allRecords[i];
                if (string.IsNullOrEmpty(r.SubOrganKey))
                    r.SubOrganKey = ExtractSubOrganKey(r.ServiceName);

                r.IsCurrentCase = IsCurrentExam(r, ctx);
                if (!IsIncludedInAll(r.Modality))
                    continue;
                if (excludeCurrent && (r.IsCurrentCase || r.HasNoResult))
                    continue;

                buckets.AllRecords.Add(r);

                if (IsPrimaryMatch(r, ctx))
                {
                    buckets.PrimaryMatches.Add(r);
                }
                else if (IsRelatedUltrasound(r, ctx))
                {
                    buckets.RelatedUltrasound.Add(r);
                }
            }

            Comparison<CdhaRecord> sorter = delegate(CdhaRecord a, CdhaRecord b)
            {
                int cmp = b.SortDate.Date.CompareTo(a.SortDate.Date);
                if (cmp != 0) return cmp;

                if (!string.IsNullOrEmpty(activeSubOrgan))
                {
                    bool aMatch = string.Equals(a.SubOrganKey, activeSubOrgan, StringComparison.Ordinal);
                    bool bMatch = string.Equals(b.SubOrganKey, activeSubOrgan, StringComparison.Ordinal);
                    if (aMatch != bMatch) return aMatch ? -1 : 1;
                }

                cmp = b.SortDate.CompareTo(a.SortDate);
                if (cmp != 0) return cmp;
                return a.RowIndex.CompareTo(b.RowIndex);
            };

            buckets.PrimaryMatches.Sort(sorter);
            buckets.RelatedUltrasound.Sort(sorter);
            buckets.AllRecords.Sort(delegate(CdhaRecord a, CdhaRecord b)
            {
                int cmp = b.SortDate.CompareTo(a.SortDate);
                if (cmp != 0) return cmp;
                return a.RowIndex.CompareTo(b.RowIndex);
            });

            return buckets;
        }
    }
}
