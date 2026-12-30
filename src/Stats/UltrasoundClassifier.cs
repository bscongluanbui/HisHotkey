using System;
using System.Globalization;
using System.Text;

namespace HisStats
{
    public static class UltrasoundClassifier
    {
        public static string NormalizeText(string input)
        {
            if (string.IsNullOrEmpty(input)) return "";
            string lower = input.Trim().ToLowerInvariant();
            string decomposed = lower.Normalize(NormalizationForm.FormD);
            StringBuilder sb = new StringBuilder(decomposed.Length);
            for (int i = 0; i < decomposed.Length; i++)
            {
                char ch = decomposed[i];
                if (ch == '\u0111') // đ
                {
                    sb.Append('d');
                    continue;
                }
                UnicodeCategory uc = CharUnicodeInfo.GetUnicodeCategory(ch);
                if (uc != UnicodeCategory.NonSpacingMark)
                {
                    sb.Append(ch);
                }
            }
            return sb.ToString().Normalize(NormalizationForm.FormC);
        }

        private static bool ContainsAny(string haystackNorm, params string[] needlesNorm)
        {
            if (string.IsNullOrEmpty(haystackNorm) || needlesNorm == null) return false;
            for (int i = 0; i < needlesNorm.Length; i++)
            {
                if (haystackNorm.IndexOf(needlesNorm[i], StringComparison.Ordinal) >= 0)
                    return true;
            }
            return false;
        }

        public static bool IsUltrasound(string nhomDichVu, string tenDichVu)
        {
            string grp = NormalizeText(nhomDichVu);
            string svc = NormalizeText(tenDichVu);
            return grp.IndexOf("sieu am", StringComparison.Ordinal) >= 0 ||
                   svc.IndexOf("sieu am", StringComparison.Ordinal) >= 0 ||
                   ContainsAny(grp, "echography", "ultrasound") ||
                   ContainsAny(svc, "echography", "ultrasound");
        }

        public static string ClassifyServiceGroupBucket(string nhomDichVu, string tenDichVu)
        {
            if (IsUltrasound(nhomDichVu, tenDichVu))
                return "Siêu âm";

            string grp = NormalizeText(nhomDichVu);
            string svc = NormalizeText(tenDichVu);

            if (HasWord(grp, "ct") || ContainsAny(grp, "cat lop", "scanner", "clvt") || ContainsAny(svc, "ct scanner", "cat lop vi tinh", "clvt", "chup ct"))
                return "CT";
            if (HasWord(grp, "mri") || ContainsAny(grp, "cong huong tu") || HasWord(svc, "mri") || ContainsAny(svc, "cong huong tu"))
                return "MRI";
            if (ContainsAny(grp, "x-quang", "x - quang", "xquang", "x quang") || ContainsAny(svc, "x-quang", "xquang", "x quang", "(kts)", "phoi thang", "blondeau"))
                return "X-Quang";

            return "Khác";
        }

        public static bool IsImagingBucket(string groupBucket)
        {
            return groupBucket == "Siêu âm" ||
                   groupBucket == "X-Quang" ||
                   groupBucket == "CT" ||
                   groupBucket == "MRI";
        }

        public static string ClassifyUltrasoundType(string nhomDichVu, string tenDichVu)
        {
            if (!IsUltrasound(nhomDichVu, tenDichVu))
                return "";

            string grp = NormalizeText(nhomDichVu);
            string svc = NormalizeText(tenDichVu);
            string combined = (grp + " " + svc).Trim();

            // 1. Siêu âm Xơ gan / Đàn hồi mô
            if (ContainsAny(svc, "xo gan", "dan hoi", "elastography", "fibroscan", "arfi", "dinh luong") ||
                ContainsAny(combined, "dan hoi mo", "xo gan"))
                return "Siêu âm Xơ gan";

            // 2. Siêu âm 3D/4D
            if (ContainsAny(svc, "3d", "4d", "hinh thai"))
                return "Siêu âm 3D/4D";

            // 3. Siêu âm Tim
            if (ContainsAny(svc, "sieu am tim", "mang tim", "doppler tim", "doppler mau tim") ||
                HasWord(svc, "tim") || HasWord(grp, "tim"))
                return "Siêu âm Tim";

            // 4. Siêu âm Doppler thai
            if (ContainsAny(svc, "doppler thai", "doppler mau thai", "dong mach ron") ||
                (ContainsAny(svc, "doppler") && ContainsAny(svc, "thai", "san", "nhau", "tu cung")))
                return "Siêu âm Doppler thai";

            // 5. Siêu âm Mạch máu (bao gồm động mạch thận, Doppler tinh hoàn...)
            if (ContainsAny(svc, "doppler", "mach mau", "dong mach", "tinh mach", "canh",
                "dot song", "dong mach than", "tinh mach than", "mach mau than",
                "mach than", "mach cua", "chi duoi", "chi tren", "tinh mach cua"))
                return "Siêu âm Mạch máu";

            // 6. Siêu âm đầu dò (âm đạo, trực tràng, đo chiều dài kênh cổ tử cung qua đầu dò...)
            if (ContainsAny(svc, "dau do", "duong am dao", "qua am dao", "nga am dao", "duong truc trang", "qua truc trang"))
                return "Siêu âm đầu dò";

            // 7. Siêu âm thường (mặc định cho ổ bụng, tuyến giáp, tuyến vú, phần mềm, khớp, sản phụ khoa thường...)
            return "Siêu âm thường";
        }

        public static string ClassifyXQuangType(string nhomDichVu, string tenDichVu)
        {
            if (ClassifyServiceGroupBucket(nhomDichVu, tenDichVu) != "X-Quang")
                return "";

            string grp = NormalizeText(nhomDichVu);
            string svc = NormalizeText(tenDichVu);
            if (grp.IndexOf("kts", StringComparison.Ordinal) >= 0 ||
                svc.IndexOf("(kts)", StringComparison.Ordinal) >= 0 ||
                HasWord(svc, "kts"))
                return "X-Quang (KTS)";

            return "X-Quang khác";
        }

        public static string GetDoctorDetailSubCategory(string groupBucket, string loaiSieuAm, string loaiXQuang)
        {
            if (groupBucket == "Siêu âm")
                return !string.IsNullOrEmpty(loaiSieuAm) ? loaiSieuAm : "Siêu âm thường";
            if (groupBucket == "X-Quang")
                return !string.IsNullOrEmpty(loaiXQuang) ? loaiXQuang : "X-Quang khác";
            if (groupBucket == "CT")
                return "CT";
            if (groupBucket == "MRI")
                return "MRI";
            return groupBucket ?? "";
        }

        public static int GetModalitySortOrder(string groupBucket)
        {
            if (groupBucket == "Siêu âm") return 1;
            if (groupBucket == "X-Quang") return 2;
            if (groupBucket == "CT") return 3;
            if (groupBucket == "MRI") return 4;
            return 5;
        }

        private static bool HasWord(string text, string word)
        {
            if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(word)) return false;
            int start = 0;
            while (start < text.Length)
            {
                int idx = text.IndexOf(word, start, StringComparison.Ordinal);
                if (idx < 0) return false;
                bool leftOk = (idx == 0) || !char.IsLetterOrDigit(text[idx - 1]);
                int end = idx + word.Length;
                bool rightOk = (end >= text.Length) || !char.IsLetterOrDigit(text[end]);
                if (leftOk && rightOk) return true;
                start = idx + 1;
            }
            return false;
        }
    }
}
