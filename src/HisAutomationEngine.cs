using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation;

namespace HisHotkey
{
    public class ComboTrackState
    {
        public string LastCaseKey;
        public int LastCurSel;
        public string AppliedForCaseKey;
        public int ApplyCountForCase;

        public ComboTrackState()
        {
            LastCaseKey = "";
            LastCurSel = -1;
            AppliedForCaseKey = null;
            ApplyCountForCase = 0;
        }
    }

    public class HisWindowSummary
    {
        public int Pid;
        public IntPtr Hwnd;
        public string Title;
        public string DeviceComboText;
        public int DeviceCount;
        public string PatientCode;
        public string OrderCode;
        public string ApproveButtonText;
        public bool IsApproved;
        public bool HasDateEntry;
        public bool HasDeviceCombo;
        public bool HasViewButton;
        public bool HasSaveButton;
    }

    public class HisAutomationEngine
    {
        private class CachedWindowControls
        {
            public IntPtr DeviceCombo;
            public IntPtr PatientEntry;
            public IntPtr OrderCombo;
            public IntPtr ApproveBtn;
            public IntPtr ViewBtn;
            public IntPtr ApproverLabel;
            public IntPtr KetLuanContainer;
            public IntPtr KetLuanRich;
            public IntPtr RadioGroup;
            public IntPtr RbBinhThuong;
            public IntPtr RbNghiNgo;
            public IntPtr RbBenhLy;
            public int LastPartialStatusRescanTick;
            public int LastHiddenRescanTick;
            public List<string> LastItems;
        }

        private class UiaCancelFlag
        {
            public volatile bool Cancelled;
        }

        private class StatusTrackState
        {
            public string LastCaseKey;
            public string LastNormConclusion;
            public int StableTicks;
            public bool AutoAppliedForCase;
            public int FailCountForKey;

            public StatusTrackState()
            {
                LastCaseKey = "";
                LastNormConclusion = "";
                StableTicks = 0;
                AutoAppliedForCase = false;
                FailCountForKey = 0;
            }
        }

        private class SaveAssistSession
        {
            public volatile bool Cancelled;
        }

        private readonly AppConfig _config;
        private readonly ConcurrentDictionary<int, bool> _runningPids = new ConcurrentDictionary<int, bool>();
        private readonly ConcurrentDictionary<int, SaveAssistSession> _saveAssistSessions = new ConcurrentDictionary<int, SaveAssistSession>();
        private readonly Dictionary<IntPtr, ComboTrackState> _comboStates = new Dictionary<IntPtr, ComboTrackState>();
        private readonly Dictionary<IntPtr, StatusTrackState> _statusStates = new Dictionary<IntPtr, StatusTrackState>();
        private readonly Dictionary<IntPtr, CachedWindowControls> _windowCache = new Dictionary<IntPtr, CachedWindowControls>();
        private readonly Dictionary<IntPtr, int> _nonClsBackoffTicks = new Dictionary<IntPtr, int>();
        private readonly object _comboLock = new object();
        private static readonly object _uiaLock = new object();
        private static long _uiaInFlightGen = 0;
        private static bool _uiaInFlightActive = false;
        private static IntPtr _uiaInFlightHwnd = IntPtr.Zero;

        public event Action<string> LogMessage;
        public event Action<string, string> ErrorAlert;
        public event Action<string, string> WarningAlert;
        public event Action<List<string>> DevicesDiscovered;
        public event Action<int> ConnectedWindowCountChanged;

        public enum ApprovalVerificationStatus
        {
            Approved = 0,
            NotApproved = 1,
            BusyOrTimeout = 2
        }

        private int _lastWindowCount = -1;
        private int _pollInProgress = 0;

        public HisAutomationEngine(AppConfig config)
        {
            _config = config;
        }

        private void Log(string msg)
        {
            Action<string> handler = LogMessage;
            if (handler != null) handler(msg);
        }

        private void AlertError(string title, string detail)
        {
            Log("LỖI [" + title + "]: " + detail);
            Action<string, string> handler = ErrorAlert;
            if (handler != null) handler(title, detail);
        }

        private void AlertWarning(string title, string detail)
        {
            Log("CẢNH BÁO [" + title + "]: " + detail);
            Action<string, string> handler = WarningAlert;
            if (handler != null)
            {
                handler(title, detail);
            }
            else
            {
                Action<string, string> errHandler = ErrorAlert;
                if (errHandler != null) errHandler(title, detail);
            }
        }

        private void ReportApprovalGateBlocked(ApprovalVerificationStatus status, string contextLabel)
        {
            if (status == ApprovalVerificationStatus.NotApproved)
            {
                AlertError(
                    "Chưa duyệt ca bệnh (Dừng ký số)",
                    "Ca bệnh hiện vẫn ở trạng thái CHƯA DUYỆT ('Duyệt') trên màn hình chính eHospital — đã tự động chặn ký số để tránh ký phiếu chưa duyệt.");
            }
            else
            {
                AlertWarning(
                    "eHospital đang phản hồi chậm (Tạm dừng ký số)",
                    "eHospital đang bận tải dữ liệu hoặc mạng chậm nên chưa xác minh kịp trạng thái 'Bỏ duyệt' sau ~2,6 giây (" + contextLabel + ").\n\nNếu bạn đã duyệt rồi, vui lòng đợi 1–2 giây cho màn hình ổn định rồi bấm phím tắt lại.");
            }
        }

        public bool IsWorkflowRunningForPid(int pid)
        {
            return _runningPids.ContainsKey(pid) || _saveAssistSessions.ContainsKey(pid);
        }

        public bool IsAnyWorkflowRunning()
        {
            return !_runningPids.IsEmpty || !_saveAssistSessions.IsEmpty;
        }

        public void TriggerWorkflow(IntPtr targetWindow, int pid, bool signAndPrint)
        {
            TriggerWorkflow(targetWindow, pid, signAndPrint ? HotkeyAction.SignAndPrint : HotkeyAction.SignOnly);
        }

        public void TriggerWorkflow(IntPtr targetWindow, int pid, HotkeyAction action)
        {
            SaveAssistSession pendingSaveAssist;
            if (_saveAssistSessions.TryRemove(pid, out pendingSaveAssist))
                pendingSaveAssist.Cancelled = true;

            if (!_runningPids.TryAdd(pid, true))
            {
                Log("Đang xử lý trên cửa sổ HIS (PID " + pid + "), bỏ qua lần bấm trùng.");
                return;
            }

            Task.Run(delegate
            {
                try
                {
                    ExecuteApprovalAndSign(targetWindow, pid, action);
                }
                catch (Exception ex)
                {
                    AlertError("Lỗi không xác định", ex.Message);
                }
                finally
                {
                    bool removed;
                    _runningPids.TryRemove(pid, out removed);
                }
            });
        }

        private void ExecuteApprovalAndSign(IntPtr targetWindow, int pid, HotkeyAction action)
        {
            bool fastMode = _config.FastMode;
            bool signAndPrint = (action == HotkeyAction.SignAndPrint);
            bool keepPopupOpen = (action == HotkeyAction.SignAndKeepPopup);
            bool cloakPopup = fastMode && !keepPopupOpen;
            string modeLabel = signAndPrint ? "Ký số và IN" : (keepPopupOpen ? "Ký số (Giữ pop-up)" : "Ký số (Không in)");
            string runTag = keepPopupOpen ? "[Hiện pop-up - Giữ mở]" : (fastMode ? "[FAST - Ẩn pop-up]" : "[CLASSIC - Hiện pop-up]");
            Log("Bắt đầu quy trình " + runTag + " [" + modeLabel + "] trên PID " + pid + "...");

            IntPtr rootHwnd = Win32Interop.GetAncestor(targetWindow, Win32Interop.GA_ROOT);
            if (rootHwnd == IntPtr.Zero || !Win32Interop.IsWindow(rootHwnd))
            {
                AlertError("Không tìm thấy cửa sổ HIS", "Cửa sổ HIS đã đóng hoặc không hợp lệ.");
                return;
            }

            // Check if user pressed hotkey while already inside the Review Popup (VMRPT09)
            List<HisControlInfo> initialControls = Win32Interop.ScanWindowControls(rootHwnd, pid);
            HisControlInfo btnKhoa = FindApproveButton(initialControls, true);
            if (btnKhoa == null && LooksLikeReviewPopup(rootHwnd, initialControls))
            {
                IntPtr mainHis;
                IntPtr mainBtnKhoa;
                IntPtr mainLblKhoa;
                bool foundMain = FindMainHisApprovalHandles(pid, rootHwnd, out mainHis, out mainBtnKhoa, out mainLblKhoa);
                if (!foundMain)
                {
                    if (HasActiveLoadingWindow(pid, rootHwnd) || !Win32Interop.IsWindowResponsive(rootHwnd, 150))
                        AlertWarning("eHospital đang phản hồi chậm (Tạm dừng ký số)", "Mạng chậm hoặc eHospital đang bận tải phiếu nên chưa đọc được nút 'Bỏ duyệt' trên màn hình chính.\n\nNếu bạn đã duyệt rồi, vui lòng đợi 1–2 giây rồi bấm phím tắt lại.");
                    else
                        AlertError("Chưa duyệt ca bệnh (Dừng ký số)", "Không xác minh được ca bệnh đã duyệt ('Bỏ duyệt') trên màn hình chính eHospital. Vui lòng duyệt ca bệnh trước khi ký số.");
                    return;
                }
                ApprovalVerificationStatus popupCheck = CheckMainWindowApprovalWithLagTolerance(mainHis, pid, mainBtnKhoa, mainLblKhoa, 2600);
                if (popupCheck != ApprovalVerificationStatus.Approved)
                {
                    ReportApprovalGateBlocked(popupCheck, "mở từ Xem phiếu");
                    return;
                }
                Log("Đang ở sẵn cửa sổ Xem phiếu (đã xác nhận Duyệt) → Tiến hành " + modeLabel + ".");
                bool popupOk = PerformSignInPopup(rootHwnd, mainHis, mainBtnKhoa, mainLblKhoa, pid, signAndPrint, false, keepPopupOpen, new HashSet<IntPtr>());
                if (popupOk && !keepPopupOpen)
                    ReturnToListTabWithoutClosingCase(mainHis, pid, null);
                return;
            }

            if (btnKhoa == null)
            {
                // Try all top-level windows of this PID in case foreground was a sub-window
                IntPtr popupCandidate = IntPtr.Zero;
                IntPtr mainHisCandidate = IntPtr.Zero;
                List<HisControlInfo> mainCandidateControls = null;
                HisControlInfo btnKhoaCandidate = null;
                int visibleMainCount = 0;
                List<IntPtr> topWins = Win32Interop.GetTopLevelWindowsForPid(pid);
                for (int i = 0; i < topWins.Count; i++)
                {
                    IntPtr w = topWins[i];
                    List<HisControlInfo> cs = Win32Interop.ScanWindowControls(w, pid);
                    if (popupCandidate == IntPtr.Zero && LooksLikeReviewPopup(w, cs))
                    {
                        popupCandidate = w;
                    }
                    HisControlInfo candidateKhoa = FindApproveButton(cs, true);
                    if (candidateKhoa != null)
                    {
                        visibleMainCount++;
                        if (mainHisCandidate == IntPtr.Zero)
                        {
                            mainHisCandidate = w;
                            mainCandidateControls = cs;
                            btnKhoaCandidate = candidateKhoa;
                        }
                    }
                }
                if (popupCandidate != IntPtr.Zero)
                {
                    IntPtr mainHisForPopup;
                    IntPtr mainBtnForPopup;
                    IntPtr mainLblForPopup;
                    bool foundMainForPopup = FindMainHisApprovalHandles(pid, popupCandidate, out mainHisForPopup, out mainBtnForPopup, out mainLblForPopup);
                    if (!foundMainForPopup)
                    {
                        if (HasActiveLoadingWindow(pid, popupCandidate) || !Win32Interop.IsWindowResponsive(popupCandidate, 150))
                            AlertWarning("eHospital đang phản hồi chậm (Tạm dừng ký số)", "Mạng chậm hoặc eHospital đang bận tải phiếu nên chưa đọc được nút 'Bỏ duyệt' trên màn hình chính.\n\nNếu bạn đã duyệt rồi, vui lòng đợi 1–2 giây rồi bấm phím tắt lại.");
                        else
                            AlertError("Chưa duyệt ca bệnh (Dừng ký số)", "Không xác minh được ca bệnh đã duyệt ('Bỏ duyệt') trên màn hình chính eHospital. Vui lòng duyệt ca bệnh trước khi ký số.");
                        return;
                    }
                    ApprovalVerificationStatus popupCandCheck = CheckMainWindowApprovalWithLagTolerance(mainHisForPopup, pid, mainBtnForPopup, mainLblForPopup, 2600);
                    if (popupCandCheck != ApprovalVerificationStatus.Approved)
                    {
                        ReportApprovalGateBlocked(popupCandCheck, "Xem phiếu đang mở");
                        return;
                    }
                    Log("Phát hiện cửa sổ Xem phiếu đang mở (đã xác nhận Duyệt) → Tiến hành " + modeLabel + ".");
                    bool popupOk = PerformSignInPopup(popupCandidate, mainHisForPopup, mainBtnForPopup, mainLblForPopup, pid, signAndPrint, false, keepPopupOpen, new HashSet<IntPtr>());
                    if (popupOk && !keepPopupOpen)
                        ReturnToListTabWithoutClosingCase(mainHisForPopup, pid, null);
                    return;
                }
                if (visibleMainCount == 1 && mainHisCandidate != IntPtr.Zero && btnKhoaCandidate != null)
                {
                    rootHwnd = mainHisCandidate;
                    initialControls = mainCandidateControls;
                    btnKhoa = btnKhoaCandidate;
                }
            }

            if (btnKhoa == null)
            {
                AlertError("Không tìm thấy nút Duyệt", "Hãy đảm bảo bạn đang mở màn hình nhập kết quả (VD: Siêu âm / CĐHA) trên eHospital.");
                return;
            }

            // Clean any stale toast popups before starting so old messages aren't misread
            CloseAllBubbleForms(pid, rootHwnd);
            Thread.Sleep(fastMode ? 40 : 80);

            HisControlInfo btnXem = FindViewButton(initialControls, true);
            HisControlInfo lblNguoiKhoa = FindControlByName(initialControls, "lbTenNguoiKhoa");
            HisControlInfo dateEntry = FindApprovalDateEntry(initialControls);
            HisControlInfo execDateEntry = FindChildDateEntryByParentName(initialControls, "datNgayTHien");
            HisControlInfo reqDateEntry = FindChildDateEntryByParentName(initialControls, "datNgayYeuCau");

            ApprovalVerificationStatus initialSt = CheckMainWindowApprovalWithLagTolerance(
                rootHwnd,
                pid,
                btnKhoa.Hwnd,
                lblNguoiKhoa != null ? lblNguoiKhoa.Hwnd : IntPtr.Zero,
                1500);
            if (initialSt == ApprovalVerificationStatus.BusyOrTimeout)
            {
                ReportApprovalGateBlocked(initialSt, "kiểm tra trạng thái ban đầu");
                return;
            }
            bool alreadyApproved = (initialSt == ApprovalVerificationStatus.Approved);
            if (alreadyApproved)
            {
                Log("Ca này Đã duyệt sẵn → Tiếp tục bấm Xem phiếu.");
            }
            else
            {
                HisControlInfo btnLuu = FindSaveButton(initialControls);
                HisControlInfo lblCapNhat = FindControlByName(initialControls, "lbTTCapNhat");

                // Auto-select 'Nghi ngờ' before Save/Approve when conclusion is not normal (0 MSAA on normal cases, respects manual override)
                if (_config.AutoAbnormalStatusEnabled)
                {
                    try
                    {
                        IntPtr klC, klR, rGrp, rbBt, rbNn, rbBl;
                        FindConclusionStatusControls(initialControls, out klC, out klR, out rGrp, out rbBt, out rbNn, out rbBl);
                        if (rbNn != IntPtr.Zero)
                        {
                            string conclTxt = ReadConclusionText(klR, klC);
                            if (!IsNormalConclusionText(conclTxt))
                            {
                                string caseMa = GetControlText(initialControls, "Entry");
                                string casePhieu = GetControlText(initialControls, "cboSoPhieu");
                                string hkCaseKey = caseMa + "|" + casePhieu;

                                bool alreadyAppliedForCase = false;
                                if (hkCaseKey != "|")
                                {
                                    lock (_comboLock)
                                    {
                                        StatusTrackState stHk;
                                        if (_statusStates.TryGetValue(rootHwnd, out stHk) &&
                                            stHk.LastCaseKey == hkCaseKey &&
                                            stHk.AutoAppliedForCase)
                                        {
                                            alreadyAppliedForCase = true;
                                        }
                                    }
                                }

                                if (!alreadyAppliedForCase)
                                {
                                    string radioTxt = ReadConclusionRadioStatus(rGrp, rbBt, rbNn, rbBl);
                                    if (ShouldAutoMarkSuspected(conclTxt, radioTxt))
                                    {
                                        if (TrySelectSuspectedRadio(rGrp, rbBt, rbNn, rbBl, true))
                                        {
                                            if (hkCaseKey != "|")
                                            {
                                                lock (_comboLock)
                                                {
                                                    StatusTrackState stHk;
                                                    if (!_statusStates.TryGetValue(rootHwnd, out stHk))
                                                    {
                                                        stHk = new StatusTrackState();
                                                        _statusStates[rootHwnd] = stHk;
                                                    }
                                                    stHk.LastCaseKey = hkCaseKey;
                                                    stHk.AutoAppliedForCase = true;
                                                    stHk.FailCountForKey = 0;
                                                }
                                            }
                                            Log("Tự chọn trạng thái kết luận: Nghi ngờ.");
                                        }
                                    }
                                }
                            }
                        }
                    }
                    catch { }
                }

                // 1-shot approval date alignment before Save/Approve (avoids multi-round +1 min error retries)
                if (dateEntry != null && Win32Interop.IsWindowEnabled(dateEntry.Hwnd))
                {
                    string adjOld, adjNew;
                    IntPtr focusAfter = (btnLuu != null && Win32Interop.IsWindowEnabled(btnLuu.Hwnd)) ? btnLuu.Hwnd : btnKhoa.Hwnd;
                    if (AlignApprovalDateOneShot(rootHwnd, pid, ref dateEntry, ref execDateEntry, ref reqDateEntry, focusAfter, false, out adjOld, out adjNew))
                    {
                        Log("Tự cân chỉnh Ngày duyệt (1 bước): " + adjOld + " → " + adjNew);
                        Thread.Sleep(fastMode ? 60 : 90);
                    }
                }

                if (btnLuu != null && Win32Interop.IsWindowEnabled(btnLuu.Hwnd))
                {
                    bool saved = RunSaveWithRetry(rootHwnd, pid, btnLuu, btnKhoa, lblCapNhat, ref dateEntry, ref execDateEntry, ref reqDateEntry, fastMode, true);
                    if (!saved)
                        return;

                    CloseAllBubbleForms(pid, rootHwnd);
                    Thread.Sleep(fastMode ? 80 : 150);
                }

                // Re-check in case HIS auto-approved right after Save (duyetSauKhiLuu)
                ApprovalVerificationStatus postSaveSt = CheckMainWindowApprovalWithLagTolerance(
                    rootHwnd,
                    pid,
                    btnKhoa.Hwnd,
                    lblNguoiKhoa != null ? lblNguoiKhoa.Hwnd : IntPtr.Zero,
                    1500);
                if (postSaveSt == ApprovalVerificationStatus.Approved)
                {
                    Log("Đã tự duyệt sau khi Lưu → Tiếp tục Xem phiếu.");
                }
                else if (postSaveSt == ApprovalVerificationStatus.BusyOrTimeout)
                {
                    ReportApprovalGateBlocked(postSaveSt, "sau khi Lưu");
                    return;
                }
                else
                {
                    bool approved = RunApproveWithRetry(rootHwnd, pid, btnKhoa, lblNguoiKhoa, ref btnXem, ref dateEntry, ref execDateEntry, ref reqDateEntry);
                    if (!approved)
                        return;
                }
            }

            // Hard Pre-View Gate: refuse to open Xem phiếu unless strictly approved (LOGT_btnKhoa == Bỏ duyệt/Hủy duyệt)
            ApprovalVerificationStatus preViewStatus = CheckMainWindowApprovalWithLagTolerance(rootHwnd, pid, btnKhoa != null ? btnKhoa.Hwnd : IntPtr.Zero, lblNguoiKhoa != null ? lblNguoiKhoa.Hwnd : IntPtr.Zero, 2600);
            if (preViewStatus != ApprovalVerificationStatus.Approved)
            {
                ReportApprovalGateBlocked(preViewStatus, "trước khi Xem phiếu");
                return;
            }

            // Wait briefly for btnXem to be enabled
            IntPtr xemHwnd = (btnXem != null) ? btnXem.Hwnd : IntPtr.Zero;
            int waitEnable = 0;
            while (waitEnable < 2000)
            {
                if (xemHwnd == IntPtr.Zero || !Win32Interop.IsWindowEnabled(xemHwnd))
                {
                    List<HisControlInfo> refreshed = Win32Interop.ScanWindowControls(rootHwnd, pid);
                    btnXem = FindViewButton(refreshed, true);
                    if (btnXem != null) xemHwnd = btnXem.Hwnd;
                }
                if (xemHwnd != IntPtr.Zero && Win32Interop.IsWindowEnabled(xemHwnd))
                    break;
                Thread.Sleep(fastMode ? 40 : 80);
                waitEnable += (fastMode ? 40 : 80);
            }

            if (xemHwnd == IntPtr.Zero || !Win32Interop.IsWindowEnabled(xemHwnd))
            {
                AlertError("Không thể bấm Xem phiếu", "Nút 'Xem phiếu' chưa sẵn sàng hoặc đang bị khóa.");
                return;
            }

            HashSet<IntPtr> beforeViewSnapshot = new HashSet<IntPtr>(Win32Interop.GetTopLevelWindowsForPid(pid));
            bool completedCleanly = false;

            if (cloakPopup)
            {
                WindowCloakManager.BeginSession(pid, rootHwnd, beforeViewSnapshot);
            }

            try
            {
                Log(cloakPopup ? "Đang xử lý ngầm (ẩn pop-up): Xem phiếu → " + modeLabel + "..." : "Bấm 'Xem phiếu'...");
                Win32Interop.ClickControlAsync(xemHwnd);

                // Wait for review popup to open
                IntPtr popupHwnd = WaitForReviewPopup(pid, rootHwnd, beforeViewSnapshot, 15000, cloakPopup);
                if (popupHwnd == IntPtr.Zero)
                    return;

                completedCleanly = PerformSignInPopup(
                    popupHwnd,
                    rootHwnd,
                    btnKhoa != null ? btnKhoa.Hwnd : IntPtr.Zero,
                    lblNguoiKhoa != null ? lblNguoiKhoa.Hwnd : IntPtr.Zero,
                    pid,
                    signAndPrint,
                    cloakPopup,
                    keepPopupOpen,
                    beforeViewSnapshot);
            }
            finally
            {
                if (cloakPopup)
                {
                    WindowCloakManager.EndSession(pid, !completedCleanly);
                }
            }

            if (completedCleanly && !keepPopupOpen)
            {
                ReturnToListTabWithoutClosingCase(rootHwnd, pid, initialControls);
            }
        }

        public void TriggerSaveAssist(IntPtr targetWindow, int pid)
        {
            if (!_config.MasterEnabled || !_config.SaveAssistEnabled)
                return;
            if (_runningPids.ContainsKey(pid))
                return;

            SaveAssistSession prev;
            if (_saveAssistSessions.TryRemove(pid, out prev))
                prev.Cancelled = true;

            SaveAssistSession session = new SaveAssistSession();
            _saveAssistSessions[pid] = session;

            // Capture baseline window snapshot synchronously before HIS processes Ctrl+S
            HashSet<IntPtr> snapshot = new HashSet<IntPtr>(Win32Interop.GetTopLevelWindowsForPid(pid));

            Task.Run(delegate
            {
                try
                {
                    ExecuteSaveAssist(targetWindow, pid, snapshot, session);
                }
                catch (Exception ex)
                {
                    Log("[Hỗ trợ Save] Lỗi: " + ex.Message);
                }
                finally
                {
                    SaveAssistSession current;
                    if (_saveAssistSessions.TryGetValue(pid, out current) && ReferenceEquals(current, session))
                    {
                        SaveAssistSession removed;
                        _saveAssistSessions.TryRemove(pid, out removed);
                    }
                }
            });
        }

        private void ExecuteSaveAssist(IntPtr targetWindow, int pid, HashSet<IntPtr> snapshot, SaveAssistSession session)
        {
            IntPtr rootHwnd = Win32Interop.GetAncestor(targetWindow, Win32Interop.GA_ROOT);
            if (rootHwnd == IntPtr.Zero || !Win32Interop.IsWindow(rootHwnd))
                return;
            snapshot.Add(rootHwnd);

            const int pollMs = 45;
            const int timeoutMs = 4500;
            const int hardMaxWaitMs = 15000;
            Stopwatch totalSw = Stopwatch.StartNew();
            Stopwatch idleSw = Stopwatch.StartNew();
            bool verifiedScreen = false;
            HisControlInfo lblCapNhat = null;
            string beforeCapNhat = "";

            while (idleSw.ElapsedMilliseconds < timeoutMs && totalSw.ElapsedMilliseconds < hardMaxWaitMs)
            {
                if (session.Cancelled || !_config.MasterEnabled || !_config.SaveAssistEnabled)
                    return;
                if (!Win32Interop.IsWindow(rootHwnd))
                    return;

                Thread.Sleep(pollMs);

                if (session.Cancelled || !_config.MasterEnabled || !_config.SaveAssistEnabled)
                    return;

                List<IntPtr> topWins = Win32Interop.GetTopLevelWindowsForPid(pid);
                for (int i = 0; i < topWins.Count; i++)
                {
                    IntPtr w = topWins[i];
                    if (snapshot.Contains(w)) continue;
                    if (!Win32Interop.IsWindow(w) || !Win32Interop.IsWindowVisible(w)) continue;

                    List<HisControlInfo> wControls = Win32Interop.ScanWindowControls(w, pid, 32);
                    if (IsLoadingWindow(w, wControls))
                    {
                        if (totalSw.ElapsedMilliseconds < hardMaxWaitMs)
                            idleSw.Restart();
                        continue;
                    }

                    bool isBubble = IsBubbleForm(wControls);
                    string msgText = ExtractMessageText(w, wControls);

                    if (!isBubble && IsYesNoConfirmDialog(w, wControls, msgText))
                    {
                        // Let user confirm manually during Ctrl+S, then keep watching afterwards
                        snapshot.Add(w);
                        idleSw.Restart();
                        continue;
                    }

                    if (!string.IsNullOrEmpty(msgText))
                    {
                        if (IsCase1ApprovalTimeError(msgText))
                        {
                            HandleSaveAssistTimeError(rootHwnd, pid, w, wControls, session);
                            return;
                        }

                        // Leave HIS's own success or non-time error toast/dialog visible
                        return;
                    }
                }

                if (!verifiedScreen && Win32Interop.IsWindowResponsive(rootHwnd, 80))
                {
                    List<HisControlInfo> mainControls = Win32Interop.ScanWindowControls(rootHwnd, pid);
                    if (FindSaveButton(mainControls) == null && FindApprovalDateEntry(mainControls) == null)
                        return;
                    lblCapNhat = FindControlByName(mainControls, "lbTTCapNhat");
                    beforeCapNhat = (lblCapNhat != null ? (Win32Interop.GetWindowTextFast(lblCapNhat.Hwnd) ?? "").Trim() : "");
                    verifiedScreen = true;
                }

                if (verifiedScreen && idleSw.ElapsedMilliseconds >= 450 && !HasActiveLoadingWindow(pid, rootHwnd) && Win32Interop.IsWindowResponsive(rootHwnd, 80))
                {
                    string afterCapNhat = (lblCapNhat != null ? (Win32Interop.GetWindowTextFast(lblCapNhat.Hwnd) ?? "").Trim() : "");
                    if ((!string.IsNullOrEmpty(afterCapNhat) && afterCapNhat != beforeCapNhat) ||
                        (idleSw.ElapsedMilliseconds >= 1800 && !HasOpenModalDialog(pid, rootHwnd, IntPtr.Zero, snapshot)))
                    {
                        Thread.Sleep(90);
                        if (session.Cancelled || !_config.MasterEnabled || !_config.SaveAssistEnabled)
                            return;

                        List<IntPtr> lateWins = Win32Interop.GetTopLevelWindowsForPid(pid);
                        for (int i = 0; i < lateWins.Count; i++)
                        {
                            IntPtr lw = lateWins[i];
                            if (snapshot.Contains(lw)) continue;
                            if (!Win32Interop.IsWindow(lw) || !Win32Interop.IsWindowVisible(lw)) continue;

                            List<HisControlInfo> lcs = Win32Interop.ScanWindowControls(lw, pid, 32);
                            if (IsLoadingWindow(lw, lcs)) continue;
                            string lateMsg = ExtractMessageText(lw, lcs);
                            if (!string.IsNullOrEmpty(lateMsg) && IsCase1ApprovalTimeError(lateMsg))
                            {
                                HandleSaveAssistTimeError(rootHwnd, pid, lw, lcs, session);
                                return;
                            }
                        }
                        return;
                    }
                }
            }
        }

        private void HandleSaveAssistTimeError(IntPtr rootHwnd, int pid, IntPtr errHwnd, List<HisControlInfo> errControls, SaveAssistSession session)
        {
            if (session.Cancelled || !_config.MasterEnabled || !_config.SaveAssistEnabled)
                return;

            if (!_runningPids.TryAdd(pid, true))
                return;

            try
            {
                CloseToastOrDialog(errHwnd, errControls);
                CloseAllBubbleForms(pid, rootHwnd);
                Thread.Sleep(60);

                List<HisControlInfo> mainControls = Win32Interop.ScanWindowControls(rootHwnd, pid);
                HisControlInfo btnLuu = FindSaveButton(mainControls);
                HisControlInfo btnKhoa = FindApproveButton(mainControls);
                HisControlInfo lblCapNhat = FindControlByName(mainControls, "lbTTCapNhat");
                HisControlInfo dateEntry = FindApprovalDateEntry(mainControls);
                HisControlInfo execDateEntry = FindChildDateEntryByParentName(mainControls, "datNgayTHien");
                HisControlInfo reqDateEntry = FindChildDateEntryByParentName(mainControls, "datNgayYeuCau");

                if (btnLuu == null || !Win32Interop.IsWindowEnabled(btnLuu.Hwnd))
                {
                    Log("[Hỗ trợ Save] Không tìm thấy nút Lưu hoặc nút Lưu đang bị khóa.");
                    return;
                }

                if (dateEntry == null)
                {
                    AlertError("Không tìm thấy ô Ngày duyệt", "Gặp lỗi thời gian khi nhấn Ctrl+S nhưng không tìm thấy ô Ngày duyệt để tự động cân chỉnh.");
                    return;
                }

                string oldVal, newVal;
                if (!AlignApprovalDateOneShot(rootHwnd, pid, ref dateEntry, ref execDateEntry, ref reqDateEntry, btnLuu.Hwnd, true, out oldVal, out newVal))
                {
                    AlertError("Không sửa được ô Ngày duyệt", "Giá trị hiện tại: '" + oldVal + "'. Vui lòng kiểm tra định dạng ngày giờ.");
                    return;
                }

                Log("[Hỗ trợ Save] Lỗi thời gian khi nhấn Ctrl+S → Đã cân chỉnh 1 bước: " + oldVal + " → " + newVal + ". Đang Lưu lại...");
                Thread.Sleep(120);
                RunSaveWithRetry(rootHwnd, pid, btnLuu, btnKhoa, lblCapNhat, ref dateEntry, ref execDateEntry, ref reqDateEntry, _config.FastMode, false);
            }
            finally
            {
                bool removed;
                _runningPids.TryRemove(pid, out removed);
            }
        }

        private bool RunSaveWithRetry(IntPtr rootHwnd, int pid, HisControlInfo btnLuu, HisControlInfo btnKhoa, HisControlInfo lblCapNhat, ref HisControlInfo dateEntry, bool fastMode)
        {
            HisControlInfo execDate = null;
            HisControlInfo reqDate = null;
            return RunSaveWithRetry(rootHwnd, pid, btnLuu, btnKhoa, lblCapNhat, ref dateEntry, ref execDate, ref reqDate, fastMode, true);
        }

        private bool RunSaveWithRetry(IntPtr rootHwnd, int pid, HisControlInfo btnLuu, HisControlInfo btnKhoa, HisControlInfo lblCapNhat, ref HisControlInfo dateEntry, ref HisControlInfo execDateEntry, ref HisControlInfo reqDateEntry, bool fastMode, bool closeSuccessToast)
        {
            const int maxAttempts = 15;
            int pollMs = fastMode ? 40 : 70;
            const int timeoutMs = 6500;

            for (int attempt = 1; attempt <= maxAttempts; attempt++)
            {
                HashSet<IntPtr> snapshot = new HashSet<IntPtr>(Win32Interop.GetTopLevelWindowsForPid(pid));
                snapshot.Add(rootHwnd);

                // Commit any active editor (e.g. DevXUI.HtmlEdit / txtKetLuan) via LostFocus before clicking Save.
                // If AttachThreadInput was blocked (e.g. context menu / drag), fall back to mouse click on btnLuu
                // so WinForms FocusInternal() runs on HIS's own UI thread and commits the editor before Click.
                bool committed = Win32Interop.EnsureEditorCommitted(rootHwnd, btnLuu.Hwnd, fastMode ? 40 : 65);

                string beforeCapNhat = (lblCapNhat != null ? (Win32Interop.GetWindowTextFast(lblCapNhat.Hwnd) ?? "").Trim() : "");

                Log("Bấm 'Lưu' (lần " + attempt + ")...");
                if (committed)
                    Win32Interop.ClickControlAsync(btnLuu.Hwnd);
                else
                    Win32Interop.ClickControlMouseAsync(btnLuu.Hwnd);

                bool shouldRetry = false;
                int elapsed = 0;

                while (elapsed < timeoutMs)
                {
                    Thread.Sleep(pollMs);
                    elapsed += pollMs;

                    List<IntPtr> topWins = Win32Interop.GetTopLevelWindowsForPid(pid);
                    for (int i = 0; i < topWins.Count; i++)
                    {
                        IntPtr w = topWins[i];
                        if (snapshot.Contains(w)) continue;
                        if (!Win32Interop.IsWindow(w) || !Win32Interop.IsWindowVisible(w)) continue;

                        List<HisControlInfo> wControls = Win32Interop.ScanWindowControls(w, pid, 32);
                        if (IsLoadingWindow(w, wControls))
                            continue;

                        bool isBubble = IsBubbleForm(wControls);
                        string msgText = ExtractMessageText(w, wControls);

                        if (!isBubble && IsYesNoConfirmDialog(w, wControls, msgText))
                        {
                            HisControlInfo yesBtn = FindYesButton(wControls);
                            if (yesBtn != null)
                            {
                                Log("Tự động xác nhận hộp thoại Lưu: " + Shorten(msgText, 80));
                                Win32Interop.ClickControlAsync(yesBtn.Hwnd);
                                snapshot.Add(w);
                                elapsed = 0;
                                continue;
                            }
                        }

                        if (!string.IsNullOrEmpty(msgText))
                        {
                            // Case 1: Approval time must be greater than request/execution time
                            if (IsCase1ApprovalTimeError(msgText))
                            {
                                CloseToastOrDialog(w, wControls);
                                if (dateEntry == null)
                                {
                                    List<HisControlInfo> mainControls = Win32Interop.ScanWindowControls(rootHwnd, pid);
                                    dateEntry = FindApprovalDateEntry(mainControls);
                                }
                                if (dateEntry == null)
                                {
                                    AlertError("Không tìm thấy ô Ngày duyệt", "Gặp lỗi thời gian ở bước Lưu nhưng không tìm thấy ô Ngày duyệt để tự động tăng +1 phút.");
                                    return false;
                                }

                                string oldVal, newVal;
                                if (!AlignApprovalDateOneShot(rootHwnd, pid, ref dateEntry, ref execDateEntry, ref reqDateEntry, btnLuu.Hwnd, true, out oldVal, out newVal))
                                {
                                    AlertError("Không sửa được ô Ngày duyệt", "Giá trị hiện tại: '" + oldVal + "'. Vui lòng kiểm tra định dạng ngày giờ.");
                                    return false;
                                }

                                Log("Lỗi thời gian ở bước Lưu → Đã cân chỉnh ô Ngày duyệt (1 bước): " + oldVal + " → " + newVal + ". Thử lưu lại...");
                                Thread.Sleep(fastMode ? 120 : 180);
                                shouldRetry = true;
                                break;
                            }

                            // Success toast
                            if (IsSuccessSaveMessage(msgText))
                            {
                                if (closeSuccessToast)
                                    CloseToastOrDialog(w, wControls);
                                Thread.Sleep(fastMode ? 100 : 160);
                                Win32Interop.IsWindowResponsive(rootHwnd, 500);
                                Log("Lưu thành công!");
                                return true;
                            }

                            // Case 2: Any other error -> STOP and alert user!
                            AlertError("Lỗi ở bước Lưu (Dừng quy trình)", msgText);
                            return false;
                        }
                    }

                    if (shouldRetry) break;

                    // Detect completion without toast (e.g. lbTTCapNhat updated or form responsive after wait)
                    if (elapsed >= 350 && !HasActiveLoadingWindow(pid, rootHwnd) && Win32Interop.IsWindowResponsive(rootHwnd, 150))
                    {
                        string afterCapNhat = (lblCapNhat != null ? (Win32Interop.GetWindowTextFast(lblCapNhat.Hwnd) ?? "").Trim() : "");
                        if ((!string.IsNullOrEmpty(afterCapNhat) && afterCapNhat != beforeCapNhat) || elapsed >= 1500)
                        {
                            Thread.Sleep(120);

                            // Re-check once for any late error toast/dialog
                            List<IntPtr> lateWins = Win32Interop.GetTopLevelWindowsForPid(pid);
                            for (int i = 0; i < lateWins.Count; i++)
                            {
                                IntPtr lw = lateWins[i];
                                if (snapshot.Contains(lw)) continue;
                                if (!Win32Interop.IsWindow(lw) || !Win32Interop.IsWindowVisible(lw)) continue;
                                List<HisControlInfo> lcs = Win32Interop.ScanWindowControls(lw, pid, 32);
                                if (IsLoadingWindow(lw, lcs)) continue;
                                string lateMsg = ExtractMessageText(lw, lcs);
                                if (!string.IsNullOrEmpty(lateMsg))
                                {
                                    if (IsCase1ApprovalTimeError(lateMsg))
                                    {
                                        CloseToastOrDialog(lw, lcs);
                                        if (dateEntry == null)
                                        {
                                            List<HisControlInfo> mainControls = Win32Interop.ScanWindowControls(rootHwnd, pid);
                                            dateEntry = FindApprovalDateEntry(mainControls);
                                        }
                                        if (dateEntry == null)
                                        {
                                            AlertError("Không tìm thấy ô Ngày duyệt", "Gặp lỗi thời gian ở bước Lưu nhưng không tìm thấy ô Ngày duyệt để tự động tăng +1 phút.");
                                            return false;
                                        }

                                        string oldVal, newVal;
                                        if (!AlignApprovalDateOneShot(rootHwnd, pid, ref dateEntry, ref execDateEntry, ref reqDateEntry, btnLuu.Hwnd, true, out oldVal, out newVal))
                                        {
                                            AlertError("Không sửa được ô Ngày duyệt", "Giá trị hiện tại: '" + oldVal + "'. Vui lòng kiểm tra định dạng ngày giờ.");
                                            return false;
                                        }

                                        Log("Lỗi thời gian ở bước Lưu → Đã cân chỉnh ô Ngày duyệt (1 bước): " + oldVal + " → " + newVal + ". Thử lưu lại...");
                                        Thread.Sleep(fastMode ? 120 : 180);
                                        shouldRetry = true;
                                        break;
                                    }

                                    if (IsSuccessSaveMessage(lateMsg))
                                    {
                                        if (closeSuccessToast)
                                            CloseToastOrDialog(lw, lcs);
                                        Log("Lưu thành công!");
                                        return true;
                                    }

                                    AlertError("Lỗi ở bước Lưu (Dừng quy trình)", lateMsg);
                                    return false;
                                }
                            }

                            if (shouldRetry) break;

                            Log("Hoàn tất bước Lưu → Chuyển sang Duyệt.");
                            return true;
                        }
                    }
                }

                if (!shouldRetry)
                {
                    AlertError("Quá thời gian chờ Lưu", "Không nhận được phản hồi từ bước Lưu sau " + (timeoutMs / 1000) + " giây. Vui lòng kiểm tra cửa sổ eHospital.");
                    return false;
                }
            }

            AlertError("Lưu không thành công", "Đã tự động tăng phút " + maxAttempts + " lần nhưng vẫn gặp lỗi thời gian ở bước Lưu. Vui lòng kiểm tra lại ngày yêu cầu / ngày thực hiện.");
            return false;
        }

        private bool RunApproveWithRetry(IntPtr rootHwnd, int pid, HisControlInfo btnKhoa, HisControlInfo lblNguoiKhoa, ref HisControlInfo btnXem, ref HisControlInfo dateEntry, ref HisControlInfo execDateEntry, ref HisControlInfo reqDateEntry)
        {
            const int maxAttempts = 15;
            for (int attempt = 1; attempt <= maxAttempts; attempt++)
            {
                HashSet<IntPtr> snapshot = new HashSet<IntPtr>(Win32Interop.GetTopLevelWindowsForPid(pid));
                snapshot.Add(rootHwnd);

                // Commit any active editor via LostFocus before clicking Approve (mouse fallback if focus attach failed)
                bool committed = Win32Interop.EnsureEditorCommitted(rootHwnd, btnKhoa.Hwnd, 50);

                // Re-check with lag-tolerant timeout right before clicking so we NEVER click "Bỏ duyệt" on a slow read
                Stopwatch preClickSw = Stopwatch.StartNew();
                string currentBtnText = "";
                while (true)
                {
                    bool preTimedOut;
                    currentBtnText = (Win32Interop.GetWindowTextWithTimeout(btnKhoa.Hwnd, 250, out preTimedOut) ?? "").Trim();
                    if (!preTimedOut && IsUnapproveText(currentBtnText))
                    {
                        Log("Trạng thái đã chuyển sang Đã duyệt.");
                        return true;
                    }
                    if (!preTimedOut && IsApproveActionText(currentBtnText))
                    {
                        break;
                    }
                    if (!preTimedOut && !string.IsNullOrWhiteSpace(currentBtnText))
                    {
                        AlertError("Trạng thái nút Duyệt bất thường", "Nút Duyệt đang hiển thị '" + currentBtnText + "', không thể tự bấm.");
                        return false;
                    }
                    if (preClickSw.ElapsedMilliseconds >= 1500)
                    {
                        ReportApprovalGateBlocked(ApprovalVerificationStatus.BusyOrTimeout, "trước khi bấm Duyệt");
                        return false;
                    }
                    Thread.Sleep(120);
                }

                Log("Bấm 'Duyệt' (lần " + attempt + ")...");
                if (committed)
                    Win32Interop.ClickControlAsync(btnKhoa.Hwnd);
                else
                    Win32Interop.ClickControlMouseAsync(btnKhoa.Hwnd);

                bool shouldRetry = false;
                bool approved = false;
                const int timeoutMs = 12000;
                const int hardMaxWaitMs = 45000;
                Stopwatch totalSw = Stopwatch.StartNew();
                Stopwatch idleSw = Stopwatch.StartNew();

                while (idleSw.ElapsedMilliseconds < timeoutMs && totalSw.ElapsedMilliseconds < hardMaxWaitMs)
                {
                    Thread.Sleep(80);

                    List<IntPtr> topWins = Win32Interop.GetTopLevelWindowsForPid(pid);
                    for (int i = 0; i < topWins.Count; i++)
                    {
                        IntPtr w = topWins[i];
                        if (snapshot.Contains(w)) continue;
                        if (!Win32Interop.IsWindow(w) || !Win32Interop.IsWindowVisible(w)) continue;

                        List<HisControlInfo> wControls = Win32Interop.ScanWindowControls(w, pid, 32);
                        if (IsLoadingWindow(w, wControls))
                        {
                            if (totalSw.ElapsedMilliseconds < hardMaxWaitMs)
                                idleSw.Restart();
                            continue;
                        }

                        bool isBubble = IsBubbleForm(wControls);
                        string msgText = ExtractMessageText(w, wControls);

                        if (!isBubble && IsYesNoConfirmDialog(w, wControls, msgText))
                        {
                            HisControlInfo yesBtn = FindYesButton(wControls);
                            if (yesBtn != null)
                            {
                                Log("Tự động xác nhận hộp thoại: " + Shorten(msgText, 80));
                                Win32Interop.ClickControlAsync(yesBtn.Hwnd);
                                snapshot.Add(w);
                                idleSw.Restart();
                                continue;
                            }
                        }

                        if (!string.IsNullOrEmpty(msgText))
                        {
                            // Case 1: Approval time must be greater than request/execution time
                            if (IsCase1ApprovalTimeError(msgText))
                            {
                                CloseToastOrDialog(w, wControls);
                                if (dateEntry == null)
                                {
                                    List<HisControlInfo> mainControls = Win32Interop.ScanWindowControls(rootHwnd, pid);
                                    dateEntry = FindApprovalDateEntry(mainControls);
                                }
                                if (dateEntry == null)
                                {
                                    AlertError("Không tìm thấy ô Ngày duyệt", "Gặp lỗi thời gian duyệt nhưng không tìm thấy ô Ngày duyệt để tự động tăng +1 phút.");
                                    return false;
                                }

                                string oldVal, newVal;
                                if (!AlignApprovalDateOneShot(rootHwnd, pid, ref dateEntry, ref execDateEntry, ref reqDateEntry, btnKhoa.Hwnd, true, out oldVal, out newVal))
                                {
                                    AlertError("Không sửa được ô Ngày duyệt", "Giá trị hiện tại: '" + oldVal + "'. Vui lòng kiểm tra định dạng ngày giờ.");
                                    return false;
                                }

                                Log("Trường hợp 1 (lỗi ngày duyệt) → Đã cân chỉnh 1 bước: " + oldVal + " → " + newVal + ". Thử duyệt lại...");
                                Thread.Sleep(180);
                                shouldRetry = true;
                                break;
                            }

                            // Ignore harmless success notifications
                            if (IsSuccessApprovalMessage(msgText))
                            {
                                snapshot.Add(w);
                                continue;
                            }

                            // Case 2: Any other approval error -> STOP and alert user!
                            AlertError("Lỗi ở bước Duyệt (Dừng quy trình)", msgText);
                            return false;
                        }
                    }

                    if (shouldRetry) break;

                    // Strict approval check: MUST see LOGT_btnKhoa flip to "Bỏ duyệt"/"Hủy duyệt" (never trust btnXem.Enabled alone!)
                    bool btTimedOut;
                    string afterBtnText = (Win32Interop.GetWindowTextWithTimeout(btnKhoa.Hwnd, 200, out btTimedOut) ?? "").Trim();
                    string afterApprover = (lblNguoiKhoa != null && Win32Interop.IsWindow(lblNguoiKhoa.Hwnd)) ? (Win32Interop.GetWindowTextFast(lblNguoiKhoa.Hwnd) ?? "").Trim() : "";
                    if (!btTimedOut && IsStrictlyApprovedState(afterBtnText, afterApprover) && !HasActiveLoadingWindow(pid, rootHwnd))
                    {
                        Thread.Sleep(80);
                        bool btTimedOut2;
                        string confirmBtnText = (Win32Interop.GetWindowTextWithTimeout(btnKhoa.Hwnd, 200, out btTimedOut2) ?? "").Trim();
                        string confirmApprover = (lblNguoiKhoa != null && Win32Interop.IsWindow(lblNguoiKhoa.Hwnd)) ? (Win32Interop.GetWindowTextFast(lblNguoiKhoa.Hwnd) ?? "").Trim() : "";
                        if (!btTimedOut2 && IsStrictlyApprovedState(confirmBtnText, confirmApprover))
                        {
                            approved = true;
                            Log("Đã xác nhận duyệt thành công ('" + confirmBtnText + "')!");
                            break;
                        }
                    }
                }

                if (approved) return true;
                if (!shouldRetry)
                {
                    if (totalSw.ElapsedMilliseconds >= hardMaxWaitMs)
                    {
                        AlertWarning("eHospital phản hồi quá lâu ở bước Duyệt", "Cửa sổ đang tải (Loading) kéo dài quá 45 giây — đã tự dừng để tránh kẹt phím tắt. Vui lòng kiểm tra eHospital rồi thử lại.");
                    }
                    else
                    {
                        AlertError("Quá thời gian chờ Duyệt", "Không nhận được phản hồi từ bước Duyệt sau " + (timeoutMs / 1000) + " giây. Vui lòng kiểm tra cửa sổ eHospital.");
                    }
                    return false;
                }
            }

            AlertError("Duyệt không thành công", "Đã tự động tăng phút " + maxAttempts + " lần nhưng vẫn gặp lỗi thời gian duyệt. Vui lòng kiểm tra lại ngày yêu cầu / ngày thực hiện.");
            return false;
        }

        private IntPtr WaitForReviewPopup(int pid, IntPtr mainHwnd, HashSet<IntPtr> beforeSnapshot, int timeoutMs, bool fastMode)
        {
            int pollMs = fastMode ? 35 : 80;
            int hardMaxWaitMs = Math.Max(timeoutMs, 45000);
            Stopwatch totalSw = Stopwatch.StartNew();
            Stopwatch idleSw = Stopwatch.StartNew();
            while (idleSw.ElapsedMilliseconds < timeoutMs && totalSw.ElapsedMilliseconds < hardMaxWaitMs)
            {
                Thread.Sleep(pollMs);

                if (fastMode)
                    WindowCloakManager.SweepPid(pid);

                List<IntPtr> topWins = Win32Interop.GetTopLevelWindowsForPid(pid);
                for (int i = 0; i < topWins.Count; i++)
                {
                    IntPtr w = topWins[i];
                    if (w == mainHwnd || beforeSnapshot.Contains(w)) continue;
                    if (!Win32Interop.IsWindow(w) || !Win32Interop.IsWindowVisible(w)) continue;

                    List<HisControlInfo> cs = Win32Interop.ScanWindowControls(w, pid);
                    if (IsLoadingWindow(w, cs))
                    {
                        if (totalSw.ElapsedMilliseconds < hardMaxWaitMs)
                            idleSw.Restart();
                        continue;
                    }

                    if (IsBubbleForm(cs))
                    {
                        string err = ExtractMessageText(w, cs);
                        if (!string.IsNullOrEmpty(err) && LooksLikeErrorMessage(err))
                        {
                            if (fastMode) WindowCloakManager.EndSession(pid, true);
                            AlertError("Lỗi khi mở Xem phiếu", err);
                            return IntPtr.Zero;
                        }
                        beforeSnapshot.Add(w);
                        continue;
                    }

                    if (LooksLikeReviewPopup(w, cs))
                    {
                        Log(fastMode ? "Đã bắt được cửa sổ Xem phiếu (đang ẩn)." : "Đã mở pop-up Xem phiếu.");
                        return w;
                    }

                    // Unexpected error MessageBox
                    string dlgMsg = ExtractMessageText(w, cs);
                    if (!string.IsNullOrEmpty(dlgMsg) && LooksLikeErrorMessage(dlgMsg))
                    {
                        if (fastMode) WindowCloakManager.EndSession(pid, true);
                        AlertError("Lỗi khi mở Xem phiếu", dlgMsg);
                        return IntPtr.Zero;
                    }
                }
            }

            if (fastMode) WindowCloakManager.EndSession(pid, true);
            AlertError("Không thấy pop-up Xem phiếu", "Chờ quá " + (timeoutMs / 1000) + " giây nhưng không thấy cửa sổ xem trước khi in.");
            return IntPtr.Zero;
        }

        private bool PerformSignInPopup(IntPtr popupHwnd, IntPtr mainHwnd, IntPtr btnKhoaHwnd, IntPtr lblNguoiKhoaHwnd, int pid, bool signAndPrint, bool fastMode, bool keepPopupOpen, HashSet<IntPtr> baseIgnoreWindows)
        {
            string targetLabel = signAndPrint ? "Ký số và in" : "Ký số";
            int pollMs = fastMode ? 35 : 80;
            Log("Đang tìm nút '" + targetLabel + "'...");

            // Resolve approval handles ONCE so repeated pre-sign checks take <1ms (zero full-window rescans!)
            if (mainHwnd != IntPtr.Zero && (btnKhoaHwnd == IntPtr.Zero || !Win32Interop.IsWindow(btnKhoaHwnd) || !Win32Interop.IsWindowVisible(btnKhoaHwnd)))
            {
                List<HisControlInfo> mainCs = Win32Interop.ScanWindowControls(mainHwnd, pid);
                HisControlInfo bk = FindApproveButton(mainCs, true);
                HisControlInfo lb = FindControlByName(mainCs, "lbTenNguoiKhoa", true);
                btnKhoaHwnd = (bk != null) ? bk.Hwnd : IntPtr.Zero;
                lblNguoiKhoaHwnd = (lb != null) ? lb.Hwnd : IntPtr.Zero;
            }

            // Wait up to 12 seconds for buttons to appear and finish loading
            bool clicked = false;
            int waitMs = 0;
            int lastUiaAttemptMs = -1000;
            while (waitMs < 12000)
            {
                if (fastMode)
                    WindowCloakManager.SweepPid(pid);

                if (!Win32Interop.IsWindow(popupHwnd))
                {
                    if (fastMode) WindowCloakManager.EndSession(pid, true);
                    AlertError("Pop-up đã đóng", "Cửa sổ Xem phiếu đã bị đóng trước khi kịp ký số.");
                    return false;
                }

                // If a loading splash is active, wait
                if (HasActiveLoadingWindow(pid, mainHwnd))
                {
                    Thread.Sleep(pollMs);
                    waitMs += pollMs;
                    continue;
                }

                List<HisControlInfo> controls = Win32Interop.ScanWindowControls(popupHwnd, pid);
                HisControlInfo targetBtn = FindPopupSignButton(controls, signAndPrint);
                if (targetBtn != null)
                {
                    if (targetBtn.Enabled)
                    {
                        // Settle BEFORE the hard pre-sign gate so there is zero gap between check and click
                        Thread.Sleep(120);
                        if (!Win32Interop.IsWindow(popupHwnd) || !Win32Interop.IsWindow(targetBtn.Hwnd) || !Win32Interop.IsWindowEnabled(targetBtn.Hwnd))
                        {
                            Thread.Sleep(pollMs);
                            waitMs += pollMs;
                            continue;
                        }
                        // Hard Pre-Sign Gate: ensure main HIS window is strictly approved right before clicking Sign!
                        ApprovalVerificationStatus preSignSt = (mainHwnd == IntPtr.Zero)
                            ? ApprovalVerificationStatus.NotApproved
                            : CheckMainWindowApprovalWithLagTolerance(mainHwnd, pid, btnKhoaHwnd, lblNguoiKhoaHwnd, 2600);
                        if (preSignSt != ApprovalVerificationStatus.Approved)
                        {
                            if (fastMode) WindowCloakManager.EndSession(pid, true);
                            ReportApprovalGateBlocked(preSignSt, "trước khi bấm Ký số");
                            return false;
                        }
                        Log("Bấm '" + targetLabel + "'...");
                        Win32Interop.ClickControlAsync(targetBtn.Hwnd);
                        clicked = true;
                        break;
                    }
                }
                else if (waitMs >= 1000 && (waitMs - lastUiaAttemptMs) >= 150)
                {
                    lastUiaAttemptMs = waitMs;
                    // Hard Pre-Sign Gate before UIA fallback click too!
                    ApprovalVerificationStatus preSignUiaSt = (mainHwnd == IntPtr.Zero)
                        ? ApprovalVerificationStatus.NotApproved
                        : CheckMainWindowApprovalWithLagTolerance(mainHwnd, pid, btnKhoaHwnd, lblNguoiKhoaHwnd, 2600);
                    if (preSignUiaSt != ApprovalVerificationStatus.Approved)
                    {
                        if (fastMode) WindowCloakManager.EndSession(pid, true);
                        ReportApprovalGateBlocked(preSignUiaSt, "trước khi bấm Ký số (UIA)");
                        return false;
                    }
                    // Fallback to UI Automation for ToolStripButton / DevExpress BarButtonItem
                    if (TryClickPopupButtonViaUIA(popupHwnd, signAndPrint, fastMode))
                    {
                        Log("Bấm '" + targetLabel + "' (UIA)...");
                        clicked = true;
                        break;
                    }
                }

                Thread.Sleep(pollMs);
                waitMs += pollMs;
            }

            if (!clicked)
            {
                if (fastMode) WindowCloakManager.EndSession(pid, true);
                AlertError("Không tìm thấy nút " + targetLabel, "Không tìm thấy hoặc nút '" + targetLabel + "' đang bị vô hiệu hóa trên cửa sổ Xem phiếu.");
                return false;
            }

            // VMRPT09 real flow:
            //   Click BTNKYSOVAIN/BTNKYSO -> MRPT0206 confirm ("Bạn có muốn ký số tài liệu này?")
            //   -> Click OK/Yes -> optional MRPT0209/VMRPT08 -> SignFileWithLoading ("Please Wait"/"Loading ...")
            //   -> TryPrintSignedPdf() (synchronously on UI thread if signAndPrint)
            //   -> Returns cleanly to enabled/responsive popupHwnd (usually NO second OK dialog!).
            HashSet<IntPtr> handledDialogs = new HashSet<IntPtr>();
            if (baseIgnoreWindows != null)
            {
                foreach (IntPtr h in baseIgnoreWindows)
                    handledDialogs.Add(h);
            }
            handledDialogs.Add(popupHwnd);
            if (mainHwnd != IntPtr.Zero)
                handledDialogs.Add(mainHwnd);

            bool signingTriggered = false;
            bool signCompleted = false;
            bool slot1Clicked = false;
            bool retriedClick = false;
            int elapsed = 0;
            const int signTimeoutMs = 30000;

            while (elapsed < signTimeoutMs)
            {
                Thread.Sleep(pollMs);
                elapsed += pollMs;

                if (fastMode)
                    WindowCloakManager.SweepPid(pid);

                if (!Win32Interop.IsWindow(popupHwnd))
                {
                    Log("Hoàn tất! Pop-up đã tự đóng.");
                    return true;
                }

                List<IntPtr> topWins = Win32Interop.GetTopLevelWindowsForPid(pid);
                bool currentlyLoading = false;
                bool clickedConfirmThisTick = false;

                for (int i = 0; i < topWins.Count; i++)
                {
                    IntPtr w = topWins[i];
                    if (w == popupHwnd || (mainHwnd != IntPtr.Zero && w == mainHwnd)) continue;
                    if (!Win32Interop.IsWindow(w) || !Win32Interop.IsWindowVisible(w)) continue;

                    List<HisControlInfo> cs = Win32Interop.ScanWindowControls(w, pid, 32);
                    if (IsLoadingWindow(w, cs))
                    {
                        signingTriggered = true;
                        currentlyLoading = true;
                        continue;
                    }

                    // If USB Token PIN / password dialog pops up in Fast mode, reveal it immediately!
                    if (fastMode && Win32Interop.IsSensitivePinOrPasswordDialog(w))
                    {
                        WindowCloakManager.EndSession(pid, true);
                        fastMode = false;
                        Win32Interop.SetForegroundWindow(w);
                        Log("Phát hiện hộp thoại nhập PIN/Mật khẩu → Đã hiện lên để bạn nhập.");
                        signingTriggered = true;
                        handledDialogs.Add(w);
                        continue;
                    }

                    if (handledDialogs.Contains(w)) continue;

                    string text = ExtractMessageText(w, cs);
                    bool isBubble = IsBubbleForm(cs);

                    // Check signing / printing error first
                    if (!string.IsNullOrEmpty(text) && LooksLikeSigningError(text))
                    {
                        if (fastMode) WindowCloakManager.EndSession(pid, true);
                        AlertError("Lỗi ở bước Ký số / In", text);
                        return false;
                    }

                    // Handle MRPT0206, MRPT0211, MRPT0209, VMRPT08, MRPT0915 confirm/OK dialogs
                    HisControlInfo okBtn = FindOkOrConfirmButton(cs);
                    if (!isBubble && okBtn != null)
                    {
                        Log("Tự động xác nhận: " + (string.IsNullOrEmpty(text) ? "OK" : Shorten(text, 70)));
                        Win32Interop.ClickControlAsync(okBtn.Hwnd);
                        handledDialogs.Add(w);
                        signingTriggered = true;
                        clickedConfirmThisTick = true;
                        Thread.Sleep(fastMode ? 120 : 220);
                        break;
                    }

                    // Toast notification indicating success
                    if (isBubble && IsSuccessSignMessage(text))
                    {
                        Log("Nhận thông báo ký thành công!");
                        CloseToastOrDialog(w, cs);
                        handledDialogs.Add(w);
                        signingTriggered = true;
                    }
                }

                if (clickedConfirmThisTick)
                    continue;

                // Some HIS versions expose sub-signature buttons inside PANELKYSO after clicking BTNKYSO
                if (!signingTriggered && !slot1Clicked && !currentlyLoading && elapsed >= 450 && elapsed <= 2000)
                {
                    List<HisControlInfo> popupControls = Win32Interop.ScanWindowControls(popupHwnd, pid);
                    HisControlInfo slot1 = FindControlByName(popupControls, "TOOLBARKYSO1");
                    if (slot1 != null && slot1.Visible && slot1.Enabled)
                    {
                        ApprovalVerificationStatus slotSt = (mainHwnd == IntPtr.Zero)
                            ? ApprovalVerificationStatus.NotApproved
                            : CheckMainWindowApprovalWithLagTolerance(mainHwnd, pid, btnKhoaHwnd, lblNguoiKhoaHwnd, 2600);
                        if (slotSt != ApprovalVerificationStatus.Approved)
                        {
                            if (fastMode) WindowCloakManager.EndSession(pid, true);
                            ReportApprovalGateBlocked(slotSt, "trước khi chọn vị trí ký số");
                            return false;
                        }
                        Log("Chọn vị trí ký số mặc định (TOOLBARKYSO1)...");
                        Win32Interop.ClickControlAsync(slot1.Hwnd);
                        slot1Clicked = true;
                        elapsed = 0;
                        continue;
                    }
                }

                // Retry clicking sign button once if RPT09 was still finishing OnShow when first click fired
                if (!signingTriggered && !currentlyLoading && !retriedClick && elapsed >= 1400 && Win32Interop.IsWindowResponsive(popupHwnd, 120))
                {
                    List<HisControlInfo> popupControlsRetry = Win32Interop.ScanWindowControls(popupHwnd, pid);
                    HisControlInfo retryBtn = FindPopupSignButton(popupControlsRetry, signAndPrint);
                    if (retryBtn != null && retryBtn.Enabled)
                    {
                        ApprovalVerificationStatus retrySt = (mainHwnd == IntPtr.Zero)
                            ? ApprovalVerificationStatus.NotApproved
                            : CheckMainWindowApprovalWithLagTolerance(mainHwnd, pid, btnKhoaHwnd, lblNguoiKhoaHwnd, 2600);
                        if (retrySt != ApprovalVerificationStatus.Approved)
                        {
                            if (fastMode) WindowCloakManager.EndSession(pid, true);
                            ReportApprovalGateBlocked(retrySt, "trước khi thử bấm lại Ký số");
                            return false;
                        }
                        retriedClick = true;
                        Log("Thử bấm lại '" + targetLabel + "'...");
                        Win32Interop.ClickControlAsync(retryBtn.Hwnd);
                        continue;
                    }
                }

                // Completion detection for VMRPT09 when no final OK dialog is shown
                if (signingTriggered &&
                    !currentlyLoading &&
                    !HasActiveLoadingWindow(pid, mainHwnd) &&
                    !HasOpenModalDialog(pid, mainHwnd, popupHwnd, baseIgnoreWindows) &&
                    Win32Interop.IsWindowEnabled(popupHwnd) &&
                    Win32Interop.IsWindowResponsive(popupHwnd, 120))
                {
                    // Short settle check to catch late error toast or second prompt
                    Thread.Sleep(fastMode ? 130 : 250);
                    if (fastMode) WindowCloakManager.SweepPid(pid);

                    string lateError = FindNewSigningErrorText(pid, mainHwnd, popupHwnd, handledDialogs);
                    if (!string.IsNullOrEmpty(lateError))
                    {
                        if (fastMode) WindowCloakManager.EndSession(pid, true);
                        AlertError("Lỗi ở bước Ký số / In", lateError);
                        return false;
                    }

                    if (HasActiveLoadingWindow(pid, mainHwnd) ||
                        HasOpenModalDialog(pid, mainHwnd, popupHwnd, baseIgnoreWindows) ||
                        !Win32Interop.IsWindowEnabled(popupHwnd))
                    {
                        continue;
                    }

                    Log("Ký số" + (signAndPrint ? " & gửi lệnh in" : "") + " đã hoàn tất!");
                    signCompleted = true;
                    break;
                }
            }

            if (!signingTriggered)
            {
                if (fastMode) WindowCloakManager.EndSession(pid, true);
                AlertError("Quá thời gian chờ Ký số", "Không thấy hộp thoại xác nhận hoặc tiến trình ký số trên cửa sổ Xem phiếu.");
                return false;
            }

            if (!signCompleted)
            {
                if (fastMode) WindowCloakManager.EndSession(pid, true);
                AlertError("Quá thời gian chờ Ký số / In", "Tiến trình ký số hoặc in chưa hoàn tất sau " + (signTimeoutMs / 1000) + " giây. Vui lòng kiểm tra hộp thoại PIN / máy in trên eHospital.");
                return false;
            }

            if (keepPopupOpen)
            {
                if (Win32Interop.IsWindow(popupHwnd))
                {
                    Win32Interop.SetForegroundWindow(popupHwnd);
                }
                Log("Hoàn tất Ký số! Giữ nguyên cửa sổ Xem phiếu ở giữa màn hình để bạn thao tác in.");
                return true;
            }

            // Close Review Popup cleanly and verify it actually closed
            if (Win32Interop.IsWindow(popupHwnd))
            {
                Log("Đóng cửa sổ Xem phiếu...");
                List<HisControlInfo> finalControls = Win32Interop.ScanWindowControls(popupHwnd, pid);
                HisControlInfo closeBtn = FindPopupCloseButton(finalControls);
                if (closeBtn != null)
                {
                    Win32Interop.ClickControlAsync(closeBtn.Hwnd);
                    Thread.Sleep(fastMode ? 120 : 220);
                }
                if (Win32Interop.IsWindow(popupHwnd))
                {
                    Win32Interop.PostMessage(popupHwnd, Win32Interop.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                }

                int closeWait = 0;
                while (closeWait < 500 && Win32Interop.IsWindow(popupHwnd) && Win32Interop.IsWindowVisible(popupHwnd))
                {
                    Thread.Sleep(40);
                    closeWait += 40;
                }

                if (Win32Interop.IsWindow(popupHwnd) && Win32Interop.IsWindowVisible(popupHwnd))
                {
                    Log("Cảnh báo: Cửa sổ Xem phiếu chưa tự đóng → Sẽ hiện lại để bạn kiểm tra.");
                    return false;
                }
            }

            Log("Hoàn tất toàn bộ quy trình " + (fastMode ? "[FAST]" : "[CLASSIC]") + " [" + targetLabel + "]!");
            return true;
        }

        private bool HasOpenModalDialog(int pid, IntPtr mainHwnd, IntPtr popupHwnd, HashSet<IntPtr> ignoreWindows)
        {
            List<IntPtr> topWins = Win32Interop.GetTopLevelWindowsForPid(pid);
            for (int i = 0; i < topWins.Count; i++)
            {
                IntPtr w = topWins[i];
                if (w == popupHwnd || (mainHwnd != IntPtr.Zero && w == mainHwnd)) continue;
                if (ignoreWindows != null && ignoreWindows.Contains(w)) continue;
                if (!Win32Interop.IsWindow(w) || !Win32Interop.IsWindowVisible(w)) continue;

                List<HisControlInfo> cs = Win32Interop.ScanWindowControls(w, pid, 24);
                if (IsBubbleForm(cs) || IsLoadingWindow(w, cs)) continue;
                return true;
            }
            return false;
        }

        private string FindNewSigningErrorText(int pid, IntPtr mainHwnd, IntPtr popupHwnd, HashSet<IntPtr> handledDialogs)
        {
            List<IntPtr> topWins = Win32Interop.GetTopLevelWindowsForPid(pid);
            for (int i = 0; i < topWins.Count; i++)
            {
                IntPtr w = topWins[i];
                if (w == popupHwnd || (mainHwnd != IntPtr.Zero && w == mainHwnd)) continue;
                if (handledDialogs != null && handledDialogs.Contains(w)) continue;
                if (!Win32Interop.IsWindow(w) || !Win32Interop.IsWindowVisible(w)) continue;

                List<HisControlInfo> cs = Win32Interop.ScanWindowControls(w, pid, 32);
                if (IsLoadingWindow(w, cs)) continue;
                string text = ExtractMessageText(w, cs);
                if (!string.IsNullOrEmpty(text) && LooksLikeSigningError(text))
                    return text;
            }
            return "";
        }

        // ==================== Feature 2: Multi-window Default Device Watcher ====================

        public void PollDefaultDeviceAcrossWindows()
        {
            if (Interlocked.CompareExchange(ref _pollInProgress, 1, 0) != 0)
                return;

            try
            {
                PollDefaultDeviceAcrossWindowsInternal();
            }
            finally
            {
                Interlocked.Exchange(ref _pollInProgress, 0);
            }
        }

        private void PollDefaultDeviceAcrossWindowsInternal()
        {
            List<int> pids = Win32Interop.GetRunningHisPids();
            int totalHisWindows = 0;
            List<string> discoveredDevices = null;
            HashSet<IntPtr> seenCombos = new HashSet<IntPtr>();
            HashSet<IntPtr> seenWindows = new HashSet<IntPtr>();

            for (int pIdx = 0; pIdx < pids.Count; pIdx++)
            {
                int pid = pids[pIdx];
                // Never interfere with a HIS window while a hotkey workflow is actively executing on it
                if (_runningPids.ContainsKey(pid))
                {
                    totalHisWindows++;
                    continue;
                }

                List<IntPtr> topWins = Win32Interop.GetTopLevelWindowsForPid(pid);
                for (int wIdx = 0; wIdx < topWins.Count; wIdx++)
                {
                    IntPtr w = topWins[wIdx];
                    seenWindows.Add(w);

                    // Fast-exit if window is currently busy
                    if (!Win32Interop.IsWindowResponsive(w, 60))
                        continue;

                    CachedWindowControls cached = null;
                    bool cacheValid = false;
                    bool skipHiddenOrNonCls = false;
                    lock (_comboLock)
                    {
                        if (_windowCache.TryGetValue(w, out cached))
                        {
                            bool hasCaseIdCtrl =
                                (cached.PatientEntry != IntPtr.Zero && Win32Interop.IsWindow(cached.PatientEntry) && Win32Interop.IsWindowVisible(cached.PatientEntry)) ||
                                (cached.OrderCombo != IntPtr.Zero && Win32Interop.IsWindow(cached.OrderCombo) && Win32Interop.IsWindowVisible(cached.OrderCombo));
                            bool hasApproveCtrl =
                                (cached.ApproveBtn != IntPtr.Zero && Win32Interop.IsWindow(cached.ApproveBtn) && Win32Interop.IsWindowVisible(cached.ApproveBtn));
                            bool hasPrimaryFeatureCtrl =
                                (cached.DeviceCombo != IntPtr.Zero && Win32Interop.IsWindow(cached.DeviceCombo) && Win32Interop.IsWindowVisible(cached.DeviceCombo)) ||
                                (cached.RbNghiNgo != IntPtr.Zero && Win32Interop.IsWindow(cached.RbNghiNgo) && Win32Interop.IsWindowVisible(cached.RbNghiNgo));
                            bool statusHandlesAlive =
                                (cached.RbNghiNgo == IntPtr.Zero || Win32Interop.IsWindow(cached.RbNghiNgo)) &&
                                (cached.KetLuanRich == IntPtr.Zero || Win32Interop.IsWindow(cached.KetLuanRich)) &&
                                (cached.KetLuanContainer == IntPtr.Zero || Win32Interop.IsWindow(cached.KetLuanContainer));
                            bool statusNeedsRescan = _config.AutoAbnormalStatusEnabled &&
                                (cached.RbNghiNgo == IntPtr.Zero ||
                                 (cached.KetLuanRich == IntPtr.Zero && cached.KetLuanContainer == IntPtr.Zero) ||
                                 !Win32Interop.IsWindowVisible(cached.RbNghiNgo) ||
                                 (cached.KetLuanRich != IntPtr.Zero && !Win32Interop.IsWindowVisible(cached.KetLuanRich))) &&
                                unchecked(Environment.TickCount - cached.LastPartialStatusRescanTick) >= 3000;
                            if (hasCaseIdCtrl && hasApproveCtrl && hasPrimaryFeatureCtrl && statusHandlesAlive && !statusNeedsRescan)
                            {
                                cacheValid = true;
                            }
                            else if (cached.ApproveBtn != IntPtr.Zero &&
                                     Win32Interop.IsWindow(cached.ApproveBtn) &&
                                     !Win32Interop.IsWindowVisible(cached.ApproveBtn))
                            {
                                // Doctor is on DANH SÁCH while case tab remains open in background: throttle re-scans to 2000ms
                                if (unchecked(Environment.TickCount - cached.LastHiddenRescanTick) < 2000)
                                    skipHiddenOrNonCls = true;
                                else
                                    cached.LastHiddenRescanTick = Environment.TickCount;
                            }
                        }
                        else
                        {
                            int lastNonCls;
                            if (_nonClsBackoffTicks.TryGetValue(w, out lastNonCls) &&
                                unchecked(Environment.TickCount - lastNonCls) < 2000)
                            {
                                skipHiddenOrNonCls = true;
                            }
                        }
                    }

                    if (skipHiddenOrNonCls)
                    {
                        if (cached != null)
                            totalHisWindows++;
                        continue;
                    }

                    if (!cacheValid)
                    {
                        List<HisControlInfo> controls = Win32Interop.ScanWindowControls(w, pid);
                        if (controls.Count == 0 || IsBubbleForm(controls) || IsLoadingWindow(w, controls))
                            continue;

                        HisControlInfo cboFound = FindDeviceCombo(controls);
                        HisControlInfo btnKhoaFound = FindApproveButton(controls);
                        if (btnKhoaFound == null && cboFound == null)
                        {
                            lock (_comboLock)
                            {
                                _nonClsBackoffTicks[w] = Environment.TickCount;
                            }
                            continue;
                        }

                        lock (_comboLock)
                        {
                            _nonClsBackoffTicks.Remove(w);
                        }

                        cached = new CachedWindowControls();
                        cached.LastPartialStatusRescanTick = Environment.TickCount;
                        cached.LastHiddenRescanTick = Environment.TickCount;
                        cached.DeviceCombo = (cboFound != null) ? cboFound.Hwnd : IntPtr.Zero;
                        HisControlInfo entFound = FindControlByName(controls, "Entry");
                        cached.PatientEntry = (entFound != null) ? entFound.Hwnd : IntPtr.Zero;
                        HisControlInfo ordFound = FindControlByName(controls, "cboSoPhieu");
                        cached.OrderCombo = (ordFound != null) ? ordFound.Hwnd : IntPtr.Zero;
                        cached.ApproveBtn = (btnKhoaFound != null) ? btnKhoaFound.Hwnd : IntPtr.Zero;
                        HisControlInfo xemFound = FindViewButton(controls);
                        cached.ViewBtn = (xemFound != null) ? xemFound.Hwnd : IntPtr.Zero;
                        HisControlInfo lblFound = FindControlByName(controls, "lbTenNguoiKhoa");
                        cached.ApproverLabel = (lblFound != null) ? lblFound.Hwnd : IntPtr.Zero;
                        IntPtr klC, klR, rGrp, rbBt, rbNn, rbBl;
                        FindConclusionStatusControls(controls, out klC, out klR, out rGrp, out rbBt, out rbNn, out rbBl);
                        cached.KetLuanContainer = klC;
                        cached.KetLuanRich = klR;
                        cached.RadioGroup = rGrp;
                        cached.RbBinhThuong = rbBt;
                        cached.RbNghiNgo = rbNn;
                        cached.RbBenhLy = rbBl;
                        if (cached.DeviceCombo != IntPtr.Zero)
                            cached.LastItems = Win32Interop.ReadComboItems(cached.DeviceCombo);

                        // Only persist cache when all required controls were found (never poison cache on partial scan)
                        if (cached.ApproveBtn != IntPtr.Zero &&
                            (cached.PatientEntry != IntPtr.Zero || cached.OrderCombo != IntPtr.Zero) &&
                            (cached.DeviceCombo != IntPtr.Zero || cached.RbNghiNgo != IntPtr.Zero))
                        {
                            lock (_comboLock)
                            {
                                _windowCache[w] = cached;
                            }
                        }
                    }

                    totalHisWindows++;

                    if (!_config.MasterEnabled)
                        continue;

                    string maYTe = (cached.PatientEntry != IntPtr.Zero) ? (Win32Interop.GetWindowTextFast(cached.PatientEntry) ?? "").Trim() : "";
                    string soPhieu = (cached.OrderCombo != IntPtr.Zero) ? (Win32Interop.GetWindowTextFast(cached.OrderCombo) ?? "").Trim() : "";
                    string approveText = (cached.ApproveBtn != IntPtr.Zero) ? (Win32Interop.GetWindowTextFast(cached.ApproveBtn) ?? "").Trim() : "";
                    string approverText = (cached.ApproverLabel != IntPtr.Zero) ? (Win32Interop.GetWindowTextFast(cached.ApproverLabel) ?? "").Trim() : "";
                    bool approved = IsStrictlyApprovedState(approveText, approverText);

                    // Re-confirm responsiveness so we never act on blank text returned during a transient hitch
                    if (!Win32Interop.IsWindowResponsive(w, 60))
                        continue;

                    string caseKey = maYTe + "|" + soPhieu;

                    // Feature 3: Passive auto-select 'Nghi ngờ' when conclusion is abnormal (fault-isolated, 0 MSAA on normal cases, once-per-case override safety)
                    if (_config.AutoAbnormalStatusEnabled && !approved && caseKey != "|" &&
                        cached.RbNghiNgo != IntPtr.Zero && Win32Interop.IsWindowVisible(cached.RbNghiNgo) && Win32Interop.IsWindowEnabled(cached.RbNghiNgo))
                    {
                        try
                        {
                            IntPtr focusedHwnd;
                            bool inMenuOrCapture;
                            Win32Interop.GetWindowGuiFocusAndMenuState(w, out focusedHwnd, out inMenuOrCapture);
                            bool typingInKetLuan = (focusedHwnd != IntPtr.Zero) &&
                                (focusedHwnd == cached.KetLuanRich ||
                                 focusedHwnd == cached.KetLuanContainer ||
                                 (cached.KetLuanContainer != IntPtr.Zero && Win32Interop.GetParent(focusedHwnd) == cached.KetLuanContainer));

                            if (!inMenuOrCapture)
                            {
                                string conclTxt = ReadConclusionText(cached.KetLuanRich, cached.KetLuanContainer);
                                bool isAbnormalText = !IsNormalConclusionText(conclTxt);
                                string normConcl = isAbnormalText ? HisQuickHistory.ModalityClassifier.NormalizeText(conclTxt) : "";
                                bool shouldAutoSuspect = false;
                                lock (_comboLock)
                                {
                                    StatusTrackState st;
                                    if (!_statusStates.TryGetValue(w, out st))
                                    {
                                        st = new StatusTrackState();
                                        _statusStates[w] = st;
                                    }
                                    if (st.LastCaseKey != caseKey)
                                    {
                                        st.LastCaseKey = caseKey;
                                        st.LastNormConclusion = "";
                                        st.StableTicks = 0;
                                        st.AutoAppliedForCase = false;
                                        st.FailCountForKey = 0;
                                    }
                                    if (isAbnormalText && normConcl.Length >= 3)
                                    {
                                        if (string.Equals(st.LastNormConclusion, normConcl, StringComparison.Ordinal))
                                            st.StableTicks++;
                                        else
                                        {
                                            st.LastNormConclusion = normConcl;
                                            st.StableTicks = 1;
                                            st.FailCountForKey = 0;
                                        }
                                        if (st.StableTicks >= 2 && !st.AutoAppliedForCase && st.FailCountForKey < 2)
                                        {
                                            shouldAutoSuspect = true;
                                        }
                                    }
                                    else
                                    {
                                        st.LastNormConclusion = "";
                                        st.StableTicks = 0;
                                        st.FailCountForKey = 0;
                                    }
                                }

                                if (shouldAutoSuspect && !_runningPids.ContainsKey(pid))
                                {
                                    string curRadio = ReadConclusionRadioStatus(cached.RadioGroup, cached.RbBinhThuong, cached.RbNghiNgo, cached.RbBenhLy);
                                    if (ShouldAutoMarkSuspected(conclTxt, curRadio))
                                    {
                                        if (!_runningPids.ContainsKey(pid) &&
                                            TrySelectSuspectedRadio(cached.RadioGroup, cached.RbBinhThuong, cached.RbNghiNgo, cached.RbBenhLy, !typingInKetLuan))
                                        {
                                            lock (_comboLock)
                                            {
                                                StatusTrackState curSt;
                                                if (_statusStates.TryGetValue(w, out curSt) && curSt.LastCaseKey == caseKey)
                                                {
                                                    curSt.AutoAppliedForCase = true;
                                                    curSt.FailCountForKey = 0;
                                                }
                                            }
                                            Log("Tự chọn trạng thái kết luận: Nghi ngờ (ca " + maYTe + ").");
                                        }
                                        else if (!_runningPids.ContainsKey(pid))
                                        {
                                            lock (_comboLock)
                                            {
                                                StatusTrackState curSt;
                                                if (_statusStates.TryGetValue(w, out curSt) && curSt.LastCaseKey == caseKey)
                                                    curSt.FailCountForKey++;
                                            }
                                        }
                                    }
                                    else if (!string.IsNullOrEmpty(curRadio))
                                    {
                                        // Already 'Nghi ngờ' or 'Bệnh lý' -> mark handled for this case so we never re-query MSAA
                                        lock (_comboLock)
                                        {
                                            StatusTrackState curSt;
                                            if (_statusStates.TryGetValue(w, out curSt) && curSt.LastCaseKey == caseKey)
                                            {
                                                curSt.AutoAppliedForCase = true;
                                                curSt.FailCountForKey = 0;
                                            }
                                        }
                                    }
                                }
                            }
                        }
                        catch { }
                    }

                    if (cached.DeviceCombo == IntPtr.Zero || !Win32Interop.IsWindowVisible(cached.DeviceCombo))
                        continue;

                    seenCombos.Add(cached.DeviceCombo);

                    // Only re-read ComboBox item list if count changed or empty
                    IntPtr cntPtr;
                    int cbCount = -1;
                    if (Win32Interop.SendMessageTimeout(cached.DeviceCombo, Win32Interop.CB_GETCOUNT, IntPtr.Zero, IntPtr.Zero, Win32Interop.SMTO_ABORTIFHUNG, 60, out cntPtr) != IntPtr.Zero)
                        cbCount = unchecked((int)cntPtr.ToInt64());

                    if (cached.LastItems == null || cached.LastItems.Count == 0 || (cbCount >= 0 && cbCount != cached.LastItems.Count))
                        cached.LastItems = Win32Interop.ReadComboItems(cached.DeviceCombo);

                    List<string> items = cached.LastItems;
                    if (items != null && items.Count > 0 && discoveredDevices == null)
                        discoveredDevices = items;

                    int curSel = -1;
                    bool hasValidCurSel = Win32Interop.TryGetComboSelectedIndex(cached.DeviceCombo, out curSel);
                    bool cboEnabled = Win32Interop.IsWindowEnabled(cached.DeviceCombo);

                    if (!_config.DefaultDeviceEnabled || string.IsNullOrEmpty(_config.SelectedDevice) || !hasValidCurSel)
                        continue;

                    ComboTrackState state;
                    bool shouldSelect = false;
                    int targetIdx = -1;
                    lock (_comboLock)
                    {
                        if (!_comboStates.TryGetValue(cached.DeviceCombo, out state))
                        {
                            state = new ComboTrackState();
                            _comboStates[cached.DeviceCombo] = state;
                        }

                        if (caseKey != state.LastCaseKey)
                        {
                            state.AppliedForCaseKey = null;
                            state.ApplyCountForCase = 0;
                        }

                        if (curSel == -1 && state.LastCurSel >= 0)
                            state.AppliedForCaseKey = null;

                        state.LastCurSel = curSel;
                        state.LastCaseKey = caseKey;

                        bool canApply = cboEnabled &&
                                        !approved &&
                                        curSel == -1 &&
                                        caseKey != "|" &&
                                        state.AppliedForCaseKey != caseKey &&
                                        state.ApplyCountForCase < 3;

                        if (canApply && items != null)
                        {
                            targetIdx = FindDeviceIndex(items, _config.SelectedDevice);
                            shouldSelect = (targetIdx >= 0);
                        }
                    }

                    // Call SelectComboItem OUTSIDE _comboLock so UI thread stalls never block other threads
                    if (shouldSelect && !_runningPids.ContainsKey(pid))
                    {
                        bool ok = Win32Interop.SelectComboItem(cached.DeviceCombo, targetIdx);
                        if (ok)
                        {
                            lock (_comboLock)
                            {
                                ComboTrackState curState;
                                if (_comboStates.TryGetValue(cached.DeviceCombo, out curState))
                                {
                                    curState.AppliedForCaseKey = caseKey;
                                    curState.LastCurSel = targetIdx;
                                    curState.ApplyCountForCase++;
                                }
                            }
                            Log("Tự động chọn thiết bị mặc định: '" + items[targetIdx] + "' (ca " + maYTe + " / " + soPhieu + ").");
                        }
                    }
                }
            }

            // Cleanup closed combo & window handles
            lock (_comboLock)
            {
                List<IntPtr> staleCombos = new List<IntPtr>();
                foreach (IntPtr h in _comboStates.Keys)
                {
                    if (!seenCombos.Contains(h) && !Win32Interop.IsWindow(h))
                        staleCombos.Add(h);
                }
                for (int i = 0; i < staleCombos.Count; i++)
                    _comboStates.Remove(staleCombos[i]);

                List<IntPtr> staleWins = new List<IntPtr>();
                foreach (IntPtr w in _windowCache.Keys)
                {
                    if (!seenWindows.Contains(w) && !Win32Interop.IsWindow(w))
                        staleWins.Add(w);
                }
                for (int i = 0; i < staleWins.Count; i++)
                {
                    _windowCache.Remove(staleWins[i]);
                    _statusStates.Remove(staleWins[i]);
                }

                List<IntPtr> staleNonCls = new List<IntPtr>();
                foreach (IntPtr w in _nonClsBackoffTicks.Keys)
                {
                    if (!seenWindows.Contains(w) && !Win32Interop.IsWindow(w))
                        staleNonCls.Add(w);
                }
                for (int i = 0; i < staleNonCls.Count; i++)
                    _nonClsBackoffTicks.Remove(staleNonCls[i]);
            }

            if (totalHisWindows != _lastWindowCount)
            {
                _lastWindowCount = totalHisWindows;
                Action<int> countHandler = ConnectedWindowCountChanged;
                if (countHandler != null) countHandler(totalHisWindows);
            }

            if (discoveredDevices != null && discoveredDevices.Count > 0)
            {
                if (!ListsEqual(_config.CachedDevices, discoveredDevices))
                {
                    _config.UpdateCachedDevices(discoveredDevices);
                    Action<List<string>> devHandler = DevicesDiscovered;
                    if (devHandler != null) devHandler(new List<string>(discoveredDevices));
                }
            }
        }

        public List<string> RefreshDevicesNow()
        {
            return RefreshDevicesNow(true);
        }

        public List<string> RefreshDevicesNow(bool saveConfig)
        {
            List<int> pids = Win32Interop.GetRunningHisPids();
            for (int pIdx = 0; pIdx < pids.Count; pIdx++)
            {
                List<IntPtr> wins = Win32Interop.GetTopLevelWindowsForPid(pids[pIdx]);
                for (int wIdx = 0; wIdx < wins.Count; wIdx++)
                {
                    List<HisControlInfo> controls = Win32Interop.ScanWindowControls(wins[wIdx], pids[pIdx]);
                    HisControlInfo cbo = FindDeviceCombo(controls);
                    if (cbo != null)
                    {
                        List<string> items = Win32Interop.ReadComboItems(cbo.Hwnd);
                        if (items.Count > 0)
                        {
                            if (saveConfig)
                            {
                                _config.UpdateCachedDevices(items);
                                Action<List<string>> devHandler = DevicesDiscovered;
                                if (devHandler != null) devHandler(new List<string>(items));
                            }
                            return items;
                        }
                    }
                }
            }
            return new List<string>(_config.CachedDevices);
        }

        public List<HisWindowSummary> InspectLiveWindowsReadOnly()
        {
            List<HisWindowSummary> summaries = new List<HisWindowSummary>();
            List<int> pids = Win32Interop.GetRunningHisPids();
            for (int pIdx = 0; pIdx < pids.Count; pIdx++)
            {
                int pid = pids[pIdx];
                List<IntPtr> wins = Win32Interop.GetTopLevelWindowsForPid(pid);
                for (int wIdx = 0; wIdx < wins.Count; wIdx++)
                {
                    IntPtr w = wins[wIdx];
                    List<HisControlInfo> cs = Win32Interop.ScanWindowControls(w, pid);
                    if (IsBubbleForm(cs) || IsLoadingWindow(w, cs)) continue;

                    HisControlInfo btnKhoa = FindApproveButton(cs);
                    HisControlInfo btnXem = FindViewButton(cs);
                    HisControlInfo cbo = FindDeviceCombo(cs);
                    HisControlInfo dateEntry = FindApprovalDateEntry(cs);
                    HisControlInfo lblNguoiKhoa = FindControlByName(cs, "lbTenNguoiKhoa");

                    if (btnKhoa == null && cbo == null) continue;

                    HisWindowSummary s = new HisWindowSummary();
                    s.Pid = pid;
                    s.Hwnd = w;
                    s.Title = GetControlText(cs, "lbHeader");
                    if (string.IsNullOrEmpty(s.Title)) s.Title = Win32Interop.GetWindowTextFast(w);
                    s.PatientCode = GetControlText(cs, "Entry");
                    s.OrderCode = GetControlText(cs, "cboSoPhieu");
                    s.ApproveButtonText = btnKhoa != null ? btnKhoa.Text : "";
                    s.IsApproved = IsAlreadyApproved(btnKhoa, btnXem, lblNguoiKhoa);
                    s.HasDateEntry = (dateEntry != null);
                    s.HasDeviceCombo = (cbo != null);
                    s.HasViewButton = (btnXem != null);
                    s.HasSaveButton = (FindSaveButton(cs) != null);
                    if (cbo != null)
                    {
                        List<string> items = Win32Interop.ReadComboItems(cbo.Hwnd);
                        s.DeviceCount = items.Count;
                        int cur = Win32Interop.GetComboSelectedIndex(cbo.Hwnd);
                        s.DeviceComboText = (cur >= 0 && cur < items.Count) ? items[cur] : "";
                    }
                    summaries.Add(s);
                }
            }
            return summaries;
        }

        // ==================== Control Finding Helpers ====================

        public static HisControlInfo FindControlByName(List<HisControlInfo> controls, string name)
        {
            return FindControlByName(controls, name, false);
        }

        public static HisControlInfo FindControlByName(List<HisControlInfo> controls, string name, bool requireVisible)
        {
            HisControlInfo hiddenFallback = null;
            for (int i = 0; i < controls.Count; i++)
            {
                if (string.Equals(controls[i].ControlName, name, StringComparison.OrdinalIgnoreCase))
                {
                    if (controls[i].Visible)
                        return controls[i];
                    if (!requireVisible && hiddenFallback == null)
                        hiddenFallback = controls[i];
                }
            }
            return requireVisible ? null : hiddenFallback;
        }

        public static HisControlInfo FindSaveButton(List<HisControlInfo> controls)
        {
            HisControlInfo byName = FindControlByName(controls, "LOGT_btnLuu");
            if (byName != null) return byName;

            HisControlInfo hiddenFallback = null;
            for (int i = 0; i < controls.Count; i++)
            {
                HisControlInfo c = controls[i];
                if (c.ClassName.IndexOf("BUTTON", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    string t = (c.Text ?? "").Trim();
                    if (string.Equals(t, "Lưu", StringComparison.OrdinalIgnoreCase))
                    {
                        if (c.Visible) return c;
                        if (hiddenFallback == null) hiddenFallback = c;
                    }
                }
            }
            return hiddenFallback;
        }

        public static HisControlInfo FindApproveButton(List<HisControlInfo> controls)
        {
            return FindApproveButton(controls, false);
        }

        public static HisControlInfo FindApproveButton(List<HisControlInfo> controls, bool requireVisible)
        {
            HisControlInfo byName = FindControlByName(controls, "LOGT_btnKhoa", requireVisible);
            if (byName != null) return byName;

            HisControlInfo hiddenFallback = null;
            for (int i = 0; i < controls.Count; i++)
            {
                HisControlInfo c = controls[i];
                if (requireVisible && !c.Visible) continue;
                if (c.ClassName.IndexOf("BUTTON", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    string t = (c.Text ?? "").Trim();
                    if (string.Equals(t, "Duyệt", StringComparison.OrdinalIgnoreCase) ||
                        IsUnapproveText(t))
                    {
                        if (c.Visible) return c;
                        if (!requireVisible && hiddenFallback == null) hiddenFallback = c;
                    }
                }
            }
            return requireVisible ? null : hiddenFallback;
        }

        public static HisControlInfo FindViewButton(List<HisControlInfo> controls)
        {
            return FindViewButton(controls, false);
        }

        public static HisControlInfo FindViewButton(List<HisControlInfo> controls, bool requireVisible)
        {
            HisControlInfo byName = FindControlByName(controls, "btnXem", requireVisible);
            if (byName != null) return byName;

            HisControlInfo hiddenFallback = null;
            for (int i = 0; i < controls.Count; i++)
            {
                HisControlInfo c = controls[i];
                if (requireVisible && !c.Visible) continue;
                if (c.ClassName.IndexOf("BUTTON", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    string t = (c.Text ?? "").Trim();
                    if (string.Equals(t, "Xem phiếu", StringComparison.OrdinalIgnoreCase))
                    {
                        if (c.Visible) return c;
                        if (!requireVisible && hiddenFallback == null) hiddenFallback = c;
                    }
                }
            }
            return requireVisible ? null : hiddenFallback;
        }

        public static HisControlInfo FindApprovalDateEntry(List<HisControlInfo> controls)
        {
            HisControlInfo hiddenFallback = null;
            for (int p = 0; p < controls.Count; p++)
            {
                HisControlInfo parent = controls[p];
                if (!string.Equals(parent.ControlName, "datNGAYKHOADULIEU", StringComparison.OrdinalIgnoreCase))
                    continue;
                for (int i = 0; i < controls.Count; i++)
                {
                    HisControlInfo c = controls[i];
                    if (c.ParentHwnd == parent.Hwnd &&
                        (string.Equals(c.ControlName, "dateEntry", StringComparison.OrdinalIgnoreCase) ||
                         c.ClassName.IndexOf("EDIT", StringComparison.OrdinalIgnoreCase) >= 0))
                    {
                        if (parent.Visible && c.Visible)
                            return c;
                        if (hiddenFallback == null)
                            hiddenFallback = c;
                    }
                }
            }
            if (hiddenFallback != null)
                return hiddenFallback;

            // Spatial fallback: Edit box immediately to the right of "Ngày duyệt" label
            HisControlInfo label = FindControlByName(controls, "lbNGAYKHOADULIEU");
            if (label == null)
            {
                HisControlInfo hiddenLabel = null;
                for (int i = 0; i < controls.Count; i++)
                {
                    if (string.Equals((controls[i].Text ?? "").Trim(), "Ngày duyệt", StringComparison.OrdinalIgnoreCase))
                    {
                        if (controls[i].Visible)
                        {
                            label = controls[i];
                            break;
                        }
                        if (hiddenLabel == null)
                            hiddenLabel = controls[i];
                    }
                }
                if (label == null) label = hiddenLabel;
            }
            if (label != null)
            {
                int rowTol = (int)Math.Round(15 * GetScaleForControls(controls));
                for (int i = 0; i < controls.Count; i++)
                {
                    HisControlInfo c = controls[i];
                    if (c.ClassName.IndexOf("EDIT", StringComparison.OrdinalIgnoreCase) >= 0 &&
                        Math.Abs(c.Rect.Top - label.Rect.Top) <= rowTol &&
                        c.Rect.Left >= label.Rect.Left)
                    {
                        if (c.Visible)
                            return c;
                        if (hiddenFallback == null)
                            hiddenFallback = c;
                    }
                }
            }
            return hiddenFallback;
        }

        public static HisControlInfo FindDeviceCombo(List<HisControlInfo> controls)
        {
            HisControlInfo hiddenFallback = null;
            for (int i = 0; i < controls.Count; i++)
            {
                HisControlInfo c = controls[i];
                if (!string.IsNullOrEmpty(c.ControlName) &&
                    c.ControlName.StartsWith("cboThietBi", StringComparison.OrdinalIgnoreCase) &&
                    c.ClassName.IndexOf("COMBOBOX", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    if (c.Visible)
                        return c;
                    if (hiddenFallback == null)
                        hiddenFallback = c;
                }
            }
            if (hiddenFallback != null)
                return hiddenFallback;

            // Spatial fallback: ComboBox to the right of "Thiết bị" label
            HisControlInfo label = null;
            HisControlInfo hiddenLabel = null;
            for (int i = 0; i < controls.Count; i++)
            {
                if (string.Equals((controls[i].Text ?? "").Trim(), "Thiết bị", StringComparison.OrdinalIgnoreCase))
                {
                    if (controls[i].Visible)
                    {
                        label = controls[i];
                        break;
                    }
                    if (hiddenLabel == null)
                        hiddenLabel = controls[i];
                }
            }
            if (label == null) label = hiddenLabel;
            if (label != null)
            {
                int rowTol = (int)Math.Round(15 * GetScaleForControls(controls));
                for (int i = 0; i < controls.Count; i++)
                {
                    HisControlInfo c = controls[i];
                    if (c.ClassName.IndexOf("COMBOBOX", StringComparison.OrdinalIgnoreCase) >= 0 &&
                        Math.Abs(c.Rect.Top - label.Rect.Top) <= rowTol &&
                        c.Rect.Left >= label.Rect.Left)
                    {
                        if (c.Visible)
                            return c;
                        if (hiddenFallback == null)
                            hiddenFallback = c;
                    }
                }
            }
            return hiddenFallback;
        }

        private static float GetScaleForControls(List<HisControlInfo> controls)
        {
            if (controls != null && controls.Count > 0 && controls[0].Hwnd != IntPtr.Zero)
                return HisQuickHistory.Win32Helper.GetDpiScaleForWindow(controls[0].Hwnd);
            return HisQuickHistory.Win32Helper.GetSystemDpiScale();
        }

        private static HisControlInfo FindPopupSignButton(List<HisControlInfo> controls, bool signAndPrint)
        {
            HisControlInfo hiddenFallback = null;
            for (int i = 0; i < controls.Count; i++)
            {
                HisControlInfo c = controls[i];
                string name = (c.ControlName ?? "").Trim();
                string text = (c.Text ?? "").Trim();
                bool match = false;
                if (signAndPrint)
                {
                    match = string.Equals(name, "BTNKYSOVAIN", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(text, "Ký số và in", StringComparison.OrdinalIgnoreCase) ||
                            text.IndexOf("Ký số và in", StringComparison.OrdinalIgnoreCase) >= 0;
                }
                else
                {
                    match = string.Equals(name, "BTNKYSO", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(text, "Ký số", StringComparison.OrdinalIgnoreCase);
                }
                if (match)
                {
                    if (c.Visible) return c;
                    if (hiddenFallback == null) hiddenFallback = c;
                }
            }
            return hiddenFallback;
        }

        private static HisControlInfo FindPopupCloseButton(List<HisControlInfo> controls)
        {
            string[] names = new string[] { "btnDong", "BTN_DONG", "BTNDONG", "btnClose" };
            for (int n = 0; n < names.Length; n++)
            {
                HisControlInfo c = FindControlByName(controls, names[n]);
                if (c != null && c.Visible) return c;
            }
            for (int i = 0; i < controls.Count; i++)
            {
                HisControlInfo c = controls[i];
                if (c.Visible && c.ClassName.IndexOf("BUTTON", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    string t = (c.Text ?? "").Trim();
                    if (string.Equals(t, "Đóng", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(t, "Close", StringComparison.OrdinalIgnoreCase))
                        return c;
                }
            }
            return null;
        }

        private static HisControlInfo FindOkOrConfirmButton(List<HisControlInfo> controls)
        {
            for (int i = 0; i < controls.Count; i++)
            {
                HisControlInfo c = controls[i];
                if (!c.Visible || !c.Enabled) continue;
                string name = (c.ControlName ?? "").Trim();
                string text = (c.Text ?? "").Trim();
                if (string.Equals(name, "OKButton", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(text, "OK", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(text, "Đồng ý", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(text, "Yes", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(text, "Có", StringComparison.OrdinalIgnoreCase))
                    return c;
            }
            return null;
        }

        private static HisControlInfo FindYesButton(List<HisControlInfo> controls)
        {
            for (int i = 0; i < controls.Count; i++)
            {
                HisControlInfo c = controls[i];
                if (!c.Visible || !c.Enabled) continue;
                string text = (c.Text ?? "").Trim();
                if (string.Equals(text, "Yes", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(text, "Có", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(text, "Đồng ý", StringComparison.OrdinalIgnoreCase))
                    return c;
            }
            return null;
        }

        private static bool TryClickPopupButtonViaUIA(IntPtr popupHwnd, bool signAndPrint, bool fastMode)
        {
            if (popupHwnd == IntPtr.Zero || !Win32Interop.IsWindowResponsive(popupHwnd, 120))
                return false;

            long myGen;
            lock (_uiaLock)
            {
                if (_uiaInFlightActive)
                {
                    // Auto-recover if the stuck popup window has already closed
                    if (_uiaInFlightHwnd == IntPtr.Zero || !Win32Interop.IsWindow(_uiaInFlightHwnd))
                    {
                        _uiaInFlightActive = false;
                    }
                    else
                    {
                        return false;
                    }
                }
                myGen = ++_uiaInFlightGen;
                _uiaInFlightActive = true;
                _uiaInFlightHwnd = popupHwnd;
            }

            UiaCancelFlag cancelFlag = new UiaCancelFlag();
            bool taskStarted = false;
            try
            {
                Task<bool> uiaTask = Task.Run(delegate()
                {
                    try
                    {
                        if (cancelFlag.Cancelled || !Win32Interop.IsWindow(popupHwnd))
                            return false;

                        AutomationElement root = AutomationElement.FromHandle(popupHwnd);
                        if (root == null) return false;
                        OrCondition btnCond = new OrCondition(
                            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.MenuItem));
                        AutomationElementCollection all = root.FindAll(TreeScope.Descendants, btnCond);
                        for (int i = 0; i < all.Count; i++)
                        {
                            if (cancelFlag.Cancelled || !Win32Interop.IsWindow(popupHwnd))
                                return false;

                            AutomationElement el = all[i];
                            string name = (el.Current.Name ?? "").Trim();
                            bool match = signAndPrint
                                ? (name.IndexOf("Ký số và in", StringComparison.OrdinalIgnoreCase) >= 0)
                                : string.Equals(name, "Ký số", StringComparison.OrdinalIgnoreCase);

                            if (!match || !el.Current.IsEnabled) continue;

                            object patternObj;
                            if (el.TryGetCurrentPattern(InvokePattern.Pattern, out patternObj))
                            {
                                if (cancelFlag.Cancelled || !Win32Interop.IsWindow(popupHwnd))
                                    return false;
                                ((InvokePattern)patternObj).Invoke();
                                return true;
                            }

                            if (!fastMode)
                            {
                                System.Windows.Rect rect = el.Current.BoundingRectangle;
                                if (!rect.IsEmpty && rect.Width > 0 && rect.Height > 0)
                                {
                                    if (cancelFlag.Cancelled || !Win32Interop.IsWindow(popupHwnd))
                                        return false;
                                    int cx = (int)(rect.Left + rect.Width / 2);
                                    int cy = (int)(rect.Top + rect.Height / 2);
                                    Win32Interop.PhysicalClickScreenPoint(cx, cy);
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
                        lock (_uiaLock)
                        {
                            if (_uiaInFlightGen == myGen)
                                _uiaInFlightActive = false;
                        }
                    }
                    return false;
                });
                taskStarted = true;

                if (uiaTask.Wait(1500))
                    return uiaTask.Result;

                cancelFlag.Cancelled = true;
            }
            catch
            {
                cancelFlag.Cancelled = true;
                if (!taskStarted)
                {
                    lock (_uiaLock)
                    {
                        if (_uiaInFlightGen == myGen)
                            _uiaInFlightActive = false;
                    }
                }
            }
            return false;
        }

        private static bool LooksLikeReviewPopup(IntPtr hwnd, List<HisControlInfo> controls)
        {
            if (FindApproveButton(controls) != null)
                return false;

            if (FindPopupSignButton(controls, true) != null || FindPopupSignButton(controls, false) != null)
                return true;

            string title = (Win32Interop.GetWindowTextFast(hwnd) ?? "").Trim();
            if (title.IndexOf("RPT09", StringComparison.OrdinalIgnoreCase) >= 0 ||
                title.IndexOf("Xem phiếu", StringComparison.OrdinalIgnoreCase) >= 0)
                return true;

            return false;
        }

        public static bool ComputeOneShotApprovalTarget(
            string approvalText,
            string execText,
            string reqText,
            bool forceIncrement,
            out DateTime targetDt,
            out bool hasSeconds)
        {
            targetDt = DateTime.MinValue;
            hasSeconds = true;

            DateTime approvalDt;
            if (!Win32Interop.TryParseHisDateTime(approvalText, out approvalDt, out hasSeconds))
                return false;

            DateTime minReq = DateTime.MinValue;
            bool hasMinReq = false;

            DateTime execDt;
            bool hsDummy;
            if (Win32Interop.TryParseHisDateTime(execText, out execDt, out hsDummy))
            {
                minReq = execDt;
                hasMinReq = true;
            }

            DateTime reqDt;
            if (Win32Interop.TryParseHisDateTime(reqText, out reqDt, out hsDummy))
            {
                if (!hasMinReq || reqDt > minReq)
                {
                    minReq = reqDt;
                    hasMinReq = true;
                }
            }

            if (!forceIncrement)
            {
                if (hasMinReq && approvalDt <= minReq)
                {
                    targetDt = minReq.AddMinutes(1);
                    return true;
                }
                return false;
            }

            DateTime baseDt = (hasMinReq && minReq > approvalDt) ? minReq : approvalDt;
            targetDt = baseDt.AddMinutes(1);
            return true;
        }

        private static HisControlInfo FindChildDateEntryByParentName(List<HisControlInfo> controls, string parentName)
        {
            if (controls == null || string.IsNullOrEmpty(parentName)) return null;
            HisControlInfo hiddenFallback = null;
            for (int p = 0; p < controls.Count; p++)
            {
                HisControlInfo parent = controls[p];
                if (!string.Equals(parent.ControlName, parentName, StringComparison.OrdinalIgnoreCase))
                    continue;
                for (int i = 0; i < controls.Count; i++)
                {
                    HisControlInfo c = controls[i];
                    if (c.ParentHwnd == parent.Hwnd &&
                        (string.Equals(c.ControlName, "dateEntry", StringComparison.OrdinalIgnoreCase) ||
                         c.ClassName.IndexOf("EDIT", StringComparison.OrdinalIgnoreCase) >= 0))
                    {
                        if (parent.Visible && c.Visible)
                            return c;
                        if (hiddenFallback == null)
                            hiddenFallback = c;
                    }
                }
            }
            return hiddenFallback;
        }

        private static bool AlignApprovalDateOneShot(
            IntPtr rootHwnd,
            int pid,
            ref HisControlInfo dateEntry,
            ref HisControlInfo execDateEntry,
            ref HisControlInfo reqDateEntry,
            IntPtr focusAfterHwnd,
            bool forceIncrement,
            out string oldVal,
            out string newVal)
        {
            oldVal = "";
            newVal = "";
            if (dateEntry == null || !Win32Interop.IsWindow(dateEntry.Hwnd))
            {
                List<HisControlInfo> refreshed = Win32Interop.ScanWindowControls(rootHwnd, pid);
                dateEntry = FindApprovalDateEntry(refreshed);
                execDateEntry = FindChildDateEntryByParentName(refreshed, "datNgayTHien");
                reqDateEntry = FindChildDateEntryByParentName(refreshed, "datNgayYeuCau");
            }
            if (dateEntry == null)
                return false;

            oldVal = (Win32Interop.GetWindowTextFast(dateEntry.Hwnd) ?? "").Trim();
            string execTxt = (execDateEntry != null && Win32Interop.IsWindow(execDateEntry.Hwnd)) ? (Win32Interop.GetWindowTextFast(execDateEntry.Hwnd) ?? "").Trim() : "";
            string reqTxt = (reqDateEntry != null && Win32Interop.IsWindow(reqDateEntry.Hwnd)) ? (Win32Interop.GetWindowTextFast(reqDateEntry.Hwnd) ?? "").Trim() : "";

            DateTime targetDt;
            bool hasSeconds;
            if (!ComputeOneShotApprovalTarget(oldVal, execTxt, reqTxt, forceIncrement, out targetDt, out hasSeconds))
                return false;

            return Win32Interop.TrySetApprovalDateTime(dateEntry.Hwnd, targetDt, hasSeconds, focusAfterHwnd, out oldVal, out newVal);
        }

        private static bool IsSingleClauseNormal(string clauseNorm)
        {
            if (string.IsNullOrEmpty(clauseNorm))
                return true;

            string[] adverseIndicators = new string[] {
                "nhung",
                "ngoai tru",
                "kem theo",
                "theo doi",
                "nghi ngo",
                "nghi ",
                "khong loai tru"
            };
            for (int i = 0; i < adverseIndicators.Length; i++)
            {
                if (clauseNorm.IndexOf(adverseIndicators[i], StringComparison.Ordinal) >= 0)
                    return false;
            }

            string[] normalPhrases = new string[] {
                "chua ghi nhan bat thuong",
                "chua phat hien bat thuong",
                "khong ghi nhan bat thuong",
                "khong phat hien bat thuong",
                "chua thay bat thuong",
                "khong thay bat thuong"
            };
            for (int i = 0; i < normalPhrases.Length; i++)
            {
                if (clauseNorm.IndexOf(normalPhrases[i], StringComparison.Ordinal) >= 0)
                    return true;
            }

            // Check "binh thuong" only when NOT negated by "khong " (e.g. "khong binh thuong")
            int idx = 0;
            while (idx <= clauseNorm.Length - "binh thuong".Length)
            {
                int found = clauseNorm.IndexOf("binh thuong", idx, StringComparison.Ordinal);
                if (found < 0) break;
                bool negated = (found >= 6 && clauseNorm.Substring(found - 6, 6) == "khong ");
                if (!negated)
                    return true;
                idx = found + 1;
            }
            return false;
        }

        private static string StripLeadingListPrefix(string rawClause)
        {
            if (string.IsNullOrEmpty(rawClause)) return "";
            string s = rawClause.Trim();
            while (s.Length > 0 && (s[0] == '-' || s[0] == '+' || s[0] == '*' || s[0] == '•'))
            {
                s = s.Substring(1).TrimStart();
            }
            // Strip leading numbered prefix such as "1." / "2)" / "10 -"
            int i = 0;
            while (i < s.Length && char.IsDigit(s[i])) i++;
            if (i > 0 && i < s.Length && (s[i] == '.' || s[i] == ')' || s[i] == ':'))
            {
                s = s.Substring(i + 1).TrimStart();
            }
            return s;
        }

        public static bool IsNormalConclusionText(string conclusionText)
        {
            if (string.IsNullOrEmpty(conclusionText))
                return true;

            string trimmed = conclusionText.Trim();
            if (trimmed.Length < 3)
                return true;

            // Split into clauses on CR, LF, ';', and '.' (preserving decimal dots like 1.5cm)
            List<string> rawClauses = new List<string>();
            int start = 0;
            for (int i = 0; i < trimmed.Length; i++)
            {
                char ch = trimmed[i];
                bool isSplit = (ch == '\r' || ch == '\n' || ch == ';');
                if (!isSplit && ch == '.')
                {
                    bool decimalDot = (i > 0 && i + 1 < trimmed.Length && char.IsDigit(trimmed[i - 1]) && char.IsDigit(trimmed[i + 1]));
                    if (!decimalDot)
                        isSplit = true;
                }
                if (isSplit)
                {
                    if (i > start)
                        rawClauses.Add(trimmed.Substring(start, i - start));
                    start = i + 1;
                }
            }
            if (start < trimmed.Length)
                rawClauses.Add(trimmed.Substring(start));

            int meaningfulCount = 0;
            for (int i = 0; i < rawClauses.Count; i++)
            {
                string stripped = StripLeadingListPrefix(rawClauses[i]);
                string clauseNorm = HisQuickHistory.ModalityClassifier.NormalizeText(stripped);
                if (clauseNorm.StartsWith("ket luan:", StringComparison.Ordinal))
                    clauseNorm = clauseNorm.Substring("ket luan:".Length).Trim();
                else if (clauseNorm.StartsWith("ket luan ", StringComparison.Ordinal))
                    clauseNorm = clauseNorm.Substring("ket luan ".Length).Trim();
                else if (clauseNorm.StartsWith("kl:", StringComparison.Ordinal))
                    clauseNorm = clauseNorm.Substring("kl:".Length).Trim();
                else if (clauseNorm.StartsWith("kl ", StringComparison.Ordinal))
                    clauseNorm = clauseNorm.Substring("kl ".Length).Trim();

                if (string.IsNullOrEmpty(clauseNorm) || clauseNorm.Length < 3 ||
                    clauseNorm == "ket luan" || clauseNorm == "kl")
                {
                    continue;
                }

                meaningfulCount++;
                if (!IsSingleClauseNormal(clauseNorm))
                    return false;
            }

            if (meaningfulCount == 0)
                return true;
            return true;
        }

        public static bool ShouldAutoMarkSuspected(string conclusionText, string currentRadioStatus)
        {
            string cur = HisQuickHistory.ModalityClassifier.NormalizeText(currentRadioStatus);
            if (!string.Equals(cur, "binh thuong", StringComparison.Ordinal) &&
                !string.Equals(cur, "chua chon", StringComparison.Ordinal))
                return false;
            return !IsNormalConclusionText(conclusionText);
        }

        private static bool IsDescendantOf(IntPtr childHwnd, IntPtr ancestorHwnd, Dictionary<IntPtr, IntPtr> parentMap, int maxDepth)
        {
            if (childHwnd == IntPtr.Zero || ancestorHwnd == IntPtr.Zero) return false;
            IntPtr cur = childHwnd;
            for (int depth = 0; depth < maxDepth; depth++)
            {
                IntPtr parent;
                if (!parentMap.TryGetValue(cur, out parent) || parent == IntPtr.Zero)
                    return false;
                if (parent == ancestorHwnd)
                    return true;
                cur = parent;
            }
            return false;
        }

        private static string CleanButtonCaption(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            return text.Replace("&", "").Trim();
        }

        private static void FindConclusionStatusControls(
            List<HisControlInfo> controls,
            out IntPtr ketLuanContainer,
            out IntPtr ketLuanRich,
            out IntPtr radioGroup,
            out IntPtr rbBinhThuong,
            out IntPtr rbNghiNgo,
            out IntPtr rbBenhLy)
        {
            ketLuanContainer = IntPtr.Zero;
            ketLuanRich = IntPtr.Zero;
            radioGroup = IntPtr.Zero;
            rbBinhThuong = IntPtr.Zero;
            rbNghiNgo = IntPtr.Zero;
            rbBenhLy = IntPtr.Zero;
            if (controls == null) return;

            Dictionary<IntPtr, IntPtr> parentMap = new Dictionary<IntPtr, IntPtr>(controls.Count);
            for (int i = 0; i < controls.Count; i++)
                parentMap[controls[i].Hwnd] = controls[i].ParentHwnd;

            HisControlInfo klCtrl = FindControlByName(controls, "txtKetLuan");
            if (klCtrl != null)
            {
                ketLuanContainer = klCtrl.Hwnd;
                IntPtr editFallback = IntPtr.Zero;
                for (int i = 0; i < controls.Count; i++)
                {
                    HisControlInfo c = controls[i];
                    if (!IsDescendantOf(c.Hwnd, ketLuanContainer, parentMap, 3))
                        continue;
                    if (c.ClassName.IndexOf("RICHEDIT", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        ketLuanRich = c.Hwnd;
                        break;
                    }
                    if (editFallback == IntPtr.Zero && c.ClassName.IndexOf("EDIT", StringComparison.OrdinalIgnoreCase) >= 0)
                        editFallback = c.Hwnd;
                }
                if (ketLuanRich == IntPtr.Zero)
                    ketLuanRich = editFallback;
            }

            HisControlInfo nnBtn = null;
            for (int i = 0; i < controls.Count; i++)
            {
                HisControlInfo c = controls[i];
                if (c.Visible &&
                    c.ClassName.IndexOf("BUTTON", StringComparison.OrdinalIgnoreCase) >= 0 &&
                    string.Equals(CleanButtonCaption(c.Text), "Nghi ngờ", StringComparison.OrdinalIgnoreCase))
                {
                    nnBtn = c;
                    break;
                }
            }
            if (nnBtn != null)
            {
                rbNghiNgo = nnBtn.Hwnd;
                radioGroup = nnBtn.ParentHwnd;
                for (int i = 0; i < controls.Count; i++)
                {
                    HisControlInfo c = controls[i];
                    if (c.ParentHwnd != radioGroup || !c.Visible || c.ClassName.IndexOf("BUTTON", StringComparison.OrdinalIgnoreCase) < 0)
                        continue;
                    string t = CleanButtonCaption(c.Text);
                    if (string.Equals(t, "Bình thường", StringComparison.OrdinalIgnoreCase))
                        rbBinhThuong = c.Hwnd;
                    else if (string.Equals(t, "Bệnh lý", StringComparison.OrdinalIgnoreCase))
                        rbBenhLy = c.Hwnd;
                }
            }
        }

        private static string ReadConclusionText(IntPtr ketLuanRich, IntPtr ketLuanContainer)
        {
            if (ketLuanRich != IntPtr.Zero && Win32Interop.IsWindow(ketLuanRich))
            {
                string t = (Win32Interop.GetWindowTextFast(ketLuanRich) ?? "").Trim();
                if (!string.IsNullOrEmpty(t)) return t;
            }
            if (ketLuanContainer != IntPtr.Zero && Win32Interop.IsWindow(ketLuanContainer))
                return (Win32Interop.GetWindowTextFast(ketLuanContainer) ?? "").Trim();
            return "";
        }

        public static string ReadConclusionRadioStatus(IntPtr radioGroup, IntPtr rbBinhThuong, IntPtr rbNghiNgo, IntPtr rbBenhLy)
        {
            // 1. Fast native Win32 BM_GETCHECK (works for FlatStyle=System / native radio buttons)
            if (rbBenhLy != IntPtr.Zero && Win32Interop.IsButtonChecked(rbBenhLy)) return "Bệnh lý";
            if (rbNghiNgo != IntPtr.Zero && Win32Interop.IsButtonChecked(rbNghiNgo)) return "Nghi ngờ";
            if (rbBinhThuong != IntPtr.Zero && Win32Interop.IsButtonChecked(rbBinhThuong)) return "Bình thường";

            // 2. True WinForms managed RadioButton.Checked state via MSAA STATE_SYSTEM_CHECKED
            // (WinformUI.RadioButton uses FlatStyle=Standard where BM_GETCHECK is always 0 and
            //  RadioList2.Text stays "Phân loại kết quả" after programmatic BindData!)
            bool chkBl;
            bool readBl = HisQuickHistory.Win32Helper.TryGetControlAccCheckedState(rbBenhLy, out chkBl);
            if (readBl && chkBl) return "Bệnh lý";

            bool chkNn;
            bool readNn = HisQuickHistory.Win32Helper.TryGetControlAccCheckedState(rbNghiNgo, out chkNn);
            if (readNn && chkNn) return "Nghi ngờ";

            bool chkBt;
            bool readBt = HisQuickHistory.Win32Helper.TryGetControlAccCheckedState(rbBinhThuong, out chkBt);
            if (readBt && chkBt) return "Bình thường";

            string gTxt = (radioGroup != IntPtr.Zero && Win32Interop.IsWindow(radioGroup))
                ? (Win32Interop.GetWindowTextFast(radioGroup) ?? "").Trim()
                : "";

            // If MSAA successfully read all present buttons and confirmed none is checked:
            if (readBt && readNn && (rbBenhLy == IntPtr.Zero || readBl))
            {
                if (string.Equals(gTxt, "Bệnh lý", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(gTxt, "Nghi ngờ", StringComparison.OrdinalIgnoreCase))
                {
                    return gTxt;
                }
                return "Chưa chọn";
            }

            // 3. Fallback to RadioList2 container text when MSAA could not read
            if (string.Equals(gTxt, "Bình thường", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(gTxt, "Nghi ngờ", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(gTxt, "Bệnh lý", StringComparison.OrdinalIgnoreCase))
            {
                return gTxt;
            }
            return "";
        }

        public static bool TrySelectSuspectedRadio(IntPtr radioGroup, IntPtr rbBinhThuong, IntPtr rbNghiNgo, IntPtr rbBenhLy)
        {
            return TrySelectSuspectedRadio(radioGroup, rbBinhThuong, rbNghiNgo, rbBenhLy, true);
        }

        public static bool TrySelectSuspectedRadio(IntPtr radioGroup, IntPtr rbBinhThuong, IntPtr rbNghiNgo, IntPtr rbBenhLy, bool allowMouseFallback)
        {
            if (rbNghiNgo == IntPtr.Zero || !Win32Interop.IsWindow(rbNghiNgo) || !Win32Interop.IsWindowVisible(rbNghiNgo) || !Win32Interop.IsWindowEnabled(rbNghiNgo))
                return false;

            // Attempt 1: BM_CLICK (preserves caret focus inside txtKetLuan on WinformUI.RadioButton)
            Win32Interop.ClickControlAsync(rbNghiNgo);
            Thread.Sleep(45);
            string after = ReadConclusionRadioStatus(radioGroup, rbBinhThuong, rbNghiNgo, rbBenhLy);
            if (string.Equals(after, "Nghi ngờ", StringComparison.OrdinalIgnoreCase))
                return true;

            // Attempt 2: MSAA accDoDefaultAction (also preserves caret focus)
            if (HisQuickHistory.Win32Helper.TryDoControlAccDefaultAction(rbNghiNgo))
            {
                Thread.Sleep(45);
                after = ReadConclusionRadioStatus(radioGroup, rbBinhThuong, rbNghiNgo, rbBenhLy);
                if (string.Equals(after, "Nghi ngờ", StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            if (!allowMouseFallback)
                return false;

            // Attempt 3: WM_LBUTTONDOWN/UP (may shift focus to radio button)
            Win32Interop.ClickControlMouseAsync(rbNghiNgo);
            Thread.Sleep(45);
            after = ReadConclusionRadioStatus(radioGroup, rbBinhThuong, rbNghiNgo, rbBenhLy);
            return string.Equals(after, "Nghi ngờ", StringComparison.OrdinalIgnoreCase);
        }

        private void ReturnToListTabWithoutClosingCase(IntPtr mainHwnd, int pid, List<HisControlInfo> existingControls)
        {
            if (!_config.AutoReturnToListEnabled || mainHwnd == IntPtr.Zero || !Win32Interop.IsWindow(mainHwnd))
                return;
            if (!Win32Interop.IsWindowResponsive(mainHwnd, 200) || HisQuickHistory.Win32Helper.IsUserInMenuMode(mainHwnd))
                return;
            try
            {
                List<HisControlInfo> cs = existingControls;
                if (cs == null || cs.Count == 0)
                    cs = Win32Interop.ScanWindowControls(mainHwnd, pid);

                HisControlInfo tabNav = FindControlByName(cs, "tabNav");
                if (tabNav != null && Win32Interop.IsWindow(tabNav.Hwnd))
                {
                    if (HisQuickHistory.Win32Helper.ActivateHisTabExact(tabNav.Hwnd, "DANH SÁCH", true, false))
                    {
                        Log("Đã tự quay về tab Danh sách (giữ nguyên ca vừa làm).");
                        return;
                    }
                }

                HisControlInfo btnDanhSach = FindControlByName(cs, "btnDanhSach");
                if (btnDanhSach != null && Win32Interop.IsWindow(btnDanhSach.Hwnd) && Win32Interop.IsWindowVisible(btnDanhSach.Hwnd) && Win32Interop.IsWindowEnabled(btnDanhSach.Hwnd))
                {
                    Win32Interop.ClickControlAsync(btnDanhSach.Hwnd);
                    Log("Đã bấm nút Danh sách (giữ nguyên ca vừa làm).");
                }
            }
            catch (Exception ex)
            {
                Log("Không quay về tab Danh sách được: " + ex.Message);
            }
        }

        public static bool IsStrictlyApprovedState(string approveBtnText, string approverLabelText)
        {
            string btn = (approveBtnText ?? "").Trim();
            return IsUnapproveText(btn);
        }

        public static bool FindMainHisApprovalHandles(int pid, IntPtr excludeHwnd, out IntPtr mainHwnd, out IntPtr btnKhoaHwnd, out IntPtr lblNguoiKhoaHwnd)
        {
            mainHwnd = IntPtr.Zero;
            btnKhoaHwnd = IntPtr.Zero;
            lblNguoiKhoaHwnd = IntPtr.Zero;

            // Lock strictly to GW_OWNER root window when available (prevents cross-window verification leaks in multi-window PIDs)
            IntPtr ownerRoot = Win32Interop.GetOwnerRootWindow(excludeHwnd);
            if (ownerRoot != IntPtr.Zero &&
                ownerRoot != excludeHwnd &&
                Win32Interop.IsWindow(ownerRoot) &&
                Win32Interop.GetWindowPid(ownerRoot) == pid)
            {
                for (int attempt = 0; attempt < 12; attempt++)
                {
                    if (attempt > 0) Thread.Sleep(attempt == 1 ? 60 : 150);
                    List<HisControlInfo> cs = Win32Interop.ScanWindowControls(ownerRoot, pid);
                    HisControlInfo bk = FindApproveButton(cs, true);
                    if (bk != null)
                    {
                        HisControlInfo lb = FindControlByName(cs, "lbTenNguoiKhoa", true);
                        mainHwnd = ownerRoot;
                        btnKhoaHwnd = bk.Hwnd;
                        lblNguoiKhoaHwnd = (lb != null) ? lb.Hwnd : IntPtr.Zero;
                        return true;
                    }
                    // Fail closed quickly if owner is clearly responsive, loaded, and truly lacks an approval button
                    if (attempt >= 1 && cs.Count > 0 && Win32Interop.IsWindowResponsive(ownerRoot, 120) && !HasActiveLoadingWindow(pid, ownerRoot))
                        return false;
                }
                // Owner exists but has no visible approval button -> fail closed!
                return false;
            }

            // No GW_OWNER: allow match ONLY when there is a single unambiguous visible main window in this PID
            for (int attempt = 0; attempt < 2; attempt++)
            {
                if (attempt > 0) Thread.Sleep(60);
                List<IntPtr> topWins = Win32Interop.GetTopLevelWindowsForPid(pid);
                int matchCount = 0;
                IntPtr matchedMain = IntPtr.Zero;
                IntPtr matchedBtn = IntPtr.Zero;
                IntPtr matchedLbl = IntPtr.Zero;
                for (int i = 0; i < topWins.Count; i++)
                {
                    IntPtr w = topWins[i];
                    if (w == excludeHwnd) continue;
                    List<HisControlInfo> cs = Win32Interop.ScanWindowControls(w, pid);
                    HisControlInfo bk = FindApproveButton(cs, true);
                    if (bk != null)
                    {
                        matchCount++;
                        if (matchCount > 1)
                            return false; // Ambiguous across multiple main windows -> fail closed!
                        HisControlInfo lb = FindControlByName(cs, "lbTenNguoiKhoa", true);
                        matchedMain = w;
                        matchedBtn = bk.Hwnd;
                        matchedLbl = (lb != null) ? lb.Hwnd : IntPtr.Zero;
                    }
                }
                if (matchCount == 1)
                {
                    mainHwnd = matchedMain;
                    btnKhoaHwnd = matchedBtn;
                    lblNguoiKhoaHwnd = matchedLbl;
                    return true;
                }
            }
            return false;
        }

        public static ApprovalVerificationStatus ClassifyApprovalRead(string btnText, bool timedOut, bool hasLoadingWindow)
        {
            if (!timedOut && IsUnapproveText(btnText))
                return ApprovalVerificationStatus.Approved;
            if (timedOut || string.IsNullOrWhiteSpace(btnText) || hasLoadingWindow)
                return ApprovalVerificationStatus.BusyOrTimeout;
            return ApprovalVerificationStatus.NotApproved;
        }

        public static ApprovalVerificationStatus CheckMainWindowApprovalWithLagTolerance(
            IntPtr mainHwnd,
            int pid,
            IntPtr btnKhoaHwnd,
            IntPtr lblNguoiKhoaHwnd,
            int maxWaitMs)
        {
            if (mainHwnd == IntPtr.Zero || !Win32Interop.IsWindow(mainHwnd))
                return ApprovalVerificationStatus.NotApproved;

            Stopwatch sw = Stopwatch.StartNew();
            while (true)
            {
                if (!Win32Interop.IsWindow(mainHwnd))
                    return ApprovalVerificationStatus.NotApproved;

                if (btnKhoaHwnd == IntPtr.Zero || !Win32Interop.IsWindow(btnKhoaHwnd) || !Win32Interop.IsWindowVisible(btnKhoaHwnd))
                {
                    List<HisControlInfo> cs = Win32Interop.ScanWindowControls(mainHwnd, pid);
                    HisControlInfo bk = FindApproveButton(cs, true);
                    HisControlInfo lb = FindControlByName(cs, "lbTenNguoiKhoa", true);
                    btnKhoaHwnd = (bk != null) ? bk.Hwnd : IntPtr.Zero;
                    lblNguoiKhoaHwnd = (lb != null) ? lb.Hwnd : IntPtr.Zero;
                }

                if (btnKhoaHwnd == IntPtr.Zero || !Win32Interop.IsWindow(btnKhoaHwnd) || !Win32Interop.IsWindowVisible(btnKhoaHwnd))
                {
                    if (maxWaitMs <= 0)
                        return ApprovalVerificationStatus.NotApproved;
                    bool loadingNow = HasActiveLoadingWindow(pid, mainHwnd);
                    bool responsiveNow = Win32Interop.IsWindowResponsive(mainHwnd, 150);
                    if (sw.ElapsedMilliseconds < maxWaitMs && (loadingNow || !responsiveNow || sw.ElapsedMilliseconds < 600))
                    {
                        Thread.Sleep(120);
                        continue;
                    }
                    if (!loadingNow && responsiveNow)
                        return ApprovalVerificationStatus.NotApproved;
                    return ApprovalVerificationStatus.BusyOrTimeout;
                }

                bool timedOut;
                string btnText = (Win32Interop.GetWindowTextWithTimeout(btnKhoaHwnd, 250, out timedOut) ?? "").Trim();
                bool loading = HasActiveLoadingWindow(pid, mainHwnd);
                ApprovalVerificationStatus st = ClassifyApprovalRead(btnText, timedOut, loading);

                if (st == ApprovalVerificationStatus.Approved)
                    return ApprovalVerificationStatus.Approved;

                if (st == ApprovalVerificationStatus.NotApproved)
                {
                    if (maxWaitMs <= 0)
                        return ApprovalVerificationStatus.NotApproved;

                    // Single brief confirm re-read in case HIS is mid-transition right after Approve
                    Thread.Sleep(150);
                    bool timedOut2;
                    string btnText2 = (Win32Interop.GetWindowTextWithTimeout(btnKhoaHwnd, 250, out timedOut2) ?? "").Trim();
                    bool loading2 = HasActiveLoadingWindow(pid, mainHwnd);
                    ApprovalVerificationStatus st2 = ClassifyApprovalRead(btnText2, timedOut2, loading2);
                    if (st2 == ApprovalVerificationStatus.Approved)
                        return ApprovalVerificationStatus.Approved;
                    if (st2 == ApprovalVerificationStatus.NotApproved)
                        return ApprovalVerificationStatus.NotApproved;
                }

                if (maxWaitMs <= 0 || sw.ElapsedMilliseconds >= maxWaitMs)
                    return ApprovalVerificationStatus.BusyOrTimeout;

                Thread.Sleep(120);
            }
        }

        public static bool VerifyMainWindowStrictlyApproved(IntPtr mainHwnd, int pid, IntPtr btnKhoaHwnd, IntPtr lblNguoiKhoaHwnd)
        {
            return CheckMainWindowApprovalWithLagTolerance(mainHwnd, pid, btnKhoaHwnd, lblNguoiKhoaHwnd, 0) == ApprovalVerificationStatus.Approved;
        }

        private static bool IsAlreadyApproved(HisControlInfo btnKhoa, HisControlInfo btnXem, HisControlInfo lblNguoiKhoa)
        {
            bool btTo, lbTo;
            string btnText = (btnKhoa != null && Win32Interop.IsWindow(btnKhoa.Hwnd)) ? (Win32Interop.GetWindowTextWithTimeout(btnKhoa.Hwnd, 150, out btTo) ?? "").Trim() : "";
            string approverText = (lblNguoiKhoa != null && Win32Interop.IsWindow(lblNguoiKhoa.Hwnd)) ? (Win32Interop.GetWindowTextWithTimeout(lblNguoiKhoa.Hwnd, 150, out lbTo) ?? "").Trim() : "";
            return IsStrictlyApprovedState(btnText, approverText);
        }

        public static bool IsApproveActionText(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            return string.Equals(text.Trim(), "Duyệt", StringComparison.OrdinalIgnoreCase);
        }

        public static bool ShouldBlockAutoConfirmDialog(string msgText)
        {
            if (string.IsNullOrWhiteSpace(msgText)) return false;
            string norm = HisQuickHistory.ModalityClassifier.NormalizeText(msgText);
            return norm.IndexOf("bo duyet", StringComparison.Ordinal) >= 0 ||
                   norm.IndexOf("huy duyet", StringComparison.Ordinal) >= 0 ||
                   norm.IndexOf("mo khoa", StringComparison.Ordinal) >= 0 ||
                   norm.IndexOf("xoa", StringComparison.Ordinal) >= 0;
        }

        private static bool IsUnapproveText(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            string t = text.Trim();
            return string.Equals(t, "Bỏ duyệt", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(t, "Hủy duyệt", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(t, "Huỷ duyệt", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsBubbleForm(List<HisControlInfo> controls)
        {
            bool hasLblMessage = false;
            bool hasBtnClose = false;
            for (int i = 0; i < controls.Count; i++)
            {
                string nm = controls[i].ControlName ?? "";
                if (string.Equals(nm, "lblMessage", StringComparison.OrdinalIgnoreCase))
                    hasLblMessage = true;
                else if (string.Equals(nm, "btnClose", StringComparison.OrdinalIgnoreCase))
                    hasBtnClose = true;
            }
            return hasLblMessage && (controls.Count <= 12 || hasBtnClose);
        }

        private static bool IsLoadingWindow(IntPtr hwnd, List<HisControlInfo> controls)
        {
            string title = (Win32Interop.GetWindowTextFast(hwnd) ?? "").Trim();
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

        private static bool HasActiveLoadingWindow(int pid)
        {
            return HasActiveLoadingWindow(pid, IntPtr.Zero);
        }

        private static bool HasActiveLoadingWindow(int pid, IntPtr excludeMainHwnd)
        {
            List<IntPtr> wins = Win32Interop.GetTopLevelWindowsForPid(pid);
            for (int i = 0; i < wins.Count; i++)
            {
                IntPtr w = wins[i];
                if (w == excludeMainHwnd) continue;

                string title = (Win32Interop.GetWindowTextFast(w) ?? "").Trim();
                if (title.IndexOf("Please Wait", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    title.IndexOf("Loading", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    title.IndexOf("Vui lòng đợi", StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;

                float sScale = HisQuickHistory.Win32Helper.GetDpiScaleForWindow(w);
                Win32Interop.RECT rc;
                if (Win32Interop.GetWindowRect(w, out rc) && rc.Width > (int)(700 * sScale) && rc.Height > (int)(500 * sScale))
                    continue;

                List<HisControlInfo> cs = Win32Interop.ScanWindowControls(w, pid, 16);
                if (IsLoadingWindow(w, cs))
                    return true;
            }
            return false;
        }

        private static void CloseAllBubbleForms(int pid)
        {
            CloseAllBubbleForms(pid, IntPtr.Zero);
        }

        private static void CloseAllBubbleForms(int pid, IntPtr excludeMainHwnd)
        {
            List<IntPtr> wins = Win32Interop.GetTopLevelWindowsForPid(pid);
            for (int i = 0; i < wins.Count; i++)
            {
                IntPtr w = wins[i];
                if (w == excludeMainHwnd) continue;

                float sScale = HisQuickHistory.Win32Helper.GetDpiScaleForWindow(w);
                Win32Interop.RECT rc;
                if (Win32Interop.GetWindowRect(w, out rc) && (rc.Width > (int)(750 * sScale) || rc.Height > (int)(400 * sScale)))
                    continue;

                List<HisControlInfo> cs = Win32Interop.ScanWindowControls(w, pid, 16);
                if (IsBubbleForm(cs))
                {
                    CloseToastOrDialog(w, cs);
                }
            }
        }

        private static void CloseToastOrDialog(IntPtr hwnd, List<HisControlInfo> controls)
        {
            HisControlInfo btnClose = FindControlByName(controls, "btnClose");
            if (btnClose != null)
            {
                Win32Interop.ClickControlAsync(btnClose.Hwnd);
                Thread.Sleep(50);
            }
            if (Win32Interop.IsWindow(hwnd))
            {
                Win32Interop.PostMessage(hwnd, Win32Interop.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
            }
        }

        private static string ExtractMessageText(IntPtr hwnd, List<HisControlInfo> controls)
        {
            HisControlInfo lblMsg = FindControlByName(controls, "lblMessage");
            if (lblMsg != null && !string.IsNullOrEmpty(lblMsg.Text))
                return lblMsg.Text.Trim();

            List<string> parts = new List<string>();
            for (int i = 0; i < controls.Count; i++)
            {
                HisControlInfo c = controls[i];
                if (c.ClassName.IndexOf("STATIC", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    string t = (c.Text ?? "").Trim();
                    if (t.Length > 2)
                        parts.Add(t);
                }
            }
            if (parts.Count > 0)
                return string.Join(" ", parts.ToArray());

            return "";
        }

        private static bool IsYesNoConfirmDialog(IntPtr hwnd, List<HisControlInfo> controls, string msgText)
        {
            string title = (Win32Interop.GetWindowTextFast(hwnd) ?? "").Trim();
            bool hasYes = FindYesButton(controls) != null;
            if (!hasYes) return false;
            if (LooksLikeErrorMessage(msgText) || ShouldBlockAutoConfirmDialog(msgText)) return false;
            return title.IndexOf("XÁC NHẬN", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   title.IndexOf("CONFIRM", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool IsCase1ApprovalTimeError(string msg)
        {
            if (string.IsNullOrEmpty(msg)) return false;
            return msg.IndexOf("Thời gian duyệt phải lớn hơn", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool IsSuccessSaveMessage(string msg)
        {
            if (string.IsNullOrEmpty(msg)) return false;
            if (msg.IndexOf("không thành công", StringComparison.OrdinalIgnoreCase) >= 0 ||
                msg.IndexOf("lỗi", StringComparison.OrdinalIgnoreCase) >= 0 ||
                msg.IndexOf("thất bại", StringComparison.OrdinalIgnoreCase) >= 0)
                return false;
            return msg.IndexOf("thành công", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   msg.IndexOf("successfully", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public static bool IsSuccessApprovalMessage(string msg)
        {
            if (string.IsNullOrEmpty(msg)) return false;
            if (msg.IndexOf("không thành công", StringComparison.OrdinalIgnoreCase) >= 0 ||
                msg.IndexOf("lỗi", StringComparison.OrdinalIgnoreCase) >= 0 ||
                msg.IndexOf("thất bại", StringComparison.OrdinalIgnoreCase) >= 0 ||
                msg.IndexOf("không thể", StringComparison.OrdinalIgnoreCase) >= 0 ||
                msg.IndexOf("không được", StringComparison.OrdinalIgnoreCase) >= 0)
                return false;
            return msg.IndexOf("Duyệt thành công", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   msg.IndexOf("thành công", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool IsSuccessSignMessage(string msg)
        {
            if (string.IsNullOrEmpty(msg)) return false;
            return msg.IndexOf("Ký tài liệu thành công", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   msg.IndexOf("Ký thành công", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool LooksLikeErrorMessage(string msg)
        {
            if (string.IsNullOrEmpty(msg)) return false;
            string[] keywords = new string[] {
                "lỗi", "không thể", "không được", "chưa ", "vượt ", "thất bại", "phải lớn hơn", "bắt buộc", "khóa"
            };
            for (int i = 0; i < keywords.Length; i++)
            {
                if (msg.IndexOf(keywords[i], StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }
            return false;
        }

        private static bool LooksLikeSigningError(string msg)
        {
            if (string.IsNullOrEmpty(msg)) return false;
            string[] keywords = new string[] {
                "thất bại", "có lỗi", "lỗi", "không thể", "không được phân quyền", "không được phép",
                "chưa đăng ký", "không tìm thấy", "bản nháp", "chưa cấu hình", "không để trống",
                "in không thành công"
            };
            for (int i = 0; i < keywords.Length; i++)
            {
                if (msg.IndexOf(keywords[i], StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }
            return false;
        }

        private static string GetControlText(List<HisControlInfo> controls, string name)
        {
            HisControlInfo c = FindControlByName(controls, name);
            return c != null ? (c.Text ?? "").Trim() : "";
        }

        private static int FindDeviceIndex(List<string> items, string target)
        {
            for (int i = 0; i < items.Count; i++)
            {
                if (string.Equals(items[i], target, StringComparison.Ordinal))
                    return i;
            }
            string trimmed = target.Trim();
            for (int i = 0; i < items.Count; i++)
            {
                if (string.Equals((items[i] ?? "").Trim(), trimmed, StringComparison.OrdinalIgnoreCase))
                    return i;
            }
            return -1;
        }

        private static bool ListsEqual(List<string> a, List<string> b)
        {
            if (a == null && b == null) return true;
            if (a == null || b == null || a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++)
            {
                if (!string.Equals(a[i], b[i], StringComparison.Ordinal))
                    return false;
            }
            return true;
        }

        private static string Shorten(string s, int maxLen)
        {
            if (string.IsNullOrEmpty(s)) return "";
            s = s.Replace("\r", " ").Replace("\n", " ").Trim();
            if (s.Length <= maxLen) return s;
            return s.Substring(0, maxLen) + "...";
        }
    }
}
