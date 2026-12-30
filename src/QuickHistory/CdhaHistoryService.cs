using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Accessibility;

namespace HisQuickHistory
{
    public class HistoryFetchResult
    {
        public bool Success { get; set; }
        public bool FromCache { get; set; }
        public bool UsedBootstrapFallback { get; set; }
        public string PatientCode { get; set; }
        public string StatusMessage { get; set; }
        public long ElapsedMs { get; set; }
        public int PageCount { get; set; }
        public List<CdhaRecord> Records { get; set; }

        public HistoryFetchResult()
        {
            PatientCode = "";
            StatusMessage = "";
            PageCount = 1;
            Records = new List<CdhaRecord>();
        }
    }

    public class BenhSuControls
    {
        public IntPtr PageHwnd;
        public IntPtr TxtMaYTeHwnd;
        public Win32Helper.RECT TxtMaYTeRect;
        public IntPtr LblHoTenHwnd;
        public IntPtr LblGioiTinhHwnd;
        public IntPtr LblNamSinhHwnd;
        public IntPtr LblDiaChiHwnd;
        public IntPtr RlstTabHwnd;
        public IntPtr BtnCdhaHwnd;
        public IntPtr BtnRefreshHwnd;
        public IntPtr LstCdhaHwnd;
        public IntPtr LblCountHwnd;
        public IntPtr LblPageNumHwnd;
        public IntPtr BtnFirstHwnd;
        public IntPtr BtnNextHwnd;

        public bool HasTabControls
        {
            get
            {
                return PageHwnd != IntPtr.Zero &&
                       TxtMaYTeHwnd != IntPtr.Zero &&
                       BtnCdhaHwnd != IntPtr.Zero;
            }
        }

        public bool HasCdhaGrid
        {
            get
            {
                return HasTabControls && LstCdhaHwnd != IntPtr.Zero;
            }
        }

        public bool IsValid
        {
            get { return HasCdhaGrid; }
        }
    }

    public enum GridStableDecision
    {
        Wait = 0,
        Accept = 1,
        RejectStale = 2
    }

    public class CdhaHistoryService
    {
        private class CacheEntry
        {
            public DateTime LoadedAtUtc;
            public string PatientName;
            public int PageCount;
            public int PagesLoaded;
            public List<CdhaRecord> Records;
        }

        private class CachedClsScreen
        {
            public int Pid;
            public IntPtr TabNavHwnd;
            public string ActiveTabName;
            public IntPtr BtnBenhSuHwnd;
            public IntPtr EntryMaBnHwnd;
            public IntPtr CboSoPhieuHwnd;
            public IntPtr LblHoTenHwnd;
            public IntPtr LblNamSinhHwnd;
            public IntPtr LblGioiTinhHwnd;
            public IntPtr LblDiaChiHwnd;
            public IntPtr LbHeaderHwnd;
            public IntPtr TxtDichVuHwnd;
            public IntPtr TxtDichVuRichHwnd;
            public IntPtr TxtKetLuanHwnd;
            public IntPtr TxtKetLuanRichHwnd;
            public IntPtr DatApproveEditHwnd;
            public IntPtr DatRequestEditHwnd;
            public IntPtr BtnKhoaHwnd;
            public IntPtr LblApproverHwnd;
            public IntPtr PnlMoTaHwnd;
            public IntPtr BtnGhiNhanHwnd;
            public IntPtr BtnZoomHwnd;
            public IntPtr BtnDiUngHwnd;
            public int HeaderTextRightOffsetLogical;
            public IntPtr RichEditorHwnd;
        }

        private class PatientIdentitySnapshot
        {
            public string Code;
            public string Name;
            public string BirthYear;
            public string Gender;
            public string Address;
        }

        private const int MaxCacheEntries = 64;
        private static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(5);
        private static readonly TimeSpan EmptyCacheTtl = TimeSpan.FromSeconds(20);
        private static readonly object _clsCacheLock = new object();
        private static readonly Dictionary<IntPtr, CachedClsScreen> _clsScreenCache = new Dictionary<IntPtr, CachedClsScreen>();
        private static readonly object _benhSuCacheLock = new object();
        private static readonly Dictionary<IntPtr, BenhSuControls> _benhSuCache = new Dictionary<IntPtr, BenhSuControls>();

        private readonly HistoryConfig _config;
        private readonly ConcurrentDictionary<int, SemaphoreSlim> _pidLocks = new ConcurrentDictionary<int, SemaphoreSlim>();
        private readonly ConcurrentDictionary<string, CacheEntry> _cache = new ConcurrentDictionary<string, CacheEntry>(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<IntPtr, string> _confirmedPagePatientCode = new ConcurrentDictionary<IntPtr, string>();

        public event Action<string> LogMessage;

        public CdhaHistoryService(HistoryConfig config)
        {
            _config = config;
        }

        private void Log(string msg)
        {
            Action<string> h = LogMessage;
            if (h != null) h(msg);
        }

        private SemaphoreSlim GetPidLock(int pid)
        {
            return _pidLocks.GetOrAdd(pid, delegate { return new SemaphoreSlim(1, 1); });
        }

        public static void InvalidateClsScreenCache(IntPtr hisHwnd)
        {
            lock (_clsCacheLock)
            {
                if (hisHwnd == IntPtr.Zero)
                    _clsScreenCache.Clear();
                else
                    _clsScreenCache.Remove(hisHwnd);
            }
        }

        public void ClearCache()
        {
            _cache.Clear();
            _confirmedPagePatientCode.Clear();
        }

        public void InvalidatePatientCache(string patientCode)
        {
            string key = ModalityClassifier.NormalizePatientCode(patientCode);
            if (string.IsNullOrEmpty(key)) return;
            CacheEntry removed;
            _cache.TryRemove(key, out removed);
        }

        public int PruneExpiredCache()
        {
            int pruned = 0;
            DateTime now = DateTime.UtcNow;

            List<string> expiredKeys = new List<string>();
            List<KeyValuePair<string, DateTime>> aliveEntries = new List<KeyValuePair<string, DateTime>>();
            foreach (KeyValuePair<string, CacheEntry> kv in _cache)
            {
                CacheEntry entry = kv.Value;
                if (entry == null)
                {
                    expiredKeys.Add(kv.Key);
                    continue;
                }
                TimeSpan ttl = (entry.Records == null || entry.Records.Count == 0) ? EmptyCacheTtl : CacheTtl;
                if ((now - entry.LoadedAtUtc) > ttl)
                    expiredKeys.Add(kv.Key);
                else
                    aliveEntries.Add(new KeyValuePair<string, DateTime>(kv.Key, entry.LoadedAtUtc));
            }
            for (int i = 0; i < expiredKeys.Count; i++)
            {
                CacheEntry rem;
                if (_cache.TryRemove(expiredKeys[i], out rem))
                    pruned++;
            }

            if (aliveEntries.Count > MaxCacheEntries)
            {
                aliveEntries.Sort(delegate(KeyValuePair<string, DateTime> a, KeyValuePair<string, DateTime> b)
                {
                    return a.Value.CompareTo(b.Value);
                });
                int excess = aliveEntries.Count - MaxCacheEntries;
                for (int i = 0; i < excess; i++)
                {
                    CacheEntry rem;
                    if (_cache.TryRemove(aliveEntries[i].Key, out rem))
                        pruned++;
                }
            }

            List<IntPtr> deadPages = new List<IntPtr>();
            foreach (IntPtr hwnd in _confirmedPagePatientCode.Keys)
            {
                if (!Win32Helper.IsWindow(hwnd))
                    deadPages.Add(hwnd);
            }
            for (int i = 0; i < deadPages.Count; i++)
            {
                string dummy;
                if (_confirmedPagePatientCode.TryRemove(deadPages[i], out dummy))
                    pruned++;
            }

            List<int> deadPids = new List<int>();
            foreach (int pid in _pidLocks.Keys)
            {
                if (!Win32Helper.IsProcessAlive(pid))
                    deadPids.Add(pid);
            }
            for (int i = 0; i < deadPids.Count; i++)
            {
                SemaphoreSlim sem;
                if (_pidLocks.TryRemove(deadPids[i], out sem))
                {
                    pruned++;
                    if (sem != null)
                    {
                        try
                        {
                            if (sem.Wait(0))
                                sem.Dispose();
                        }
                        catch { }
                    }
                }
            }

            return pruned;
        }

        public int GetCacheCountForTest()
        {
            return _cache.Count;
        }

        internal void SeedCacheForTest(string patientCode, DateTime loadedAtUtc, List<CdhaRecord> recs)
        {
            string key = ModalityClassifier.NormalizePatientCode(patientCode);
            if (string.IsNullOrEmpty(key)) return;
            _cache[key] = new CacheEntry
            {
                LoadedAtUtc = loadedAtUtc,
                PatientName = "TEST",
                PageCount = 1,
                PagesLoaded = 1,
                Records = CloneRecords(recs)
            };
        }

        public bool TryGetCached(string patientCode, out List<CdhaRecord> records)
        {
            records = null;
            string key = ModalityClassifier.NormalizePatientCode(patientCode);
            if (string.IsNullOrEmpty(key)) return false;
            CacheEntry entry;
            if (_cache.TryGetValue(key, out entry))
            {
                TimeSpan ttl = (entry.Records == null || entry.Records.Count == 0) ? EmptyCacheTtl : CacheTtl;
                if ((DateTime.UtcNow - entry.LoadedAtUtc) <= ttl)
                {
                    records = CloneRecords(entry.Records);
                    return true;
                }
            }
            return false;
        }

        public bool TryGetCachedForContext(ActiveCaseContext ctx, out List<CdhaRecord> records)
        {
            records = null;
            if (ctx == null) return false;
            string key = ModalityClassifier.NormalizePatientCode(ctx.PatientCode);
            if (string.IsNullOrEmpty(key)) return false;
            CacheEntry entry;
            if (_cache.TryGetValue(key, out entry))
            {
                TimeSpan ttl = (entry.Records == null || entry.Records.Count == 0) ? EmptyCacheTtl : CacheTtl;
                if ((DateTime.UtcNow - entry.LoadedAtUtc) <= ttl)
                {
                    if (entry.PagesLoaded >= Math.Min(entry.PageCount, 3) || HasPrimaryMatch(entry.Records, ctx))
                    {
                        records = CloneRecords(entry.Records);
                        return true;
                    }
                }
            }
            return false;
        }

        private static List<CdhaRecord> CloneRecords(List<CdhaRecord> source)
        {
            List<CdhaRecord> copy = new List<CdhaRecord>();
            if (source == null) return copy;
            for (int i = 0; i < source.Count; i++)
            {
                CdhaRecord s = source[i];
                copy.Add(new CdhaRecord
                {
                    RequestDateRaw = s.RequestDateRaw,
                    RequestDate = s.RequestDate,
                    GroupName = s.GroupName,
                    Modality = s.Modality,
                    SubOrganKey = s.SubOrganKey,
                    ServiceName = s.ServiceName,
                    Conclusion = s.Conclusion,
                    DoctorName = s.DoctorName,
                    Suggestion = s.Suggestion,
                    Status = s.Status,
                    ApproveTimeRaw = s.ApproveTimeRaw,
                    ApproveTime = s.ApproveTime,
                    PageNumber = s.PageNumber,
                    RowIndex = s.RowIndex,
                    IsCurrentCase = s.IsCurrentCase
                });
            }
            return copy;
        }

        public static ActiveCaseContext InspectActiveClsScreen(IntPtr hisHwnd, int pid, HistoryConfig cfg)
        {
            bool busy;
            return InspectActiveClsScreen(hisHwnd, pid, cfg, out busy);
        }

        public static ActiveCaseContext InspectActiveClsScreen(IntPtr hisHwnd, int pid, HistoryConfig cfg, out bool transientBusy)
        {
            transientBusy = false;
            if (hisHwnd == IntPtr.Zero || !Win32Helper.IsWindow(hisHwnd) || pid <= 0)
                return null;

            if (!Win32Helper.IsWindowResponsive(hisHwnd, 60))
            {
                transientBusy = true;
                return null;
            }

            // Fast Path: reuse cached HWNDs for this CLS window (~9 text reads, 0 EnumChildWindows, 0 ReadProcessMemory, 0 COM GetHisTabs!)
            CachedClsScreen cached = null;
            lock (_clsCacheLock)
            {
                _clsScreenCache.TryGetValue(hisHwnd, out cached);
            }

            if (cached != null)
            {
                bool cacheAlive =
                    cached.Pid == pid &&
                    cached.BtnBenhSuHwnd != IntPtr.Zero && Win32Helper.IsWindow(cached.BtnBenhSuHwnd) && Win32Helper.IsWindowVisible(cached.BtnBenhSuHwnd) &&
                    ((cached.EntryMaBnHwnd != IntPtr.Zero && Win32Helper.IsWindow(cached.EntryMaBnHwnd) && Win32Helper.IsWindowVisible(cached.EntryMaBnHwnd)) ||
                     (cached.CboSoPhieuHwnd != IntPtr.Zero && Win32Helper.IsWindow(cached.CboSoPhieuHwnd) && Win32Helper.IsWindowVisible(cached.CboSoPhieuHwnd))) &&
                    ((cached.PnlMoTaHwnd != IntPtr.Zero && Win32Helper.IsWindow(cached.PnlMoTaHwnd) && Win32Helper.IsWindowVisible(cached.PnlMoTaHwnd)) ||
                     (cached.PnlMoTaHwnd == IntPtr.Zero && cached.RichEditorHwnd != IntPtr.Zero && Win32Helper.IsWindow(cached.RichEditorHwnd) && Win32Helper.IsWindowVisible(cached.RichEditorHwnd)));

                if (cacheAlive)
                {
                    return BuildContextFromCached(hisHwnd, pid, cached, cfg, out transientBusy);
                }
                InvalidateClsScreenCache(hisHwnd);
            }

            List<ControlInfo> controls = Win32Helper.ScanWindowControls(hisHwnd, pid, 0, true);
            if (controls.Count == 0)
                return null;

            ControlInfo btnBenhSu = FindControlByName(controls, "btnBenhSu");
            if (btnBenhSu == null)
            {
                btnBenhSu = FindButtonByText(controls, "Bệnh sử");
            }
            if (btnBenhSu == null)
                return null;

            ControlInfo entryMaBn = FindControlByName(controls, "Entry");
            ControlInfo cboSoPhieu = FindControlByName(controls, "cboSoPhieu");
            if (entryMaBn == null && cboSoPhieu == null)
                return null;

            ControlInfo pnlMoTa = FindControlByName(controls, "pnlMoTa");
            ControlInfo richEditor = FindControlByName(controls, "richTextEntryControl1");
            ControlInfo txtKetLuan = FindControlByName(controls, "txtKetLuan");
            if (pnlMoTa == null && richEditor == null && txtKetLuan == null)
                return null;

            ControlInfo tabNav = FindControlByName(controls, "tabNav");
            string activeTabName = "";
            if (tabNav != null)
            {
                List<HisTabItem> tabs = Win32Helper.GetHisTabs(tabNav.Hwnd);
                for (int i = 0; i < tabs.Count; i++)
                {
                    if (tabs[i].IsActive)
                    {
                        activeTabName = (tabs[i].Name ?? "").Trim();
                        break;
                    }
                }
                if (activeTabName.IndexOf("BỆNH SỬ", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    activeTabName.IndexOf("DANH SÁCH", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    activeTabName.IndexOf("BÁO CÁO", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return null;
                }
            }

            ControlInfo lblHoTen = FindControlByName(controls, "lblEditHoTen");
            ControlInfo lblNamSinh = FindControlByName(controls, "lblEditNam");
            ControlInfo lblGioiTinh = FindControlByName(controls, "lblEditGioiTinh");
            ControlInfo lblDiaChi = FindControlByName(controls, "lblEditDiaChi");
            ControlInfo lbHeader = FindControlByName(controls, "lbHeader");
            ControlInfo txtDichVu = FindControlByName(controls, "txtDichVu");
            ControlInfo datApprove = FindControlByName(controls, "datNGAYKHOADULIEU");
            ControlInfo datRequest = FindControlByName(controls, "datNgayYeuCau");
            ControlInfo btnKhoa = FindControlByName(controls, "LOGT_btnKhoa");
            ControlInfo lblApprover = FindControlByName(controls, "lbTenNguoiKhoa");

            ControlInfo txtDichVuRich = FindChildRichEdit(controls, txtDichVu);
            ControlInfo txtKetLuanRich = FindChildRichEdit(controls, txtKetLuan);
            ControlInfo datApproveEdit = FindChildDateEdit(controls, datApprove);
            ControlInfo datRequestEdit = FindChildDateEdit(controls, datRequest);

            Win32Helper.RECT tmpPnlRect;
            float scale = Win32Helper.GetDpiScaleForWindow(hisHwnd);
            ComputePnlRect(hisHwnd, scale, pnlMoTa != null ? pnlMoTa.Rect : new Win32Helper.RECT(), pnlMoTa != null, richEditor != null ? richEditor.Rect : new Win32Helper.RECT(), richEditor != null, out tmpPnlRect);
            ControlInfo btnGhiNhan = FindGhiNhanButton(controls, tmpPnlRect, scale);
            ControlInfo btnZoom = FindZoomButton(controls, tmpPnlRect, scale);
            ControlInfo btnDiUng = FindHeaderRightAnchorButton(controls, tmpPnlRect, scale);
            int headerClearOffsetLogical = ComputeHeaderTextRightOffsetLogical(controls, tmpPnlRect, btnDiUng, scale);

            CachedClsScreen newCache = new CachedClsScreen
            {
                Pid = pid,
                TabNavHwnd = (tabNav != null) ? tabNav.Hwnd : IntPtr.Zero,
                ActiveTabName = activeTabName,
                BtnBenhSuHwnd = btnBenhSu.Hwnd,
                EntryMaBnHwnd = (entryMaBn != null) ? entryMaBn.Hwnd : IntPtr.Zero,
                CboSoPhieuHwnd = (cboSoPhieu != null) ? cboSoPhieu.Hwnd : IntPtr.Zero,
                LblHoTenHwnd = (lblHoTen != null) ? lblHoTen.Hwnd : IntPtr.Zero,
                LblNamSinhHwnd = (lblNamSinh != null) ? lblNamSinh.Hwnd : IntPtr.Zero,
                LblGioiTinhHwnd = (lblGioiTinh != null) ? lblGioiTinh.Hwnd : IntPtr.Zero,
                LblDiaChiHwnd = (lblDiaChi != null) ? lblDiaChi.Hwnd : IntPtr.Zero,
                LbHeaderHwnd = (lbHeader != null) ? lbHeader.Hwnd : IntPtr.Zero,
                TxtDichVuHwnd = (txtDichVu != null) ? txtDichVu.Hwnd : IntPtr.Zero,
                TxtDichVuRichHwnd = (txtDichVuRich != null) ? txtDichVuRich.Hwnd : IntPtr.Zero,
                TxtKetLuanHwnd = (txtKetLuan != null) ? txtKetLuan.Hwnd : IntPtr.Zero,
                TxtKetLuanRichHwnd = (txtKetLuanRich != null) ? txtKetLuanRich.Hwnd : IntPtr.Zero,
                DatApproveEditHwnd = (datApproveEdit != null) ? datApproveEdit.Hwnd : ((datApprove != null) ? datApprove.Hwnd : IntPtr.Zero),
                DatRequestEditHwnd = (datRequestEdit != null) ? datRequestEdit.Hwnd : ((datRequest != null) ? datRequest.Hwnd : IntPtr.Zero),
                BtnKhoaHwnd = (btnKhoa != null) ? btnKhoa.Hwnd : IntPtr.Zero,
                LblApproverHwnd = (lblApprover != null) ? lblApprover.Hwnd : IntPtr.Zero,
                PnlMoTaHwnd = (pnlMoTa != null) ? pnlMoTa.Hwnd : IntPtr.Zero,
                BtnGhiNhanHwnd = (btnGhiNhan != null) ? btnGhiNhan.Hwnd : IntPtr.Zero,
                BtnZoomHwnd = (btnZoom != null) ? btnZoom.Hwnd : IntPtr.Zero,
                BtnDiUngHwnd = (btnDiUng != null) ? btnDiUng.Hwnd : IntPtr.Zero,
                HeaderTextRightOffsetLogical = headerClearOffsetLogical,
                RichEditorHwnd = (richEditor != null) ? richEditor.Hwnd : IntPtr.Zero
            };

            lock (_clsCacheLock)
            {
                List<IntPtr> deadKeys = new List<IntPtr>();
                foreach (IntPtr k in _clsScreenCache.Keys)
                {
                    if (!Win32Helper.IsWindow(k)) deadKeys.Add(k);
                }
                for (int i = 0; i < deadKeys.Count; i++)
                    _clsScreenCache.Remove(deadKeys[i]);
                _clsScreenCache[hisHwnd] = newCache;
            }

            return BuildContextFromCached(hisHwnd, pid, newCache, cfg, out transientBusy);
        }

        private static ActiveCaseContext BuildContextFromCached(IntPtr hisHwnd, int pid, CachedClsScreen c, HistoryConfig cfg, out bool transientBusy)
        {
            transientBusy = false;
            string patientCode = (c.EntryMaBnHwnd != IntPtr.Zero) ? (Win32Helper.GetWindowTextFast(c.EntryMaBnHwnd) ?? "").Trim() : "";
            if (string.IsNullOrEmpty(patientCode))
                return null;

            string patientName = (c.LblHoTenHwnd != IntPtr.Zero) ? (Win32Helper.GetWindowTextFast(c.LblHoTenHwnd) ?? "").Trim() : "";
            if (c.LblHoTenHwnd != IntPtr.Zero && string.IsNullOrWhiteSpace(patientName))
            {
                transientBusy = true;
                return null;
            }

            string orderCode = (c.CboSoPhieuHwnd != IntPtr.Zero) ? (Win32Helper.GetWindowTextFast(c.CboSoPhieuHwnd) ?? "").Trim() : "";
            string serviceText = ReadRichOrContainerText(c.TxtDichVuRichHwnd, c.TxtDichVuHwnd);
            string headerText = (c.LbHeaderHwnd != IntPtr.Zero) ? (Win32Helper.GetWindowTextFast(c.LbHeaderHwnd) ?? "").Trim() : "";
            string conclusionText = ReadRichOrContainerText(c.TxtKetLuanRichHwnd, c.TxtKetLuanHwnd);
            string btnKhoaText = (c.BtnKhoaHwnd != IntPtr.Zero) ? (Win32Helper.GetWindowTextFast(c.BtnKhoaHwnd) ?? "").Trim() : "";
            string approverText = (c.LblApproverHwnd != IntPtr.Zero) ? (Win32Helper.GetWindowTextFast(c.LblApproverHwnd) ?? "").Trim() : "";
            bool isApproved = IsUnapproveText(btnKhoaText) || (c.BtnKhoaHwnd == IntPtr.Zero && !string.IsNullOrWhiteSpace(approverText));
            string approveDateText = (isApproved && c.DatApproveEditHwnd != IntPtr.Zero) ? (Win32Helper.GetWindowTextFast(c.DatApproveEditHwnd) ?? "").Trim() : "";
            string requestDateText = (c.DatRequestEditHwnd != IntPtr.Zero) ? (Win32Helper.GetWindowTextFast(c.DatRequestEditHwnd) ?? "").Trim() : "";

            ModalityGroup mod = ModalityClassifier.ClassifyScreen(headerText, serviceText);
            if (mod == ModalityGroup.Unknown && !string.IsNullOrEmpty(c.ActiveTabName))
                mod = ModalityClassifier.ClassifyScreen(c.ActiveTabName, serviceText);
            if (cfg != null && !ModalityClassifier.IsModalityEnabled(mod, cfg))
                return null;

            float scale = Win32Helper.GetDpiScaleForWindow(hisHwnd);
            Win32Helper.RECT hisRect = new Win32Helper.RECT();
            Win32Helper.GetWindowRect(hisHwnd, out hisRect);
            Rectangle hisBounds = hisRect.ToRectangle();
            Rectangle workArea = (hisBounds.Width > 0 && hisBounds.Height > 0)
                ? Screen.FromRectangle(hisBounds).WorkingArea
                : Rectangle.Empty;

            Win32Helper.RECT rawPnl = new Win32Helper.RECT();
            bool hasPnl = (c.PnlMoTaHwnd != IntPtr.Zero && Win32Helper.IsWindow(c.PnlMoTaHwnd) && Win32Helper.GetWindowRect(c.PnlMoTaHwnd, out rawPnl));
            Win32Helper.RECT rawRich = new Win32Helper.RECT();
            bool hasRich = (c.RichEditorHwnd != IntPtr.Zero && Win32Helper.IsWindow(c.RichEditorHwnd) && Win32Helper.GetWindowRect(c.RichEditorHwnd, out rawRich));

            Win32Helper.RECT pnlRect;
            ComputePnlRect(hisHwnd, scale, rawPnl, hasPnl, rawRich, hasRich, out pnlRect);

            Win32Helper.RECT ghiNhanRect = new Win32Helper.RECT();
            bool hasGhiNhan = (c.BtnGhiNhanHwnd != IntPtr.Zero && Win32Helper.IsWindow(c.BtnGhiNhanHwnd) && Win32Helper.IsWindowVisible(c.BtnGhiNhanHwnd) && Win32Helper.GetWindowRect(c.BtnGhiNhanHwnd, out ghiNhanRect));

            Win32Helper.RECT zoomRect = new Win32Helper.RECT();
            bool hasZoom = (c.BtnZoomHwnd != IntPtr.Zero && Win32Helper.IsWindow(c.BtnZoomHwnd) && Win32Helper.IsWindowVisible(c.BtnZoomHwnd) && Win32Helper.GetWindowRect(c.BtnZoomHwnd, out zoomRect));

            Win32Helper.RECT diUngRect = new Win32Helper.RECT();
            bool hasDiUng = (c.BtnDiUngHwnd != IntPtr.Zero && Win32Helper.IsWindow(c.BtnDiUngHwnd) && Win32Helper.IsWindowVisible(c.BtnDiUngHwnd) && Win32Helper.GetWindowRect(c.BtnDiUngHwnd, out diUngRect));

            int headerLeftClearRight = (c.HeaderTextRightOffsetLogical > 0)
                ? (pnlRect.Left + (int)Math.Round(c.HeaderTextRightOffsetLogical * scale))
                : 0;

            Win32Helper.RECT barRect;
            Win32Helper.RECT overlayRect;
            ComputeQuickHistoryLayout(
                hisRect,
                workArea,
                pnlRect,
                hasGhiNhan, ghiNhanRect,
                hasZoom, zoomRect,
                hasDiUng, diUngRect, headerLeftClearRight,
                hasRich, rawRich,
                scale,
                cfg,
                out barRect,
                out overlayRect);

            string rawBirth = (c.LblNamSinhHwnd != IntPtr.Zero) ? (Win32Helper.GetWindowTextFast(c.LblNamSinhHwnd) ?? "").Trim() : "";

            ActiveCaseContext ctx = new ActiveCaseContext();
            ctx.HisHwnd = hisHwnd;
            ctx.Pid = pid;
            ctx.TabNavHwnd = c.TabNavHwnd;
            ctx.ActiveTabName = c.ActiveTabName;
            ctx.BtnBenhSuHwnd = c.BtnBenhSuHwnd;
            ctx.PatientCode = patientCode;
            ctx.PatientName = patientName;
            ctx.PatientBirthYear = ModalityClassifier.ExtractBirthYear(rawBirth);
            ctx.PatientGender = (c.LblGioiTinhHwnd != IntPtr.Zero) ? (Win32Helper.GetWindowTextFast(c.LblGioiTinhHwnd) ?? "").Trim() : "";
            ctx.PatientAddress = (c.LblDiaChiHwnd != IntPtr.Zero) ? (Win32Helper.GetWindowTextFast(c.LblDiaChiHwnd) ?? "").Trim() : "";
            ctx.OrderCode = orderCode;
            ctx.HeaderText = headerText;
            ctx.ServiceName = serviceText;
            ctx.RequestDateText = requestDateText;
            ctx.IsApproved = isApproved;
            ctx.ApproveDateText = approveDateText;
            ctx.CurrentConclusion = conclusionText;
            ctx.Modality = mod;
            ctx.AnchorBarRect = barRect;
            ctx.OverlayCardRect = overlayRect;
            ctx.PnlMoTaRect = pnlRect;
            ctx.GhiNhanRect = ghiNhanRect;
            ctx.RichEditorRect = rawRich;

            // Anti-torn-read guard: discard snapshot if patient code or order code changed mid-read
            string postCode = (c.EntryMaBnHwnd != IntPtr.Zero) ? (Win32Helper.GetWindowTextFast(c.EntryMaBnHwnd) ?? "").Trim() : "";
            string postOrder = (c.CboSoPhieuHwnd != IntPtr.Zero) ? (Win32Helper.GetWindowTextFast(c.CboSoPhieuHwnd) ?? "").Trim() : "";
            if (!string.Equals(postCode, patientCode, StringComparison.Ordinal) ||
                !string.Equals(postOrder, orderCode, StringComparison.Ordinal))
            {
                transientBusy = true;
                return null;
            }
            return ctx;
        }

        public static void ComputeQuickHistoryLayout(
            Win32Helper.RECT hisRect,
            Rectangle workArea,
            Win32Helper.RECT pnlRect,
            bool hasGhiNhan, Win32Helper.RECT ghiNhanRect,
            bool hasZoom, Win32Helper.RECT zoomRect,
            bool hasDiUng, Win32Helper.RECT diUngRect, int headerLeftClearRight,
            bool hasRich, Win32Helper.RECT rawRich,
            float scale,
            HistoryConfig cfg,
            out Win32Helper.RECT barRect,
            out Win32Helper.RECT overlayRect)
        {
            float sc = (scale >= 0.75f && scale <= 4f) ? scale : 1f;
            int s2 = (int)Math.Round(2 * sc);
            int s3 = (int)Math.Round(3 * sc);
            int s4 = (int)Math.Round(4 * sc);
            int s6 = (int)Math.Round(6 * sc);
            int s8 = (int)Math.Round(8 * sc);
            int s22 = (int)Math.Round(22 * sc);
            int s24 = (int)Math.Round(24 * sc);
            int s25 = (int)Math.Round(25 * sc);
            int s28 = (int)Math.Round(28 * sc);
            int s60 = (int)Math.Round(60 * sc);
            int s80 = (int)Math.Round(80 * sc);
            int s84 = (int)Math.Round(84 * sc);
            int s120 = (int)Math.Round(120 * sc);
            int s125 = (int)Math.Round(125 * sc);
            int s126 = (int)Math.Round(126 * sc);
            int s132 = (int)Math.Round(132 * sc);
            int s136 = (int)Math.Round(136 * sc);
            int s186 = (int)Math.Round(186 * sc);
            int s220 = (int)Math.Round(220 * sc);
            int s230 = (int)Math.Round(230 * sc);
            int s290 = (int)Math.Round(290 * sc);
            int s390 = (int)Math.Round(390 * sc);
            int s420 = (int)Math.Round(420 * sc);
            int s520 = (int)Math.Round(520 * sc);
            int s760 = (int)Math.Round(760 * sc);

            Rectangle clampArea = Rectangle.Empty;
            if (workArea.Width > 0 && workArea.Height > 0)
            {
                clampArea = workArea;
            }
            else if (hisRect.Width > 0 && hisRect.Height > 0)
            {
                clampArea = new Rectangle(hisRect.Left, hisRect.Top, hisRect.Width, hisRect.Height);
            }

            bool hasCustomBarPos = (cfg != null && cfg.HasCustomBarPosition);
            bool hasCustomBarW = (cfg != null && cfg.BarCustomWidth > 0);
            int desiredBarW = hasCustomBarW ? (int)Math.Round(cfg.BarCustomWidth * sc) : s186;
            desiredBarW = Math.Max(s125, Math.Min(s520, desiredBarW));

            int bx, by, bw, bh;
            if (hasCustomBarPos)
            {
                bw = desiredBarW;
                bh = hasGhiNhan ? Math.Max(s22, Math.Min(s28, ghiNhanRect.Height)) : s25;
                bx = pnlRect.Right + (int)Math.Round(cfg.BarOffsetX * sc);
                by = pnlRect.Top + (int)Math.Round(cfg.BarOffsetY * sc);
            }
            else if (hasGhiNhan && (pnlRect.Right - ghiNhanRect.Right) >= s132)
            {
                // Ultrasound layout: empty strip to the right of Button23 ("Ghi nhận")
                bx = ghiNhanRect.Right + s8;
                int maxAvailW = Math.Max(s125, pnlRect.Right - bx - s6);
                bw = hasCustomBarW ? Math.Min(s520, desiredBarW) : Math.Min(s230, maxAvailW);
                if (bx + bw > pnlRect.Right - s6)
                    bx = Math.Max(pnlRect.Left + s6, pnlRect.Right - bw - s6);
                bh = Math.Max(s22, Math.Min(s28, ghiNhanRect.Height));
                by = ghiNhanRect.Top;
            }
            else
            {
                // X-Quang / CT / MRI layout (no "Ghi nhận" button inside pnlMoTa)
                bw = desiredBarW;
                bh = s24;
                int minHeaderLeft = Math.Max(pnlRect.Left + s120, headerLeftClearRight > 0 ? headerLeftClearRight + s8 : 0);

                if (hasZoom && (zoomRect.Top - pnlRect.Top) >= bh + s4)
                {
                    // Slot 1: empty top strip strictly above btnZoom
                    bx = pnlRect.Right - bw - s6;
                    by = pnlRect.Top + s2;
                }
                else if (hasDiUng && (diUngRect.Left - s8 - bw) >= minHeaderLeft)
                {
                    // Slot 2: dark header strip immediately to the left of "Dị ứng"
                    bx = diUngRect.Left - bw - s8;
                    by = pnlRect.Top - bh - s3;
                }
                else if (hasZoom)
                {
                    // Slot 3: directly below btnZoom (clear of Mẫu kết quả combo arrow & Zoom)
                    bx = pnlRect.Right - bw - s6;
                    by = zoomRect.Bottom + s2;
                }
                else
                {
                    // Slot 4: compact fallback at top-right of pnlMoTa
                    bx = pnlRect.Right - bw - s6;
                    by = pnlRect.Top + s3;
                }
            }

            if (clampArea.Width > 0 && clampArea.Height > 0)
            {
                if (bw > clampArea.Width - s8) bw = Math.Max(s125, clampArea.Width - s8);
                int minBx = clampArea.Left + s4;
                int maxBx = Math.Max(minBx, clampArea.Right - bw - s4);
                int minBy = clampArea.Top + s4;
                int maxBy = Math.Max(minBy, clampArea.Bottom - bh - s4);
                if (bx < minBx) bx = minBx;
                if (bx > maxBx) bx = maxBx;
                if (by < minBy) by = minBy;
                if (by > maxBy) by = maxBy;
            }

            barRect = new Win32Helper.RECT
            {
                Left = bx,
                Top = by,
                Right = bx + bw,
                Bottom = by + bh
            };

            bool hasCustomOverlayPos = (cfg != null && cfg.HasCustomOverlayPosition);
            bool hasCustomOverlayW = (cfg != null && cfg.OverlayCustomWidth > 0);
            bool hasCustomOverlayH = (cfg != null && cfg.OverlayCustomHeight > 0);

            int cardWidth = hasCustomOverlayW
                ? Math.Max(s220, Math.Min(s760, (int)Math.Round(cfg.OverlayCustomWidth * sc)))
                : Math.Min(s390, Math.Max(s290, pnlRect.Width * 2 / 5));

            int cardHeight = hasCustomOverlayH
                ? Math.Max(s80, Math.Min(s420, (int)Math.Round(cfg.OverlayCustomHeight * sc)))
                : s126;

            int cardLeft, cardTop;
            if (hasCustomOverlayPos)
            {
                cardLeft = pnlRect.Right + (int)Math.Round(cfg.OverlayOffsetX * sc);
                cardTop = pnlRect.Top + (int)Math.Round(cfg.OverlayOffsetY * sc);
            }
            else
            {
                int cardRight = hasCustomBarPos ? barRect.Right : (pnlRect.Right - s6);
                cardLeft = cardRight - cardWidth;
                cardTop = barRect.Bottom + s4;

                if (!hasGhiNhan && hasZoom && !hasCustomBarPos)
                {
                    if (cardTop < zoomRect.Bottom + s4)
                        cardTop = zoomRect.Bottom + s4;
                }

                if (!hasCustomOverlayH && hasRich && rawRich.Top > cardTop + s60)
                {
                    int maxBottom = rawRich.Top - s4;
                    cardHeight = Math.Max(s84, Math.Min(s136, maxBottom - cardTop));
                }

                if (clampArea.Height > 0 && (cardTop + cardHeight) > (clampArea.Bottom - s4))
                {
                    int flippedTop = barRect.Top - cardHeight - s4;
                    if (flippedTop >= clampArea.Top + s4)
                        cardTop = flippedTop;
                }
            }

            if (clampArea.Width > 0 && clampArea.Height > 0)
            {
                if (cardWidth > clampArea.Width - s8) cardWidth = Math.Max(s220, clampArea.Width - s8);
                if (cardHeight > clampArea.Height - s8) cardHeight = Math.Max(s80, clampArea.Height - s8);
                int minCx = clampArea.Left + s4;
                int maxCx = Math.Max(minCx, clampArea.Right - cardWidth - s4);
                int minCy = clampArea.Top + s4;
                int maxCy = Math.Max(minCy, clampArea.Bottom - cardHeight - s4);
                if (cardLeft < minCx) cardLeft = minCx;
                if (cardLeft > maxCx) cardLeft = maxCx;
                if (cardTop < minCy) cardTop = minCy;
                if (cardTop > maxCy) cardTop = maxCy;
            }

            overlayRect = new Win32Helper.RECT
            {
                Left = cardLeft,
                Top = cardTop,
                Right = cardLeft + cardWidth,
                Bottom = cardTop + cardHeight
            };
        }

        private static void ComputePnlRect(IntPtr hisHwnd, float scale, Win32Helper.RECT rawPnl, bool hasPnl, Win32Helper.RECT rawRich, bool hasRich, out Win32Helper.RECT pnlRect)
        {
            int s8 = (int)Math.Round(8 * scale);
            int s50 = (int)Math.Round(50 * scale);
            int s60 = (int)Math.Round(60 * scale);
            int s120 = (int)Math.Round(120 * scale);
            int s130 = (int)Math.Round(130 * scale);
            int s165 = (int)Math.Round(165 * scale);
            int s200 = (int)Math.Round(200 * scale);

            if (hasPnl && rawPnl.Width > s200)
            {
                pnlRect = rawPnl;
            }
            else if (hasRich && rawRich.Width > s200)
            {
                pnlRect = new Win32Helper.RECT
                {
                    Left = rawRich.Left,
                    Top = Math.Max(s120, rawRich.Top - s165),
                    Right = rawRich.Right + s60,
                    Bottom = rawRich.Bottom
                };
            }
            else
            {
                Win32Helper.RECT hisRc;
                Win32Helper.GetWindowRect(hisHwnd, out hisRc);
                pnlRect = new Win32Helper.RECT
                {
                    Left = hisRc.Left + hisRc.Width / 3,
                    Top = hisRc.Top + s130,
                    Right = hisRc.Right - s8,
                    Bottom = hisRc.Bottom - s50
                };
            }
        }

        private static ControlInfo FindGhiNhanButton(List<ControlInfo> controls, Win32Helper.RECT pnlRect, float scale)
        {
            int s10 = (int)Math.Round(10 * scale);
            int s80 = (int)Math.Round(80 * scale);
            for (int i = 0; i < controls.Count; i++)
            {
                ControlInfo c = controls[i];
                if (c.ClassName.IndexOf("BUTTON", StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                if (c.Rect.Left < pnlRect.Left - s10 || c.Rect.Right > pnlRect.Right + s10 ||
                    c.Rect.Top < pnlRect.Top - s10 || c.Rect.Top > pnlRect.Top + s80)
                    continue;
                if (string.Equals(c.ControlName, "Button23", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals((c.Text ?? "").Trim(), "Ghi nhận", StringComparison.OrdinalIgnoreCase))
                {
                    return c;
                }
            }
            return null;
        }

        private static ControlInfo FindZoomButton(List<ControlInfo> controls, Win32Helper.RECT pnlRect, float scale)
        {
            int s10 = (int)Math.Round(10 * scale);
            int s160 = (int)Math.Round(160 * scale);
            for (int i = 0; i < controls.Count; i++)
            {
                ControlInfo c = controls[i];
                if (!c.Visible || c.ClassName.IndexOf("BUTTON", StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                if (c.Rect.Width <= 0 || c.Rect.Height <= 0)
                    continue;
                if (c.Rect.Left < pnlRect.Left - s10 || c.Rect.Right > pnlRect.Right + s10 ||
                    c.Rect.Top < pnlRect.Top - s10 || c.Rect.Top > pnlRect.Top + s160)
                    continue;
                string tx = ModalityClassifier.NormalizeText(c.Text);
                if (string.Equals(c.ControlName, "btnZoom", StringComparison.OrdinalIgnoreCase) || tx == "zoom")
                {
                    return c;
                }
            }
            return null;
        }

        private static ControlInfo FindHeaderRightAnchorButton(List<ControlInfo> controls, Win32Helper.RECT pnlRect, float scale)
        {
            int s6 = (int)Math.Round(6 * scale);
            int s60 = (int)Math.Round(60 * scale);
            int midX = pnlRect.Left + pnlRect.Width / 2;
            ControlInfo leftmost = null;

            for (int i = 0; i < controls.Count; i++)
            {
                ControlInfo c = controls[i];
                if (!c.Visible || c.ClassName.IndexOf("BUTTON", StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                if (c.Rect.Width <= 0 || c.Rect.Height <= 0)
                    continue;
                if (c.Rect.Left < midX || c.Rect.Top < pnlRect.Top - s60 || c.Rect.Top > pnlRect.Top + s6)
                    continue;
                string tx = ModalityClassifier.NormalizeText(c.Text);
                if (tx.IndexOf("di ung", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    if (leftmost == null || c.Rect.Left < leftmost.Rect.Left)
                        leftmost = c;
                }
            }
            return leftmost;
        }

        private static int ComputeHeaderTextRightOffsetLogical(List<ControlInfo> controls, Win32Helper.RECT pnlRect, ControlInfo btnDiUng, float scale)
        {
            if (btnDiUng == null || scale <= 0.1f) return 0;
            int s34 = (int)Math.Round(34 * scale);
            int maxRight = 0;
            for (int i = 0; i < controls.Count; i++)
            {
                ControlInfo c = controls[i];
                if (!c.Visible || c.Hwnd == btnDiUng.Hwnd) continue;
                if (string.IsNullOrWhiteSpace(c.Text)) continue;
                if (c.Rect.Width <= 0 || c.Rect.Height <= 0) continue;
                if (c.Rect.Bottom <= pnlRect.Top - s34 || c.Rect.Top >= pnlRect.Top) continue;
                if (c.Rect.Right > btnDiUng.Rect.Left) continue;
                if (c.Rect.Left < pnlRect.Left) continue;
                if (c.Rect.Right > maxRight)
                    maxRight = c.Rect.Right;
            }
            if (maxRight <= pnlRect.Left) return 0;
            return (int)Math.Round((maxRight - pnlRect.Left) / scale);
        }

        private static ControlInfo FindChildRichEdit(List<ControlInfo> controls, ControlInfo container)
        {
            if (container == null) return null;
            for (int i = 0; i < controls.Count; i++)
            {
                ControlInfo c = controls[i];
                if (c.ParentHwnd == container.Hwnd &&
                    c.ClassName.IndexOf("RICHEDIT", StringComparison.OrdinalIgnoreCase) >= 0)
                    return c;
            }
            return null;
        }

        private static ControlInfo FindChildDateEdit(List<ControlInfo> controls, ControlInfo container)
        {
            if (container == null) return null;
            for (int i = 0; i < controls.Count; i++)
            {
                ControlInfo c = controls[i];
                if (c.ParentHwnd == container.Hwnd &&
                    (string.Equals(c.ControlName, "dateEntry", StringComparison.OrdinalIgnoreCase) ||
                     c.ClassName.IndexOf("EDIT", StringComparison.OrdinalIgnoreCase) >= 0))
                    return c;
            }
            return null;
        }

        private static string ReadRichOrContainerText(IntPtr richHwnd, IntPtr containerHwnd)
        {
            if (richHwnd != IntPtr.Zero && Win32Helper.IsWindow(richHwnd))
            {
                string t = (Win32Helper.GetWindowTextFast(richHwnd) ?? "").Trim();
                if (!string.IsNullOrEmpty(t)) return t;
            }
            if (containerHwnd != IntPtr.Zero && Win32Helper.IsWindow(containerHwnd))
                return (Win32Helper.GetWindowTextFast(containerHwnd) ?? "").Trim();
            return "";
        }

        public static BenhSuControls FindBenhSuControls(IntPtr hisHwnd, int pid)
        {
            BenhSuControls res = new BenhSuControls();
            if (hisHwnd == IntPtr.Zero || !Win32Helper.IsWindow(hisHwnd))
                return res;

            List<ControlInfo> all = Win32Helper.ScanWindowControls(hisHwnd, pid, 0, false);
            ControlInfo tabNav = FindControlByName(all, "tabNav");
            if (tabNav == null) return res;

            ControlInfo benhSuPage = null;
            for (int i = 0; i < all.Count; i++)
            {
                ControlInfo c = all[i];
                if (c.ParentHwnd == tabNav.Hwnd &&
                    (c.Text ?? "").IndexOf("BỆNH SỬ", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    benhSuPage = c;
                    break;
                }
            }
            if (benhSuPage == null) return res;
            res.PageHwnd = benhSuPage.Hwnd;

            HashSet<IntPtr> descendants = new HashSet<IntPtr>();
            descendants.Add(benhSuPage.Hwnd);
            bool added = true;
            while (added)
            {
                added = false;
                for (int i = 0; i < all.Count; i++)
                {
                    ControlInfo c = all[i];
                    if (descendants.Contains(c.ParentHwnd) && descendants.Add(c.Hwnd))
                        added = true;
                }
            }

            for (int i = 0; i < all.Count; i++)
            {
                ControlInfo c = all[i];
                if (!descendants.Contains(c.Hwnd)) continue;
                string nm = (c.ControlName ?? "").Trim();
                if (string.Equals(nm, "txtMaYTe", StringComparison.OrdinalIgnoreCase))
                {
                    res.TxtMaYTeHwnd = c.Hwnd;
                    res.TxtMaYTeRect = c.Rect;
                }
                else if (string.Equals(nm, "lblEditHoTen", StringComparison.OrdinalIgnoreCase))
                {
                    res.LblHoTenHwnd = c.Hwnd;
                }
                else if (string.Equals(nm, "lblEditGioiTinh", StringComparison.OrdinalIgnoreCase))
                {
                    res.LblGioiTinhHwnd = c.Hwnd;
                }
                else if (string.Equals(nm, "lblEditNam", StringComparison.OrdinalIgnoreCase))
                {
                    res.LblNamSinhHwnd = c.Hwnd;
                }
                else if (string.Equals(nm, "lblEditDiaChi", StringComparison.OrdinalIgnoreCase))
                {
                    res.LblDiaChiHwnd = c.Hwnd;
                }
                else if (string.Equals(nm, "rlstTab", StringComparison.OrdinalIgnoreCase))
                {
                    res.RlstTabHwnd = c.Hwnd;
                }
                else if (string.Equals(nm, "btnCDHA", StringComparison.OrdinalIgnoreCase))
                {
                    res.BtnCdhaHwnd = c.Hwnd;
                }
                else if (string.Equals(nm, "btnRefresh", StringComparison.OrdinalIgnoreCase))
                {
                    res.BtnRefreshHwnd = c.Hwnd;
                }
                else if (string.Equals(nm, "lstCDHA", StringComparison.OrdinalIgnoreCase))
                {
                    res.LstCdhaHwnd = c.Hwnd;
                }
                else if (string.Equals(nm, "LabelttrCDHA", StringComparison.OrdinalIgnoreCase))
                {
                    res.LblCountHwnd = c.Hwnd;
                }
                else if (string.Equals(nm, "numcdha", StringComparison.OrdinalIgnoreCase))
                {
                    res.LblPageNumHwnd = c.Hwnd;
                }
                else if (string.Equals(nm, "btnFirstCDHA", StringComparison.OrdinalIgnoreCase))
                {
                    res.BtnFirstHwnd = c.Hwnd;
                }
                else if (string.Equals(nm, "btnNextCDHA", StringComparison.OrdinalIgnoreCase))
                {
                    res.BtnNextHwnd = c.Hwnd;
                }
            }

            return res;
        }

        public static List<CdhaRecord> ReadLstCdhaViaMsaa(IntPtr lstCdhaHwnd, int pageNumber)
        {
            List<CdhaRecord> records = new List<CdhaRecord>();
            if (lstCdhaHwnd == IntPtr.Zero || !Win32Helper.IsWindow(lstCdhaHwnd) || !Win32Helper.IsWindowResponsive(lstCdhaHwnd, 100))
                return records;

            object obj = null;
            IAccessible dataPanel = null;
            try
            {
                Guid iid = Win32Helper.IID_IAccessible;
                if (Win32Helper.AccessibleObjectFromWindow(lstCdhaHwnd, Win32Helper.OBJID_CLIENT, ref iid, out obj) != 0 || !(obj is IAccessible))
                    return records;

                IAccessible mainView = (IAccessible)obj;
                dataPanel = GetDataPanel(mainView);
                if (dataPanel == null) return records;

                int rowCount = 0;
                try { rowCount = dataPanel.accChildCount; } catch { rowCount = 0; }

                string curReqDateRaw = "";
                DateTime? curReqDate = null;
                string curGroup = "";

                for (int i = 1; i <= rowCount; i++)
                {
                    object rowObj = null;
                    try
                    {
                        try { rowObj = dataPanel.get_accChild(i); } catch { rowObj = null; }
                        IAccessible row = rowObj as IAccessible;
                        if (row == null) continue;

                        int cellCount = 0;
                        try { cellCount = row.accChildCount; } catch { cellCount = 0; }

                        string rowVal = "";
                        try { rowVal = row.get_accValue(0) ?? ""; } catch { rowVal = ""; }

                        // Group header rows
                        if (cellCount <= 2 ||
                            rowVal.StartsWith("NGAYYEUCAU_SORT:", StringComparison.OrdinalIgnoreCase) ||
                            rowVal.StartsWith("TENNHOMDICHVU:", StringComparison.OrdinalIgnoreCase))
                        {
                            if (rowVal.StartsWith("NGAYYEUCAU_SORT:", StringComparison.OrdinalIgnoreCase))
                            {
                                curReqDateRaw = rowVal.Substring("NGAYYEUCAU_SORT:".Length).Trim();
                                curReqDate = ModalityClassifier.TryParseHisDate(curReqDateRaw);
                            }
                            else if (rowVal.StartsWith("TENNHOMDICHVU:", StringComparison.OrdinalIgnoreCase))
                            {
                                curGroup = rowVal.Substring("TENNHOMDICHVU:".Length).Trim();
                            }
                            continue;
                        }

                        // Data row (8 cells: 1=STT, 2=Nội dung, 3=Kết luận, 4=Bác sĩ, 5=Đề nghị, 6=Trạng thái, 7=Thời gian duyệt, 8=Xem phiếu)
                        string cService = SafeCellValue(row, 2);
                        string cConclusion = SafeCellValue(row, 3);
                        string cDoctor = SafeCellValue(row, 4);
                        string cSuggestion = SafeCellValue(row, 5);
                        string cStatus = SafeCellValue(row, 6);
                        string cApprove = SafeCellValue(row, 7);

                        if (string.IsNullOrWhiteSpace(cService) && string.IsNullOrWhiteSpace(cConclusion))
                            continue;

                        CdhaRecord rec = new CdhaRecord();
                        rec.RequestDateRaw = curReqDateRaw;
                        rec.RequestDate = curReqDate;
                        rec.GroupName = curGroup;
                        rec.ServiceName = (cService ?? "").Trim();
                        rec.Conclusion = (cConclusion ?? "").Trim();
                        rec.DoctorName = (cDoctor ?? "").Trim();
                        rec.Suggestion = (cSuggestion ?? "").Trim();
                        rec.Status = (cStatus ?? "").Trim();
                        rec.ApproveTimeRaw = (cApprove ?? "").Trim();
                        rec.ApproveTime = ModalityClassifier.TryParseHisDate(rec.ApproveTimeRaw);
                        rec.Modality = ModalityClassifier.ClassifyHistoryRow(curGroup, rec.ServiceName);
                        rec.SubOrganKey = ModalityClassifier.ExtractSubOrganKey(rec.ServiceName);
                        rec.PageNumber = pageNumber;
                        rec.RowIndex = i;
                        records.Add(rec);
                    }
                    finally
                    {
                        Win32Helper.SafeReleaseCom(rowObj);
                    }
                }
            }
            catch
            {
            }
            finally
            {
                Win32Helper.SafeReleaseCom(dataPanel);
                Win32Helper.SafeReleaseCom(obj);
            }
            return records;
        }

        private static IAccessible GetDataPanel(IAccessible mainView)
        {
            if (mainView == null) return null;
            int cnt = 0;
            try { cnt = mainView.accChildCount; } catch { cnt = 0; }
            for (int i = 1; i <= cnt; i++)
            {
                object chObj = null;
                bool keep = false;
                try
                {
                    chObj = mainView.get_accChild(i);
                    IAccessible ch = chObj as IAccessible;
                    if (ch == null) continue;
                    string nm = "";
                    try { nm = ch.get_accName(0) ?? ""; } catch { }
                    if (string.Equals(nm, "Data Panel", StringComparison.OrdinalIgnoreCase))
                    {
                        keep = true;
                        return ch;
                    }
                }
                catch { }
                finally
                {
                    if (!keep) Win32Helper.SafeReleaseCom(chObj);
                }
            }
            object ch2Obj = null;
            bool keep2 = false;
            try
            {
                if (cnt >= 2)
                {
                    ch2Obj = mainView.get_accChild(2);
                    IAccessible ch2 = ch2Obj as IAccessible;
                    if (ch2 != null)
                    {
                        keep2 = true;
                        return ch2;
                    }
                }
            }
            catch { }
            finally
            {
                if (!keep2) Win32Helper.SafeReleaseCom(ch2Obj);
            }
            return null;
        }

        private static string SafeCellValue(IAccessible row, int cellIndex1Based)
        {
            object cellObj = null;
            try
            {
                cellObj = row.get_accChild(cellIndex1Based);
                IAccessible cell = cellObj as IAccessible;
                if (cell != null)
                {
                    string v = cell.get_accValue(0);
                    return v ?? "";
                }
            }
            catch { }
            finally
            {
                Win32Helper.SafeReleaseCom(cellObj);
            }
            return "";
        }

        public static BenhSuControls FindBenhSuControlsCached(IntPtr hisHwnd, int pid)
        {
            if (hisHwnd == IntPtr.Zero || !Win32Helper.IsWindow(hisHwnd))
                return new BenhSuControls();

            BenhSuControls cached = null;
            lock (_benhSuCacheLock)
            {
                _benhSuCache.TryGetValue(hisHwnd, out cached);
            }

            if (cached != null &&
                cached.HasCdhaGrid &&
                Win32Helper.IsWindow(cached.PageHwnd) &&
                Win32Helper.IsWindow(cached.TxtMaYTeHwnd) &&
                Win32Helper.IsWindow(cached.BtnCdhaHwnd) &&
                Win32Helper.IsWindow(cached.LstCdhaHwnd) &&
                (cached.LblHoTenHwnd == IntPtr.Zero || Win32Helper.IsWindow(cached.LblHoTenHwnd)) &&
                (cached.LblCountHwnd == IntPtr.Zero || Win32Helper.IsWindow(cached.LblCountHwnd)) &&
                (cached.LblPageNumHwnd == IntPtr.Zero || Win32Helper.IsWindow(cached.LblPageNumHwnd)) &&
                Win32Helper.GetWindowPid(cached.PageHwnd) == pid)
            {
                Win32Helper.GetWindowRect(cached.TxtMaYTeHwnd, out cached.TxtMaYTeRect);
                return cached;
            }

            BenhSuControls fresh = FindBenhSuControls(hisHwnd, pid);
            if (fresh.HasCdhaGrid)
            {
                lock (_benhSuCacheLock)
                {
                    List<IntPtr> dead = new List<IntPtr>();
                    foreach (IntPtr k in _benhSuCache.Keys)
                    {
                        if (!Win32Helper.IsWindow(k)) dead.Add(k);
                    }
                    for (int i = 0; i < dead.Count; i++)
                        _benhSuCache.Remove(dead[i]);
                    _benhSuCache[hisHwnd] = fresh;
                }
            }
            return fresh;
        }

        public static int GetMsaaDataRowCount(IntPtr lstCdhaHwnd)
        {
            int count;
            string firstSig;
            GetMsaaRowCountAndFirstSig(lstCdhaHwnd, out count, out firstSig);
            return count;
        }

        public static void GetMsaaRowCountAndFirstSig(IntPtr lstCdhaHwnd, out int rowCount, out string firstSig)
        {
            bool hasApproved;
            GetMsaaGridSignature(lstCdhaHwnd, out rowCount, out firstSig, out hasApproved);
        }

        public static void GetMsaaGridSignature(IntPtr lstCdhaHwnd, out int rowCount, out string gridSig, out bool hasApprovedSig)
        {
            rowCount = -1;
            gridSig = "";
            hasApprovedSig = false;
            if (lstCdhaHwnd == IntPtr.Zero || !Win32Helper.IsWindow(lstCdhaHwnd) || !Win32Helper.IsWindowResponsive(lstCdhaHwnd, 80))
                return;

            object obj = null;
            IAccessible dp = null;
            try
            {
                Guid iid = Win32Helper.IID_IAccessible;
                if (Win32Helper.AccessibleObjectFromWindow(lstCdhaHwnd, Win32Helper.OBJID_CLIENT, ref iid, out obj) != 0 || !(obj is IAccessible))
                    return;
                dp = GetDataPanel((IAccessible)obj);
                if (dp == null) return;
                int cnt = dp.accChildCount;
                rowCount = cnt;

                System.Text.StringBuilder sb = new System.Text.StringBuilder();
                int scanMax = Math.Min(cnt, 12);
                int dataRowsSeen = 0;
                for (int i = 1; i <= scanMax && dataRowsSeen < 5; i++)
                {
                    object rowObj = null;
                    try
                    {
                        rowObj = dp.get_accChild(i);
                        IAccessible row = rowObj as IAccessible;
                        if (row == null) continue;
                        int cc = 0;
                        try { cc = row.accChildCount; } catch { cc = 0; }
                        if (cc <= 2)
                        {
                            string rowVal = "";
                            try { rowVal = row.get_accValue(0) ?? ""; } catch { rowVal = ""; }
                            if (rowVal.StartsWith("NGAYYEUCAU_SORT:", StringComparison.OrdinalIgnoreCase))
                            {
                                sb.Append("H:");
                                sb.Append(rowVal.Trim());
                                sb.Append(";");
                            }
                            continue;
                        }
                        string svc = (SafeCellValue(row, 2) ?? "").Trim();
                        string concl = (SafeCellValue(row, 3) ?? "").Trim();
                        string doc = (SafeCellValue(row, 4) ?? "").Trim();
                        string app = (SafeCellValue(row, 7) ?? "").Trim();
                        string shortConcl = concl.Length > 40 ? concl.Substring(0, 40) : concl;
                        if (!string.IsNullOrWhiteSpace(app) || !string.IsNullOrWhiteSpace(concl) || !string.IsNullOrWhiteSpace(doc))
                        {
                            hasApprovedSig = true;
                        }
                        if (!string.IsNullOrWhiteSpace(svc) || !string.IsNullOrWhiteSpace(app) || !string.IsNullOrWhiteSpace(doc) || !string.IsNullOrWhiteSpace(shortConcl))
                        {
                            sb.Append(svc);
                            sb.Append("|");
                            sb.Append(app);
                            sb.Append("|");
                            sb.Append(doc);
                            sb.Append("|");
                            sb.Append(shortConcl);
                            sb.Append(";");
                            dataRowsSeen++;
                        }
                    }
                    catch { }
                    finally
                    {
                        Win32Helper.SafeReleaseCom(rowObj);
                    }
                }
                gridSig = sb.ToString();
            }
            catch
            {
                rowCount = -1;
            }
            finally
            {
                Win32Helper.SafeReleaseCom(dp);
                Win32Helper.SafeReleaseCom(obj);
            }
        }

        private static void ParsePageInfo(string pageText, out int curPage, out int totalPages)
        {
            curPage = 1;
            totalPages = 1;
            if (string.IsNullOrEmpty(pageText)) return;
            string[] parts = pageText.Trim().Split('/');
            if (parts.Length >= 2)
            {
                int a, b;
                if (int.TryParse(parts[0].Trim(), out a) && int.TryParse(parts[1].Trim(), out b) && b >= 1)
                {
                    curPage = a;
                    totalPages = b;
                }
            }
        }

        private static Task<T> RunOnStaAsync<T>(Func<T> work)
        {
            TaskCompletionSource<T> tcs = new TaskCompletionSource<T>();
            Thread t = new Thread(delegate()
            {
                try
                {
                    tcs.SetResult(work());
                }
                catch (OperationCanceledException oce)
                {
                    tcs.SetCanceled();
                    if (oce == null) { }
                }
                catch (Exception ex)
                {
                    tcs.SetException(ex);
                }
            });
            t.IsBackground = true;
            t.Name = "CdhaStaWorker";
            try { t.SetApartmentState(ApartmentState.STA); } catch { }
            t.Start();
            return tcs.Task;
        }

        public async Task<HistoryFetchResult> FetchHistoryAsync(ActiveCaseContext ctx, bool forceRefresh, CancellationToken ct)
        {
            HistoryFetchResult result = new HistoryFetchResult();
            if (ctx == null || string.IsNullOrEmpty(ctx.PatientCode))
            {
                result.StatusMessage = "Chưa có mã bệnh nhân";
                return result;
            }

            result.PatientCode = ctx.PatientCode;

            if (!forceRefresh)
            {
                List<CdhaRecord> cached;
                if (TryGetCachedForContext(ctx, out cached))
                {
                    result.Success = true;
                    result.FromCache = true;
                    result.Records = cached;
                    result.StatusMessage = "Đã lấy từ bộ nhớ đệm";
                    return result;
                }
            }

            SemaphoreSlim pidLock = GetPidLock(ctx.Pid);
            await pidLock.WaitAsync(ct).ConfigureAwait(false);
            System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                return await RunOnStaAsync<HistoryFetchResult>(delegate()
                {
                ct.ThrowIfCancellationRequested();

                if (!forceRefresh)
                {
                    List<CdhaRecord> cached;
                    if (TryGetCachedForContext(ctx, out cached))
                    {
                        result.Success = true;
                        result.FromCache = true;
                        result.Records = cached;
                        result.StatusMessage = "Đã lấy từ bộ nhớ đệm";
                        return result;
                    }
                }

                BenhSuControls bs = FindBenhSuControlsCached(ctx.HisHwnd, ctx.Pid);
                if (!bs.HasTabControls)
                {
                    if (!_config.AutoBootstrapBenhSuTab)
                    {
                        result.StatusMessage = "Chưa mở tab Bệnh sử";
                        return result;
                    }

                    Log("Chưa mở tab Bệnh sử — tự mở 1 lần rồi quay lại '" + ctx.ActiveTabName + "'...");
                    result.UsedBootstrapFallback = true;
                    bool bootOk = BootstrapBenhSuTab(ctx, out bs, ct);
                    if (!bootOk)
                    {
                        result.StatusMessage = "Không mở được tab Bệnh sử";
                        return result;
                    }
                    lock (_benhSuCacheLock) { _benhSuCache[ctx.HisHwnd] = bs; }
                }
                else if (!bs.HasCdhaGrid)
                {
                    Log("Đang khởi tạo bảng CĐHA 1 lần duy nhất...");
                    result.UsedBootstrapFallback = true;
                    MaterializeCdhaGridOnce(ctx, ref bs, ct);
                    if (!bs.HasCdhaGrid)
                    {
                        result.StatusMessage = "Không khởi tạo được bảng CĐHA";
                        return result;
                    }
                    lock (_benhSuCacheLock) { _benhSuCache[ctx.HisHwnd] = bs; }
                }

                // 4-Layer patient identity check before trusting already-loaded hidden tab
                bool alreadyMatches = IsBenhSuConfirmedForContext(bs, ctx);

                if (!alreadyMatches)
                {
                    bool silentOk = ReloadHiddenBenhSuSilently(ctx, bs, ct);
                    if (!silentOk)
                    {
                        Log("Tải ngầm chưa xác nhận được đúng Mã y tế " + ctx.PatientCode + " — giữ nguyên tab hiện tại (bấm ↻ để thử lại).");
                        result.Success = false;
                        result.StatusMessage = "Tải ngầm chưa xác nhận được Mã y tế — bấm ↻ để thử lại";
                        return result;
                    }
                }

                // Ensure CDHA/TDCN sub-tab is selected (works silently because lstCDHA HWND already exists!)
                EnsureCdhaSubTab(bs, ct);

                int curPage, totalPages;
                string pageTxt = (bs.LblPageNumHwnd != IntPtr.Zero) ? Win32Helper.GetWindowTextFast(bs.LblPageNumHwnd) : "1/1";
                ParsePageInfo(pageTxt, out curPage, out totalPages);
                if (curPage > 1 && bs.BtnFirstHwnd != IntPtr.Zero && Win32Helper.IsWindowEnabled(bs.BtnFirstHwnd))
                {
                    Win32Helper.ClickControlAsync(bs.BtnFirstHwnd);
                    WaitForPageChange(bs, curPage, 1200, ct);
                    curPage = 1;
                }

                List<CdhaRecord> all = ReadLstCdhaViaMsaa(bs.LstCdhaHwnd, 1);
                int pagesLoaded = 1;

                // If Page 1 has no strict match for active modality/subtype and more pages exist, peek up to 2 extra pages
                bool hasPrimary = HasPrimaryMatch(all, ctx);
                int maxPeek = Math.Min(totalPages, 3);
                int p = 2;
                while (!hasPrimary && p <= maxPeek && bs.BtnNextHwnd != IntPtr.Zero && Win32Helper.IsWindowEnabled(bs.BtnNextHwnd))
                {
                    ct.ThrowIfCancellationRequested();
                    string beforePg = (bs.LblPageNumHwnd != IntPtr.Zero) ? Win32Helper.GetWindowTextFast(bs.LblPageNumHwnd) : "";
                    Win32Helper.ClickControlAsync(bs.BtnNextHwnd);
                    WaitForPageTextChange(bs, beforePg, 1500, ct);
                    List<CdhaRecord> pageRecs = ReadLstCdhaViaMsaa(bs.LstCdhaHwnd, p);
                    all.AddRange(pageRecs);
                    pagesLoaded = p;
                    hasPrimary = HasPrimaryMatch(all, ctx);
                    p++;
                }

                // Reset back to page 1 if we paged forward
                if (p > 2 && bs.BtnFirstHwnd != IntPtr.Zero && Win32Helper.IsWindowEnabled(bs.BtnFirstHwnd))
                {
                    string beforePg = (bs.LblPageNumHwnd != IntPtr.Zero) ? Win32Helper.GetWindowTextFast(bs.LblPageNumHwnd) : "";
                    Win32Helper.ClickControlAsync(bs.BtnFirstHwnd);
                    WaitForPageTextChange(bs, beforePg, 1200, ct);
                }

                // Layer 3 final post-read verification: ensure Mã y tế did not change while reading pages
                PatientIdentitySnapshot postRead = ReadBenhSuIdentity(bs);
                if (!ModalityClassifier.PatientCodesMatch(postRead.Code, ctx.PatientCode) ||
                    !ModalityClassifier.DemographicsMatchStrict(postRead.Name, postRead.BirthYear, postRead.Gender, postRead.Address, ctx))
                {
                    _confirmedPagePatientCode[bs.PageHwnd] = "";
                    Log("CẢNH BÁO: Mã y tế thay đổi trong lúc đọc (cần " + ctx.PatientCode + ", thực tế '" + postRead.Code + "' / '" + postRead.Name + "') — đã hủy để tránh nhầm BN.");
                    result.Success = false;
                    result.StatusMessage = "Mã y tế không khớp khi đọc — thử tải lại";
                    return result;
                }

                string normCode = ModalityClassifier.NormalizePatientCode(ctx.PatientCode);
                _confirmedPagePatientCode[bs.PageHwnd] = normCode;

                sw.Stop();
                _cache[normCode] = new CacheEntry
                {
                    LoadedAtUtc = DateTime.UtcNow,
                    PatientName = ctx.PatientName,
                    PageCount = totalPages,
                    PagesLoaded = pagesLoaded,
                    Records = CloneRecords(all)
                };
                if (_cache.Count > MaxCacheEntries)
                    PruneExpiredCache();

                result.Success = true;
                result.ElapsedMs = sw.ElapsedMilliseconds;
                result.PageCount = totalPages;
                result.Records = all;
                result.StatusMessage = string.Format("Đã đọc {0} mục ({1}ms{2})", all.Count, result.ElapsedMs, result.UsedBootstrapFallback ? ", bootstrap" : ", ngầm");
                Log("BN " + ctx.PatientCode + ": " + result.StatusMessage);
                return result;
                }).ConfigureAwait(false);
            }
            finally
            {
                pidLock.Release();
            }
        }

        private static bool HasPrimaryMatch(List<CdhaRecord> recs, ActiveCaseContext ctx)
        {
            if (recs == null || ctx == null) return false;
            for (int i = 0; i < recs.Count; i++)
            {
                CdhaRecord r = recs[i];
                if (r.HasNoResult || ModalityClassifier.IsCurrentExam(r, ctx))
                    continue;
                if (ModalityClassifier.IsPrimaryMatch(r, ctx))
                    return true;
            }
            return false;
        }

        private static PatientIdentitySnapshot ReadBenhSuIdentity(BenhSuControls bs)
        {
            PatientIdentitySnapshot snap = new PatientIdentitySnapshot();
            if (bs == null) return snap;
            snap.Code = (bs.TxtMaYTeHwnd != IntPtr.Zero) ? (Win32Helper.GetWindowTextFast(bs.TxtMaYTeHwnd) ?? "").Trim() : "";
            snap.Name = (bs.LblHoTenHwnd != IntPtr.Zero) ? (Win32Helper.GetWindowTextFast(bs.LblHoTenHwnd) ?? "").Trim() : "";
            string rawBirth = (bs.LblNamSinhHwnd != IntPtr.Zero) ? (Win32Helper.GetWindowTextFast(bs.LblNamSinhHwnd) ?? "").Trim() : "";
            snap.BirthYear = ModalityClassifier.ExtractBirthYear(rawBirth);
            snap.Gender = (bs.LblGioiTinhHwnd != IntPtr.Zero) ? (Win32Helper.GetWindowTextFast(bs.LblGioiTinhHwnd) ?? "").Trim() : "";
            snap.Address = (bs.LblDiaChiHwnd != IntPtr.Zero) ? (Win32Helper.GetWindowTextFast(bs.LblDiaChiHwnd) ?? "").Trim() : "";
            return snap;
        }

        private bool IsBenhSuConfirmedForContext(BenhSuControls bs, ActiveCaseContext ctx)
        {
            if (bs == null || ctx == null) return false;
            PatientIdentitySnapshot bsId = ReadBenhSuIdentity(bs);
            string confirmedCode;
            bool hasConfirmed = _confirmedPagePatientCode.TryGetValue(bs.PageHwnd, out confirmedCode);
            bool pageDirty = hasConfirmed && string.IsNullOrEmpty(confirmedCode);
            return !pageDirty &&
                   ModalityClassifier.PatientCodesMatch(bsId.Code, ctx.PatientCode) &&
                   ModalityClassifier.DemographicsMatchStrict(bsId.Name, bsId.BirthYear, bsId.Gender, bsId.Address, ctx) &&
                   (!hasConfirmed || ModalityClassifier.PatientCodesMatch(confirmedCode, ctx.PatientCode));
        }

        private bool ReloadHiddenBenhSuSilently(ActiveCaseContext ctx, BenhSuControls bs, CancellationToken ct)
        {
            // Wait briefly if user is actively holding a ComboBox/menu open
            int menuWait = 0;
            while (Win32Helper.IsUserInMenuMode(ctx.HisHwnd) && menuWait < 800)
            {
                ct.ThrowIfCancellationRequested();
                Thread.Sleep(50);
                menuWait += 50;
            }

            // Layer 1: mark page dirty BEFORE overwriting txtMaYTe so any timeout/failure never fakes a match later
            _confirmedPagePatientCode[bs.PageHwnd] = "";

            PatientIdentitySnapshot beforeId = ReadBenhSuIdentity(bs);
            bool isSamePatientReload = ModalityClassifier.PatientCodesMatch(beforeId.Code, ctx.PatientCode);
            bool sameDemoBefore = ModalityClassifier.DemographicsMatchStrict(beforeId.Name, beforeId.BirthYear, beforeId.Gender, beforeId.Address, ctx);
            string beforeCount = (bs.LblCountHwnd != IntPtr.Zero) ? (Win32Helper.GetWindowTextFast(bs.LblCountHwnd) ?? "").Trim() : "";
            int beforeRows;
            string beforeGridSig;
            bool beforeHasApprovedSig;
            GetMsaaGridSignature(bs.LstCdhaHwnd, out beforeRows, out beforeGridSig, out beforeHasApprovedSig);

            using (ScopedAutocompleteCloak cloak = new ScopedAutocompleteCloak(ctx.Pid, ctx.HisHwnd, bs.TxtMaYTeRect))
            {
                if (!Win32Helper.SetEditTextSilent(bs.TxtMaYTeHwnd, ctx.PatientCode))
                    return false;
                Thread.Sleep(15);
                Win32Helper.PostEnterKey(bs.TxtMaYTeHwnd);

                // Unified 4800ms loop: handles late autocomplete popups (2nd Enter) + 1 silent retry + strict code & demographic match
                int elapsed = 0;
                int tick = 0;
                bool sentSecondEnter = false;
                bool acClosedAfterSecond = false;
                bool retriedFirstEnter = false;
                bool matched = false;

                while (elapsed < 4800)
                {
                    ct.ThrowIfCancellationRequested();
                    if (!sentSecondEnter && (tick == 0 || (tick % 2) == 0))
                        cloak.SweepNow();

                    if (cloak.HasDetectedAutocompletePopup && !sentSecondEnter)
                    {
                        Thread.Sleep(20);
                        Win32Helper.PostEnterKey(bs.TxtMaYTeHwnd);
                        sentSecondEnter = true;
                    }

                    if (sentSecondEnter && !acClosedAfterSecond)
                    {
                        IntPtr acHwnd = cloak.LastAutocompleteHwnd;
                        if (acHwnd == IntPtr.Zero || !Win32Helper.IsWindow(acHwnd) || !Win32Helper.IsWindowVisible(acHwnd))
                            acClosedAfterSecond = true;
                    }

                    PatientIdentitySnapshot nowId = ReadBenhSuIdentity(bs);
                    bool codeOk = ModalityClassifier.PatientCodesMatch(nowId.Code, ctx.PatientCode);
                    bool demoOk = ModalityClassifier.DemographicsMatchStrict(nowId.Name, nowId.BirthYear, nowId.Gender, nowId.Address, ctx);

                    if (codeOk && demoOk)
                    {
                        if (!sameDemoBefore)
                        {
                            if (!sentSecondEnter || acClosedAfterSecond)
                            {
                                matched = true;
                                break;
                            }
                        }
                        else
                        {
                            // Different PatientCode but identical demographics (rare twins / duplicate profile):
                            // never exit at 0ms — wait for autocomplete selection round-trip or grid count/signature change!
                            string cntNow = (bs.LblCountHwnd != IntPtr.Zero) ? (Win32Helper.GetWindowTextFast(bs.LblCountHwnd) ?? "").Trim() : "";
                            bool sigDiff = false;
                            if (elapsed >= 240 && (tick % 8) == 0)
                            {
                                int curRows;
                                string curSig;
                                bool curHasApp;
                                GetMsaaGridSignature(bs.LstCdhaHwnd, out curRows, out curSig, out curHasApp);
                                if (!string.Equals(curSig, beforeGridSig, StringComparison.Ordinal))
                                    sigDiff = true;
                            }
                            if ((sentSecondEnter && acClosedAfterSecond && elapsed >= 250) ||
                                (elapsed >= 250 && (!string.Equals(cntNow, beforeCount, StringComparison.Ordinal) || sigDiff)))
                            {
                                matched = true;
                                break;
                            }
                        }
                    }

                    if (elapsed >= 1200 && !sentSecondEnter && !retriedFirstEnter)
                    {
                        retriedFirstEnter = true;
                        Win32Helper.SetEditTextSilent(bs.TxtMaYTeHwnd, ctx.PatientCode);
                        Thread.Sleep(15);
                        Win32Helper.PostEnterKey(bs.TxtMaYTeHwnd);
                    }

                    Thread.Sleep(20);
                    elapsed += 20;
                    tick++;
                }

                if (!matched)
                    return false;

                // Ensure CDHA sub-tab is active before waiting for rows
                EnsureCdhaSubTab(bs, ct);

                bool gridOk = WaitForLstCdhaStable(ctx.HisHwnd, bs, beforeCount, beforeRows, beforeGridSig, beforeHasApprovedSig, isSamePatientReload, 2200, ct);
                if (!gridOk)
                {
                    Log("CẢNH BÁO: Bảng CĐHA chưa kịp đổi dữ liệu cho BN " + ctx.PatientCode + " — đã hủy để tránh nhầm ca bệnh.");
                    return false;
                }

                // Layer 3: final strict verification after grid settles
                PatientIdentitySnapshot finalId = ReadBenhSuIdentity(bs);
                if (!ModalityClassifier.PatientCodesMatch(finalId.Code, ctx.PatientCode) ||
                    !ModalityClassifier.DemographicsMatchStrict(finalId.Name, finalId.BirthYear, finalId.Gender, finalId.Address, ctx))
                {
                    Log("Từ chối kết quả vì Mã y tế/nhân khẩu không khớp (cần " + ctx.PatientCode + ", thực tế '" + finalId.Code + "' / '" + finalId.Name + "').");
                    return false;
                }

                return true;
            }
        }

        private void MaterializeCdhaGridOnce(ActiveCaseContext ctx, ref BenhSuControls bs, CancellationToken ct)
        {
            string restoreTab = ctx.ActiveTabName;
            try
            {
                EnsureCdhaSubTab(bs, ct);
                Win32Helper.ActivateHisTabExact(ctx.TabNavHwnd, "BỆNH SỬ CHI TIẾT", true);

                int waited = 0;
                while (waited < 2500)
                {
                    ct.ThrowIfCancellationRequested();
                    Thread.Sleep(80);
                    waited += 80;
                    bs = FindBenhSuControls(ctx.HisHwnd, ctx.Pid);
                    if (bs.HasCdhaGrid)
                    {
                        Thread.Sleep(180);
                        break;
                    }
                }
            }
            finally
            {
                RestoreExactActiveTab(ctx.TabNavHwnd, restoreTab);
            }
        }

        private bool BootstrapBenhSuTab(ActiveCaseContext ctx, out BenhSuControls bs, CancellationToken ct)
        {
            bs = new BenhSuControls();
            string restoreTab = ctx.ActiveTabName;
            try
            {
                Win32Helper.ClickControlAsync(ctx.BtnBenhSuHwnd);

                int waited = 0;
                while (waited < 4500)
                {
                    ct.ThrowIfCancellationRequested();
                    Thread.Sleep(120);
                    waited += 120;
                    bs = FindBenhSuControls(ctx.HisHwnd, ctx.Pid);
                    if (bs.HasTabControls)
                        break;
                }
                if (!bs.HasTabControls)
                    return false;

                // Click CDHA/TDCN while BỆNH SỬ CHI TIẾT is visible so WinForms creates lstCDHA's HWND!
                EnsureCdhaSubTab(bs, ct);

                int gridWait = 0;
                while (gridWait < 2500 && !bs.HasCdhaGrid)
                {
                    ct.ThrowIfCancellationRequested();
                    Thread.Sleep(80);
                    gridWait += 80;
                    bs = FindBenhSuControls(ctx.HisHwnd, ctx.Pid);
                }
                if (!bs.HasCdhaGrid)
                    return false;

                // Ensure patient code & demographics strictly match
                if (!IsBenhSuConfirmedForContext(bs, ctx))
                {
                    if (!ReloadHiddenBenhSuSilently(ctx, bs, ct))
                        return false;
                    _confirmedPagePatientCode[bs.PageHwnd] = ModalityClassifier.NormalizePatientCode(ctx.PatientCode);
                }

                WaitForLstCdhaStable(ctx.HisHwnd, bs, "", -1, "", false, true, 1800, ct);
                return true;
            }
            finally
            {
                RestoreExactActiveTab(ctx.TabNavHwnd, restoreTab);
            }
        }

        private static void RestoreExactActiveTab(IntPtr tabNavHwnd, string restoreTab)
        {
            if (string.IsNullOrEmpty(restoreTab) || tabNavHwnd == IntPtr.Zero)
                return;
            try
            {
                for (int attempt = 0; attempt < 6; attempt++)
                {
                    Win32Helper.ActivateHisTabExact(tabNavHwnd, restoreTab, false);
                    List<HisTabItem> tabs = Win32Helper.GetHisTabs(tabNavHwnd);
                    HisTabItem match = Win32Helper.FindMatchingTab(tabs, restoreTab, false);
                    if (match != null && match.IsActive)
                        return;
                    Thread.Sleep(120);
                }
            }
            catch { }
        }

        private static void EnsureCdhaSubTab(BenhSuControls bs, CancellationToken ct)
        {
            if (bs == null || bs.BtnCdhaHwnd == IntPtr.Zero) return;
            string rlstText = (bs.RlstTabHwnd != IntPtr.Zero) ? (Win32Helper.GetWindowTextFast(bs.RlstTabHwnd) ?? "") : "";
            if (rlstText.IndexOf("CDHA", StringComparison.OrdinalIgnoreCase) >= 0)
                return;

            Win32Helper.ClickControlAsync(bs.BtnCdhaHwnd);
            int w = 0;
            while (w < 1500)
            {
                ct.ThrowIfCancellationRequested();
                Thread.Sleep(60);
                w += 60;
                string now = (bs.RlstTabHwnd != IntPtr.Zero) ? (Win32Helper.GetWindowTextFast(bs.RlstTabHwnd) ?? "") : "";
                if (now.IndexOf("CDHA", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    Thread.Sleep(180);
                    break;
                }
            }
        }

        public static GridStableDecision EvaluateStableGridDecision(
            bool sawTransition,
            bool isSamePatientReload,
            int beforeRows,
            bool beforeHasApprovedSig,
            int rows,
            string countText,
            bool sigStillMatchesBefore,
            int elapsedMs,
            int stableMs,
            int timeoutMs,
            bool windowResponsive)
        {
            bool staleApprovedBlocked = (!isSamePatientReload && beforeHasApprovedSig && sigStillMatchesBefore);

            if (sawTransition && rows > 0 && stableMs >= 105)
            {
                if (!staleApprovedBlocked)
                    return GridStableDecision.Accept;
            }

            if (sawTransition && rows == 0 && (countText == "0" || string.IsNullOrEmpty(countText)))
            {
                if (beforeRows > 0)
                {
                    if (elapsedMs >= 550 && stableMs >= 175 && windowResponsive)
                        return GridStableDecision.Accept;
                }
                else
                {
                    if (elapsedMs >= 350 && stableMs >= 140 && windowResponsive)
                        return GridStableDecision.Accept;
                }
            }

            if (!sawTransition && !staleApprovedBlocked)
            {
                int minWait = isSamePatientReload ? 450 : 600;
                if (elapsedMs >= minWait && stableMs >= 140 && windowResponsive)
                    return GridStableDecision.Accept;
            }

            if (elapsedMs >= timeoutMs)
            {
                return staleApprovedBlocked ? GridStableDecision.RejectStale : GridStableDecision.Accept;
            }

            return GridStableDecision.Wait;
        }

        private static bool WaitForLstCdhaStable(
            IntPtr hisHwnd,
            BenhSuControls bs,
            string beforeCount,
            int beforeRows,
            string beforeGridSig,
            bool beforeHasApprovedSig,
            bool isSamePatientReload,
            int timeoutMs,
            CancellationToken ct)
        {
            const int pollMs = 35;
            int elapsed = 0;
            bool sawTransition = false;
            int lastRows = -999;
            string lastCount = null;
            string lastSig = null;
            int stableMs = 0;

            while (elapsed < timeoutMs)
            {
                ct.ThrowIfCancellationRequested();
                string cnt = (bs.LblCountHwnd != IntPtr.Zero) ? (Win32Helper.GetWindowTextFast(bs.LblCountHwnd) ?? "").Trim() : "";
                int rows;
                string gridSig;
                bool curHasApproved;
                GetMsaaGridSignature(bs.LstCdhaHwnd, out rows, out gridSig, out curHasApproved);

                bool sigChanged = !string.IsNullOrEmpty(gridSig) && !string.Equals(gridSig, beforeGridSig, StringComparison.Ordinal);
                bool sigStillMatchesBefore = !string.IsNullOrEmpty(beforeGridSig) && string.Equals(gridSig, beforeGridSig, StringComparison.Ordinal);
                if (rows == 0 || cnt == "0" || cnt != beforeCount || rows != beforeRows || sigChanged)
                {
                    sawTransition = true;
                }

                if (rows == lastRows && cnt == lastCount && string.Equals(gridSig, lastSig, StringComparison.Ordinal))
                {
                    stableMs += pollMs;
                }
                else
                {
                    stableMs = 0;
                    lastRows = rows;
                    lastCount = cnt;
                    lastSig = gridSig;
                }

                bool needResponsive = (rows == 0 || !sawTransition);
                bool responsive = needResponsive ? Win32Helper.IsWindowResponsive(hisHwnd, 60) : true;
                GridStableDecision decision = EvaluateStableGridDecision(
                    sawTransition,
                    isSamePatientReload,
                    beforeRows,
                    beforeHasApprovedSig,
                    rows,
                    cnt,
                    sigStillMatchesBefore,
                    elapsed,
                    stableMs,
                    timeoutMs,
                    responsive);
                if (decision == GridStableDecision.Accept) return true;
                if (decision == GridStableDecision.RejectStale) return false;

                Thread.Sleep(pollMs);
                elapsed += pollMs;
            }

            bool finalSigMatches = !string.IsNullOrEmpty(beforeGridSig) && string.Equals(lastSig, beforeGridSig, StringComparison.Ordinal);
            bool finalResponsive = Win32Helper.IsWindowResponsive(hisHwnd, 60);
            GridStableDecision finalDecision = EvaluateStableGridDecision(
                sawTransition,
                isSamePatientReload,
                beforeRows,
                beforeHasApprovedSig,
                lastRows,
                lastCount ?? "",
                finalSigMatches,
                timeoutMs,
                stableMs,
                timeoutMs,
                finalResponsive);
            return finalDecision != GridStableDecision.RejectStale;
        }

        private static void WaitForPageChange(BenhSuControls bs, int oldPage, int timeoutMs, CancellationToken ct)
        {
            const int pollMs = 35;
            int w = 0;
            while (w < timeoutMs)
            {
                ct.ThrowIfCancellationRequested();
                string pt = (bs.LblPageNumHwnd != IntPtr.Zero) ? Win32Helper.GetWindowTextFast(bs.LblPageNumHwnd) : "";
                int cur, tot;
                ParsePageInfo(pt, out cur, out tot);
                if (cur != oldPage)
                {
                    Thread.Sleep(120);
                    return;
                }
                Thread.Sleep(pollMs);
                w += pollMs;
            }
        }

        private static void WaitForPageTextChange(BenhSuControls bs, string beforeText, int timeoutMs, CancellationToken ct)
        {
            const int pollMs = 35;
            int w = 0;
            while (w < timeoutMs)
            {
                ct.ThrowIfCancellationRequested();
                string now = (bs.LblPageNumHwnd != IntPtr.Zero) ? Win32Helper.GetWindowTextFast(bs.LblPageNumHwnd) : "";
                if (!string.Equals(now, beforeText, StringComparison.Ordinal))
                {
                    Thread.Sleep(120);
                    return;
                }
                Thread.Sleep(pollMs);
                w += pollMs;
            }
        }

        public Task<bool> OpenFullDetailReportAsync(ActiveCaseContext ctx, CdhaRecord record)
        {
            return OpenFullDetailReportAsync(ctx, record, CancellationToken.None);
        }

        public async Task<bool> OpenFullDetailReportAsync(ActiveCaseContext ctx, CdhaRecord record, CancellationToken ct)
        {
            if (ctx == null || record == null) return false;
            SemaphoreSlim pidLock = GetPidLock(ctx.Pid);
            await pidLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                return await RunOnStaAsync<bool>(delegate()
                {
                ct.ThrowIfCancellationRequested();
                BenhSuControls bs = FindBenhSuControlsCached(ctx.HisHwnd, ctx.Pid);
                if (!bs.HasTabControls)
                {
                    if (!BootstrapBenhSuTab(ctx, out bs, ct))
                        return false;
                    lock (_benhSuCacheLock) { _benhSuCache[ctx.HisHwnd] = bs; }
                }
                else if (!bs.HasCdhaGrid)
                {
                    MaterializeCdhaGridOnce(ctx, ref bs, ct);
                    if (!bs.HasCdhaGrid)
                        return false;
                    lock (_benhSuCacheLock) { _benhSuCache[ctx.HisHwnd] = bs; }
                }

                if (!IsBenhSuConfirmedForContext(bs, ctx))
                {
                    if (!ReloadHiddenBenhSuSilently(ctx, bs, ct))
                    {
                        Log("Không mở chi tiết vì chưa xác nhận đúng Mã y tế " + ctx.PatientCode + ".");
                        return false;
                    }
                    _confirmedPagePatientCode[bs.PageHwnd] = ModalityClassifier.NormalizePatientCode(ctx.PatientCode);
                }
                EnsureCdhaSubTab(bs, ct);

                // Navigate to record's page if > 1
                int curPage, totPages;
                string pt = (bs.LblPageNumHwnd != IntPtr.Zero) ? Win32Helper.GetWindowTextFast(bs.LblPageNumHwnd) : "1/1";
                ParsePageInfo(pt, out curPage, out totPages);
                if (record.PageNumber > 1 && record.PageNumber != curPage)
                {
                    if (curPage > record.PageNumber && bs.BtnFirstHwnd != IntPtr.Zero)
                    {
                        string bp = pt;
                        Win32Helper.ClickControlAsync(bs.BtnFirstHwnd);
                        WaitForPageTextChange(bs, bp, 1200, ct);
                        curPage = 1;
                    }
                    while (curPage < record.PageNumber && bs.BtnNextHwnd != IntPtr.Zero && Win32Helper.IsWindowEnabled(bs.BtnNextHwnd))
                    {
                        string bp = (bs.LblPageNumHwnd != IntPtr.Zero) ? Win32Helper.GetWindowTextFast(bs.LblPageNumHwnd) : "";
                        Win32Helper.ClickControlAsync(bs.BtnNextHwnd);
                        WaitForPageTextChange(bs, bp, 1500, ct);
                        curPage++;
                    }
                }

                // Attempt 1: hidden-tab trigger (live-verified ~0.98s, zero tab switch!)
                IntPtr popup = TryTriggerXemPhieu(ctx.HisHwnd, ctx.Pid, bs.LstCdhaHwnd, record, 2800);
                if (popup != IntPtr.Zero)
                {
                    Win32Helper.SetForegroundWindow(popup);
                    Log("Đã mở phiếu chi tiết (RPT09) ngầm — không chuyển tab!");
                    return true;
                }

                // Attempt 2: brief visible tab fallback (in case row was virtualized off-screen)
                if (ctx.TabNavHwnd != IntPtr.Zero && !string.IsNullOrEmpty(ctx.ActiveTabName))
                {
                    Log("Đang thử mở phiếu chi tiết qua tab Bệnh sử (phương án dự phòng)...");
                    try
                    {
                        Win32Helper.ActivateHisTabExact(ctx.TabNavHwnd, "BỆNH SỬ CHI TIẾT", true);
                        Thread.Sleep(220);
                        popup = TryTriggerXemPhieu(ctx.HisHwnd, ctx.Pid, bs.LstCdhaHwnd, record, 3200);
                    }
                    finally
                    {
                        RestoreExactActiveTab(ctx.TabNavHwnd, ctx.ActiveTabName);
                    }
                    if (popup != IntPtr.Zero)
                    {
                        Win32Helper.SetForegroundWindow(popup);
                        Log("Đã mở phiếu chi tiết (RPT09) và đã trả lại tab '" + ctx.ActiveTabName + "'.");
                        return true;
                    }
                }

                Log("Không mở được phiếu chi tiết cho mục: " + record.ServiceName);
                return false;
                }).ConfigureAwait(false);
            }
            finally
            {
                pidLock.Release();
            }
        }

        private static IntPtr TryTriggerXemPhieu(IntPtr mainHisHwnd, int pid, IntPtr lstCdhaHwnd, CdhaRecord record, int timeoutMs)
        {
            HashSet<IntPtr> before = new HashSet<IntPtr>(Win32Helper.GetTopLevelWindowsForPid(pid));
            before.Add(mainHisHwnd);

            int targetRowIndex = FindMatchingRowIndex(lstCdhaHwnd, record);
            if (targetRowIndex <= 0)
                return IntPtr.Zero;

            if (lstCdhaHwnd == IntPtr.Zero || !Win32Helper.IsWindow(lstCdhaHwnd) || !Win32Helper.IsWindowResponsive(lstCdhaHwnd, 100))
                return IntPtr.Zero;

            object obj = null;
            IAccessible dp = null;
            object rowObj = null;
            object cell8Obj = null;
            try
            {
                Guid iid = Win32Helper.IID_IAccessible;
                if (Win32Helper.AccessibleObjectFromWindow(lstCdhaHwnd, Win32Helper.OBJID_CLIENT, ref iid, out obj) != 0 || !(obj is IAccessible))
                    return IntPtr.Zero;

                dp = GetDataPanel((IAccessible)obj);
                if (dp == null) return IntPtr.Zero;
                rowObj = dp.get_accChild(targetRowIndex);
                IAccessible row = rowObj as IAccessible;
                if (row == null) return IntPtr.Zero;
                cell8Obj = row.get_accChild(8);
                IAccessible cell8 = cell8Obj as IAccessible;
                if (cell8 == null) return IntPtr.Zero;

                // Focus cell 8 to spawn in-place DevExpress ButtonEdit (WindowsForms10.Window.b.*)
                cell8.accDoDefaultAction(0);
                Thread.Sleep(120);

                List<ControlInfo> gridChildren = Win32Helper.ScanWindowControls(lstCdhaHwnd, pid, 20, false);
                ControlInfo btnEdit = null;
                for (int i = 0; i < gridChildren.Count; i++)
                {
                    if (gridChildren[i].ClassName.IndexOf("Window.b.", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        btnEdit = gridChildren[i];
                        break;
                    }
                }

                if (btnEdit != null)
                {
                    int cx = Math.Max(4, btnEdit.Rect.Width / 2);
                    int cy = Math.Max(4, btnEdit.Rect.Height / 2);
                    Win32Helper.PostClientClick(btnEdit.Hwnd, cx, cy);
                }
                else
                {
                    int x = 0, y = 0, w = 0, h = 0;
                    cell8.accLocation(out x, out y, out w, out h, 0);
                    Win32Helper.POINT pt = new Win32Helper.POINT { X = x + w / 2, Y = y + h / 2 };
                    if (Win32Helper.ScreenToClient(lstCdhaHwnd, ref pt))
                        Win32Helper.PostClientClick(lstCdhaHwnd, pt.X, pt.Y);
                }
            }
            catch
            {
                return IntPtr.Zero;
            }
            finally
            {
                Win32Helper.SafeReleaseCom(cell8Obj);
                Win32Helper.SafeReleaseCom(rowObj);
                Win32Helper.SafeReleaseCom(dp);
                Win32Helper.SafeReleaseCom(obj);
            }

            float monScale = Win32Helper.GetDpiScaleForWindow(mainHisHwnd);
            int minW = (int)Math.Round(300 * monScale);
            int minH = (int)Math.Round(200 * monScale);
            int elapsed = 0;
            while (elapsed < timeoutMs)
            {
                List<IntPtr> wins = Win32Helper.GetTopLevelWindowsForPid(pid);
                for (int i = 0; i < wins.Count; i++)
                {
                    IntPtr w = wins[i];
                    if (before.Contains(w)) continue;
                    if (!Win32Helper.IsWindowVisible(w)) continue;
                    string cls = Win32Helper.GetWindowClassName(w);
                    string title = (Win32Helper.GetWindowTextFast(w) ?? "").Trim();
                    if (cls.Equals("SysShadow", StringComparison.OrdinalIgnoreCase) ||
                        cls.StartsWith("WindowsForms10.Window.20808.", StringComparison.OrdinalIgnoreCase) ||
                        title.IndexOf("GlassPanel", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        title.IndexOf("Loading", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        title.IndexOf("Please Wait", StringComparison.OrdinalIgnoreCase) >= 0)
                        continue;

                    Win32Helper.RECT rc;
                    Win32Helper.GetWindowRect(w, out rc);
                    if (rc.Width > minW && rc.Height > minH &&
                        (title.IndexOf("RPT09", StringComparison.OrdinalIgnoreCase) >= 0 ||
                         title.IndexOf("BỆNH SỬ", StringComparison.OrdinalIgnoreCase) >= 0))
                    {
                        return w;
                    }
                }
                Thread.Sleep(100);
                elapsed += 100;
            }
            return IntPtr.Zero;
        }

        private static int FindMatchingRowIndex(IntPtr lstCdhaHwnd, CdhaRecord record)
        {
            List<CdhaRecord> live = ReadLstCdhaViaMsaa(lstCdhaHwnd, record.PageNumber);
            string targetSvc = ModalityClassifier.NormalizeText(record.ServiceName);
            string targetApprove = (record.ApproveTimeRaw ?? "").Trim();

            for (int i = 0; i < live.Count; i++)
            {
                if (string.Equals(ModalityClassifier.NormalizeText(live[i].ServiceName), targetSvc, StringComparison.Ordinal) &&
                    string.Equals((live[i].ApproveTimeRaw ?? "").Trim(), targetApprove, StringComparison.OrdinalIgnoreCase))
                {
                    return live[i].RowIndex;
                }
            }
            for (int i = 0; i < live.Count; i++)
            {
                if (string.Equals(ModalityClassifier.NormalizeText(live[i].ServiceName), targetSvc, StringComparison.Ordinal))
                    return live[i].RowIndex;
            }
            return record.RowIndex;
        }

        private static bool IsUnapproveText(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            string t = text.Trim();
            return string.Equals(t, "Bỏ duyệt", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(t, "Hủy duyệt", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(t, "Huỷ duyệt", StringComparison.OrdinalIgnoreCase);
        }

        private static string GetChildDateEntryText(List<ControlInfo> controls, ControlInfo container)
        {
            if (container == null) return "";
            for (int i = 0; i < controls.Count; i++)
            {
                ControlInfo c = controls[i];
                if (c.ParentHwnd == container.Hwnd &&
                    (string.Equals(c.ControlName, "dateEntry", StringComparison.OrdinalIgnoreCase) ||
                     c.ClassName.IndexOf("EDIT", StringComparison.OrdinalIgnoreCase) >= 0))
                {
                    return (c.Text ?? "").Trim();
                }
            }
            return (container.Text ?? "").Trim();
        }

        private static string GetRichOrControlText(List<ControlInfo> controls, ControlInfo container)
        {
            if (container == null) return "";
            for (int i = 0; i < controls.Count; i++)
            {
                ControlInfo c = controls[i];
                if (c.ParentHwnd == container.Hwnd &&
                    c.ClassName.IndexOf("RICHEDIT", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    string t = (c.Text ?? "").Trim();
                    if (!string.IsNullOrEmpty(t)) return t;
                }
            }
            return (container.Text ?? "").Trim();
        }

        private static ControlInfo FindControlByName(List<ControlInfo> controls, string name)
        {
            for (int i = 0; i < controls.Count; i++)
            {
                if (string.Equals(controls[i].ControlName, name, StringComparison.OrdinalIgnoreCase))
                    return controls[i];
            }
            return null;
        }

        private static ControlInfo FindButtonByText(List<ControlInfo> controls, string text)
        {
            for (int i = 0; i < controls.Count; i++)
            {
                ControlInfo c = controls[i];
                if (c.ClassName.IndexOf("BUTTON", StringComparison.OrdinalIgnoreCase) >= 0 &&
                    string.Equals((c.Text ?? "").Trim(), text, StringComparison.OrdinalIgnoreCase))
                    return c;
            }
            return null;
        }
    }
}
