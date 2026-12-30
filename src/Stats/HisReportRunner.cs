using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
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
        public bool IsHidden;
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
        private static readonly ConcurrentDictionary<int, bool> _hiddenExportUnsupportedPids = new ConcurrentDictionary<int, bool>();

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
            return FindRpt02Controls(controls, false);
        }

        private static bool IsDescendantOf(IntPtr child, IntPtr ancestor, Dictionary<IntPtr, IntPtr> parentMap, int maxDepth)
        {
            if (child == IntPtr.Zero || ancestor == IntPtr.Zero || parentMap == null)
                return false;
            IntPtr cur = child;
            for (int depth = 0; depth < maxDepth; depth++)
            {
                IntPtr parent;
                if (!parentMap.TryGetValue(cur, out parent) || parent == IntPtr.Zero)
                    return false;
                if (parent == ancestor)
                    return true;
                cur = parent;
            }
            return false;
        }

        private static ControlInfo FindControlByNameInSubtree(
            List<ControlInfo> controls,
            string name,
            IntPtr scopeRoot,
            Dictionary<IntPtr, IntPtr> parentMap)
        {
            if (scopeRoot == IntPtr.Zero)
                return FindControlByName(controls, name);

            ControlInfo hiddenFallback = null;
            for (int i = 0; i < controls.Count; i++)
            {
                ControlInfo c = controls[i];
                if (!string.Equals(c.ControlName, name, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!IsDescendantOf(c.Hwnd, scopeRoot, parentMap, 12))
                    continue;
                if (c.Visible) return c;
                if (hiddenFallback == null) hiddenFallback = c;
            }
            return hiddenFallback;
        }

        private static IntPtr FindTabPageForChild(IntPtr childHwnd, IntPtr tabNavHwnd, Dictionary<IntPtr, IntPtr> parentMap)
        {
            if (childHwnd == IntPtr.Zero || tabNavHwnd == IntPtr.Zero || parentMap == null)
                return IntPtr.Zero;
            IntPtr cur = childHwnd;
            for (int depth = 0; depth < 12; depth++)
            {
                IntPtr parent;
                if (!parentMap.TryGetValue(cur, out parent) || parent == IntPtr.Zero)
                    return IntPtr.Zero;
                if (parent == tabNavHwnd)
                    return cur;
                cur = parent;
            }
            return IntPtr.Zero;
        }

        public static Rpt02Controls FindRpt02Controls(List<ControlInfo> controls, bool allowHidden)
        {
            Rpt02Controls rpt = new Rpt02Controls();
            Dictionary<IntPtr, IntPtr> parentMap = new Dictionary<IntPtr, IntPtr>(controls.Count);
            for (int i = 0; i < controls.Count; i++)
            {
                if (controls[i].Hwnd != IntPtr.Zero)
                    parentMap[controls[i].Hwnd] = controls[i].ParentHwnd;
            }

            ControlInfo tabNav = FindControlByName(controls, "tabNav");
            if (tabNav != null) rpt.TabNavHwnd = tabNav.Hwnd;

            ControlInfo lbUser = FindControlByName(controls, "lbUser");
            if (lbUser != null) rpt.UserLabelHwnd = lbUser.Hwnd;

            // Identify RPT02 tab page when tabNav is present so hidden RPT02 lookup never mixes with RIS03
            IntPtr rptTabPage = IntPtr.Zero;
            if (tabNav != null)
            {
                for (int i = 0; i < controls.Count; i++)
                {
                    ControlInfo c = controls[i];
                    if (c.ParentHwnd == tabNav.Hwnd &&
                        (c.Text ?? "").IndexOf(ReportTabKeyword, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        rptTabPage = c.Hwnd;
                        break;
                    }
                }
            }

            // Find main outer DynamicLayoutPanel (prefer inside rptTabPage if known)
            ControlInfo mainDynPanel = null;
            for (int i = 0; i < controls.Count; i++)
            {
                ControlInfo c = controls[i];
                if (!allowHidden && !c.Visible) continue;
                if (string.Equals(c.ControlName, "DynamicLayoutPanel", StringComparison.OrdinalIgnoreCase) &&
                    c.ClassName.IndexOf("Window.", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    if (rptTabPage != IntPtr.Zero && !IsDescendantOf(c.Hwnd, rptTabPage, parentMap, 12))
                        continue;
                    if (mainDynPanel == null || (c.Rect.Width * c.Rect.Height > mainDynPanel.Rect.Width * mainDynPanel.Rect.Height))
                        mainDynPanel = c;
                }
            }
            if (mainDynPanel == null && rptTabPage != IntPtr.Zero)
            {
                for (int i = 0; i < controls.Count; i++)
                {
                    ControlInfo c = controls[i];
                    if (!allowHidden && !c.Visible) continue;
                    if (string.Equals(c.ControlName, "DynamicLayoutPanel", StringComparison.OrdinalIgnoreCase) &&
                        c.ClassName.IndexOf("Window.", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        if (mainDynPanel == null || (c.Rect.Width * c.Rect.Height > mainDynPanel.Rect.Width * mainDynPanel.Rect.Height))
                            mainDynPanel = c;
                    }
                }
            }
            if (rptTabPage == IntPtr.Zero && tabNav != null && mainDynPanel != null)
            {
                rptTabPage = FindTabPageForChild(mainDynPanel.Hwnd, tabNav.Hwnd, parentMap);
            }
            if (mainDynPanel != null)
                rpt.DynamicLayoutPanelHwnd = mainDynPanel.Hwnd;

            ControlInfo txtTim = FindControlByNameInSubtree(controls, "txtTim", rptTabPage, parentMap) ?? FindControlByName(controls, "txtTim");
            if (txtTim != null) rpt.TxtTimHwnd = txtTim.Hwnd;

            ControlInfo tree = FindControlByNameInSubtree(controls, "TreeListView", rptTabPage, parentMap) ?? FindControlByName(controls, "TreeListView");
            if (tree != null) rpt.TreeListViewHwnd = tree.Hwnd;

            ControlInfo btnExport = FindControlByNameInSubtree(controls, "btnExport", rptTabPage, parentMap) ?? FindControlByName(controls, "btnExport");
            if (btnExport != null)
            {
                rpt.BtnExportHwnd = btnExport.Hwnd;
                rpt.BtnExportEnabled = btnExport.Enabled;
                rpt.IsHidden = !btnExport.Visible;
            }

            ControlInfo btnExportRaw = FindControlByNameInSubtree(controls, "btnExportRaw", rptTabPage, parentMap) ?? FindControlByName(controls, "btnExportRaw");
            if (btnExportRaw != null) rpt.BtnExportRawHwnd = btnExportRaw.Hwnd;

            // Parameter rows live inside DynamicLayoutPanel
            IntPtr dynScope = (mainDynPanel != null) ? mainDynPanel.Hwnd : IntPtr.Zero;
            for (int i = 0; i < controls.Count; i++)
            {
                ControlInfo lbl = controls[i];
                if (!allowHidden && !lbl.Visible) continue;
                if (lbl.ClassName.IndexOf("STATIC", StringComparison.OrdinalIgnoreCase) < 0) continue;

                // Restrict strictly to descendants of mainDynPanel (and within its bounds) so overlapping RIS03 labels never hijack hidden RPT02 params
                if (mainDynPanel != null)
                {
                    if (!IsDescendantOf(lbl.Hwnd, dynScope, parentMap, 8))
                        continue;
                    if (lbl.Rect.Left < mainDynPanel.Rect.Left - 5 || lbl.Rect.Right > mainDynPanel.Rect.Right + 5 ||
                        lbl.Rect.Top < mainDynPanel.Rect.Top - 5 || lbl.Rect.Bottom > mainDynPanel.Rect.Bottom + 5)
                        continue;
                }

                string norm = UltrasoundClassifier.NormalizeText(lbl.Text);
                if (norm == "tu ngay")
                {
                    ControlInfo edit = FindPairedEdit(controls, lbl, allowHidden, dynScope, parentMap);
                    if (edit != null) rpt.DateFromHwnd = edit.Hwnd;
                }
                else if (norm == "den ngay")
                {
                    ControlInfo edit = FindPairedEdit(controls, lbl, allowHidden, dynScope, parentMap);
                    if (edit != null) rpt.DateToHwnd = edit.Hwnd;
                }
                else if (norm == "nhomdichvu" || norm == "nhom dich vu")
                {
                    ControlInfo cbo = FindPairedCombo(controls, lbl, allowHidden, dynScope, parentMap);
                    if (cbo != null)
                    {
                        rpt.NhomDichVuComboHwnd = cbo.Hwnd;
                        rpt.NhomDichVuEditHwnd = FindChildEdit(controls, cbo.Hwnd);
                    }
                }
                else if (norm == "nguoi duyet" || norm == "nguoiduyet")
                {
                    ControlInfo cbo = FindPairedCombo(controls, lbl, allowHidden, dynScope, parentMap);
                    if (cbo != null)
                    {
                        rpt.NguoiDuyetComboHwnd = cbo.Hwnd;
                        rpt.NguoiDuyetEditHwnd = FindChildEdit(controls, cbo.Hwnd);
                    }
                }
                else if (norm == "da duyet" || norm == "trang thai duyet" || norm == "trangthaiduyet")
                {
                    ControlInfo cbo = FindPairedCombo(controls, lbl, allowHidden, dynScope, parentMap);
                    if (cbo != null)
                    {
                        rpt.TrangThaiDuyetComboHwnd = cbo.Hwnd;
                        rpt.TrangThaiDuyetEditHwnd = FindChildEdit(controls, cbo.Hwnd);
                    }
                }
            }

            return rpt;
        }

        public static bool CanUseHiddenFastReExport(
            Rpt02Controls rpt,
            string txtTimText,
            string dateFromText,
            string dateToText,
            string nhomText,
            string nguoiDuyetText,
            string trangThaiText,
            DateTime fromDate,
            DateTime toDate,
            bool includeUnapproved)
        {
            if (rpt == null || !rpt.HasCoreParams || rpt.BtnExportHwnd == IntPtr.Zero || !rpt.BtnExportEnabled)
                return false;
            if ((txtTimText ?? "").IndexOf(ReportCode, StringComparison.OrdinalIgnoreCase) < 0)
                return false;
            if (!Win32Helper.MatchesDateDay(dateFromText, fromDate) ||
                !Win32Helper.MatchesDateDay(dateToText, toDate))
                return false;
            if (!string.IsNullOrWhiteSpace(nhomText) || !string.IsNullOrWhiteSpace(nguoiDuyetText))
                return false;
            if (rpt.TrangThaiDuyetComboHwnd != IntPtr.Zero)
            {
                if (includeUnapproved)
                {
                    if (!string.IsNullOrWhiteSpace(trangThaiText))
                        return false;
                }
                else
                {
                    string stNorm = UltrasoundClassifier.NormalizeText(trangThaiText);
                    if (stNorm.IndexOf("da duyet", StringComparison.Ordinal) < 0)
                        return false;
                }
            }
            return true;
        }

        private static string ReadComboEffectiveText(IntPtr comboHwnd, IntPtr editHwnd)
        {
            string cText = (comboHwnd != IntPtr.Zero) ? (Win32Helper.GetWindowTextFast(comboHwnd) ?? "").Trim() : "";
            if (!string.IsNullOrEmpty(cText)) return cText;
            if (editHwnd != IntPtr.Zero)
                return (Win32Helper.GetWindowTextFast(editHwnd) ?? "").Trim();
            return "";
        }

        private static ControlInfo FindPairedEdit(List<ControlInfo> controls, ControlInfo lbl, bool allowHidden, IntPtr scopeRoot, Dictionary<IntPtr, IntPtr> parentMap)
        {
            // First: exact same ParentHwnd or child container inside same ParentHwnd
            for (int i = 0; i < controls.Count; i++)
            {
                ControlInfo c = controls[i];
                if (!allowHidden && !c.Visible) continue;
                if (c.ClassName.IndexOf("EDIT", StringComparison.OrdinalIgnoreCase) < 0) continue;
                if (scopeRoot != IntPtr.Zero && !IsDescendantOf(c.Hwnd, scopeRoot, parentMap, 8)) continue;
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
                if (!allowHidden && !c.Visible) continue;
                if (c.ClassName.IndexOf("EDIT", StringComparison.OrdinalIgnoreCase) < 0) continue;
                if (scopeRoot != IntPtr.Zero && !IsDescendantOf(c.Hwnd, scopeRoot, parentMap, 8)) continue;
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

        private static ControlInfo FindPairedCombo(List<ControlInfo> controls, ControlInfo lbl, bool allowHidden, IntPtr scopeRoot, Dictionary<IntPtr, IntPtr> parentMap)
        {
            for (int i = 0; i < controls.Count; i++)
            {
                ControlInfo c = controls[i];
                if (!allowHidden && !c.Visible) continue;
                if (c.ClassName.IndexOf("COMBOBOX", StringComparison.OrdinalIgnoreCase) < 0) continue;
                if (scopeRoot != IntPtr.Zero && !IsDescendantOf(c.Hwnd, scopeRoot, parentMap, 8)) continue;
                if (c.ParentHwnd == lbl.ParentHwnd && c.Rect.Left > lbl.Rect.Left)
                    return c;
            }
            ControlInfo best = null;
            int bestDx = int.MaxValue;
            for (int i = 0; i < controls.Count; i++)
            {
                ControlInfo c = controls[i];
                if (!allowHidden && !c.Visible) continue;
                if (c.ClassName.IndexOf("COMBOBOX", StringComparison.OrdinalIgnoreCase) < 0) continue;
                if (scopeRoot != IntPtr.Zero && !IsDescendantOf(c.Hwnd, scopeRoot, parentMap, 8)) continue;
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
            return FetchReportFromHis(
                preferredHisHwnd,
                fromDate,
                toDate,
                includeUnapproved,
                autoReturnTab,
                true,
                null,
                exportFolder,
                reportProgress,
                ct);
        }

        public static void ComputeExportTimeouts(DateTime fromDate, DateTime toDate, out int idleTimeoutMs, out int hardMaxTimeoutMs)
        {
            int rangeDays = (toDate.Date - fromDate.Date).Days + 1;
            if (rangeDays < 1) rangeDays = 1;
            if (rangeDays <= 1)
            {
                idleTimeoutMs = 90000;
                hardMaxTimeoutMs = 240000;
            }
            else if (rangeDays <= 7)
            {
                idleTimeoutMs = 180000;
                hardMaxTimeoutMs = 420000;
            }
            else if (rangeDays <= 16)
            {
                idleTimeoutMs = 300000;
                hardMaxTimeoutMs = 720000;
            }
            else
            {
                idleTimeoutMs = 480000;
                hardMaxTimeoutMs = 1200000;
            }
        }

        public static string FormatElapsedMmSs(TimeSpan elapsed)
        {
            if (elapsed < TimeSpan.Zero) elapsed = TimeSpan.Zero;
            int totalSec = (int)elapsed.TotalSeconds;
            int mins = totalSec / 60;
            int secs = totalSec % 60;
            return string.Format("{0:00}:{1:00}", mins, secs);
        }

        public static bool IsExcelFileWriteComplete(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
                return false;
            try
            {
                FileInfo fi = new FileInfo(path);
                if (fi.Length < 256)
                    return false;
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    if (fs.Length < 256)
                        return false;
                    using (ZipArchive zip = new ZipArchive(fs, ZipArchiveMode.Read, false))
                    {
                        return zip.Entries.Count > 0;
                    }
                }
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
            catch (InvalidDataException) { return false; }
            catch { return false; }
        }

        public static bool IsOpenExportedFilePrompt(string msgText)
        {
            if (string.IsNullOrEmpty(msgText)) return false;
            string norm = UltrasoundClassifier.NormalizeText(msgText);
            return norm.IndexOf("mo file", StringComparison.Ordinal) >= 0 ||
                   norm.IndexOf("mo tep", StringComparison.Ordinal) >= 0 ||
                   norm.IndexOf("open file", StringComparison.Ordinal) >= 0 ||
                   norm.IndexOf("xem file", StringComparison.Ordinal) >= 0;
        }

        public class ImagingGroupOption
        {
            public string Key { get; set; }
            public string DisplayName { get; set; }

            public ImagingGroupOption(string key, string displayName)
            {
                Key = key;
                DisplayName = displayName;
            }
        }

        public class MatchedComboGroup
        {
            public string Key { get; set; }
            public string DisplayName { get; set; }
            public int ComboIndex { get; set; }
            public string RawComboText { get; set; }
        }

        private enum ExportWaitOutcome
        {
            Exported,
            NoResponse,
            NoData
        }

        private static readonly ImagingGroupOption[] _imagingGroupOptions = new ImagingGroupOption[]
        {
            new ImagingGroupOption("SA", "Siêu âm"),
            new ImagingGroupOption("SA_TIM", "Siêu âm tim Doppler màu"),
            new ImagingGroupOption("XQ_KTS", "X-Quang (KTS)"),
            new ImagingGroupOption("XQ", "X-Quang"),
            new ImagingGroupOption("CT", "CT-Scanner"),
            new ImagingGroupOption("MRI", "MRI")
        };

        public static ImagingGroupOption[] GetImagingGroupOptions()
        {
            ImagingGroupOption[] copy = new ImagingGroupOption[_imagingGroupOptions.Length];
            for (int i = 0; i < _imagingGroupOptions.Length; i++)
                copy[i] = new ImagingGroupOption(_imagingGroupOptions[i].Key, _imagingGroupOptions[i].DisplayName);
            return copy;
        }

        public static string NormalizeGroupComboKey(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            string norm = UltrasoundClassifier.NormalizeText(text);
            System.Text.StringBuilder sb = new System.Text.StringBuilder(norm.Length);
            bool prevSpace = false;
            for (int i = 0; i < norm.Length; i++)
            {
                char ch = norm[i];
                if (char.IsWhiteSpace(ch))
                {
                    if (sb.Length > 0 && !prevSpace)
                    {
                        sb.Append(' ');
                        prevSpace = true;
                    }
                }
                else if (ch == '-')
                {
                    if (sb.Length > 0 && sb[sb.Length - 1] == ' ')
                        sb.Length = sb.Length - 1;
                    sb.Append('-');
                    prevSpace = false;
                }
                else
                {
                    if (prevSpace && sb.Length > 0 && sb[sb.Length - 1] == '-')
                    {
                        // drop space immediately after '-'
                    }
                    else if (prevSpace)
                    {
                        // already appended single space
                    }
                    sb.Append(ch);
                    prevSpace = false;
                }
            }
            string res = sb.ToString().Trim();
            while (res.IndexOf("- ", StringComparison.Ordinal) >= 0)
                res = res.Replace("- ", "-");
            while (res.IndexOf(" -", StringComparison.Ordinal) >= 0)
                res = res.Replace(" -", "-");
            return res;
        }

        private static string ClassifyComboItemGroupKey(string rawText)
        {
            string key = NormalizeGroupComboKey(rawText);
            if (string.IsNullOrEmpty(key)) return "";
            if (key.IndexOf("xoa", StringComparison.Ordinal) >= 0) return "";

            if (key.IndexOf("sieu am", StringComparison.Ordinal) >= 0)
            {
                if (key.IndexOf("tim", StringComparison.Ordinal) >= 0)
                    return "SA_TIM";
                return "SA";
            }

            if (key.IndexOf("x-quang", StringComparison.Ordinal) >= 0 ||
                key.IndexOf("x quang", StringComparison.Ordinal) >= 0 ||
                key.IndexOf("xquang", StringComparison.Ordinal) >= 0)
            {
                if (key.IndexOf("kts", StringComparison.Ordinal) >= 0)
                    return "XQ_KTS";
                return "XQ";
            }

            if (key == "ct" ||
                key.IndexOf("ct-scanner", StringComparison.Ordinal) >= 0 ||
                key.IndexOf("ct scanner", StringComparison.Ordinal) >= 0 ||
                key.IndexOf("cat lop", StringComparison.Ordinal) >= 0 ||
                key.IndexOf("clvt", StringComparison.Ordinal) >= 0)
            {
                return "CT";
            }

            if (key == "mri" ||
                key.IndexOf("chup mri", StringComparison.Ordinal) >= 0 ||
                key.IndexOf("cong huong tu", StringComparison.Ordinal) >= 0 ||
                key.StartsWith("mri ", StringComparison.Ordinal) ||
                key.EndsWith(" mri", StringComparison.Ordinal))
            {
                return "MRI";
            }

            return "";
        }

        public static List<MatchedComboGroup> MatchImagingComboItems(List<string> comboItems, List<string> selectedKeys)
        {
            List<MatchedComboGroup> result = new List<MatchedComboGroup>();
            if (comboItems == null || comboItems.Count == 0)
                return result;

            List<string> wanted = new List<string>();
            if (selectedKeys != null && selectedKeys.Count > 0)
            {
                for (int i = 0; i < _imagingGroupOptions.Length; i++)
                {
                    string optKey = _imagingGroupOptions[i].Key;
                    for (int j = 0; j < selectedKeys.Count; j++)
                    {
                        if (!string.IsNullOrEmpty(selectedKeys[j]) &&
                            string.Equals(selectedKeys[j].Trim(), optKey, StringComparison.OrdinalIgnoreCase))
                        {
                            wanted.Add(optKey);
                            break;
                        }
                    }
                }
            }
            if (wanted.Count == 0)
            {
                for (int i = 0; i < _imagingGroupOptions.Length; i++)
                    wanted.Add(_imagingGroupOptions[i].Key);
            }

            HashSet<int> usedIndices = new HashSet<int>();
            for (int w = 0; w < wanted.Count; w++)
            {
                string wantKey = wanted[w];
                string displayName = wantKey;
                for (int oi = 0; oi < _imagingGroupOptions.Length; oi++)
                {
                    if (_imagingGroupOptions[oi].Key == wantKey)
                    {
                        displayName = _imagingGroupOptions[oi].DisplayName;
                        break;
                    }
                }

                for (int ci = 0; ci < comboItems.Count; ci++)
                {
                    if (usedIndices.Contains(ci)) continue;
                    string raw = comboItems[ci] ?? "";
                    if (ClassifyComboItemGroupKey(raw) == wantKey)
                    {
                        usedIndices.Add(ci);
                        result.Add(new MatchedComboGroup
                        {
                            Key = wantKey,
                            DisplayName = displayName,
                            ComboIndex = ci,
                            RawComboText = raw
                        });
                    }
                }
            }
            return result;
        }

        public static bool LooksLikeNoDataMessage(string msg)
        {
            if (string.IsNullOrEmpty(msg)) return false;
            string norm = UltrasoundClassifier.NormalizeText(msg);
            return norm.IndexOf("khong co du lieu", StringComparison.Ordinal) >= 0 ||
                   norm.IndexOf("khong tim thay du lieu", StringComparison.Ordinal) >= 0 ||
                   norm.IndexOf("du lieu trong", StringComparison.Ordinal) >= 0 ||
                   norm.IndexOf("no data", StringComparison.Ordinal) >= 0 ||
                   norm.IndexOf("empty", StringComparison.Ordinal) >= 0;
        }

        private static bool DoesParsedPartMatchGroup(ParsedReportResult part, MatchedComboGroup target)
        {
            if (part == null || part.Records == null || part.Records.Count == 0)
                return true;

            string expectedNorm = NormalizeGroupComboKey(target.RawComboText);
            string expectedBucket = "";
            if (target.Key == "SA" || target.Key == "SA_TIM") expectedBucket = "Siêu âm";
            else if (target.Key == "XQ" || target.Key == "XQ_KTS") expectedBucket = "X-Quang";
            else if (target.Key == "CT") expectedBucket = "CT";
            else if (target.Key == "MRI") expectedBucket = "MRI";

            bool matchedTarget = false;
            for (int i = 0; i < part.Records.Count; i++)
            {
                CaseRecord r = part.Records[i];
                if (!UltrasoundClassifier.IsImagingBucket(r.GroupBucket))
                    return false;
                if (!matchedTarget)
                {
                    if (!string.IsNullOrEmpty(expectedNorm) &&
                        string.Equals(NormalizeGroupComboKey(r.NhomDichVu), expectedNorm, StringComparison.Ordinal))
                    {
                        matchedTarget = true;
                    }
                    else if (!string.IsNullOrEmpty(expectedBucket) &&
                             string.Equals(r.GroupBucket, expectedBucket, StringComparison.Ordinal))
                    {
                        matchedTarget = true;
                    }
                }
            }
            return matchedTarget;
        }

        public static bool CanUseHiddenFastReExportFiltered(
            Rpt02Controls rpt,
            string txtTimText,
            string dateFromText,
            string dateToText,
            string nguoiDuyetText,
            string trangThaiText,
            DateTime fromDate,
            DateTime toDate,
            bool includeUnapproved)
        {
            if (rpt == null || !rpt.HasCoreParams || rpt.BtnExportHwnd == IntPtr.Zero || !rpt.BtnExportEnabled)
                return false;
            if ((txtTimText ?? "").IndexOf(ReportCode, StringComparison.OrdinalIgnoreCase) < 0)
                return false;
            if (!Win32Helper.MatchesDateDay(dateFromText, fromDate) ||
                !Win32Helper.MatchesDateDay(dateToText, toDate))
                return false;
            if (!string.IsNullOrWhiteSpace(nguoiDuyetText))
                return false;
            if (rpt.TrangThaiDuyetComboHwnd != IntPtr.Zero)
            {
                if (includeUnapproved)
                {
                    if (!string.IsNullOrWhiteSpace(trangThaiText))
                        return false;
                }
                else
                {
                    string stNorm = UltrasoundClassifier.NormalizeText(trangThaiText);
                    if (stNorm.IndexOf("da duyet", StringComparison.Ordinal) < 0)
                        return false;
                }
            }
            return true;
        }

        private static bool SelectNhomDichVuItem(
            IntPtr rootHwnd,
            IntPtr comboHwnd,
            IntPtr editHwnd,
            IntPtr focusAfterHwnd,
            int comboIndex,
            string expectedRawText,
            bool allowFocus)
        {
            if (comboHwnd == IntPtr.Zero || !Win32Helper.IsWindow(comboHwnd) || comboIndex < 0)
                return false;

            Win32Helper.SelectComboItem(comboHwnd, comboIndex);
            Thread.Sleep(40);
            int curIdx = Win32Helper.GetComboSelectedIndex(comboHwnd);

            if (curIdx != comboIndex && allowFocus)
            {
                bool f1;
                Win32Helper.TrySetFocusCrossThread(rootHwnd, comboHwnd, out f1);
                Thread.Sleep(25);
                Win32Helper.SelectComboItem(comboHwnd, comboIndex);
                Thread.Sleep(40);
                curIdx = Win32Helper.GetComboSelectedIndex(comboHwnd);
            }

            if (allowFocus && focusAfterHwnd != IntPtr.Zero && Win32Helper.IsWindow(focusAfterHwnd))
            {
                bool f2;
                Win32Helper.TrySetFocusCrossThread(rootHwnd, focusAfterHwnd, out f2);
                Thread.Sleep(40);
                curIdx = Win32Helper.GetComboSelectedIndex(comboHwnd);
            }

            if (curIdx != comboIndex)
                return false;

            string expectedNorm = NormalizeGroupComboKey(expectedRawText);
            string actualText = ReadComboEffectiveText(comboHwnd, editHwnd);
            if (!string.IsNullOrEmpty(actualText) && !string.IsNullOrEmpty(expectedNorm))
            {
                return string.Equals(NormalizeGroupComboKey(actualText), expectedNorm, StringComparison.Ordinal);
            }
            return true;
        }

        public static ParsedReportResult FetchReportFromHis(
            IntPtr preferredHisHwnd,
            DateTime fromDate,
            DateTime toDate,
            bool includeUnapproved,
            bool autoReturnTab,
            bool enableHiddenFastExport,
            Func<int, bool> isHotkeyBusyForPid,
            string exportFolder,
            Action<string> reportProgress,
            CancellationToken ct)
        {
            return FetchReportFromHis(
                preferredHisHwnd,
                fromDate,
                toDate,
                includeUnapproved,
                autoReturnTab,
                enableHiddenFastExport,
                isHotkeyBusyForPid,
                exportFolder,
                false,
                null,
                reportProgress,
                ct);
        }

        public static ParsedReportResult FetchReportFromHis(
            IntPtr preferredHisHwnd,
            DateTime fromDate,
            DateTime toDate,
            bool includeUnapproved,
            bool autoReturnTab,
            bool enableHiddenFastExport,
            Func<int, bool> isHotkeyBusyForPid,
            string exportFolder,
            bool filterImagingGroupsOnHis,
            List<string> selectedImagingGroups,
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
            {
                if (Win32Helper.GetRunningHisPids().Count > 0)
                {
                    throw new InvalidOperationException(
                        "eHospital đang chạy nhưng đang bận/treo phản hồi (có thể đang xuất báo cáo khác hoặc truy vấn dữ liệu dài). " +
                        "Vui lòng đợi eHospital hết xoay rồi thử lại.");
                }
                throw new InvalidOperationException("Không tìm thấy cửa sổ eHospital (BINHTHANH-PRODUCTION) đang mở.");
            }

            int rangeDays = Math.Max(1, (toDate.Date - fromDate.Date).Days + 1);
            int idleTimeoutMs;
            int hardMaxTimeoutMs;
            ComputeExportTimeouts(fromDate, toDate, out idleTimeoutMs, out hardMaxTimeoutMs);

            int pid = status.Pid;
            IntPtr rootHwnd = status.RootHwnd;
            string loggedInDoctor = status.LoggedInDoctor ?? "";
            string originalTab = status.ActiveTabName ?? "";
            bool returnToRis03 = autoReturnTab &&
                                 !string.IsNullOrEmpty(originalTab) &&
                                 originalTab.IndexOf(ReportTabKeyword, StringComparison.OrdinalIgnoreCase) < 0;

            ct.ThrowIfCancellationRequested();

            // Busy Hotkey Guardrail: never collide with active Save / Approve / Sign workflow
            if (isHotkeyBusyForPid != null && isHotkeyBusyForPid(pid))
            {
                progress("Đang chờ phím tắt HIS hoàn tất...");
                int waitedBusy = 0;
                while (waitedBusy < 3000 && isHotkeyBusyForPid(pid))
                {
                    ct.ThrowIfCancellationRequested();
                    Thread.Sleep(100);
                    waitedBusy += 100;
                }
                if (isHotkeyBusyForPid(pid))
                {
                    throw new InvalidOperationException(
                        "Phím tắt Lưu/Duyệt/Ký số đang chạy trên eHospital. Vui lòng thử lại sau vài giây.");
                }
            }

            if (!Directory.Exists(exportFolder))
                Directory.CreateDirectory(exportFolder);

            string batchStamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
            string outPath = Path.Combine(exportFolder, ReportCode + "_" + batchStamp + ".xlsx");
            if (File.Exists(outPath))
            {
                try { File.Delete(outPath); } catch { }
            }

            List<string> tempPartFiles = new List<string>();
            bool parsedOk = false;
            bool switchedTab = false;
            try
            {
                // Prune dead PIDs so Windows PID reuse never keeps Tier 1 permanently disabled
                List<int> deadUnsupported = new List<int>();
                foreach (int cachedPid in _hiddenExportUnsupportedPids.Keys)
                {
                    if (!Win32Helper.IsProcessAliveFast(cachedPid))
                        deadUnsupported.Add(cachedPid);
                }
                for (int i = 0; i < deadUnsupported.Count; i++)
                {
                    bool removedPid;
                    _hiddenExportUnsupportedPids.TryRemove(deadUnsupported[i], out removedPid);
                }

                // Tier 1: Hidden fast re-export (zero tab switching, zero SetFocus/AttachThreadInput!)
                if (enableHiddenFastExport && !status.HasRpt02 && !_hiddenExportUnsupportedPids.ContainsKey(pid))
                {
                    List<ControlInfo> allControls = Win32Helper.ScanWindowControls(rootHwnd, pid, 0, false);
                    Rpt02Controls hiddenRpt = FindRpt02Controls(allControls, true);
                    if (hiddenRpt.HasCoreParams && hiddenRpt.BtnExportHwnd != IntPtr.Zero && hiddenRpt.BtnExportEnabled)
                    {
                        string hTxtTim = (Win32Helper.GetWindowTextFast(hiddenRpt.TxtTimHwnd) ?? "").Trim();
                        string hFrom = (Win32Helper.GetWindowTextFast(hiddenRpt.DateFromHwnd) ?? "").Trim();
                        string hTo = (Win32Helper.GetWindowTextFast(hiddenRpt.DateToHwnd) ?? "").Trim();
                        string hNhom = ReadComboEffectiveText(hiddenRpt.NhomDichVuComboHwnd, hiddenRpt.NhomDichVuEditHwnd);
                        string hNguoi = ReadComboEffectiveText(hiddenRpt.NguoiDuyetComboHwnd, hiddenRpt.NguoiDuyetEditHwnd);
                        string hTrangThai = ReadComboEffectiveText(hiddenRpt.TrangThaiDuyetComboHwnd, hiddenRpt.TrangThaiDuyetEditHwnd);

                        if (filterImagingGroupsOnHis)
                        {
                            if (CanUseHiddenFastReExportFiltered(hiddenRpt, hTxtTim, hFrom, hTo, hNguoi, hTrangThai, fromDate, toDate, includeUnapproved))
                            {
                                List<string> hiddenComboItems = Win32Helper.ReadComboItems(hiddenRpt.NhomDichVuComboHwnd);
                                List<MatchedComboGroup> hiddenTargets = MatchImagingComboItems(hiddenComboItems, selectedImagingGroups);
                                if (hiddenTargets.Count > 0)
                                {
                                    List<ParsedReportResult> hiddenParts = new List<ParsedReportResult>();
                                    bool tier1Aborted = false;
                                    for (int ti = 0; ti < hiddenTargets.Count; ti++)
                                    {
                                        ct.ThrowIfCancellationRequested();
                                        MatchedComboGroup target = hiddenTargets[ti];
                                        string prefix = "[" + (ti + 1) + "/" + hiddenTargets.Count + " " + target.DisplayName + "] ";
                                        if (!SelectNhomDichVuItem(rootHwnd, hiddenRpt.NhomDichVuComboHwnd, hiddenRpt.NhomDichVuEditHwnd, IntPtr.Zero, target.ComboIndex, target.RawComboText, false))
                                        {
                                            tier1Aborted = true;
                                            break;
                                        }

                                        string partPath = Path.Combine(exportFolder, ReportCode + "_part" + (ti + 1) + "_" + batchStamp + ".xlsx");
                                        if (File.Exists(partPath)) { try { File.Delete(partPath); } catch { } }
                                        tempPartFiles.Add(partPath);

                                        HashSet<IntPtr> beforeHiddenWins = new HashSet<IntPtr>(Win32Helper.GetTopLevelWindowsForPid(pid));
                                        beforeHiddenWins.Add(rootHwnd);

                                        progress(prefix + "Đang xuất nhanh trên tab ẩn...");
                                        Win32Helper.ClickControlAsync(hiddenRpt.BtnExportHwnd);

                                        bool sawHiddenResp;
                                        ExportWaitOutcome outcomeHidden = WaitForExportAfterClick(
                                            rootHwnd,
                                            pid,
                                            beforeHiddenWins,
                                            partPath,
                                            true,
                                            (ti == 0 ? 2500 : 0),
                                            rangeDays,
                                            idleTimeoutMs,
                                            hardMaxTimeoutMs,
                                            true,
                                            prefix,
                                            progress,
                                            ct,
                                            out sawHiddenResp);

                                        if (outcomeHidden == ExportWaitOutcome.NoResponse)
                                        {
                                            if (ti == 0)
                                            {
                                                _hiddenExportUnsupportedPids[pid] = true;
                                                progress("Tab ẩn không phản hồi — tự chuyển sang xuất chuẩn...");
                                            }
                                            tier1Aborted = true;
                                            break;
                                        }

                                        if (outcomeHidden == ExportWaitOutcome.NoData)
                                        {
                                            progress(prefix + "Không có dữ liệu — chuyển nhóm tiếp...");
                                            continue;
                                        }

                                        string partSizeFast = "";
                                        try { partSizeFast = DataCleanupHelper.FormatFileSize(new FileInfo(partPath).Length); } catch { }
                                        progress(prefix + "Đang đọc dữ liệu" + (string.IsNullOrEmpty(partSizeFast) ? "" : " (" + partSizeFast + ")") + "...");
                                        ParsedReportResult partParsed = RisExcelParser.ParseFile(partPath);
                                        if (!DoesParsedPartMatchGroup(partParsed, target))
                                        {
                                            try { if (File.Exists(partPath)) File.Delete(partPath); } catch { }
                                            progress("Bộ lọc nhóm tab ẩn chưa khớp — tự chuyển sang xuất chuẩn...");
                                            tier1Aborted = true;
                                            break;
                                        }
                                        hiddenParts.Add(partParsed);
                                        try { if (File.Exists(partPath)) File.Delete(partPath); } catch { }
                                    }

                                    if (!tier1Aborted)
                                    {
                                        if (hiddenParts.Count == 0)
                                        {
                                            throw new InvalidOperationException(
                                                "Không có dữ liệu CĐHA nào trong khoảng ngày " +
                                                fromDate.ToString("dd/MM/yyyy") + " → " + toDate.ToString("dd/MM/yyyy") + ".");
                                        }
                                        ParsedReportResult mergedFast = RisExcelParser.MergeParsedReports(
                                            hiddenParts, fromDate, toDate, loggedInDoctor, true, hiddenTargets.Count);
                                        string mergedFastPath = Path.Combine(exportFolder, ReportCode + "_CDHA_" + batchStamp + ".xlsx");
                                        outPath = mergedFastPath;
                                        progress("Đang gộp " + hiddenParts.Count + " nhóm CĐHA (" + mergedFast.ParsedTotal + " ca)...");
                                        RisExcelParser.WriteMergedRisReportXlsx(mergedFastPath, mergedFast);
                                        mergedFast.SourceFilePath = mergedFastPath;
                                        parsedOk = true;
                                        return mergedFast;
                                    }
                                }
                            }
                        }
                        else if (CanUseHiddenFastReExport(hiddenRpt, hTxtTim, hFrom, hTo, hNhom, hNguoi, hTrangThai, fromDate, toDate, includeUnapproved))
                        {
                            HashSet<IntPtr> beforeHiddenWins = new HashSet<IntPtr>(Win32Helper.GetTopLevelWindowsForPid(pid));
                            beforeHiddenWins.Add(rootHwnd);

                            progress("Đang xuất nhanh trên tab ẩn (không chuyển màn hình)...");
                            Win32Helper.ClickControlAsync(hiddenRpt.BtnExportHwnd);

                            bool sawHiddenResp;
                            ExportWaitOutcome outcomeHidden = WaitForExportAfterClick(
                                rootHwnd,
                                pid,
                                beforeHiddenWins,
                                outPath,
                                true,
                                2500,
                                rangeDays,
                                idleTimeoutMs,
                                hardMaxTimeoutMs,
                                false,
                                "",
                                progress,
                                ct,
                                out sawHiddenResp);

                            if (outcomeHidden == ExportWaitOutcome.Exported)
                            {
                                string sizeTextFast = "";
                                try { sizeTextFast = DataCleanupHelper.FormatFileSize(new FileInfo(outPath).Length); } catch { }
                                progress("Đang đọc và phân loại dữ liệu" + (string.IsNullOrEmpty(sizeTextFast) ? "" : " (" + sizeTextFast + ")") + "...");
                                ParsedReportResult fastParsed = RisExcelParser.ParseFile(outPath);
                                parsedOk = true;
                                fastParsed.LoggedInDoctor = loggedInDoctor;
                                fastParsed.UsedHiddenFastExport = true;
                                return fastParsed;
                            }

                            if (!sawHiddenResp)
                            {
                                _hiddenExportUnsupportedPids[pid] = true;
                                progress("Tab ẩn không phản hồi — tự chuyển sang xuất chuẩn...");
                            }
                        }
                    }
                }

                // Tier 2: Optimized visible export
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

                    switchedTab = true;
                    int waitedTab = 0;
                    while (waitedTab < 4500)
                    {
                        ct.ThrowIfCancellationRequested();
                        Thread.Sleep(100);
                        waitedTab += 100;
                        List<ControlInfo> cs = Win32Helper.ScanWindowControls(rootHwnd, pid, 0, true);
                        rpt = FindRpt02Controls(cs, false);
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

                    // Fast path: if RIS00B0300302 node is already visible in TreeListView, click it directly!
                    bool clickedVisible = (rpt.TreeListViewHwnd != IntPtr.Zero && TrySelectReportInTree(rpt.TreeListViewHwnd, ReportCode));
                    if (clickedVisible)
                    {
                        int waitDirect = 0;
                        while (waitDirect < 1200)
                        {
                            ct.ThrowIfCancellationRequested();
                            Thread.Sleep(100);
                            waitDirect += 100;
                            List<ControlInfo> cs = Win32Helper.ScanWindowControls(rootHwnd, pid, 0, true);
                            rpt = FindRpt02Controls(cs, false);
                            if (rpt.HasCoreParams && rpt.BtnExportHwnd != IntPtr.Zero)
                                break;
                        }
                    }

                    if (!rpt.HasCoreParams)
                    {
                        bool f1;
                        Win32Helper.TrySetFocusCrossThread(rootHwnd, rpt.TxtTimHwnd, out f1);
                        Win32Helper.SetEditTextReliable(rpt.TxtTimHwnd, ReportCode);
                        Thread.Sleep(400);

                        // Press Enter on search box
                        IntPtr res;
                        Win32Helper.SendMessageTimeout(rpt.TxtTimHwnd, Win32Helper.WM_KEYDOWN, (IntPtr)Win32Helper.VK_RETURN, IntPtr.Zero, Win32Helper.SMTO_ABORTIFHUNG, 150, out res);
                        Win32Helper.SendMessageTimeout(rpt.TxtTimHwnd, Win32Helper.WM_KEYUP, (IntPtr)Win32Helper.VK_RETURN, IntPtr.Zero, Win32Helper.SMTO_ABORTIFHUNG, 150, out res);
                        Thread.Sleep(350);

                        // Click matching node in TreeListView via MSAA (DPI-safe client offset!)
                        if (rpt.TreeListViewHwnd != IntPtr.Zero)
                        {
                            TrySelectReportInTree(rpt.TreeListViewHwnd, ReportCode);
                        }

                        int waitParam = 0;
                        while (waitParam < 6000)
                        {
                            ct.ThrowIfCancellationRequested();
                            Thread.Sleep(120);
                            waitParam += 120;
                            List<ControlInfo> cs = Win32Helper.ScanWindowControls(rootHwnd, pid, 0, true);
                            rpt = FindRpt02Controls(cs, false);
                            if (rpt.HasCoreParams && rpt.BtnExportHwnd != IntPtr.Zero)
                                break;
                        }
                    }

                    if (!rpt.HasCoreParams)
                    {
                        throw new InvalidOperationException(
                            "Không chọn được báo cáo " + ReportCode + ".\n\n" +
                            "Vui lòng gõ 'RIS00B0300302' vào ô Tìm và bấm chọn báo cáo 1 lần trên eHospital rồi thử lại.");
                    }
                }

                ct.ThrowIfCancellationRequested();

                // Step 3: Fill only parameters that don't already match
                IntPtr focusAnchor = rpt.BtnExportHwnd != IntPtr.Zero ? rpt.BtnExportHwnd : rpt.TxtTimHwnd;

                string curFrom = (Win32Helper.GetWindowTextFast(rpt.DateFromHwnd) ?? "").Trim();
                string curTo = (Win32Helper.GetWindowTextFast(rpt.DateToHwnd) ?? "").Trim();
                bool needFrom = !Win32Helper.MatchesDateDay(curFrom, fromDate);
                bool needTo = !Win32Helper.MatchesDateDay(curTo, toDate);
                if (needFrom || needTo)
                {
                    progress("Đang đặt Từ ngày " + fromDate.ToString("dd/MM/yyyy") + " → Đến ngày " + toDate.ToString("dd/MM/yyyy") + "...");
                    if (needFrom && !Win32Helper.SetDateEntryText(rpt.DateFromHwnd, focusAnchor, fromDate))
                        throw new InvalidOperationException("Không đặt được tham số 'Từ ngày' trên màn hình báo cáo.");
                    if (needTo && !Win32Helper.SetDateEntryText(rpt.DateToHwnd, focusAnchor, toDate))
                        throw new InvalidOperationException("Không đặt được tham số 'Đến ngày' trên màn hình báo cáo.");
                }

                string curNhom = ReadComboEffectiveText(rpt.NhomDichVuComboHwnd, rpt.NhomDichVuEditHwnd);
                string curNguoi = ReadComboEffectiveText(rpt.NguoiDuyetComboHwnd, rpt.NguoiDuyetEditHwnd);
                if ((!filterImagingGroupsOnHis && !string.IsNullOrWhiteSpace(curNhom)) || !string.IsNullOrWhiteSpace(curNguoi))
                {
                    progress(filterImagingGroupsOnHis
                        ? "Đang xóa lọc Người duyệt để lấy tất cả bác sĩ..."
                        : "Đang xóa lọc Nhóm dịch vụ & Người duyệt để lấy tất cả...");
                    if (!filterImagingGroupsOnHis && !string.IsNullOrWhiteSpace(curNhom))
                        Win32Helper.ClearComboAndEdit(rpt.NhomDichVuComboHwnd, rpt.NhomDichVuEditHwnd, focusAnchor);
                    if (!string.IsNullOrWhiteSpace(curNguoi))
                        Win32Helper.ClearComboAndEdit(rpt.NguoiDuyetComboHwnd, rpt.NguoiDuyetEditHwnd, focusAnchor);
                }

                if (rpt.TrangThaiDuyetComboHwnd != IntPtr.Zero)
                {
                    string curState = ReadComboEffectiveText(rpt.TrangThaiDuyetComboHwnd, rpt.TrangThaiDuyetEditHwnd);
                    if (includeUnapproved)
                    {
                        if (!string.IsNullOrWhiteSpace(curState))
                            Win32Helper.ClearComboAndEdit(rpt.TrangThaiDuyetComboHwnd, rpt.TrangThaiDuyetEditHwnd, focusAnchor);
                    }
                    else if (UltrasoundClassifier.NormalizeText(curState).IndexOf("da duyet", StringComparison.Ordinal) < 0)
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

                Thread.Sleep(80);
                ct.ThrowIfCancellationRequested();

                // Step 4A: Filtered multi-group export (skips ~86% non-imaging rows on HIS server)
                if (filterImagingGroupsOnHis)
                {
                    List<string> visComboItems = Win32Helper.ReadComboItems(rpt.NhomDichVuComboHwnd);
                    List<MatchedComboGroup> targets = MatchImagingComboItems(visComboItems, selectedImagingGroups);
                    if (targets.Count == 0)
                    {
                        progress("Không khớp nhóm CĐHA trong danh sách HIS — chuyển sang xuất toàn bộ...");
                        if (!string.IsNullOrWhiteSpace(ReadComboEffectiveText(rpt.NhomDichVuComboHwnd, rpt.NhomDichVuEditHwnd)))
                            Win32Helper.ClearComboAndEdit(rpt.NhomDichVuComboHwnd, rpt.NhomDichVuEditHwnd, focusAnchor);
                    }
                    else
                    {
                        List<ParsedReportResult> parts = new List<ParsedReportResult>();
                        for (int ti = 0; ti < targets.Count; ti++)
                        {
                            ct.ThrowIfCancellationRequested();
                            MatchedComboGroup target = targets[ti];
                            string prefix = "[" + (ti + 1) + "/" + targets.Count + " " + target.DisplayName + "] ";
                            progress(prefix + "Đang chọn nhóm dịch vụ...");

                            if (!SelectNhomDichVuItem(rootHwnd, rpt.NhomDichVuComboHwnd, rpt.NhomDichVuEditHwnd, focusAnchor, target.ComboIndex, target.RawComboText, true))
                            {
                                throw new InvalidOperationException("Không chọn được nhóm dịch vụ '" + target.DisplayName + "' trên màn hình báo cáo eHospital.");
                            }
                            Thread.Sleep(60);

                            string partPath = Path.Combine(exportFolder, ReportCode + "_part" + (ti + 1) + "_" + batchStamp + ".xlsx");
                            if (File.Exists(partPath)) { try { File.Delete(partPath); } catch { } }
                            tempPartFiles.Add(partPath);

                            HashSet<IntPtr> beforePartWins = new HashSet<IntPtr>(Win32Helper.GetTopLevelWindowsForPid(pid));
                            beforePartWins.Add(rootHwnd);

                            progress(prefix + "Đang bấm 'Xuất excel'...");
                            Win32Helper.ClickControlAsync(rpt.BtnExportHwnd);

                            bool sawPartResp;
                            ExportWaitOutcome partOutcome = WaitForExportAfterClick(
                                rootHwnd,
                                pid,
                                beforePartWins,
                                partPath,
                                enableHiddenFastExport,
                                0,
                                rangeDays,
                                idleTimeoutMs,
                                hardMaxTimeoutMs,
                                true,
                                prefix,
                                progress,
                                ct,
                                out sawPartResp);

                            if (partOutcome == ExportWaitOutcome.NoData)
                            {
                                progress(prefix + "Không có dữ liệu — chuyển nhóm tiếp...");
                                continue;
                            }

                            string partSize = "";
                            try { partSize = DataCleanupHelper.FormatFileSize(new FileInfo(partPath).Length); } catch { }
                            progress(prefix + "Đang đọc dữ liệu" + (string.IsNullOrEmpty(partSize) ? "" : " (" + partSize + ")") + "...");
                            ParsedReportResult partParsed = RisExcelParser.ParseFile(partPath);
                            parts.Add(partParsed);
                            try { if (File.Exists(partPath)) File.Delete(partPath); } catch { }
                        }

                        // Best-effort clear NhomDichVu so eHospital stays clean
                        try
                        {
                            Win32Helper.ClearComboAndEdit(rpt.NhomDichVuComboHwnd, rpt.NhomDichVuEditHwnd, focusAnchor);
                        }
                        catch { }

                        if (parts.Count == 0)
                        {
                            throw new InvalidOperationException(
                                "Không có dữ liệu CĐHA nào trong khoảng ngày " +
                                fromDate.ToString("dd/MM/yyyy") + " → " + toDate.ToString("dd/MM/yyyy") + ".");
                        }

                        ParsedReportResult merged = RisExcelParser.MergeParsedReports(
                            parts, fromDate, toDate, loggedInDoctor, false, targets.Count);
                        string mergedPath = Path.Combine(exportFolder, ReportCode + "_CDHA_" + batchStamp + ".xlsx");
                        outPath = mergedPath;
                        progress("Đang gộp " + parts.Count + " nhóm CĐHA (" + merged.ParsedTotal + " ca)...");
                        RisExcelParser.WriteMergedRisReportXlsx(mergedPath, merged);
                        merged.SourceFilePath = mergedPath;
                        parsedOk = true;
                        return merged;
                    }
                }

                // Step 4B: Standard single unfiltered export
                HashSet<IntPtr> beforeWins = new HashSet<IntPtr>(Win32Helper.GetTopLevelWindowsForPid(pid));
                beforeWins.Add(rootHwnd);

                progress("Đang bấm 'Xuất excel' và chờ eHospital tạo dữ liệu...");
                Win32Helper.ClickControlAsync(rpt.BtnExportHwnd);

                bool sawResp;
                WaitForExportAfterClick(
                    rootHwnd,
                    pid,
                    beforeWins,
                    outPath,
                    enableHiddenFastExport,
                    0,
                    rangeDays,
                    idleTimeoutMs,
                    hardMaxTimeoutMs,
                    false,
                    "",
                    progress,
                    ct,
                    out sawResp);

                string sizeText = "";
                try { sizeText = DataCleanupHelper.FormatFileSize(new FileInfo(outPath).Length); } catch { }
                progress("Đang đọc và phân loại dữ liệu" + (string.IsNullOrEmpty(sizeText) ? "" : " (" + sizeText + ")") + "...");
                ParsedReportResult parsed = RisExcelParser.ParseFile(outPath);
                parsedOk = true;
                parsed.LoggedInDoctor = loggedInDoctor;
                parsed.UsedHiddenFastExport = false;
                return parsed;
            }
            finally
            {
                for (int pi = 0; pi < tempPartFiles.Count; pi++)
                {
                    try
                    {
                        if (!string.IsNullOrEmpty(tempPartFiles[pi]) && File.Exists(tempPartFiles[pi]))
                            File.Delete(tempPartFiles[pi]);
                    }
                    catch { }
                }
                if (!parsedOk && !string.IsNullOrEmpty(outPath) && File.Exists(outPath))
                {
                    try
                    {
                        FileInfo fi = new FileInfo(outPath);
                        if (fi.Length == 0 || !IsExcelFileWriteComplete(outPath))
                            File.Delete(outPath);
                    }
                    catch
                    {
                    }
                }
                if (switchedTab && returnToRis03 && status.TabNavHwnd != IntPtr.Zero && Win32Helper.IsWindow(status.TabNavHwnd))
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

        public static bool LooksLikeSaveFileDialog(string title, List<ControlInfo> dlgCtrls)
        {
            string t = (title ?? "").Trim();
            if (t.IndexOf("Save", StringComparison.OrdinalIgnoreCase) >= 0 ||
                t.IndexOf("Lưu", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }
            return FindSaveDialogFileNameEdit(dlgCtrls) != null ||
                   FindSaveDialogSaveButton(dlgCtrls) != null;
        }

        private static ExportWaitOutcome WaitForExportAfterClick(
            IntPtr rootHwnd,
            int pid,
            HashSet<IntPtr> beforeWins,
            string outPath,
            bool useCloak,
            int initialResponseTimeoutMs,
            int rangeDays,
            int totalTimeoutMs,
            int hardMaxMs,
            bool allowNoData,
            string progressPrefix,
            Action<string> progress,
            CancellationToken ct,
            out bool sawResponse)
        {
            string pfx = progressPrefix ?? "";
            sawResponse = false;
            bool savedDialogHandled = false;
            HashSet<IntPtr> handledDialogs = new HashSet<IntPtr>();
            if (hardMaxMs < totalTimeoutMs) hardMaxMs = totalTimeoutMs;
            Stopwatch totalSw = Stopwatch.StartNew();
            Stopwatch idleSw = Stopwatch.StartNew();
            long lastFileSize = -1;
            int fileStableTicks = 0;
            long lastProgressMs = 0;

            while (idleSw.ElapsedMilliseconds < totalTimeoutMs && totalSw.ElapsedMilliseconds < hardMaxMs)
            {
                ct.ThrowIfCancellationRequested();
                int pollMs = totalSw.ElapsedMilliseconds < 5000 ? 70 : 250;
                Thread.Sleep(pollMs);

                if (savedDialogHandled && File.Exists(outPath))
                {
                    long curSize = 0;
                    try { curSize = new FileInfo(outPath).Length; } catch { curSize = 0; }
                    if (curSize > 0 && curSize != lastFileSize)
                    {
                        lastFileSize = curSize;
                        fileStableTicks = 0;
                        if (totalSw.ElapsedMilliseconds < hardMaxMs)
                            idleSw.Restart();
                    }
                    else if (curSize >= 256 && curSize == lastFileSize)
                    {
                        fileStableTicks++;
                        if (fileStableTicks >= 2 && IsExcelFileWriteComplete(outPath))
                        {
                            return ExportWaitOutcome.Exported;
                        }
                        if (totalSw.ElapsedMilliseconds < hardMaxMs)
                            idleSw.Restart();
                    }
                }

                // If main eHospital window is busy/unresponsive running a heavy query, keep waiting under hardMaxMs
                bool rootBusy = Win32Helper.IsWindow(rootHwnd) && !Win32Helper.IsWindowResponsive(rootHwnd, 100);
                if (rootBusy)
                {
                    sawResponse = true;
                    if (totalSw.ElapsedMilliseconds < hardMaxMs)
                        idleSw.Restart();
                }

                List<IntPtr> topWins = Win32Helper.GetTopLevelWindowsForPid(pid);
                for (int i = 0; i < topWins.Count; i++)
                {
                    IntPtr w = topWins[i];
                    if (w == rootHwnd || beforeWins.Contains(w) || handledDialogs.Contains(w)) continue;
                    if (!Win32Helper.IsWindow(w) || !Win32Helper.IsWindowVisible(w)) continue;

                    bool winBusy = !Win32Helper.IsWindowResponsive(w, 80);
                    string cls = Win32Helper.GetWindowClassName(w);
                    string title = (Win32Helper.GetWindowTextFast(w) ?? "").Trim();

                    if (winBusy)
                    {
                        sawResponse = true;
                        if (totalSw.ElapsedMilliseconds < hardMaxMs)
                            idleSw.Restart();
                        continue;
                    }

                    // Handle standard SaveFileDialog (#32770)
                    if (cls == "#32770" && !savedDialogHandled)
                    {
                        List<ControlInfo> dlgCtrls = Win32Helper.ScanWindowControls(w, pid, 0, true);
                        ControlInfo fileEdit = FindSaveDialogFileNameEdit(dlgCtrls);
                        ControlInfo saveBtn = FindSaveDialogSaveButton(dlgCtrls);
                        if (fileEdit != null && saveBtn != null)
                        {
                            sawResponse = true;
                            idleSw.Restart();
                            progress(pfx + "Đang lưu file Excel tạm...");
                            using (ScopedSaveDialogCloak cloak = new ScopedSaveDialogCloak(w, useCloak))
                            {
                                Win32Helper.SetEditTextReliable(fileEdit.Hwnd, outPath);
                                Thread.Sleep(70);
                                Win32Helper.ClickControlAsync(saveBtn.Hwnd);
                                // Keep cloak briefly until dialog finishes closing so it never flashes uncloaked
                                int closeWait = 0;
                                while (closeWait < 280 && Win32Helper.IsWindow(w) && Win32Helper.IsWindowVisible(w))
                                {
                                    Thread.Sleep(40);
                                    closeWait += 40;
                                }
                            }
                            savedDialogHandled = true;
                            handledDialogs.Add(w);
                            continue;
                        }
                        if (LooksLikeSaveFileDialog(title, dlgCtrls))
                        {
                            // Save dialog is still creating its child controls; wait for next poll tick
                            sawResponse = true;
                            continue;
                        }
                    }

                    List<ControlInfo> cs = Win32Helper.ScanWindowControls(w, pid, 40, true);
                    if (IsLoadingWindow(cls, title, cs))
                    {
                        sawResponse = true;
                        if (totalSw.ElapsedMilliseconds < hardMaxMs)
                            idleSw.Restart();
                        continue;
                    }

                    string msgText = ExtractMessageText(cs);
                    if (cls == "#32770" || IsBubbleForm(cs))
                    {
                        sawResponse = true;
                        if (!savedDialogHandled && allowNoData && LooksLikeNoDataMessage(msgText))
                        {
                            ControlInfo dismissBtn = FindButtonByText(cs, "OK", "Đồng ý", "Yes", "Có", "Close", "Đóng");
                            if (dismissBtn != null)
                                Win32Helper.ClickControlAsync(dismissBtn.Hwnd);
                            int ndWait = 0;
                            while (ndWait < 280 && Win32Helper.IsWindow(w) && Win32Helper.IsWindowVisible(w))
                            {
                                Thread.Sleep(40);
                                ndWait += 40;
                            }
                            handledDialogs.Add(w);
                            return ExportWaitOutcome.NoData;
                        }

                        if (savedDialogHandled && !LooksLikeErrorMessage(msgText))
                        {
                            if (IsOpenExportedFilePrompt(msgText))
                            {
                                ControlInfo noBtn = FindButtonByText(cs, "No", "Không", "&No", "&Không", "Cancel", "Hủy", "&Cancel");
                                if (noBtn != null)
                                {
                                    Win32Helper.ClickControlAsync(noBtn.Hwnd);
                                    handledDialogs.Add(w);
                                    idleSw.Restart();
                                    continue;
                                }
                            }

                            ControlInfo yesBtn = FindButtonByText(cs, "Yes", "Có", "&Yes", "&Có");
                            if (yesBtn != null)
                            {
                                Win32Helper.ClickControlAsync(yesBtn.Hwnd);
                                handledDialogs.Add(w);
                                idleSw.Restart();
                                continue;
                            }

                            ControlInfo okBtn = FindButtonByText(cs, "OK", "Đồng ý");
                            if (okBtn != null)
                            {
                                Win32Helper.ClickControlAsync(okBtn.Hwnd);
                                handledDialogs.Add(w);
                                idleSw.Restart();
                                continue;
                            }
                        }

                        if (!string.IsNullOrEmpty(msgText) && (LooksLikeErrorMessage(msgText) || !savedDialogHandled))
                        {
                            ControlInfo errOkBtn = FindButtonByText(cs, "OK", "Đồng ý");
                            if (errOkBtn != null) Win32Helper.ClickControlAsync(errOkBtn.Hwnd);
                            throw new InvalidOperationException("eHospital báo lỗi khi xuất báo cáo: " + msgText);
                        }
                    }
                }

                if (totalSw.ElapsedMilliseconds >= 1500 && (totalSw.ElapsedMilliseconds - lastProgressMs) >= 1000)
                {
                    lastProgressMs = totalSw.ElapsedMilliseconds;
                    string elapsedTxt = FormatElapsedMmSs(totalSw.Elapsed);
                    if (savedDialogHandled)
                    {
                        if (lastFileSize > 0)
                        {
                            progress(pfx + "eHospital đang ghi file Excel (" + DataCleanupHelper.FormatFileSize(lastFileSize) + ") — " + elapsedTxt + " (bấm 'Hủy' để dừng)");
                        }
                        else
                        {
                            progress(pfx + "eHospital đang xuất báo cáo " + rangeDays + " ngày — " + elapsedTxt + " (bấm 'Hủy' để dừng)");
                        }
                    }
                    else
                    {
                        progress(pfx + "Đang chờ eHospital xử lý báo cáo " + rangeDays + " ngày — " + elapsedTxt + " (bấm 'Hủy' để dừng)");
                    }
                }

                if (initialResponseTimeoutMs > 0 && !sawResponse && totalSw.ElapsedMilliseconds >= initialResponseTimeoutMs)
                {
                    return ExportWaitOutcome.NoResponse;
                }
            }

            if (savedDialogHandled && IsExcelFileWriteComplete(outPath))
                return ExportWaitOutcome.Exported;

            string finalElapsed = FormatElapsedMmSs(totalSw.Elapsed);
            if (File.Exists(outPath))
            {
                throw new TimeoutException(
                    pfx + "Đã chờ " + finalElapsed + " (" + rangeDays + " ngày) nhưng file Excel vẫn chưa ghi xong hoặc đang bị chương trình khác khóa.");
            }
            throw new TimeoutException(
                savedDialogHandled
                    ? (pfx + "Đã bấm Lưu nhưng file Excel chưa xuất xong sau " + finalElapsed + " (" + rangeDays + " ngày).")
                    : (pfx + "Quá thời gian chờ hộp thoại lưu file Excel từ eHospital sau " + finalElapsed + " (" + rangeDays + " ngày)."));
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
                        int cx, cy;
                        if (Win32Helper.AccScreenPointToClient(treeHwnd, root, x + Math.Min(80, w / 2), y + h / 2, out cx, out cy))
                        {
                            IntPtr lp = Win32Helper.MakeLParam(cx, cy);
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
            IAccessible fallbackMatch = null;
            try
            {
                string nm = "";
                try { nm = node.get_accName(0) ?? ""; } catch { }
                string val = "";
                try { val = node.get_accValue(0) ?? ""; } catch { }
                if (nm.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0 ||
                    val.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    int x = 0, y = 0, w = 0, h = 0;
                    try { node.accLocation(out x, out y, out w, out h, 0); } catch { }
                    if (w > 0 && h > 0)
                        return node;
                    fallbackMatch = node;
                }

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
            return fallbackMatch;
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

        private static bool IsLoadingWindow(string cls, string title, List<ControlInfo> controls)
        {
            string c = cls ?? "";
            if (c.IndexOf("WaitForm", StringComparison.OrdinalIgnoreCase) >= 0 ||
                c.IndexOf("GlassPanel", StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
            if (title.IndexOf("Please Wait", StringComparison.OrdinalIgnoreCase) >= 0 ||
                title.IndexOf("Loading", StringComparison.OrdinalIgnoreCase) >= 0 ||
                title.IndexOf("Vui lòng đợi", StringComparison.OrdinalIgnoreCase) >= 0 ||
                title.IndexOf("Đang xử lý", StringComparison.OrdinalIgnoreCase) >= 0 ||
                title.IndexOf("Đang tải", StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
            for (int i = 0; i < controls.Count; i++)
            {
                string t = (controls[i].Text ?? "").Trim();
                if (t.IndexOf("Loading ...", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    t.IndexOf("Please Wait", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    t.IndexOf("Vui lòng đợi", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    t.IndexOf("Đang xử lý", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    t.IndexOf("Đang tải", StringComparison.OrdinalIgnoreCase) >= 0)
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
    }
}
