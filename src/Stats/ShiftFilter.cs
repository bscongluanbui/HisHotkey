using System;
using System.Collections.Generic;

namespace HisStats
{
    public static class ShiftFilter
    {
        public const string All = "Tất cả khung giờ";
        public const string Office = "Hành chính (07:00-11:30, 13:00-16:30)";
        public const string Morning = "Ca sáng (07:00-11:30)";
        public const string Afternoon = "Ca chiều (13:00-16:30)";
        public const string AfterHours = "Ngoài giờ (06:00-07:00, 11:30-13:00)";
        public const string NightDuty = "Trực đêm (16:30-07:00)";
        public const string NonOffice = "Ngoài giờ + Trực đêm";

        public const string UsBucketAll = "ALL";
        public const string UsBucketDuty0To6 = "0_6";
        public const string UsBucketAfter6To7 = "6_7";
        public const string UsBucketOfficeAfter7 = "7_PLUS";
        public const string UsBucketUnknown = "UNKNOWN";

        public static string ClassifyUltrasoundDayTimeBucket(DateTime? approvedTime)
        {
            if (!approvedTime.HasValue)
                return UsBucketUnknown;
            int h = approvedTime.Value.Hour;
            if (h >= 0 && h < 6)
                return UsBucketDuty0To6;
            if (h == 6)
                return UsBucketAfter6To7;
            return UsBucketOfficeAfter7;
        }

        public static string GetUltrasoundDayTimeBucketLabel(string bucket)
        {
            if (bucket == UsBucketDuty0To6) return "Giờ trực (0h-6h)";
            if (bucket == UsBucketAfter6To7) return "Ngoài giờ (6h-7h)";
            if (bucket == UsBucketOfficeAfter7) return "Hành chính (sau 7h)";
            if (bucket == UsBucketUnknown) return "Không rõ giờ";
            return "Tất cả khung giờ";
        }

        public static string[] GetAllOptions()
        {
            return new string[] {
                All,
                Office,
                Morning,
                Afternoon,
                AfterHours,
                NightDuty,
                NonOffice
            };
        }

        public static bool Matches(DateTime? approvedTime, string shiftOption)
        {
            if (string.IsNullOrEmpty(shiftOption) || shiftOption == All)
                return true;

            if (!approvedTime.HasValue)
                return false;

            int mins = approvedTime.Value.Hour * 60 + approvedTime.Value.Minute;

            if (shiftOption == Morning)
                return mins >= 420 && mins < 690;

            if (shiftOption == Afternoon)
                return mins >= 780 && mins < 990;

            if (shiftOption == Office)
                return (mins >= 420 && mins < 690) || (mins >= 780 && mins < 990);

            if (shiftOption == AfterHours)
                return (mins >= 360 && mins < 420) || (mins >= 690 && mins < 780);

            if (shiftOption == NightDuty)
                return mins >= 990 || mins < 420;

            if (shiftOption == NonOffice)
                return mins >= 990 || mins < 420 || (mins >= 690 && mins < 780);

            return true;
        }

        public static int CountUniquePatients(IEnumerable<CaseRecord> records)
        {
            if (records == null) return 0;
            HashSet<string> set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (CaseRecord r in records)
            {
                if (r == null) continue;
                if (!string.IsNullOrWhiteSpace(r.MaYTe))
                {
                    set.Add("ID:" + r.MaYTe.Trim());
                }
                else
                {
                    string name = (r.TenBenhNhan ?? "").Trim();
                    set.Add("ROW:" + name + "|" + r.Stt);
                }
            }
            return set.Count;
        }

        public static string GetVietnameseDayOfWeek(DateTime date)
        {
            switch (date.DayOfWeek)
            {
                case DayOfWeek.Sunday: return "CN";
                case DayOfWeek.Monday: return "T2";
                case DayOfWeek.Tuesday: return "T3";
                case DayOfWeek.Wednesday: return "T4";
                case DayOfWeek.Thursday: return "T5";
                case DayOfWeek.Friday: return "T6";
                case DayOfWeek.Saturday: return "T7";
                default: return "";
            }
        }
    }
}
