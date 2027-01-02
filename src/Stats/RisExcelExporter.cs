using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace HisStats
{
    public static class RisExcelExporter
    {
        private class ExportCell
        {
            public object Value;
            public bool IsNumber;
            public int StyleIndex;
        }

        private class SheetDataModel
        {
            public string Name;
            public string Title;
            public string Subtitle;
            public string[] Headers;
            public List<ExportCell[]> Rows;
            public ExportCell[] TotalRow;

            public SheetDataModel()
            {
                Rows = new List<ExportCell[]>();
            }
        }

        private static ExportCell TextCell(string value, int styleIndex)
        {
            return new ExportCell { Value = value ?? "", IsNumber = false, StyleIndex = styleIndex };
        }

        private static ExportCell NumCell(int value, int styleIndex)
        {
            return new ExportCell { Value = value, IsNumber = true, StyleIndex = styleIndex };
        }

        private static int GetEffectiveCount(CaseRecord r, string ptFilter)
        {
            if (ptFilter == "Ngoại trú") return r.LuotNgoaiTru;
            if (ptFilter == "Nội trú") return r.LuotNoiTru;
            return r.TongLuot;
        }

        public static void ExportWorkbook(
            string outputPath,
            List<CaseRecord> records,
            string patientTypeFilter,
            string dateRangeSubtitle,
            string filterSummary)
        {
            if (string.IsNullOrEmpty(outputPath))
                throw new ArgumentException("Đường dẫn xuất file Excel không hợp lệ.");

            List<CaseRecord> safeRecords = records ?? new List<CaseRecord>();
            string ptFilter = string.IsNullOrEmpty(patientTypeFilter) ? "Tất cả" : patientTypeFilter;

            List<string> subParts = new List<string>();
            if (!string.IsNullOrEmpty(dateRangeSubtitle)) subParts.Add(dateRangeSubtitle);
            if (!string.IsNullOrEmpty(filterSummary)) subParts.Add("Bộ lọc: " + filterSummary);
            subParts.Add("Xuất lúc: " + DateTime.Now.ToString("dd/MM/yyyy HH:mm:ss"));
            string subtitleLine = string.Join("  |  ", subParts.ToArray());

            List<SheetDataModel> sheets = new List<SheetDataModel>();
            sheets.Add(BuildDoctorSummarySheet(safeRecords, ptFilter, subtitleLine));
            sheets.Add(BuildUltrasoundByDoctorSheet(safeRecords, ptFilter, subtitleLine));
            sheets.Add(BuildMatrixSheet(safeRecords, ptFilter, subtitleLine));
            sheets.Add(BuildUltrasoundSheet(safeRecords, ptFilter, subtitleLine));
            sheets.Add(BuildXQuangSheet(safeRecords, ptFilter, subtitleLine));
            sheets.Add(BuildDailySheet(safeRecords, ptFilter, subtitleLine));
            sheets.Add(BuildServiceDetailSheet(safeRecords, ptFilter, subtitleLine));

            string dir = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                Directory.CreateDirectory(dir);

            if (File.Exists(outputPath))
                File.Delete(outputPath);

            using (FileStream fs = new FileStream(outputPath, FileMode.Create, FileAccess.Write))
            using (ZipArchive zip = new ZipArchive(fs, ZipArchiveMode.Create, false))
            {
                WriteZipEntry(zip, "[Content_Types].xml", BuildContentTypesXml(sheets.Count));
                WriteZipEntry(zip, "_rels/.rels", BuildRootRelsXml());
                WriteZipEntry(zip, "xl/workbook.xml", BuildWorkbookXml(sheets));
                WriteZipEntry(zip, "xl/_rels/workbook.xml.rels", BuildWorkbookRelsXml(sheets.Count));
                WriteZipEntry(zip, "xl/styles.xml", BuildStylesXml());

                for (int i = 0; i < sheets.Count; i++)
                {
                    WriteZipEntry(zip, "xl/worksheets/sheet" + (i + 1) + ".xml", BuildWorksheetXml(sheets[i]));
                }
            }
        }

        private static SheetDataModel BuildDoctorSummarySheet(List<CaseRecord> records, string ptFilter, string subtitle)
        {
            SheetDataModel s = new SheetDataModel();
            s.Name = "TongHop_BacSi";
            s.Title = "THỐNG KÊ CA DUYỆT CĐHA — THEO BÁC SĨ";
            s.Subtitle = subtitle;
            s.Headers = new string[] {
                "STT", "Bác sĩ duyệt", "Tổng ca", "Số BN",
                "Siêu âm", "X-Quang", "CT", "MRI", "Ngoại trú", "Nội trú"
            };

            var rows = records
                .GroupBy(r => r.NguoiDuyet, StringComparer.OrdinalIgnoreCase)
                .Select(g => new
                {
                    Doctor = g.Key,
                    Total = g.Sum(x => GetEffectiveCount(x, ptFilter)),
                    Patients = ShiftFilter.CountUniquePatients(g),
                    Out = g.Sum(x => ptFilter == "Nội trú" ? 0 : x.LuotNgoaiTru),
                    In = g.Sum(x => ptFilter == "Ngoại trú" ? 0 : x.LuotNoiTru),
                    Us = g.Where(x => x.GroupBucket == "Siêu âm").Sum(x => GetEffectiveCount(x, ptFilter)),
                    Xq = g.Where(x => x.GroupBucket == "X-Quang").Sum(x => GetEffectiveCount(x, ptFilter)),
                    Ct = g.Where(x => x.GroupBucket == "CT").Sum(x => GetEffectiveCount(x, ptFilter)),
                    Mri = g.Where(x => x.GroupBucket == "MRI").Sum(x => GetEffectiveCount(x, ptFilter))
                })
                .OrderByDescending(x => x.Total)
                .ThenBy(x => x.Doctor)
                .ToList();

            int sumTotal = 0, sumOut = 0, sumIn = 0, sumUs = 0, sumXq = 0, sumCt = 0, sumMri = 0;
            for (int i = 0; i < rows.Count; i++)
            {
                sumTotal += rows[i].Total;
                sumOut += rows[i].Out;
                sumIn += rows[i].In;
                sumUs += rows[i].Us;
                sumXq += rows[i].Xq;
                sumCt += rows[i].Ct;
                sumMri += rows[i].Mri;

                s.Rows.Add(new ExportCell[] {
                    NumCell(i + 1, 1),
                    TextCell(rows[i].Doctor, 0),
                    NumCell(rows[i].Total, 1),
                    NumCell(rows[i].Patients, 1),
                    NumCell(rows[i].Us, 1),
                    NumCell(rows[i].Xq, 1),
                    NumCell(rows[i].Ct, 1),
                    NumCell(rows[i].Mri, 1),
                    NumCell(rows[i].Out, 1),
                    NumCell(rows[i].In, 1)
                });
            }

            s.TotalRow = new ExportCell[] {
                TextCell("", 3),
                TextCell("TỔNG CỘNG", 3),
                NumCell(sumTotal, 4),
                NumCell(ShiftFilter.CountUniquePatients(records), 4),
                NumCell(sumUs, 4),
                NumCell(sumXq, 4),
                NumCell(sumCt, 4),
                NumCell(sumMri, 4),
                NumCell(sumOut, 4),
                NumCell(sumIn, 4)
            };
            return s;
        }

        private static SheetDataModel BuildUltrasoundByDoctorSheet(List<CaseRecord> records, string ptFilter, string subtitle)
        {
            SheetDataModel s = new SheetDataModel();
            s.Name = "SieuAm_TheoBacSi";
            s.Title = "THỐNG KÊ SIÊU ÂM THEO BÁC SĨ DUYỆT";
            s.Subtitle = subtitle;
            s.Headers = new string[] {
                "STT", "Bác sĩ duyệt", "Tổng SA", "Số BN",
                "SA thường", "SA đầu dò", "SA Mạch máu", "SA Doppler thai", "SA Xơ gan", "SA 3D/4D", "SA Tim",
                "Ngoại trú", "Nội trú"
            };

            List<CaseRecord> usRecs = records.Where(r => r.IsUltrasound).ToList();
            var rows = usRecs
                .GroupBy(r => r.NguoiDuyet, StringComparer.OrdinalIgnoreCase)
                .Select(g => new
                {
                    Doctor = g.Key,
                    Total = g.Sum(x => GetEffectiveCount(x, ptFilter)),
                    Patients = ShiftFilter.CountUniquePatients(g),
                    SaThuong = g.Where(x => string.IsNullOrEmpty(x.LoaiSieuAm) || x.LoaiSieuAm == "Siêu âm thường").Sum(x => GetEffectiveCount(x, ptFilter)),
                    SaDauDo = g.Where(x => x.LoaiSieuAm == "Siêu âm đầu dò").Sum(x => GetEffectiveCount(x, ptFilter)),
                    SaMm = g.Where(x => x.LoaiSieuAm == "Siêu âm Mạch máu").Sum(x => GetEffectiveCount(x, ptFilter)),
                    SaThai = g.Where(x => x.LoaiSieuAm == "Siêu âm Doppler thai").Sum(x => GetEffectiveCount(x, ptFilter)),
                    SaXg = g.Where(x => x.LoaiSieuAm == "Siêu âm Xơ gan").Sum(x => GetEffectiveCount(x, ptFilter)),
                    Sa3d4d = g.Where(x => x.LoaiSieuAm == "Siêu âm 3D/4D").Sum(x => GetEffectiveCount(x, ptFilter)),
                    SaTim = g.Where(x => x.LoaiSieuAm == "Siêu âm Tim").Sum(x => GetEffectiveCount(x, ptFilter)),
                    Out = g.Sum(x => ptFilter == "Nội trú" ? 0 : x.LuotNgoaiTru),
                    In = g.Sum(x => ptFilter == "Ngoại trú" ? 0 : x.LuotNoiTru)
                })
                .OrderByDescending(x => x.Total)
                .ThenBy(x => x.Doctor)
                .ToList();

            int tTotal = 0, tThuong = 0, tDauDo = 0, tMm = 0, tThai = 0, tXg = 0, t3d4d = 0, tTim = 0, tOut = 0, tIn = 0;
            for (int i = 0; i < rows.Count; i++)
            {
                tTotal += rows[i].Total;
                tThuong += rows[i].SaThuong;
                tDauDo += rows[i].SaDauDo;
                tMm += rows[i].SaMm;
                tThai += rows[i].SaThai;
                tXg += rows[i].SaXg;
                t3d4d += rows[i].Sa3d4d;
                tTim += rows[i].SaTim;
                tOut += rows[i].Out;
                tIn += rows[i].In;

                s.Rows.Add(new ExportCell[] {
                    NumCell(i + 1, 1),
                    TextCell(rows[i].Doctor, 0),
                    NumCell(rows[i].Total, 1),
                    NumCell(rows[i].Patients, 1),
                    NumCell(rows[i].SaThuong, 1),
                    NumCell(rows[i].SaDauDo, 1),
                    NumCell(rows[i].SaMm, 1),
                    NumCell(rows[i].SaThai, 1),
                    NumCell(rows[i].SaXg, 1),
                    NumCell(rows[i].Sa3d4d, 1),
                    NumCell(rows[i].SaTim, 1),
                    NumCell(rows[i].Out, 1),
                    NumCell(rows[i].In, 1)
                });
            }

            s.TotalRow = new ExportCell[] {
                TextCell("", 3),
                TextCell("TỔNG CỘNG", 3),
                NumCell(tTotal, 4),
                NumCell(ShiftFilter.CountUniquePatients(usRecs), 4),
                NumCell(tThuong, 4),
                NumCell(tDauDo, 4),
                NumCell(tMm, 4),
                NumCell(tThai, 4),
                NumCell(tXg, 4),
                NumCell(t3d4d, 4),
                NumCell(tTim, 4),
                NumCell(tOut, 4),
                NumCell(tIn, 4)
            };
            return s;
        }

        private static SheetDataModel BuildMatrixSheet(List<CaseRecord> records, string ptFilter, string subtitle)
        {
            SheetDataModel s = new SheetDataModel();
            s.Name = "MaTran_PhanLoai";
            s.Title = "MA TRẬN TOÀN KHOA — BÁC SĨ × PHÂN LOẠI CHI TIẾT";
            s.Subtitle = subtitle;
            s.Headers = new string[] {
                "STT", "Bác sĩ duyệt", "Số BN",
                "SA thường", "SA đầu dò", "SA Mạch máu", "SA Doppler thai", "SA Xơ gan", "SA 3D/4D", "SA Tim",
                "XQ (KTS)", "XQ khác", "CT", "MRI", "Tổng ca"
            };

            var rows = records
                .GroupBy(r => r.NguoiDuyet, StringComparer.OrdinalIgnoreCase)
                .Select(g => new
                {
                    Doctor = g.Key,
                    Patients = ShiftFilter.CountUniquePatients(g),
                    SaThuong = g.Where(x => x.GroupBucket == "Siêu âm" && (string.IsNullOrEmpty(x.LoaiSieuAm) || x.LoaiSieuAm == "Siêu âm thường")).Sum(x => GetEffectiveCount(x, ptFilter)),
                    SaDauDo = g.Where(x => x.GroupBucket == "Siêu âm" && x.LoaiSieuAm == "Siêu âm đầu dò").Sum(x => GetEffectiveCount(x, ptFilter)),
                    SaMm = g.Where(x => x.GroupBucket == "Siêu âm" && x.LoaiSieuAm == "Siêu âm Mạch máu").Sum(x => GetEffectiveCount(x, ptFilter)),
                    SaThai = g.Where(x => x.GroupBucket == "Siêu âm" && x.LoaiSieuAm == "Siêu âm Doppler thai").Sum(x => GetEffectiveCount(x, ptFilter)),
                    SaXg = g.Where(x => x.GroupBucket == "Siêu âm" && x.LoaiSieuAm == "Siêu âm Xơ gan").Sum(x => GetEffectiveCount(x, ptFilter)),
                    Sa3d4d = g.Where(x => x.GroupBucket == "Siêu âm" && x.LoaiSieuAm == "Siêu âm 3D/4D").Sum(x => GetEffectiveCount(x, ptFilter)),
                    SaTim = g.Where(x => x.GroupBucket == "Siêu âm" && x.LoaiSieuAm == "Siêu âm Tim").Sum(x => GetEffectiveCount(x, ptFilter)),
                    XqKts = g.Where(x => x.GroupBucket == "X-Quang" && x.LoaiXQuang == "X-Quang (KTS)").Sum(x => GetEffectiveCount(x, ptFilter)),
                    XqOther = g.Where(x => x.GroupBucket == "X-Quang" && x.LoaiXQuang != "X-Quang (KTS)").Sum(x => GetEffectiveCount(x, ptFilter)),
                    Ct = g.Where(x => x.GroupBucket == "CT").Sum(x => GetEffectiveCount(x, ptFilter)),
                    Mri = g.Where(x => x.GroupBucket == "MRI").Sum(x => GetEffectiveCount(x, ptFilter)),
                    Total = g.Sum(x => GetEffectiveCount(x, ptFilter))
                })
                .OrderByDescending(x => x.Total)
                .ThenBy(x => x.Doctor)
                .ToList();

            int tSaThuong = 0, tSaDauDo = 0, tSaMm = 0, tSaThai = 0, tSaXg = 0, tSa3d4d = 0, tSaTim = 0;
            int tXqKts = 0, tXqOther = 0, tCt = 0, tMri = 0, tTotal = 0;
            for (int i = 0; i < rows.Count; i++)
            {
                tSaThuong += rows[i].SaThuong;
                tSaDauDo += rows[i].SaDauDo;
                tSaMm += rows[i].SaMm;
                tSaThai += rows[i].SaThai;
                tSaXg += rows[i].SaXg;
                tSa3d4d += rows[i].Sa3d4d;
                tSaTim += rows[i].SaTim;
                tXqKts += rows[i].XqKts;
                tXqOther += rows[i].XqOther;
                tCt += rows[i].Ct;
                tMri += rows[i].Mri;
                tTotal += rows[i].Total;

                s.Rows.Add(new ExportCell[] {
                    NumCell(i + 1, 1),
                    TextCell(rows[i].Doctor, 0),
                    NumCell(rows[i].Patients, 1),
                    NumCell(rows[i].SaThuong, 1),
                    NumCell(rows[i].SaDauDo, 1),
                    NumCell(rows[i].SaMm, 1),
                    NumCell(rows[i].SaThai, 1),
                    NumCell(rows[i].SaXg, 1),
                    NumCell(rows[i].Sa3d4d, 1),
                    NumCell(rows[i].SaTim, 1),
                    NumCell(rows[i].XqKts, 1),
                    NumCell(rows[i].XqOther, 1),
                    NumCell(rows[i].Ct, 1),
                    NumCell(rows[i].Mri, 1),
                    NumCell(rows[i].Total, 1)
                });
            }

            s.TotalRow = new ExportCell[] {
                TextCell("", 3),
                TextCell("TỔNG CỘNG", 3),
                NumCell(ShiftFilter.CountUniquePatients(records), 4),
                NumCell(tSaThuong, 4),
                NumCell(tSaDauDo, 4),
                NumCell(tSaMm, 4),
                NumCell(tSaThai, 4),
                NumCell(tSaXg, 4),
                NumCell(tSa3d4d, 4),
                NumCell(tSaTim, 4),
                NumCell(tXqKts, 4),
                NumCell(tXqOther, 4),
                NumCell(tCt, 4),
                NumCell(tMri, 4),
                NumCell(tTotal, 4)
            };
            return s;
        }

        private static SheetDataModel BuildUltrasoundSheet(List<CaseRecord> records, string ptFilter, string subtitle)
        {
            SheetDataModel s = new SheetDataModel();
            s.Name = "SieuAm";
            s.Title = "THỐNG KÊ SIÊU ÂM (GỒM CẢ SIÊU ÂM TIM)";
            s.Subtitle = subtitle;
            s.Headers = new string[] {
                "STT", "Loại Siêu âm", "Tổng ca", "Số BN",
                "Trực (0h-6h)", "Ngoài giờ (6h-7h)", "Hành chính (sau 7h)",
                "Tỷ lệ (%)", "Số bác sĩ", "Ngoại trú", "Nội trú"
            };

            List<CaseRecord> usRecs = records.Where(r => r.IsUltrasound).ToList();
            int totalUs = usRecs.Sum(x => GetEffectiveCount(x, ptFilter));
            int total0to6 = usRecs.Where(x => ShiftFilter.ClassifyUltrasoundDayTimeBucket(x.ThoiGianDuyet) == ShiftFilter.UsBucketDuty0To6).Sum(x => GetEffectiveCount(x, ptFilter));
            int total6to7 = usRecs.Where(x => ShiftFilter.ClassifyUltrasoundDayTimeBucket(x.ThoiGianDuyet) == ShiftFilter.UsBucketAfter6To7).Sum(x => GetEffectiveCount(x, ptFilter));
            int totalAfter7 = usRecs.Where(x => ShiftFilter.ClassifyUltrasoundDayTimeBucket(x.ThoiGianDuyet) == ShiftFilter.UsBucketOfficeAfter7).Sum(x => GetEffectiveCount(x, ptFilter));
            int totalOut = usRecs.Sum(x => ptFilter == "Nội trú" ? 0 : x.LuotNgoaiTru);
            int totalIn = usRecs.Sum(x => ptFilter == "Ngoại trú" ? 0 : x.LuotNoiTru);
            int totalDocs = usRecs.Select(x => x.NguoiDuyet).Distinct(StringComparer.OrdinalIgnoreCase).Count();

            var rows = usRecs
                .GroupBy(r => string.IsNullOrEmpty(r.LoaiSieuAm) ? "Siêu âm khác" : r.LoaiSieuAm, StringComparer.OrdinalIgnoreCase)
                .Select(g => new
                {
                    Loai = g.Key,
                    Total = g.Sum(x => GetEffectiveCount(x, ptFilter)),
                    Patients = ShiftFilter.CountUniquePatients(g),
                    B0to6 = g.Where(x => ShiftFilter.ClassifyUltrasoundDayTimeBucket(x.ThoiGianDuyet) == ShiftFilter.UsBucketDuty0To6).Sum(x => GetEffectiveCount(x, ptFilter)),
                    B6to7 = g.Where(x => ShiftFilter.ClassifyUltrasoundDayTimeBucket(x.ThoiGianDuyet) == ShiftFilter.UsBucketAfter6To7).Sum(x => GetEffectiveCount(x, ptFilter)),
                    BAfter7 = g.Where(x => ShiftFilter.ClassifyUltrasoundDayTimeBucket(x.ThoiGianDuyet) == ShiftFilter.UsBucketOfficeAfter7).Sum(x => GetEffectiveCount(x, ptFilter)),
                    Out = g.Sum(x => ptFilter == "Nội trú" ? 0 : x.LuotNgoaiTru),
                    In = g.Sum(x => ptFilter == "Ngoại trú" ? 0 : x.LuotNoiTru),
                    Docs = g.Select(x => x.NguoiDuyet).Distinct(StringComparer.OrdinalIgnoreCase).Count()
                })
                .OrderByDescending(x => x.Total)
                .ThenBy(x => x.Loai)
                .ToList();

            for (int i = 0; i < rows.Count; i++)
            {
                double pct = totalUs > 0 ? (rows[i].Total * 100.0 / totalUs) : 0.0;
                s.Rows.Add(new ExportCell[] {
                    NumCell(i + 1, 1),
                    TextCell(rows[i].Loai, 0),
                    NumCell(rows[i].Total, 1),
                    NumCell(rows[i].Patients, 1),
                    NumCell(rows[i].B0to6, 1),
                    NumCell(rows[i].B6to7, 1),
                    NumCell(rows[i].BAfter7, 1),
                    TextCell(pct.ToString("0.0", CultureInfo.InvariantCulture) + "%", 7),
                    NumCell(rows[i].Docs, 1),
                    NumCell(rows[i].Out, 1),
                    NumCell(rows[i].In, 1)
                });
            }

            s.TotalRow = new ExportCell[] {
                TextCell("", 3),
                TextCell("TỔNG CỘNG", 3),
                NumCell(totalUs, 4),
                NumCell(ShiftFilter.CountUniquePatients(usRecs), 4),
                NumCell(total0to6, 4),
                NumCell(total6to7, 4),
                NumCell(totalAfter7, 4),
                TextCell(totalUs > 0 ? "100.0%" : "0.0%", 3),
                NumCell(totalDocs, 4),
                NumCell(totalOut, 4),
                NumCell(totalIn, 4)
            };
            return s;
        }

        private static SheetDataModel BuildXQuangSheet(List<CaseRecord> records, string ptFilter, string subtitle)
        {
            SheetDataModel s = new SheetDataModel();
            s.Name = "PhanLoai_XQuang";
            s.Title = "PHÂN LOẠI X-QUANG";
            s.Subtitle = subtitle;
            s.Headers = new string[] {
                "STT", "Loại X-Quang", "Tổng ca", "Số BN", "Tỷ lệ (%)", "Số bác sĩ", "Ngoại trú", "Nội trú"
            };

            List<CaseRecord> xqRecs = records.Where(r => r.GroupBucket == "X-Quang").ToList();
            int totalXq = xqRecs.Sum(x => GetEffectiveCount(x, ptFilter));
            int totalOut = xqRecs.Sum(x => ptFilter == "Nội trú" ? 0 : x.LuotNgoaiTru);
            int totalIn = xqRecs.Sum(x => ptFilter == "Ngoại trú" ? 0 : x.LuotNoiTru);
            int totalDocs = xqRecs.Select(x => x.NguoiDuyet).Distinct(StringComparer.OrdinalIgnoreCase).Count();

            var rows = xqRecs
                .GroupBy(r => string.IsNullOrEmpty(r.LoaiXQuang) ? "X-Quang khác" : r.LoaiXQuang, StringComparer.OrdinalIgnoreCase)
                .Select(g => new
                {
                    Loai = g.Key,
                    Order = g.Key == "X-Quang (KTS)" ? 0 : 1,
                    Total = g.Sum(x => GetEffectiveCount(x, ptFilter)),
                    Patients = ShiftFilter.CountUniquePatients(g),
                    Out = g.Sum(x => ptFilter == "Nội trú" ? 0 : x.LuotNgoaiTru),
                    In = g.Sum(x => ptFilter == "Ngoại trú" ? 0 : x.LuotNoiTru),
                    Docs = g.Select(x => x.NguoiDuyet).Distinct(StringComparer.OrdinalIgnoreCase).Count()
                })
                .OrderBy(x => x.Order)
                .ThenByDescending(x => x.Total)
                .ToList();

            for (int i = 0; i < rows.Count; i++)
            {
                double pct = totalXq > 0 ? (rows[i].Total * 100.0 / totalXq) : 0.0;
                s.Rows.Add(new ExportCell[] {
                    NumCell(i + 1, 1),
                    TextCell(rows[i].Loai, 0),
                    NumCell(rows[i].Total, 1),
                    NumCell(rows[i].Patients, 1),
                    TextCell(pct.ToString("0.0", CultureInfo.InvariantCulture) + "%", 7),
                    NumCell(rows[i].Docs, 1),
                    NumCell(rows[i].Out, 1),
                    NumCell(rows[i].In, 1)
                });
            }

            s.TotalRow = new ExportCell[] {
                TextCell("", 3),
                TextCell("TỔNG CỘNG", 3),
                NumCell(totalXq, 4),
                NumCell(ShiftFilter.CountUniquePatients(xqRecs), 4),
                TextCell(totalXq > 0 ? "100.0%" : "0.0%", 3),
                NumCell(totalDocs, 4),
                NumCell(totalOut, 4),
                NumCell(totalIn, 4)
            };
            return s;
        }

        private static SheetDataModel BuildDailySheet(List<CaseRecord> records, string ptFilter, string subtitle)
        {
            SheetDataModel s = new SheetDataModel();
            s.Name = "Theo_Ngay";
            s.Title = "THỐNG KÊ CA DUYỆT THEO NGÀY";
            s.Subtitle = subtitle;
            s.Headers = new string[] {
                "STT", "Ngày", "Thứ", "Tổng ca", "Số BN",
                "Siêu âm", "X-Quang", "CT", "MRI", "Số BS", "Ngoại trú", "Nội trú"
            };

            var rows = records
                .GroupBy(r => r.ThoiGianDuyet.HasValue ? r.ThoiGianDuyet.Value.Date : DateTime.MinValue)
                .Select(g => new
                {
                    Date = g.Key,
                    Total = g.Sum(x => GetEffectiveCount(x, ptFilter)),
                    Patients = ShiftFilter.CountUniquePatients(g),
                    Out = g.Sum(x => ptFilter == "Nội trú" ? 0 : x.LuotNgoaiTru),
                    In = g.Sum(x => ptFilter == "Ngoại trú" ? 0 : x.LuotNoiTru),
                    Us = g.Where(x => x.GroupBucket == "Siêu âm").Sum(x => GetEffectiveCount(x, ptFilter)),
                    Xq = g.Where(x => x.GroupBucket == "X-Quang").Sum(x => GetEffectiveCount(x, ptFilter)),
                    Ct = g.Where(x => x.GroupBucket == "CT").Sum(x => GetEffectiveCount(x, ptFilter)),
                    Mri = g.Where(x => x.GroupBucket == "MRI").Sum(x => GetEffectiveCount(x, ptFilter)),
                    Docs = g.Select(x => x.NguoiDuyet).Distinct(StringComparer.OrdinalIgnoreCase).Count()
                })
                .OrderByDescending(x => x.Date)
                .ToList();

            int sumTotal = 0, sumOut = 0, sumIn = 0, sumUs = 0, sumXq = 0, sumCt = 0, sumMri = 0;
            for (int i = 0; i < rows.Count; i++)
            {
                sumTotal += rows[i].Total;
                sumOut += rows[i].Out;
                sumIn += rows[i].In;
                sumUs += rows[i].Us;
                sumXq += rows[i].Xq;
                sumCt += rows[i].Ct;
                sumMri += rows[i].Mri;

                string dateLabel = rows[i].Date == DateTime.MinValue
                    ? "(Không rõ ngày)"
                    : rows[i].Date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
                string dowLabel = rows[i].Date == DateTime.MinValue
                    ? "-"
                    : ShiftFilter.GetVietnameseDayOfWeek(rows[i].Date);

                s.Rows.Add(new ExportCell[] {
                    NumCell(i + 1, 1),
                    TextCell(dateLabel, 7),
                    TextCell(dowLabel, 7),
                    NumCell(rows[i].Total, 1),
                    NumCell(rows[i].Patients, 1),
                    NumCell(rows[i].Us, 1),
                    NumCell(rows[i].Xq, 1),
                    NumCell(rows[i].Ct, 1),
                    NumCell(rows[i].Mri, 1),
                    NumCell(rows[i].Docs, 1),
                    NumCell(rows[i].Out, 1),
                    NumCell(rows[i].In, 1)
                });
            }

            int totalDocs = records.Select(x => x.NguoiDuyet).Distinct(StringComparer.OrdinalIgnoreCase).Count();
            s.TotalRow = new ExportCell[] {
                TextCell("", 3),
                TextCell("TỔNG CỘNG", 3),
                TextCell("", 3),
                NumCell(sumTotal, 4),
                NumCell(ShiftFilter.CountUniquePatients(records), 4),
                NumCell(sumUs, 4),
                NumCell(sumXq, 4),
                NumCell(sumCt, 4),
                NumCell(sumMri, 4),
                NumCell(totalDocs, 4),
                NumCell(sumOut, 4),
                NumCell(sumIn, 4)
            };
            return s;
        }

        private static SheetDataModel BuildServiceDetailSheet(List<CaseRecord> records, string ptFilter, string subtitle)
        {
            SheetDataModel s = new SheetDataModel();
            s.Name = "ChiTiet_DichVu";
            s.Title = "CHI TIẾT DỊCH VỤ CĐHA THEO BÁC SĨ DUYỆT";
            s.Subtitle = subtitle;
            s.Headers = new string[] {
                "STT", "Nhóm dịch vụ", "Phân loại", "Tên dịch vụ", "Bác sĩ duyệt",
                "Tổng ca", "Ngoại trú", "Nội trú"
            };

            var rows = records
                .GroupBy(r => new
                {
                    Nhom = r.NhomDichVu,
                    PhanLoai = r.GroupBucket == "Siêu âm" ? r.LoaiSieuAm : (r.GroupBucket == "X-Quang" ? r.LoaiXQuang : "-"),
                    Dv = r.TenDichVu,
                    Doc = r.NguoiDuyet
                })
                .Select(g => new
                {
                    g.Key.Nhom,
                    g.Key.PhanLoai,
                    g.Key.Dv,
                    g.Key.Doc,
                    Total = g.Sum(x => GetEffectiveCount(x, ptFilter)),
                    Out = g.Sum(x => ptFilter == "Nội trú" ? 0 : x.LuotNgoaiTru),
                    In = g.Sum(x => ptFilter == "Ngoại trú" ? 0 : x.LuotNoiTru)
                })
                .OrderByDescending(x => x.Total)
                .ThenBy(x => x.Nhom)
                .ThenBy(x => x.Dv)
                .ToList();

            int sumTotal = 0, sumOut = 0, sumIn = 0;
            for (int i = 0; i < rows.Count; i++)
            {
                sumTotal += rows[i].Total;
                sumOut += rows[i].Out;
                sumIn += rows[i].In;

                s.Rows.Add(new ExportCell[] {
                    NumCell(i + 1, 1),
                    TextCell(rows[i].Nhom, 0),
                    TextCell(rows[i].PhanLoai, 0),
                    TextCell(rows[i].Dv, 0),
                    TextCell(rows[i].Doc, 0),
                    NumCell(rows[i].Total, 1),
                    NumCell(rows[i].Out, 1),
                    NumCell(rows[i].In, 1)
                });
            }

            s.TotalRow = new ExportCell[] {
                TextCell("", 3),
                TextCell("TỔNG CỘNG", 3),
                TextCell("", 3),
                TextCell("", 3),
                TextCell("", 3),
                NumCell(sumTotal, 4),
                NumCell(sumOut, 4),
                NumCell(sumIn, 4)
            };
            return s;
        }

        private static string BuildContentTypesXml(int sheetCount)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
            sb.Append("<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">");
            sb.Append("<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>");
            sb.Append("<Default Extension=\"xml\" ContentType=\"application/xml\"/>");
            sb.Append("<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>");
            sb.Append("<Override PartName=\"/xl/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml\"/>");
            for (int i = 1; i <= sheetCount; i++)
            {
                sb.Append("<Override PartName=\"/xl/worksheets/sheet" + i + ".xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>");
            }
            sb.Append("</Types>");
            return sb.ToString();
        }

        private static string BuildRootRelsXml()
        {
            return
                "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/>" +
                "</Relationships>";
        }

        private static string BuildWorkbookXml(List<SheetDataModel> sheets)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
            sb.Append("<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\">");
            sb.Append("<sheets>");
            for (int i = 0; i < sheets.Count; i++)
            {
                sb.Append("<sheet name=\"" + SanitizeXmlText(sheets[i].Name) + "\" sheetId=\"" + (i + 1) + "\" r:id=\"rId" + (i + 1) + "\"/>");
            }
            sb.Append("</sheets>");
            sb.Append("</workbook>");
            return sb.ToString();
        }

        private static string BuildWorkbookRelsXml(int sheetCount)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
            sb.Append("<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">");
            for (int i = 1; i <= sheetCount; i++)
            {
                sb.Append("<Relationship Id=\"rId" + i + "\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet" + i + ".xml\"/>");
            }
            sb.Append("<Relationship Id=\"rId" + (sheetCount + 1) + "\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/>");
            sb.Append("</Relationships>");
            return sb.ToString();
        }

        private static string BuildStylesXml()
        {
            return
                "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                "<styleSheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">" +
                "<numFmts count=\"1\">" +
                "<numFmt numFmtId=\"164\" formatCode=\"#,##0\"/>" +
                "</numFmts>" +
                "<fonts count=\"5\">" +
                "<font><sz val=\"10\"/><color rgb=\"FF0F172A\"/><name val=\"Calibri\"/></font>" +
                "<font><b/><sz val=\"10\"/><color rgb=\"FFFFFFFF\"/><name val=\"Calibri\"/></font>" +
                "<font><b/><sz val=\"10\"/><color rgb=\"FF0F172A\"/><name val=\"Calibri\"/></font>" +
                "<font><b/><sz val=\"12\"/><color rgb=\"FF0F172A\"/><name val=\"Calibri\"/></font>" +
                "<font><i/><sz val=\"9.5\"/><color rgb=\"FF475569\"/><name val=\"Calibri\"/></font>" +
                "</fonts>" +
                "<fills count=\"4\">" +
                "<fill><patternFill patternType=\"none\"/></fill>" +
                "<fill><patternFill patternType=\"gray125\"/></fill>" +
                "<fill><patternFill patternType=\"solid\"><fgColor rgb=\"FF1E293B\"/><bgColor indexed=\"64\"/></patternFill></fill>" +
                "<fill><patternFill patternType=\"solid\"><fgColor rgb=\"FFE2E8F0\"/><bgColor indexed=\"64\"/></patternFill></fill>" +
                "</fills>" +
                "<borders count=\"3\">" +
                "<border><left/><right/><top/><bottom/><diagonal/></border>" +
                "<border>" +
                "<left style=\"thin\"><color rgb=\"FFCBD5E1\"/></left>" +
                "<right style=\"thin\"><color rgb=\"FFCBD5E1\"/></right>" +
                "<top style=\"thin\"><color rgb=\"FFCBD5E1\"/></top>" +
                "<bottom style=\"thin\"><color rgb=\"FFCBD5E1\"/></bottom>" +
                "<diagonal/></border>" +
                "<border>" +
                "<left style=\"thin\"><color rgb=\"FF94A3B8\"/></left>" +
                "<right style=\"thin\"><color rgb=\"FF94A3B8\"/></right>" +
                "<top style=\"medium\"><color rgb=\"FF475569\"/></top>" +
                "<bottom style=\"medium\"><color rgb=\"FF475569\"/></bottom>" +
                "<diagonal/></border>" +
                "</borders>" +
                "<cellStyleXfs count=\"1\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\"/></cellStyleXfs>" +
                "<cellXfs count=\"8\">" +
                // 0: Data text (left)
                "<xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"1\" xfId=\"0\" applyFont=\"1\" applyBorder=\"1\" applyAlignment=\"1\"><alignment horizontal=\"left\" vertical=\"center\"/></xf>" +
                // 1: Data integer (right, #,##0)
                "<xf numFmtId=\"164\" fontId=\"0\" fillId=\"0\" borderId=\"1\" xfId=\"0\" applyNumberFormat=\"1\" applyFont=\"1\" applyBorder=\"1\" applyAlignment=\"1\"><alignment horizontal=\"right\" vertical=\"center\"/></xf>" +
                // 2: Header (bold white on #1E293B, center, wrap)
                "<xf numFmtId=\"0\" fontId=\"1\" fillId=\"2\" borderId=\"1\" xfId=\"0\" applyFont=\"1\" applyFill=\"1\" applyBorder=\"1\" applyAlignment=\"1\"><alignment horizontal=\"center\" vertical=\"center\" wrapText=\"1\"/></xf>" +
                // 3: Total text (bold on #E2E8F0, left)
                "<xf numFmtId=\"0\" fontId=\"2\" fillId=\"3\" borderId=\"2\" xfId=\"0\" applyFont=\"1\" applyFill=\"1\" applyBorder=\"1\" applyAlignment=\"1\"><alignment horizontal=\"left\" vertical=\"center\"/></xf>" +
                // 4: Total integer (bold on #E2E8F0, right, #,##0)
                "<xf numFmtId=\"164\" fontId=\"2\" fillId=\"3\" borderId=\"2\" xfId=\"0\" applyNumberFormat=\"1\" applyFont=\"1\" applyFill=\"1\" applyBorder=\"1\" applyAlignment=\"1\"><alignment horizontal=\"right\" vertical=\"center\"/></xf>" +
                // 5: Banner title
                "<xf numFmtId=\"0\" fontId=\"3\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyFont=\"1\" applyAlignment=\"1\"><alignment horizontal=\"left\" vertical=\"center\"/></xf>" +
                // 6: Banner subtitle
                "<xf numFmtId=\"0\" fontId=\"4\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyFont=\"1\" applyAlignment=\"1\"><alignment horizontal=\"left\" vertical=\"center\"/></xf>" +
                // 7: Centered data string
                "<xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"1\" xfId=\"0\" applyFont=\"1\" applyBorder=\"1\" applyAlignment=\"1\"><alignment horizontal=\"center\" vertical=\"center\"/></xf>" +
                "</cellXfs>" +
                "</styleSheet>";
        }

        private static string BuildWorksheetXml(SheetDataModel sheet)
        {
            int colCount = sheet.Headers.Length;
            int[] maxLen = new int[colCount];
            for (int c = 0; c < colCount; c++)
            {
                maxLen[c] = (sheet.Headers[c] ?? "").Length;
            }
            for (int r = 0; r < sheet.Rows.Count; r++)
            {
                ExportCell[] row = sheet.Rows[r];
                for (int c = 0; c < colCount && c < row.Length; c++)
                {
                    string txt = Convert.ToString(row[c].Value, CultureInfo.InvariantCulture) ?? "";
                    if (txt.Length > maxLen[c]) maxLen[c] = txt.Length;
                }
            }
            if (sheet.TotalRow != null)
            {
                for (int c = 0; c < colCount && c < sheet.TotalRow.Length; c++)
                {
                    string txt = Convert.ToString(sheet.TotalRow[c].Value, CultureInfo.InvariantCulture) ?? "";
                    if (txt.Length > maxLen[c]) maxLen[c] = txt.Length;
                }
            }

            StringBuilder sb = new StringBuilder();
            sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
            sb.Append("<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">");
            sb.Append("<sheetViews><sheetView workbookViewId=\"0\"><pane ySplit=\"4\" topLeftCell=\"A5\" activePane=\"bottomLeft\" state=\"frozen\"/></sheetView></sheetViews>");
            sb.Append("<cols>");
            for (int c = 0; c < colCount; c++)
            {
                double width = Math.Max(6, Math.Min(52, maxLen[c] + 3.5));
                sb.Append("<col min=\"" + (c + 1) + "\" max=\"" + (c + 1) + "\" width=\"" + width.ToString("0.0", CultureInfo.InvariantCulture) + "\" customWidth=\"1\"/>");
            }
            sb.Append("</cols>");
            sb.Append("<sheetData>");

            // Row 1: Title
            sb.Append("<row r=\"1\" ht=\"22\" customHeight=\"1\">");
            AppendInlineStringCell(sb, "A1", sheet.Title, 5);
            sb.Append("</row>");

            // Row 2: Subtitle
            sb.Append("<row r=\"2\" ht=\"18\" customHeight=\"1\">");
            AppendInlineStringCell(sb, "A2", sheet.Subtitle, 6);
            sb.Append("</row>");

            // Row 3: Blank spacer
            sb.Append("<row r=\"3\" ht=\"8\" customHeight=\"1\"/>");

            // Row 4: Headers
            sb.Append("<row r=\"4\" ht=\"26\" customHeight=\"1\">");
            for (int c = 0; c < colCount; c++)
            {
                AppendInlineStringCell(sb, ColIndexToLetters(c) + "4", sheet.Headers[c], 2);
            }
            sb.Append("</row>");

            // Data rows starting at row 5
            int rowNum = 5;
            for (int r = 0; r < sheet.Rows.Count; r++)
            {
                sb.Append("<row r=\"" + rowNum + "\">");
                ExportCell[] row = sheet.Rows[r];
                for (int c = 0; c < colCount && c < row.Length; c++)
                {
                    string cellRef = ColIndexToLetters(c) + rowNum;
                    if (row[c].IsNumber)
                        AppendNumberCell(sb, cellRef, Convert.ToInt32(row[c].Value), row[c].StyleIndex);
                    else
                        AppendInlineStringCell(sb, cellRef, Convert.ToString(row[c].Value) ?? "", row[c].StyleIndex);
                }
                sb.Append("</row>");
                rowNum++;
            }

            // Total row
            if (sheet.TotalRow != null)
            {
                sb.Append("<row r=\"" + rowNum + "\" ht=\"22\" customHeight=\"1\">");
                for (int c = 0; c < colCount && c < sheet.TotalRow.Length; c++)
                {
                    string cellRef = ColIndexToLetters(c) + rowNum;
                    if (sheet.TotalRow[c].IsNumber)
                        AppendNumberCell(sb, cellRef, Convert.ToInt32(sheet.TotalRow[c].Value), sheet.TotalRow[c].StyleIndex);
                    else
                        AppendInlineStringCell(sb, cellRef, Convert.ToString(sheet.TotalRow[c].Value) ?? "", sheet.TotalRow[c].StyleIndex);
                }
                sb.Append("</row>");
            }

            sb.Append("</sheetData>");
            sb.Append("</worksheet>");
            return sb.ToString();
        }

        private static void AppendInlineStringCell(StringBuilder sb, string cellRef, string text, int styleIndex)
        {
            sb.Append("<c r=\"" + cellRef + "\" s=\"" + styleIndex + "\" t=\"inlineStr\"><is><t xml:space=\"preserve\">");
            sb.Append(SanitizeXmlText(text));
            sb.Append("</t></is></c>");
        }

        private static void AppendNumberCell(StringBuilder sb, string cellRef, int val, int styleIndex)
        {
            sb.Append("<c r=\"" + cellRef + "\" s=\"" + styleIndex + "\"><v>");
            sb.Append(val.ToString(CultureInfo.InvariantCulture));
            sb.Append("</v></c>");
        }

        private static string ColIndexToLetters(int zeroBasedIndex)
        {
            int n = zeroBasedIndex + 1;
            StringBuilder sb = new StringBuilder();
            while (n > 0)
            {
                n--;
                sb.Insert(0, (char)('A' + (n % 26)));
                n /= 26;
            }
            return sb.ToString();
        }

        private static string SanitizeXmlText(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            StringBuilder sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char ch = s[i];
                if (ch < 0x20 && ch != '\t' && ch != '\n' && ch != '\r')
                    continue;
                if (ch == '&') sb.Append("&amp;");
                else if (ch == '<') sb.Append("&lt;");
                else if (ch == '>') sb.Append("&gt;");
                else if (ch == '"') sb.Append("&quot;");
                else if (ch == '\'') sb.Append("&apos;");
                else sb.Append(ch);
            }
            return sb.ToString();
        }

        private static void WriteZipEntry(ZipArchive zip, string entryName, string content)
        {
            ZipArchiveEntry e = zip.CreateEntry(entryName, CompressionLevel.Optimal);
            using (StreamWriter sw = new StreamWriter(e.Open(), new UTF8Encoding(false)))
            {
                sw.Write(content);
            }
        }
    }
}
