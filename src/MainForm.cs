using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace HisHotkey
{
    public class MainForm : Form
    {
        private readonly AppConfig _config;
        private readonly HisAutomationEngine _engine;
        private readonly KeyboardHook _hook;
        private readonly HisQuickHistory.QuickHistoryManager _quickHistory;
        private readonly HisStats.StatsDashboardPanel _statsPanel;
        private readonly AutoUpdateManager _updater;
        private Thread _pollThread;
        private readonly ManualResetEvent _pollStopEvent = new ManualResetEvent(false);
        private volatile bool _pollRunning = false;
        private readonly NotifyIcon _trayIcon;
        private readonly ContextMenuStrip _trayMenu;

        private bool _isExiting = false;
        private bool _shownTrayHint = false;
        private bool _updatingUi = false;
        private bool _startMinimized = false;
        private int _errorAlertOpen = 0;
        private int _lastExitWarnTick = 0;
        private float _dpiScale = 1f;
        private int _selectedTab = 0;

        // Tab bar & tab pages
        private Panel _pnlHeader;
        private Label _lblTitle;
        private Panel _pnlUpdateBar;
        private Label _lblVersion;
        private Font _fontTitleNormal;
        private Font _fontTitleCompact;
        private Panel _pnlTabBar;
        private Button _btnTabHotkey;
        private Button _btnTabHistory;
        private Button _btnTabStats;
        private Panel _tabPageHotkey;
        private Panel _tabPageHistory;
        private Panel _tabPageStats;
        private Size _compactSize;
        private Size _statsSize;

        // Tab 1 (Hotkey & Device) UI controls
        private Panel _pnlContent;
        private Panel _card1;
        private Panel _cardSaveAssist;
        private Panel _cardAutoStatus;
        private Panel _cardDevice;
        private Panel _cardSystem;
        private Label _lblConnection;
        private Label _lblMasterBadge;
        private ToggleSwitch _tglMaster;
        private ToggleSwitch _tglHotkey;
        private ToggleSwitch _tglAutoReturnList;
        private Button _btnModeFast;
        private Button _btnModeClassic;
        private HotkeyBox _hkSignPrint;
        private HotkeyBox _hkSignOnly;
        private HotkeyBox _hkSignKeepPopup;
        private ToggleSwitch _tglSaveAssist;
        private ToggleSwitch _tglAutoAbnormalStatus;
        private ToggleSwitch _tglDevice;
        private ComboBox _cboDevices;
        private Button _btnRefreshDevices;
        private ToggleSwitch _tglStartup;
        private Label _lblUpdateStatus;
        private Button _btnCheckUpdate;
        private Font _fontUpdateRegular;
        private Font _fontUpdateBold;
        private Font _fontTrayUpdateRegular;
        private Font _fontTrayUpdateBold;
        private ListBox _lstLog;
        private Label _lblSaveStatus;
        private Button _btnSave;
        private System.Windows.Forms.Timer _saveFeedbackTimer;

        // Tray menu items
        private ToolStripMenuItem _miMaster;
        private ToolStripMenuItem _miHotkey;
        private ToolStripMenuItem _miFastMode;
        private ToolStripMenuItem _miSaveAssist;
        private ToolStripMenuItem _miAutoReturnList;
        private ToolStripMenuItem _miAutoAbnormalStatus;
        private ToolStripMenuItem _miDevice;
        private ToolStripMenuItem _miHistoryMenu;
        private ToolStripMenuItem _miHistoryAlwaysOpen;
        private ToolStripMenuItem _miHistoryCollapsed;
        private ToolStripMenuItem _miHistoryOff;
        private ToolStripMenuItem _miOpenStats;
        private ToolStripMenuItem _miShowStatsFloating;
        private ToolStripMenuItem _miCheckUpdate;
        private ToolStripMenuItem _miStartup;

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern bool DestroyIcon(IntPtr handle);

        private int S(int px)
        {
            return (int)Math.Round(px * _dpiScale);
        }

        public MainForm(AppConfig config, bool startMinimized)
            : this(config, startMinimized, null)
        {
        }

        public MainForm(AppConfig config, bool startMinimized, string updatedFromVersion)
        {
            _config = config;
            _startMinimized = startMinimized;
            _dpiScale = HisQuickHistory.Win32Helper.GetSystemDpiScale();

            // Sync startup toggle with actual registry state
            _config.RunAtStartup = StartupManager.IsEnabled();

            _updater = new AutoUpdateManager(_config);
            _updater.LogMessage += OnEngineLog;
            _updater.UpdateStaged += OnUpdateStaged;
            _updater.CheckCompleted += OnUpdateCheckCompleted;

            _engine = new HisAutomationEngine(_config);
            _engine.LogMessage += OnEngineLog;
            _engine.ErrorAlert += OnEngineError;
            _engine.WarningAlert += OnEngineWarning;
            _engine.DevicesDiscovered += OnDevicesDiscovered;
            _engine.ConnectedWindowCountChanged += OnConnectedWindowCountChanged;

            _hook = new KeyboardHook(_config);
            _hook.HotkeyTriggered += delegate(object s, HotkeyEventArgs e)
            {
                _engine.TriggerWorkflow(e.ForegroundWindow, e.Pid, e.Action);
            };
            _hook.SaveAssistTriggered += delegate(object s, SaveAssistEventArgs e)
            {
                _engine.TriggerSaveAssist(e.ForegroundWindow, e.Pid);
            };

            _quickHistory = new HisQuickHistory.QuickHistoryManager(
                this,
                delegate { return _config.MasterEnabled; },
                delegate(int pid) { return _engine.IsWorkflowRunningForPid(pid); },
                delegate(IntPtr hisHwnd, Rectangle barRc)
                {
                    if (!Visible || WindowState == FormWindowState.Minimized || !IsHandleCreated)
                        return false;
                    if (!HisQuickHistory.Win32Helper.IsWindowAbove(Handle, hisHwnd))
                        return false;
                    Point center = new Point(barRc.Left + barRc.Width / 2, barRc.Top + barRc.Height / 2);
                    return Bounds.Contains(center);
                },
                delegate
                {
                    RestoreFromTray();
                    SelectTab(1);
                },
                delegate
                {
                    UpdateTrayChecks();
                });

            _statsPanel = new HisStats.StatsDashboardPanel(
                this,
                _dpiScale,
                delegate { return _config.MasterEnabled; },
                delegate(int pid) { return _engine.IsWorkflowRunningForPid(pid); },
                delegate
                {
                    RestoreFromTray();
                    SelectTab(2);
                },
                delegate
                {
                    UpdateTrayChecks();
                });

            BuildUI();

            _trayMenu = BuildTrayMenu();
            _trayIcon = new NotifyIcon();
            _trayIcon.ContextMenuStrip = _trayMenu;
            _trayIcon.DoubleClick += delegate { RestoreFromTray(); };
            UpdateTrayAppearance();
            _trayIcon.Visible = true;

            SyncUiFromConfig();
            PopulateDeviceCombo(_config.CachedDevices);
            SelectTab(0);

            _hook.Install();
            if (!_hook.IsInstalled)
                AppendLog("Cảnh báo: Không cài được hook bàn phím (Win32 error " + _hook.LastInstallError + "). Phím tắt có thể không hoạt động.");
            _quickHistory.Start();
            _statsPanel.Start();
            _pollRunning = true;
            _pollThread = new Thread(delegate()
            {
                while (_pollRunning)
                {
                    try
                    {
                        _engine.PollDefaultDeviceAcrossWindows();
                    }
                    catch
                    {
                    }
                    if (_pollStopEvent.WaitOne(800))
                        break;
                }
            });
            _pollThread.IsBackground = true;
            _pollThread.Priority = ThreadPriority.BelowNormal;
            _pollThread.Name = "DeviceWatcherThread";
            _pollThread.Start();

            SyncUpdateUi();
            _updater.StartPeriodicChecks();

            AppendLog("Đã khởi động phần mềm v" + AutoUpdateManager.CurrentVersionString + " (tích hợp Phím tắt, Bệnh sử nhanh & Thống kê ca duyệt).");
            if (!string.IsNullOrEmpty(updatedFromVersion))
            {
                string updMsg = "Đã cập nhật thành công từ v" + updatedFromVersion + " lên v" + AutoUpdateManager.CurrentVersionString + "!";
                AppendLog(updMsg);
                if (_trayIcon != null && _trayIcon.Visible)
                {
                    try { _trayIcon.ShowBalloonTip(4000, "HIS Hotkey đã cập nhật", updMsg, ToolTipIcon.Info); } catch { }
                }
            }
        }

        protected override void SetVisibleCore(bool value)
        {
            if (_startMinimized && !IsHandleCreated)
            {
                _startMinimized = false;
                CreateHandle();
                value = false;
            }
            base.SetVisibleCore(value);
        }

        private void BuildUI()
        {
            AutoScaleMode = AutoScaleMode.None;
            Text = "HIS Hotkey — Phím tắt, Bệnh sử & Thống kê (eHospital)";
            Rectangle workArea = Screen.PrimaryScreen != null ? Screen.PrimaryScreen.WorkingArea : new Rectangle(0, 0, S(1280), S(800));
            int maxWorkH = workArea.Height - S(24);
            int targetH = Math.Min(S(860), Math.Max(S(560), maxWorkH));
            _compactSize = new Size(S(616), targetH);
            _statsSize = new Size(Math.Min(workArea.Width - S(32), S(1180)), Math.Min(workArea.Height - S(32), S(780)));
            Size = _compactSize;
            MinimumSize = new Size(S(560), Math.Min(S(520), targetH));
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.Sizable;
            MaximizeBox = true;
            DoubleBuffered = true;
            BackColor = Color.FromArgb(241, 245, 249);
            Font = new Font("Segoe UI", 9.25F, FontStyle.Regular);
            Icon = CreateAppIcon(_config.MasterEnabled);

            // Header bar
            _pnlHeader = new Panel();
            _pnlHeader.Dock = DockStyle.Top;
            _pnlHeader.Height = S(72);
            _pnlHeader.Width = ClientSize.Width;
            _pnlHeader.BackColor = Color.FromArgb(15, 23, 42);
            Controls.Add(_pnlHeader);

            _fontTitleNormal = new Font("Segoe UI", 13.5F, FontStyle.Bold);
            _fontTitleCompact = new Font("Segoe UI", 10.5F, FontStyle.Bold);

            _lblTitle = new Label();
            _lblTitle.Text = "HIS Hotkey — Phím tắt • Bệnh sử • Thống kê";
            _lblTitle.Font = _fontTitleNormal;
            _lblTitle.ForeColor = Color.White;
            _lblTitle.AutoSize = true;
            _lblTitle.Location = new Point(S(18), S(11));
            _lblTitle.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            _pnlHeader.Controls.Add(_lblTitle);

            _lblConnection = new Label();
            _lblConnection.Text = "Đang dò cửa sổ eHospital...";
            _lblConnection.Font = new Font("Segoe UI", 8.75F, FontStyle.Regular);
            _lblConnection.ForeColor = Color.FromArgb(148, 163, 184);
            _lblConnection.AutoSize = true;
            _lblConnection.Location = new Point(S(19), S(41));
            _lblConnection.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            _pnlHeader.Controls.Add(_lblConnection);

            _lblMasterBadge = new Label();
            _lblMasterBadge.Text = "ĐANG BẬT";
            _lblMasterBadge.Font = new Font("Segoe UI", 8.5F, FontStyle.Bold);
            _lblMasterBadge.ForeColor = Color.FromArgb(16, 185, 129);
            _lblMasterBadge.AutoSize = false;
            _lblMasterBadge.TextAlign = ContentAlignment.MiddleRight;
            _lblMasterBadge.Size = new Size(S(84), S(20));
            _lblMasterBadge.Location = new Point(ClientSize.Width - S(156), S(26));
            _lblMasterBadge.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _pnlHeader.Controls.Add(_lblMasterBadge);

            _tglMaster = new ToggleSwitch();
            _tglMaster.Size = new Size(S(48), S(24));
            _tglMaster.Location = new Point(ClientSize.Width - S(64), S(24));
            _tglMaster.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _tglMaster.CheckedChanged += delegate
            {
                if (_updatingUi) return;
                _config.MasterEnabled = _tglMaster.Checked;
                _config.Save();
                if (_quickHistory != null) _quickHistory.OnMasterEnabledChanged(_config.MasterEnabled);
                if (_statsPanel != null) _statsPanel.OnMasterEnabledChanged(_config.MasterEnabled);
                UpdateTrayAppearance();
                AppendLog(_config.MasterEnabled ? "Đã BẬT toàn bộ phần mềm." : "Đã TẠM TẮT toàn bộ phần mềm.");
            };
            _pnlHeader.Controls.Add(_tglMaster);

            // Tab navigation bar (2 separate tabs)
            _pnlTabBar = new Panel();
            _pnlTabBar.Dock = DockStyle.Top;
            _pnlTabBar.Height = S(42);
            _pnlTabBar.BackColor = Color.White;
            _pnlTabBar.Paint += delegate(object s, PaintEventArgs e)
            {
                using (Pen pen = new Pen(Color.FromArgb(203, 213, 225)))
                    e.Graphics.DrawLine(pen, 0, _pnlTabBar.Height - 1, _pnlTabBar.Width, _pnlTabBar.Height - 1);
            };
            _pnlTabBar.Resize += delegate { LayoutTabBar(); _pnlTabBar.Invalidate(); };
            Controls.Add(_pnlTabBar);

            _btnTabHotkey = CreateTabButton("● Phím tắt && Thiết bị", 0);
            _btnTabHotkey.Click += delegate { SelectTab(0); };
            _pnlTabBar.Controls.Add(_btnTabHotkey);

            _btnTabHistory = CreateTabButton("≡ Bệnh sử nhanh", 1);
            _btnTabHistory.Click += delegate { SelectTab(1); };
            _pnlTabBar.Controls.Add(_btnTabHistory);

            _btnTabStats = CreateTabButton("▪ Thống kê ca duyệt", 2);
            _btnTabStats.Click += delegate { SelectTab(2); };
            _pnlTabBar.Controls.Add(_btnTabStats);

            // Global bottom version & update bar (always visible on both tabs without scrolling)
            _pnlUpdateBar = new Panel();
            _pnlUpdateBar.Dock = DockStyle.Bottom;
            _pnlUpdateBar.Height = S(40);
            _pnlUpdateBar.Width = ClientSize.Width;
            _pnlUpdateBar.BackColor = Color.White;
            _pnlUpdateBar.Paint += delegate(object s, PaintEventArgs e)
            {
                using (Pen pen = new Pen(Color.FromArgb(203, 213, 225)))
                    e.Graphics.DrawLine(pen, 0, 0, _pnlUpdateBar.Width, 0);
            };
            _pnlUpdateBar.Resize += delegate { _pnlUpdateBar.Invalidate(); };
            Controls.Add(_pnlUpdateBar);

            _lblVersion = new Label();
            _lblVersion.Text = "v" + AutoUpdateManager.CurrentVersionString;
            _lblVersion.Font = new Font("Segoe UI", 8.75F, FontStyle.Bold);
            _lblVersion.ForeColor = Color.FromArgb(15, 23, 42);
            _lblVersion.AutoSize = true;
            _lblVersion.Location = new Point(S(16), S(11));
            _lblVersion.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            _pnlUpdateBar.Controls.Add(_lblVersion);

            int verRight = _lblVersion.Left + Math.Max(S(44), _lblVersion.PreferredWidth) + S(8);
            _lblUpdateStatus = new Label();
            _lblUpdateStatus.Text = "• Tự tải ngầm & áp dụng khi mở lại";
            _lblUpdateStatus.UseMnemonic = false;
            _lblUpdateStatus.Font = new Font("Segoe UI", 8.25F, FontStyle.Regular);
            _lblUpdateStatus.ForeColor = Color.FromArgb(100, 116, 139);
            _lblUpdateStatus.AutoSize = false;
            _lblUpdateStatus.AutoEllipsis = true;
            _lblUpdateStatus.Location = new Point(verRight, S(12));
            _lblUpdateStatus.Size = new Size(Math.Max(S(80), _pnlUpdateBar.Width - verRight - S(168)), S(18));
            _lblUpdateStatus.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            _pnlUpdateBar.Controls.Add(_lblUpdateStatus);

            _btnCheckUpdate = CreateSecondaryButton("Kiểm tra cập nhật", _pnlUpdateBar.Width - S(162), S(6), S(146), S(28));
            _btnCheckUpdate.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _fontUpdateRegular = new Font("Segoe UI", 8.75F, FontStyle.Regular);
            _fontUpdateBold = new Font("Segoe UI", 8.5F, FontStyle.Bold);
            _btnCheckUpdate.Font = _fontUpdateRegular;
            _btnCheckUpdate.Click += delegate { OnUpdateActionClicked(false); };
            _pnlUpdateBar.Controls.Add(_btnCheckUpdate);

            // Main host container for both tab pages (Fill below tab bar)
            Panel pnlTabHost = new Panel();
            pnlTabHost.Dock = DockStyle.Fill;
            pnlTabHost.BackColor = Color.FromArgb(241, 245, 249);
            Controls.Add(pnlTabHost);
            pnlTabHost.BringToFront();

            // ==================== TAB 1: HOTKEY & DEVICE ====================
            _tabPageHotkey = new Panel();
            _tabPageHotkey.Dock = DockStyle.Fill;
            _tabPageHotkey.BackColor = Color.FromArgb(241, 245, 249);
            pnlTabHost.Controls.Add(_tabPageHotkey);

            // Tab 1 bottom save bar (independent Save button for config.json)
            Panel pnlFooter = new Panel();
            pnlFooter.Dock = DockStyle.Bottom;
            pnlFooter.Height = S(56);
            pnlFooter.Width = ClientSize.Width;
            pnlFooter.BackColor = Color.FromArgb(241, 245, 249);
            pnlFooter.Paint += delegate(object s, PaintEventArgs e)
            {
                using (Pen pen = new Pen(Color.FromArgb(226, 232, 240)))
                    e.Graphics.DrawLine(pen, 0, 0, pnlFooter.Width, 0);
            };
            pnlFooter.Resize += delegate { pnlFooter.Invalidate(); };
            _tabPageHotkey.Controls.Add(pnlFooter);

            _lblSaveStatus = new Label();
            _lblSaveStatus.Text = "Cài đặt phím tắt lưu vào config.json";
            _lblSaveStatus.Font = new Font("Segoe UI", 8.5F, FontStyle.Regular);
            _lblSaveStatus.ForeColor = Color.FromArgb(100, 116, 139);
            _lblSaveStatus.AutoSize = true;
            _lblSaveStatus.Location = new Point(S(18), S(19));
            _lblSaveStatus.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            pnlFooter.Controls.Add(_lblSaveStatus);

            _btnSave = new Button();
            _btnSave.Text = "Lưu cài đặt";
            _btnSave.Size = new Size(S(150), S(36));
            _btnSave.Location = new Point(pnlFooter.Width - S(166), S(10));
            _btnSave.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _btnSave.FlatStyle = FlatStyle.Flat;
            _btnSave.FlatAppearance.BorderSize = 0;
            _btnSave.BackColor = Color.FromArgb(16, 185, 129);
            _btnSave.ForeColor = Color.White;
            _btnSave.Font = new Font("Segoe UI", 9.5F, FontStyle.Bold);
            _btnSave.Cursor = Cursors.Hand;
            _btnSave.Click += delegate { SaveAllSettingsFromUi(); };
            pnlFooter.Controls.Add(_btnSave);

            // Scrollable content container inside Tab 1
            _pnlContent = new Panel();
            _pnlContent.Dock = DockStyle.Fill;
            _pnlContent.AutoScroll = true;
            _pnlContent.BackColor = Color.FromArgb(241, 245, 249);
            _pnlContent.AutoScrollMinSize = new Size(0, S(784));
            _tabPageHotkey.Controls.Add(_pnlContent);
            _pnlContent.BringToFront();

            // Card 1: Hotkey
            _card1 = CreateCard(S(16), S(14), S(532), S(288));
            _pnlContent.Controls.Add(_card1);

            Label lblC1Title = new Label();
            lblC1Title.Text = "1. Phím tắt Duyệt & Ký số tự động";
            lblC1Title.UseMnemonic = false;
            lblC1Title.Font = new Font("Segoe UI", 10.5F, FontStyle.Bold);
            lblC1Title.ForeColor = Color.FromArgb(15, 23, 42);
            lblC1Title.AutoSize = true;
            lblC1Title.Location = new Point(S(16), S(14));
            _card1.Controls.Add(lblC1Title);

            _tglHotkey = new ToggleSwitch();
            _tglHotkey.Size = new Size(S(48), S(24));
            _tglHotkey.Location = new Point(S(468), S(13));
            _tglHotkey.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _tglHotkey.CheckedChanged += delegate
            {
                if (_updatingUi) return;
                _config.HotkeyEnabled = _tglHotkey.Checked;
                _config.Save();
                UpdateTrayChecks();
                AppendLog("Chức năng 1 (Phím tắt): " + (_config.HotkeyEnabled ? "BẬT" : "TẮT"));
            };
            _card1.Controls.Add(_tglHotkey);

            Label lblC1Sub = new Label();
            lblC1Sub.Text = "Lưu → Duyệt → Xem phiếu → Ký số → OK → Đóng. Tự +1 phút khi gặp lỗi thời gian.";
            lblC1Sub.ForeColor = Color.FromArgb(100, 116, 139);
            lblC1Sub.Font = new Font("Segoe UI", 8.5F, FontStyle.Regular);
            lblC1Sub.AutoSize = true;
            lblC1Sub.Location = new Point(S(16), S(39));
            _card1.Controls.Add(lblC1Sub);

            Label lblMode = new Label();
            lblMode.Text = "Chế độ chạy:";
            lblMode.Font = new Font("Segoe UI", 9.25F, FontStyle.Regular);
            lblMode.ForeColor = Color.FromArgb(30, 41, 59);
            lblMode.AutoSize = true;
            lblMode.Location = new Point(S(18), S(68));
            _card1.Controls.Add(lblMode);

            _btnModeFast = new Button();
            _btnModeFast.Text = "» Fast (Ẩn pop-up, ký && in luôn)";
            _btnModeFast.Location = new Point(S(130), S(62));
            _btnModeFast.Size = new Size(S(210), S(30));
            _btnModeFast.FlatStyle = FlatStyle.Flat;
            _btnModeFast.Font = new Font("Segoe UI", 8.75F, FontStyle.Bold);
            _btnModeFast.Cursor = Cursors.Hand;
            _btnModeFast.Click += delegate
            {
                _config.FastMode = true;
                _config.Save();
                UpdateModeButtonsUi();
                UpdateTrayChecks();
                AppendLog("Đã chuyển sang chế độ FAST (Ẩn pop-up, ký & in luôn).");
            };
            _card1.Controls.Add(_btnModeFast);

            _btnModeClassic = new Button();
            _btnModeClassic.Text = "Classic (Hiện pop-up)";
            _btnModeClassic.Location = new Point(S(348), S(62));
            _btnModeClassic.Size = new Size(S(166), S(30));
            _btnModeClassic.FlatStyle = FlatStyle.Flat;
            _btnModeClassic.Font = new Font("Segoe UI", 8.75F, FontStyle.Bold);
            _btnModeClassic.Cursor = Cursors.Hand;
            _btnModeClassic.Click += delegate
            {
                _config.FastMode = false;
                _config.Save();
                UpdateModeButtonsUi();
                UpdateTrayChecks();
                AppendLog("Đã chuyển sang chế độ CLASSIC (Hiện pop-up xem phiếu).");
            };
            _card1.Controls.Add(_btnModeClassic);

            Label lblHk1 = new Label();
            lblHk1.Text = "Ký số và In:";
            lblHk1.Font = new Font("Segoe UI", 9.25F, FontStyle.Regular);
            lblHk1.ForeColor = Color.FromArgb(30, 41, 59);
            lblHk1.AutoSize = true;
            lblHk1.Location = new Point(S(18), S(117));
            _card1.Controls.Add(lblHk1);

            _hkSignPrint = new HotkeyBox();
            _hkSignPrint.Location = new Point(S(195), S(112));
            _hkSignPrint.Size = new Size(S(215), S(29));
            _hkSignPrint.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            _hkSignPrint.RecordingStateChanged += delegate(bool rec) { _hook.IsRecordingHotkey = rec; };
            _hkSignPrint.HotkeyChanged += delegate
            {
                if (_updatingUi) return;
                _config.HotkeySignPrintModifiers = (int)_hkSignPrint.HotkeyModifiers;
                _config.HotkeySignPrintKey = (int)_hkSignPrint.HotkeyKey;
                _config.Save();
                AppendLog("Đổi phím tắt Ký số và In → " + AppConfig.FormatHotkey(_hkSignPrint.HotkeyModifiers, _hkSignPrint.HotkeyKey));
            };
            _card1.Controls.Add(_hkSignPrint);

            Button btnReset1 = CreateSecondaryButton("Mặc định", S(422), S(111), S(92), S(30));
            btnReset1.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            btnReset1.Click += delegate { _hkSignPrint.SetHotkey(Keys.Control, Keys.D1, true); };
            _card1.Controls.Add(btnReset1);

            Label lblHk2 = new Label();
            lblHk2.Text = "Ký số (Không in):";
            lblHk2.Font = new Font("Segoe UI", 9.25F, FontStyle.Regular);
            lblHk2.ForeColor = Color.FromArgb(30, 41, 59);
            lblHk2.AutoSize = true;
            lblHk2.Location = new Point(S(18), S(159));
            _card1.Controls.Add(lblHk2);

            _hkSignOnly = new HotkeyBox();
            _hkSignOnly.Location = new Point(S(195), S(154));
            _hkSignOnly.Size = new Size(S(215), S(29));
            _hkSignOnly.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            _hkSignOnly.RecordingStateChanged += delegate(bool rec) { _hook.IsRecordingHotkey = rec; };
            _hkSignOnly.HotkeyChanged += delegate
            {
                if (_updatingUi) return;
                _config.HotkeySignOnlyModifiers = (int)_hkSignOnly.HotkeyModifiers;
                _config.HotkeySignOnlyKey = (int)_hkSignOnly.HotkeyKey;
                _config.Save();
                AppendLog("Đổi phím tắt Ký số (Không in) → " + AppConfig.FormatHotkey(_hkSignOnly.HotkeyModifiers, _hkSignOnly.HotkeyKey));
            };
            _card1.Controls.Add(_hkSignOnly);

            Button btnReset2 = CreateSecondaryButton("Mặc định", S(422), S(153), S(92), S(30));
            btnReset2.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            btnReset2.Click += delegate { _hkSignOnly.SetHotkey(Keys.Control, Keys.D2, true); };
            _card1.Controls.Add(btnReset2);

            Label lblHk3 = new Label();
            lblHk3.Text = "Ký số (Giữ pop-up):";
            lblHk3.Font = new Font("Segoe UI", 9.25F, FontStyle.Regular);
            lblHk3.ForeColor = Color.FromArgb(30, 41, 59);
            lblHk3.AutoSize = true;
            lblHk3.Location = new Point(S(18), S(201));
            _card1.Controls.Add(lblHk3);

            _hkSignKeepPopup = new HotkeyBox();
            _hkSignKeepPopup.Location = new Point(S(195), S(196));
            _hkSignKeepPopup.Size = new Size(S(215), S(29));
            _hkSignKeepPopup.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            _hkSignKeepPopup.RecordingStateChanged += delegate(bool rec) { _hook.IsRecordingHotkey = rec; };
            _hkSignKeepPopup.HotkeyChanged += delegate
            {
                if (_updatingUi) return;
                _config.HotkeySignKeepPopupModifiers = (int)_hkSignKeepPopup.HotkeyModifiers;
                _config.HotkeySignKeepPopupKey = (int)_hkSignKeepPopup.HotkeyKey;
                _config.Save();
                AppendLog("Đổi phím tắt Ký số (Giữ pop-up) → " + AppConfig.FormatHotkey(_hkSignKeepPopup.HotkeyModifiers, _hkSignKeepPopup.HotkeyKey));
            };
            _card1.Controls.Add(_hkSignKeepPopup);

            Button btnReset3 = CreateSecondaryButton("Mặc định", S(422), S(195), S(92), S(30));
            btnReset3.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            btnReset3.Click += delegate { _hkSignKeepPopup.SetHotkey(Keys.None, Keys.F3, true); };
            _card1.Controls.Add(btnReset3);

            Label lblHk3Note = new Label();
            lblHk3Note.Text = "Ký số (Giữ pop-up): luôn hiện pop-up mặc định của HIS (cả Fast & Classic), không tự đóng.";
            lblHk3Note.ForeColor = Color.FromArgb(16, 185, 129);
            lblHk3Note.Font = new Font("Segoe UI", 8.2F, FontStyle.Italic);
            lblHk3Note.AutoSize = true;
            lblHk3Note.Location = new Point(S(18), S(232));
            _card1.Controls.Add(lblHk3Note);

            Label lblAutoRet = new Label();
            lblAutoRet.Text = "Tự quay về Danh sách sau khi ký (không đóng ca vừa làm)";
            lblAutoRet.Font = new Font("Segoe UI", 9.0F, FontStyle.Bold);
            lblAutoRet.ForeColor = Color.FromArgb(30, 41, 59);
            lblAutoRet.AutoSize = true;
            lblAutoRet.Location = new Point(S(18), S(257));
            _card1.Controls.Add(lblAutoRet);

            _tglAutoReturnList = new ToggleSwitch();
            _tglAutoReturnList.Size = new Size(S(48), S(24));
            _tglAutoReturnList.Location = new Point(S(468), S(254));
            _tglAutoReturnList.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _tglAutoReturnList.CheckedChanged += delegate
            {
                if (_updatingUi) return;
                _config.AutoReturnToListEnabled = _tglAutoReturnList.Checked;
                _config.Save();
                UpdateTrayChecks();
                AppendLog("Tự quay về Danh sách sau khi ký: " + (_config.AutoReturnToListEnabled ? "BẬT" : "TẮT"));
            };
            _card1.Controls.Add(_tglAutoReturnList);

            // Card 2: Save Assist (Ctrl + S)
            _cardSaveAssist = CreateCard(S(16), S(314), S(532), S(70));
            _pnlContent.Controls.Add(_cardSaveAssist);

            Label lblSaTitle = new Label();
            lblSaTitle.Text = "2. Hỗ trợ Save thủ công (Ctrl + S)";
            lblSaTitle.Font = new Font("Segoe UI", 10.5F, FontStyle.Bold);
            lblSaTitle.ForeColor = Color.FromArgb(15, 23, 42);
            lblSaTitle.AutoSize = true;
            lblSaTitle.Location = new Point(S(16), S(14));
            _cardSaveAssist.Controls.Add(lblSaTitle);

            _tglSaveAssist = new ToggleSwitch();
            _tglSaveAssist.Size = new Size(S(48), S(24));
            _tglSaveAssist.Location = new Point(S(468), S(12));
            _tglSaveAssist.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _tglSaveAssist.CheckedChanged += delegate
            {
                if (_updatingUi) return;
                _config.SaveAssistEnabled = _tglSaveAssist.Checked;
                _config.Save();
                UpdateTrayChecks();
                AppendLog("Chức năng 2 (Hỗ trợ Save Ctrl + S): " + (_config.SaveAssistEnabled ? "BẬT" : "TẮT"));
            };
            _cardSaveAssist.Controls.Add(_tglSaveAssist);

            Label lblSaSub = new Label();
            lblSaSub.Text = "Khi nhấn Ctrl + S trên HIS gặp lỗi thời gian duyệt → tự cân chỉnh 1 bước và Lưu lại.";
            lblSaSub.ForeColor = Color.FromArgb(100, 116, 139);
            lblSaSub.Font = new Font("Segoe UI", 8.5F, FontStyle.Regular);
            lblSaSub.AutoSize = true;
            lblSaSub.Location = new Point(S(16), S(39));
            _cardSaveAssist.Controls.Add(lblSaSub);

            // Card 3: Auto-mark 'Nghi ngờ' from conclusion
            _cardAutoStatus = CreateCard(S(16), S(396), S(532), S(74));
            _pnlContent.Controls.Add(_cardAutoStatus);

            Label lblAsTitle = new Label();
            lblAsTitle.Text = "3. Tự động chọn 'Nghi ngờ' theo Kết luận";
            lblAsTitle.Font = new Font("Segoe UI", 10.5F, FontStyle.Bold);
            lblAsTitle.ForeColor = Color.FromArgb(15, 23, 42);
            lblAsTitle.AutoSize = true;
            lblAsTitle.Location = new Point(S(16), S(14));
            _cardAutoStatus.Controls.Add(lblAsTitle);

            _tglAutoAbnormalStatus = new ToggleSwitch();
            _tglAutoAbnormalStatus.Size = new Size(S(48), S(24));
            _tglAutoAbnormalStatus.Location = new Point(S(468), S(12));
            _tglAutoAbnormalStatus.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _tglAutoAbnormalStatus.CheckedChanged += delegate
            {
                if (_updatingUi) return;
                _config.AutoAbnormalStatusEnabled = _tglAutoAbnormalStatus.Checked;
                _config.Save();
                UpdateTrayChecks();
                AppendLog("Chức năng 3 (Tự chọn Nghi ngờ theo Kết luận): " + (_config.AutoAbnormalStatusEnabled ? "BẬT" : "TẮT"));
            };
            _cardAutoStatus.Controls.Add(_tglAutoAbnormalStatus);

            Label lblAsSub = new Label();
            lblAsSub.Text = "Nếu Kết luận không có 'bình thường' / 'chưa ghi nhận bất thường' → tự chuyển Nghi ngờ.";
            lblAsSub.ForeColor = Color.FromArgb(100, 116, 139);
            lblAsSub.Font = new Font("Segoe UI", 8.5F, FontStyle.Regular);
            lblAsSub.AutoSize = true;
            lblAsSub.Location = new Point(S(16), S(40));
            _cardAutoStatus.Controls.Add(lblAsSub);

            // Card 4: Default device (Ultrasound)
            _cardDevice = CreateCard(S(16), S(482), S(532), S(132));
            _pnlContent.Controls.Add(_cardDevice);

            Label lblC2Title = new Label();
            lblC2Title.Text = "4. Thiết lập mặc định Thiết bị (Siêu âm)";
            lblC2Title.Font = new Font("Segoe UI", 10.5F, FontStyle.Bold);
            lblC2Title.ForeColor = Color.FromArgb(15, 23, 42);
            lblC2Title.AutoSize = true;
            lblC2Title.Location = new Point(S(16), S(14));
            _cardDevice.Controls.Add(lblC2Title);

            _tglDevice = new ToggleSwitch();
            _tglDevice.Size = new Size(S(48), S(24));
            _tglDevice.Location = new Point(S(468), S(13));
            _tglDevice.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _tglDevice.CheckedChanged += delegate
            {
                if (_updatingUi) return;
                _config.DefaultDeviceEnabled = _tglDevice.Checked;
                _config.Save();
                UpdateTrayChecks();
                AppendLog("Chức năng 4 (Thiết bị mặc định): " + (_config.DefaultDeviceEnabled ? "BẬT" : "TẮT"));
            };
            _cardDevice.Controls.Add(_tglDevice);

            Label lblC2Sub = new Label();
            lblC2Sub.Text = "Chỉ chọn sẵn khi mở ca mới — không khóa, vẫn đổi lại máy khác trong HIS bình thường.";
            lblC2Sub.ForeColor = Color.FromArgb(100, 116, 139);
            lblC2Sub.Font = new Font("Segoe UI", 8.5F, FontStyle.Regular);
            lblC2Sub.AutoSize = true;
            lblC2Sub.Location = new Point(S(16), S(39));
            _cardDevice.Controls.Add(lblC2Sub);

            _cboDevices = new ComboBox();
            _cboDevices.DropDownStyle = ComboBoxStyle.DropDownList;
            _cboDevices.Font = new Font("Segoe UI", 9.25F, FontStyle.Regular);
            _cboDevices.Location = new Point(S(18), S(69));
            _cboDevices.Size = new Size(S(370), S(28));
            _cboDevices.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            _cboDevices.SelectedIndexChanged += delegate
            {
                if (_updatingUi) return;
                string sel = _cboDevices.SelectedItem != null ? _cboDevices.SelectedItem.ToString() : "";
                if (sel == "(Chưa chọn thiết bị mặc định)") sel = "";
                _config.SelectedDevice = sel;
                _config.Save();
                if (!string.IsNullOrEmpty(sel))
                    AppendLog("Thiết bị mặc định: " + sel);
                else
                    AppendLog("Đã bỏ chọn thiết bị mặc định.");
            };
            _cardDevice.Controls.Add(_cboDevices);

            _btnRefreshDevices = CreateSecondaryButton("Lấy lại từ HIS", S(398), S(68), S(116), S(29));
            _btnRefreshDevices.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _btnRefreshDevices.Click += delegate
            {
                _btnRefreshDevices.Enabled = false;
                _btnRefreshDevices.Text = "Đang lấy...";
                ThreadPool.QueueUserWorkItem(delegate
                {
                    List<string> list = new List<string>();
                    try { list = _engine.RefreshDevicesNow(); } catch { }
                    if (!IsDisposed && IsHandleCreated)
                    {
                        BeginInvoke(new Action(delegate
                        {
                            if (IsDisposed) return;
                            PopulateDeviceCombo(list);
                            _btnRefreshDevices.Text = "Lấy lại từ HIS";
                            _btnRefreshDevices.Enabled = true;
                            AppendLog(list.Count > 0
                                ? ("Đã cập nhật " + list.Count + " thiết bị từ eHospital.")
                                : "Chưa tìm thấy ô Thiết bị nào đang mở trên eHospital.");
                        }));
                    }
                });
            };
            _cardDevice.Controls.Add(_btnRefreshDevices);

            Label lblC2Note = new Label();
            lblC2Note.Text = "Áp dụng tự động cho tất cả cửa sổ eHospital đang mở cùng lúc.";
            lblC2Note.ForeColor = Color.FromArgb(16, 185, 129);
            lblC2Note.Font = new Font("Segoe UI", 8.2F, FontStyle.Italic);
            lblC2Note.AutoSize = true;
            lblC2Note.Location = new Point(S(18), S(105));
            _cardDevice.Controls.Add(lblC2Note);

            // Card 5: System & Log
            _cardSystem = CreateCard(S(16), S(626), S(532), S(144));
            _pnlContent.Controls.Add(_cardSystem);

            Label lblStartup = new Label();
            lblStartup.Text = "Khởi động cùng Windows (chạy ngầm ở khay hệ thống)";
            lblStartup.Font = new Font("Segoe UI", 9.25F, FontStyle.Bold);
            lblStartup.ForeColor = Color.FromArgb(30, 41, 59);
            lblStartup.AutoSize = true;
            lblStartup.Location = new Point(S(16), S(15));
            _cardSystem.Controls.Add(lblStartup);

            _tglStartup = new ToggleSwitch();
            _tglStartup.Size = new Size(S(48), S(24));
            _tglStartup.Location = new Point(S(468), S(12));
            _tglStartup.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _tglStartup.CheckedChanged += delegate
            {
                if (_updatingUi) return;
                _config.RunAtStartup = _tglStartup.Checked;
                StartupManager.SetStartup(_config.RunAtStartup, Application.ExecutablePath);
                _config.Save();
                UpdateTrayChecks();
                AppendLog("Khởi động cùng Windows: " + (_config.RunAtStartup ? "BẬT" : "TẮT"));
            };
            _cardSystem.Controls.Add(_tglStartup);

            _lstLog = new ListBox();
            _lstLog.Location = new Point(S(16), S(46));
            _lstLog.Size = new Size(S(498), S(84));
            _lstLog.IntegralHeight = false;
            _lstLog.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            _lstLog.Font = new Font("Consolas", 8.2F, FontStyle.Regular);
            _lstLog.BackColor = Color.FromArgb(248, 250, 252);
            _lstLog.ForeColor = Color.FromArgb(51, 65, 85);
            _lstLog.BorderStyle = BorderStyle.FixedSingle;
            _lstLog.HorizontalScrollbar = true;
            _cardSystem.Controls.Add(_lstLog);

            _pnlContent.SizeChanged += delegate { LayoutCards(); };
            LayoutCards();

            // ==================== TAB 2: QUICK HISTORY ====================
            _tabPageHistory = _quickHistory.BuildTabPanel(_dpiScale);
            _tabPageHistory.Visible = false;
            pnlTabHost.Controls.Add(_tabPageHistory);

            // ==================== TAB 3: STATS DASHBOARD ====================
            _tabPageStats = new Panel();
            _tabPageStats.Dock = DockStyle.Fill;
            _tabPageStats.BackColor = Color.FromArgb(241, 245, 249);
            _tabPageStats.Visible = false;
            _tabPageStats.Controls.Add(_statsPanel);
            pnlTabHost.Controls.Add(_tabPageStats);

            LayoutTabBar();

            _saveFeedbackTimer = new System.Windows.Forms.Timer();
            _saveFeedbackTimer.Interval = 1800;
            _saveFeedbackTimer.Tick += delegate
            {
                _saveFeedbackTimer.Stop();
                if (_btnSave != null && !_btnSave.IsDisposed)
                    _btnSave.Text = "Lưu cài đặt";
            };
        }

        private Button CreateTabButton(string text, int tabIndex)
        {
            Button b = new Button();
            b.Text = text;
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderSize = 0;
            b.Cursor = Cursors.Hand;
            b.Font = new Font("Segoe UI", 9.5F, FontStyle.Bold);
            b.Paint += delegate(object s, PaintEventArgs e)
            {
                bool active = (_selectedTab == tabIndex);
                if (active)
                {
                    Color accent = (tabIndex == 0)
                        ? Color.FromArgb(16, 185, 129)
                        : (tabIndex == 1 ? Color.FromArgb(3, 105, 161) : Color.FromArgb(79, 70, 229));
                    int barH = Math.Max(3, S(3));
                    using (SolidBrush br = new SolidBrush(accent))
                        e.Graphics.FillRectangle(br, 0, b.Height - barH, b.Width, barH);
                }
            };
            return b;
        }

        private void LayoutTabBar()
        {
            if (_pnlTabBar == null || _btnTabHotkey == null || _btnTabHistory == null || _btnTabStats == null)
                return;
            int w = _pnlTabBar.ClientSize.Width;
            int w1 = Math.Max(S(140), w / 3);
            int w2 = Math.Max(S(140), w / 3);
            int w3 = Math.Max(S(140), w - w1 - w2);
            int h = _pnlTabBar.Height - 1;
            _btnTabHotkey.SetBounds(0, 0, w1, h);
            _btnTabHistory.SetBounds(w1, 0, w2, h);
            _btnTabStats.SetBounds(w1 + w2, 0, w3, h);
        }

        private Size ClampSizeToCurrentMonitor(Size desired)
        {
            Rectangle wa = Screen.FromControl(this).WorkingArea;
            int w = Math.Max(MinimumSize.Width, Math.Min(desired.Width, wa.Width - S(16)));
            int h = Math.Max(MinimumSize.Height, Math.Min(desired.Height, wa.Height - S(16)));
            return new Size(w, h);
        }

        private void KeepBoundsInsideWorkingArea()
        {
            Rectangle wa = Screen.FromControl(this).WorkingArea;
            int x = Left;
            int y = Top;
            if (x + Width > wa.Right) x = Math.Max(wa.Left, wa.Right - Width);
            if (y + Height > wa.Bottom) y = Math.Max(wa.Top, wa.Bottom - Height);
            if (x < wa.Left) x = wa.Left;
            if (y < wa.Top) y = wa.Top;
            if (x != Left || y != Top)
                Location = new Point(x, y);
        }

        internal int SelectedTabIndex { get { return _selectedTab; } }

        internal void SelectTab(int index)
        {
            int nextTab = (index >= 0 && index <= 2) ? index : 0;
            bool leavingStats = (_selectedTab == 2 && nextTab != 2);
            bool enteringStats = (_selectedTab != 2 && nextTab == 2);

            if (IsHandleCreated && WindowState == FormWindowState.Normal)
            {
                if (enteringStats)
                {
                    _compactSize = Size;
                    Size = ClampSizeToCurrentMonitor(_statsSize);
                    KeepBoundsInsideWorkingArea();
                }
                else if (leavingStats)
                {
                    _statsSize = Size;
                    Size = ClampSizeToCurrentMonitor(_compactSize);
                    KeepBoundsInsideWorkingArea();
                }
            }

            _selectedTab = nextTab;
            ApplyTabChromeCompactness(_selectedTab == 2);
            if (_tabPageHotkey != null) _tabPageHotkey.Visible = (_selectedTab == 0);
            if (_tabPageHistory != null) _tabPageHistory.Visible = (_selectedTab == 1);
            if (_tabPageStats != null) _tabPageStats.Visible = (_selectedTab == 2);

            if (_btnTabHotkey != null)
            {
                _btnTabHotkey.BackColor = (_selectedTab == 0) ? Color.FromArgb(248, 250, 252) : Color.White;
                _btnTabHotkey.ForeColor = (_selectedTab == 0) ? Color.FromArgb(15, 23, 42) : Color.FromArgb(100, 116, 139);
                _btnTabHotkey.Invalidate();
            }
            if (_btnTabHistory != null)
            {
                _btnTabHistory.BackColor = (_selectedTab == 1) ? Color.FromArgb(248, 250, 252) : Color.White;
                _btnTabHistory.ForeColor = (_selectedTab == 1) ? Color.FromArgb(15, 23, 42) : Color.FromArgb(100, 116, 139);
                _btnTabHistory.Invalidate();
            }
            if (_btnTabStats != null)
            {
                _btnTabStats.BackColor = (_selectedTab == 2) ? Color.FromArgb(248, 250, 252) : Color.White;
                _btnTabStats.ForeColor = (_selectedTab == 2) ? Color.FromArgb(15, 23, 42) : Color.FromArgb(100, 116, 139);
                _btnTabStats.Invalidate();
            }

            if (_selectedTab == 0) LayoutCards();
            if (_statsPanel != null) _statsPanel.OnHostVisibilityOrBoundsChanged();
        }

        private void ApplyTabChromeCompactness(bool compactStats)
        {
            if (_pnlHeader == null || _lblTitle == null || _pnlTabBar == null || _pnlUpdateBar == null || _lblVersion == null)
                return;

            if (compactStats)
            {
                _pnlHeader.Height = S(38);
                _lblTitle.Font = _fontTitleCompact;
                _lblTitle.Location = new Point(S(14), S(9));
                _lblConnection.Location = new Point(_lblTitle.Left + _lblTitle.PreferredWidth + S(14), S(11));
                _lblMasterBadge.Location = new Point(_pnlHeader.ClientSize.Width - S(150), S(9));
                _tglMaster.Location = new Point(_pnlHeader.ClientSize.Width - S(60), S(7));

                _pnlTabBar.Height = S(32);

                _pnlUpdateBar.Height = S(30);
                _lblVersion.Location = new Point(S(14), S(6));
                int verRight = _lblVersion.Left + Math.Max(S(44), _lblVersion.PreferredWidth) + S(8);
                _lblUpdateStatus.Location = new Point(verRight, S(7));
                _btnCheckUpdate.Size = new Size(S(140), S(22));
                _btnCheckUpdate.Location = new Point(_pnlUpdateBar.ClientSize.Width - S(152), S(4));
                _lblUpdateStatus.Size = new Size(Math.Max(S(80), _btnCheckUpdate.Left - verRight - S(8)), S(18));
            }
            else
            {
                _pnlHeader.Height = S(72);
                _lblTitle.Font = _fontTitleNormal;
                _lblTitle.Location = new Point(S(18), S(11));
                _lblConnection.Location = new Point(S(19), S(41));
                _lblMasterBadge.Location = new Point(_pnlHeader.ClientSize.Width - S(156), S(26));
                _tglMaster.Location = new Point(_pnlHeader.ClientSize.Width - S(64), S(24));

                _pnlTabBar.Height = S(42);

                _pnlUpdateBar.Height = S(40);
                _lblVersion.Location = new Point(S(16), S(11));
                int verRight = _lblVersion.Left + Math.Max(S(44), _lblVersion.PreferredWidth) + S(8);
                _lblUpdateStatus.Location = new Point(verRight, S(12));
                _btnCheckUpdate.Size = new Size(S(146), S(28));
                _btnCheckUpdate.Location = new Point(_pnlUpdateBar.ClientSize.Width - S(162), S(6));
                _lblUpdateStatus.Size = new Size(Math.Max(S(80), _btnCheckUpdate.Left - verRight - S(8)), S(18));
            }

            LayoutTabBar();
        }

        private void LayoutCards()
        {
            if (_pnlContent == null || _pnlContent.IsDisposed ||
                _card1 == null || _cardSaveAssist == null || _cardAutoStatus == null ||
                _cardDevice == null || _cardSystem == null)
            {
                return;
            }

            int margin = S(16);
            int availW = _pnlContent.ClientSize.Width;
            int cardW = Math.Max(S(488), availW - margin * 2);
            int scrollX = _pnlContent.AutoScrollPosition.X;
            int scrollY = _pnlContent.AutoScrollPosition.Y;
            int cardSystemH = Math.Max(S(144), _pnlContent.ClientSize.Height - S(626) - S(14));

            _pnlContent.SuspendLayout();
            try
            {
                _card1.SetBounds(margin + scrollX, S(14) + scrollY, cardW, S(288));
                _cardSaveAssist.SetBounds(margin + scrollX, S(314) + scrollY, cardW, S(70));
                _cardAutoStatus.SetBounds(margin + scrollX, S(396) + scrollY, cardW, S(74));
                _cardDevice.SetBounds(margin + scrollX, S(482) + scrollY, cardW, S(132));
                _cardSystem.SetBounds(margin + scrollX, S(626) + scrollY, cardW, cardSystemH);

                if (_btnModeFast != null && _btnModeClassic != null)
                {
                    int modeAvail = cardW - S(130) - S(18) - S(8);
                    if (modeAvail > S(200))
                    {
                        int fastW = (int)(modeAvail * 0.545);
                        int classicW = modeAvail - fastW;
                        _btnModeFast.SetBounds(S(130), S(62), fastW, S(30));
                        _btnModeClassic.SetBounds(S(130) + fastW + S(8), S(62), classicW, S(30));
                    }
                }
            }
            finally
            {
                _pnlContent.ResumeLayout(true);
            }
        }

        private void SaveAllSettingsFromUi()
        {
            _config.MasterEnabled = _tglMaster.Checked;
            _config.HotkeyEnabled = _tglHotkey.Checked;
            _config.HotkeySignPrintModifiers = (int)_hkSignPrint.HotkeyModifiers;
            _config.HotkeySignPrintKey = (int)_hkSignPrint.HotkeyKey;
            _config.HotkeySignOnlyModifiers = (int)_hkSignOnly.HotkeyModifiers;
            _config.HotkeySignOnlyKey = (int)_hkSignOnly.HotkeyKey;
            _config.HotkeySignKeepPopupModifiers = (int)_hkSignKeepPopup.HotkeyModifiers;
            _config.HotkeySignKeepPopupKey = (int)_hkSignKeepPopup.HotkeyKey;
            _config.SaveAssistEnabled = _tglSaveAssist.Checked;
            _config.AutoReturnToListEnabled = _tglAutoReturnList.Checked;
            _config.AutoAbnormalStatusEnabled = _tglAutoAbnormalStatus.Checked;
            _config.DefaultDeviceEnabled = _tglDevice.Checked;

            string sel = _cboDevices.SelectedItem != null ? _cboDevices.SelectedItem.ToString() : "";
            if (sel == "(Chưa chọn thiết bị mặc định)") sel = "";
            _config.SelectedDevice = sel;

            _config.RunAtStartup = _tglStartup.Checked;
            StartupManager.SetStartup(_config.RunAtStartup, Application.ExecutablePath);
            _config.Save();

            if (_quickHistory != null) _quickHistory.OnMasterEnabledChanged(_config.MasterEnabled);
            if (_statsPanel != null) _statsPanel.OnMasterEnabledChanged(_config.MasterEnabled);
            UpdateTrayAppearance();
            AppendLog("Đã lưu toàn bộ cài đặt phím tắt vào config.json.");
            ThreadPool.QueueUserWorkItem(delegate
            {
                try { _engine.PollDefaultDeviceAcrossWindows(); } catch { }
            });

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

        private ContextMenuStrip BuildTrayMenu()
        {
            ContextMenuStrip menu = new ContextMenuStrip();

            ToolStripMenuItem miOpen = new ToolStripMenuItem("Mở bảng điều khiển");
            miOpen.Font = new Font(menu.Font, FontStyle.Bold);
            miOpen.Click += delegate { RestoreFromTray(); };
            menu.Items.Add(miOpen);

            menu.Items.Add(new ToolStripSeparator());

            _miMaster = new ToolStripMenuItem("Bật phần mềm");
            _miMaster.Click += delegate
            {
                _config.MasterEnabled = !_config.MasterEnabled;
                _config.Save();
                if (_quickHistory != null) _quickHistory.OnMasterEnabledChanged(_config.MasterEnabled);
                if (_statsPanel != null) _statsPanel.OnMasterEnabledChanged(_config.MasterEnabled);
                SyncUiFromConfig();
                UpdateTrayAppearance();
                AppendLog(_config.MasterEnabled ? "[Tray] Đã BẬT phần mềm." : "[Tray] Đã TẮT tạm phần mềm.");
            };
            menu.Items.Add(_miMaster);

            _miHotkey = new ToolStripMenuItem("Chức năng 1: Phím tắt Duyệt && Ký số");
            _miHotkey.Click += delegate
            {
                _config.HotkeyEnabled = !_config.HotkeyEnabled;
                _config.Save();
                SyncUiFromConfig();
                UpdateTrayChecks();
                AppendLog("[Tray] Phím tắt: " + (_config.HotkeyEnabled ? "BẬT" : "TẮT"));
            };
            menu.Items.Add(_miHotkey);

            _miFastMode = new ToolStripMenuItem("Chế độ Fast (Ẩn pop-up khi ký && in)");
            _miFastMode.Click += delegate
            {
                _config.FastMode = !_config.FastMode;
                _config.Save();
                SyncUiFromConfig();
                UpdateTrayChecks();
                AppendLog(_config.FastMode ? "[Tray] Chế độ: FAST (Ẩn pop-up)" : "[Tray] Chế độ: CLASSIC (Hiện pop-up)");
            };
            menu.Items.Add(_miFastMode);

            _miAutoReturnList = new ToolStripMenuItem("Tự quay về Danh sách sau khi ký");
            _miAutoReturnList.Click += delegate
            {
                _config.AutoReturnToListEnabled = !_config.AutoReturnToListEnabled;
                _config.Save();
                SyncUiFromConfig();
                UpdateTrayChecks();
                AppendLog("[Tray] Tự quay về Danh sách: " + (_config.AutoReturnToListEnabled ? "BẬT" : "TẮT"));
            };
            menu.Items.Add(_miAutoReturnList);

            _miSaveAssist = new ToolStripMenuItem("Chức năng 2: Hỗ trợ Save (Ctrl + S)");
            _miSaveAssist.Click += delegate
            {
                _config.SaveAssistEnabled = !_config.SaveAssistEnabled;
                _config.Save();
                SyncUiFromConfig();
                UpdateTrayChecks();
                AppendLog("[Tray] Hỗ trợ Save (Ctrl + S): " + (_config.SaveAssistEnabled ? "BẬT" : "TẮT"));
            };
            menu.Items.Add(_miSaveAssist);

            _miAutoAbnormalStatus = new ToolStripMenuItem("Chức năng 3: Tự chọn Nghi ngờ theo Kết luận");
            _miAutoAbnormalStatus.Click += delegate
            {
                _config.AutoAbnormalStatusEnabled = !_config.AutoAbnormalStatusEnabled;
                _config.Save();
                SyncUiFromConfig();
                UpdateTrayChecks();
                AppendLog("[Tray] Tự chọn Nghi ngờ: " + (_config.AutoAbnormalStatusEnabled ? "BẬT" : "TẮT"));
            };
            menu.Items.Add(_miAutoAbnormalStatus);

            _miDevice = new ToolStripMenuItem("Chức năng 4: Thiết bị mặc định (Siêu âm)");
            _miDevice.Click += delegate
            {
                _config.DefaultDeviceEnabled = !_config.DefaultDeviceEnabled;
                _config.Save();
                SyncUiFromConfig();
                UpdateTrayChecks();
                AppendLog("[Tray] Thiết bị mặc định: " + (_config.DefaultDeviceEnabled ? "BẬT" : "TẮT"));
            };
            menu.Items.Add(_miDevice);

            // Submenu: Hiển thị bệnh sử -> Luôn mở / Đóng / Tắt
            _miHistoryMenu = new ToolStripMenuItem("Hiển thị bệnh sử");

            _miHistoryAlwaysOpen = new ToolStripMenuItem("● Luôn mở");
            _miHistoryAlwaysOpen.Click += delegate
            {
                if (_quickHistory != null) _quickHistory.SetDisplayMode(HisQuickHistory.HistoryDisplayMode.AlwaysOpen);
            };
            _miHistoryCollapsed = new ToolStripMenuItem("◐ Đóng");
            _miHistoryCollapsed.Click += delegate
            {
                if (_quickHistory != null) _quickHistory.SetDisplayMode(HisQuickHistory.HistoryDisplayMode.Collapsed);
            };
            _miHistoryOff = new ToolStripMenuItem("✕ Tắt");
            _miHistoryOff.Click += delegate
            {
                if (_quickHistory != null) _quickHistory.SetDisplayMode(HisQuickHistory.HistoryDisplayMode.Off);
            };

            _miHistoryMenu.DropDownItems.Add(_miHistoryAlwaysOpen);
            _miHistoryMenu.DropDownItems.Add(_miHistoryCollapsed);
            _miHistoryMenu.DropDownItems.Add(_miHistoryOff);
            menu.Items.Add(_miHistoryMenu);

            _miOpenStats = new ToolStripMenuItem("Mở Thống kê ca duyệt (RIS00B0300302)");
            _miOpenStats.Click += delegate
            {
                RestoreFromTray();
                SelectTab(2);
            };
            menu.Items.Add(_miOpenStats);

            _miShowStatsFloating = new ToolStripMenuItem("Hiện nút \"Thống kê\" trên RIS03");
            _miShowStatsFloating.Checked = (_statsPanel != null && _statsPanel.ShowFloatingButton);
            _miShowStatsFloating.Click += delegate
            {
                if (_statsPanel != null) _statsPanel.ToggleShowFloatingButton();
            };
            menu.Items.Add(_miShowStatsFloating);

            _miCheckUpdate = new ToolStripMenuItem("Kiểm tra cập nhật (v" + AutoUpdateManager.CurrentVersionString + ")");
            _fontTrayUpdateRegular = new Font(_miCheckUpdate.Font, FontStyle.Regular);
            _fontTrayUpdateBold = new Font(_miCheckUpdate.Font, FontStyle.Bold);
            _miCheckUpdate.Click += delegate { OnUpdateActionClicked(true); };
            menu.Items.Add(_miCheckUpdate);

            _miStartup = new ToolStripMenuItem("Khởi động cùng Windows");
            _miStartup.Click += delegate
            {
                _config.RunAtStartup = !_config.RunAtStartup;
                StartupManager.SetStartup(_config.RunAtStartup, Application.ExecutablePath);
                _config.Save();
                SyncUiFromConfig();
                UpdateTrayChecks();
                AppendLog("[Tray] Khởi động cùng Windows: " + (_config.RunAtStartup ? "BẬT" : "TẮT"));
            };
            menu.Items.Add(_miStartup);

            menu.Items.Add(new ToolStripSeparator());

            ToolStripMenuItem miExit = new ToolStripMenuItem("Thoát chạy ngầm");
            miExit.Click += delegate
            {
                if (_engine != null && _engine.IsAnyWorkflowRunning())
                {
                    int now = Environment.TickCount;
                    if (_lastExitWarnTick == 0 || unchecked(now - _lastExitWarnTick) > 5000)
                    {
                        _lastExitWarnTick = now;
                        AppendLog("Đang chạy thao tác Duyệt/Ký số — đợi xong hoặc bấm Thoát lần nữa trong 5 giây để buộc thoát.");
                        if (_trayIcon != null && _trayIcon.Visible)
                        {
                            try
                            {
                                _trayIcon.ShowBalloonTip(
                                    3500,
                                    "Đang xử lý Duyệt/Ký số",
                                    "Vui lòng đợi xong rồi thoát, hoặc bấm Thoát lần nữa trong 5 giây để buộc thoát.",
                                    ToolTipIcon.Warning);
                            }
                            catch { }
                        }
                        return;
                    }
                }
                _isExiting = true;
                _pollRunning = false;
                try { _pollStopEvent.Set(); } catch { }
                if (_pollThread != null && _pollThread != Thread.CurrentThread)
                {
                    try { _pollThread.Join(300); } catch { }
                }
                if (_updater != null) _updater.Stop();
                if (_quickHistory != null) _quickHistory.Dispose();
                if (_statsPanel != null) _statsPanel.Shutdown();
                WindowCloakManager.UninstallHook();
                Win32Interop.CleanupRemoteBuffers();
                HisQuickHistory.Win32Helper.CleanupRemoteBuffers();
                HisStats.Win32Helper.CleanupRemoteBuffers();
                _hook.Dispose();
                _trayIcon.Visible = false;
                Application.Exit();
            };
            menu.Items.Add(miExit);

            return menu;
        }

        private void SyncUiFromConfig()
        {
            _updatingUi = true;
            try
            {
                _tglMaster.Checked = _config.MasterEnabled;
                _tglHotkey.Checked = _config.HotkeyEnabled;
                _hkSignPrint.SetHotkey((Keys)_config.HotkeySignPrintModifiers, (Keys)_config.HotkeySignPrintKey, false);
                _hkSignOnly.SetHotkey((Keys)_config.HotkeySignOnlyModifiers, (Keys)_config.HotkeySignOnlyKey, false);
                _hkSignKeepPopup.SetHotkey((Keys)_config.HotkeySignKeepPopupModifiers, (Keys)_config.HotkeySignKeepPopupKey, false);
                _tglSaveAssist.Checked = _config.SaveAssistEnabled;
                _tglAutoReturnList.Checked = _config.AutoReturnToListEnabled;
                _tglAutoAbnormalStatus.Checked = _config.AutoAbnormalStatusEnabled;
                _tglDevice.Checked = _config.DefaultDeviceEnabled;
                _tglStartup.Checked = _config.RunAtStartup;
                UpdateModeButtonsUi();
                UpdateTrayChecks();
            }
            finally
            {
                _updatingUi = false;
            }
        }

        private void UpdateModeButtonsUi()
        {
            if (_btnModeFast == null || _btnModeClassic == null) return;
            if (_config.FastMode)
            {
                _btnModeFast.BackColor = Color.FromArgb(16, 185, 129);
                _btnModeFast.ForeColor = Color.White;
                _btnModeFast.FlatAppearance.BorderSize = 0;

                _btnModeClassic.BackColor = Color.FromArgb(241, 245, 249);
                _btnModeClassic.ForeColor = Color.FromArgb(71, 85, 105);
                _btnModeClassic.FlatAppearance.BorderSize = 1;
                _btnModeClassic.FlatAppearance.BorderColor = Color.FromArgb(203, 213, 225);
            }
            else
            {
                _btnModeClassic.BackColor = Color.FromArgb(30, 41, 59);
                _btnModeClassic.ForeColor = Color.White;
                _btnModeClassic.FlatAppearance.BorderSize = 0;

                _btnModeFast.BackColor = Color.FromArgb(241, 245, 249);
                _btnModeFast.ForeColor = Color.FromArgb(71, 85, 105);
                _btnModeFast.FlatAppearance.BorderSize = 1;
                _btnModeFast.FlatAppearance.BorderColor = Color.FromArgb(203, 213, 225);
            }
        }

        private void UpdateTrayChecks()
        {
            if (_miMaster != null)
            {
                _miMaster.Checked = _config.MasterEnabled;
                _miMaster.Text = _config.MasterEnabled ? "Bật phần mềm (Đang BẬT)" : "Bật phần mềm (Đang TẮT)";
            }
            if (_miHotkey != null) _miHotkey.Checked = _config.HotkeyEnabled;
            if (_miFastMode != null) _miFastMode.Checked = _config.FastMode;
            if (_miSaveAssist != null) _miSaveAssist.Checked = _config.SaveAssistEnabled;
            if (_miAutoReturnList != null) _miAutoReturnList.Checked = _config.AutoReturnToListEnabled;
            if (_miAutoAbnormalStatus != null) _miAutoAbnormalStatus.Checked = _config.AutoAbnormalStatusEnabled;
            if (_miDevice != null) _miDevice.Checked = _config.DefaultDeviceEnabled;
            if (_miStartup != null) _miStartup.Checked = _config.RunAtStartup;
            if (_miShowStatsFloating != null && _statsPanel != null)
                _miShowStatsFloating.Checked = _statsPanel.ShowFloatingButton;

            if (_quickHistory != null && _miHistoryMenu != null)
            {
                HisQuickHistory.HistoryDisplayMode hm = _quickHistory.DisplayMode;
                if (_miHistoryAlwaysOpen != null) _miHistoryAlwaysOpen.Checked = (hm == HisQuickHistory.HistoryDisplayMode.AlwaysOpen);
                if (_miHistoryCollapsed != null) _miHistoryCollapsed.Checked = (hm == HisQuickHistory.HistoryDisplayMode.Collapsed);
                if (_miHistoryOff != null) _miHistoryOff.Checked = (hm == HisQuickHistory.HistoryDisplayMode.Off);
            }
        }

        private void UpdateTrayAppearance()
        {
            Icon oldIcon = Icon;
            Icon newIcon = CreateAppIcon(_config.MasterEnabled);
            Icon = newIcon;
            if (_trayIcon != null)
            {
                Icon oldTray = _trayIcon.Icon;
                _trayIcon.Icon = CreateAppIcon(_config.MasterEnabled);
                _trayIcon.Text = _config.MasterEnabled
                    ? "HIS Hotkey & Bệnh sử (Đang BẬT)"
                    : "HIS Hotkey & Bệnh sử (Đang TẮT)";
                if (oldTray != null) oldTray.Dispose();
            }
            if (oldIcon != null) oldIcon.Dispose();

            if (_lblMasterBadge != null)
            {
                _lblMasterBadge.Text = _config.MasterEnabled ? "ĐANG BẬT" : "ĐANG TẮT";
                _lblMasterBadge.ForeColor = _config.MasterEnabled
                    ? Color.FromArgb(16, 185, 129)
                    : Color.FromArgb(148, 163, 184);
            }
            UpdateTrayChecks();
        }

        private void PopulateDeviceCombo(List<string> devices)
        {
            _updatingUi = true;
            try
            {
                _cboDevices.Items.Clear();
                _cboDevices.Items.Add("(Chưa chọn thiết bị mặc định)");
                int selectedIdx = 0;
                if (devices != null)
                {
                    for (int i = 0; i < devices.Count; i++)
                    {
                        _cboDevices.Items.Add(devices[i]);
                        if (!string.IsNullOrEmpty(_config.SelectedDevice) &&
                            string.Equals(devices[i], _config.SelectedDevice, StringComparison.OrdinalIgnoreCase))
                        {
                            selectedIdx = i + 1;
                        }
                    }
                }
                if (!string.IsNullOrEmpty(_config.SelectedDevice) && selectedIdx == 0)
                {
                    _cboDevices.Items.Add(_config.SelectedDevice);
                    selectedIdx = _cboDevices.Items.Count - 1;
                }
                _cboDevices.SelectedIndex = selectedIdx;
            }
            finally
            {
                _updatingUi = false;
            }
        }

        private void OnUpdateActionClicked(bool fromTray)
        {
            if (_updater == null) return;
            PendingUpdateMetadata staged = _updater.StagedUpdate;
            if (staged != null)
            {
                RequestRestartToApplyUpdate(fromTray && !Visible);
                return;
            }
            if (_btnCheckUpdate != null && !_btnCheckUpdate.IsDisposed)
            {
                _btnCheckUpdate.Enabled = false;
                _btnCheckUpdate.Text = "Đang kiểm tra...";
            }
            if (_lblUpdateStatus != null && !_lblUpdateStatus.IsDisposed)
            {
                _lblUpdateStatus.Text = "• Đang kiểm tra phiên bản mới...";
                _lblUpdateStatus.ForeColor = Color.FromArgb(3, 105, 161);
            }
            _updater.CheckNowAsync(true);
        }

        private void RequestRestartToApplyUpdate(bool relaunchMinimized)
        {
            if (_engine != null && _engine.IsAnyWorkflowRunning())
            {
                AppendLog("Đang chạy thao tác Duyệt/Ký số — vui lòng đợi xong rồi bấm Cập nhật ngay.");
                return;
            }
            AutoUpdateManager.RestartRequestedForUpdate = true;
            AutoUpdateManager.RestartArgs = relaunchMinimized ? new string[] { "--minimized" } : null;
            _isExiting = true;
            _pollRunning = false;
            try { _pollStopEvent.Set(); } catch { }
            if (_pollThread != null && _pollThread != Thread.CurrentThread)
            {
                try { _pollThread.Join(300); } catch { }
            }
            if (_updater != null) _updater.Stop();
            if (_quickHistory != null) _quickHistory.Dispose();
            if (_statsPanel != null) _statsPanel.Shutdown();
            WindowCloakManager.UninstallHook();
            Win32Interop.CleanupRemoteBuffers();
            HisQuickHistory.Win32Helper.CleanupRemoteBuffers();
            HisStats.Win32Helper.CleanupRemoteBuffers();
            _hook.Dispose();
            if (_trayIcon != null) _trayIcon.Visible = false;
            Application.Exit();
        }

        private void SyncUpdateUi()
        {
            if (_updater == null || IsDisposed) return;
            PendingUpdateMetadata staged = _updater.StagedUpdate;
            if (staged != null)
            {
                if (_lblUpdateStatus != null && !_lblUpdateStatus.IsDisposed)
                {
                    _lblUpdateStatus.Text = "• Đã tải sẵn v" + staged.version + " — mở lại app để áp dụng";
                    _lblUpdateStatus.ForeColor = Color.FromArgb(5, 150, 105);
                }
                if (_btnCheckUpdate != null && !_btnCheckUpdate.IsDisposed)
                {
                    _btnCheckUpdate.Enabled = true;
                    _btnCheckUpdate.Text = "Cập nhật ngay (v" + staged.version + ")";
                    _btnCheckUpdate.BackColor = Color.FromArgb(16, 185, 129);
                    _btnCheckUpdate.ForeColor = Color.White;
                    _btnCheckUpdate.FlatAppearance.BorderColor = Color.FromArgb(16, 185, 129);
                    if (_fontUpdateBold != null) _btnCheckUpdate.Font = _fontUpdateBold;
                }
                if (_miCheckUpdate != null)
                {
                    _miCheckUpdate.Text = "● Cập nhật ngay (v" + staged.version + ")";
                    if (_fontTrayUpdateBold != null) _miCheckUpdate.Font = _fontTrayUpdateBold;
                }
            }
            else
            {
                if (_btnCheckUpdate != null && !_btnCheckUpdate.IsDisposed)
                {
                    _btnCheckUpdate.Enabled = true;
                    _btnCheckUpdate.Text = "Kiểm tra cập nhật";
                    _btnCheckUpdate.BackColor = Color.FromArgb(248, 250, 252);
                    _btnCheckUpdate.ForeColor = Color.FromArgb(30, 41, 59);
                    _btnCheckUpdate.FlatAppearance.BorderColor = Color.FromArgb(203, 213, 225);
                    if (_fontUpdateRegular != null) _btnCheckUpdate.Font = _fontUpdateRegular;
                }
                if (_miCheckUpdate != null)
                {
                    _miCheckUpdate.Text = "Kiểm tra cập nhật (v" + AutoUpdateManager.CurrentVersionString + ")";
                    if (_fontTrayUpdateRegular != null) _miCheckUpdate.Font = _fontTrayUpdateRegular;
                }
            }
        }

        private void OnUpdateStaged(PendingUpdateMetadata meta)
        {
            if (IsDisposed || !IsHandleCreated) return;
            if (InvokeRequired)
            {
                try { BeginInvoke(new Action<PendingUpdateMetadata>(OnUpdateStaged), meta); } catch { }
                return;
            }
            SyncUpdateUi();
            if (_trayIcon != null && _trayIcon.Visible && meta != null)
            {
                try
                {
                    _trayIcon.ShowBalloonTip(
                        5000,
                        "Đã tải sẵn bản cập nhật v" + meta.version,
                        "Bản mới sẽ tự áp dụng khi bạn mở lại phần mềm, hoặc click phải icon khay hệ thống chọn 'Cập nhật ngay'.",
                        ToolTipIcon.Info);
                }
                catch { }
            }
        }

        private void OnUpdateCheckCompleted(UpdateCheckResult res)
        {
            if (IsDisposed || !IsHandleCreated) return;
            if (InvokeRequired)
            {
                try { BeginInvoke(new Action<UpdateCheckResult>(OnUpdateCheckCompleted), res); } catch { }
                return;
            }
            SyncUpdateUi();
            if (res == null) return;
            if (!res.StagedReady && _lblUpdateStatus != null && !_lblUpdateStatus.IsDisposed && !string.IsNullOrEmpty(res.Message))
            {
                _lblUpdateStatus.Text = "• " + res.Message;
                _lblUpdateStatus.ForeColor = res.Success ? Color.FromArgb(100, 116, 139) : Color.FromArgb(220, 38, 38);
            }
        }

        private void OnEngineLog(string message)
        {
            if (IsDisposed || !IsHandleCreated) return;
            if (InvokeRequired)
            {
                try { BeginInvoke(new Action<string>(OnEngineLog), message); } catch { }
                return;
            }
            AppendLog(message);
        }

        private void AppendLog(string message)
        {
            if (_lstLog == null || _lstLog.IsDisposed) return;
            string line = "[" + DateTime.Now.ToString("HH:mm:ss") + "] " + message;
            _lstLog.Items.Add(line);
            while (_lstLog.Items.Count > 200)
                _lstLog.Items.RemoveAt(0);
            _lstLog.TopIndex = _lstLog.Items.Count - 1;
        }

        private void OnEngineError(string title, string detail)
        {
            ShowEngineAlert(title, detail, ModernAlertKind.Error);
        }

        private void OnEngineWarning(string title, string detail)
        {
            ShowEngineAlert(title, detail, ModernAlertKind.Warning);
        }

        private void ShowEngineAlert(string title, string detail, ModernAlertKind kind)
        {
            ToolTipIcon icon = (kind == ModernAlertKind.Warning)
                ? ToolTipIcon.Warning
                : (kind == ModernAlertKind.Info ? ToolTipIcon.Info : ToolTipIcon.Error);
            if (!IsDisposed && IsHandleCreated)
            {
                try
                {
                    BeginInvoke(new Action(delegate
                    {
                        if (_trayIcon != null && _trayIcon.Visible && !IsDisposed)
                        {
                            try { _trayIcon.ShowBalloonTip(5000, title, detail, icon); } catch { }
                        }
                    }));
                }
                catch { }
            }

            if (Interlocked.CompareExchange(ref _errorAlertOpen, 1, 0) == 0)
            {
                ModernAlertDialog.ShowPriorityAsync(title, detail, kind, delegate
                {
                    Interlocked.Exchange(ref _errorAlertOpen, 0);
                });
            }
        }

        private void OnDevicesDiscovered(List<string> devices)
        {
            if (IsDisposed || !IsHandleCreated) return;
            if (InvokeRequired)
            {
                try { BeginInvoke(new Action<List<string>>(OnDevicesDiscovered), devices); } catch { }
                return;
            }
            PopulateDeviceCombo(devices);
            AppendLog("Đã tự động lấy " + devices.Count + " thiết bị từ eHospital.");
        }

        private void OnConnectedWindowCountChanged(int count)
        {
            if (IsDisposed || !IsHandleCreated) return;
            if (InvokeRequired)
            {
                try { BeginInvoke(new Action<int>(OnConnectedWindowCountChanged), count); } catch { }
                return;
            }
            if (count > 0)
            {
                _lblConnection.Text = "● Đang kết nối: " + count + " cửa sổ eHospital";
                _lblConnection.ForeColor = Color.FromArgb(52, 211, 153);
            }
            else
            {
                _lblConnection.Text = "○ Đang chờ mở eHospital...";
                _lblConnection.ForeColor = Color.FromArgb(148, 163, 184);
            }
        }

        internal void RestoreFromTray()
        {
            Show();
            if (WindowState == FormWindowState.Minimized)
                WindowState = FormWindowState.Normal;
            Activate();
            BringToFront();
            if (_statsPanel != null) _statsPanel.OnHostVisibilityOrBoundsChanged();
        }

        internal void SuppressTrayHintForTest()
        {
            _shownTrayHint = true;
        }

        internal void MarkExitingForTest()
        {
            _isExiting = true;
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == (int)Win32Interop.WM_SHOW_EXISTING_INSTANCE)
            {
                RestoreFromTray();
                AppendLog("Phát hiện mở trùng ứng dụng → Đã mở lại cửa sổ đang chạy.");
                return;
            }
            base.WndProc(ref m);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!_isExiting && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                Hide();
                if (IsHandleCreated && Win32Interop.IsWindowVisible(Handle))
                    HisQuickHistory.Win32Helper.ShowWindow(Handle, HisQuickHistory.Win32Helper.SW_HIDE);
                if (_statsPanel != null) _statsPanel.OnHostVisibilityOrBoundsChanged();
                if (!_shownTrayHint && _trayIcon != null)
                {
                    _shownTrayHint = true;
                    _trayIcon.ShowBalloonTip(2500, "HIS Hotkey đang chạy ngầm", "Click phải vào biểu tượng ở khay hệ thống để bật/tắt hoặc thoát hẳn.", ToolTipIcon.Info);
                }
                return;
            }
            base.OnFormClosing(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _pollRunning = false;
                try { _pollStopEvent.Set(); } catch { }
                if (_pollThread != null && _pollThread != Thread.CurrentThread)
                {
                    try { _pollThread.Join(300); } catch { }
                }
                try { _pollStopEvent.Dispose(); } catch { }
                if (_updater != null) _updater.Dispose();
                if (_quickHistory != null) _quickHistory.Dispose();
                if (_statsPanel != null)
                {
                    _statsPanel.Shutdown();
                    _statsPanel.Dispose();
                }
                WindowCloakManager.UninstallHook();
                Win32Interop.CleanupRemoteBuffers();
                HisQuickHistory.Win32Helper.CleanupRemoteBuffers();
                HisStats.Win32Helper.CleanupRemoteBuffers();
                if (_hook != null) _hook.Dispose();
                if (_saveFeedbackTimer != null)
                {
                    _saveFeedbackTimer.Stop();
                    _saveFeedbackTimer.Dispose();
                }
                if (_trayIcon != null)
                {
                    _trayIcon.Visible = false;
                    if (_trayIcon.Icon != null)
                    {
                        try { _trayIcon.Icon.Dispose(); } catch { }
                    }
                    _trayIcon.Dispose();
                }
                if (_trayMenu != null) _trayMenu.Dispose();
                if (_fontUpdateRegular != null) { try { _fontUpdateRegular.Dispose(); } catch { } }
                if (_fontUpdateBold != null) { try { _fontUpdateBold.Dispose(); } catch { } }
                if (_fontTrayUpdateRegular != null) { try { _fontTrayUpdateRegular.Dispose(); } catch { } }
                if (_fontTrayUpdateBold != null) { try { _fontTrayUpdateBold.Dispose(); } catch { } }
                if (_fontTitleNormal != null) { try { _fontTitleNormal.Dispose(); } catch { } }
                if (_fontTitleCompact != null) { try { _fontTitleCompact.Dispose(); } catch { } }
                Icon oldFormIcon = Icon;
                if (oldFormIcon != null)
                {
                    try { Icon = null; } catch { }
                    try { oldFormIcon.Dispose(); } catch { }
                }
            }
            base.Dispose(disposing);
        }

        private static Panel CreateCard(int x, int y, int width, int height)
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

        private static Button CreateSecondaryButton(string text, int x, int y, int width, int height)
        {
            Button b = new Button();
            b.Text = text;
            b.Location = new Point(x, y);
            b.Size = new Size(width, height);
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderColor = Color.FromArgb(203, 213, 225);
            b.BackColor = Color.FromArgb(248, 250, 252);
            b.ForeColor = Color.FromArgb(30, 41, 59);
            b.Font = new Font("Segoe UI", 8.75F, FontStyle.Regular);
            b.Cursor = Cursors.Hand;
            return b;
        }

        private static GraphicsPath CreateRoundedRectPath(RectangleF rect, float radius)
        {
            float d = radius * 2f;
            GraphicsPath path = new GraphicsPath();
            path.AddArc(rect.X, rect.Y, d, d, 180f, 90f);
            path.AddArc(rect.Right - d, rect.Y, d, d, 270f, 90f);
            path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0f, 90f);
            path.AddArc(rect.X, rect.Bottom - d, d, d, 90f, 90f);
            path.CloseFigure();
            return path;
        }

        private static Icon CreateAppIcon(bool enabled)
        {
            const int size = 64;
            using (Bitmap bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.CompositingQuality = CompositingQuality.HighQuality;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.Clear(Color.Transparent);

                float s = size;
                float pad = s * 0.055f;
                float boxSize = s - pad * 2f;
                RectangleF baseRect = new RectangleF(pad, pad, boxSize, boxSize);
                float radius = boxSize * 0.23f;

                RectangleF shRect = new RectangleF(pad, pad + s * 0.024f, boxSize, boxSize);
                using (GraphicsPath shPath = CreateRoundedRectPath(shRect, radius))
                using (SolidBrush shBr = new SolidBrush(Color.FromArgb(46, 6, 44, 34)))
                    g.FillPath(shBr, shPath);

                Color c1 = enabled ? Color.FromArgb(52, 211, 153) : Color.FromArgb(148, 163, 184);
                Color c2 = enabled ? Color.FromArgb(5, 150, 105) : Color.FromArgb(100, 116, 139);
                Color c3 = enabled ? Color.FromArgb(4, 108, 78) : Color.FromArgb(51, 65, 85);

                using (GraphicsPath basePath = CreateRoundedRectPath(baseRect, radius))
                {
                    using (LinearGradientBrush bg = new LinearGradientBrush(
                        new PointF(pad, pad),
                        new PointF(pad + boxSize, pad + boxSize),
                        c1, c3))
                    {
                        ColorBlend blend = new ColorBlend(3);
                        blend.Colors = new Color[] { c1, c2, c3 };
                        blend.Positions = new float[] { 0f, 0.52f, 1f };
                        bg.InterpolationColors = blend;
                        g.FillPath(bg, basePath);
                    }

                    GraphicsState st = g.Save();
                    g.SetClip(basePath);
                    using (LinearGradientBrush sheen = new LinearGradientBrush(
                        new PointF(pad, pad),
                        new PointF(pad, pad + boxSize * 0.65f),
                        Color.FromArgb(60, 255, 255, 255),
                        Color.FromArgb(0, 255, 255, 255)))
                    {
                        g.FillRectangle(sheen, new RectangleF(pad - 1f, pad - 1f, boxSize + 2f, boxSize * 0.65f));
                    }
                    g.Restore(st);

                    float rimW = Math.Max(0.75f, s * 0.018f);
                    RectangleF rimRect = new RectangleF(pad + rimW * 0.5f, pad + rimW * 0.5f, boxSize - rimW, boxSize - rimW);
                    using (GraphicsPath rimPath = CreateRoundedRectPath(rimRect, Math.Max(1f, radius - rimW * 0.5f)))
                    using (Pen rimPen = new Pen(Color.FromArgb(80, 255, 255, 255), rimW))
                        g.DrawPath(rimPen, rimPath);
                }

                float cx = s * 0.455f;
                float cy = s * 0.455f;
                float armLen = s * 0.55f;
                float armThick = s * 0.19f;
                float armRad = armThick * 0.25f;

                RectangleF vBar = new RectangleF(cx - armThick / 2f, cy - armLen / 2f, armThick, armLen);
                RectangleF hBar = new RectangleF(cx - armLen / 2f, cy - armThick / 2f, armLen, armThick);

                float shOff = Math.Max(0.5f, s * 0.022f);
                using (GraphicsPath vSh = CreateRoundedRectPath(new RectangleF(vBar.X, vBar.Y + shOff, vBar.Width, vBar.Height), armRad))
                using (GraphicsPath hSh = CreateRoundedRectPath(new RectangleF(hBar.X, hBar.Y + shOff, hBar.Width, hBar.Height), armRad))
                using (SolidBrush crossSh = new SolidBrush(Color.FromArgb(52, 6, 78, 59)))
                {
                    g.FillPath(crossSh, vSh);
                    g.FillPath(crossSh, hSh);
                }

                using (GraphicsPath vPath = CreateRoundedRectPath(vBar, armRad))
                using (GraphicsPath hPath = CreateRoundedRectPath(hBar, armRad))
                using (LinearGradientBrush whiteBr = new LinearGradientBrush(
                    new PointF(cx, cy - armLen / 2f),
                    new PointF(cx, cy + armLen / 2f),
                    Color.FromArgb(255, 255, 255),
                    Color.FromArgb(236, 253, 245)))
                {
                    g.FillPath(whiteBr, vPath);
                    g.FillPath(whiteBr, hPath);
                }

                float badgeDia = s * 0.42f;
                float badgeX = s - pad * 0.72f - badgeDia;
                float badgeY = s - pad * 0.72f - badgeDia;
                RectangleF badgeRect = new RectangleF(badgeX, badgeY, badgeDia, badgeDia);

                RectangleF bSh = new RectangleF(badgeX, badgeY + s * 0.018f, badgeDia, badgeDia);
                using (SolidBrush bShBr = new SolidBrush(Color.FromArgb(72, 15, 23, 42)))
                    g.FillEllipse(bShBr, bSh);

                using (LinearGradientBrush badgeBg = new LinearGradientBrush(
                    new PointF(badgeX, badgeY),
                    new PointF(badgeX + badgeDia, badgeY + badgeDia),
                    Color.FromArgb(30, 41, 59),
                    Color.FromArgb(15, 23, 42)))
                {
                    g.FillEllipse(badgeBg, badgeRect);
                }

                float ringW = Math.Max(1.0f, s * 0.028f);
                RectangleF ringRect = new RectangleF(badgeX + ringW * 0.5f, badgeY + ringW * 0.5f, badgeDia - ringW, badgeDia - ringW);
                using (Pen ringPen = new Pen(Color.White, ringW))
                    g.DrawEllipse(ringPen, ringRect);

                float bx = badgeX + badgeDia * 0.5f;
                float by = badgeY + badgeDia * 0.5f;
                float bw = badgeDia * 0.54f;
                float bh = badgeDia * 0.64f;
                PointF[] bolt = new PointF[]
                {
                    new PointF(bx + bw * 0.14f, by - bh * 0.50f),
                    new PointF(bx - bw * 0.46f, by + bh * 0.06f),
                    new PointF(bx - bw * 0.04f, by + bh * 0.06f),
                    new PointF(bx - bw * 0.16f, by + bh * 0.50f),
                    new PointF(bx + bw * 0.46f, by - bh * 0.08f),
                    new PointF(bx + bw * 0.04f, by - bh * 0.08f)
                };

                Color b1 = enabled ? Color.FromArgb(254, 240, 138) : Color.FromArgb(203, 213, 225);
                Color b2 = enabled ? Color.FromArgb(245, 158, 11) : Color.FromArgb(148, 163, 184);
                using (LinearGradientBrush boltBr = new LinearGradientBrush(
                    new PointF(bx, by - bh * 0.52f),
                    new PointF(bx, by + bh * 0.52f),
                    b1, b2))
                {
                    g.FillPolygon(boltBr, bolt);
                }

                IntPtr hIcon = bmp.GetHicon();
                try
                {
                    using (Icon tmp = Icon.FromHandle(hIcon))
                    {
                        return (Icon)tmp.Clone();
                    }
                }
                finally
                {
                    DestroyIcon(hIcon);
                }
            }
        }
    }
}
