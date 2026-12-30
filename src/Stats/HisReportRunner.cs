using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Windows.Automation;
using Accessibility;

namespace HisStats
{
    public class Rpt02Controls
    {
        public IntPtr TabNavHwnd;
        public IntPtr TxtTimHwnd;
        public IntPtr TreeListViewHwnd;
        public IntPtr DynamicLayoutPanelHwnd;
        public IntPtr BtnExportHwnd;
        public bool BtnExportEnabled;
        public IntPtr BtnExportRawHwnd;
        public IntPtr DateFromHwnd;
        public IntPtr DateToHwnd;
        public IntPtr NhomDichVuComboHwnd;
        public IntPtr NhomDichVuEditHwnd;
        public IntPtr NguoiDuyetComboHwnd;
        public IntPtr NguoiDuyetEditHwnd;
        public IntPtr TrangThaiDuyetComboHwnd;
        public IntPtr TrangThaiDuyetEditHwnd;
        public IntPtr UserLabelHwnd;

        public bool HasCoreParams
        {
            get
            {
                return DateFromHwnd != IntPtr.Zero &&
                       DateToHwnd != IntPtr.Zero &&
                       NhomDichVuComboHwnd != IntPtr.Zero &&
                       NguoiDuyetComboHwnd != IntPtr.Zero;
            }
        }

        public string BuildSummary()
        {
            return string.Format(
                "txtTim={0}, btnExport={1}(en={2}), Từ={3}, Đến={4}, NhómDV={5}, NgườiDuyệt={6}, TrạngThái={7}",
                TxtTimHwnd != IntPtr.Zero,
                BtnExportHwnd != IntPtr.Zero,
                BtnExportEnabled,
                DateFromHwnd != IntPtr.Zero,
                DateToHwnd != IntPtr.Zero,
                NhomDichVuComboHwnd != IntPtr.Zero,
                NguoiDuyetComboHwnd != IntPtr.Zero,
                TrangThaiDuyetComboHwnd != IntPtr.Zero);
        }
    }

    public class LiveHisStatus
    {
        public bool FoundHis;
        public int Pid;
        public IntPtr RootHwnd;
        public string LoggedInDoctor;
        public IntPtr TabNavHwnd;
        public List<HisTabItem> Tabs;
        public string ActiveTabName;
        public bool HasRis03;
        public Win32Helper.RECT Radio4Rect;
        public Win32Helper.RECT TabChuaRect;
        public bool HasRpt02;
        public Rpt02Controls Rpt02;

        public LiveHisStatus()
        {
            LoggedInDoctor = "";
            Tabs = new List<HisTabItem>();
            ActiveTabName = "";
            Rpt02 = new Rpt02Controls();
        }
    }

    public static class HisReportRunner
    {
        private const string ReportCode = "RIS00B0300302";
        private const string ReportTabKeyword = "THỰC THI BÁO CÁO";
        private const string Ris03TabKeyword = "DANH SÁCH NGƯỜI BỆNH CHẨN ĐOÁN HÌNH ẢNH";

        public static LiveHisStatus InspectLiveHisReadOnly()
        {
            return InspectLiveHisReadOnly(IntPtr.Zero);
        }

        public static LiveHisStatus InspectLiveHisReadOnly(IntPtr preferredHwnd)
        {
            LiveHisStatus status = new LiveHisStatus();
            IntPtr rootHwnd = IntPtr.Zero;
            int pid = 0;

            if (preferredHwnd != IntPtr.Zero && Win32Helper.IsWindow(preferredHwnd))
            {
                int prefPid = Win32Helper.GetWindowPid(preferredHwnd);
                if (Win32Helper.IsHisProcess(prefPid))
                {
                    rootHwnd = Win32Helper.GetAncestor(preferredHwnd, Win32Helper.GA_ROOT);
                    if (rootHwnd == IntPtr.Zero) rootHwnd = preferredHwnd;
                    pid = prefPid;
                }
            }

            if (rootHwnd == IntPtr.Zero)
            {
                List<int> pids = Win32Helper.GetRunningHisPids();
                for (int pIdx = 0; pIdx < pids.Count; pIdx++)
                {
                    List<IntPtr> wins = Win32Helper.GetTopLevelWindowsForPid(pids[pIdx]);
                    for (int wIdx = 0; wIdx < wins.Count; wIdx++)
                    {
                        IntPtr w = wins[wIdx];
                        if (!Win32Helper.IsWindowResponsive(w, 80)) continue;
                        List<ControlInfo> quick = Win32Helper.ScanWindowControls(w, pids[pIdx], 20, true);
                        bool hasMainFrame = false;
                        for (int k = 0; k < quick.Count; k++)
                        {
                            if (string.Equals(quick[k].ControlName, "tabNav", StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(quick[k].ControlName, "pnMain", StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(quick[k].ControlName, "pnlFrame", StringComparison.OrdinalIgnoreCase))
                            {
                                hasMainFrame = true;
                                break;
                            }
                        }
                        if (hasMainFrame)
                        {
                            rootHwnd = w;
                            pid = pids[pIdx];
                            break;
                        }
                    }
                    if (rootHwnd != IntPtr.Zero) break;
                }
            }

            if (rootHwnd == IntPtr.Zero || pid == 0)
                return status;

            status.FoundHis = true;
            status.Pid = pid;
            status.RootHwnd = rootHwnd;

            List<ControlInfo> controls = Win32Helper.ScanWindowControls(rootHwnd, pid, 0, true);
            ControlInfo lbUser = FindControlByName(controls, "lbUser");
            if (lbUser != null)
                status.LoggedInDoctor = (lbUser.Text ?? "").Trim();

            ControlInfo tabNav = FindControlByName(controls, "tabNav");
            if (tabNav != null)
            {
                status.TabNavHwnd = tabNav.Hwnd;
                status.Tabs = Win32Helper.GetHisTabs(tabNav.Hwnd);
                for (int i = 0; i < status.Tabs.Count; i++)
                {
                    if (status.Tabs[i].IsActive)
                    {
                        status.ActiveTabName = (status.Tabs[i].Name ?? "").Trim();
                        break;
                    }
                }
            }

            Win32Helper.RECT radio4Rc, tabChuaRc;
            if (TryFindRis03AnchorFromControls(controls, out radio4Rc, out tabChuaRc))
            {
                status.HasRis03 = true;
                status.Radio4Rect = radio4Rc;
                status.TabChuaRect = tabChuaRc;
            }

            Rpt02Controls rpt = FindRpt02Controls(controls);
            status.Rpt02 = rpt;
            status.HasRpt02 = (rpt.BtnExportHwnd != IntPtr.Zero && rpt.TxtTimHwnd != IntPtr.Zero);

            return status;
        }

        public static bool TryFindRis03Anchor(IntPtr hisHwnd, int pid, out Win32Helper.RECT radio4Rect, out Win32Helper.RECT tabChuaRect)
        {
            radio4Rect = new Win32Helper.RECT();
            tabChuaRect = new Win32Helper.RECT();
            if (hisHwnd == IntPtr.Zero || !Win32Helper.IsWindow(hisHwnd))
                return false;

            List<ControlInfo> controls = Win32Helper.ScanWindowControls(hisHwnd, pid, 0, true);
            return TryFindRis03AnchorFromControls(controls, out radio4Rect, out tabChuaRect);
        }

        public static bool TryFindRis03Anchor(IntPtr hisHwnd, int pid, out IntPtr radio4Hwnd, out IntPtr tabChuaHwnd, out Win32Helper.RECT radio4Rect, out Win32Helper.RECT tabChuaRect)
        {
            radio4Hwnd = IntPtr.Zero;
            tabChuaHwnd = IntPtr.Zero;
            radio4Rect = new Win32Helper.RECT();
            tabChuaRect = new Win32Helper.RECT();
            if (hisHwnd == IntPtr.Zero || !Win32Helper.IsWindow(hisHwnd))
                return false;

            List<ControlInfo> controls = Win32Helper.ScanWindowControls(hisHwnd, pid, 0, true);
            ControlInfo tabChua, radio4;
            if (FindRis03AnchorPair(controls, out radio4, out tabChua))
            {
                radio4Hwnd = radio4.Hwnd;
                tabChuaHwnd = tabChua.Hwnd;
                radio4Rect = radio4.Rect;
                tabChuaRect = tabChua.Rect;
                return true;
            }
            return false;
        }

        public static bool TryFindRis03AnchorFromControls(List<ControlInfo> controls, out Win32Helper.RECT radio4Rect, out Win32Helper.RECT tabChuaRect)
        {
            radio4Rect = new Win32Helper.RECT();
            tabChuaRect = new Win32Helper.RECT();
            ControlInfo tabChua, radio4;
            if (FindRis03AnchorPair(controls, out radio4, out tabChua))
            {
                radio4Rect = radio4.Rect;
                tabChuaRect = tabChua.Rect;
                return true;
            }
            return false;
        }

        private static bool FindRis03AnchorPair(List<ControlInfo> controls, out ControlInfo radio4, out ControlInfo tabChua)
        {
            tabChua = null;
            radio4 = null;

            // Pass 1: exact ControlName match
            for (int i = 0; i < controls.Count; i++)
            {
                ControlInfo c = controls[i];
                if (!c.Visible) continue;
                string nm = (c.ControlName ?? "").Trim();
                string tx = UltrasoundClassifier.NormalizeText(c.Text);
                if (string.Equals(nm, "TabButtonCHUA", StringComparison.OrdinalIgnoreCase) && tx == "da thuc hien")
                {
                    tabChua = c;
                }
                else if (string.Equals(nm, "RadioButton4", StringComparison.OrdinalIgnoreCase) && tx == "tat ca")
                {
                    radio4 = c;
                }
            }

            if (tabChua != null && radio4 != null && radio4.Rect.Width > 0 && tabChua.Rect.Height > 0)
                return true;

            // Pass 2: fallback when WM_GETCONTROLNAME temporarily times out — require visible BUTTONs with exact texts on the same row
            List<ControlInfo> tabCandidates = new List<ControlInfo>();
            List<ControlInfo> radioCandidates = new List<ControlInfo>();
            for (int i = 0; i < controls.Count; i++)
            {
                ControlInfo c = controls[i];
                if (!c.Visible) continue;
                if (c.ClassName == null || c.ClassName.IndexOf("BUTTON", StringComparison.OrdinalIgnoreCase) < 0) continue;
                string tx = UltrasoundClassifier.NormalizeText(c.Text);
                if (tx == "da thuc hien")
                    tabCandidates.Add(c);
                else if (tx == "tat ca")
                    radioCandidates.Add(c);
            }

            for (int i = 0; i < tabCandidates.Count; i++)
            {
                ControlInfo tc = tabCandidates[i];
                if (tc.Rect.Height <= 0) continue;
                for (int j = 0; j < radioCandidates.Count; j++)
                {
                    ControlInfo rc = radioCandidates[j];
                    if (rc.Rect.Width <= 0) continue;
                    if (Math.Abs(rc.Rect.Top - tc.Rect.Top) <= 15 && rc.Rect.Left > tc.Rect.Right)
                    {
                        tabChua = tc;
                        radio4 = rc;
                        return true;
                    }
                }
            }

            tabChua = null;
            radio4 = null;
            return false;
        }

        public static Rpt02Controls FindRpt02Controls(List<ControlInfo> controls)
        {
            Rpt02Controls rpt = new Rpt02Controls();
            ControlInfo tabNav = FindControlByName(controls, "tabNav");
            if (tabNav != null) rpt.TabNavHwnd = tabNav.Hwnd;

            ControlInfo lbUser = FindControlByName(controls, "lbUser");
            if (lbUser != null) rpt.UserLabelHwnd = lbUser.Hwnd;

            ControlInfo txtTim = FindControlByName(controls, "txtTim");
            if (txtTim != null) rpt.TxtTimHwnd = txtTim.Hwnd;

            ControlInfo tree = FindControlByName(controls, "TreeListView");
            if (tree != null) rpt.TreeListViewHwnd = tree.Hwnd;

            ControlInfo btnExport = FindControlByName(controls, "btnExport");
            if (btnExport != null)
            {
                rpt.BtnExportHwnd = btnExport.Hwnd;
                rpt.BtnExportEnabled = btnExport.Enabled;
            }

            ControlInfo btnExportRaw = FindControlByName(controls, "btnExportRaw");
            if (btnExportRaw != null) rpt.BtnExportRawHwnd = btnExportRaw.Hwnd;

            // Find main outer DynamicLayoutPanel (largest container named DynamicLayoutPanel)
            ControlInfo mainDynPanel = null;
            for (int i = 0; i < controls.Count; i++)
            {
                ControlInfo c = controls[i];
                if (!c.Visible) continue;
                if (string.Equals(c.ControlName, "DynamicLayoutPanel", StringComparison.OrdinalIgnoreCase) &&
                    c.ClassName.IndexOf("Window.", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    if (mainDynPanel == null || (c.Rect.Width * c.Rect.Height > mainDynPanel.Rect.Width * mainDynPanel.Rect.Height))
                        mainDynPanel = c;
                }
            }
            if (mainDynPanel != null)
                rpt.DynamicLayoutPanelHwnd = mainDynPanel.Hwnd;

            // Parameter rows live inside DynamicLayoutPanel
            for (int i = 0; i < controls.Count; i++)
            {
                ControlInfo lbl = controls[i];
                if (!lbl.Visible) continue;
                if (lbl.ClassName.IndexOf("STATIC", StringComparison.OrdinalIgnoreCase) < 0) continue;

                // Restrict to labels inside grbParameter / mainDynPanel bounds if known
                if (mainDynPanel != null)
                {
                    if (lbl.Rect.Left < mainDynPanel.Rect.Left - 5 || lbl.Rect.Right > mainDynPanel.Rect.Right + 5 ||
                        lbl.Rect.Top < mainDynPanel.Rect.Top - 5 || lbl.Rect.Bottom > mainDynPanel.Rect.Bottom + 5)
                        continue;
                }

                string norm = UltrasoundClassifier.NormalizeText(lbl.Text);
                if (norm == "tu ngay")
                {
                    ControlInfo edit = FindPairedEdit(controls, lbl);
                    if (edit != null) rpt.DateFromHwnd = edit.Hwnd;
                }
                else if (norm == "den ngay")
                {
                    ControlInfo edit = FindPairedEdit(controls, lbl);
                    if (edit != null) rpt.DateToHwnd = edit.Hwnd;
                }
                else if (norm == "nhomdichvu" || norm == "nhom dich vu")
                {
                    ControlInfo cbo = FindPairedCombo(controls, lbl);
                    if (cbo != null)
                    {
                        rpt.NhomDichVuComboHwnd = cbo.Hwnd;
                        rpt.NhomDichVuEditHwnd = FindChildEdit(controls, cbo.Hwnd);
                    }
                }
                else if (norm == "nguoi duyet" || norm == "nguoiduyet")
                {
                    ControlInfo cbo = FindPairedCombo(controls, lbl);
                    if (cbo != null)
                    {
                        rpt.NguoiDuyetComboHwnd = cbo.Hwnd;
                        rpt.NguoiDuyetEditHwnd = FindChildEdit(controls, cbo.Hwnd);
                    }
                }
                else if (norm == "da duyet" || norm == "trang thai duyet" || norm == "trangthaiduyet")
                {
                    ControlInfo cbo = FindPairedCombo(controls, lbl);
                    if (cbo != null)
                    {
                        rpt.TrangThaiDuyetComboHwnd = cbo.Hwnd;
                        rpt.TrangThaiDuyetEditHwnd = FindChildEdit(controls, cbo.Hwnd);
                    }
                }
            }

            return rpt;
        }

        private static ControlInfo FindPairedEdit(List<ControlInfo> controls, ControlInfo lbl)
        {
            // First: exact same ParentHwnd or child container inside same ParentHwnd
            for (int i = 0; i < controls.Count; i++)
            {
                ControlInfo c = controls[i];
                if (!c.Visible) continue;
                if (c.ClassName.IndexOf("EDIT", StringComparison.OrdinalIgnoreCase) < 0) continue;
                if (c.Rect.Left <= lbl.Rect.Left) continue;
                if (Math.Abs(c.Rect.Top - lbl.Rect.Top) <= 12)
                {
                    if (c.ParentHwnd == lbl.ParentHwnd) return c;
                    ControlInfo p = FindByHwnd(controls, c.ParentHwnd);
                    if (p != null && p.ParentHwnd == lbl.ParentHwnd) return c;
                }
            }
            // Fallback: vertical overlap
            ControlInfo best = null;
            int bestDx = int.MaxValue;
            for (int i = 0; i < controls.Count; i++)
            {
                ControlInfo c = controls[i];
                if (!c.Visible) continue;
                if (c.ClassName.IndexOf("EDIT", StringComparison.OrdinalIgnoreCase) < 0) continue;
                if (c.Rect.Left > lbl.Rect.Left && Math.Abs(c.Rect.Top - lbl.Rect.Top) <= 12)
                {
                    int dx = c.Rect.Left - lbl.Rect.Right;
                    if (dx >= -20 && dx < bestDx)
                    {
                        bestDx = dx;
                        best = c;
                    }
                }
            }
            return best;
        }

        private static ControlInfo FindPairedCombo(List<ControlInfo> controls, ControlInfo lbl)
        {
            for (int i = 0; i < controls.Count; i++)
            {
                ControlInfo c = controls[i];
                if (!c.Visible) continue;
                if (c.ClassName.IndexOf("COMBOBOX", StringComparison.OrdinalIgnoreCase) < 0) continue;
                if (c.ParentHwnd == lbl.ParentHwnd && c.Rect.Left > lbl.Rect.Left)
                    return c;
            }
            ControlInfo best = null;
            int bestDx = int.MaxValue;
            for (int i = 0; i < controls.Count; i++)
            {
                ControlInfo c = controls[i];
                if (!c.Visible) continue;
                if (c.ClassName.IndexOf("COMBOBOX", StringComparison.OrdinalIgnoreCase) < 0) continue;
                if (c.Rect.Left > lbl.Rect.Left && Math.Abs(c.Rect.Top - lbl.Rect.Top) <= 12)
                {
                    int dx = c.Rect.Left - lbl.Rect.Right;
                    if (dx >= -20 && dx < bestDx)
                    {
                        bestDx = dx;
                        best = c;
                    }
                }
            }
            return best;
        }

        private static IntPtr FindChildEdit(List<ControlInfo> controls, IntPtr comboHwnd)
        {
            for (int i = 0; i < controls.Count; i++)
            {
                ControlInfo c = controls[i];
                if (c.ParentHwnd == comboHwnd &&
                    string.Equals(c.ClassName, "Edit", StringComparison.OrdinalIgnoreCase))
                    return c.Hwnd;
            }
            return IntPtr.Zero;
        }

        private static ControlInfo FindByHwnd(List<ControlInfo> controls, IntPtr hwnd)
        {
            for (int i = 0; i < controls.Count; i++)
            {
                if (controls[i].Hwnd == hwnd) return controls[i];
            }
            return null;
        }

        private static ControlInfo FindControlByName(List<ControlInfo> controls, string name)
        {
            ControlInfo hiddenFallback = null;
            for (int i = 0; i < controls.Count; i++)
            {
                if (string.Equals(controls[i].ControlName, name, StringComparison.OrdinalIgnoreCase))
                {
                    if (controls[i].Visible) return controls[i];
                    if (hiddenFallback == null) hiddenFallback = controls[i];
                }
            }
            return hiddenFallback;
        }

        public static ParsedReportResult FetchReportFromHis(
            IntPtr preferredHisHwnd,
            DateTime fromDate,
            DateTime toDate,
            bool includeUnapproved,
            bool autoReturnTab,
            string exportFolder,
            Action<string> reportProgress,
            CancellationToken ct)
        {
            Action<string> progress = delegate(string msg)
            {
                if (reportProgress != null) reportProgress(msg);
            };

            progress("Đang tìm cửa sổ eHospital...");
            LiveHisStatus status = InspectLiveHisReadOnly(preferredHisHwnd);
            if (!status.FoundHis)
                throw new InvalidOperationException("Không tìm thấy cửa sổ eHospital (BINHTHANH-PRODUCTION) đang mở.");

            int pid = status.Pid;
            IntPtr rootHwnd = status.RootHwnd;
            string loggedInDoctor = status.LoggedInDoctor ?? "";
            string originalTab = status.ActiveTabName ?? "";
            bool returnToRis03 = autoReturnTab &&
                                 !string.IsNullOrEmpty(originalTab) &&
                                 originalTab.IndexOf(ReportTabKeyword, StringComparison.OrdinalIgnoreCase) < 0;

            ct.ThrowIfCancellationRequested();

            string outPath = "";
            bool parsedOk = false;
            try
            {
                // Step 1: Ensure "THỰC THI BÁO CÁO" tab is active
                Rpt02Controls rpt = status.Rpt02;
                if (!status.HasRpt02)
                {
                    progress("Đang chuyển sang tab 'THỰC THI BÁO CÁO'...");
                    bool switched = false;
                    if (status.TabNavHwnd != IntPtr.Zero)
                    {
                        switched = Win32Helper.ActivateHisTab(status.TabNavHwnd, ReportTabKeyword, false);
                    }

                    if (!switched)
                    {
                        progress("Chưa mở tab Báo cáo — đang tự mở 'Báo cáo → Thực thi báo cáo'...");
                        switched = TryAutoOpenRpt02Tab(rootHwnd, pid, status.TabNavHwnd, progress, ct);
                    }

                    if (!switched)
                    {
                        throw new InvalidOperationException(
                            "Chưa mở tab 'THỰC THI BÁO CÁO' trên eHospital.\n\n" +
                            "Vui lòng mở sẵn 'Báo cáo → Thực thi báo cáo' trên eHospital (1 lần) rồi bấm 'Lấy dữ liệu từ HIS' lại.");
                    }

                    int waitedTab = 0;
                    while (waitedTab < 4500)
                    {
                        ct.ThrowIfCancellationRequested();
                        Thread.Sleep(120);
                        waitedTab += 120;
                        List<ControlInfo> cs = Win32Helper.ScanWindowControls(rootHwnd, pid, 0, true);
                        rpt = FindRpt02Controls(cs);
                        if (rpt.TxtTimHwnd != IntPtr.Zero && rpt.BtnExportHwnd != IntPtr.Zero)
                            break;
                    }
                    if (rpt.TxtTimHwnd == IntPtr.Zero || rpt.BtnExportHwnd == IntPtr.Zero)
                        throw new InvalidOperationException("Không nhận diện được các nút điều khiển trên màn hình 'THỰC THI BÁO CÁO'.");
                }

                ct.ThrowIfCancellationRequested();

                // Step 2: Ensure RIS00B0300302 is selected
                string currentSearch = (Win32Helper.GetWindowTextFast(rpt.TxtTimHwnd) ?? "").Trim();
                bool alreadySelected = currentSearch.IndexOf(ReportCode, StringComparison.OrdinalIgnoreCase) >= 0 && rpt.HasCoreParams;

                if (!alreadySelected)
                {
                    progress("Đang tìm báo cáo " + ReportCode + "...");
                    bool f1;
                    Win32Helper.TrySetFocusCrossThread(rootHwnd, rpt.TxtTimHwnd, out f1);
                    Win32Helper.SetEditTextReliable(rpt.TxtTimHwnd, ReportCode);
                    Thread.Sleep(450);

                    // Press Enter on search box
                    IntPtr res;
                    Win32Helper.SendMessageTimeout(rpt.TxtTimHwnd, Win32Helper.WM_KEYDOWN, (IntPtr)Win32Helper.VK_RETURN, IntPtr.Zero, Win32Helper.SMTO_ABORTIFHUNG, 150, out res);
                    Win32Helper.SendMessageTimeout(rpt.TxtTimHwnd, Win32Helper.WM_KEYUP, (IntPtr)Win32Helper.VK_RETURN, IntPtr.Zero, Win32Helper.SMTO_ABORTIFHUNG, 150, out res);
                    Thread.Sleep(400);

                    // Click matching node in TreeListView via MSAA if needed
                    if (rpt.TreeListViewHwnd != IntPtr.Zero)
                    {
                        TrySelectReportInTree(rpt.TreeListViewHwnd, ReportCode);
                    }

                    int waitParam = 0;
                    while (waitParam < 8000)
                    {
                        ct.ThrowIfCancellationRequested();
                        Thread.Sleep(150);
                        waitParam += 150;
                        List<ControlInfo> cs = Win32Helper.ScanWindowControls(rootHwnd, pid, 0, true);
                        rpt = FindRpt02Controls(cs);
                        if (rpt.HasCoreParams && rpt.BtnExportHwnd != IntPtr.Zero)
                            break;
                    }

                    if (!rpt.HasCoreParams)
                    {
                        throw new InvalidOperationException(
                            "Không chọn được báo cáo " + ReportCode + ".\n\n" +
                            "Vui lòng gõ 'RIS00B0300302' vào ô Tìm và bấm chọn báo cáo 1 lần trên eHospital rồi thử lại.");
                    }
                }

                ct.ThrowIfCancellationRequested();

                // Step 3: Fill parameters
                IntPtr focusAnchor = rpt.BtnExportHwnd != IntPtr.Zero ? rpt.BtnExportHwnd : rpt.TxtTimHwnd;

                progress("Đang đặt Từ ngày " + fromDate.ToString("dd/MM/yyyy") + " → Đến ngày " + toDate.ToString("dd/MM/yyyy") + "...");
                if (!Win32Helper.SetDateEntryText(rpt.DateFromHwnd, focusAnchor, fromDate))
                    throw new InvalidOperationException("Không đặt được tham số 'Từ ngày' trên màn hình báo cáo.");
                if (!Win32Helper.SetDateEntryText(rpt.DateToHwnd, focusAnchor, toDate))
                    throw new InvalidOperationException("Không đặt được tham số 'Đến ngày' trên màn hình báo cáo.");

                progress("Đang xóa lọc Nhóm dịch vụ & Người duyệt để lấy tất cả...");
                Win32Helper.ClearComboAndEdit(rpt.NhomDichVuComboHwnd, rpt.NhomDichVuEditHwnd, focusAnchor);
                Win32Helper.ClearComboAndEdit(rpt.NguoiDuyetComboHwnd, rpt.NguoiDuyetEditHwnd, focusAnchor);

                if (rpt.TrangThaiDuyetComboHwnd != IntPtr.Zero)
                {
                    if (includeUnapproved)
                    {
                        Win32Helper.ClearComboAndEdit(rpt.TrangThaiDuyetComboHwnd, rpt.TrangThaiDuyetEditHwnd, focusAnchor);
                    }
                    else
                    {
                        List<string> stateItems = Win32Helper.ReadComboItems(rpt.TrangThaiDuyetComboHwnd);
                        int approvedIdx = -1;
                        for (int i = 0; i < stateItems.Count; i++)
                        {
                            string norm = UltrasoundClassifier.NormalizeText(stateItems[i]);
                            if (norm == "da duyet" || norm.IndexOf("da duyet", StringComparison.Ordinal) >= 0)
                            {
                                approvedIdx = i;
                                break;
                            }
                        }
                        if (approvedIdx >= 0)
                            Win32Helper.SelectComboItem(rpt.TrangThaiDuyetComboHwnd, approvedIdx);
                    }
                }

                Thread.Sleep(150);
                ct.ThrowIfCancellationRequested();

                // Step 4: Prepare unique output file & click btnExport
                if (!Directory.Exists(exportFolder))
                    Directory.CreateDirectory(exportFolder);

                string outPathCandidate = Path.Combine(
                    exportFolder,
                    ReportCode + "_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".xlsx");
                outPath = outPathCandidate;
                if (File.Exists(outPath))
                {
                    try { File.Delete(outPath); } catch { }
                }

                HashSet<IntPtr> beforeWins = new HashSet<IntPtr>(Win32Helper.GetTopLevelWindowsForPid(pid));
                beforeWins.Add(rootHwnd);

                progress("Đang bấm 'Xuất excel' và chờ eHospital tạo dữ liệu...");
                Win32Helper.ClickControlAsync(rpt.BtnExportHwnd);

                bool savedDialogHandled = false;
                HashSet<IntPtr> handledDialogs = new HashSet<IntPtr>();
                int elapsed = 0;
                const int timeoutMs = 60000;
                const int pollMs = 150;

                while (elapsed < timeoutMs)
                {
                    ct.ThrowIfCancellationRequested();
                    Thread.Sleep(pollMs);
                    elapsed += pollMs;

                    // Check if file finished writing after save dialog was submitted
                    if (savedDialogHandled && File.Exists(outPath))
                    {
                        long sz1 = 0;
                        try { sz1 = new FileInfo(outPath).Length; } catch { sz1 = 0; }
                        if (sz1 > 1024)
                        {
                            Thread.Sleep(250);
                            long sz2 = 0;
                            try { sz2 = new FileInfo(outPath).Length; } catch { sz2 = 0; }
                            if (sz2 == sz1 && CanOpenFileRead(outPath))
                            {
                                break;
                            }
                        }
                    }

                    List<IntPtr> topWins = Win32Helper.GetTopLevelWindowsForPid(pid);
                    for (int i = 0; i < topWins.Count; i++)
                    {
                        IntPtr w = topWins[i];
                        if (w == rootHwnd || beforeWins.Contains(w) || handledDialogs.Contains(w)) continue;
                        if (!Win32Helper.IsWindow(w) || !Win32Helper.IsWindowVisible(w)) continue;

                        string cls = Win32Helper.GetWindowClassName(w);
                        string title = (Win32Helper.GetWindowTextFast(w) ?? "").Trim();

                        // Handle standard SaveFileDialog (#32770)
                        if (cls == "#32770" && !savedDialogHandled)
                        {
                            List<ControlInfo> dlgCtrls = Win32Helper.ScanWindowControls(w, pid, 0, true);
                            ControlInfo fileEdit = FindSaveDialogFileNameEdit(dlgCtrls);
                            ControlInfo saveBtn = FindSaveDialogSaveButton(dlgCtrls);
                            if (fileEdit != null && saveBtn != null)
                            {
                                progress("Đang lưu file Excel tạm...");
                                Win32Helper.SetEditTextReliable(fileEdit.Hwnd, outPath);
                                Thread.Sleep(120);
                                Win32Helper.ClickControlAsync(saveBtn.Hwnd);
                                savedDialogHandled = true;
                                handledDialogs.Add(w);
                                continue;
                            }
                        }

                        List<ControlInfo> cs = Win32Helper.ScanWindowControls(w, pid, 40, true);
                        if (IsLoadingWindow(title, cs))
                        {
                            if (elapsed > timeoutMs - 8000) elapsed = timeoutMs - 8000;
                            continue;
                        }

                        string msgText = ExtractMessageText(cs);
                        if (cls == "#32770" || IsBubbleForm(cs))
                        {
                            // Overwrite confirm after Save
                            ControlInfo yesBtn = FindButtonByText(cs, "Yes", "Có");
                            if (savedDialogHandled && yesBtn != null && !LooksLikeErrorMessage(msgText))
                            {
                                Win32Helper.ClickControlAsync(yesBtn.Hwnd);
                                handledDialogs.Add(w);
                                continue;
                            }

                            // Success message after save
                            ControlInfo okBtn = FindButtonByText(cs, "OK", "Đồng ý");
                            if (savedDialogHandled && okBtn != null && !LooksLikeErrorMessage(msgText))
                            {
                                Win32Helper.ClickControlAsync(okBtn.Hwnd);
                                handledDialogs.Add(w);
                                continue;
                            }

                            // Error / no data message
                            if (!string.IsNullOrEmpty(msgText) && (LooksLikeErrorMessage(msgText) || !savedDialogHandled))
                            {
                                if (okBtn != null) Win32Helper.ClickControlAsync(okBtn.Hwnd);
                                throw new InvalidOperationException("eHospital báo lỗi khi xuất báo cáo: " + msgText);
                            }
                        }
                    }
                }

                if (!File.Exists(outPath))
                {
                    throw new TimeoutException(
                        savedDialogHandled
                            ? "Đã bấm Lưu nhưng file Excel chưa xuất xong sau 60 giây."
                            : "Quá thời gian chờ hộp thoại lưu file Excel từ eHospital (60 giây).");
                }

                progress("Đang đọc và phân loại dữ liệu...");
                ParsedReportResult parsed = RisExcelParser.ParseFile(outPath);
                parsedOk = true;
                parsed.LoggedInDoctor = loggedInDoctor;
                return parsed;
            }
            finally
            {
                if (!parsedOk && !string.IsNullOrEmpty(outPath) && File.Exists(outPath))
                {
                    try
                    {
                        FileInfo fi = new FileInfo(outPath);
                        if (fi.Length == 0 || !CanOpenFileRead(outPath))
                            File.Delete(outPath);
                    }
                    catch
                    {
                    }
                }
                if (returnToRis03 && status.TabNavHwnd != IntPtr.Zero && Win32Helper.IsWindow(status.TabNavHwnd))
                {
                    try
                    {
                        string restoreTarget = originalTab.IndexOf(Ris03TabKeyword, StringComparison.OrdinalIgnoreCase) >= 0
                            ? Ris03TabKeyword
                            : originalTab;
                        Win32Helper.ActivateHisTab(status.TabNavHwnd, restoreTarget, false);
                    }
                    catch
                    {
                    }
                }
            }
        }

        public static bool TryFindMenuReportItemReadOnly(IntPtr rootHwnd, int pid)
        {
            if (rootHwnd == IntPtr.Zero || pid <= 0 || !Win32Helper.IsWindow(rootHwnd))
                return false;

            List<ControlInfo> allCtrls = Win32Helper.ScanWindowControls(rootHwnd, pid, 0, false);
            ControlInfo menu1 = FindControlByName(allCtrls, "menu1");
            if (menu1 == null || menu1.Hwnd == IntPtr.Zero)
                return false;

            return Win32Helper.TryFindToolStripTopItemReadOnly(menu1.Hwnd, "bao cao");
        }

        private static bool IsRpt02Ready(IntPtr rootHwnd, int pid, IntPtr tabNavHwnd)
        {
            if (tabNavHwnd != IntPtr.Zero && Win32Helper.IsWindow(tabNavHwnd))
            {
                List<HisTabItem> tabs = Win32Helper.GetHisTabs(tabNavHwnd);
                bool hasTab = false;
                bool isActive = false;
                for (int i = 0; i < tabs.Count; i++)
                {
                    if ((tabs[i].Name ?? "").IndexOf(ReportTabKeyword, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        hasTab = true;
                        isActive = tabs[i].IsActive;
                        break;
                    }
                }
                if (hasTab && !isActive)
                {
                    Win32Helper.ActivateHisTab(tabNavHwnd, ReportTabKeyword, false);
                    Thread.Sleep(200);
                }
            }

            List<ControlInfo> cs = Win32Helper.ScanWindowControls(rootHwnd, pid, 0, true);
            Rpt02Controls rpt = FindRpt02Controls(cs);
            return rpt.TxtTimHwnd != IntPtr.Zero && rpt.BtnExportHwnd != IntPtr.Zero;
        }

        private static bool PollForRpt02Ready(IntPtr rootHwnd, int pid, IntPtr tabNavHwnd, int timeoutMs, CancellationToken ct)
        {
            int elapsed = 0;
            while (elapsed < timeoutMs)
            {
                ct.ThrowIfCancellationRequested();
                Thread.Sleep(150);
                elapsed += 150;
                if (IsRpt02Ready(rootHwnd, pid, tabNavHwnd))
                    return true;
            }
            return false;
        }

        private static bool TryAutoOpenRpt02Tab(IntPtr rootHwnd, int pid, IntPtr tabNavHwnd, Action<string> progress, CancellationToken ct)
        {
            // Attempt 1: Direct MSAA submenu invoke without switching tabs
            List<ControlInfo> allCtrls = Win32Helper.ScanWindowControls(rootHwnd, pid, 0, false);
            ControlInfo menu1 = FindControlByName(allCtrls, "menu1");
            if (menu1 != null && menu1.Hwnd != IntPtr.Zero)
            {
                if (Win32Helper.TryInvokeToolStripMenuPath(menu1.Hwnd, "bao cao", "thuc thi bao cao"))
                {
                    if (PollForRpt02Ready(rootHwnd, pid, tabNavHwnd, 2000, ct))
                        return true;
                }
            }

            ct.ThrowIfCancellationRequested();

            // Attempt 2: Activate Home tab -> invoke submenu or click TilePanel button
            if (tabNavHwnd != IntPtr.Zero)
            {
                if (progress != null) progress("Đang mở trang chủ eHospital để chọn 'Thực thi báo cáo'...");
                Win32Helper.ActivateHomeTab(tabNavHwnd);
                Thread.Sleep(350);
            }

            allCtrls = Win32Helper.ScanWindowControls(rootHwnd, pid, 0, false);
            menu1 = FindControlByName(allCtrls, "menu1");
            if (menu1 != null && menu1.Hwnd != IntPtr.Zero)
            {
                if (Win32Helper.TryInvokeToolStripMenuPath(menu1.Hwnd, "bao cao", "thuc thi bao cao"))
                {
                    if (PollForRpt02Ready(rootHwnd, pid, tabNavHwnd, 1500, ct))
                        return true;
                }

                if (Win32Helper.TryInvokeToolStripTopItem(menu1.Hwnd, "bao cao"))
                {
                    Thread.Sleep(450);
                    List<ControlInfo> visCtrls = Win32Helper.ScanWindowControls(rootHwnd, pid, 0, true);
                    ControlInfo tilePanel = FindControlByName(visCtrls, "TilePanel");
                    ControlInfo targetBtn = null;
                    for (int i = 0; i < visCtrls.Count; i++)
                    {
                        ControlInfo c = visCtrls[i];
                        if (!c.Visible || !c.Enabled) continue;
                        if (c.ClassName == null || c.ClassName.IndexOf("BUTTON", StringComparison.OrdinalIgnoreCase) < 0) continue;
                        if (UltrasoundClassifier.NormalizeText(c.Text) == "thuc thi bao cao")
                        {
                            if (tilePanel != null && c.ParentHwnd == tilePanel.Hwnd)
                            {
                                targetBtn = c;
                                break;
                            }
                            if (targetBtn == null) targetBtn = c;
                        }
                    }

                    if (targetBtn != null)
                    {
                        Win32Helper.ClickControlAsync(targetBtn.Hwnd);
                        if (PollForRpt02Ready(rootHwnd, pid, tabNavHwnd, 3500, ct))
                            return true;
                    }
                }
            }

            return false;
        }

        private static bool TrySelectReportInTree(IntPtr treeHwnd, string reportCode)
        {
            if (treeHwnd == IntPtr.Zero || !Win32Helper.IsWindow(treeHwnd) || !Win32Helper.IsWindowResponsive(treeHwnd, 120))
                return false;

            IAccessible root = null;
            IAccessible hit = null;
            try
            {
                Guid iid = Win32Helper.IID_IAccessible;
                object obj;
                if (Win32Helper.AccessibleObjectFromWindow(treeHwnd, Win32Helper.OBJID_CLIENT, ref iid, out obj) != 0 || !(obj is IAccessible))
                    return false;

                root = (IAccessible)obj;
                hit = FindAccessibleByText(root, reportCode, 0, 5);
                if (hit != null)
                {
                    int x = 0, y = 0, w = 0, h = 0;
                    try { hit.accLocation(out x, out y, out w, out h, 0); } catch { }
                    if (w > 0 && h > 0)
                    {
                        Win32Helper.POINT pt = new Win32Helper.POINT { X = x + Math.Min(60, w / 2), Y = y + h / 2 };
                        if (Win32Helper.ScreenToClient(treeHwnd, ref pt))
                        {
                            IntPtr lp = Win32Helper.MakeLParam(pt.X, pt.Y);
                            Win32Helper.PostMessage(treeHwnd, Win32Helper.WM_LBUTTONDOWN, (IntPtr)1, lp);
                            Thread.Sleep(25);
                            Win32Helper.PostMessage(treeHwnd, Win32Helper.WM_LBUTTONUP, IntPtr.Zero, lp);
                            Thread.Sleep(200);
                            return true;
                        }
                    }
                }
            }
            catch
            {
            }
            finally
            {
                if (hit != null && !object.ReferenceEquals(hit, root))
                    Win32Helper.SafeReleaseCom(hit);
                Win32Helper.SafeReleaseCom(root);
            }
            return false;
        }

        private static IAccessible FindAccessibleByText(IAccessible node, string needle, int depth, int maxDepth)
        {
            if (node == null || depth > maxDepth) return null;
            try
            {
                string nm = "";
                try { nm = node.get_accName(0) ?? ""; } catch { }
                if (nm.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0)
                    return node;

                string val = "";
                try { val = node.get_accValue(0) ?? ""; } catch { }
                if (val.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0)
                    return node;

                int cnt = 0;
                try { cnt = node.accChildCount; } catch { cnt = 0; }
                int limit = Math.Min(cnt, 100);
                for (int i = 1; i <= limit; i++)
                {
                    object ch = null;
                    try { ch = node.get_accChild(i); } catch { }
                    IAccessible ca = ch as IAccessible;
                    if (ca != null)
                    {
                        IAccessible found = FindAccessibleByText(ca, needle, depth + 1, maxDepth);
                        if (found != null)
                        {
                            if (!object.ReferenceEquals(found, ca))
                                Win32Helper.SafeReleaseCom(ca);
                            return found;
                        }
                        Win32Helper.SafeReleaseCom(ca);
                    }
                }
            }
            catch
            {
            }
            return null;
        }

        private static ControlInfo FindSaveDialogFileNameEdit(List<ControlInfo> dlgCtrls)
        {
            // Prefer classic Edit control IDs 1001 (ComboBoxEx32 child) or 1148
            for (int i = 0; i < dlgCtrls.Count; i++)
            {
                ControlInfo c = dlgCtrls[i];
                if (!c.Visible || !c.Enabled) continue;
                if (c.ClassName.IndexOf("EDIT", StringComparison.OrdinalIgnoreCase) >= 0 &&
                    (c.CtrlId == 1001 || c.CtrlId == 1148))
                    return c;
            }
            // Fallback: visible enabled Edit whose text mentions .xlsx / CLS / RIS00B
            for (int i = 0; i < dlgCtrls.Count; i++)
            {
                ControlInfo c = dlgCtrls[i];
                if (!c.Visible || !c.Enabled) continue;
                if (c.ClassName.IndexOf("EDIT", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    string t = c.Text ?? "";
                    if (t.IndexOf(".xlsx", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        t.IndexOf("CLS", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        t.IndexOf("RIS00B", StringComparison.OrdinalIgnoreCase) >= 0)
                        return c;
                }
            }
            return null;
        }

        private static ControlInfo FindSaveDialogSaveButton(List<ControlInfo> dlgCtrls)
        {
            for (int i = 0; i < dlgCtrls.Count; i++)
            {
                ControlInfo c = dlgCtrls[i];
                if (!c.Visible || !c.Enabled) continue;
                if (c.ClassName.IndexOf("BUTTON", StringComparison.OrdinalIgnoreCase) >= 0 && c.CtrlId == 1)
                    return c;
            }
            return FindButtonByText(dlgCtrls, "Save", "Lưu", "&Save", "&Lưu");
        }

        private static ControlInfo FindButtonByText(List<ControlInfo> controls, params string[] names)
        {
            for (int i = 0; i < controls.Count; i++)
            {
                ControlInfo c = controls[i];
                if (!c.Visible || !c.Enabled) continue;
                if (c.ClassName.IndexOf("BUTTON", StringComparison.OrdinalIgnoreCase) < 0) continue;
                string t = (c.Text ?? "").Trim();
                for (int n = 0; n < names.Length; n++)
                {
                    if (string.Equals(t, names[n], StringComparison.OrdinalIgnoreCase))
                        return c;
                }
            }
            return null;
        }

        private static bool IsBubbleForm(List<ControlInfo> controls)
        {
            for (int i = 0; i < controls.Count; i++)
            {
                if (string.Equals(controls[i].ControlName, "lblMessage", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        private static bool IsLoadingWindow(string title, List<ControlInfo> controls)
        {
            if (title.IndexOf("Please Wait", StringComparison.OrdinalIgnoreCase) >= 0 ||
                title.IndexOf("Loading", StringComparison.OrdinalIgnoreCase) >= 0 ||
                title.IndexOf("Vui lòng đợi", StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
            for (int i = 0; i < controls.Count; i++)
            {
                string t = (controls[i].Text ?? "").Trim();
                if (t.IndexOf("Loading ...", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    t.IndexOf("Please Wait", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    t.IndexOf("Vui lòng đợi", StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }
            return false;
        }

        private static string ExtractMessageText(List<ControlInfo> controls)
        {
            ControlInfo lbl = FindControlByName(controls, "lblMessage");
            if (lbl != null && !string.IsNullOrEmpty(lbl.Text))
                return lbl.Text.Trim();

            List<string> parts = new List<string>();
            for (int i = 0; i < controls.Count; i++)
            {
                if (controls[i].ClassName.IndexOf("STATIC", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    string t = (controls[i].Text ?? "").Trim();
                    if (t.Length > 2) parts.Add(t);
                }
            }
            return string.Join(" ", parts.ToArray());
        }

        private static bool LooksLikeErrorMessage(string msg)
        {
            if (string.IsNullOrEmpty(msg)) return false;
            string norm = UltrasoundClassifier.NormalizeText(msg);
            return norm.IndexOf("khong co du lieu", StringComparison.Ordinal) >= 0 ||
                   norm.IndexOf("loi", StringComparison.Ordinal) >= 0 ||
                   norm.IndexOf("that bai", StringComparison.Ordinal) >= 0 ||
                   norm.IndexOf("khong the", StringComparison.Ordinal) >= 0 ||
                   norm.IndexOf("khong tim thay", StringComparison.Ordinal) >= 0 ||
                   norm.IndexOf("error", StringComparison.Ordinal) >= 0;
        }

        private static bool CanOpenFileRead(string path)
        {
            try
            {
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    return fs.Length > 0;
                }
            }
            catch
            {
                return false;
            }
        }
    }
}
