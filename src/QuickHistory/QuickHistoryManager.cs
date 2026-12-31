using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace HisQuickHistory
{
    public class QuickHistoryManager : IDisposable
    {
        private readonly Control _uiInvoker;
        private readonly Func<bool> _isMasterEnabled;
        private readonly Func<int, bool> _isHotkeyBusyForPid;
        private readonly Func<IntPtr, Rectangle, bool> _isHostOccludingRect;
        private readonly Action _openHistorySettingsTab;
        private readonly Action<HistoryDisplayMode> _onDisplayModeChanged;

        private readonly HistoryConfig _config;
        private readonly CdhaHistoryService _service;
        private readonly FloatingHistoryBar _bar;
        private readonly TransparentConclusionOverlay _overlay;
        private readonly HistoryDropdownPopup _dropdown;
        private readonly System.Windows.Forms.Timer _debounceTimer;
        private readonly System.Windows.Forms.Timer _popupWatchTimer;
        private readonly System.Windows.Forms.Timer _saveFeedbackTimer;

        private class TrackerSnapshot
        {
            public bool HideAll;
            public bool TransientBusy;
            public string StatusText;
            public ActiveCaseContext Context;
        }

        private readonly ManualResetEventSlim _trackerStopEvent = new ManualResetEventSlim(false);
        private readonly CancellationTokenSource _lifetimeCts = new CancellationTokenSource();
        private readonly int _selfPid = System.Diagnostics.Process.GetCurrentProcess().Id;
        private Thread _trackerThread;
        private volatile bool _trackerRunning = false;
        private IntPtr _barHwnd = IntPtr.Zero;
        private IntPtr _overlayHwnd = IntPtr.Zero;
        private IntPtr _dropdownHwnd = IntPtr.Zero;
        private IntPtr _menuHwnd = IntPtr.Zero;
        private IntPtr _overlayMenuHwnd = IntPtr.Zero;
        private volatile bool _barMenuOpen = false;
        private volatile bool _uiInteracting = false;
        private IntPtr _bgLastHisHwnd = IntPtr.Zero;
        private int _bgLastHisPid = 0;
        private TrackerSnapshot _latestSnapshot;
        private int _uiApplyQueued = 0;
        private bool _lastPublishedHidden = true;
        private string _lastPublishedStatus = "";

        private float _dpiScale = 1f;
        private bool _updatingUi = false;
        private bool _disposed = false;
        private DateTime _dropdownOpenedUtc = DateTime.MinValue;

        // Live tracking state
        private ActiveCaseContext _activeCtx;
        private string _lastCaseKey = "";
        private bool _lastCaseWasApproved = false;
        private string _loadedCaseKey = "";
        private HistoryBuckets _currentBuckets = new HistoryBuckets();
        private bool _showAllInOverlay = false;
        private int _selectedIndex = 0;
        private bool _userExpandedInCollapsedMode = false;
        private bool _userCollapsedCurrentCase = false;
        private bool _overlayOpenedOnlyForResize = false;
        private bool _isLoading = false;
        private string _lastStatusMsg = "";
        private CancellationTokenSource _fetchCts;
        private string _pendingFetchCaseKey = "";
        private int _pendingFetchGeneration = 0;

        // Tab 2 UI controls
        private Panel _pnlTabRoot;
        private Panel _pnlScroll;
        private Panel _pnlFooter;
        private Panel _cardMode;
        private Panel _cardBackdrop;
        private Panel _cardModalities;
        private Panel _cardLog;
        private Label _lblClsStatus;
        private Button _btnModeAlwaysOpen;
        private Button _btnModeCollapsed;
        private Button _btnModeOff;
        private Button _btnBgTransparent;
        private Button _btnBgFrosted;
        private Button _btnBgSolid;
        private TrackBar _trkOpacity;
        private Label _lblOpacityValue;
        private CheckBox _chkSieuAm;
        private CheckBox _chkXQuang;
        private CheckBox _chkCT;
        private CheckBox _chkMRI;
        private CheckBox _chkAutoBootstrap;
        private CheckBox _chkExcludeCurrent;
        private ListBox _lstLog;
        private Label _lblSaveStatus;
        private Button _btnSave;

        public HistoryConfig Config { get { return _config; } }
        public HistoryDisplayMode DisplayMode { get { return _config.DisplayMode; } }

        private int S(int px)
        {
            return (int)Math.Round(px * _dpiScale);
        }

        public QuickHistoryManager(
            Control uiInvoker,
            Func<bool> isMasterEnabled,
            Func<int, bool> isHotkeyBusyForPid,
            Func<IntPtr, Rectangle, bool> isHostOccludingRect,
            Action openHistorySettingsTab,
            Action<HistoryDisplayMode> onDisplayModeChanged)
        {
            _uiInvoker = uiInvoker;
            _isMasterEnabled = isMasterEnabled;
            _isHotkeyBusyForPid = isHotkeyBusyForPid;
            _isHostOccludingRect = isHostOccludingRect;
            _openHistorySettingsTab = openHistorySettingsTab;
            _onDisplayModeChanged = onDisplayModeChanged;

            _config = HistoryConfig.Load();
            _service = new CdhaHistoryService(_config);
            _service.LogMessage += AppendLog;

            _bar = new FloatingHistoryBar(_config);
            _overlay = new TransparentConclusionOverlay(_config);
            _dropdown = new HistoryDropdownPopup();

            _debounceTimer = new System.Windows.Forms.Timer();
            _debounceTimer.Interval = _config.DebounceMs;
            _debounceTimer.Tick += OnDebounceTick;

            _popupWatchTimer = new System.Windows.Forms.Timer();
            _popupWatchTimer.Interval = 40;
            _popupWatchTimer.Tick += OnPopupWatchTick;

            _saveFeedbackTimer = new System.Windows.Forms.Timer();
            _saveFeedbackTimer.Interval = 2000;
            _saveFeedbackTimer.Tick += delegate
            {
                _saveFeedbackTimer.Stop();
                if (_btnSave != null && !_btnSave.IsDisposed)
                    _btnSave.Text = "Lưu cài đặt";
            };

            WireOverlayEvents();
        }

        public void Start()
        {
            if (_disposed || _trackerRunning) return;
            _trackerStopEvent.Reset();
            _trackerRunning = true;
            _trackerThread = new Thread(TrackerLoop);
            _trackerThread.SetApartmentState(ApartmentState.STA);
            _trackerThread.IsBackground = true;
            _trackerThread.Priority = ThreadPriority.BelowNormal;
            _trackerThread.Name = "QuickHistoryTrackerThread";
            _trackerThread.Start();
            AppendLog("Sẵn sàng theo dõi bệnh sử nhanh (Siêu âm / X-quang / CT / MRI).");
        }

        public void Stop()
        {
            _trackerRunning = false;
            try { _trackerStopEvent.Set(); } catch { }
            _debounceTimer.Stop();
            _popupWatchTimer.Stop();
            if (_trackerThread != null && _trackerThread != Thread.CurrentThread)
            {
                try { _trackerThread.Join(500); } catch { }
            }
            HideAllFloating();
        }

        private void SyncSelfFloatingHandlesOnUi()
        {
            _barHwnd = _bar.IsHandleCreated ? _bar.Handle : IntPtr.Zero;
            _overlayHwnd = _overlay.IsHandleCreated ? _overlay.Handle : IntPtr.Zero;
            _dropdownHwnd = _dropdown.IsHandleCreated ? _dropdown.Handle : IntPtr.Zero;
            _menuHwnd = _bar.MenuHandle;
            _overlayMenuHwnd = _overlay.MenuHandle;
            _barMenuOpen = _bar.IsMenuVisible || _overlay.IsMenuVisible;
            _uiInteracting = _bar.IsInteracting || _overlay.IsInteracting || _barMenuOpen;
        }

        public void OnMasterEnabledChanged(bool enabled)
        {
            if (!enabled)
            {
                CancelPendingFetch();
                HideAllFloating();
                UpdateStatusLabel("Phần mềm chính đang TẮT tạm.");
            }
        }

        public void SetDisplayMode(HistoryDisplayMode mode)
        {
            _config.DisplayMode = mode;
            _config.Save();
            _userCollapsedCurrentCase = false;
            _userExpandedInCollapsedMode = false;
            SyncUiFromConfig();

            if (mode == HistoryDisplayMode.Off)
            {
                CancelPendingFetch();
                HideAllFloating();
                AppendLog("Đã TẮT tính năng hiển thị bệnh sử nhanh.");
            }
            else if (mode == HistoryDisplayMode.Collapsed)
            {
                _overlay.HideOverlay();
                AppendLog("Chế độ ĐÓNG: chỉ hiện nút nhỏ, bấm vào mới tải/hiện lịch sử.");
            }
            else
            {
                AppendLog("Chế độ LUÔN MỞ: tự hiện kết luận gần nhất khi mở ca có lịch sử.");
                if (_activeCtx != null && _loadedCaseKey != _activeCtx.CaseKey)
                    StartFetchForActiveCase(false);
            }

            UpdateBarUi();
            Action<HistoryDisplayMode> cb = _onDisplayModeChanged;
            if (cb != null) cb(mode);
        }

        private void SetBackdropStyle(OverlayBackdropStyle style)
        {
            _config.BackdropStyle = style;
            _config.Save();
            SyncUiFromConfig();
            _overlay.RefreshAppearance();
        }

        public Panel BuildTabPanel(float dpiScale)
        {
            _dpiScale = (dpiScale >= 0.9f && dpiScale <= 4.0f) ? dpiScale : 1f;

            _pnlTabRoot = new Panel();
            _pnlTabRoot.Dock = DockStyle.Fill;
            _pnlTabRoot.BackColor = Color.FromArgb(241, 245, 249);

            // Docked bottom footer — independent Save button for Quick History
            _pnlFooter = new Panel();
            _pnlFooter.Dock = DockStyle.Bottom;
            _pnlFooter.Height = S(56);
            _pnlFooter.BackColor = Color.FromArgb(241, 245, 249);
            _pnlFooter.Paint += delegate(object s, PaintEventArgs e)
            {
                using (Pen pen = new Pen(Color.FromArgb(226, 232, 240)))
                    e.Graphics.DrawLine(pen, 0, 0, _pnlFooter.Width, 0);
            };
            _pnlFooter.Resize += delegate { _pnlFooter.Invalidate(); };
            _pnlTabRoot.Controls.Add(_pnlFooter);

            _lblSaveStatus = new Label();
            _lblSaveStatus.Text = "Cài đặt bệnh sử lưu vào hisquickhistory_config.json";
            _lblSaveStatus.Font = new Font("Segoe UI", 8.5F, FontStyle.Regular);
            _lblSaveStatus.ForeColor = Color.FromArgb(100, 116, 139);
            _lblSaveStatus.AutoSize = true;
            _lblSaveStatus.Location = new Point(S(18), S(19));
            _lblSaveStatus.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            _pnlFooter.Controls.Add(_lblSaveStatus);

            _btnSave = new Button();
            _btnSave.Text = "Lưu cài đặt";
            _btnSave.Size = new Size(S(150), S(36));
            _btnSave.Location = new Point(_pnlFooter.Width - S(166), S(10));
            _btnSave.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _btnSave.FlatStyle = FlatStyle.Flat;
            _btnSave.FlatAppearance.BorderSize = 0;
            _btnSave.BackColor = Color.FromArgb(16, 185, 129);
            _btnSave.ForeColor = Color.White;
            _btnSave.Font = new Font("Segoe UI", 9.5F, FontStyle.Bold);
            _btnSave.Cursor = Cursors.Hand;
            _btnSave.Click += delegate { SaveHistorySettingsFromUi(); };
            _pnlFooter.Controls.Add(_btnSave);

            // Scrollable cards area
            _pnlScroll = new Panel();
            _pnlScroll.Dock = DockStyle.Fill;
            _pnlScroll.AutoScroll = true;
            _pnlScroll.BackColor = Color.FromArgb(241, 245, 249);
            _pnlTabRoot.Controls.Add(_pnlScroll);
            _pnlScroll.BringToFront();

            _lblClsStatus = new Label();
            _lblClsStatus.Text = "○ Đang chờ mở màn hình kết quả CLS (Siêu âm / X-quang / CT / MRI)...";
            _lblClsStatus.Font = new Font("Segoe UI", 8.5F, FontStyle.Bold);
            _lblClsStatus.ForeColor = Color.FromArgb(3, 105, 161);
            _lblClsStatus.AutoSize = true;
            _lblClsStatus.Location = new Point(S(18), S(12));
            _pnlScroll.Controls.Add(_lblClsStatus);

            // Card 1: Display Mode
            _cardMode = CreateCard(S(16), S(36), S(532), S(108));
            _pnlScroll.Controls.Add(_cardMode);

            _cardMode.Controls.Add(CreateCardTitle("1. Chế độ hiển thị bệnh sử nhanh", S(16), S(11)));

            _btnModeAlwaysOpen = CreateSegButton("● Luôn mở", S(16), S(40), S(156), S(34));
            _btnModeAlwaysOpen.Click += delegate { SetDisplayMode(HistoryDisplayMode.AlwaysOpen); };
            _cardMode.Controls.Add(_btnModeAlwaysOpen);

            _btnModeCollapsed = CreateSegButton("◐ Đóng (bấm mới hiện)", S(180), S(40), S(182), S(34));
            _btnModeCollapsed.Click += delegate { SetDisplayMode(HistoryDisplayMode.Collapsed); };
            _cardMode.Controls.Add(_btnModeCollapsed);

            _btnModeOff = CreateSegButton("✕ Tắt hoàn toàn", S(370), S(40), S(146), S(34));
            _btnModeOff.Click += delegate { SetDisplayMode(HistoryDisplayMode.Off); };
            _cardMode.Controls.Add(_btnModeOff);

            Label lc1Hint = new Label();
            lc1Hint.Text = "Mở/Đóng nhanh bằng nút trên thanh nổi. Tắt hẳn qua chuột phải hoặc icon Tray.";
            lc1Hint.ForeColor = Color.FromArgb(100, 116, 139);
            lc1Hint.Font = new Font("Segoe UI", 8.2F, FontStyle.Regular);
            lc1Hint.Location = new Point(S(16), S(82));
            lc1Hint.AutoSize = true;
            _cardMode.Controls.Add(lc1Hint);

            // Card 2: Transparent Backdrop
            _cardBackdrop = CreateCard(S(16), S(156), S(532), S(132));
            _pnlScroll.Controls.Add(_cardBackdrop);

            _cardBackdrop.Controls.Add(CreateCardTitle("2. Giao diện nền xem nhanh", S(16), S(11)));

            Button btnResetLayout = new Button();
            btnResetLayout.Text = "↺ Đặt lại vị trí && rộng";
            btnResetLayout.Size = new Size(S(142), S(24));
            btnResetLayout.Location = new Point(S(374), S(7));
            btnResetLayout.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            btnResetLayout.FlatStyle = FlatStyle.Flat;
            btnResetLayout.FlatAppearance.BorderColor = Color.FromArgb(203, 213, 225);
            btnResetLayout.BackColor = Color.FromArgb(248, 250, 252);
            btnResetLayout.ForeColor = Color.FromArgb(51, 65, 85);
            btnResetLayout.Font = new Font("Segoe UI", 8.0F, FontStyle.Bold);
            btnResetLayout.Cursor = Cursors.Hand;
            btnResetLayout.Click += delegate { ResetAllCustomLayoutAndRefresh(); };
            _cardBackdrop.Controls.Add(btnResetLayout);

            _btnBgTransparent = CreateSegButton("Trong suốt", S(16), S(38), S(162), S(30));
            _btnBgTransparent.Click += delegate { SetBackdropStyle(OverlayBackdropStyle.Transparent); };
            _cardBackdrop.Controls.Add(_btnBgTransparent);

            _btnBgFrosted = CreateSegButton("Kính mờ", S(186), S(38), S(162), S(30));
            _btnBgFrosted.Click += delegate { SetBackdropStyle(OverlayBackdropStyle.FrostedGlass); };
            _cardBackdrop.Controls.Add(_btnBgFrosted);

            _btnBgSolid = CreateSegButton("Nền đặc", S(356), S(38), S(160), S(30));
            _btnBgSolid.Click += delegate { SetBackdropStyle(OverlayBackdropStyle.Solid); };
            _cardBackdrop.Controls.Add(_btnBgSolid);

            Label lblOp = new Label();
            lblOp.Text = "Độ mờ nền (khi chưa rê chuột):";
            lblOp.Location = new Point(S(16), S(81));
            lblOp.AutoSize = true;
            lblOp.ForeColor = Color.FromArgb(30, 41, 59);
            lblOp.Font = new Font("Segoe UI", 8.75F, FontStyle.Regular);
            _cardBackdrop.Controls.Add(lblOp);

            _lblOpacityValue = new Label();
            _lblOpacityValue.Text = _config.BackgroundOpacityPercent + "%";
            _lblOpacityValue.Font = new Font("Segoe UI", 9F, FontStyle.Bold);
            _lblOpacityValue.ForeColor = Color.FromArgb(3, 105, 161);
            _lblOpacityValue.Size = new Size(S(46), S(20));
            _lblOpacityValue.Location = new Point(S(470), S(80));
            _lblOpacityValue.TextAlign = ContentAlignment.MiddleRight;
            _lblOpacityValue.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _cardBackdrop.Controls.Add(_lblOpacityValue);

            _trkOpacity = new TrackBar();
            _trkOpacity.AutoSize = false;
            _trkOpacity.Minimum = 0;
            _trkOpacity.Maximum = 100;
            _trkOpacity.TickFrequency = 10;
            _trkOpacity.Location = new Point(S(204), S(75));
            _trkOpacity.Size = new Size(S(260), S(30));
            _trkOpacity.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            _trkOpacity.Value = _config.BackgroundOpacityPercent;
            _trkOpacity.Scroll += delegate
            {
                if (_updatingUi) return;
                _config.BackgroundOpacityPercent = _trkOpacity.Value;
                _lblOpacityValue.Text = _config.BackgroundOpacityPercent + "%";
                _config.Save();
                _overlay.RefreshAppearance();
            };
            _cardBackdrop.Controls.Add(_trkOpacity);

            Label lc2Hint = new Label();
            lc2Hint.Text = "Rê chuột vào khung xem nhanh sẽ tự rõ lên (~90%) để dễ đọc & bấm Xem / Copy.";
            lc2Hint.UseMnemonic = false;
            lc2Hint.ForeColor = Color.FromArgb(100, 116, 139);
            lc2Hint.Font = new Font("Segoe UI", 8.2F, FontStyle.Regular);
            lc2Hint.Location = new Point(S(16), S(108));
            lc2Hint.AutoSize = true;
            _cardBackdrop.Controls.Add(lc2Hint);

            // Card 3: Modalities & Behavior
            _cardModalities = CreateCard(S(16), S(300), S(532), S(130));
            _pnlScroll.Controls.Add(_cardModalities);

            _cardModalities.Controls.Add(CreateCardTitle("3. Phân hệ áp dụng & Tùy chọn lọc", S(16), S(11)));

            _chkSieuAm = new CheckBox { Text = "Siêu âm (& SA tim)", UseMnemonic = false, Location = new Point(S(18), S(38)), AutoSize = true, Font = new Font("Segoe UI", 8.75F) };
            _chkSieuAm.CheckedChanged += delegate { if (!_updatingUi) { _config.EnableSieuAm = _chkSieuAm.Checked; _config.Save(); } };
            _cardModalities.Controls.Add(_chkSieuAm);

            _chkXQuang = new CheckBox { Text = "X-quang", Location = new Point(S(172), S(38)), AutoSize = true, Font = new Font("Segoe UI", 8.75F) };
            _chkXQuang.CheckedChanged += delegate { if (!_updatingUi) { _config.EnableXQuang = _chkXQuang.Checked; _config.Save(); } };
            _cardModalities.Controls.Add(_chkXQuang);

            _chkCT = new CheckBox { Text = "CT Scanner", Location = new Point(S(282), S(38)), AutoSize = true, Font = new Font("Segoe UI", 8.75F) };
            _chkCT.CheckedChanged += delegate { if (!_updatingUi) { _config.EnableCT = _chkCT.Checked; _config.Save(); } };
            _cardModalities.Controls.Add(_chkCT);

            _chkMRI = new CheckBox { Text = "MRI (Cộng hưởng từ)", Location = new Point(S(382), S(38)), AutoSize = true, Font = new Font("Segoe UI", 8.75F) };
            _chkMRI.CheckedChanged += delegate { if (!_updatingUi) { _config.EnableMRI = _chkMRI.Checked; _config.Save(); } };
            _cardModalities.Controls.Add(_chkMRI);

            _chkAutoBootstrap = new CheckBox { Text = "Tự mở tab 'Bệnh sử' 1 lần nếu chưa mở (lần đầu phiên làm việc)", Location = new Point(S(18), S(68)), AutoSize = true, Font = new Font("Segoe UI", 8.75F) };
            _chkAutoBootstrap.CheckedChanged += delegate { if (!_updatingUi) { _config.AutoBootstrapBenhSuTab = _chkAutoBootstrap.Checked; _config.Save(); } };
            _cardModalities.Controls.Add(_chkAutoBootstrap);

            _chkExcludeCurrent = new CheckBox { Text = "Ẩn chính ca đang mở & chỉ định chưa làm (mục All bỏ Điện tim)", UseMnemonic = false, Location = new Point(S(18), S(95)), AutoSize = true, Font = new Font("Segoe UI", 8.75F) };
            _chkExcludeCurrent.CheckedChanged += delegate
            {
                if (_updatingUi) return;
                _config.ExcludeCurrentExam = _chkExcludeCurrent.Checked;
                _config.Save();
                RebucketAndRefresh();
            };
            _cardModalities.Controls.Add(_chkExcludeCurrent);

            // Card 4: Log
            _cardLog = CreateCard(S(16), S(442), S(532), S(190));
            _pnlScroll.Controls.Add(_cardLog);

            _cardLog.Controls.Add(CreateCardTitle("4. Nhật ký bệnh sử nhanh", S(16), S(11)));

            Button btnReloadNow = new Button();
            btnReloadNow.Text = "↻ Tải lại ngay";
            btnReloadNow.Size = new Size(S(108), S(26));
            btnReloadNow.Location = new Point(S(408), S(7));
            btnReloadNow.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            btnReloadNow.FlatStyle = FlatStyle.Flat;
            btnReloadNow.FlatAppearance.BorderColor = Color.FromArgb(147, 197, 253);
            btnReloadNow.BackColor = Color.FromArgb(239, 246, 255);
            btnReloadNow.ForeColor = Color.FromArgb(3, 105, 161);
            btnReloadNow.Font = new Font("Segoe UI", 8.25F, FontStyle.Bold);
            btnReloadNow.Cursor = Cursors.Hand;
            btnReloadNow.Click += delegate
            {
                if (_activeCtx != null)
                    StartFetchForActiveCase(true);
                else
                    AppendLog("Chưa phát hiện màn hình CLS đang mở trên eHospital.");
            };
            _cardLog.Controls.Add(btnReloadNow);

            _lstLog = new ListBox();
            _lstLog.Location = new Point(S(14), S(39));
            _lstLog.Size = new Size(S(504), S(138));
            _lstLog.IntegralHeight = false;
            _lstLog.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            _lstLog.BorderStyle = BorderStyle.FixedSingle;
            _lstLog.BackColor = Color.FromArgb(248, 250, 252);
            _lstLog.ForeColor = Color.FromArgb(51, 65, 85);
            _lstLog.Font = new Font("Consolas", 8.1F, FontStyle.Regular);
            _lstLog.HorizontalScrollbar = true;
            _cardLog.Controls.Add(_lstLog);

            _pnlScroll.SizeChanged += delegate { LayoutHistoryCards(); };
            _pnlScroll.AutoScrollMinSize = new Size(0, S(646));
            SyncUiFromConfig();
            LayoutHistoryCards();

            return _pnlTabRoot;
        }

        private void LayoutHistoryCards()
        {
            if (_pnlScroll == null || _pnlScroll.IsDisposed ||
                _cardMode == null || _cardBackdrop == null ||
                _cardModalities == null || _cardLog == null)
            {
                return;
            }

            int margin = S(16);
            int availW = _pnlScroll.ClientSize.Width;
            int cardW = Math.Max(S(488), availW - margin * 2);
            int sx = _pnlScroll.AutoScrollPosition.X;
            int sy = _pnlScroll.AutoScrollPosition.Y;
            int logH = Math.Max(S(160), _pnlScroll.ClientSize.Height - S(442) - S(14));

            _pnlScroll.SuspendLayout();
            try
            {
                _lblClsStatus.Location = new Point(margin + sx + S(2), S(12) + sy);
                _cardMode.SetBounds(margin + sx, S(36) + sy, cardW, S(108));
                _cardBackdrop.SetBounds(margin + sx, S(156) + sy, cardW, S(132));
                _cardModalities.SetBounds(margin + sx, S(300) + sy, cardW, S(130));
                _cardLog.SetBounds(margin + sx, S(442) + sy, cardW, logH);

                // Distribute Mode buttons evenly
                int gap = S(8);
                int segAvail = cardW - S(32) - gap * 2;
                if (segAvail > S(240))
                {
                    int w1 = (int)(segAvail * 0.31);
                    int w2 = (int)(segAvail * 0.38);
                    int w3 = segAvail - w1 - w2;
                    _btnModeAlwaysOpen.SetBounds(S(16), S(40), w1, S(34));
                    _btnModeCollapsed.SetBounds(S(16) + w1 + gap, S(40), w2, S(34));
                    _btnModeOff.SetBounds(S(16) + w1 + gap + w2 + gap, S(40), w3, S(34));

                    int bw = segAvail / 3;
                    int bwLast = segAvail - bw * 2;
                    _btnBgTransparent.SetBounds(S(16), S(38), bw, S(30));
                    _btnBgFrosted.SetBounds(S(16) + bw + gap, S(38), bw, S(30));
                    _btnBgSolid.SetBounds(S(16) + (bw + gap) * 2, S(38), bwLast, S(30));
                }
            }
            finally
            {
                _pnlScroll.ResumeLayout(true);
            }
        }

        private void SaveHistorySettingsFromUi()
        {
            if (_trkOpacity != null) _config.BackgroundOpacityPercent = _trkOpacity.Value;
            if (_chkSieuAm != null) _config.EnableSieuAm = _chkSieuAm.Checked;
            if (_chkXQuang != null) _config.EnableXQuang = _chkXQuang.Checked;
            if (_chkCT != null) _config.EnableCT = _chkCT.Checked;
            if (_chkMRI != null) _config.EnableMRI = _chkMRI.Checked;
            if (_chkAutoBootstrap != null) _config.AutoBootstrapBenhSuTab = _chkAutoBootstrap.Checked;
            if (_chkExcludeCurrent != null) _config.ExcludeCurrentExam = _chkExcludeCurrent.Checked;

            _config.ClampValues();
            _config.Save();

            RebucketAndRefresh();
            _overlay.RefreshAppearance();
            UpdateBarUi();

            Action<HistoryDisplayMode> cb = _onDisplayModeChanged;
            if (cb != null) cb(_config.DisplayMode);

            AppendLog("Đã lưu cài đặt bệnh sử nhanh vào hisquickhistory_config.json.");
            if (_lblSaveStatus != null)
            {
                _lblSaveStatus.Text = "✔ Đã lưu cài đặt lúc " + DateTime.Now.ToString("HH:mm:ss");
                _lblSaveStatus.ForeColor = Color.FromArgb(16, 185, 129);
            }
            if (_btnSave != null)
            {
                _btnSave.Text = "✔ Đã lưu!";
                _saveFeedbackTimer.Stop();
                _saveFeedbackTimer.Start();
            }
        }

        private void SyncUiFromConfig()
        {
            if (_btnModeAlwaysOpen == null) return;
            _updatingUi = true;
            try
            {
                StyleSegButton(_btnModeAlwaysOpen, _config.DisplayMode == HistoryDisplayMode.AlwaysOpen, Color.FromArgb(16, 185, 129));
                StyleSegButton(_btnModeCollapsed, _config.DisplayMode == HistoryDisplayMode.Collapsed, Color.FromArgb(3, 105, 161));
                StyleSegButton(_btnModeOff, _config.DisplayMode == HistoryDisplayMode.Off, Color.FromArgb(100, 116, 139));

                StyleSegButton(_btnBgTransparent, _config.BackdropStyle == OverlayBackdropStyle.Transparent, Color.FromArgb(3, 105, 161));
                StyleSegButton(_btnBgFrosted, _config.BackdropStyle == OverlayBackdropStyle.FrostedGlass, Color.FromArgb(3, 105, 161));
                StyleSegButton(_btnBgSolid, _config.BackdropStyle == OverlayBackdropStyle.Solid, Color.FromArgb(3, 105, 161));

                _trkOpacity.Value = Math.Max(0, Math.Min(100, _config.BackgroundOpacityPercent));
                _lblOpacityValue.Text = _config.BackgroundOpacityPercent + "%";
                _chkSieuAm.Checked = _config.EnableSieuAm;
                _chkXQuang.Checked = _config.EnableXQuang;
                _chkCT.Checked = _config.EnableCT;
                _chkMRI.Checked = _config.EnableMRI;
                _chkAutoBootstrap.Checked = _config.AutoBootstrapBenhSuTab;
                _chkExcludeCurrent.Checked = _config.ExcludeCurrentExam;
            }
            finally
            {
                _updatingUi = false;
            }
        }

        private static void StyleSegButton(Button b, bool active, Color activeColor)
        {
            if (b == null) return;
            if (active)
            {
                b.BackColor = activeColor;
                b.ForeColor = Color.White;
                b.FlatAppearance.BorderColor = activeColor;
            }
            else
            {
                b.BackColor = Color.FromArgb(248, 250, 252);
                b.ForeColor = Color.FromArgb(51, 65, 85);
                b.FlatAppearance.BorderColor = Color.FromArgb(203, 213, 225);
            }
        }

        private void WireOverlayEvents()
        {
            _bar.ToggleOverlayClicked += delegate
            {
                if (_activeCtx == null) return;
                if (_dropdown.IsShowing)
                {
                    _dropdown.HidePopup();
                    _popupWatchTimer.Stop();
                }

                if (_overlay.IsShowing)
                {
                    _userCollapsedCurrentCase = true;
                    _userExpandedInCollapsedMode = false;
                    _overlay.HideOverlay();
                }
                else
                {
                    _userCollapsedCurrentCase = false;
                    _userExpandedInCollapsedMode = true;
                    if (_loadedCaseKey != _activeCtx.CaseKey && !_isLoading)
                        StartFetchForActiveCase(false);
                    PushOverlayData();
                    _overlay.ShowAt(_activeCtx.OverlayCardRect.ToRectangle(), _activeCtx.HisHwnd);
                    SyncSelfFloatingHandlesOnUi();
                }
                UpdateBarUi();
            };

            _bar.ToggleDropdownClicked += delegate
            {
                if (_activeCtx == null) return;
                _bar.CloseMenu();
                if (_dropdown.IsShowing)
                {
                    _dropdown.HidePopup();
                    _popupWatchTimer.Stop();
                }
                else
                {
                    // Close the quick conclusion overlay when opening dropdown so they never overlap
                    _userCollapsedCurrentCase = true;
                    _userExpandedInCollapsedMode = false;
                    _overlay.HideOverlay();

                    Win32Helper.GetAsyncKeyState(Win32Helper.VK_LBUTTON);
                    Win32Helper.GetAsyncKeyState(Win32Helper.VK_RBUTTON);
                    Win32Helper.GetAsyncKeyState(Win32Helper.VK_ESCAPE);
                    _dropdownOpenedUtc = DateTime.UtcNow;

                    CdhaRecord cur = GetSelectedRecord();
                    _dropdown.SetData(_currentBuckets, _activeCtx.Modality, ModalityClassifier.GetContextBadge(_activeCtx), _showAllInOverlay, cur);
                    _dropdown.ShowBelow(_activeCtx.AnchorBarRect.ToRectangle(), _activeCtx.HisHwnd);
                    _popupWatchTimer.Start();
                    SyncSelfFloatingHandlesOnUi();

                    if (_loadedCaseKey != _activeCtx.CaseKey && !_isLoading)
                        StartFetchForActiveCase(false);
                }
                UpdateBarUi();
            };

            _bar.RefreshRequested += delegate
            {
                if (_activeCtx != null)
                    StartFetchForActiveCase(true);
            };

            _bar.OpenSettingsRequested += delegate
            {
                Action h = _openHistorySettingsTab;
                if (h != null) h();
            };

            _bar.MenuVisibilityChanged += SyncSelfFloatingHandlesOnUi;
            _bar.EditStateChanged += delegate
            {
                if (_bar.IsInteracting)
                {
                    _dropdown.HidePopup();
                    _popupWatchTimer.Stop();
                }
                SyncSelfFloatingHandlesOnUi();
            };
            _bar.LayoutCommitted += delegate(Rectangle rc, bool moved, bool resizedWidth)
            {
                ActiveCaseContext ctx = _activeCtx;
                float scale = (ctx != null && ctx.HisHwnd != IntPtr.Zero)
                    ? Win32Helper.GetDpiScaleForWindow(ctx.HisHwnd)
                    : Win32Helper.GetSystemDpiScale();
                if (scale < 0.75f || scale > 4f) scale = 1f;

                if (ctx != null && moved)
                {
                    _config.HasCustomBarPosition = true;
                    _config.BarOffsetX = (int)Math.Round((rc.Left - ctx.PnlMoTaRect.Right) / scale);
                    _config.BarOffsetY = (int)Math.Round((rc.Top - ctx.PnlMoTaRect.Top) / scale);
                }
                if (resizedWidth)
                {
                    _config.BarCustomWidth = (int)Math.Round(rc.Width / scale);
                }
                _config.ClampValues();
                _config.Save();

                if (ctx != null)
                {
                    ctx.AnchorBarRect = new Win32Helper.RECT
                    {
                        Left = rc.Left,
                        Top = rc.Top,
                        Right = rc.Right,
                        Bottom = rc.Bottom
                    };
                    if (!_config.HasCustomOverlayPosition)
                    {
                        int cardW = ctx.OverlayCardRect.Width > 0 ? ctx.OverlayCardRect.Width : (int)Math.Round(340 * scale);
                        int cardH = ctx.OverlayCardRect.Height > 0 ? ctx.OverlayCardRect.Height : (int)Math.Round(126 * scale);
                        Rectangle wa = Screen.FromRectangle(rc).WorkingArea;
                        int cx = Math.Max(wa.Left + 4, Math.Min(wa.Right - cardW - 4, rc.Right - cardW));
                        int cy = rc.Bottom + (int)Math.Round(4 * scale);
                        if (cy + cardH > wa.Bottom - 4 && rc.Top - cardH - (int)Math.Round(4 * scale) >= wa.Top + 4)
                            cy = rc.Top - cardH - (int)Math.Round(4 * scale);
                        ctx.OverlayCardRect = new Win32Helper.RECT { Left = cx, Top = cy, Right = cx + cardW, Bottom = cy + cardH };
                        if (_overlay.IsShowing)
                            _overlay.ShowAt(ctx.OverlayCardRect.ToRectangle(), ctx.HisHwnd);
                    }
                }
                if (moved && resizedWidth)
                    AppendLog("Đã lưu vị trí & độ rộng mới (" + _config.BarCustomWidth + " px) cho thanh bệnh sử.");
                else if (moved)
                    AppendLog("Đã lưu vị trí mới cho thanh bệnh sử nhanh.");
                else if (resizedWidth)
                    AppendLog("Đã lưu độ rộng mới (" + _config.BarCustomWidth + " px) cho thanh bệnh sử nhanh.");
            };
            _bar.ResetLayoutRequested += ResetAllCustomLayoutAndRefresh;
            _bar.ResizeOverlayWidthRequested += delegate
            {
                if (_overlay.EditMode == FloatingEditMode.ResizeWidth)
                {
                    _overlay.CancelEditMode();
                    return;
                }
                _bar.CancelEditMode();
                _bar.CloseMenu();
                _overlay.CloseMenu();
                _dropdown.HidePopup();
                _popupWatchTimer.Stop();

                ActiveCaseContext ctx = _activeCtx;
                if (ctx == null) return;

                _overlayOpenedOnlyForResize = !_overlay.IsShowing;
                if (!_overlay.IsShowing)
                {
                    if (GetActiveList().Count > 0)
                    {
                        PushOverlayData();
                    }
                    else
                    {
                        _overlay.SetRecord(
                            null,
                            0,
                            0,
                            _showAllInOverlay,
                            _currentBuckets.AllRecords.Count,
                            "Đang điều chỉnh độ rộng ô kết luận.\nKéo mép trái / phải / dưới rồi thả chuột để lưu (ESC để hủy).");
                    }
                    _overlay.ShowAt(ctx.OverlayCardRect.ToRectangle(), ctx.HisHwnd);
                }

                _overlay.BeginResizeWidthMode();
                SyncSelfFloatingHandlesOnUi();
                UpdateBarUi();
            };

            _bar.DisplayModeSelected += SetDisplayMode;
            _bar.BackdropStyleSelected += SetBackdropStyle;

            _overlay.MenuVisibilityChanged += SyncSelfFloatingHandlesOnUi;
            _overlay.EditStateChanged += delegate
            {
                _bar.IsOverlayResizing = (_overlay.EditMode == FloatingEditMode.ResizeWidth);
                if (_overlay.EditMode == FloatingEditMode.None && _overlayOpenedOnlyForResize)
                {
                    _overlayOpenedOnlyForResize = false;
                    PushOverlayData();
                    if (_activeCtx != null && ShouldShowOverlayForActiveCase())
                        _overlay.ShowAt(_activeCtx.OverlayCardRect.ToRectangle(), _activeCtx.HisHwnd);
                    else
                        _overlay.HideOverlay();
                }
                SyncSelfFloatingHandlesOnUi();
                UpdateBarUi();
            };
            _overlay.BackdropStyleSelected += SetBackdropStyle;
            _overlay.LayoutCommitted += delegate(Rectangle rc, bool moved, bool resized)
            {
                ActiveCaseContext ctx = _activeCtx;
                float scale = (ctx != null && ctx.HisHwnd != IntPtr.Zero)
                    ? Win32Helper.GetDpiScaleForWindow(ctx.HisHwnd)
                    : Win32Helper.GetSystemDpiScale();
                if (scale < 0.75f || scale > 4f) scale = 1f;

                if (ctx != null && moved)
                {
                    _config.HasCustomOverlayPosition = true;
                    _config.OverlayOffsetX = (int)Math.Round((rc.Left - ctx.PnlMoTaRect.Right) / scale);
                    _config.OverlayOffsetY = (int)Math.Round((rc.Top - ctx.PnlMoTaRect.Top) / scale);
                }
                if (resized)
                {
                    _config.OverlayCustomWidth = (int)Math.Round(rc.Width / scale);
                    _config.OverlayCustomHeight = (int)Math.Round(rc.Height / scale);
                }
                _config.ClampValues();
                _config.Save();

                if (ctx != null)
                {
                    if (resized && !moved && !_config.HasCustomOverlayPosition)
                    {
                        int cardRight = _config.HasCustomBarPosition
                            ? ctx.AnchorBarRect.Right
                            : (ctx.PnlMoTaRect.Right - (int)Math.Round(6 * scale));
                        int cardW = rc.Width;
                        int cardH = rc.Height;
                        Rectangle wa = Screen.FromRectangle(rc).WorkingArea;
                        int cx = Math.Max(wa.Left + 4, Math.Min(wa.Right - cardW - 4, cardRight - cardW));
                        int cy = Math.Max(wa.Top + 4, Math.Min(wa.Bottom - cardH - 4, rc.Top));
                        ctx.OverlayCardRect = new Win32Helper.RECT
                        {
                            Left = cx,
                            Top = cy,
                            Right = cx + cardW,
                            Bottom = cy + cardH
                        };
                        if (_overlay.IsShowing)
                            _overlay.ShowAt(ctx.OverlayCardRect.ToRectangle(), ctx.HisHwnd);
                    }
                    else
                    {
                        ctx.OverlayCardRect = new Win32Helper.RECT
                        {
                            Left = rc.Left,
                            Top = rc.Top,
                            Right = rc.Right,
                            Bottom = rc.Bottom
                        };
                    }
                }
                if (moved && resized)
                    AppendLog("Đã lưu vị trí & kích thước mới (" + _config.OverlayCustomWidth + "×" + _config.OverlayCustomHeight + " px) cho ô kết luận.");
                else if (moved)
                    AppendLog("Đã lưu vị trí mới cho ô kết luận bệnh sử.");
                else if (resized)
                    AppendLog("Đã lưu kích thước mới (" + _config.OverlayCustomWidth + "×" + _config.OverlayCustomHeight + " px) cho ô kết luận.");
            };
            _overlay.ResetLayoutRequested += ResetOverlayLayoutAndRefresh;

            _overlay.PrevRequested += delegate
            {
                List<CdhaRecord> list = GetActiveList();
                if (list.Count <= 1) return;
                _selectedIndex = (_selectedIndex - 1 + list.Count) % list.Count;
                PushOverlayData();
            };

            _overlay.NextRequested += delegate
            {
                List<CdhaRecord> list = GetActiveList();
                if (list.Count <= 1) return;
                _selectedIndex = (_selectedIndex + 1) % list.Count;
                PushOverlayData();
            };

            _overlay.ToggleAllRequested += delegate
            {
                _showAllInOverlay = !_showAllInOverlay;
                _selectedIndex = 0;
                PushOverlayData();
                if (_dropdown.IsShowing && _activeCtx != null)
                {
                    _dropdown.SetData(_currentBuckets, _activeCtx.Modality, ModalityClassifier.GetContextBadge(_activeCtx), _showAllInOverlay, GetSelectedRecord());
                    _dropdown.ShowBelow(_activeCtx.AnchorBarRect.ToRectangle(), _activeCtx.HisHwnd);
                }
            };

            _overlay.CloseRequested += delegate
            {
                _userCollapsedCurrentCase = true;
                _userExpandedInCollapsedMode = false;
                _overlay.HideOverlay();
                UpdateBarUi();
            };

            _overlay.OpenDetailRequested += HandleOpenDetailRequested;

            _dropdown.RecordSelected += delegate(CdhaRecord rec, bool wasAllFilter)
            {
                _showAllInOverlay = wasAllFilter;
                List<CdhaRecord> list = GetActiveList();
                int idx = list.IndexOf(rec);
                if (idx < 0 && !wasAllFilter)
                {
                    _showAllInOverlay = true;
                    list = GetActiveList();
                    idx = list.IndexOf(rec);
                }
                _selectedIndex = Math.Max(0, idx);
                _dropdown.HidePopup();
                _popupWatchTimer.Stop();
                _userCollapsedCurrentCase = false;
                _userExpandedInCollapsedMode = true;
                PushOverlayData();
                if (_activeCtx != null)
                    _overlay.ShowAt(_activeCtx.OverlayCardRect.ToRectangle(), _activeCtx.HisHwnd);
                SyncSelfFloatingHandlesOnUi();
                UpdateBarUi();
            };

            _dropdown.OpenDetailRequested += delegate(CdhaRecord rec)
            {
                _dropdown.HidePopup();
                _popupWatchTimer.Stop();
                HandleOpenDetailRequested(rec);
            };

            _dropdown.RefreshRequested += delegate
            {
                if (_activeCtx != null)
                    StartFetchForActiveCase(true);
            };

            _dropdown.FilterModeChanged += delegate(bool allMode)
            {
                _showAllInOverlay = allMode;
                _selectedIndex = 0;
                PushOverlayData();
                if (_dropdown.IsShowing && _activeCtx != null)
                    _dropdown.ShowBelow(_activeCtx.AnchorBarRect.ToRectangle(), _activeCtx.HisHwnd);
            };
        }

        private void HandleOpenDetailRequested(CdhaRecord rec)
        {
            if (_disposed || _activeCtx == null || rec == null) return;
            CancellationToken lifeCt;
            try
            {
                lifeCt = _lifetimeCts.Token;
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            ActiveCaseContext snapshot = _activeCtx;
            AppendLog("Đang mở chi tiết mô tả (RPT09): " + rec.ServiceName + "...");
            Task.Run(async delegate
            {
                try
                {
                    await _service.OpenFullDetailReportAsync(snapshot, rec, lifeCt).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                }
                catch (Exception ex)
                {
                    AppendLog("Lỗi mở chi tiết: " + ex.Message);
                }
            });
        }

        private void OnPopupWatchTick(object sender, EventArgs e)
        {
            if (!_dropdown.IsShowing)
            {
                _popupWatchTimer.Stop();
                return;
            }
            if ((Win32Helper.GetAsyncKeyState(Win32Helper.VK_ESCAPE) & 0x8001) != 0)
            {
                _dropdown.HidePopup();
                _popupWatchTimer.Stop();
                UpdateBarUi();
                return;
            }
            if ((DateTime.UtcNow - _dropdownOpenedUtc).TotalMilliseconds < 150)
            {
                Win32Helper.GetAsyncKeyState(Win32Helper.VK_LBUTTON);
                Win32Helper.GetAsyncKeyState(Win32Helper.VK_RBUTTON);
                return;
            }
            bool clicked = ((Win32Helper.GetAsyncKeyState(Win32Helper.VK_LBUTTON) | Win32Helper.GetAsyncKeyState(Win32Helper.VK_RBUTTON)) & 0x8001) != 0;
            if (clicked)
            {
                Point curPt = Cursor.Position;
                bool inDrop = _dropdown.IsHandleCreated && _dropdown.Bounds.Contains(curPt);
                bool inBar = _bar.IsHandleCreated && _bar.Bounds.Contains(curPt);
                if (!inDrop && !inBar)
                {
                    _dropdown.HidePopup();
                    _popupWatchTimer.Stop();
                    UpdateBarUi();
                }
            }
        }

        private void TrackerLoop()
        {
            DateTime lastPruneUtc = DateTime.UtcNow;
            DateTime lastCachePruneUtc = DateTime.UtcNow;
            while (_trackerRunning && !_disposed)
            {
                try
                {
                    DateTime nowUtc = DateTime.UtcNow;
                    if ((nowUtc - lastPruneUtc).TotalSeconds >= 10.0)
                    {
                        lastPruneUtc = nowUtc;
                        Win32Helper.PruneDeadProcesses();
                    }
                    if ((nowUtc - lastCachePruneUtc).TotalSeconds >= 60.0)
                    {
                        lastCachePruneUtc = nowUtc;
                        _service.PruneExpiredCache();
                    }

                    TrackerSnapshot snap = BuildTrackerSnapshot();
                    if (snap != null)
                    {
                        bool shouldPublish = true;
                        if (snap.TransientBusy)
                        {
                            shouldPublish = false;
                        }
                        else if (snap.HideAll)
                        {
                            if (_lastPublishedHidden && string.Equals(_lastPublishedStatus, snap.StatusText ?? "", StringComparison.Ordinal))
                                shouldPublish = false;
                            _lastPublishedHidden = true;
                            _lastPublishedStatus = snap.StatusText ?? "";
                        }
                        else
                        {
                            _lastPublishedHidden = false;
                            _lastPublishedStatus = "";
                        }

                        if (shouldPublish)
                        {
                            PublishSnapshotToUi(snap);
                        }
                    }

                    int waitMs = (snap != null && !snap.HideAll) ? 80 : 220;
                    if (_trackerStopEvent.Wait(waitMs))
                        break;
                }
                catch
                {
                    if (_trackerStopEvent.Wait(220))
                        break;
                }
            }
        }

        private TrackerSnapshot BuildTrackerSnapshot()
        {
            if (_isMasterEnabled != null && !_isMasterEnabled())
                return new TrackerSnapshot { HideAll = true, StatusText = "○ Phần mềm chính đang TẮT tạm." };

            if (_config.DisplayMode == HistoryDisplayMode.Off)
                return new TrackerSnapshot { HideAll = true, StatusText = "○ Đã tắt hiển thị bệnh sử nhanh." };

            IntPtr fg = Win32Helper.GetForegroundWindow();
            if (fg == IntPtr.Zero)
                return new TrackerSnapshot { HideAll = true, StatusText = "" };

            int fgPid = Win32Helper.GetWindowPid(fg);
            bool fgIsSelfFloating =
                (fgPid == _selfPid &&
                 ((_barHwnd != IntPtr.Zero && fg == _barHwnd) ||
                  (_overlayHwnd != IntPtr.Zero && fg == _overlayHwnd) ||
                  (_dropdownHwnd != IntPtr.Zero && fg == _dropdownHwnd) ||
                  (_menuHwnd != IntPtr.Zero && fg == _menuHwnd) ||
                  (_overlayMenuHwnd != IntPtr.Zero && fg == _overlayMenuHwnd))) ||
                _barMenuOpen ||
                _uiInteracting;

            bool fgIsHis = (fgPid != _selfPid) && Win32Helper.IsHisProcess(fgPid);
            if (!fgIsHis && !fgIsSelfFloating)
                return new TrackerSnapshot { HideAll = true, StatusText = "" };

            IntPtr hisHwnd = IntPtr.Zero;
            int hisPid = 0;

            if (fgIsHis)
            {
                hisHwnd = Win32Helper.GetAncestor(fg, Win32Helper.GA_ROOT);
                if (hisHwnd == IntPtr.Zero) hisHwnd = fg;
                hisPid = fgPid;

                string fgTitle = (Win32Helper.GetWindowTextFast(hisHwnd) ?? "").Trim();
                if (fgTitle.IndexOf("RPT09", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    fgTitle.IndexOf("BỆNH SỬ CHI TIẾT", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return new TrackerSnapshot { HideAll = true, StatusText = "" };
                }
            }
            else
            {
                hisHwnd = _bgLastHisHwnd;
                hisPid = _bgLastHisPid;
            }

            if (hisHwnd == IntPtr.Zero || !Win32Helper.IsWindow(hisHwnd) || Win32Helper.IsIconic(hisHwnd))
                return new TrackerSnapshot { HideAll = true, StatusText = "" };

            // Never interfere while HisHotkey Sign/Print/SaveAssist workflow is running on this PID
            if (_isHotkeyBusyForPid != null && _isHotkeyBusyForPid(hisPid))
                return new TrackerSnapshot { HideAll = true, StatusText = "" };

            bool transientBusy;
            ActiveCaseContext ctx = CdhaHistoryService.InspectActiveClsScreen(hisHwnd, hisPid, _config, out transientBusy);
            if (transientBusy)
                return new TrackerSnapshot { TransientBusy = true };

            if (ctx == null)
            {
                return new TrackerSnapshot
                {
                    HideAll = true,
                    StatusText = "○ Đang chờ mở màn hình kết quả CLS (Siêu âm / X-quang / CT / MRI)..."
                };
            }

            _bgLastHisHwnd = ctx.HisHwnd;
            _bgLastHisPid = ctx.Pid;
            return new TrackerSnapshot { Context = ctx };
        }

        private void PublishSnapshotToUi(TrackerSnapshot snap)
        {
            if (_disposed || _uiInvoker == null || _uiInvoker.IsDisposed || !_uiInvoker.IsHandleCreated)
                return;

            Interlocked.Exchange(ref _latestSnapshot, snap);
            if (Interlocked.CompareExchange(ref _uiApplyQueued, 1, 0) != 0)
                return;

            try
            {
                _uiInvoker.BeginInvoke(new Action(ApplyTrackerSnapshotOnUi));
            }
            catch
            {
                Interlocked.Exchange(ref _uiApplyQueued, 0);
            }
        }

        private void ApplyTrackerSnapshotOnUi()
        {
            Interlocked.Exchange(ref _uiApplyQueued, 0);
            if (_disposed) return;

            TrackerSnapshot snap = Interlocked.Exchange(ref _latestSnapshot, null);
            if (snap == null || snap.TransientBusy)
                return;

            SyncSelfFloatingHandlesOnUi();

            if (_isMasterEnabled != null && !_isMasterEnabled())
            {
                HideAllFloating();
                UpdateStatusLabel("○ Phần mềm chính đang TẮT tạm.");
                return;
            }
            if (_config.DisplayMode == HistoryDisplayMode.Off)
            {
                HideAllFloating();
                UpdateStatusLabel("○ Đã tắt hiển thị bệnh sử nhanh.");
                return;
            }

            if (_bar.IsInteracting || _overlay.IsInteracting)
                return;

            if (snap.HideAll || snap.Context == null)
            {
                HideAllFloating();
                if (!string.IsNullOrEmpty(snap.StatusText))
                    UpdateStatusLabel(snap.StatusText);
                return;
            }

            ActiveCaseContext ctx = snap.Context;
            if (_isHostOccludingRect != null && _isHostOccludingRect(ctx.HisHwnd, ctx.AnchorBarRect.ToRectangle()))
            {
                HideAllFloating();
                return;
            }

            _activeCtx = ctx;
            UpdateStatusLabel(string.Format("● Đã kết nối: {0} — BN {1} ({2})",
                ModalityClassifier.GetContextBadge(ctx),
                ctx.PatientCode,
                string.IsNullOrEmpty(ctx.PatientName) ? ctx.HeaderText : ctx.PatientName));

            if (!string.Equals(ctx.CaseKey, _lastCaseKey, StringComparison.Ordinal))
            {
                CancelPendingFetch();
                _lastCaseKey = ctx.CaseKey;
                _lastCaseWasApproved = ctx.IsApproved;
                _showAllInOverlay = false;
                _selectedIndex = 0;
                _userCollapsedCurrentCase = false;
                _userExpandedInCollapsedMode = false;
                _overlayOpenedOnlyForResize = false;
                _lastStatusMsg = "";
                _dropdown.HidePopup();
                _popupWatchTimer.Stop();

                List<CdhaRecord> cached;
                if (_service.TryGetCachedForContext(ctx, out cached))
                {
                    _currentBuckets = ModalityClassifier.BuildDisplayBuckets(cached, ctx, _config.ExcludeCurrentExam);
                    _loadedCaseKey = ctx.CaseKey;
                    _isLoading = false;
                    _lastStatusMsg = "cache";
                    _debounceTimer.Stop();
                }
                else
                {
                    _currentBuckets = new HistoryBuckets();
                    _loadedCaseKey = "";
                    if (_config.DisplayMode == HistoryDisplayMode.AlwaysOpen)
                    {
                        _debounceTimer.Stop();
                        _debounceTimer.Interval = _config.DebounceMs;
                        _debounceTimer.Start();
                    }
                }
            }
            else if (_lastCaseWasApproved != ctx.IsApproved)
            {
                bool becameApproved = (!_lastCaseWasApproved && ctx.IsApproved);
                _lastCaseWasApproved = ctx.IsApproved;
                if (becameApproved)
                    _service.InvalidatePatientCache(ctx.PatientCode);
                RebucketAndRefresh();
            }

            UpdateBarUi();
            _bar.ShowAt(ctx.AnchorBarRect.ToRectangle(), ctx.HisHwnd);

            bool shouldShowOverlay = ShouldShowOverlayForActiveCase();

            if (shouldShowOverlay)
            {
                PushOverlayData();
                _overlay.ShowAt(ctx.OverlayCardRect.ToRectangle(), ctx.HisHwnd);
            }
            else
            {
                _overlay.HideOverlay();
            }

            SyncSelfFloatingHandlesOnUi();
        }

        private bool ShouldShowOverlayForActiveCase()
        {
            ActiveCaseContext ctx = _activeCtx;
            if (ctx == null || _dropdown.IsShowing)
                return false;
            if (_config.DisplayMode == HistoryDisplayMode.AlwaysOpen)
            {
                if (_userCollapsedCurrentCase)
                    return false;
                return _userExpandedInCollapsedMode ||
                    (_loadedCaseKey == ctx.CaseKey &&
                     (_currentBuckets.PrimaryMatches.Count > 0 ||
                      (_showAllInOverlay && _currentBuckets.AllRecords.Count > 0)));
            }
            if (_config.DisplayMode == HistoryDisplayMode.Collapsed)
            {
                return _userExpandedInCollapsedMode;
            }
            return false;
        }

        private void OnDebounceTick(object sender, EventArgs e)
        {
            _debounceTimer.Stop();
            if (_activeCtx != null && _config.DisplayMode == HistoryDisplayMode.AlwaysOpen)
            {
                if (_isHotkeyBusyForPid != null && _isHotkeyBusyForPid(_activeCtx.Pid))
                    return;
                StartFetchForActiveCase(false);
            }
        }

        private void CancelPendingFetch()
        {
            _debounceTimer.Stop();
            CancellationTokenSource oldCts = _fetchCts;
            _fetchCts = null;
            if (oldCts != null)
            {
                // Cancel only; the owning Task disposes its own CTS in finally to avoid ObjectDisposedException
                try { oldCts.Cancel(); } catch { }
            }
            Interlocked.Increment(ref _pendingFetchGeneration);
            _pendingFetchCaseKey = "";
            _isLoading = false;
        }

        private void StartFetchForActiveCase(bool forceRefresh)
        {
            _debounceTimer.Stop();
            ActiveCaseContext ctx = _activeCtx;
            if (ctx == null) return;
            if (_isHotkeyBusyForPid != null && _isHotkeyBusyForPid(ctx.Pid)) return;

            CancellationTokenSource oldCts = _fetchCts;
            if (oldCts != null)
            {
                // Cancel only; the owning Task disposes its own CTS in finally to avoid ObjectDisposedException
                try { oldCts.Cancel(); } catch { }
            }
            CancellationTokenSource localCts = new CancellationTokenSource();
            _fetchCts = localCts;
            CancellationToken ct = localCts.Token;
            string caseKey = ctx.CaseKey;
            int gen = Interlocked.Increment(ref _pendingFetchGeneration);
            _pendingFetchCaseKey = caseKey;
            _isLoading = true;
            UpdateBarUi();

            Task.Run(async delegate
            {
                HistoryFetchResult res = null;
                bool wasCancelled = false;
                try
                {
                    res = await _service.FetchHistoryAsync(ctx, forceRefresh, ct).ConfigureAwait(false);
                    wasCancelled = ct.IsCancellationRequested;
                }
                catch (OperationCanceledException)
                {
                    wasCancelled = true;
                }
                catch (Exception ex)
                {
                    wasCancelled = ct.IsCancellationRequested;
                    res = new HistoryFetchResult { Success = false, PatientCode = ctx.PatientCode, StatusMessage = ex.Message };
                }
                finally
                {
                    try { localCts.Dispose(); } catch { }
                }

                if (wasCancelled || _disposed || _uiInvoker == null || _uiInvoker.IsDisposed)
                    return;

                try
                {
                    _uiInvoker.BeginInvoke(new Action(delegate
                    {
                        if (_disposed || gen != _pendingFetchGeneration || _pendingFetchCaseKey != caseKey)
                            return;

                        _isLoading = false;
                        if (_isMasterEnabled != null && !_isMasterEnabled())
                            return;
                        // Layer 4: never apply records if active patient code moved on!
                        if (res != null && res.Success)
                        {
                            if (_activeCtx == null || !ModalityClassifier.PatientCodesMatch(_activeCtx.PatientCode, res.PatientCode))
                                return;

                            _currentBuckets = ModalityClassifier.BuildDisplayBuckets(res.Records, _activeCtx, _config.ExcludeCurrentExam);
                            _loadedCaseKey = caseKey;
                            _selectedIndex = 0;
                            _lastStatusMsg = res.StatusMessage;
                        }
                        else
                        {
                            _lastStatusMsg = (res != null) ? res.StatusMessage : "Lỗi tải bệnh sử";
                        }

                        PushOverlayData();
                        if (_activeCtx != null && !_dropdown.IsShowing)
                        {
                            bool showNow = ShouldShowOverlayForActiveCase();

                            bool occluded = (_isHostOccludingRect != null && _isHostOccludingRect(_activeCtx.HisHwnd, _activeCtx.AnchorBarRect.ToRectangle()));
                            if (showNow && !occluded)
                                _overlay.ShowAt(_activeCtx.OverlayCardRect.ToRectangle(), _activeCtx.HisHwnd);
                            else
                                _overlay.HideOverlay();
                            SyncSelfFloatingHandlesOnUi();
                        }
                        if (_dropdown.IsShowing && _activeCtx != null)
                        {
                            _dropdown.SetData(_currentBuckets, _activeCtx.Modality, ModalityClassifier.GetContextBadge(_activeCtx), _showAllInOverlay, GetSelectedRecord());
                            _dropdown.ShowBelow(_activeCtx.AnchorBarRect.ToRectangle(), _activeCtx.HisHwnd);
                        }
                        UpdateBarUi();
                    }));
                }
                catch { }
            });
        }

        private void RebucketAndRefresh()
        {
            if (_activeCtx == null) return;
            List<CdhaRecord> cached;
            if (_service.TryGetCached(_activeCtx.PatientCode, out cached))
            {
                _currentBuckets = ModalityClassifier.BuildDisplayBuckets(cached, _activeCtx, _config.ExcludeCurrentExam);
                _selectedIndex = 0;
                PushOverlayData();
                if (_dropdown.IsShowing)
                {
                    _dropdown.SetData(_currentBuckets, _activeCtx.Modality, ModalityClassifier.GetContextBadge(_activeCtx), _showAllInOverlay, GetSelectedRecord());
                    _dropdown.ShowBelow(_activeCtx.AnchorBarRect.ToRectangle(), _activeCtx.HisHwnd);
                }
                UpdateBarUi();
            }
        }

        private List<CdhaRecord> GetActiveList()
        {
            if (_showAllInOverlay)
                return _currentBuckets.AllRecords;
            if (_currentBuckets.PrimaryMatches.Count > 0)
                return _currentBuckets.PrimaryMatches;
            return _currentBuckets.RelatedUltrasound;
        }

        private CdhaRecord GetSelectedRecord()
        {
            List<CdhaRecord> list = GetActiveList();
            if (list.Count == 0) return null;
            if (_selectedIndex < 0 || _selectedIndex >= list.Count) _selectedIndex = 0;
            return list[_selectedIndex];
        }

        private void PushOverlayData()
        {
            List<CdhaRecord> list = GetActiveList();
            CdhaRecord cur = GetSelectedRecord();
            string activeBadge = (_activeCtx != null) ? ModalityClassifier.GetContextBadge(_activeCtx) : "cùng nhóm";
            string emptyMsg;
            if (_isLoading)
                emptyMsg = "Đang tải lịch sử bệnh nhân...";
            else if (!_showAllInOverlay && _currentBuckets.RelatedUltrasound.Count > 0)
                emptyMsg = "Chưa có lịch sử " + activeBadge + ".\nMở ▾ để xem " + _currentBuckets.RelatedUltrasound.Count + " siêu âm khác.";
            else if (_currentBuckets.AllRecords.Count > 0 && !_showAllInOverlay)
                emptyMsg = "Không có lịch sử " + activeBadge + ".\nBấm [All] để xem " + _currentBuckets.AllRecords.Count + " kết quả khác.";
            else
                emptyMsg = string.IsNullOrEmpty(_lastStatusMsg) ? "Bệnh nhân chưa có lịch sử CĐHA." : _lastStatusMsg;

            _overlay.SetRecord(cur, _selectedIndex, list.Count, _showAllInOverlay, _currentBuckets.AllRecords.Count, emptyMsg);
        }

        private void UpdateBarUi()
        {
            if (_activeCtx == null) return;
            _bar.UpdateState(
                _activeCtx.Modality,
                ModalityClassifier.GetContextBadge(_activeCtx),
                _currentBuckets.PrimaryMatches.Count,
                _currentBuckets.RelatedUltrasound.Count,
                _currentBuckets.AllRecords.Count,
                _isLoading,
                _overlay.IsShowing,
                _dropdown.IsShowing,
                _lastStatusMsg);
        }

        private void ResetAllCustomLayoutAndRefresh()
        {
            _config.ResetCustomLayout();
            _config.Save();
            _bar.CancelEditMode();
            _overlay.CancelEditMode();
            AppendLog("Đã đặt lại vị trí & độ rộng ô bệnh sử về mặc định.");
            if (_activeCtx != null)
            {
                bool busy;
                ActiveCaseContext fresh = CdhaHistoryService.InspectActiveClsScreen(_activeCtx.HisHwnd, _activeCtx.Pid, _config, out busy);
                if (fresh != null)
                {
                    _activeCtx = fresh;
                    _bar.ShowAt(fresh.AnchorBarRect.ToRectangle(), fresh.HisHwnd);
                    if (_overlay.IsShowing)
                        _overlay.ShowAt(fresh.OverlayCardRect.ToRectangle(), fresh.HisHwnd);
                }
            }
        }

        private void ResetOverlayLayoutAndRefresh()
        {
            _config.HasCustomOverlayPosition = false;
            _config.OverlayOffsetX = 0;
            _config.OverlayOffsetY = 0;
            _config.OverlayCustomWidth = 0;
            _config.OverlayCustomHeight = 0;
            _config.Save();
            _overlay.CancelEditMode();
            AppendLog("Đã đặt lại vị trí & kích thước ô kết luận về mặc định.");
            if (_activeCtx != null)
            {
                bool busy;
                ActiveCaseContext fresh = CdhaHistoryService.InspectActiveClsScreen(_activeCtx.HisHwnd, _activeCtx.Pid, _config, out busy);
                if (fresh != null)
                {
                    _activeCtx = fresh;
                    if (_overlay.IsShowing)
                        _overlay.ShowAt(fresh.OverlayCardRect.ToRectangle(), fresh.HisHwnd);
                }
            }
        }

        private void HideAllFloating()
        {
            _overlayOpenedOnlyForResize = false;
            _popupWatchTimer.Stop();
            _bar.CloseMenu();
            _overlay.CloseMenu();
            _bar.CancelEditMode();
            _overlay.CancelEditMode();
            _bar.HideBar();
            _overlay.HideOverlay();
            _dropdown.HidePopup();
        }

        private void UpdateStatusLabel(string text)
        {
            if (_lblClsStatus != null && !_lblClsStatus.IsDisposed && _lblClsStatus.Text != text)
                _lblClsStatus.Text = text;
        }

        private void AppendLog(string msg)
        {
            string line = "[" + DateTime.Now.ToString("HH:mm:ss") + "] " + msg;
            if (_disposed || _uiInvoker == null || _uiInvoker.IsDisposed) return;
            if (_uiInvoker.InvokeRequired)
            {
                try { _uiInvoker.BeginInvoke(new Action<string>(AppendLog), msg); } catch { }
                return;
            }
            if (_lstLog == null || _lstLog.IsDisposed) return;
            _lstLog.Items.Add(line);
            while (_lstLog.Items.Count > 150)
                _lstLog.Items.RemoveAt(0);
            _lstLog.TopIndex = Math.Max(0, _lstLog.Items.Count - 1);
        }

        private Panel CreateCard(int x, int y, int width, int height)
        {
            Panel p = new Panel();
            p.Location = new Point(x, y);
            p.Size = new Size(width, height);
            p.BackColor = Color.White;
            p.Paint += delegate(object s, PaintEventArgs e)
            {
                using (Pen pen = new Pen(Color.FromArgb(226, 232, 240)))
                    e.Graphics.DrawRectangle(pen, 0, 0, p.Width - 1, p.Height - 1);
            };
            p.Resize += delegate { p.Invalidate(); };
            return p;
        }

        private Label CreateCardTitle(string text, int x, int y)
        {
            Label l = new Label();
            l.Text = text;
            l.UseMnemonic = false;
            l.Location = new Point(x, y);
            l.AutoSize = true;
            l.Font = new Font("Segoe UI", 9.5F, FontStyle.Bold);
            l.ForeColor = Color.FromArgb(15, 23, 42);
            return l;
        }

        private Button CreateSegButton(string text, int x, int y, int width, int height)
        {
            Button b = new Button();
            b.Text = text;
            b.Location = new Point(x, y);
            b.Size = new Size(width, height);
            b.FlatStyle = FlatStyle.Flat;
            b.Font = new Font("Segoe UI", 8.5F, FontStyle.Bold);
            b.Cursor = Cursors.Hand;
            return b;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _trackerRunning = false;
            try { _trackerStopEvent.Set(); } catch { }
            try { _lifetimeCts.Cancel(); } catch { }
            if (_fetchCts != null)
            {
                try { _fetchCts.Cancel(); } catch { }
            }
            if (_trackerThread != null && _trackerThread != Thread.CurrentThread)
            {
                try { _trackerThread.Join(500); } catch { }
            }
            try { _lifetimeCts.Dispose(); } catch { }
            try { _trackerStopEvent.Dispose(); } catch { }
            _debounceTimer.Stop();
            _debounceTimer.Dispose();
            _popupWatchTimer.Stop();
            _popupWatchTimer.Dispose();
            _saveFeedbackTimer.Stop();
            _saveFeedbackTimer.Dispose();
            HideAllFloating();
            _bar.Dispose();
            _overlay.Dispose();
            _dropdown.Dispose();
            try { Win32Helper.CleanupRemoteBuffers(); } catch { }
        }
    }
}
