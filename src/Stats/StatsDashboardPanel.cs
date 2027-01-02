using System;
using System.Collections.Generic;
using System.Data;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace HisStats
{
    public class BufferedDataGridView : DataGridView
    {
        private readonly Font _headerFont;
        private readonly Font _cellFont;

        public BufferedDataGridView() : this(1f)
        {
        }

        public BufferedDataGridView(float dpiScale)
        {
            float sc = (dpiScale >= 0.9f && dpiScale <= 4.0f) ? dpiScale : 1f;
            DoubleBuffered = true;
            AllowUserToAddRows = false;
            AllowUserToDeleteRows = false;
            AllowUserToResizeRows = false;
            ReadOnly = true;
            SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            MultiSelect = false;
            RowHeadersVisible = false;
            BackgroundColor = Color.White;
            BorderStyle = BorderStyle.None;
            CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
            GridColor = Color.FromArgb(226, 232, 240);
            EnableHeadersVisualStyles = false;
            ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
            ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
            ColumnHeadersHeight = (int)Math.Round(32 * sc);
            ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(241, 245, 249);
            ColumnHeadersDefaultCellStyle.ForeColor = Color.FromArgb(30, 41, 59);
            _headerFont = new Font("Segoe UI", 9F, FontStyle.Bold);
            _cellFont = new Font("Segoe UI", 9F, FontStyle.Regular);
            ColumnHeadersDefaultCellStyle.Font = _headerFont;
            DefaultCellStyle.Font = _cellFont;
            DefaultCellStyle.ForeColor = Color.FromArgb(15, 23, 42);
            DefaultCellStyle.SelectionBackColor = Color.FromArgb(219, 234, 254);
            DefaultCellStyle.SelectionForeColor = Color.FromArgb(15, 23, 42);
            AlternatingRowsDefaultCellStyle.BackColor = Color.FromArgb(248, 250, 252);
            RowTemplate.Height = (int)Math.Round(28 * sc);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_headerFont != null) _headerFont.Dispose();
                if (_cellFont != null) _cellFont.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    public class ModernTabControl : TabControl
    {
        private readonly float _dpiScale;
        private readonly Font _tabFont;
        private readonly Font _tabBoldFont;
        private int _hoverIndex = -1;

        private int S(int px)
        {
            return (int)Math.Round(px * _dpiScale);
        }

        public ModernTabControl(float dpiScale, float fontSizePt)
        {
            _dpiScale = (dpiScale >= 0.9f && dpiScale <= 4.0f) ? dpiScale : 1f;
            SetStyle(
                ControlStyles.UserPaint |
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw,
                true);
            UpdateStyles();

            _tabFont = new Font("Segoe UI", fontSizePt, FontStyle.Regular);
            _tabBoldFont = new Font("Segoe UI", fontSizePt, FontStyle.Bold);
            Font = _tabBoldFont;
            SizeMode = TabSizeMode.Fixed;
            ItemSize = new Size(S(24), S(25));
            Padding = new Point(S(8), S(3));
            Cursor = Cursors.Hand;
        }

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Auto)]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        internal bool VerifyAllTabsClickableForTest()
        {
            if (TabCount == 0 || !IsHandleCreated) return false;
            Rectangle pageRect = DisplayRectangle;
            int barTop = Math.Max(S(23), pageRect.Top - S(2));
            Rectangle[] rects = ComputeTabRects(barTop);
            for (int i = 0; i < rects.Length; i++)
            {
                int cx = rects[i].Left + rects[i].Width / 2;
                int cy = rects[i].Top + rects[i].Height / 2;
                Point screenPt = PointToScreen(new Point(cx, cy));
                int screenLp = (screenPt.Y << 16) | (screenPt.X & 0xFFFF);
                IntPtr ht = SendMessage(Handle, 0x0084, IntPtr.Zero, (IntPtr)screenLp);
                if (ht.ToInt64() != 1) // must be HTCLIENT (1)
                    return false;
                int clientLp = (cy << 16) | (cx & 0xFFFF);
                SendMessage(Handle, 0x0201, (IntPtr)1, (IntPtr)clientLp);
                if (SelectedIndex != i)
                    return false;
            }
            return true;
        }

        private Rectangle[] ComputeTabRects(int barTop)
        {
            int count = TabCount;
            Rectangle[] rects = new Rectangle[count];
            if (count == 0) return rects;

            int gap = Math.Max(1, S(2));
            int padX = S(14);
            int minTabW = S(40);
            int[] desired = new int[count];
            int totalDesired = S(4);

            for (int i = 0; i < count; i++)
            {
                string title = TabPages[i].Text ?? "";
                Size sz = TextRenderer.MeasureText(
                    title,
                    _tabBoldFont,
                    new Size(int.MaxValue, int.MaxValue),
                    TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
                int w = Math.Max(minTabW, sz.Width + padX);
                desired[i] = w;
                totalDesired += w + gap;
            }

            int avail = Math.Max(count * S(32), ClientSize.Width - S(4));
            if (totalDesired > avail)
            {
                int usable = Math.Max(count * S(30), avail - gap * count);
                int sumDesired = 0;
                for (int i = 0; i < count; i++) sumDesired += desired[i];
                if (sumDesired > 0)
                {
                    for (int i = 0; i < count; i++)
                    {
                        desired[i] = Math.Max(S(30), (int)Math.Floor((double)desired[i] * usable / sumDesired));
                    }
                }
            }

            int tabH = Math.Max(S(21), barTop - S(1));
            int x = S(2);
            for (int i = 0; i < count; i++)
            {
                rects[i] = new Rectangle(x, S(1), desired[i], tabH);
                x += desired[i] + gap;
            }
            return rects;
        }

        internal bool VerifyAllTabsNoTruncationForTest()
        {
            if (TabCount == 0) return true;
            Rectangle pageRect = DisplayRectangle;
            int barTop = Math.Max(S(23), pageRect.Top - S(2));
            Rectangle[] rects = ComputeTabRects(barTop);
            for (int i = 0; i < TabCount; i++)
            {
                string title = TabPages[i].Text ?? "";
                Size sz = TextRenderer.MeasureText(
                    title,
                    _tabBoldFont,
                    new Size(int.MaxValue, int.MaxValue),
                    TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
                int textAvailW = rects[i].Width - S(4);
                if (textAvailW < sz.Width)
                    return false;
            }
            return true;
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x0084 && TabCount > 0) // WM_NCHITTEST
            {
                long lp = m.LParam.ToInt64();
                int sx = (short)(lp & 0xFFFF);
                int sy = (short)((lp >> 16) & 0xFFFF);
                Point pt = PointToClient(new Point(sx, sy));
                int barTop = Math.Max(S(23), DisplayRectangle.Top - S(2));
                if (pt.X >= 0 && pt.X < ClientSize.Width && pt.Y >= 0 && pt.Y < barTop)
                {
                    m.Result = (IntPtr)1; // HTCLIENT
                    return;
                }
            }
            if ((m.Msg == 0x0201 || m.Msg == 0x0203) && TabCount > 0) // WM_LBUTTONDOWN / WM_LBUTTONDBLCLK
            {
                long lp = m.LParam.ToInt64();
                int mx = (short)(lp & 0xFFFF);
                int my = (short)((lp >> 16) & 0xFFFF);
                Rectangle pageRect = DisplayRectangle;
                int barTop = Math.Max(S(23), pageRect.Top - S(2));
                if (my >= 0 && my < barTop)
                {
                    Rectangle[] rects = ComputeTabRects(barTop);
                    for (int i = 0; i < rects.Length; i++)
                    {
                        if (rects[i].Contains(mx, my))
                        {
                            if (SelectedIndex != i)
                                SelectedIndex = i;
                            Invalidate();
                            m.Result = IntPtr.Zero;
                            return;
                        }
                    }
                }
            }
            base.WndProc(ref m);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int found = -1;
            Rectangle pageRect = DisplayRectangle;
            int barTop = Math.Max(S(23), pageRect.Top - S(2));
            Rectangle[] rects = ComputeTabRects(barTop);
            for (int i = 0; i < rects.Length; i++)
            {
                if (rects[i].Contains(e.Location))
                {
                    found = i;
                    break;
                }
            }
            if (found != _hoverIndex)
            {
                _hoverIndex = found;
                Invalidate();
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hoverIndex != -1)
            {
                _hoverIndex = -1;
                Invalidate();
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            using (SolidBrush bg = new SolidBrush(Color.FromArgb(241, 245, 249)))
                g.FillRectangle(bg, ClientRectangle);

            if (TabCount == 0)
                return;

            Rectangle pageRect = DisplayRectangle;
            int barTop = Math.Max(S(23), pageRect.Top - S(2));
            int accentH = Math.Max(2, S(2));

            // Content panel background & border
            Rectangle frameRect = new Rectangle(
                Math.Max(0, pageRect.Left - 1),
                barTop,
                Math.Max(2, ClientRectangle.Width - Math.Max(0, pageRect.Left - 1) - 1),
                Math.Max(2, ClientRectangle.Height - barTop - 1));
            using (SolidBrush whiteBr = new SolidBrush(Color.White))
                g.FillRectangle(whiteBr, frameRect);
            using (Pen borderPen = new Pen(Color.FromArgb(203, 213, 225), 1f))
                g.DrawRectangle(borderPen, frameRect.Left, frameRect.Top, frameRect.Width, frameRect.Height);

            // Vibrant accent bar anchoring the active tab
            using (SolidBrush accentBr = new SolidBrush(Color.FromArgb(2, 132, 199)))
                g.FillRectangle(accentBr, 0, barTop, ClientRectangle.Width, accentH);

            Rectangle[] rects = ComputeTabRects(barTop);
            // Draw inactive tabs first, then active tab on top
            for (int i = 0; i < TabCount; i++)
            {
                if (i == SelectedIndex) continue;
                DrawSingleTab(g, i, rects[i], barTop, false, i == _hoverIndex);
            }
            if (SelectedIndex >= 0 && SelectedIndex < TabCount)
            {
                DrawSingleTab(g, SelectedIndex, rects[SelectedIndex], barTop, true, false);
            }
        }

        private void DrawSingleTab(Graphics g, int index, Rectangle raw, int barTop, bool isSelected, bool isHovered)
        {
            if (raw.Width <= 2 || raw.Height <= 2) return;

            Rectangle r;
            Color fill;
            Color border;
            Color textColor;
            Font useFont;

            if (isSelected)
            {
                r = new Rectangle(
                    raw.Left,
                    raw.Top,
                    Math.Max(4, raw.Width),
                    Math.Max(4, barTop - raw.Top + Math.Max(2, S(2))));
                fill = Color.FromArgb(2, 132, 199);
                border = Color.FromArgb(3, 105, 161);
                textColor = Color.White;
                useFont = _tabBoldFont;
            }
            else if (isHovered)
            {
                r = new Rectangle(
                    raw.Left,
                    raw.Top + S(1),
                    Math.Max(4, raw.Width),
                    Math.Max(4, barTop - raw.Top - S(1)));
                fill = Color.FromArgb(224, 242, 254);
                border = Color.FromArgb(125, 211, 252);
                textColor = Color.FromArgb(3, 105, 161);
                useFont = _tabFont;
            }
            else
            {
                r = new Rectangle(
                    raw.Left,
                    raw.Top + S(1),
                    Math.Max(4, raw.Width),
                    Math.Max(4, barTop - raw.Top - S(1)));
                fill = Color.FromArgb(226, 232, 240);
                border = Color.FromArgb(203, 213, 225);
                textColor = Color.FromArgb(51, 65, 85);
                useFont = _tabFont;
            }

            using (GraphicsPath path = CreateTopRoundedRect(r, S(4)))
            {
                using (SolidBrush br = new SolidBrush(fill))
                    g.FillPath(br, path);
                using (Pen pen = new Pen(border, 1f))
                    g.DrawPath(pen, path);
            }

            Rectangle textRect = new Rectangle(r.Left + S(2), r.Top, Math.Max(4, r.Width - S(4)), r.Height - (isSelected ? S(1) : 0));
            string title = TabPages[index].Text ?? "";
            TextRenderer.DrawText(
                g,
                title,
                useFont,
                textRect,
                textColor,
                TextFormatFlags.HorizontalCenter |
                TextFormatFlags.VerticalCenter |
                TextFormatFlags.SingleLine |
                TextFormatFlags.EndEllipsis |
                TextFormatFlags.NoPrefix |
                TextFormatFlags.NoPadding);
        }

        private static GraphicsPath CreateTopRoundedRect(Rectangle bounds, int radius)
        {
            GraphicsPath path = new GraphicsPath();
            int maxR = Math.Min(bounds.Width, bounds.Height) / 2;
            int r = Math.Max(0, Math.Min(radius, maxR));
            if (r <= 0)
            {
                path.AddRectangle(bounds);
                return path;
            }
            int d = r * 2;
            path.AddArc(bounds.Left, bounds.Top, d, d, 180, 90);
            path.AddArc(bounds.Right - d, bounds.Top, d, d, 270, 90);
            path.AddLine(bounds.Right, bounds.Bottom, bounds.Left, bounds.Bottom);
            path.CloseFigure();
            return path;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_tabFont != null) _tabFont.Dispose();
                if (_tabBoldFont != null) _tabBoldFont.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    public class StatsDashboardPanel : UserControl
    {
        private const string AllDoctorsToken = "Tất cả bác sĩ";
        private const string AllCdhaToken = "Tất cả (SA, XQ, CT, MRI)";
        private const string OnlyUltrasoundToken = "Tổng Siêu âm";
        private const string GeneralUltrasoundToken = "Siêu âm TQ";
        private const string OnlyXQuangToken = "X-Quang";
        private const string OnlyCtToken = "CT";
        private const string OnlyMriToken = "MRI";
        private const string AllUsTypesToken = "Tất cả loại siêu âm";

        private readonly Form _hostForm;
        private readonly float _dpiScale;
        private readonly Func<bool> _isMasterEnabled;
        private readonly Func<int, bool> _isHotkeyBusyForPid;
        private readonly Action _openStatsTabRequested;
        private readonly Action _onConfigChanged;
        private readonly StatsConfig _config;
        private readonly FloatingStatsButton _floatingBtn;
        private readonly Font _gridBoldFont = new Font("Segoe UI", 9F, FontStyle.Bold);
        private readonly Font _panelFont = new Font("Segoe UI", 9F, FontStyle.Regular);
        private readonly Font _exportTimeFont = new Font("Segoe UI", 8.25F, FontStyle.Bold);
        private readonly Font _kpiTitleFont = new Font("Segoe UI", 7.25F, FontStyle.Bold);
        private readonly Font _kpiValueFont = new Font("Segoe UI", 13.5F, FontStyle.Bold);
        private readonly Font _kpiSubFont = new Font("Segoe UI", 7.25F, FontStyle.Regular);
        private bool _started = false;
        private bool _shutdownDone = false;

        private int S(int px)
        {
            return (int)Math.Round(px * _dpiScale);
        }

        private IWin32Window GetDialogOwner()
        {
            Form f = FindForm();
            if (f != null && !f.IsDisposed) return f;
            if (_hostForm != null && !_hostForm.IsDisposed) return _hostForm;
            return this;
        }

        public bool ShowFloatingButton
        {
            get { return _config.ShowFloatingButton; }
        }

        internal Font GridBoldFontForTest { get { return _gridBoldFont; } }

        internal Font FormatMatrixTotalCellFontForTest()
        {
            if (_gridMatrix == null)
                return null;
            if (!_gridMatrix.Columns.Contains("Tổng ca"))
            {
                _gridMatrix.Columns.Add("ColA", "ColA");
                _gridMatrix.Columns.Add("ColB", "ColB");
                _gridMatrix.Columns.Add("Tổng ca", "Tổng ca");
            }
            int colIdx = _gridMatrix.Columns["Tổng ca"].Index;
            DataGridViewCellStyle style = new DataGridViewCellStyle();
            DataGridViewCellFormattingEventArgs args = new DataGridViewCellFormattingEventArgs(colIdx, 0, 10, typeof(int), style);
            OnMatrixGridCellFormatting(_gridMatrix, args);
            return args.CellStyle.Font;
        }

        private bool _updatingFilters = false;
        private bool _isFetching = false;
        private CancellationTokenSource _fetchCts = null;
        private IntPtr _preferredHisHwnd = IntPtr.Zero;
        private string _loggedInDoctor = "";
        private string _selectedDoctorBreakdown = "";
        private string _selectedDoctorCategoryFilter = "";
        private string _selectedUsDocBreakdown = "";
        private string _selectedUsDocCatFilter = "";
        private string _selectedUsTypeDrilldown = "";
        private string _selectedUsTimeBucketDrilldown = ShiftFilter.UsBucketAll;
        private string _selectedXqTypeDrilldown = "";
        private string _selectedDailyDateKey = "";
        private ParsedReportResult _currentReport = null;
        private List<CaseRecord> _filteredRecords = new List<CaseRecord>();
        private bool _topCardCollapsed = false;

        // Controls
        private Panel _pnlTop;
        private Panel _cardFetch;
        private Label _lblFrom;
        private Label _lblTo;
        private Button _btnToday;
        private Button _btnYest;
        private Button _btn7d;
        private Button _btnMonth;
        private Button _btnToggleCompact;
        private Label _lblDoc;
        private Label _lblGrp;
        private Label _lblUs;
        private Label _lblPt;
        private Label _lblShift;
        private Label _lblSearch;
        private DateTimePicker _dtFrom;
        private DateTimePicker _dtTo;
        private Button _btnFetchHis;
        private Button _btnCancelFetch;
        private Button _btnOpenExcel;
        private CheckBox _chkFilterCdhaOnHis;
        private Button _btnPickCdhaGroups;
        private Panel _pnlExportTime;
        private Label _lblExportTime;
        private ToolTip _exportTimeToolTip;
        private System.Windows.Forms.Timer _exportTimeAgeTimer;
        private Color _exportTimeBorderColor = Color.FromArgb(203, 213, 225);
        private ComboBox _cboDoctor;
        private Button _btnOnlyMe;
        private ComboBox _cboGroup;
        private ComboBox _cboUsType;
        private ComboBox _cboPatientType;
        private ComboBox _cboShift;
        private TextBox _txtSearchService;
        private CheckBox _chkShowFloating;
        private CheckBox _chkFastHiddenExport;

        // KPI cards & labels (dynamically reflect active tab below)
        private Panel _kpiCard1;
        private Panel _kpiCard2;
        private Panel _kpiCard3;
        private Panel _kpiCard4;
        private Label _kpiTotalTitle;
        private Label _kpiTotalVal;
        private Label _kpiTotalSub;
        private Label _kpiDoctorsTitle;
        private Label _kpiDoctorsVal;
        private Label _kpiDoctorsSub;
        private Label _kpiOutInTitle;
        private Label _kpiOutInVal;
        private Label _kpiOutInSub;
        private Label _kpiUsTitle;
        private Label _kpiUsVal;
        private Label _kpiUsSub;

        // Tabs & grids
        private TabControl _tabs;
        private Panel _pnlDoctorListView;
        private Panel _pnlDoctorDetailView;
        private BufferedDataGridView _gridDoctors;
        private Label _lblDoctorDetailHeader;
        private TabControl _doctorDetailTabs;
        private BufferedDataGridView _gridDoctorCategorySummary;
        private Label _lblDoctorSvcHeader;
        private Button _btnResetDocCatFilter;
        private BufferedDataGridView _gridDoctorDetail;
        private Label _lblDoctorShiftSummary;
        private CheckBox _chkShowEmptyHours;
        private BufferedDataGridView _gridDoctorHourly;
        private Label _lblDoctorHourlyDetailHeader;
        private Button _btnResetDocHourFilter;
        private BufferedDataGridView _gridDoctorHourlyDetail;
        private StatsChartsPanel _doctorChartsPanel;
        private int _selectedDoctorHourFilter = -1;

        private Panel _pnlUsDocListView;
        private BufferedDataGridView _gridUsDoctors;
        private Label _lblUsDocTotalBar;
        private Panel _pnlUsDocDetailView;
        private Label _lblUsDocDetailHeader;
        private BufferedDataGridView _gridUsDocCategorySummary;
        private Label _lblUsDocSvcHeader;
        private Button _btnResetUsDocCatFilter;
        private BufferedDataGridView _gridUsDocDetail;

        private BufferedDataGridView _gridMatrix;
        private Label _lblMatrixTotalBar;

        private BufferedDataGridView _gridUsTypes;
        private Panel _pnlUsCardAll;
        private Panel _pnlUsCard0To6;
        private Panel _pnlUsCard6To7;
        private Panel _pnlUsCardAfter7;
        private Label _lblUsCardAllTitle;
        private Label _lblUsCardAllVal;
        private Label _lblUsCardAllSub;
        private Label _lblUsCard0To6Title;
        private Label _lblUsCard0To6Val;
        private Label _lblUsCard0To6Sub;
        private Label _lblUsCard6To7Title;
        private Label _lblUsCard6To7Val;
        private Label _lblUsCard6To7Sub;
        private Label _lblUsCardAfter7Title;
        private Label _lblUsCardAfter7Val;
        private Label _lblUsCardAfter7Sub;
        private Label _lblUsDetailHeader;
        private Button _btnResetUsFilter;
        private BufferedDataGridView _gridUsDetail;

        private BufferedDataGridView _gridXqTypes;
        private Label _lblXqDetailHeader;
        private Button _btnResetXqFilter;
        private BufferedDataGridView _gridXqDetail;

        private BufferedDataGridView _gridDaily;
        private Label _lblDailyDetailHeader;
        private Button _btnResetDailyFilter;
        private BufferedDataGridView _gridDailyDoctors;

        private StatsChartsPanel _chartsPanel;

        private BufferedDataGridView _gridServiceDetail;

        // Footer
        private Label _lblStatus;
        private Button _btnDeleteData;
        private Button _btnCopySummary;
        private Button _btnExportExcel;

        public StatsDashboardPanel(
            Form hostForm,
            float dpiScale,
            Func<bool> isMasterEnabled,
            Func<int, bool> isHotkeyBusyForPid,
            Action openStatsTabRequested,
            Action onConfigChanged)
        {
            _hostForm = hostForm;
            _dpiScale = (dpiScale >= 0.9f && dpiScale <= 4.0f) ? dpiScale : 1f;
            _isMasterEnabled = isMasterEnabled;
            _isHotkeyBusyForPid = isHotkeyBusyForPid;
            _openStatsTabRequested = openStatsTabRequested;
            _onConfigChanged = onConfigChanged;
            _config = StatsConfig.Load();

            BuildUI();

            _floatingBtn = new FloatingStatsButton(_config, _hostForm, _isMasterEnabled, _isHotkeyBusyForPid);
            _floatingBtn.StatsButtonClicked += OnFloatingButtonClicked;
        }

        public void Start()
        {
            if (_started || _shutdownDone) return;
            _started = true;
            if (_floatingBtn != null && !_floatingBtn.IsDisposed)
                _floatingBtn.StartTracking();
            TryDetectLoggedInDoctorAndAutoLoad();
        }

        public void OnMasterEnabledChanged(bool enabled)
        {
            if (_floatingBtn != null && !_floatingBtn.IsDisposed)
                _floatingBtn.OnMasterEnabledChanged(enabled);
        }

        public void OnHostVisibilityOrBoundsChanged()
        {
            if (_floatingBtn != null && !_floatingBtn.IsDisposed)
                _floatingBtn.RefreshVisibilityNow();
        }

        public void ToggleShowFloatingButton()
        {
            _config.ShowFloatingButton = !_config.ShowFloatingButton;
            _config.Save();
            if (_chkShowFloating != null && !_chkShowFloating.IsDisposed)
                _chkShowFloating.Checked = _config.ShowFloatingButton;
            if (_floatingBtn != null && !_floatingBtn.IsDisposed)
                _floatingBtn.RefreshVisibilityNow();
            if (_onConfigChanged != null) _onConfigChanged();
        }

        public void OpenDataCleanupFromTray()
        {
            OpenDataCleanupDialog();
        }

        public void Shutdown()
        {
            if (_shutdownDone) return;
            _shutdownDone = true;
            CancellationTokenSource cts = _fetchCts;
            if (cts != null)
            {
                try { cts.Cancel(); } catch { }
            }
            try
            {
                if (_exportTimeAgeTimer != null)
                    _exportTimeAgeTimer.Stop();
            }
            catch { }
            try
            {
                if (_floatingBtn != null && !_floatingBtn.IsDisposed)
                {
                    _floatingBtn.StopTracking();
                    _floatingBtn.Dispose();
                }
            }
            catch { }
            try { Win32Helper.CleanupRemoteBuffers(); } catch { }
        }

        private void BuildUI()
        {
            AutoScaleMode = AutoScaleMode.None;
            Dock = DockStyle.Fill;
            Size = new Size(S(1140), S(680));
            BackColor = Color.FromArgb(241, 245, 249);
            Font = _panelFont;
            DoubleBuffered = true;

            // Footer
            Panel pnlFooter = new Panel();
            pnlFooter.Dock = DockStyle.Bottom;
            pnlFooter.Height = S(38);
            pnlFooter.Width = ClientSize.Width;
            pnlFooter.BackColor = Color.FromArgb(241, 245, 249);
            pnlFooter.Paint += delegate(object s, PaintEventArgs e)
            {
                using (Pen p = new Pen(Color.FromArgb(226, 232, 240)))
                    e.Graphics.DrawLine(p, 0, 0, pnlFooter.Width, 0);
            };
            Controls.Add(pnlFooter);

            _lblStatus = new Label();
            _lblStatus.Text = "Sẵn sàng. Bấm 'Lấy dữ liệu từ HIS' hoặc 'Mở file Excel...'.";
            _lblStatus.ForeColor = Color.FromArgb(71, 85, 105);
            _lblStatus.Font = new Font("Segoe UI", 8.25F, FontStyle.Regular);
            _lblStatus.AutoSize = false;
            _lblStatus.AutoEllipsis = true;
            _lblStatus.Location = new Point(S(12), S(10));
            _lblStatus.Size = new Size(Math.Max(S(120), pnlFooter.Width - S(408)), S(20));
            _lblStatus.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            pnlFooter.Controls.Add(_lblStatus);

            _btnDeleteData = CreateButton("Xoá DATA...", Color.FromArgb(220, 38, 38), S(98), S(26));
            _btnDeleteData.Font = new Font("Segoe UI", 8.5F, FontStyle.Bold);
            _btnDeleteData.Location = new Point(pnlFooter.Width - S(384), S(6));
            _btnDeleteData.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _btnDeleteData.Click += delegate { OpenDataCleanupDialog(); };
            pnlFooter.Controls.Add(_btnDeleteData);

            _btnCopySummary = CreateButton("Copy tóm tắt", Color.FromArgb(2, 132, 199), S(116), S(26));
            _btnCopySummary.Font = new Font("Segoe UI", 8.5F, FontStyle.Bold);
            _btnCopySummary.Location = new Point(pnlFooter.Width - S(278), S(6));
            _btnCopySummary.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _btnCopySummary.Click += delegate { CopySummaryToClipboard(); };
            pnlFooter.Controls.Add(_btnCopySummary);

            _btnExportExcel = CreateButton("Xuất Excel (.xlsx)", Color.FromArgb(16, 185, 129), S(142), S(26));
            _btnExportExcel.Font = new Font("Segoe UI", 8.5F, FontStyle.Bold);
            _btnExportExcel.Location = new Point(pnlFooter.Width - S(154), S(6));
            _btnExportExcel.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _btnExportExcel.Click += delegate { ExportReport(); };
            pnlFooter.Controls.Add(_btnExportExcel);

            // Top control card (compact date + fetch + options + filters, with 1-click collapse toggle)
            _pnlTop = new Panel();
            _pnlTop.Dock = DockStyle.Top;
            _pnlTop.Height = S(102);
            _pnlTop.Padding = new Padding(S(10), S(5), S(10), S(3));
            _pnlTop.BackColor = Color.FromArgb(241, 245, 249);
            Controls.Add(_pnlTop);
            _pnlTop.BringToFront();

            _cardFetch = new Panel();
            _cardFetch.Dock = DockStyle.Fill;
            _cardFetch.Width = Math.Max(S(600), ClientSize.Width - _pnlTop.Padding.Left - _pnlTop.Padding.Right);
            _cardFetch.BackColor = Color.White;
            _cardFetch.Paint += delegate(object s, PaintEventArgs e)
            {
                DrawCardBorder(s, e);
                if (!_topCardCollapsed)
                {
                    using (Pen divPen = new Pen(Color.FromArgb(226, 232, 240), 1f))
                    {
                        int divY = S(57);
                        e.Graphics.DrawLine(divPen, S(8), divY, Math.Max(S(8), _cardFetch.Width - S(8)), divY);
                    }
                }
            };
            _pnlTop.Controls.Add(_cardFetch);

            // Row 1: Date range + Quick buttons + Fetch / Cancel / Open Excel / Collapse Toggle
            _lblFrom = new Label();
            _lblFrom.Text = "Từ:";
            _lblFrom.AutoSize = true;
            _cardFetch.Controls.Add(_lblFrom);

            _dtFrom = new DateTimePicker();
            _dtFrom.Format = DateTimePickerFormat.Custom;
            _dtFrom.CustomFormat = "dd/MM/yyyy";
            _dtFrom.Value = DateTime.Today;
            _dtFrom.Size = new Size(S(88), S(23));
            _cardFetch.Controls.Add(_dtFrom);

            _lblTo = new Label();
            _lblTo.Text = "Đến:";
            _lblTo.AutoSize = true;
            _cardFetch.Controls.Add(_lblTo);

            _dtTo = new DateTimePicker();
            _dtTo.Format = DateTimePickerFormat.Custom;
            _dtTo.CustomFormat = "dd/MM/yyyy";
            _dtTo.Value = DateTime.Today;
            _dtTo.Size = new Size(S(88), S(23));
            _cardFetch.Controls.Add(_dtTo);

            _btnToday = CreateFlatChip("Hôm nay", S(62));
            _btnToday.Click += delegate { _dtFrom.Value = DateTime.Today; _dtTo.Value = DateTime.Today; };
            _cardFetch.Controls.Add(_btnToday);

            _btnYest = CreateFlatChip("Hôm qua", S(62));
            _btnYest.Click += delegate { _dtFrom.Value = DateTime.Today.AddDays(-1); _dtTo.Value = DateTime.Today.AddDays(-1); };
            _cardFetch.Controls.Add(_btnYest);

            _btn7d = CreateFlatChip("7 ngày", S(50));
            _btn7d.Click += delegate { _dtFrom.Value = DateTime.Today.AddDays(-6); _dtTo.Value = DateTime.Today; };
            _cardFetch.Controls.Add(_btn7d);

            _btnMonth = CreateFlatChip("Tháng này", S(68));
            _btnMonth.Click += delegate
            {
                DateTime now = DateTime.Today;
                _dtFrom.Value = new DateTime(now.Year, now.Month, 1);
                _dtTo.Value = now;
            };
            _cardFetch.Controls.Add(_btnMonth);

            _btnToggleCompact = CreateFlatChip("▲", S(26));
            _btnToggleCompact.Font = new Font("Segoe UI", 8F, FontStyle.Bold);
            _btnToggleCompact.Click += delegate { SetTopCardCollapsed(!_topCardCollapsed); };
            _cardFetch.Controls.Add(_btnToggleCompact);

            _btnOpenExcel = CreateButton("Mở Excel...", Color.FromArgb(71, 85, 105), S(100), S(25));
            _btnOpenExcel.Font = new Font("Segoe UI", 8.5F, FontStyle.Bold);
            _btnOpenExcel.Click += delegate { OpenExcelDialog(); };
            _cardFetch.Controls.Add(_btnOpenExcel);

            _btnCancelFetch = CreateButton("Hủy", Color.FromArgb(220, 38, 38), S(42), S(25));
            _btnCancelFetch.Font = new Font("Segoe UI", 8.5F, FontStyle.Bold);
            _btnCancelFetch.Visible = false;
            _btnCancelFetch.Click += delegate
            {
                if (_fetchCts != null) _fetchCts.Cancel();
            };
            _cardFetch.Controls.Add(_btnCancelFetch);

            _btnFetchHis = CreateButton("Lấy dữ liệu từ HIS", Color.FromArgb(16, 185, 129), S(156), S(25));
            _btnFetchHis.Font = new Font("Segoe UI", 8.5F, FontStyle.Bold);
            _btnFetchHis.Click += delegate { StartFetchFromHis(); };
            _cardFetch.Controls.Add(_btnFetchHis);

            // Row 2: CĐHA pre-filter + options + Export timestamp badge directly under Fetch
            _chkFilterCdhaOnHis = new CheckBox();
            _chkFilterCdhaOnHis.Text = "Chỉ xuất CĐHA";
            _chkFilterCdhaOnHis.AutoSize = true;
            _chkFilterCdhaOnHis.Font = new Font("Segoe UI", 8.25F, FontStyle.Regular);
            _chkFilterCdhaOnHis.Checked = _config.FilterImagingGroupsOnHis;
            _chkFilterCdhaOnHis.ForeColor = Color.FromArgb(15, 118, 110);
            _chkFilterCdhaOnHis.CheckedChanged += delegate
            {
                _config.FilterImagingGroupsOnHis = _chkFilterCdhaOnHis.Checked;
                _config.Save();
                if (_btnPickCdhaGroups != null)
                    _btnPickCdhaGroups.Enabled = _config.FilterImagingGroupsOnHis && !_isFetching;
            };
            _cardFetch.Controls.Add(_chkFilterCdhaOnHis);

            _btnPickCdhaGroups = CreateFlatChip(FormatCdhaGroupButtonText(), S(86));
            _btnPickCdhaGroups.Height = S(21);
            _btnPickCdhaGroups.Enabled = _config.FilterImagingGroupsOnHis;
            _btnPickCdhaGroups.Click += delegate { ShowCdhaGroupPickerDropdown(); };
            _cardFetch.Controls.Add(_btnPickCdhaGroups);

            _pnlExportTime = new Panel();
            _pnlExportTime.Size = new Size(S(260), S(21));
            _pnlExportTime.BackColor = Color.FromArgb(248, 250, 252);
            _pnlExportTime.Paint += delegate(object s, PaintEventArgs e)
            {
                using (Pen pen = new Pen(_exportTimeBorderColor, 1f))
                    e.Graphics.DrawRectangle(pen, 0, 0, _pnlExportTime.Width - 1, _pnlExportTime.Height - 1);
            };
            _pnlExportTime.Resize += delegate { _pnlExportTime.Invalidate(); };
            _cardFetch.Controls.Add(_pnlExportTime);

            _lblExportTime = new Label();
            _lblExportTime.Dock = DockStyle.Fill;
            _lblExportTime.TextAlign = ContentAlignment.MiddleLeft;
            _lblExportTime.Padding = new Padding(S(6), 0, S(4), 0);
            _lblExportTime.AutoEllipsis = true;
            _lblExportTime.UseMnemonic = false;
            _lblExportTime.Font = _exportTimeFont;
            _lblExportTime.ForeColor = Color.FromArgb(100, 116, 139);
            _lblExportTime.BackColor = Color.Transparent;
            _pnlExportTime.Controls.Add(_lblExportTime);

            _exportTimeToolTip = new ToolTip();
            _exportTimeToolTip.ShowAlways = true;
            _exportTimeToolTip.InitialDelay = 250;
            _exportTimeToolTip.ReshowDelay = 100;
            _exportTimeToolTip.AutoPopDelay = 12000;

            _exportTimeAgeTimer = new System.Windows.Forms.Timer();
            _exportTimeAgeTimer.Interval = 60000;
            _exportTimeAgeTimer.Tick += delegate
            {
                if (!_isFetching && !IsDisposed)
                    UpdateExportTimeBadge();
            };

            // Row 3: Compact responsive filter row (all filters on one line)
            _lblDoc = new Label();
            _lblDoc.Text = "BS:";
            _lblDoc.AutoSize = true;
            _lblDoc.Font = new Font("Segoe UI", 8.25F, FontStyle.Regular);
            _cardFetch.Controls.Add(_lblDoc);

            _cboDoctor = new ComboBox();
            _cboDoctor.DropDownStyle = ComboBoxStyle.DropDownList;
            _cboDoctor.DropDownWidth = S(260);
            _cboDoctor.Font = new Font("Segoe UI", 8.25F, FontStyle.Regular);
            _cboDoctor.SelectedIndexChanged += delegate
            {
                if (!_updatingFilters) ApplyFiltersAndRender();
            };
            _cardFetch.Controls.Add(_cboDoctor);

            _btnOnlyMe = CreateFlatChip("Tôi", S(36));
            _btnOnlyMe.Height = S(22);
            _btnOnlyMe.Click += delegate { SelectLoggedInDoctor(); };
            _cardFetch.Controls.Add(_btnOnlyMe);

            _lblGrp = new Label();
            _lblGrp.Text = "Nhóm:";
            _lblGrp.AutoSize = true;
            _lblGrp.Font = new Font("Segoe UI", 8.25F, FontStyle.Regular);
            _cardFetch.Controls.Add(_lblGrp);

            _cboGroup = new ComboBox();
            _cboGroup.DropDownStyle = ComboBoxStyle.DropDownList;
            _cboGroup.DropDownWidth = S(230);
            _cboGroup.Font = new Font("Segoe UI", 8.25F, FontStyle.Regular);
            _cboGroup.SelectedIndexChanged += delegate
            {
                if (!_updatingFilters)
                {
                    RefreshDoctorComboForCurrentGroup(GetSelectedDoctorName());
                    ApplyFiltersAndRender();
                }
            };
            _cardFetch.Controls.Add(_cboGroup);

            _lblUs = new Label();
            _lblUs.Text = "SA:";
            _lblUs.AutoSize = true;
            _lblUs.Font = new Font("Segoe UI", 8.25F, FontStyle.Regular);
            _cardFetch.Controls.Add(_lblUs);

            _cboUsType = new ComboBox();
            _cboUsType.DropDownStyle = ComboBoxStyle.DropDownList;
            _cboUsType.DropDownWidth = S(180);
            _cboUsType.Font = new Font("Segoe UI", 8.25F, FontStyle.Regular);
            _cboUsType.SelectedIndexChanged += delegate
            {
                if (!_updatingFilters) ApplyFiltersAndRender();
            };
            _cardFetch.Controls.Add(_cboUsType);

            _lblPt = new Label();
            _lblPt.Text = "ĐT:";
            _lblPt.AutoSize = true;
            _lblPt.Font = new Font("Segoe UI", 8.25F, FontStyle.Regular);
            _cardFetch.Controls.Add(_lblPt);

            _cboPatientType = new ComboBox();
            _cboPatientType.DropDownStyle = ComboBoxStyle.DropDownList;
            _cboPatientType.Font = new Font("Segoe UI", 8.25F, FontStyle.Regular);
            _cboPatientType.Items.AddRange(new object[] { "Tất cả", "Ngoại trú", "Nội trú" });
            _cboPatientType.SelectedIndex = 0;
            _cboPatientType.SelectedIndexChanged += delegate
            {
                if (!_updatingFilters) ApplyFiltersAndRender();
            };
            _cardFetch.Controls.Add(_cboPatientType);

            _lblShift = new Label();
            _lblShift.Text = "Giờ:";
            _lblShift.AutoSize = true;
            _lblShift.Font = new Font("Segoe UI", 8.25F, FontStyle.Regular);
            _cardFetch.Controls.Add(_lblShift);

            _cboShift = new ComboBox();
            _cboShift.DropDownStyle = ComboBoxStyle.DropDownList;
            _cboShift.DropDownWidth = S(275);
            _cboShift.Font = new Font("Segoe UI", 8.25F, FontStyle.Regular);
            _cboShift.Items.AddRange(ShiftFilter.GetAllOptions());
            _cboShift.SelectedIndex = 0;
            _cboShift.SelectedIndexChanged += delegate
            {
                if (!_updatingFilters)
                {
                    RefreshDoctorComboForCurrentGroup(GetSelectedDoctorName());
                    ApplyFiltersAndRender();
                }
            };
            _cardFetch.Controls.Add(_cboShift);

            _lblSearch = new Label();
            _lblSearch.Text = "Tìm:";
            _lblSearch.AutoSize = true;
            _lblSearch.Font = new Font("Segoe UI", 8.25F, FontStyle.Regular);
            _cardFetch.Controls.Add(_lblSearch);

            _txtSearchService = new TextBox();
            _txtSearchService.Font = new Font("Segoe UI", 8.25F, FontStyle.Regular);
            _txtSearchService.TextChanged += delegate
            {
                if (!_updatingFilters) ApplyFiltersAndRender();
            };
            _cardFetch.Controls.Add(_txtSearchService);

            _chkShowFloating = new CheckBox();
            _chkShowFloating.Text = "Nút Thống kê (RIS03)";
            _chkShowFloating.AutoSize = true;
            _chkShowFloating.Font = new Font("Segoe UI", 8.25F, FontStyle.Regular);
            _chkShowFloating.Checked = _config.ShowFloatingButton;
            _chkShowFloating.ForeColor = Color.FromArgb(51, 65, 85);
            _chkShowFloating.CheckedChanged += delegate
            {
                _config.ShowFloatingButton = _chkShowFloating.Checked;
                _config.Save();
                if (_floatingBtn != null && !_floatingBtn.IsDisposed) _floatingBtn.RefreshVisibilityNow();
                if (_onConfigChanged != null) _onConfigChanged();
            };
            _cardFetch.Controls.Add(_chkShowFloating);

            _chkFastHiddenExport = new CheckBox();
            _chkFastHiddenExport.Text = "Xuất nhanh tab ẩn";
            _chkFastHiddenExport.AutoSize = true;
            _chkFastHiddenExport.Font = new Font("Segoe UI", 8.25F, FontStyle.Regular);
            _chkFastHiddenExport.Checked = _config.EnableHiddenFastExport;
            _chkFastHiddenExport.ForeColor = Color.FromArgb(51, 65, 85);
            _chkFastHiddenExport.CheckedChanged += delegate
            {
                _config.EnableHiddenFastExport = _chkFastHiddenExport.Checked;
                _config.Save();
            };
            _cardFetch.Controls.Add(_chkFastHiddenExport);

            _exportTimeToolTip.SetToolTip(_btnToggleCompact, "Thu gọn / mở rộng vùng bộ lọc để tăng diện tích xem bảng bên dưới");
            _exportTimeToolTip.SetToolTip(_btnOnlyMe, "Chọn bác sĩ đang đăng nhập eHospital");
            _exportTimeToolTip.SetToolTip(
                _chkFastHiddenExport,
                "Bấm xuất trực tiếp trên tab THỰC THI BÁO CÁO ẩn khi cùng ngày (không nhảy tab, không giật focus). Tự chuyển về xuất chuẩn khi đổi ngày.");
            string cdhaTip = "Lọc trước theo từng nhóm dịch vụ CĐHA ngay trên eHospital để bỏ qua ~86% dòng Xét nghiệm, Điện tim, Nội soi..., giúp xuất 2 tuần / 1 tháng nhanh hơn nhiều.";
            _exportTimeToolTip.SetToolTip(_chkFilterCdhaOnHis, cdhaTip);
            _exportTimeToolTip.SetToolTip(_btnPickCdhaGroups, "Chọn các nhóm dịch vụ CĐHA cần xuất từ eHospital (tối thiểu 1 nhóm).");

            _cardFetch.Resize += delegate { LayoutTopCard(); _cardFetch.Invalidate(); };
            _btnCancelFetch.VisibleChanged += delegate { LayoutTopCard(); };
            LayoutTopCard();
            UpdateExportTimeBadge();

            // Slim KPI strip
            Panel pnlKpi = new Panel();
            pnlKpi.Dock = DockStyle.Top;
            pnlKpi.Height = S(46);
            pnlKpi.Padding = new Padding(S(10), S(2), S(10), S(4));
            pnlKpi.BackColor = Color.FromArgb(241, 245, 249);
            Controls.Add(pnlKpi);
            pnlKpi.BringToFront();

            TableLayoutPanel kpiGrid = new TableLayoutPanel();
            kpiGrid.Dock = DockStyle.Fill;
            kpiGrid.ColumnCount = 4;
            kpiGrid.RowCount = 1;
            kpiGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25f));
            kpiGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25f));
            kpiGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25f));
            kpiGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25f));
            pnlKpi.Controls.Add(kpiGrid);

            _kpiCard1 = CreateKpiCard("TỔNG CA ĐÃ DUYỆT", "0", "Chỉ định đã duyệt", Color.FromArgb(2, 132, 199), out _kpiTotalTitle, out _kpiTotalVal, out _kpiTotalSub);
            _kpiCard2 = CreateKpiCard("SỐ BÁC SĨ DUYỆT", "0", "Trong danh sách lọc", Color.FromArgb(99, 102, 241), out _kpiDoctorsTitle, out _kpiDoctorsVal, out _kpiDoctorsSub);
            _kpiCard3 = CreateKpiCard("NGOẠI TRÚ / NỘI TRÚ", "0 / 0", "Phân tách ca đã duyệt", Color.FromArgb(16, 185, 129), out _kpiOutInTitle, out _kpiOutInVal, out _kpiOutInSub);
            _kpiCard4 = CreateKpiCard("TỔNG SIÊU ÂM ĐÃ DUYỆT", "0", "Gồm Tim • 0% tổng ca", Color.FromArgb(217, 119, 6), out _kpiUsTitle, out _kpiUsVal, out _kpiUsSub);
            kpiGrid.Controls.Add(_kpiCard1, 0, 0);
            kpiGrid.Controls.Add(_kpiCard2, 1, 0);
            kpiGrid.Controls.Add(_kpiCard3, 2, 0);
            kpiGrid.Controls.Add(_kpiCard4, 3, 0);

            // Tabs content
            Panel pnlMain = new Panel();
            pnlMain.Dock = DockStyle.Fill;
            pnlMain.Padding = new Padding(S(10), 0, S(10), S(4));
            pnlMain.BackColor = Color.FromArgb(241, 245, 249);
            Controls.Add(pnlMain);
            pnlMain.BringToFront();

            _tabs = new ModernTabControl(_dpiScale, 8.75F);
            _tabs.Dock = DockStyle.Fill;
            _tabs.SelectedIndexChanged += delegate { UpdateKpiStripForActiveTab(); };
            pnlMain.Controls.Add(_tabs);

            BuildTabDoctors();
            BuildTabUltrasoundByDoctor();
            BuildTabMatrix();
            BuildTabUltrasound();
            BuildTabXQuang();
            BuildTabDaily();
            BuildTabCharts();
            BuildTabServiceDetail();

            PopulateEmptyFilterCombos();
        }

        private void BuildTabDoctors()
        {
            TabPage tab = new TabPage("Theo Bác sĩ");
            tab.BackColor = Color.White;
            tab.Padding = new Padding(8);

            // Panel 1: Doctor summary list (default view)
            _pnlDoctorListView = new Panel();
            _pnlDoctorListView.Dock = DockStyle.Fill;
            tab.Controls.Add(_pnlDoctorListView);

            Panel pnlListHint = new Panel();
            pnlListHint.Dock = DockStyle.Top;
            pnlListHint.Height = S(26);
            pnlListHint.BackColor = Color.FromArgb(248, 250, 252);
            _pnlDoctorListView.Controls.Add(pnlListHint);

            Label lblListHint = new Label();
            lblListHint.Text = "Bấm vào 1 bác sĩ để xem chi tiết phân loại (Siêu âm / X-Quang / CT / MRI)";
            lblListHint.Font = new Font("Segoe UI", 8.5F, FontStyle.Italic);
            lblListHint.ForeColor = Color.FromArgb(71, 85, 105);
            lblListHint.AutoSize = true;
            lblListHint.Location = new Point(6, 5);
            pnlListHint.Controls.Add(lblListHint);

            _gridDoctors = new BufferedDataGridView(_dpiScale);
            _gridDoctors.Dock = DockStyle.Fill;
            _gridDoctors.Cursor = Cursors.Hand;
            _gridDoctors.CellClick += OnDoctorGridCellClick;
            _pnlDoctorListView.Controls.Add(_gridDoctors);
            _gridDoctors.BringToFront();

            // Panel 2: Single-doctor categorized detail view (hidden until a doctor is clicked)
            _pnlDoctorDetailView = new Panel();
            _pnlDoctorDetailView.Dock = DockStyle.Fill;
            _pnlDoctorDetailView.Visible = false;
            tab.Controls.Add(_pnlDoctorDetailView);

            Panel pnlBackBar = new Panel();
            pnlBackBar.Dock = DockStyle.Top;
            pnlBackBar.Height = S(40);
            pnlBackBar.Width = ClientSize.Width - 50;
            pnlBackBar.BackColor = Color.FromArgb(248, 250, 252);
            _pnlDoctorDetailView.Controls.Add(pnlBackBar);

            Button btnBack = CreateButton("← Quay lại danh sách bác sĩ", Color.FromArgb(2, 132, 199), S(198), S(28));
            btnBack.Location = new Point(S(6), S(6));
            btnBack.Font = new Font("Segoe UI", 8.75F, FontStyle.Bold);
            btnBack.Click += delegate { ShowDoctorListView(); };
            pnlBackBar.Controls.Add(btnBack);

            _lblDoctorDetailHeader = new Label();
            _lblDoctorDetailHeader.Text = "Chi tiết bác sĩ";
            _lblDoctorDetailHeader.Font = new Font("Segoe UI", 9.5F, FontStyle.Bold);
            _lblDoctorDetailHeader.ForeColor = Color.FromArgb(15, 23, 42);
            _lblDoctorDetailHeader.AutoSize = false;
            _lblDoctorDetailHeader.AutoEllipsis = true;
            _lblDoctorDetailHeader.Location = new Point(S(214), S(11));
            _lblDoctorDetailHeader.Size = new Size(Math.Max(S(200), pnlBackBar.Width - S(360)), S(22));
            _lblDoctorDetailHeader.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            pnlBackBar.Controls.Add(_lblDoctorDetailHeader);

            Button btnCopyDoc = CreateFlatChip("Copy chi tiết BS", S(122));
            btnCopyDoc.Height = S(28);
            btnCopyDoc.Location = new Point(pnlBackBar.Width - S(130), S(6));
            btnCopyDoc.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            btnCopyDoc.Click += delegate { CopyDoctorDetailToClipboard(); };
            pnlBackBar.Controls.Add(btnCopyDoc);

            _doctorDetailTabs = new ModernTabControl(_dpiScale, 8.75F);
            _doctorDetailTabs.Dock = DockStyle.Fill;
            _pnlDoctorDetailView.Controls.Add(_doctorDetailTabs);
            _doctorDetailTabs.BringToFront();

            // Sub-tab 1: Categorization & Services
            TabPage tabDocCat = new TabPage("Phân loại & Dịch vụ");
            tabDocCat.BackColor = Color.White;
            tabDocCat.Padding = new Padding(4);

            SplitContainer split = new SplitContainer();
            split.Dock = DockStyle.Fill;
            split.Orientation = Orientation.Horizontal;
            split.SplitterDistance = S(205);
            split.SplitterWidth = 6;
            tabDocCat.Controls.Add(split);

            _gridDoctorCategorySummary = new BufferedDataGridView(_dpiScale);
            _gridDoctorCategorySummary.Dock = DockStyle.Fill;
            _gridDoctorCategorySummary.CellClick += OnDoctorCategoryGridClick;
            split.Panel1.Controls.Add(_gridDoctorCategorySummary);

            Panel pnlSvcBar = new Panel();
            pnlSvcBar.Dock = DockStyle.Top;
            pnlSvcBar.Height = S(30);
            pnlSvcBar.Width = ClientSize.Width - 50;
            pnlSvcBar.BackColor = Color.FromArgb(248, 250, 252);
            split.Panel2.Controls.Add(pnlSvcBar);

            _lblDoctorSvcHeader = new Label();
            _lblDoctorSvcHeader.Text = "Chi tiết tên dịch vụ HIS của bác sĩ";
            _lblDoctorSvcHeader.Font = new Font("Segoe UI", 8.75F, FontStyle.Bold);
            _lblDoctorSvcHeader.ForeColor = Color.FromArgb(51, 65, 85);
            _lblDoctorSvcHeader.AutoSize = true;
            _lblDoctorSvcHeader.Location = new Point(6, 7);
            pnlSvcBar.Controls.Add(_lblDoctorSvcHeader);

            _btnResetDocCatFilter = CreateFlatChip("Hiện tất cả", S(84));
            _btnResetDocCatFilter.Location = new Point(pnlSvcBar.Width - S(92), S(3));
            _btnResetDocCatFilter.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _btnResetDocCatFilter.Visible = false;
            _btnResetDocCatFilter.Click += delegate
            {
                _selectedDoctorCategoryFilter = "";
                _btnResetDocCatFilter.Visible = false;
                string ptFilter = _cboPatientType.SelectedItem != null ? _cboPatientType.SelectedItem.ToString() : "Tất cả";
                RenderDoctorDetailGrids(ptFilter);
            };
            pnlSvcBar.Controls.Add(_btnResetDocCatFilter);

            _gridDoctorDetail = new BufferedDataGridView(_dpiScale);
            _gridDoctorDetail.Dock = DockStyle.Fill;
            split.Panel2.Controls.Add(_gridDoctorDetail);
            _gridDoctorDetail.BringToFront();

            _doctorDetailTabs.TabPages.Add(tabDocCat);

            // Sub-tab 2: Hourly distribution for selected doctor
            TabPage tabDocHour = new TabPage("Phân bố theo giờ");
            tabDocHour.BackColor = Color.White;
            tabDocHour.Padding = new Padding(4);

            Panel pnlHourTop = new Panel();
            pnlHourTop.Dock = DockStyle.Top;
            pnlHourTop.Height = S(32);
            pnlHourTop.Width = ClientSize.Width - 50;
            pnlHourTop.BackColor = Color.FromArgb(248, 250, 252);
            tabDocHour.Controls.Add(pnlHourTop);

            _lblDoctorShiftSummary = new Label();
            _lblDoctorShiftSummary.Text = "Hành chính: 0 ca  |  Ngoài giờ: 0 ca  |  Trực đêm: 0 ca";
            _lblDoctorShiftSummary.Font = new Font("Segoe UI", 8.5F, FontStyle.Bold);
            _lblDoctorShiftSummary.ForeColor = Color.FromArgb(30, 41, 59);
            _lblDoctorShiftSummary.AutoSize = false;
            _lblDoctorShiftSummary.AutoEllipsis = true;
            _lblDoctorShiftSummary.Location = new Point(8, 8);
            _lblDoctorShiftSummary.Size = new Size(Math.Max(S(220), pnlHourTop.Width - S(230)), S(20));
            _lblDoctorShiftSummary.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            pnlHourTop.Controls.Add(_lblDoctorShiftSummary);

            _chkShowEmptyHours = new CheckBox();
            _chkShowEmptyHours.Text = "Hiện đủ 24 giờ (kể cả 0 ca)";
            _chkShowEmptyHours.AutoSize = true;
            _chkShowEmptyHours.Checked = false;
            _chkShowEmptyHours.Font = new Font("Segoe UI", 8.25F, FontStyle.Regular);
            _chkShowEmptyHours.ForeColor = Color.FromArgb(51, 65, 85);
            _chkShowEmptyHours.Location = new Point(pnlHourTop.Width - S(208), S(7));
            _chkShowEmptyHours.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _chkShowEmptyHours.CheckedChanged += delegate
            {
                if (!string.IsNullOrEmpty(_selectedDoctorBreakdown))
                {
                    string ptFilter = _cboPatientType.SelectedItem != null ? _cboPatientType.SelectedItem.ToString() : "Tất cả";
                    List<CaseRecord> docRecs = _filteredRecords
                        .Where(r => string.Equals(r.NguoiDuyet, _selectedDoctorBreakdown, StringComparison.OrdinalIgnoreCase))
                        .ToList();
                    RenderDoctorHourlyGrids(docRecs, ptFilter);
                }
            };
            pnlHourTop.Controls.Add(_chkShowEmptyHours);

            SplitContainer splitHour = new SplitContainer();
            splitHour.Dock = DockStyle.Fill;
            splitHour.Orientation = Orientation.Horizontal;
            splitHour.SplitterDistance = S(230);
            splitHour.SplitterWidth = 6;
            tabDocHour.Controls.Add(splitHour);
            splitHour.BringToFront();

            _gridDoctorHourly = new BufferedDataGridView(_dpiScale);
            _gridDoctorHourly.Dock = DockStyle.Fill;
            _gridDoctorHourly.Cursor = Cursors.Hand;
            _gridDoctorHourly.CellClick += OnDoctorHourlyGridClick;
            splitHour.Panel1.Controls.Add(_gridDoctorHourly);

            Panel pnlHourSvcBar = new Panel();
            pnlHourSvcBar.Dock = DockStyle.Top;
            pnlHourSvcBar.Height = S(30);
            pnlHourSvcBar.Width = ClientSize.Width - 50;
            pnlHourSvcBar.BackColor = Color.FromArgb(248, 250, 252);
            splitHour.Panel2.Controls.Add(pnlHourSvcBar);

            _lblDoctorHourlyDetailHeader = new Label();
            _lblDoctorHourlyDetailHeader.Text = "Chi tiết dịch vụ theo khung giờ (bấm 1 dòng giờ phía trên để lọc)";
            _lblDoctorHourlyDetailHeader.Font = new Font("Segoe UI", 8.75F, FontStyle.Bold);
            _lblDoctorHourlyDetailHeader.ForeColor = Color.FromArgb(51, 65, 85);
            _lblDoctorHourlyDetailHeader.AutoSize = true;
            _lblDoctorHourlyDetailHeader.Location = new Point(6, 7);
            pnlHourSvcBar.Controls.Add(_lblDoctorHourlyDetailHeader);

            _btnResetDocHourFilter = CreateFlatChip("Hiện tất cả", S(84));
            _btnResetDocHourFilter.Location = new Point(pnlHourSvcBar.Width - S(92), S(3));
            _btnResetDocHourFilter.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _btnResetDocHourFilter.Visible = false;
            _btnResetDocHourFilter.Click += delegate
            {
                _selectedDoctorHourFilter = -1;
                _btnResetDocHourFilter.Visible = false;
                string ptFilter = _cboPatientType.SelectedItem != null ? _cboPatientType.SelectedItem.ToString() : "Tất cả";
                List<CaseRecord> docRecs = _filteredRecords
                    .Where(r => string.Equals(r.NguoiDuyet, _selectedDoctorBreakdown, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                RenderDoctorHourlyDetailGrid(docRecs, ptFilter);
            };
            pnlHourSvcBar.Controls.Add(_btnResetDocHourFilter);

            _gridDoctorHourlyDetail = new BufferedDataGridView(_dpiScale);
            _gridDoctorHourlyDetail.Dock = DockStyle.Fill;
            splitHour.Panel2.Controls.Add(_gridDoctorHourlyDetail);
            _gridDoctorHourlyDetail.BringToFront();

            _doctorDetailTabs.TabPages.Add(tabDocHour);

            // Sub-tab 3: Per-doctor visual charts dashboard
            TabPage tabDocChart = new TabPage("Biểu đồ BS");
            tabDocChart.BackColor = Color.FromArgb(241, 245, 249);
            tabDocChart.Padding = new Padding(0);

            _doctorChartsPanel = new StatsChartsPanel(true, _dpiScale);
            _doctorChartsPanel.Dock = DockStyle.Fill;
            tabDocChart.Controls.Add(_doctorChartsPanel);

            _doctorDetailTabs.TabPages.Add(tabDocChart);

            _tabs.TabPages.Add(tab);
        }

        private void BuildTabUltrasoundByDoctor()
        {
            TabPage tab = new TabPage("Siêu âm theo Bác sĩ");
            tab.BackColor = Color.White;
            tab.Padding = new Padding(8);

            // Panel 1: Ultrasound doctor summary list (default view)
            _pnlUsDocListView = new Panel();
            _pnlUsDocListView.Dock = DockStyle.Fill;
            tab.Controls.Add(_pnlUsDocListView);

            Panel pnlHint = new Panel();
            pnlHint.Dock = DockStyle.Top;
            pnlHint.Height = S(26);
            pnlHint.BackColor = Color.FromArgb(248, 250, 252);
            _pnlUsDocListView.Controls.Add(pnlHint);

            Label lblHint = new Label();
            lblHint.Text = "Bấm vào 1 bác sĩ để xem chi tiết các loại siêu âm & dịch vụ HIS của bác sĩ đó";
            lblHint.Font = new Font("Segoe UI", 8.5F, FontStyle.Italic);
            lblHint.ForeColor = Color.FromArgb(71, 85, 105);
            lblHint.AutoSize = true;
            lblHint.Location = new Point(6, 5);
            pnlHint.Controls.Add(lblHint);

            Panel pnlTotal = new Panel();
            pnlTotal.Dock = DockStyle.Bottom;
            pnlTotal.Height = S(30);
            pnlTotal.BackColor = Color.FromArgb(241, 245, 249);
            pnlTotal.Paint += delegate(object s, PaintEventArgs e)
            {
                using (Pen p = new Pen(Color.FromArgb(203, 213, 225)))
                    e.Graphics.DrawLine(p, 0, 0, pnlTotal.Width, 0);
            };
            _pnlUsDocListView.Controls.Add(pnlTotal);

            _lblUsDocTotalBar = new Label();
            _lblUsDocTotalBar.Text = "TỔNG SIÊU ÂM: 0 ca";
            _lblUsDocTotalBar.Font = new Font("Segoe UI", 8.5F, FontStyle.Bold);
            _lblUsDocTotalBar.ForeColor = Color.FromArgb(15, 23, 42);
            _lblUsDocTotalBar.Dock = DockStyle.Fill;
            _lblUsDocTotalBar.TextAlign = ContentAlignment.MiddleLeft;
            _lblUsDocTotalBar.Padding = new Padding(8, 0, 8, 0);
            _lblUsDocTotalBar.AutoEllipsis = true;
            pnlTotal.Controls.Add(_lblUsDocTotalBar);

            _gridUsDoctors = new BufferedDataGridView(_dpiScale);
            _gridUsDoctors.Dock = DockStyle.Fill;
            _gridUsDoctors.Cursor = Cursors.Hand;
            _gridUsDoctors.ColumnHeadersHeight = S(40);
            _gridUsDoctors.ColumnHeadersDefaultCellStyle.WrapMode = DataGridViewTriState.True;
            _gridUsDoctors.ColumnHeadersDefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
            _gridUsDoctors.CellClick += OnUsDoctorGridCellClick;
            _gridUsDoctors.CellFormatting += OnUsDoctorGridCellFormatting;
            _pnlUsDocListView.Controls.Add(_gridUsDoctors);
            _gridUsDoctors.BringToFront();

            // Panel 2: Single-doctor ultrasound detail view (hidden until a doctor is clicked)
            _pnlUsDocDetailView = new Panel();
            _pnlUsDocDetailView.Dock = DockStyle.Fill;
            _pnlUsDocDetailView.Visible = false;
            tab.Controls.Add(_pnlUsDocDetailView);

            Panel pnlBackBar = new Panel();
            pnlBackBar.Dock = DockStyle.Top;
            pnlBackBar.Height = S(40);
            pnlBackBar.Width = ClientSize.Width - 50;
            pnlBackBar.BackColor = Color.FromArgb(248, 250, 252);
            _pnlUsDocDetailView.Controls.Add(pnlBackBar);

            Button btnBack = CreateButton("← Quay lại danh sách BS siêu âm", Color.FromArgb(2, 132, 199), S(216), S(28));
            btnBack.Location = new Point(S(6), S(6));
            btnBack.Font = new Font("Segoe UI", 8.75F, FontStyle.Bold);
            btnBack.Click += delegate { ShowUsDoctorListView(); };
            pnlBackBar.Controls.Add(btnBack);

            _lblUsDocDetailHeader = new Label();
            _lblUsDocDetailHeader.Text = "Chi tiết siêu âm bác sĩ";
            _lblUsDocDetailHeader.Font = new Font("Segoe UI", 9.5F, FontStyle.Bold);
            _lblUsDocDetailHeader.ForeColor = Color.FromArgb(15, 23, 42);
            _lblUsDocDetailHeader.AutoSize = false;
            _lblUsDocDetailHeader.AutoEllipsis = true;
            _lblUsDocDetailHeader.Location = new Point(S(230), S(11));
            _lblUsDocDetailHeader.Size = new Size(Math.Max(S(180), pnlBackBar.Width - S(364)), S(22));
            _lblUsDocDetailHeader.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            pnlBackBar.Controls.Add(_lblUsDocDetailHeader);

            Button btnCopyDoc = CreateFlatChip("Copy chi tiết SA", S(118));
            btnCopyDoc.Height = S(28);
            btnCopyDoc.Location = new Point(pnlBackBar.Width - S(126), S(6));
            btnCopyDoc.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            btnCopyDoc.Click += delegate { CopyUsDoctorDetailToClipboard(); };
            pnlBackBar.Controls.Add(btnCopyDoc);

            SplitContainer split = new SplitContainer();
            split.Dock = DockStyle.Fill;
            split.Orientation = Orientation.Horizontal;
            split.SplitterDistance = S(205);
            split.SplitterWidth = 6;
            _pnlUsDocDetailView.Controls.Add(split);
            split.BringToFront();

            _gridUsDocCategorySummary = new BufferedDataGridView(_dpiScale);
            _gridUsDocCategorySummary.Dock = DockStyle.Fill;
            _gridUsDocCategorySummary.Cursor = Cursors.Hand;
            _gridUsDocCategorySummary.CellClick += OnUsDocCategoryGridClick;
            split.Panel1.Controls.Add(_gridUsDocCategorySummary);

            Panel pnlSvcBar = new Panel();
            pnlSvcBar.Dock = DockStyle.Top;
            pnlSvcBar.Height = S(30);
            pnlSvcBar.Width = ClientSize.Width - 50;
            pnlSvcBar.BackColor = Color.FromArgb(248, 250, 252);
            split.Panel2.Controls.Add(pnlSvcBar);

            _lblUsDocSvcHeader = new Label();
            _lblUsDocSvcHeader.Text = "Chi tiết tên dịch vụ Siêu âm HIS của bác sĩ";
            _lblUsDocSvcHeader.Font = new Font("Segoe UI", 8.75F, FontStyle.Bold);
            _lblUsDocSvcHeader.ForeColor = Color.FromArgb(51, 65, 85);
            _lblUsDocSvcHeader.AutoSize = true;
            _lblUsDocSvcHeader.Location = new Point(6, 7);
            pnlSvcBar.Controls.Add(_lblUsDocSvcHeader);

            _btnResetUsDocCatFilter = CreateFlatChip("Hiện tất cả", S(84));
            _btnResetUsDocCatFilter.Location = new Point(pnlSvcBar.Width - S(92), S(3));
            _btnResetUsDocCatFilter.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _btnResetUsDocCatFilter.Visible = false;
            _btnResetUsDocCatFilter.Click += delegate
            {
                _selectedUsDocCatFilter = "";
                _btnResetUsDocCatFilter.Visible = false;
                string ptFilter = _cboPatientType.SelectedItem != null ? _cboPatientType.SelectedItem.ToString() : "Tất cả";
                RenderUsDoctorDetailGrids(ptFilter);
            };
            pnlSvcBar.Controls.Add(_btnResetUsDocCatFilter);

            _gridUsDocDetail = new BufferedDataGridView(_dpiScale);
            _gridUsDocDetail.Dock = DockStyle.Fill;
            split.Panel2.Controls.Add(_gridUsDocDetail);
            _gridUsDocDetail.BringToFront();

            _tabs.TabPages.Add(tab);
        }

        private void BuildTabXQuang()
        {
            TabPage tab = new TabPage("Phân loại X-Quang");
            tab.BackColor = Color.White;
            tab.Padding = new Padding(8);

            SplitContainer split = new SplitContainer();
            split.Dock = DockStyle.Fill;
            split.Orientation = Orientation.Horizontal;
            split.SplitterDistance = S(170);
            split.SplitterWidth = 6;
            tab.Controls.Add(split);

            _gridXqTypes = new BufferedDataGridView(_dpiScale);
            _gridXqTypes.Dock = DockStyle.Fill;
            _gridXqTypes.CellClick += OnXqTypesGridClick;
            split.Panel1.Controls.Add(_gridXqTypes);

            Panel pnlDetailBar = new Panel();
            pnlDetailBar.Dock = DockStyle.Top;
            pnlDetailBar.Height = S(30);
            pnlDetailBar.Width = ClientSize.Width - 50;
            pnlDetailBar.BackColor = Color.FromArgb(248, 250, 252);
            split.Panel2.Controls.Add(pnlDetailBar);

            _lblXqDetailHeader = new Label();
            _lblXqDetailHeader.Text = "Chi tiết dịch vụ X-Quang theo tên HIS & bác sĩ duyệt";
            _lblXqDetailHeader.UseMnemonic = false;
            _lblXqDetailHeader.Font = new Font("Segoe UI", 8.75F, FontStyle.Bold);
            _lblXqDetailHeader.ForeColor = Color.FromArgb(51, 65, 85);
            _lblXqDetailHeader.AutoSize = true;
            _lblXqDetailHeader.Location = new Point(6, 7);
            pnlDetailBar.Controls.Add(_lblXqDetailHeader);

            _btnResetXqFilter = CreateFlatChip("Hiện tất cả", S(84));
            _btnResetXqFilter.Location = new Point(pnlDetailBar.Width - S(92), S(3));
            _btnResetXqFilter.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _btnResetXqFilter.Visible = false;
            _btnResetXqFilter.Click += delegate
            {
                _selectedXqTypeDrilldown = "";
                _btnResetXqFilter.Visible = false;
                RenderXQuangDetailGrid();
            };
            pnlDetailBar.Controls.Add(_btnResetXqFilter);

            _gridXqDetail = new BufferedDataGridView(_dpiScale);
            _gridXqDetail.Dock = DockStyle.Fill;
            split.Panel2.Controls.Add(_gridXqDetail);
            _gridXqDetail.BringToFront();

            _tabs.TabPages.Add(tab);
        }

        private void BuildTabUltrasound()
        {
            TabPage tab = new TabPage("Siêu âm");
            tab.BackColor = Color.White;
            tab.Padding = new Padding(6);

            Panel pnlUsSummaryBar = new Panel();
            pnlUsSummaryBar.Dock = DockStyle.Top;
            pnlUsSummaryBar.Height = S(46);
            pnlUsSummaryBar.Padding = new Padding(0, 0, 0, S(4));
            pnlUsSummaryBar.BackColor = Color.White;
            tab.Controls.Add(pnlUsSummaryBar);

            TableLayoutPanel usCards = new TableLayoutPanel();
            usCards.Dock = DockStyle.Fill;
            usCards.ColumnCount = 4;
            usCards.RowCount = 1;
            usCards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25f));
            usCards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25f));
            usCards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25f));
            usCards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25f));
            pnlUsSummaryBar.Controls.Add(usCards);

            _pnlUsCardAll = CreateClickableUsCard(
                "TỔNG SIÊU ÂM (GỒM CẢ TIM)", "0", "0 BN • SA Tim: 0",
                Color.FromArgb(2, 132, 199), ShiftFilter.UsBucketAll,
                out _lblUsCardAllTitle, out _lblUsCardAllVal, out _lblUsCardAllSub);
            _pnlUsCard0To6 = CreateClickableUsCard(
                "GIỜ TRỰC (0h - 6h)", "0", "0.0% tổng SA",
                Color.FromArgb(124, 58, 237), ShiftFilter.UsBucketDuty0To6,
                out _lblUsCard0To6Title, out _lblUsCard0To6Val, out _lblUsCard0To6Sub);
            _pnlUsCard6To7 = CreateClickableUsCard(
                "NGOÀI GIỜ (6h - 7h)", "0", "0.0% tổng SA",
                Color.FromArgb(217, 119, 6), ShiftFilter.UsBucketAfter6To7,
                out _lblUsCard6To7Title, out _lblUsCard6To7Val, out _lblUsCard6To7Sub);
            _pnlUsCardAfter7 = CreateClickableUsCard(
                "HÀNH CHÍNH (SAU 7h)", "0", "0.0% tổng SA",
                Color.FromArgb(5, 150, 105), ShiftFilter.UsBucketOfficeAfter7,
                out _lblUsCardAfter7Title, out _lblUsCardAfter7Val, out _lblUsCardAfter7Sub);

            usCards.Controls.Add(_pnlUsCardAll, 0, 0);
            usCards.Controls.Add(_pnlUsCard0To6, 1, 0);
            usCards.Controls.Add(_pnlUsCard6To7, 2, 0);
            usCards.Controls.Add(_pnlUsCardAfter7, 3, 0);
            UpdateUsSummaryCardHighlights();

            SplitContainer split = new SplitContainer();
            split.Dock = DockStyle.Fill;
            split.Orientation = Orientation.Horizontal;
            split.SplitterDistance = S(162);
            split.SplitterWidth = 5;
            tab.Controls.Add(split);
            split.BringToFront();

            _gridUsTypes = new BufferedDataGridView(_dpiScale);
            _gridUsTypes.Dock = DockStyle.Fill;
            _gridUsTypes.Cursor = Cursors.Hand;
            _gridUsTypes.ColumnHeadersHeight = S(36);
            _gridUsTypes.ColumnHeadersDefaultCellStyle.WrapMode = DataGridViewTriState.True;
            _gridUsTypes.ColumnHeadersDefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
            _gridUsTypes.CellClick += OnUsTypesGridClick;
            _gridUsTypes.CellFormatting += OnUsTypesGridCellFormatting;
            split.Panel1.Controls.Add(_gridUsTypes);

            Panel pnlDetailBar = new Panel();
            pnlDetailBar.Dock = DockStyle.Top;
            pnlDetailBar.Height = S(28);
            pnlDetailBar.Width = ClientSize.Width - 50;
            pnlDetailBar.BackColor = Color.FromArgb(248, 250, 252);
            split.Panel2.Controls.Add(pnlDetailBar);

            _lblUsDetailHeader = new Label();
            _lblUsDetailHeader.Text = "Chi tiết dịch vụ Siêu âm theo tên HIS & bác sĩ duyệt (bấm ô giờ hoặc dòng loại ở trên để lọc)";
            _lblUsDetailHeader.UseMnemonic = false;
            _lblUsDetailHeader.Font = new Font("Segoe UI", 8.5F, FontStyle.Bold);
            _lblUsDetailHeader.ForeColor = Color.FromArgb(51, 65, 85);
            _lblUsDetailHeader.AutoSize = true;
            _lblUsDetailHeader.Location = new Point(6, 6);
            pnlDetailBar.Controls.Add(_lblUsDetailHeader);

            _btnResetUsFilter = CreateFlatChip("Hiện tất cả", S(80));
            _btnResetUsFilter.Height = S(22);
            _btnResetUsFilter.Location = new Point(pnlDetailBar.Width - S(88), S(3));
            _btnResetUsFilter.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _btnResetUsFilter.Visible = false;
            _btnResetUsFilter.Click += delegate
            {
                _selectedUsTypeDrilldown = "";
                _selectedUsTimeBucketDrilldown = ShiftFilter.UsBucketAll;
                _btnResetUsFilter.Visible = false;
                UpdateUsSummaryCardHighlights();
                RenderUltrasoundDetailGrid();
            };
            pnlDetailBar.Controls.Add(_btnResetUsFilter);

            _gridUsDetail = new BufferedDataGridView(_dpiScale);
            _gridUsDetail.Dock = DockStyle.Fill;
            split.Panel2.Controls.Add(_gridUsDetail);
            _gridUsDetail.BringToFront();

            _tabs.TabPages.Add(tab);
        }

        private Panel CreateClickableUsCard(string title, string value, string sub, Color accent, string bucketKey, out Label titleLabel, out Label valueLabel, out Label subLabel)
        {
            Panel outer = new Panel();
            outer.Dock = DockStyle.Fill;
            outer.Margin = new Padding(0, 0, S(6), 0);
            outer.BackColor = Color.FromArgb(248, 250, 252);
            outer.Cursor = Cursors.Hand;
            outer.Tag = bucketKey;
            outer.Paint += delegate(object s, PaintEventArgs e)
            {
                Control ctrl = (Control)s;
                bool active = (_selectedUsTimeBucketDrilldown == bucketKey);
                Color bCol = active ? accent : Color.FromArgb(226, 232, 240);
                float bW = active ? 2f : 1f;
                using (Pen border = new Pen(bCol, bW))
                    e.Graphics.DrawRectangle(border, 0, 0, ctrl.Width - 1, ctrl.Height - 1);
                using (SolidBrush br = new SolidBrush(accent))
                    e.Graphics.FillRectangle(br, 0, 0, S(4), ctrl.Height);
            };

            Label valRef = new Label();
            valRef.Text = value;
            valRef.UseMnemonic = false;
            valRef.Font = _kpiValueFont;
            valRef.ForeColor = accent;
            valRef.AutoSize = false;
            valRef.TextAlign = ContentAlignment.MiddleRight;
            valRef.Cursor = Cursors.Hand;

            Label titleRef = new Label();
            titleRef.Text = title;
            titleRef.UseMnemonic = false;
            titleRef.Font = _kpiTitleFont;
            titleRef.ForeColor = Color.FromArgb(71, 85, 105);
            titleRef.AutoSize = false;
            titleRef.AutoEllipsis = true;
            titleRef.Cursor = Cursors.Hand;

            Label subRef = new Label();
            subRef.Text = sub;
            subRef.UseMnemonic = false;
            subRef.Font = _kpiSubFont;
            subRef.ForeColor = Color.FromArgb(100, 116, 139);
            subRef.AutoSize = false;
            subRef.AutoEllipsis = true;
            subRef.Cursor = Cursors.Hand;

            outer.Controls.Add(valRef);
            outer.Controls.Add(titleRef);
            outer.Controls.Add(subRef);
            valRef.BringToFront();

            Action layoutCard = delegate
            {
                int w = outer.ClientSize.Width;
                int h = outer.ClientSize.Height;
                if (w <= 0 || h <= 0) return;
                int padL = S(9);
                int padR = S(8);
                int gap = S(6);
                Size valSz = TextRenderer.MeasureText(
                    valRef.Text ?? "0",
                    valRef.Font,
                    new Size(int.MaxValue, int.MaxValue),
                    TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
                int maxValW = Math.Max(S(46), w / 2);
                int valW = Math.Max(S(38), Math.Min(maxValW, valSz.Width + S(8)));
                int valX = Math.Max(padL + S(44), w - padR - valW);
                int actualValW = Math.Max(S(30), w - padR - valX);
                valRef.SetBounds(valX, S(2), actualValW, Math.Max(S(20), h - S(4)));
                int leftW = Math.Max(S(36), valX - padL - gap);
                int titleH = Math.Max(S(14), (h - S(8)) / 2);
                titleRef.SetBounds(padL, S(4), leftW, titleH);
                subRef.SetBounds(padL, S(4) + titleH, leftW, Math.Max(S(12), h - S(6) - titleH));
            };
            outer.Resize += delegate { layoutCard(); };
            outer.HandleCreated += delegate { layoutCard(); };
            valRef.TextChanged += delegate { layoutCard(); };
            outer.Tag = bucketKey;

            EventHandler clickHandler = delegate
            {
                SelectUsTimeBucketFilter(bucketKey);
            };
            outer.Click += clickHandler;
            titleRef.Click += clickHandler;
            subRef.Click += clickHandler;
            valRef.Click += clickHandler;

            titleLabel = titleRef;
            valueLabel = valRef;
            subLabel = subRef;
            return outer;
        }

        private void SelectUsTimeBucketFilter(string bucketKey)
        {
            if (bucketKey != ShiftFilter.UsBucketAll && _selectedUsTimeBucketDrilldown == bucketKey)
                _selectedUsTimeBucketDrilldown = ShiftFilter.UsBucketAll;
            else
                _selectedUsTimeBucketDrilldown = bucketKey ?? ShiftFilter.UsBucketAll;

            UpdateUsSummaryCardHighlights();
            RenderUltrasoundDetailGrid();
        }

        private void UpdateUsSummaryCardHighlights()
        {
            Panel[] cards = new Panel[] { _pnlUsCardAll, _pnlUsCard0To6, _pnlUsCard6To7, _pnlUsCardAfter7 };
            for (int i = 0; i < cards.Length; i++)
            {
                if (cards[i] == null) continue;
                string key = cards[i].Tag as string;
                bool active = (_selectedUsTimeBucketDrilldown == key);
                cards[i].BackColor = active ? Color.FromArgb(240, 249, 255) : Color.FromArgb(248, 250, 252);
                cards[i].Invalidate();
            }
        }

        private void BuildTabMatrix()
        {
            TabPage tab = new TabPage("Ma trận toàn khoa");
            tab.BackColor = Color.White;
            tab.Padding = new Padding(8);

            Panel pnlHint = new Panel();
            pnlHint.Dock = DockStyle.Top;
            pnlHint.Height = S(26);
            pnlHint.BackColor = Color.FromArgb(248, 250, 252);
            tab.Controls.Add(pnlHint);

            Label lblHint = new Label();
            lblHint.Text = "Ma trận phân loại chi tiết toàn khoa — bấm vào 1 bác sĩ để mở chi tiết dịch vụ HIS của bác sĩ đó";
            lblHint.Font = new Font("Segoe UI", 8.5F, FontStyle.Italic);
            lblHint.ForeColor = Color.FromArgb(71, 85, 105);
            lblHint.AutoSize = true;
            lblHint.Location = new Point(6, 5);
            pnlHint.Controls.Add(lblHint);

            Panel pnlTotal = new Panel();
            pnlTotal.Dock = DockStyle.Bottom;
            pnlTotal.Height = S(30);
            pnlTotal.BackColor = Color.FromArgb(241, 245, 249);
            pnlTotal.Paint += delegate(object s, PaintEventArgs e)
            {
                using (Pen p = new Pen(Color.FromArgb(203, 213, 225)))
                    e.Graphics.DrawLine(p, 0, 0, pnlTotal.Width, 0);
            };
            tab.Controls.Add(pnlTotal);

            _lblMatrixTotalBar = new Label();
            _lblMatrixTotalBar.Text = "TỔNG CỘNG: 0 ca";
            _lblMatrixTotalBar.Font = new Font("Segoe UI", 8.5F, FontStyle.Bold);
            _lblMatrixTotalBar.ForeColor = Color.FromArgb(15, 23, 42);
            _lblMatrixTotalBar.Dock = DockStyle.Fill;
            _lblMatrixTotalBar.TextAlign = ContentAlignment.MiddleLeft;
            _lblMatrixTotalBar.Padding = new Padding(8, 0, 8, 0);
            _lblMatrixTotalBar.AutoEllipsis = true;
            pnlTotal.Controls.Add(_lblMatrixTotalBar);

            _gridMatrix = new BufferedDataGridView(_dpiScale);
            _gridMatrix.Dock = DockStyle.Fill;
            _gridMatrix.Cursor = Cursors.Hand;
            _gridMatrix.ColumnHeadersHeight = S(40);
            _gridMatrix.ColumnHeadersDefaultCellStyle.WrapMode = DataGridViewTriState.True;
            _gridMatrix.ColumnHeadersDefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
            _gridMatrix.CellClick += OnMatrixGridCellClick;
            _gridMatrix.CellFormatting += OnMatrixGridCellFormatting;
            tab.Controls.Add(_gridMatrix);
            _gridMatrix.BringToFront();

            _tabs.TabPages.Add(tab);
        }

        private void BuildTabDaily()
        {
            TabPage tab = new TabPage("Theo ngày");
            tab.BackColor = Color.White;
            tab.Padding = new Padding(8);

            SplitContainer split = new SplitContainer();
            split.Dock = DockStyle.Fill;
            split.Orientation = Orientation.Horizontal;
            split.SplitterDistance = S(240);
            split.SplitterWidth = 6;
            tab.Controls.Add(split);

            _gridDaily = new BufferedDataGridView(_dpiScale);
            _gridDaily.Dock = DockStyle.Fill;
            _gridDaily.Cursor = Cursors.Hand;
            _gridDaily.CellClick += OnDailyGridCellClick;
            split.Panel1.Controls.Add(_gridDaily);

            Panel pnlDetailBar = new Panel();
            pnlDetailBar.Dock = DockStyle.Top;
            pnlDetailBar.Height = S(30);
            pnlDetailBar.Width = ClientSize.Width - 50;
            pnlDetailBar.BackColor = Color.FromArgb(248, 250, 252);
            split.Panel2.Controls.Add(pnlDetailBar);

            _lblDailyDetailHeader = new Label();
            _lblDailyDetailHeader.Text = "Chi tiết theo ngày & bác sĩ duyệt (bấm 1 ngày phía trên để lọc)";
            _lblDailyDetailHeader.UseMnemonic = false;
            _lblDailyDetailHeader.Font = new Font("Segoe UI", 8.75F, FontStyle.Bold);
            _lblDailyDetailHeader.ForeColor = Color.FromArgb(51, 65, 85);
            _lblDailyDetailHeader.AutoSize = true;
            _lblDailyDetailHeader.Location = new Point(6, 7);
            pnlDetailBar.Controls.Add(_lblDailyDetailHeader);

            _btnResetDailyFilter = CreateFlatChip("Hiện tất cả", S(84));
            _btnResetDailyFilter.Location = new Point(pnlDetailBar.Width - S(92), S(3));
            _btnResetDailyFilter.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _btnResetDailyFilter.Visible = false;
            _btnResetDailyFilter.Click += delegate
            {
                _selectedDailyDateKey = "";
                _btnResetDailyFilter.Visible = false;
                string ptFilter = _cboPatientType.SelectedItem != null ? _cboPatientType.SelectedItem.ToString() : "Tất cả";
                RenderDailyDetailGrid(ptFilter);
            };
            pnlDetailBar.Controls.Add(_btnResetDailyFilter);

            _gridDailyDoctors = new BufferedDataGridView(_dpiScale);
            _gridDailyDoctors.Dock = DockStyle.Fill;
            split.Panel2.Controls.Add(_gridDailyDoctors);
            _gridDailyDoctors.BringToFront();

            _tabs.TabPages.Add(tab);
        }

        private void BuildTabCharts()
        {
            TabPage tab = new TabPage("Biểu đồ");
            tab.BackColor = Color.FromArgb(241, 245, 249);
            tab.Padding = new Padding(0);

            _chartsPanel = new StatsChartsPanel(false, _dpiScale);
            _chartsPanel.Dock = DockStyle.Fill;
            tab.Controls.Add(_chartsPanel);

            _tabs.TabPages.Add(tab);
        }

        private void BuildTabServiceDetail()
        {
            TabPage tab = new TabPage("Chi tiết Dịch vụ");
            tab.BackColor = Color.White;
            tab.Padding = new Padding(8);

            _gridServiceDetail = new BufferedDataGridView(_dpiScale);
            _gridServiceDetail.Dock = DockStyle.Fill;
            tab.Controls.Add(_gridServiceDetail);

            _tabs.TabPages.Add(tab);
        }

        private Panel CreateKpiCard(string title, string value, string sub, Color accent, out Label titleLabel, out Label valueLabel, out Label subLabel)
        {
            Panel outer = new Panel();
            outer.Dock = DockStyle.Fill;
            outer.Margin = new Padding(0, 0, S(6), 0);
            outer.BackColor = Color.White;
            outer.Tag = accent;
            outer.Paint += delegate(object s, PaintEventArgs e)
            {
                Control ctrl = (Control)s;
                Color barColor = (ctrl.Tag is Color) ? (Color)ctrl.Tag : accent;
                using (Pen border = new Pen(Color.FromArgb(226, 232, 240)))
                    e.Graphics.DrawRectangle(border, 0, 0, ctrl.Width - 1, ctrl.Height - 1);
                using (SolidBrush br = new SolidBrush(barColor))
                    e.Graphics.FillRectangle(br, 0, 0, S(3), ctrl.Height);
            };

            Label valRef = new Label();
            valRef.Text = value;
            valRef.UseMnemonic = false;
            valRef.Font = _kpiValueFont;
            valRef.ForeColor = Color.FromArgb(15, 23, 42);
            valRef.AutoSize = false;
            valRef.TextAlign = ContentAlignment.MiddleRight;

            Label titleRef = new Label();
            titleRef.Text = title;
            titleRef.UseMnemonic = false;
            titleRef.Font = _kpiTitleFont;
            titleRef.ForeColor = Color.FromArgb(71, 85, 105);
            titleRef.AutoSize = false;
            titleRef.AutoEllipsis = true;

            Label subRef = new Label();
            subRef.Text = sub;
            subRef.UseMnemonic = false;
            subRef.Font = _kpiSubFont;
            subRef.ForeColor = Color.FromArgb(100, 116, 139);
            subRef.AutoSize = false;
            subRef.AutoEllipsis = true;

            outer.Controls.Add(valRef);
            outer.Controls.Add(titleRef);
            outer.Controls.Add(subRef);
            valRef.BringToFront();

            Action layoutCard = delegate
            {
                int w = outer.ClientSize.Width;
                int h = outer.ClientSize.Height;
                if (w <= 0 || h <= 0) return;
                int padL = S(9);
                int padR = S(8);
                int gap = S(6);
                Size valSz = TextRenderer.MeasureText(
                    valRef.Text ?? "0",
                    valRef.Font,
                    new Size(int.MaxValue, int.MaxValue),
                    TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
                int maxValW = Math.Max(S(46), w / 2);
                int valW = Math.Max(S(38), Math.Min(maxValW, valSz.Width + S(8)));
                int valX = Math.Max(padL + S(44), w - padR - valW);
                int actualValW = Math.Max(S(30), w - padR - valX);
                valRef.SetBounds(valX, S(2), actualValW, Math.Max(S(20), h - S(4)));
                int leftW = Math.Max(S(36), valX - padL - gap);
                int titleH = Math.Max(S(14), (h - S(8)) / 2);
                titleRef.SetBounds(padL, S(4), leftW, titleH);
                subRef.SetBounds(padL, S(4) + titleH, leftW, Math.Max(S(12), h - S(6) - titleH));
            };
            outer.Resize += delegate { layoutCard(); };
            outer.HandleCreated += delegate { layoutCard(); };
            valRef.TextChanged += delegate { layoutCard(); };

            titleLabel = titleRef;
            valueLabel = valRef;
            subLabel = subRef;
            return outer;
        }

        private void SetKpiCard(Panel card, Label titleLbl, Label valLbl, Label subLbl, string title, string value, string sub, Color accent)
        {
            if (titleLbl != null) titleLbl.Text = title;
            if (valLbl != null) valLbl.Text = value;
            if (subLbl != null) subLbl.Text = sub;
            if (card != null)
            {
                card.Tag = accent;
                card.Invalidate();
            }
        }

        private void UpdateKpiStripForActiveTab()
        {
            if (_kpiCard1 == null || _kpiCard2 == null || _kpiCard3 == null || _kpiCard4 == null)
                return;

            string ptFilter = (_cboPatientType != null && _cboPatientType.SelectedItem != null)
                ? _cboPatientType.SelectedItem.ToString()
                : "Tất cả";
            string shiftFilter = (_cboShift != null && _cboShift.SelectedItem != null)
                ? _cboShift.SelectedItem.ToString()
                : ShiftFilter.All;
            string shiftNote = (shiftFilter != ShiftFilter.All) ? " • đã lọc giờ" : "";

            List<CaseRecord> allRecs = _filteredRecords ?? new List<CaseRecord>();
            int allTotal = allRecs.Sum(r => GetEffectiveCount(r, ptFilter));
            int tabIdx = (_tabs != null) ? _tabs.SelectedIndex : 0;

            if (tabIdx == 1 || tabIdx == 3)
            {
                List<CaseRecord> usRecs = allRecs.Where(r => r.IsUltrasound).ToList();
                int usTotal = usRecs.Sum(r => GetEffectiveCount(r, ptFilter));
                int usDocs = usRecs.Select(r => r.NguoiDuyet).Distinct(StringComparer.OrdinalIgnoreCase).Count();
                int usOut = usRecs.Sum(r => ptFilter == "Nội trú" ? 0 : r.LuotNgoaiTru);
                int usIn = usRecs.Sum(r => ptFilter == "Ngoại trú" ? 0 : r.LuotNoiTru);
                int saTim = usRecs.Where(r => r.LoaiSieuAm == "Siêu âm Tim").Sum(r => GetEffectiveCount(r, ptFilter));
                int saTq = usTotal - saTim;
                double usPct = allTotal > 0 ? (usTotal * 100.0 / allTotal) : 0.0;

                SetKpiCard(_kpiCard1, _kpiTotalTitle, _kpiTotalVal, _kpiTotalSub,
                    "TỔNG SIÊU ÂM ĐÃ DUYỆT", usTotal.ToString("N0"),
                    "Chỉ định SA đã duyệt (gồm Tim)" + shiftNote,
                    Color.FromArgb(2, 132, 199));
                SetKpiCard(_kpiCard2, _kpiDoctorsTitle, _kpiDoctorsVal, _kpiDoctorsSub,
                    "BÁC SĨ DUYỆT SIÊU ÂM", usDocs.ToString("N0"),
                    "BS duyệt Siêu âm",
                    Color.FromArgb(99, 102, 241));
                SetKpiCard(_kpiCard3, _kpiOutInTitle, _kpiOutInVal, _kpiOutInSub,
                    "SA NGOẠI TRÚ / NỘI TRÚ", usOut.ToString("N0") + " / " + usIn.ToString("N0"),
                    "Ca siêu âm đã duyệt",
                    Color.FromArgb(16, 185, 129));
                SetKpiCard(_kpiCard4, _kpiUsTitle, _kpiUsVal, _kpiUsSub,
                    "SA TQ / SA TIM ĐÃ DUYỆT", saTq.ToString("N0") + " / " + saTim.ToString("N0"),
                    usPct.ToString("0.0", CultureInfo.InvariantCulture) + "% tổng ca CĐHA",
                    Color.FromArgb(217, 119, 6));
                return;
            }

            if (tabIdx == 4)
            {
                List<CaseRecord> xqRecs = allRecs.Where(r => r.GroupBucket == "X-Quang").ToList();
                int xqTotal = xqRecs.Sum(r => GetEffectiveCount(r, ptFilter));
                int xqDocs = xqRecs.Select(r => r.NguoiDuyet).Distinct(StringComparer.OrdinalIgnoreCase).Count();
                int xqOut = xqRecs.Sum(r => ptFilter == "Nội trú" ? 0 : r.LuotNgoaiTru);
                int xqIn = xqRecs.Sum(r => ptFilter == "Ngoại trú" ? 0 : r.LuotNoiTru);
                int xqKts = xqRecs.Where(r => r.LoaiXQuang == "X-Quang (KTS)").Sum(r => GetEffectiveCount(r, ptFilter));
                int xqOther = xqTotal - xqKts;
                double xqPct = allTotal > 0 ? (xqTotal * 100.0 / allTotal) : 0.0;

                SetKpiCard(_kpiCard1, _kpiTotalTitle, _kpiTotalVal, _kpiTotalSub,
                    "TỔNG X-QUANG ĐÃ DUYỆT", xqTotal.ToString("N0"),
                    "Chỉ định XQ đã duyệt" + shiftNote,
                    Color.FromArgb(2, 132, 199));
                SetKpiCard(_kpiCard2, _kpiDoctorsTitle, _kpiDoctorsVal, _kpiDoctorsSub,
                    "BÁC SĨ DUYỆT X-QUANG", xqDocs.ToString("N0"),
                    "BS duyệt X-Quang",
                    Color.FromArgb(99, 102, 241));
                SetKpiCard(_kpiCard3, _kpiOutInTitle, _kpiOutInVal, _kpiOutInSub,
                    "XQ NGOẠI TRÚ / NỘI TRÚ", xqOut.ToString("N0") + " / " + xqIn.ToString("N0"),
                    "Ca X-Quang đã duyệt",
                    Color.FromArgb(16, 185, 129));
                SetKpiCard(_kpiCard4, _kpiUsTitle, _kpiUsVal, _kpiUsSub,
                    "XQ (KTS) / XQ KHÁC", xqKts.ToString("N0") + " / " + xqOther.ToString("N0"),
                    xqPct.ToString("0.0", CultureInfo.InvariantCulture) + "% tổng ca CĐHA",
                    Color.FromArgb(13, 148, 136));
                return;
            }

            int uniquePatients = ShiftFilter.CountUniquePatients(allRecs);
            int outCases = allRecs.Sum(r => ptFilter == "Nội trú" ? 0 : r.LuotNgoaiTru);
            int inCases = allRecs.Sum(r => ptFilter == "Ngoại trú" ? 0 : r.LuotNoiTru);
            int doctorCount = allRecs.Select(r => r.NguoiDuyet).Distinct(StringComparer.OrdinalIgnoreCase).Count();
            int usCases = allRecs.Where(r => r.GroupBucket == "Siêu âm").Sum(r => GetEffectiveCount(r, ptFilter));
            double usAllPct = allTotal > 0 ? (usCases * 100.0 / allTotal) : 0.0;

            SetKpiCard(_kpiCard1, _kpiTotalTitle, _kpiTotalVal, _kpiTotalSub,
                "TỔNG CA ĐÃ DUYỆT", allTotal.ToString("N0"),
                "Chỉ định đã duyệt (" + uniquePatients.ToString("N0") + " BN)" + shiftNote,
                Color.FromArgb(2, 132, 199));
            SetKpiCard(_kpiCard2, _kpiDoctorsTitle, _kpiDoctorsVal, _kpiDoctorsSub,
                "SỐ BÁC SĨ DUYỆT", doctorCount.ToString("N0"),
                "Trong danh sách lọc",
                Color.FromArgb(99, 102, 241));
            SetKpiCard(_kpiCard3, _kpiOutInTitle, _kpiOutInVal, _kpiOutInSub,
                "NGOẠI TRÚ / NỘI TRÚ", outCases.ToString("N0") + " / " + inCases.ToString("N0"),
                "Phân tách ca đã duyệt",
                Color.FromArgb(16, 185, 129));
            SetKpiCard(_kpiCard4, _kpiUsTitle, _kpiUsVal, _kpiUsSub,
                "TỔNG SIÊU ÂM ĐÃ DUYỆT", usCases.ToString("N0"),
                "Gồm Tim • " + usAllPct.ToString("0.0", CultureInfo.InvariantCulture) + "% tổng ca",
                Color.FromArgb(217, 119, 6));
        }

        private static Button CreateButton(string text, Color bg, int width, int height)
        {
            Button btn = new Button();
            btn.Text = text;
            btn.Size = new Size(width, height);
            btn.Padding = Padding.Empty;
            btn.FlatStyle = FlatStyle.Flat;
            btn.FlatAppearance.BorderSize = 0;
            btn.BackColor = bg;
            btn.ForeColor = Color.White;
            btn.Font = new Font("Segoe UI", 9F, FontStyle.Bold);
            btn.Cursor = Cursors.Hand;
            return btn;
        }

        private Button CreateFlatChip(string text, int width)
        {
            Button btn = new Button();
            btn.Text = text;
            btn.Size = new Size(width, S(23));
            btn.Padding = Padding.Empty;
            btn.TextAlign = ContentAlignment.MiddleCenter;
            btn.UseCompatibleTextRendering = false;
            btn.FlatStyle = FlatStyle.Flat;
            btn.FlatAppearance.BorderColor = Color.FromArgb(203, 213, 225);
            btn.FlatAppearance.BorderSize = 1;
            btn.BackColor = Color.FromArgb(248, 250, 252);
            btn.ForeColor = Color.FromArgb(30, 41, 59);
            btn.Font = new Font("Segoe UI", 8.25F, FontStyle.Regular);
            btn.Cursor = Cursors.Hand;
            return btn;
        }

        private void SetTopCardCollapsed(bool collapsed)
        {
            _topCardCollapsed = collapsed;
            if (_btnToggleCompact != null)
                _btnToggleCompact.Text = collapsed ? "▼" : "▲";

            Control[] collapsible = new Control[]
            {
                _chkFilterCdhaOnHis, _btnPickCdhaGroups, _chkShowFloating, _chkFastHiddenExport, _pnlExportTime,
                _lblDoc, _cboDoctor, _btnOnlyMe,
                _lblGrp, _cboGroup,
                _lblUs, _cboUsType,
                _lblPt, _cboPatientType,
                _lblShift, _cboShift,
                _lblSearch, _txtSearchService
            };
            for (int i = 0; i < collapsible.Length; i++)
            {
                if (collapsible[i] != null)
                    collapsible[i].Visible = !collapsed;
            }
            if (_pnlTop != null)
                _pnlTop.Height = collapsed ? S(40) : S(102);
            LayoutTopCard();
            if (_cardFetch != null) _cardFetch.Invalidate();
        }

        private void LayoutTopCard()
        {
            if (_cardFetch == null || _btnOpenExcel == null || _btnFetchHis == null || _btnToggleCompact == null)
                return;

            int cardW = _cardFetch.ClientSize.Width;
            if (cardW < S(400)) cardW = S(880);
            int padX = S(8);
            int gap = S(4);

            // Row 1 (y = S(4), h = S(25))
            int r1Y = S(4);
            int r1H = S(25);
            int r1LblY = r1Y + S(5);

            int toggleX = cardW - padX - _btnToggleCompact.Width;
            _btnToggleCompact.SetBounds(toggleX, r1Y, _btnToggleCompact.Width, r1H);

            int openX = toggleX - gap - _btnOpenExcel.Width;
            _btnOpenExcel.SetBounds(openX, r1Y, _btnOpenExcel.Width, r1H);

            int rightBeforeFetch = openX;
            if (_btnCancelFetch != null && _btnCancelFetch.Visible)
            {
                int cancelX = openX - gap - _btnCancelFetch.Width;
                _btnCancelFetch.SetBounds(cancelX, r1Y, _btnCancelFetch.Width, r1H);
                rightBeforeFetch = cancelX;
            }

            int fetchX = rightBeforeFetch - gap - _btnFetchHis.Width;
            _btnFetchHis.SetBounds(fetchX, r1Y, _btnFetchHis.Width, r1H);

            int lx = padX;
            _lblFrom.Location = new Point(lx, r1LblY);
            lx += _lblFrom.PreferredWidth + S(3);
            _dtFrom.SetBounds(lx, r1Y + S(1), S(88), S(23));
            lx += _dtFrom.Width + S(6);

            _lblTo.Location = new Point(lx, r1LblY);
            lx += _lblTo.PreferredWidth + S(3);
            _dtTo.SetBounds(lx, r1Y + S(1), S(88), S(23));
            lx += _dtTo.Width + S(6);

            Button[] chips = new Button[] { _btnToday, _btnYest, _btn7d, _btnMonth };
            for (int i = 0; i < chips.Length; i++)
            {
                Size measured = TextRenderer.MeasureText(
                    chips[i].Text,
                    chips[i].Font,
                    new Size(int.MaxValue, int.MaxValue),
                    TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
                int cw = Math.Max(S(46), measured.Width + S(14));
                if (lx + cw > fetchX - S(4))
                {
                    int remain = Math.Max(S(36), fetchX - S(4) - lx);
                    cw = Math.Min(cw, remain);
                }
                chips[i].SetBounds(lx, r1Y + S(1), cw, S(23));
                lx += cw + S(3);
            }

            if (_topCardCollapsed)
                return;

            // Row 2 (y = S(32), h = S(21))
            int r2Y = S(32);
            int badgeW = Math.Max(S(180), cardW - padX - fetchX);
            _pnlExportTime.SetBounds(fetchX, r2Y, badgeW, S(21));

            int rx = padX;
            int cbY = r2Y + S(2);
            _chkFilterCdhaOnHis.Location = new Point(rx, cbY);
            rx += _chkFilterCdhaOnHis.PreferredSize.Width + S(4);

            Size pickMeasured = TextRenderer.MeasureText(
                _btnPickCdhaGroups.Text,
                _btnPickCdhaGroups.Font,
                new Size(int.MaxValue, int.MaxValue),
                TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
            int pickW = Math.Max(S(80), pickMeasured.Width + S(14));
            _btnPickCdhaGroups.SetBounds(rx, r2Y, pickW, S(21));
            rx += pickW + S(10);

            int floatW = _chkShowFloating.PreferredSize.Width;
            int fastW = _chkFastHiddenExport.PreferredSize.Width;
            int availForOpts = _pnlExportTime.Left - S(6) - rx;
            if (availForOpts >= floatW + S(10) + fastW)
            {
                _chkShowFloating.Text = "Nút Thống kê (RIS03)";
                _chkFastHiddenExport.Text = "Xuất nhanh tab ẩn";
            }
            else
            {
                _chkShowFloating.Text = "Nút RIS03";
                _chkFastHiddenExport.Text = "Xuất ẩn";
            }
            _chkShowFloating.Location = new Point(rx, cbY);
            rx += _chkShowFloating.PreferredSize.Width + S(8);
            _chkFastHiddenExport.Location = new Point(rx, cbY);

            // Row 3 (y = S(63), h = S(23)) — single responsive filter row
            int r3Y = S(63);
            int r3LblY = r3Y + S(4);
            int r3H = S(23);
            int ctrlGap = S(6);

            int fixedW =
                _lblDoc.PreferredWidth + S(2) + S(2) + S(36) + ctrlGap +
                _lblGrp.PreferredWidth + S(2) + ctrlGap +
                _lblUs.PreferredWidth + S(2) + ctrlGap +
                _lblPt.PreferredWidth + S(2) + ctrlGap +
                _lblShift.PreferredWidth + S(2) + ctrlGap +
                _lblSearch.PreferredWidth + S(2);

            int flexTotal = Math.Max(S(320), (cardW - padX * 2) - fixedW);
            int wDoc = Math.Max(S(78), (int)Math.Floor(flexTotal * 0.24));
            int wGrp = Math.Max(S(68), (int)Math.Floor(flexTotal * 0.19));
            int wUs = Math.Max(S(62), (int)Math.Floor(flexTotal * 0.16));
            int wPt = Math.Max(S(56), (int)Math.Floor(flexTotal * 0.11));
            int wShift = Math.Max(S(66), (int)Math.Floor(flexTotal * 0.17));
            int wSearch = Math.Max(S(46), flexTotal - wDoc - wGrp - wUs - wPt - wShift);

            int fx = padX;
            _lblDoc.Location = new Point(fx, r3LblY);
            fx += _lblDoc.PreferredWidth + S(2);
            _cboDoctor.SetBounds(fx, r3Y, wDoc, r3H);
            fx += wDoc + S(2);
            _btnOnlyMe.SetBounds(fx, r3Y, S(36), S(22));
            fx += S(36) + ctrlGap;

            _lblGrp.Location = new Point(fx, r3LblY);
            fx += _lblGrp.PreferredWidth + S(2);
            _cboGroup.SetBounds(fx, r3Y, wGrp, r3H);
            fx += wGrp + ctrlGap;

            _lblUs.Location = new Point(fx, r3LblY);
            fx += _lblUs.PreferredWidth + S(2);
            _cboUsType.SetBounds(fx, r3Y, wUs, r3H);
            fx += wUs + ctrlGap;

            _lblPt.Location = new Point(fx, r3LblY);
            fx += _lblPt.PreferredWidth + S(2);
            _cboPatientType.SetBounds(fx, r3Y, wPt, r3H);
            fx += wPt + ctrlGap;

            _lblShift.Location = new Point(fx, r3LblY);
            fx += _lblShift.PreferredWidth + S(2);
            _cboShift.SetBounds(fx, r3Y, wShift, r3H);
            fx += wShift + ctrlGap;

            _lblSearch.Location = new Point(fx, r3LblY);
            fx += _lblSearch.PreferredWidth + S(2);
            int maxSearchW = Math.Max(S(40), (cardW - padX) - fx);
            _txtSearchService.SetBounds(fx, r3Y, Math.Min(wSearch, maxSearchW), S(22));
        }

        private static void DrawCardBorder(object sender, PaintEventArgs e)
        {
            Control c = (Control)sender;
            using (Pen pen = new Pen(Color.FromArgb(226, 232, 240)))
            {
                e.Graphics.DrawRectangle(pen, 0, 0, c.Width - 1, c.Height - 1);
            }
        }

        private void OnFloatingButtonClicked(IntPtr hisHwnd, int pid)
        {
            _preferredHisHwnd = hisHwnd;
            if (_openStatsTabRequested != null)
                _openStatsTabRequested();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Shutdown();
                if (_exportTimeAgeTimer != null) { _exportTimeAgeTimer.Stop(); _exportTimeAgeTimer.Dispose(); _exportTimeAgeTimer = null; }
                if (_exportTimeToolTip != null) { _exportTimeToolTip.Dispose(); _exportTimeToolTip = null; }
                if (_exportTimeFont != null) { _exportTimeFont.Dispose(); }
                if (_kpiTitleFont != null) _kpiTitleFont.Dispose();
                if (_kpiValueFont != null) _kpiValueFont.Dispose();
                if (_kpiSubFont != null) _kpiSubFont.Dispose();
                if (_gridBoldFont != null) _gridBoldFont.Dispose();
                if (_panelFont != null) _panelFont.Dispose();
            }
            base.Dispose(disposing);
        }

        public static string FormatExportTimeLabel(DateTime? exportedAt, DateTime now)
        {
            if (!exportedAt.HasValue)
                return "● Thời gian xuất: Chưa có dữ liệu";

            DateTime dt = exportedAt.Value;
            TimeSpan age = now - dt;
            string ageText;
            if (age.TotalMinutes < 1 && age.TotalMinutes >= -2)
                ageText = "vừa xong";
            else if (age.TotalMinutes >= 1 && age.TotalMinutes < 60)
                ageText = ((int)Math.Floor(age.TotalMinutes)) + " phút trước";
            else if (age.TotalHours >= 1 && age.TotalHours < 24 && dt.Date == now.Date)
                ageText = ((int)Math.Floor(age.TotalHours)) + " giờ trước";
            else if (dt.Date == now.Date.AddDays(-1))
                ageText = "hôm qua";
            else if (dt.Date < now.Date)
                ageText = ((int)Math.Max(1, Math.Floor((now.Date - dt.Date).TotalDays))) + " ngày trước";
            else
                ageText = "mới xuất";

            return "● Xuất lúc: " + dt.ToString("HH:mm:ss  dd/MM/yyyy") + " (" + ageText + ")";
        }

        private void UpdateExportTimeBadge()
        {
            if (_pnlExportTime == null || _lblExportTime == null || IsDisposed || _lblExportTime.IsDisposed)
                return;

            if (_isFetching)
            {
                _lblExportTime.Text = "● Đang xuất dữ liệu từ HIS...";
                _pnlExportTime.BackColor = Color.FromArgb(240, 249, 255);
                _exportTimeBorderColor = Color.FromArgb(125, 211, 252);
                _lblExportTime.ForeColor = Color.FromArgb(3, 105, 161);
                if (_exportTimeToolTip != null)
                {
                    string busyTip = "Đang tự động xuất báo cáo từ eHospital...";
                    _exportTimeToolTip.SetToolTip(_pnlExportTime, busyTip);
                    _exportTimeToolTip.SetToolTip(_lblExportTime, busyTip);
                }
                _pnlExportTime.Invalidate();
                return;
            }

            DateTime? exportedAt = (_currentReport != null)
                ? (_currentReport.ExportedAt ?? _currentReport.LoadedAt)
                : (DateTime?)null;

            DateTime now = DateTime.Now;
            _lblExportTime.Text = FormatExportTimeLabel(exportedAt, now);

            if (!exportedAt.HasValue)
            {
                _pnlExportTime.BackColor = Color.FromArgb(248, 250, 252);
                _exportTimeBorderColor = Color.FromArgb(203, 213, 225);
                _lblExportTime.ForeColor = Color.FromArgb(100, 116, 139);
                if (_exportTimeAgeTimer != null) _exportTimeAgeTimer.Stop();
                if (_exportTimeToolTip != null)
                {
                    string emptyTip = "Chưa có dữ liệu báo cáo. Bấm 'Lấy dữ liệu từ HIS' hoặc 'Mở file Excel...'.";
                    _exportTimeToolTip.SetToolTip(_pnlExportTime, emptyTip);
                    _exportTimeToolTip.SetToolTip(_lblExportTime, emptyTip);
                }
            }
            else
            {
                TimeSpan age = now - exportedAt.Value;
                if (exportedAt.Value.Date == now.Date && age.TotalMinutes < 60)
                {
                    _pnlExportTime.BackColor = Color.FromArgb(236, 253, 245);
                    _exportTimeBorderColor = Color.FromArgb(110, 231, 183);
                    _lblExportTime.ForeColor = Color.FromArgb(6, 95, 70);
                }
                else if (exportedAt.Value.Date == now.Date && age.TotalHours < 4)
                {
                    _pnlExportTime.BackColor = Color.FromArgb(240, 249, 255);
                    _exportTimeBorderColor = Color.FromArgb(125, 211, 252);
                    _lblExportTime.ForeColor = Color.FromArgb(3, 105, 161);
                }
                else
                {
                    _pnlExportTime.BackColor = Color.FromArgb(255, 251, 235);
                    _exportTimeBorderColor = Color.FromArgb(252, 211, 77);
                    _lblExportTime.ForeColor = Color.FromArgb(180, 83, 9);
                }

                if (_exportTimeAgeTimer != null && !_exportTimeAgeTimer.Enabled && !_shutdownDone)
                    _exportTimeAgeTimer.Start();

                if (_exportTimeToolTip != null)
                {
                    string fileName = _currentReport != null ? Path.GetFileName(_currentReport.SourceFilePath ?? "") : "";
                    string range = (_currentReport != null && !string.IsNullOrEmpty(_currentReport.DateRangeSubtitle))
                        ? ("\nKỳ báo cáo: " + _currentReport.DateRangeSubtitle)
                        : "";
                    string modeLine = (_currentReport != null && _currentReport.UsedHiddenFastExport)
                        ? "\nChế độ: Xuất nhanh trên tab ẩn (không chuyển màn hình)"
                        : "";
                    string filterLine = (_currentReport != null && _currentReport.UsedFilteredCdhaExport)
                        ? ("\nLọc HIS: Chỉ xuất " + _currentReport.FilteredGroupCount + " nhóm CĐHA")
                        : "";
                    string tip = "Thời gian xuất file: " + exportedAt.Value.ToString("HH:mm:ss dd/MM/yyyy") +
                                 (string.IsNullOrEmpty(fileName) ? "" : ("\nTệp: " + fileName)) +
                                 range +
                                 modeLine +
                                 filterLine;
                    _exportTimeToolTip.SetToolTip(_pnlExportTime, tip);
                    _exportTimeToolTip.SetToolTip(_lblExportTime, tip);
                }
            }

            _pnlExportTime.Invalidate();
        }

        internal bool VerifyTopCardExportTimeLayoutForTest()
        {
            if (_pnlExportTime == null || _btnFetchHis == null || _btnOpenExcel == null || _chkFastHiddenExport == null || _btnToggleCompact == null)
                return false;

            LayoutTopCard();
            if (_pnlExportTime.Left != _btnFetchHis.Left) return false;
            if (_pnlExportTime.Top < _btnFetchHis.Bottom) return false;

            Control card = _pnlExportTime.Parent;
            if (card == null) return false;
            int maxRight = card.ClientSize.Width - S(4);

            // Row 1
            Control[] row1 = new Control[]
            {
                _lblFrom, _dtFrom, _lblTo, _dtTo, _btnToday, _btnYest, _btn7d, _btnMonth,
                _btnFetchHis, _btnOpenExcel, _btnToggleCompact
            };
            for (int i = 0; i < row1.Length; i++)
            {
                if (row1[i] == null || !row1[i].Visible) continue;
                if (row1[i].Right > maxRight) return false;
                for (int j = i + 1; j < row1.Length; j++)
                {
                    if (row1[j] != null && row1[j].Visible && row1[i].Bounds.IntersectsWith(row1[j].Bounds))
                        return false;
                }
            }

            // Row 2
            Control[] row2 = new Control[] { _chkFilterCdhaOnHis, _btnPickCdhaGroups, _chkShowFloating, _chkFastHiddenExport, _pnlExportTime };
            for (int i = 0; i < row2.Length; i++)
            {
                if (row2[i] == null || !row2[i].Visible) continue;
                if (row2[i].Right > maxRight) return false;
                for (int j = i + 1; j < row2.Length; j++)
                {
                    if (row2[j] != null && row2[j].Visible && row2[i].Bounds.IntersectsWith(row2[j].Bounds))
                        return false;
                }
            }

            // Row 3
            Control[] row3 = new Control[]
            {
                _lblDoc, _cboDoctor, _btnOnlyMe, _lblGrp, _cboGroup,
                _lblUs, _cboUsType, _lblPt, _cboPatientType,
                _lblShift, _cboShift, _lblSearch, _txtSearchService
            };
            for (int i = 0; i < row3.Length; i++)
            {
                if (row3[i] == null || !row3[i].Visible) continue;
                if (row3[i].Right > maxRight) return false;
                for (int j = i + 1; j < row3.Length; j++)
                {
                    if (row3[j] != null && row3[j].Visible && row3[i].Bounds.IntersectsWith(row3[j].Bounds))
                        return false;
                }
            }

            return true;
        }

        private string FormatCdhaGroupButtonText()
        {
            int count = (_config.SelectedHisImagingGroups != null) ? _config.SelectedHisImagingGroups.Count : 0;
            return string.Format("{0}/6 nhóm ▾", count);
        }

        private void PositionCdhaGroupPicker()
        {
            LayoutTopCard();
        }

        private void ShowCdhaGroupPickerDropdown()
        {
            if (_btnPickCdhaGroups == null || _btnPickCdhaGroups.IsDisposed)
                return;

            HisReportRunner.ImagingGroupOption[] options = HisReportRunner.GetImagingGroupOptions();
            Panel hostPanel = new Panel();
            hostPanel.BackColor = Color.White;
            hostPanel.Padding = new Padding(S(8));
            hostPanel.Size = new Size(S(244), S(16) + options.Length * S(26) + S(36));

            List<CheckBox> boxes = new List<CheckBox>();
            int y = S(8);
            bool internalUpdate = false;

            for (int i = 0; i < options.Length; i++)
            {
                HisReportRunner.ImagingGroupOption opt = options[i];
                CheckBox cb = new CheckBox();
                cb.Text = opt.DisplayName;
                cb.Tag = opt.Key;
                cb.AutoSize = true;
                cb.Location = new Point(S(10), y);
                cb.Font = _panelFont;
                cb.ForeColor = Color.FromArgb(30, 41, 59);
                cb.Checked = _config.SelectedHisImagingGroups.Contains(opt.Key);
                cb.CheckedChanged += delegate
                {
                    if (internalUpdate) return;
                    List<string> picked = new List<string>();
                    for (int bi = 0; bi < boxes.Count; bi++)
                    {
                        if (boxes[bi].Checked)
                            picked.Add((string)boxes[bi].Tag);
                    }
                    if (picked.Count == 0)
                    {
                        internalUpdate = true;
                        cb.Checked = true;
                        internalUpdate = false;
                        return;
                    }
                    _config.SelectedHisImagingGroups = picked;
                    _config.ClampValues();
                    _config.Save();
                    _btnPickCdhaGroups.Text = FormatCdhaGroupButtonText();
                };
                hostPanel.Controls.Add(cb);
                boxes.Add(cb);
                y += S(26);
            }

            Button btnAll = CreateFlatChip("Chọn tất cả (6)", S(124));
            btnAll.Height = S(26);
            btnAll.Location = new Point(S(10), y + S(4));
            btnAll.Click += delegate
            {
                internalUpdate = true;
                for (int bi = 0; bi < boxes.Count; bi++)
                    boxes[bi].Checked = true;
                internalUpdate = false;
                _config.SelectedHisImagingGroups = new List<string>(StatsConfig.DefaultHisImagingGroupKeys);
                _config.Save();
                _btnPickCdhaGroups.Text = FormatCdhaGroupButtonText();
            };
            hostPanel.Controls.Add(btnAll);

            ToolStripControlHost controlHost = new ToolStripControlHost(hostPanel);
            controlHost.Margin = Padding.Empty;
            controlHost.Padding = Padding.Empty;
            controlHost.AutoSize = false;
            controlHost.Size = hostPanel.Size;

            ToolStripDropDown drop = new ToolStripDropDown();
            drop.Margin = Padding.Empty;
            drop.Padding = Padding.Empty;
            drop.Items.Add(controlHost);
            drop.Closed += delegate
            {
                try { drop.BeginInvoke(new Action(delegate { try { drop.Dispose(); } catch { } })); }
                catch { }
            };
            drop.Show(_btnPickCdhaGroups, new Point(0, _btnPickCdhaGroups.Height));
        }

        private void TryDetectLoggedInDoctorAndAutoLoad()
        {
            // Non-blocking quick read-only check for lbUser
            Task.Run(delegate
            {
                try
                {
                    LiveHisStatus st = HisReportRunner.InspectLiveHisReadOnly();
                    if (st.FoundHis && !string.IsNullOrEmpty(st.LoggedInDoctor))
                    {
                        string detectedDoctor = st.LoggedInDoctor;
                        IntPtr detectedHwnd = st.RootHwnd;
                        SafeInvoke(delegate
                        {
                            _loggedInDoctor = detectedDoctor;
                            _preferredHisHwnd = detectedHwnd;
                            if (_currentReport != null)
                                _currentReport.LoggedInDoctor = _loggedInDoctor;
                            HighlightLoggedInDoctorRows();
                            UpdateFloatingButtonBadge();
                            if (_chartsPanel != null)
                            {
                                string ptFilter = _cboPatientType.SelectedItem != null ? _cboPatientType.SelectedItem.ToString() : "Tất cả";
                                _chartsPanel.UpdateData(_filteredRecords, ptFilter, _loggedInDoctor);
                            }
                        });
                    }
                }
                catch { }
            });

            // Auto-load latest exported report from LastExcelPath or Documents
            string candidate = "";
            if (!string.IsNullOrEmpty(_config.LastExcelPath) && File.Exists(_config.LastExcelPath))
            {
                candidate = _config.LastExcelPath;
            }
            else
            {
                try
                {
                    string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                    if (Directory.Exists(docs))
                    {
                        string[] files = Directory.GetFiles(docs, "CLS - 02 - THỐNG KÊ CHỈ ĐỊNH DỊCH VỤ THEO BÁC SĨ*.xlsx");
                        if (files.Length > 0)
                        {
                            candidate = files.OrderByDescending(delegate(string f) { return File.GetLastWriteTime(f); }).FirstOrDefault();
                        }
                    }
                }
                catch { }
            }

            if (!string.IsNullOrEmpty(candidate) && File.Exists(candidate))
            {
                LoadExcelFile(candidate, true);
            }
        }

        private void OpenExcelDialog()
        {
            using (OpenFileDialog ofd = new OpenFileDialog())
            {
                ofd.Title = "Chọn file Excel xuất từ báo cáo RIS00B0300302";
                ofd.Filter = "Excel Workbook (*.xlsx)|*.xlsx|All files (*.*)|*.*";
                string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                if (Directory.Exists(docs)) ofd.InitialDirectory = docs;
                if (ofd.ShowDialog(GetDialogOwner()) == DialogResult.OK)
                {
                    LoadExcelFile(ofd.FileName, false);
                }
            }
        }

        private void LoadExcelFile(string path, bool silent)
        {
            try
            {
                ParsedReportResult parsed = RisExcelParser.ParseFile(path);
                if (!string.IsNullOrEmpty(_loggedInDoctor))
                    parsed.LoggedInDoctor = _loggedInDoctor;
                _currentReport = parsed;
                _config.LastExcelPath = path;
                _config.Save();

                _selectedDoctorBreakdown = "";
                _selectedDoctorCategoryFilter = "";
                _selectedUsDocBreakdown = "";
                _selectedUsDocCatFilter = "";
                _selectedUsTypeDrilldown = "";
                _selectedUsTimeBucketDrilldown = ShiftFilter.UsBucketAll;
                UpdateUsSummaryCardHighlights();
                _selectedXqTypeDrilldown = "";
                _selectedDailyDateKey = "";
                if (_btnResetDailyFilter != null) _btnResetDailyFilter.Visible = false;
                ShowDoctorListView();
                ShowUsDoctorListView();
                PopulateFilterCombosFromReport();
                ApplyFiltersAndRender();
                UpdateExportTimeBadge();
            }
            catch (Exception ex)
            {
                if (!silent)
                {
                    MessageBox.Show(GetDialogOwner(), "Không đọc được file Excel:\n" + ex.Message, "Lỗi đọc file", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
                _lblStatus.Text = "Lỗi đọc file Excel: " + ex.Message;
            }
        }

        private void StartFetchFromHis()
        {
            if (_isFetching) return;

            DateTime fromDate = _dtFrom.Value.Date;
            DateTime toDate = _dtTo.Value.Date;
            if (fromDate > toDate)
            {
                MessageBox.Show(GetDialogOwner(), "'Từ ngày' phải nhỏ hơn hoặc bằng 'Đến ngày'.", "Kiểm tra ngày", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            _isFetching = true;
            _btnFetchHis.Enabled = false;
            _btnOpenExcel.Enabled = false;
            if (_chkFilterCdhaOnHis != null) _chkFilterCdhaOnHis.Enabled = false;
            if (_btnPickCdhaGroups != null) _btnPickCdhaGroups.Enabled = false;
            _btnCancelFetch.Visible = true;
            _lblStatus.Text = "Đang chuẩn bị lấy dữ liệu từ eHospital...";
            UpdateExportTimeBadge();
            CancellationTokenSource localCts = new CancellationTokenSource();
            _fetchCts = localCts;
            CancellationToken ct = localCts.Token;
            IntPtr prefHwnd = _preferredHisHwnd;
            bool includeUnapproved = _config.IncludeUnapproved;
            bool autoReturn = _config.AutoReturnToPreviousTab;
            bool enableHiddenFast = _config.EnableHiddenFastExport;
            bool filterCdhaOnHis = _config.FilterImagingGroupsOnHis;
            List<string> selectedCdhaGroups = new List<string>(_config.SelectedHisImagingGroups);
            Func<int, bool> busyCheck = _isHotkeyBusyForPid;
            string exportFolder = _config.GetEffectiveExportFolder();

            Task.Run(delegate
            {
                ParsedReportResult parsed = null;
                Exception error = null;
                try
                {
                    parsed = HisReportRunner.FetchReportFromHis(
                        prefHwnd,
                        fromDate,
                        toDate,
                        includeUnapproved,
                        autoReturn,
                        enableHiddenFast,
                        busyCheck,
                        exportFolder,
                        filterCdhaOnHis,
                        selectedCdhaGroups,
                        delegate(string msg)
                        {
                            SafeInvoke(delegate
                            {
                                _lblStatus.Text = msg;
                                if (_isFetching && _lblExportTime != null && !_lblExportTime.IsDisposed)
                                    _lblExportTime.Text = "● " + msg;
                            });
                        },
                        ct);
                }
                catch (Exception ex)
                {
                    error = ex;
                }
                finally
                {
                    Interlocked.CompareExchange(ref _fetchCts, null, localCts);
                    try { localCts.Dispose(); } catch { }
                }

                SafeInvoke(delegate
                {
                    _isFetching = false;
                    _btnFetchHis.Enabled = true;
                    _btnOpenExcel.Enabled = true;
                    if (_chkFilterCdhaOnHis != null) _chkFilterCdhaOnHis.Enabled = true;
                    if (_btnPickCdhaGroups != null) _btnPickCdhaGroups.Enabled = _config.FilterImagingGroupsOnHis;
                    _btnCancelFetch.Visible = false;

                    if (error != null)
                    {
                        if (error is OperationCanceledException)
                        {
                            _lblStatus.Text = "Đã hủy thao tác lấy dữ liệu từ HIS.";
                        }
                        else
                        {
                            _lblStatus.Text = "Lỗi: " + error.Message.Replace("\r", " ").Replace("\n", " ");
                            MessageBox.Show(GetDialogOwner(), error.Message, "Không lấy được dữ liệu từ HIS", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        }
                    }
                    else if (parsed != null)
                    {
                        if (!string.IsNullOrEmpty(parsed.LoggedInDoctor))
                            _loggedInDoctor = parsed.LoggedInDoctor;
                        _currentReport = parsed;
                        _config.LastExcelPath = parsed.SourceFilePath;
                        _config.Save();
                        _selectedDoctorBreakdown = "";
                        _selectedDoctorCategoryFilter = "";
                        _selectedUsDocBreakdown = "";
                        _selectedUsDocCatFilter = "";
                        _selectedUsTypeDrilldown = "";
                        _selectedUsTimeBucketDrilldown = ShiftFilter.UsBucketAll;
                        UpdateUsSummaryCardHighlights();
                        _selectedXqTypeDrilldown = "";
                        _selectedDailyDateKey = "";
                        if (_btnResetDailyFilter != null) _btnResetDailyFilter.Visible = false;
                        ShowDoctorListView();
                        ShowUsDoctorListView();
                        PopulateFilterCombosFromReport();
                        ApplyFiltersAndRender();
                    }
                    UpdateExportTimeBadge();
                });
            });
        }

        private void PopulateEmptyFilterCombos()
        {
            _updatingFilters = true;
            _cboDoctor.Items.Clear();
            _cboDoctor.Items.Add(AllDoctorsToken);
            _cboDoctor.SelectedIndex = 0;

            _cboGroup.Items.Clear();
            _cboGroup.Items.Add(AllCdhaToken);
            _cboGroup.Items.Add(OnlyUltrasoundToken);
            _cboGroup.Items.Add(OnlyXQuangToken);
            _cboGroup.Items.Add(OnlyCtToken);
            _cboGroup.Items.Add(OnlyMriToken);
            _cboGroup.SelectedIndex = 0;

            _cboUsType.Items.Clear();
            _cboUsType.Items.Add(AllUsTypesToken);
            _cboUsType.SelectedIndex = 0;

            if (_cboShift != null && _cboShift.Items.Count > 0)
                _cboShift.SelectedIndex = 0;
            _updatingFilters = false;
        }

        private List<CaseRecord> GetApprovedImagingRecords()
        {
            if (_currentReport == null || _currentReport.Records == null)
                return new List<CaseRecord>();
            return _currentReport.Records
                .Where(r => r.HasApprover && UltrasoundClassifier.IsImagingBucket(r.GroupBucket))
                .ToList();
        }

        private static IEnumerable<CaseRecord> FilterImagingByGroup(IEnumerable<CaseRecord> imagingRecords, string grpFilter)
        {
            if (grpFilter == AllCdhaToken || string.IsNullOrEmpty(grpFilter))
                return imagingRecords;
            if (grpFilter == OnlyUltrasoundToken)
                return imagingRecords.Where(r => r.GroupBucket == "Siêu âm");
            if (grpFilter == GeneralUltrasoundToken)
                return imagingRecords.Where(r => r.GroupBucket == "Siêu âm" && UltrasoundClassifier.NormalizeText(r.NhomDichVu) == "sieu am");
            if (grpFilter == OnlyXQuangToken)
                return imagingRecords.Where(r => r.GroupBucket == "X-Quang");
            if (grpFilter == OnlyCtToken)
                return imagingRecords.Where(r => r.GroupBucket == "CT");
            if (grpFilter == OnlyMriToken)
                return imagingRecords.Where(r => r.GroupBucket == "MRI");
            return imagingRecords.Where(r => string.Equals(r.NhomDichVu, grpFilter, StringComparison.OrdinalIgnoreCase));
        }

        private void PopulateFilterCombosFromReport()
        {
            if (_currentReport == null)
            {
                PopulateEmptyFilterCombos();
                return;
            }

            List<CaseRecord> imaging = GetApprovedImagingRecords();

            _updatingFilters = true;

            _cboGroup.Items.Clear();
            _cboGroup.Items.Add(AllCdhaToken);
            _cboGroup.Items.Add(OnlyUltrasoundToken);

            List<string> rawUsGroups = imaging
                .Where(r => r.GroupBucket == "Siêu âm" && !string.IsNullOrEmpty(r.NhomDichVu))
                .Select(r => r.NhomDichVu)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(s => s)
                .ToList();
            bool hasGeneralUs = rawUsGroups.Any(s => UltrasoundClassifier.NormalizeText(s) == "sieu am");
            if (hasGeneralUs)
                _cboGroup.Items.Add(GeneralUltrasoundToken);
            for (int i = 0; i < rawUsGroups.Count; i++)
            {
                if (UltrasoundClassifier.NormalizeText(rawUsGroups[i]) == "sieu am")
                    continue;
                _cboGroup.Items.Add(rawUsGroups[i]);
            }

            _cboGroup.Items.Add(OnlyXQuangToken);
            List<string> rawXqGroups = imaging
                .Where(r => r.GroupBucket == "X-Quang" && !string.IsNullOrEmpty(r.NhomDichVu))
                .Select(r => r.NhomDichVu)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(s => s)
                .ToList();
            if (rawXqGroups.Count > 1)
            {
                for (int i = 0; i < rawXqGroups.Count; i++)
                    _cboGroup.Items.Add(rawXqGroups[i]);
            }

            _cboGroup.Items.Add(OnlyCtToken);
            List<string> rawCtGroups = imaging
                .Where(r => r.GroupBucket == "CT" && !string.IsNullOrEmpty(r.NhomDichVu))
                .Select(r => r.NhomDichVu)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(s => s)
                .ToList();
            if (rawCtGroups.Count > 1)
            {
                for (int i = 0; i < rawCtGroups.Count; i++)
                    _cboGroup.Items.Add(rawCtGroups[i]);
            }

            _cboGroup.Items.Add(OnlyMriToken);
            List<string> rawMriGroups = imaging
                .Where(r => r.GroupBucket == "MRI" && !string.IsNullOrEmpty(r.NhomDichVu))
                .Select(r => r.NhomDichVu)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(s => s)
                .ToList();
            if (rawMriGroups.Count > 1)
            {
                for (int i = 0; i < rawMriGroups.Count; i++)
                    _cboGroup.Items.Add(rawMriGroups[i]);
            }
            _cboGroup.SelectedIndex = 0;

            _cboUsType.Items.Clear();
            _cboUsType.Items.Add(AllUsTypesToken);
            string[] canonicalUsOrder = new string[] {
                "Siêu âm thường",
                "Siêu âm đầu dò",
                "Siêu âm Mạch máu",
                "Siêu âm Doppler thai",
                "Siêu âm Xơ gan",
                "Siêu âm 3D/4D",
                "Siêu âm Tim"
            };
            List<string> usTypes = imaging
                .Where(r => r.IsUltrasound && !string.IsNullOrEmpty(r.LoaiSieuAm))
                .Select(r => r.LoaiSieuAm)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(s =>
                {
                    int idx = Array.IndexOf(canonicalUsOrder, s);
                    return idx >= 0 ? idx : 99;
                })
                .ThenBy(s => s)
                .ToList();
            for (int i = 0; i < usTypes.Count; i++)
                _cboUsType.Items.Add(usTypes[i]);
            _cboUsType.SelectedIndex = 0;

            _updatingFilters = false;

            RefreshDoctorComboForCurrentGroup("");
        }

        private void RefreshDoctorComboForCurrentGroup(string preserveDoctor)
        {
            string grpFilter = _cboGroup.SelectedItem != null ? _cboGroup.SelectedItem.ToString() : AllCdhaToken;
            string shiftFilter = (_cboShift != null && _cboShift.SelectedItem != null) ? _cboShift.SelectedItem.ToString() : ShiftFilter.All;
            IEnumerable<CaseRecord> scoped = FilterImagingByGroup(GetApprovedImagingRecords(), grpFilter)
                .Where(r => ShiftFilter.Matches(r.ThoiGianDuyet, shiftFilter));

            var docGroups = scoped
                .GroupBy(delegate(CaseRecord r) { return r.NguoiDuyet; }, StringComparer.OrdinalIgnoreCase)
                .Select(delegate(IGrouping<string, CaseRecord> g) { return new { Name = g.Key, Total = g.Sum(x => x.TongLuot) }; })
                .OrderByDescending(x => x.Total)
                .ThenBy(x => x.Name)
                .ToList();

            bool prevUpdating = _updatingFilters;
            _updatingFilters = true;
            try
            {
                _cboDoctor.Items.Clear();
                _cboDoctor.Items.Add(AllDoctorsToken);
                int selectIdx = 0;
                for (int i = 0; i < docGroups.Count; i++)
                {
                    _cboDoctor.Items.Add(docGroups[i].Name + " (" + docGroups[i].Total + ")");
                    if (!string.IsNullOrEmpty(preserveDoctor) &&
                        string.Equals(docGroups[i].Name, preserveDoctor, StringComparison.OrdinalIgnoreCase))
                    {
                        selectIdx = i + 1;
                    }
                }
                _cboDoctor.SelectedIndex = selectIdx;
            }
            finally
            {
                _updatingFilters = prevUpdating;
            }
        }

        private string GetSelectedDoctorName()
        {
            if (_cboDoctor.SelectedIndex <= 0) return "";
            string raw = _cboDoctor.SelectedItem != null ? _cboDoctor.SelectedItem.ToString() : "";
            int p = raw.LastIndexOf(" (");
            return p > 0 ? raw.Substring(0, p).Trim() : raw.Trim();
        }

        private void SelectLoggedInDoctor()
        {
            if (string.IsNullOrEmpty(_loggedInDoctor))
            {
                LiveHisStatus st = HisReportRunner.InspectLiveHisReadOnly(_preferredHisHwnd);
                if (st.FoundHis && !string.IsNullOrEmpty(st.LoggedInDoctor))
                    _loggedInDoctor = st.LoggedInDoctor;
            }
            if (string.IsNullOrEmpty(_loggedInDoctor))
            {
                MessageBox.Show(GetDialogOwner(), "Chưa xác định được tên bác sĩ đăng nhập trên eHospital (lbUser).", "Thông báo", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            string targetNorm = UltrasoundClassifier.NormalizeText(_loggedInDoctor);
            for (int i = 1; i < _cboDoctor.Items.Count; i++)
            {
                string itemText = _cboDoctor.Items[i].ToString();
                int p = itemText.LastIndexOf(" (");
                string nm = p > 0 ? itemText.Substring(0, p).Trim() : itemText;
                if (UltrasoundClassifier.NormalizeText(nm) == targetNorm)
                {
                    _cboDoctor.SelectedIndex = i;
                    return;
                }
            }
            MessageBox.Show(GetDialogOwner(), "Không thấy ca nào do '" + _loggedInDoctor + "' duyệt trong dữ liệu hiện tại.", "Thông báo", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private void ApplyFiltersAndRender()
        {
            if (_currentReport == null)
            {
                _filteredRecords = new List<CaseRecord>();
                UpdateKpiStripForActiveTab();
                if (_lblMatrixTotalBar != null) _lblMatrixTotalBar.Text = "TỔNG CỘNG: 0 ca";
                if (_lblUsDocTotalBar != null) _lblUsDocTotalBar.Text = "TỔNG SIÊU ÂM: 0 ca";
                if (_gridUsDoctors != null) _gridUsDoctors.DataSource = null;
                ShowUsDoctorListView();
                if (_chartsPanel != null) _chartsPanel.UpdateData(_filteredRecords, "Tất cả", _loggedInDoctor);
                UpdateFloatingButtonBadge();
                return;
            }

            string docFilter = GetSelectedDoctorName();
            string grpFilter = _cboGroup.SelectedItem != null ? _cboGroup.SelectedItem.ToString() : AllCdhaToken;
            string usFilter = _cboUsType.SelectedItem != null ? _cboUsType.SelectedItem.ToString() : AllUsTypesToken;
            string ptFilter = _cboPatientType.SelectedItem != null ? _cboPatientType.SelectedItem.ToString() : "Tất cả";
            string shiftFilter = (_cboShift != null && _cboShift.SelectedItem != null) ? _cboShift.SelectedItem.ToString() : ShiftFilter.All;
            string searchNorm = UltrasoundClassifier.NormalizeText(_txtSearchService.Text);

            List<CaseRecord> approvedImaging = GetApprovedImagingRecords();
            int totalCdhaInReport = approvedImaging.Sum(r => r.TongLuot);
            int excludedCount = Math.Max(0, _currentReport.ParsedTotal - totalCdhaInReport);

            IEnumerable<CaseRecord> q = FilterImagingByGroup(approvedImaging, grpFilter);

            if (shiftFilter != ShiftFilter.All)
                q = q.Where(r => ShiftFilter.Matches(r.ThoiGianDuyet, shiftFilter));

            if (!string.IsNullOrEmpty(docFilter))
                q = q.Where(r => string.Equals(r.NguoiDuyet, docFilter, StringComparison.OrdinalIgnoreCase));

            if (usFilter != AllUsTypesToken)
                q = q.Where(r => r.IsUltrasound && string.Equals(r.LoaiSieuAm, usFilter, StringComparison.OrdinalIgnoreCase));

            if (ptFilter == "Ngoại trú")
                q = q.Where(r => r.LuotNgoaiTru > 0);
            else if (ptFilter == "Nội trú")
                q = q.Where(r => r.LuotNoiTru > 0);

            if (!string.IsNullOrEmpty(searchNorm))
            {
                q = q.Where(r =>
                    UltrasoundClassifier.NormalizeText(r.TenDichVu).IndexOf(searchNorm, StringComparison.Ordinal) >= 0 ||
                    UltrasoundClassifier.NormalizeText(r.NhomDichVu).IndexOf(searchNorm, StringComparison.Ordinal) >= 0 ||
                    UltrasoundClassifier.NormalizeText(r.LoaiSieuAm).IndexOf(searchNorm, StringComparison.Ordinal) >= 0);
            }

            _filteredRecords = q.ToList();

            // Update KPIs (tab-aware)
            int totalCases = _filteredRecords.Sum(r => GetEffectiveCount(r, ptFilter));
            int uniquePatients = ShiftFilter.CountUniquePatients(_filteredRecords);
            int doctorCount = _filteredRecords.Select(r => r.NguoiDuyet).Distinct(StringComparer.OrdinalIgnoreCase).Count();
            int usCases = _filteredRecords.Where(r => r.GroupBucket == "Siêu âm").Sum(r => GetEffectiveCount(r, ptFilter));
            int xqCases = _filteredRecords.Where(r => r.GroupBucket == "X-Quang").Sum(r => GetEffectiveCount(r, ptFilter));
            int ctCases = _filteredRecords.Where(r => r.GroupBucket == "CT").Sum(r => GetEffectiveCount(r, ptFilter));
            int mriCases = _filteredRecords.Where(r => r.GroupBucket == "MRI").Sum(r => GetEffectiveCount(r, ptFilter));
            UpdateKpiStripForActiveTab();

            RenderDoctorGrid(ptFilter);
            RenderDoctorDetailGrids(ptFilter);
            RenderUsDoctorGrid(ptFilter);
            RenderUsDoctorDetailGrids(ptFilter);
            RenderMatrixGrid(ptFilter);
            RenderUltrasoundTypesGrid(ptFilter);
            RenderUltrasoundDetailGrid();
            RenderXQuangTypesGrid(ptFilter);
            RenderXQuangDetailGrid();
            RenderDailyGrid(ptFilter);
            RenderDailyDetailGrid(ptFilter);
            if (_chartsPanel != null) _chartsPanel.UpdateData(_filteredRecords, ptFilter, _loggedInDoctor);
            RenderServiceDetailGrid(ptFilter);

            UpdateFloatingButtonBadge();

            // Clean CĐHA status line with patient count, time slot, modality totals, and excluded count
            string fileName = Path.GetFileName(_currentReport.SourceFilePath ?? "");
            string range = string.IsNullOrEmpty(_currentReport.DateRangeSubtitle) ? "" : (" | " + _currentReport.DateRangeSubtitle);
            string shiftText = shiftFilter != ShiftFilter.All ? (" | Khung giờ: " + shiftFilter) : "";
            string exclText = excludedCount > 0 ? (" | Bỏ " + excludedCount.ToString("N0") + " ca ngoài CĐHA") : "";
            _lblStatus.Text = string.Format(
                "Tổng CĐHA: {0:N0} ca / {1:N0} BN ({2} BS | SA: {3:N0}, XQ: {4:N0}, CT: {5:N0}, MRI: {6:N0}){7}{8}{9} | Nguồn: {10}",
                totalCases, uniquePatients, doctorCount, usCases, xqCases, ctCases, mriCases, shiftText, exclText, range, fileName);
        }

        private void UpdateFloatingButtonBadge()
        {
            if (_floatingBtn == null) return;
            if (_currentReport == null)
            {
                _floatingBtn.UpdateStatsBadge("Thống kê", "Bấm để mở bảng thống kê ca duyệt CĐHA (RIS00B0300302)");
                return;
            }

            List<CaseRecord> imaging = GetApprovedImagingRecords();
            int totalCdha = imaging.Sum(r => r.TongLuot);
            int totalPatients = ShiftFilter.CountUniquePatients(imaging);
            int usCount = imaging.Where(r => r.GroupBucket == "Siêu âm").Sum(r => r.TongLuot);
            int xqCount = imaging.Where(r => r.GroupBucket == "X-Quang").Sum(r => r.TongLuot);
            int ctCount = imaging.Where(r => r.GroupBucket == "CT").Sum(r => r.TongLuot);
            int mriCount = imaging.Where(r => r.GroupBucket == "MRI").Sum(r => r.TongLuot);

            int myCases = 0;
            int myPatients = 0;
            if (!string.IsNullOrEmpty(_loggedInDoctor))
            {
                string meNorm = UltrasoundClassifier.NormalizeText(_loggedInDoctor);
                List<CaseRecord> myRecs = imaging
                    .Where(r => UltrasoundClassifier.NormalizeText(r.NguoiDuyet) == meNorm)
                    .ToList();
                myCases = myRecs.Sum(r => r.TongLuot);
                myPatients = ShiftFilter.CountUniquePatients(myRecs);
            }

            string badgeText;
            if (myCases > 0)
                badgeText = "Thống kê (" + myCases + "/" + totalCdha + ")";
            else if (totalCdha > 0)
                badgeText = "Thống kê (" + totalCdha + ")";
            else
                badgeText = "Thống kê";

            StringBuilder tip = new StringBuilder();
            tip.AppendLine("Thống kê ca duyệt CĐHA (RIS00B0300302)");
            if (!string.IsNullOrEmpty(_currentReport.DateRangeSubtitle))
                tip.AppendLine(_currentReport.DateRangeSubtitle);
            if (!string.IsNullOrEmpty(_loggedInDoctor) && myCases > 0)
                tip.AppendLine(string.Format("Bạn ({0}): {1:N0} ca / {2:N0} BN", _loggedInDoctor, myCases, myPatients));
            tip.AppendLine(string.Format("Toàn khoa: {0:N0} ca / {1:N0} BN", totalCdha, totalPatients));
            tip.AppendLine(string.Format("SA: {0:N0} | XQ: {1:N0} | CT: {2:N0} | MRI: {3:N0}", usCount, xqCount, ctCount, mriCount));
            tip.Append("Cập nhật: " + _currentReport.LoadedAt.ToString("dd/MM/yyyy HH:mm"));

            _floatingBtn.UpdateStatsBadge(badgeText, tip.ToString());
        }

        private void HighlightLoggedInDoctorRows()
        {
            if (string.IsNullOrEmpty(_loggedInDoctor)) return;
            string meNorm = UltrasoundClassifier.NormalizeText(_loggedInDoctor);

            if (_gridDoctors != null && _gridDoctors.Columns.Contains("Bác sĩ duyệt"))
            {
                for (int r = 0; r < _gridDoctors.Rows.Count; r++)
                {
                    string doc = Convert.ToString(_gridDoctors.Rows[r].Cells["Bác sĩ duyệt"].Value);
                    if (UltrasoundClassifier.NormalizeText(doc) == meNorm)
                    {
                        _gridDoctors.Rows[r].DefaultCellStyle.BackColor = Color.FromArgb(224, 242, 254);
                        _gridDoctors.Rows[r].DefaultCellStyle.Font = _gridBoldFont;
                    }
                }
            }

            if (_gridUsDoctors != null && _gridUsDoctors.Columns.Contains("Bác sĩ duyệt"))
            {
                for (int r = 0; r < _gridUsDoctors.Rows.Count; r++)
                {
                    string doc = Convert.ToString(_gridUsDoctors.Rows[r].Cells["Bác sĩ duyệt"].Value);
                    if (UltrasoundClassifier.NormalizeText(doc) == meNorm)
                    {
                        _gridUsDoctors.Rows[r].DefaultCellStyle.BackColor = Color.FromArgb(224, 242, 254);
                        _gridUsDoctors.Rows[r].DefaultCellStyle.Font = _gridBoldFont;
                    }
                }
            }

            if (_gridMatrix != null && _gridMatrix.Columns.Contains("Bác sĩ duyệt"))
            {
                for (int r = 0; r < _gridMatrix.Rows.Count; r++)
                {
                    string doc = Convert.ToString(_gridMatrix.Rows[r].Cells["Bác sĩ duyệt"].Value);
                    if (UltrasoundClassifier.NormalizeText(doc) == meNorm)
                    {
                        _gridMatrix.Rows[r].DefaultCellStyle.BackColor = Color.FromArgb(224, 242, 254);
                        _gridMatrix.Rows[r].DefaultCellStyle.Font = _gridBoldFont;
                    }
                }
            }
        }

        private static int GetEffectiveCount(CaseRecord r, string ptFilter)
        {
            if (ptFilter == "Ngoại trú") return r.LuotNgoaiTru;
            if (ptFilter == "Nội trú") return r.LuotNoiTru;
            return r.TongLuot;
        }

        private void RenderDoctorGrid(string ptFilter)
        {
            DataTable dt = new DataTable();
            dt.Columns.Add("STT", typeof(int));
            dt.Columns.Add("Bác sĩ duyệt", typeof(string));
            dt.Columns.Add("Tổng ca", typeof(int));
            dt.Columns.Add("Số BN", typeof(int));
            dt.Columns.Add("Siêu âm", typeof(int));
            dt.Columns.Add("X-Quang", typeof(int));
            dt.Columns.Add("CT", typeof(int));
            dt.Columns.Add("MRI", typeof(int));
            dt.Columns.Add("Ngoại trú", typeof(int));
            dt.Columns.Add("Nội trú", typeof(int));

            var rows = _filteredRecords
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

            for (int i = 0; i < rows.Count; i++)
            {
                dt.Rows.Add(i + 1, rows[i].Doctor, rows[i].Total, rows[i].Patients,
                    rows[i].Us, rows[i].Xq, rows[i].Ct, rows[i].Mri, rows[i].Out, rows[i].In);
            }

            _gridDoctors.DataSource = dt;
            if (_gridDoctors.Columns.Count > 0)
            {
                _gridDoctors.Columns["STT"].Width = 48;
                _gridDoctors.Columns["Bác sĩ duyệt"].AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
                _gridDoctors.Columns["Tổng ca"].Width = 82;
                _gridDoctors.Columns["Số BN"].Width = 76;
                _gridDoctors.Columns["Siêu âm"].Width = 82;
                _gridDoctors.Columns["X-Quang"].Width = 82;
                _gridDoctors.Columns["CT"].Width = 64;
                _gridDoctors.Columns["MRI"].Width = 64;
                _gridDoctors.Columns["Ngoại trú"].Width = 84;
                _gridDoctors.Columns["Nội trú"].Width = 78;
            }

            HighlightLoggedInDoctorRows();

            if (rows.Count == 0)
            {
                _selectedDoctorBreakdown = "";
                ShowDoctorListView();
            }
            else if (_pnlDoctorDetailView.Visible &&
                     !rows.Any(x => string.Equals(x.Doctor, _selectedDoctorBreakdown, StringComparison.OrdinalIgnoreCase)))
            {
                ShowDoctorListView();
            }
        }

        private void ShowUsDoctorListView()
        {
            _selectedUsDocBreakdown = "";
            _selectedUsDocCatFilter = "";
            if (_btnResetUsDocCatFilter != null) _btnResetUsDocCatFilter.Visible = false;
            if (_pnlUsDocDetailView != null) _pnlUsDocDetailView.Visible = false;
            if (_pnlUsDocListView != null) _pnlUsDocListView.Visible = true;
        }

        private void ShowUsDoctorDetailView(string doctorName)
        {
            _selectedUsDocBreakdown = doctorName ?? "";
            _selectedUsDocCatFilter = "";
            if (_btnResetUsDocCatFilter != null) _btnResetUsDocCatFilter.Visible = false;
            string ptFilter = _cboPatientType.SelectedItem != null ? _cboPatientType.SelectedItem.ToString() : "Tất cả";
            RenderUsDoctorDetailGrids(ptFilter);
            if (_pnlUsDocListView != null) _pnlUsDocListView.Visible = false;
            if (_pnlUsDocDetailView != null) _pnlUsDocDetailView.Visible = true;
        }

        private void RenderUsDoctorGrid(string ptFilter)
        {
            if (_gridUsDoctors == null) return;

            DataTable dt = new DataTable();
            dt.Columns.Add("STT", typeof(int));
            dt.Columns.Add("Bác sĩ duyệt", typeof(string));
            dt.Columns.Add("Tổng SA", typeof(int));
            dt.Columns.Add("Số BN", typeof(int));
            dt.Columns.Add("SA thường", typeof(int));
            dt.Columns.Add("SA đầu dò", typeof(int));
            dt.Columns.Add("SA Mạch máu", typeof(int));
            dt.Columns.Add("SA Doppler thai", typeof(int));
            dt.Columns.Add("SA Xơ gan", typeof(int));
            dt.Columns.Add("SA 3D/4D", typeof(int));
            dt.Columns.Add("SA Tim", typeof(int));
            dt.Columns.Add("Ngoại trú", typeof(int));
            dt.Columns.Add("Nội trú", typeof(int));

            List<CaseRecord> usRecs = _filteredRecords.Where(r => r.IsUltrasound).ToList();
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

                dt.Rows.Add(
                    i + 1, rows[i].Doctor, rows[i].Total, rows[i].Patients,
                    rows[i].SaThuong, rows[i].SaDauDo, rows[i].SaMm, rows[i].SaThai, rows[i].SaXg, rows[i].Sa3d4d, rows[i].SaTim,
                    rows[i].Out, rows[i].In);
            }

            _gridUsDoctors.DataSource = dt;
            if (_gridUsDoctors.Columns.Count > 0)
            {
                _gridUsDoctors.Columns["STT"].Width = 42;
                _gridUsDoctors.Columns["Bác sĩ duyệt"].AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
                _gridUsDoctors.Columns["Bác sĩ duyệt"].MinimumWidth = 155;
                _gridUsDoctors.Columns["Tổng SA"].Width = 68;
                _gridUsDoctors.Columns["Số BN"].Width = 58;
                _gridUsDoctors.Columns["SA thường"].Width = 68;
                _gridUsDoctors.Columns["SA đầu dò"].Width = 68;
                _gridUsDoctors.Columns["SA Mạch máu"].Width = 74;
                _gridUsDoctors.Columns["SA Doppler thai"].Width = 78;
                _gridUsDoctors.Columns["SA Xơ gan"].Width = 66;
                _gridUsDoctors.Columns["SA 3D/4D"].Width = 64;
                _gridUsDoctors.Columns["SA Tim"].Width = 58;
                _gridUsDoctors.Columns["Ngoại trú"].Width = 72;
                _gridUsDoctors.Columns["Nội trú"].Width = 66;

                for (int c = 2; c < _gridUsDoctors.Columns.Count; c++)
                {
                    _gridUsDoctors.Columns[c].DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
                }
            }

            HighlightLoggedInDoctorRows();

            if (_lblUsDocTotalBar != null)
            {
                int uniqPt = ShiftFilter.CountUniquePatients(usRecs);
                _lblUsDocTotalBar.Text = string.Format(
                    "TỔNG SIÊU ÂM: {0:N0} ca / {1:N0} BN ({2} BS)  |  Thường: {3:N0} • Đầu dò: {4:N0} • Mạch máu: {5:N0} • Doppler thai: {6:N0} • Xơ gan: {7:N0} • 3D/4D: {8:N0} • Tim: {9:N0}  |  Ngoại: {10:N0} • Nội: {11:N0}",
                    tTotal, uniqPt, rows.Count, tThuong, tDauDo, tMm, tThai, tXg, t3d4d, tTim, tOut, tIn);
            }

            if (rows.Count == 0)
            {
                ShowUsDoctorListView();
            }
            else if (_pnlUsDocDetailView != null && _pnlUsDocDetailView.Visible &&
                     !rows.Any(x => string.Equals(x.Doctor, _selectedUsDocBreakdown, StringComparison.OrdinalIgnoreCase)))
            {
                ShowUsDoctorListView();
            }
        }

        private void OnUsDoctorGridCellFormatting(object sender, DataGridViewCellFormattingEventArgs e)
        {
            if (e.RowIndex < 0 || e.ColumnIndex < 2 || _gridUsDoctors == null) return;
            string colName = _gridUsDoctors.Columns[e.ColumnIndex].Name;
            if (colName == "Tổng SA")
            {
                e.CellStyle.Font = _gridBoldFont;
                e.CellStyle.ForeColor = Color.FromArgb(15, 23, 42);
            }
            else if (e.Value != null)
            {
                int v;
                if (int.TryParse(Convert.ToString(e.Value), out v) && v == 0)
                {
                    e.CellStyle.ForeColor = Color.FromArgb(180, 190, 204);
                }
            }
        }

        private void OnUsDoctorGridCellClick(object sender, DataGridViewCellEventArgs e)
        {
            if (e.RowIndex < 0 || e.RowIndex >= _gridUsDoctors.Rows.Count) return;
            string docName = Convert.ToString(_gridUsDoctors.Rows[e.RowIndex].Cells["Bác sĩ duyệt"].Value);
            if (!string.IsNullOrEmpty(docName))
                ShowUsDoctorDetailView(docName);
        }

        private void OnUsDocCategoryGridClick(object sender, DataGridViewCellEventArgs e)
        {
            if (e.RowIndex < 0 || e.RowIndex >= _gridUsDocCategorySummary.Rows.Count) return;
            _selectedUsDocCatFilter = Convert.ToString(_gridUsDocCategorySummary.Rows[e.RowIndex].Cells["Loại Siêu âm"].Value);
            string ptFilter = _cboPatientType.SelectedItem != null ? _cboPatientType.SelectedItem.ToString() : "Tất cả";
            RenderUsDoctorDetailGrids(ptFilter);
        }

        private void RenderUsDoctorDetailGrids(string ptFilter)
        {
            if (_gridUsDocCategorySummary == null || _gridUsDocDetail == null) return;

            DataTable dtCat = new DataTable();
            dtCat.Columns.Add("STT", typeof(int));
            dtCat.Columns.Add("Loại Siêu âm", typeof(string));
            dtCat.Columns.Add("Tổng ca", typeof(int));
            dtCat.Columns.Add("Số BN", typeof(int));
            dtCat.Columns.Add("Tỷ lệ (%)", typeof(string));
            dtCat.Columns.Add("Ngoại trú", typeof(int));
            dtCat.Columns.Add("Nội trú", typeof(int));

            DataTable dtSvc = new DataTable();
            dtSvc.Columns.Add("STT", typeof(int));
            dtSvc.Columns.Add("Loại Siêu âm", typeof(string));
            dtSvc.Columns.Add("Tên dịch vụ (HIS)", typeof(string));
            dtSvc.Columns.Add("Tổng ca", typeof(int));
            dtSvc.Columns.Add("Ngoại trú", typeof(int));
            dtSvc.Columns.Add("Nội trú", typeof(int));

            if (string.IsNullOrEmpty(_selectedUsDocBreakdown))
            {
                if (_lblUsDocDetailHeader != null) _lblUsDocDetailHeader.Text = "Chi tiết siêu âm bác sĩ";
                _gridUsDocCategorySummary.DataSource = dtCat;
                _gridUsDocDetail.DataSource = dtSvc;
                return;
            }

            List<CaseRecord> docUsRecs = _filteredRecords
                .Where(r => r.IsUltrasound && string.Equals(r.NguoiDuyet, _selectedUsDocBreakdown, StringComparison.OrdinalIgnoreCase))
                .ToList();

            int docTotal = docUsRecs.Sum(x => GetEffectiveCount(x, ptFilter));
            int docPatients = ShiftFilter.CountUniquePatients(docUsRecs);
            int docOut = docUsRecs.Sum(x => ptFilter == "Nội trú" ? 0 : x.LuotNgoaiTru);
            int docIn = docUsRecs.Sum(x => ptFilter == "Ngoại trú" ? 0 : x.LuotNoiTru);

            if (_lblUsDocDetailHeader != null)
            {
                _lblUsDocDetailHeader.Text = string.Format(
                    "BS: {0} — Tổng Siêu âm: {1:N0} ca / {2:N0} BN (Ngoại trú: {3:N0}, Nội trú: {4:N0})",
                    _selectedUsDocBreakdown, docTotal, docPatients, docOut, docIn);
            }

            string[] canonicalUsOrder = new string[] {
                "Siêu âm thường",
                "Siêu âm đầu dò",
                "Siêu âm Mạch máu",
                "Siêu âm Doppler thai",
                "Siêu âm Xơ gan",
                "Siêu âm 3D/4D",
                "Siêu âm Tim"
            };

            var catRows = docUsRecs
                .GroupBy(r => string.IsNullOrEmpty(r.LoaiSieuAm) ? "Siêu âm thường" : r.LoaiSieuAm, StringComparer.OrdinalIgnoreCase)
                .Select(g => new
                {
                    Loai = g.Key,
                    Order = Array.IndexOf(canonicalUsOrder, g.Key),
                    Total = g.Sum(x => GetEffectiveCount(x, ptFilter)),
                    Patients = ShiftFilter.CountUniquePatients(g),
                    Out = g.Sum(x => ptFilter == "Nội trú" ? 0 : x.LuotNgoaiTru),
                    In = g.Sum(x => ptFilter == "Ngoại trú" ? 0 : x.LuotNoiTru)
                })
                .OrderByDescending(x => x.Total)
                .ThenBy(x => x.Order >= 0 ? x.Order : 99)
                .ThenBy(x => x.Loai)
                .ToList();

            for (int i = 0; i < catRows.Count; i++)
            {
                double pct = docTotal > 0 ? (catRows[i].Total * 100.0 / docTotal) : 0.0;
                dtCat.Rows.Add(i + 1, catRows[i].Loai, catRows[i].Total, catRows[i].Patients,
                    pct.ToString("0.0", CultureInfo.InvariantCulture) + "%",
                    catRows[i].Out, catRows[i].In);
            }

            _gridUsDocCategorySummary.DataSource = dtCat;
            if (_gridUsDocCategorySummary.Columns.Count > 0)
            {
                _gridUsDocCategorySummary.Columns["STT"].Width = 48;
                _gridUsDocCategorySummary.Columns["Loại Siêu âm"].AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
                _gridUsDocCategorySummary.Columns["Tổng ca"].Width = 82;
                _gridUsDocCategorySummary.Columns["Số BN"].Width = 76;
                _gridUsDocCategorySummary.Columns["Tỷ lệ (%)"].Width = 82;
                _gridUsDocCategorySummary.Columns["Ngoại trú"].Width = 82;
                _gridUsDocCategorySummary.Columns["Nội trú"].Width = 76;
            }

            IEnumerable<CaseRecord> svcQuery = docUsRecs;
            if (!string.IsNullOrEmpty(_selectedUsDocCatFilter))
            {
                svcQuery = svcQuery.Where(r => string.Equals(
                    string.IsNullOrEmpty(r.LoaiSieuAm) ? "Siêu âm thường" : r.LoaiSieuAm,
                    _selectedUsDocCatFilter,
                    StringComparison.OrdinalIgnoreCase));
                _lblUsDocSvcHeader.Text = "Chi tiết dịch vụ Siêu âm HIS — Phân loại: " + _selectedUsDocCatFilter;
                _btnResetUsDocCatFilter.Visible = true;
            }
            else
            {
                _lblUsDocSvcHeader.Text = "Chi tiết tên dịch vụ Siêu âm HIS của bác sĩ (bấm 1 dòng loại siêu âm phía trên để lọc)";
                _btnResetUsDocCatFilter.Visible = false;
            }

            var svcRows = svcQuery
                .GroupBy(r => new
                {
                    Loai = string.IsNullOrEmpty(r.LoaiSieuAm) ? "Siêu âm thường" : r.LoaiSieuAm,
                    Dv = r.TenDichVu
                })
                .Select(g => new
                {
                    g.Key.Loai,
                    g.Key.Dv,
                    Total = g.Sum(x => GetEffectiveCount(x, ptFilter)),
                    Out = g.Sum(x => ptFilter == "Nội trú" ? 0 : x.LuotNgoaiTru),
                    In = g.Sum(x => ptFilter == "Ngoại trú" ? 0 : x.LuotNoiTru)
                })
                .OrderByDescending(x => x.Total)
                .ThenBy(x => x.Loai)
                .ThenBy(x => x.Dv)
                .ToList();

            for (int i = 0; i < svcRows.Count; i++)
            {
                dtSvc.Rows.Add(i + 1, svcRows[i].Loai, svcRows[i].Dv, svcRows[i].Total, svcRows[i].Out, svcRows[i].In);
            }

            _gridUsDocDetail.DataSource = dtSvc;
            if (_gridUsDocDetail.Columns.Count > 0)
            {
                _gridUsDocDetail.Columns["STT"].Width = 48;
                _gridUsDocDetail.Columns["Loại Siêu âm"].Width = 175;
                _gridUsDocDetail.Columns["Tên dịch vụ (HIS)"].AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
                _gridUsDocDetail.Columns["Tổng ca"].Width = 80;
                _gridUsDocDetail.Columns["Ngoại trú"].Width = 80;
                _gridUsDocDetail.Columns["Nội trú"].Width = 76;
            }
        }

        private void CopyUsDoctorDetailToClipboard()
        {
            if (string.IsNullOrEmpty(_selectedUsDocBreakdown)) return;
            string ptFilter = _cboPatientType.SelectedItem != null ? _cboPatientType.SelectedItem.ToString() : "Tất cả";
            List<CaseRecord> docUsRecs = _filteredRecords
                .Where(r => r.IsUltrasound && string.Equals(r.NguoiDuyet, _selectedUsDocBreakdown, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (docUsRecs.Count == 0) return;

            StringBuilder sb = new StringBuilder();
            sb.AppendLine("CHI TIẾT SIÊU ÂM — BS: " + _selectedUsDocBreakdown);
            if (_currentReport != null && !string.IsNullOrEmpty(_currentReport.DateRangeSubtitle))
                sb.AppendLine(_currentReport.DateRangeSubtitle);
            sb.AppendLine(string.Format("Tổng Siêu âm: {0} ca / {1} BN (Ngoại trú: {2}, Nội trú: {3})",
                docUsRecs.Sum(x => GetEffectiveCount(x, ptFilter)),
                ShiftFilter.CountUniquePatients(docUsRecs),
                docUsRecs.Sum(x => ptFilter == "Nội trú" ? 0 : x.LuotNgoaiTru),
                docUsRecs.Sum(x => ptFilter == "Ngoại trú" ? 0 : x.LuotNoiTru)));
            sb.AppendLine();

            var cats = docUsRecs
                .GroupBy(r => string.IsNullOrEmpty(r.LoaiSieuAm) ? "Siêu âm thường" : r.LoaiSieuAm)
                .Select(g => new
                {
                    Loai = g.Key,
                    Total = g.Sum(x => GetEffectiveCount(x, ptFilter)),
                    Out = g.Sum(x => ptFilter == "Nội trú" ? 0 : x.LuotNgoaiTru),
                    In = g.Sum(x => ptFilter == "Ngoại trú" ? 0 : x.LuotNoiTru)
                })
                .OrderByDescending(x => x.Total)
                .ToList();

            for (int i = 0; i < cats.Count; i++)
            {
                sb.AppendLine(string.Format("- {0}: {1} ca (Ngoại: {2}, Nội: {3})",
                    cats[i].Loai, cats[i].Total, cats[i].Out, cats[i].In));
            }

            sb.AppendLine();
            sb.AppendLine("CHI TIẾT DỊCH VỤ:");
            var svcs = docUsRecs
                .GroupBy(r => new { Loai = string.IsNullOrEmpty(r.LoaiSieuAm) ? "Siêu âm thường" : r.LoaiSieuAm, Dv = r.TenDichVu })
                .Select(g => new { g.Key.Loai, g.Key.Dv, Total = g.Sum(x => GetEffectiveCount(x, ptFilter)) })
                .OrderByDescending(x => x.Total)
                .ThenBy(x => x.Dv)
                .ToList();
            for (int i = 0; i < svcs.Count; i++)
            {
                sb.AppendLine(string.Format("  • [{0}] {1}: {2} ca", svcs[i].Loai, svcs[i].Dv, svcs[i].Total));
            }

            try
            {
                Clipboard.SetText(sb.ToString());
                _lblStatus.Text = "Đã copy chi tiết Siêu âm BS " + _selectedUsDocBreakdown + " vào Clipboard!";
            }
            catch (Exception ex)
            {
                MessageBox.Show(GetDialogOwner(), "Không copy được Clipboard: " + ex.Message, "Lỗi", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        internal bool VerifyUsByDoctorTabForTest(ParsedReportResult syntheticReport)
        {
            if (_tabs == null || _tabs.TabPages.Count < 3) return false;
            if (_tabs.TabPages[0].Text != "Theo Bác sĩ" ||
                _tabs.TabPages[1].Text != "Siêu âm theo Bác sĩ" ||
                _tabs.TabPages[2].Text != "Ma trận toàn khoa")
                return false;

            _currentReport = syntheticReport;
            _selectedDoctorBreakdown = "";
            _selectedDoctorCategoryFilter = "";
            _selectedUsDocBreakdown = "";
            _selectedUsDocCatFilter = "";
            _tabs.SelectedIndex = 1;
            Application.DoEvents();
            ShowUsDoctorListView();
            PopulateFilterCombosFromReport();
            ApplyFiltersAndRender();

            if (_gridUsDoctors == null || _gridUsDoctors.Rows.Count != 2)
                return false;

            string firstDoc = Convert.ToString(_gridUsDoctors.Rows[0].Cells["Bác sĩ duyệt"].Value);
            int dauDoVal = Convert.ToInt32(_gridUsDoctors.Rows[0].Cells["SA đầu dò"].Value);
            int mmVal = Convert.ToInt32(_gridUsDoctors.Rows[0].Cells["SA Mạch máu"].Value);
            if (firstDoc != "BS SA 1" || dauDoVal != 2 || mmVal != 2)
                return false;

            // Drill into doctor detail
            ShowUsDoctorDetailView(firstDoc);
            Application.DoEvents();
            bool detailVisibleOk = _pnlUsDocDetailView.Visible && !_pnlUsDocListView.Visible &&
                                   _gridUsDocCategorySummary.Rows.Count == 3 &&
                                   _gridUsDocDetail.Rows.Count >= 4;

            // Return to list
            ShowUsDoctorListView();
            Application.DoEvents();
            bool backOk = !_pnlUsDocDetailView.Visible && _pnlUsDocListView.Visible;

            // Verify ModernTabControl renders active blue tab pill cleanly
            bool tabPaintOk = false;
            try
            {
                using (Bitmap tabBmp = new Bitmap(Math.Max(100, _tabs.Width), Math.Max(48, Math.Min(64, _tabs.Height))))
                {
                    _tabs.DrawToBitmap(tabBmp, new Rectangle(0, 0, tabBmp.Width, tabBmp.Height));
                    for (int py = 0; py < tabBmp.Height && !tabPaintOk; py++)
                    {
                        for (int px = 0; px < tabBmp.Width; px++)
                        {
                            Color c = tabBmp.GetPixel(px, py);
                            if (c.R == 2 && c.G == 132 && c.B == 199)
                            {
                                tabPaintOk = true;
                                break;
                            }
                        }
                    }
                }
            }
            catch
            {
                tabPaintOk = false;
            }

            return detailVisibleOk && backOk && tabPaintOk;
        }

        private void RenderMatrixGrid(string ptFilter)
        {
            if (_gridMatrix == null) return;

            DataTable dt = new DataTable();
            dt.Columns.Add("STT", typeof(int));
            dt.Columns.Add("Bác sĩ duyệt", typeof(string));
            dt.Columns.Add("Số BN", typeof(int));
            dt.Columns.Add("SA thường", typeof(int));
            dt.Columns.Add("SA đầu dò", typeof(int));
            dt.Columns.Add("SA Mạch máu", typeof(int));
            dt.Columns.Add("SA Doppler thai", typeof(int));
            dt.Columns.Add("SA Xơ gan", typeof(int));
            dt.Columns.Add("SA 3D/4D", typeof(int));
            dt.Columns.Add("SA Tim", typeof(int));
            dt.Columns.Add("XQ (KTS)", typeof(int));
            dt.Columns.Add("XQ khác", typeof(int));
            dt.Columns.Add("CT", typeof(int));
            dt.Columns.Add("MRI", typeof(int));
            dt.Columns.Add("Tổng ca", typeof(int));

            var rows = _filteredRecords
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

                dt.Rows.Add(
                    i + 1, rows[i].Doctor, rows[i].Patients,
                    rows[i].SaThuong, rows[i].SaDauDo, rows[i].SaMm, rows[i].SaThai, rows[i].SaXg, rows[i].Sa3d4d, rows[i].SaTim,
                    rows[i].XqKts, rows[i].XqOther, rows[i].Ct, rows[i].Mri, rows[i].Total);
            }

            _gridMatrix.DataSource = dt;
            if (_gridMatrix.Columns.Count > 0)
            {
                _gridMatrix.Columns["STT"].Width = 42;
                _gridMatrix.Columns["Bác sĩ duyệt"].AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
                _gridMatrix.Columns["Bác sĩ duyệt"].MinimumWidth = 155;
                _gridMatrix.Columns["Số BN"].Width = 58;
                _gridMatrix.Columns["SA thường"].Width = 68;
                _gridMatrix.Columns["SA đầu dò"].Width = 68;
                _gridMatrix.Columns["SA Mạch máu"].Width = 74;
                _gridMatrix.Columns["SA Doppler thai"].Width = 78;
                _gridMatrix.Columns["SA Xơ gan"].Width = 66;
                _gridMatrix.Columns["SA 3D/4D"].Width = 64;
                _gridMatrix.Columns["SA Tim"].Width = 58;
                _gridMatrix.Columns["XQ (KTS)"].Width = 68;
                _gridMatrix.Columns["XQ khác"].Width = 64;
                _gridMatrix.Columns["CT"].Width = 48;
                _gridMatrix.Columns["MRI"].Width = 48;
                _gridMatrix.Columns["Tổng ca"].Width = 68;

                for (int c = 2; c < _gridMatrix.Columns.Count; c++)
                {
                    _gridMatrix.Columns[c].DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
                }
            }

            HighlightLoggedInDoctorRows();

            if (_lblMatrixTotalBar != null)
            {
                int uniqPt = ShiftFilter.CountUniquePatients(_filteredRecords);
                _lblMatrixTotalBar.Text = string.Format(
                    "TỔNG CỘNG: {0:N0} ca / {1:N0} BN  |  SA thường: {2:N0} • Đầu dò: {3:N0} • Mạch máu: {4:N0} • Doppler thai: {5:N0} • Xơ gan: {6:N0} • 3D/4D: {7:N0} • Tim: {8:N0}  |  XQ (KTS): {9:N0} • XQ khác: {10:N0}  |  CT: {11:N0} • MRI: {12:N0}",
                    tTotal, uniqPt, tSaThuong, tSaDauDo, tSaMm, tSaThai, tSaXg, tSa3d4d, tSaTim, tXqKts, tXqOther, tCt, tMri);
            }
        }

        private void OnMatrixGridCellFormatting(object sender, DataGridViewCellFormattingEventArgs e)
        {
            if (e.RowIndex < 0 || e.ColumnIndex < 2 || _gridMatrix == null) return;
            string colName = _gridMatrix.Columns[e.ColumnIndex].Name;
            if (colName == "Tổng ca")
            {
                e.CellStyle.Font = _gridBoldFont;
                e.CellStyle.ForeColor = Color.FromArgb(15, 23, 42);
            }
            else if (e.Value != null)
            {
                int v;
                if (int.TryParse(Convert.ToString(e.Value), out v) && v == 0)
                {
                    e.CellStyle.ForeColor = Color.FromArgb(180, 190, 204);
                }
            }
        }

        private void OnMatrixGridCellClick(object sender, DataGridViewCellEventArgs e)
        {
            if (e.RowIndex < 0 || e.RowIndex >= _gridMatrix.Rows.Count) return;
            string docName = Convert.ToString(_gridMatrix.Rows[e.RowIndex].Cells["Bác sĩ duyệt"].Value);
            if (!string.IsNullOrEmpty(docName))
            {
                _tabs.SelectedIndex = 0;
                ShowDoctorDetailView(docName);
            }
        }

        private void ShowDoctorListView()
        {
            _selectedDoctorBreakdown = "";
            _selectedDoctorCategoryFilter = "";
            _selectedDoctorHourFilter = -1;
            if (_btnResetDocCatFilter != null) _btnResetDocCatFilter.Visible = false;
            if (_btnResetDocHourFilter != null) _btnResetDocHourFilter.Visible = false;
            if (_pnlDoctorDetailView != null) _pnlDoctorDetailView.Visible = false;
            if (_pnlDoctorListView != null) _pnlDoctorListView.Visible = true;
        }

        private void ShowDoctorDetailView(string doctorName)
        {
            _selectedDoctorBreakdown = doctorName ?? "";
            _selectedDoctorCategoryFilter = "";
            _selectedDoctorHourFilter = -1;
            if (_btnResetDocCatFilter != null) _btnResetDocCatFilter.Visible = false;
            if (_btnResetDocHourFilter != null) _btnResetDocHourFilter.Visible = false;
            string ptFilter = _cboPatientType.SelectedItem != null ? _cboPatientType.SelectedItem.ToString() : "Tất cả";
            RenderDoctorDetailGrids(ptFilter);
            if (_pnlDoctorListView != null) _pnlDoctorListView.Visible = false;
            if (_pnlDoctorDetailView != null) _pnlDoctorDetailView.Visible = true;
        }

        private void RenderDoctorDetailGrids(string ptFilter)
        {
            DataTable dtCat = new DataTable();
            dtCat.Columns.Add("STT", typeof(int));
            dtCat.Columns.Add("Nhóm", typeof(string));
            dtCat.Columns.Add("Phân loại", typeof(string));
            dtCat.Columns.Add("Tổng ca", typeof(int));
            dtCat.Columns.Add("Tỷ lệ (%)", typeof(string));
            dtCat.Columns.Add("Ngoại trú", typeof(int));
            dtCat.Columns.Add("Nội trú", typeof(int));

            DataTable dtSvc = new DataTable();
            dtSvc.Columns.Add("STT", typeof(int));
            dtSvc.Columns.Add("Nhóm", typeof(string));
            dtSvc.Columns.Add("Phân loại", typeof(string));
            dtSvc.Columns.Add("Tên dịch vụ (HIS)", typeof(string));
            dtSvc.Columns.Add("Tổng ca", typeof(int));
            dtSvc.Columns.Add("Ngoại trú", typeof(int));
            dtSvc.Columns.Add("Nội trú", typeof(int));

            if (string.IsNullOrEmpty(_selectedDoctorBreakdown))
            {
                _lblDoctorDetailHeader.Text = "Chi tiết bác sĩ";
                _gridDoctorCategorySummary.DataSource = dtCat;
                _gridDoctorDetail.DataSource = dtSvc;
                if (_lblDoctorShiftSummary != null)
                    _lblDoctorShiftSummary.Text = "Hành chính: 0 ca  |  Ngoài giờ: 0 ca  |  Trực đêm: 0 ca";
                if (_gridDoctorHourly != null) _gridDoctorHourly.DataSource = null;
                if (_gridDoctorHourlyDetail != null) _gridDoctorHourlyDetail.DataSource = null;
                if (_doctorChartsPanel != null) _doctorChartsPanel.UpdateData(new List<CaseRecord>(), ptFilter, _loggedInDoctor, "");
                return;
            }

            List<CaseRecord> docRecs = _filteredRecords
                .Where(r => string.Equals(r.NguoiDuyet, _selectedDoctorBreakdown, StringComparison.OrdinalIgnoreCase))
                .ToList();

            int docTotal = docRecs.Sum(x => GetEffectiveCount(x, ptFilter));
            int docPatients = ShiftFilter.CountUniquePatients(docRecs);
            int docOut = docRecs.Sum(x => ptFilter == "Nội trú" ? 0 : x.LuotNgoaiTru);
            int docIn = docRecs.Sum(x => ptFilter == "Ngoại trú" ? 0 : x.LuotNoiTru);
            _lblDoctorDetailHeader.Text = string.Format(
                "BS: {0} — Tổng: {1:N0} ca / {2:N0} BN (Ngoại trú: {3:N0}, Nội trú: {4:N0})",
                _selectedDoctorBreakdown, docTotal, docPatients, docOut, docIn);

            var catRows = docRecs
                .GroupBy(r => new
                {
                    Nhom = r.GroupBucket,
                    PhanLoai = UltrasoundClassifier.GetDoctorDetailSubCategory(r.GroupBucket, r.LoaiSieuAm, r.LoaiXQuang)
                })
                .Select(g => new
                {
                    g.Key.Nhom,
                    g.Key.PhanLoai,
                    Order = UltrasoundClassifier.GetModalitySortOrder(g.Key.Nhom),
                    Total = g.Sum(x => GetEffectiveCount(x, ptFilter)),
                    Out = g.Sum(x => ptFilter == "Nội trú" ? 0 : x.LuotNgoaiTru),
                    In = g.Sum(x => ptFilter == "Ngoại trú" ? 0 : x.LuotNoiTru)
                })
                .OrderBy(x => x.Order)
                .ThenByDescending(x => x.Total)
                .ThenBy(x => x.PhanLoai)
                .ToList();

            for (int i = 0; i < catRows.Count; i++)
            {
                double pct = docTotal > 0 ? (catRows[i].Total * 100.0 / docTotal) : 0.0;
                dtCat.Rows.Add(i + 1, catRows[i].Nhom, catRows[i].PhanLoai,
                    catRows[i].Total,
                    pct.ToString("0.0", CultureInfo.InvariantCulture) + "%",
                    catRows[i].Out, catRows[i].In);
            }

            _gridDoctorCategorySummary.DataSource = dtCat;
            if (_gridDoctorCategorySummary.Columns.Count > 0)
            {
                _gridDoctorCategorySummary.Columns["STT"].Width = 48;
                _gridDoctorCategorySummary.Columns["Nhóm"].Width = 100;
                _gridDoctorCategorySummary.Columns["Phân loại"].AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
                _gridDoctorCategorySummary.Columns["Tổng ca"].Width = 86;
                _gridDoctorCategorySummary.Columns["Tỷ lệ (%)"].Width = 86;
                _gridDoctorCategorySummary.Columns["Ngoại trú"].Width = 86;
                _gridDoctorCategorySummary.Columns["Nội trú"].Width = 80;
            }

            IEnumerable<CaseRecord> svcQuery = docRecs;
            if (!string.IsNullOrEmpty(_selectedDoctorCategoryFilter))
            {
                svcQuery = svcQuery.Where(r => string.Equals(
                    UltrasoundClassifier.GetDoctorDetailSubCategory(r.GroupBucket, r.LoaiSieuAm, r.LoaiXQuang),
                    _selectedDoctorCategoryFilter,
                    StringComparison.OrdinalIgnoreCase));
                _lblDoctorSvcHeader.Text = "Chi tiết dịch vụ HIS — Phân loại: " + _selectedDoctorCategoryFilter;
                _btnResetDocCatFilter.Visible = true;
            }
            else
            {
                _lblDoctorSvcHeader.Text = "Chi tiết tên dịch vụ HIS của bác sĩ (bấm 1 dòng phân loại phía trên để lọc)";
                _btnResetDocCatFilter.Visible = false;
            }

            var svcRows = svcQuery
                .GroupBy(r => new
                {
                    Nhom = r.GroupBucket,
                    PhanLoai = UltrasoundClassifier.GetDoctorDetailSubCategory(r.GroupBucket, r.LoaiSieuAm, r.LoaiXQuang),
                    Dv = r.TenDichVu
                })
                .Select(g => new
                {
                    g.Key.Nhom,
                    g.Key.PhanLoai,
                    g.Key.Dv,
                    Order = UltrasoundClassifier.GetModalitySortOrder(g.Key.Nhom),
                    Total = g.Sum(x => GetEffectiveCount(x, ptFilter)),
                    Out = g.Sum(x => ptFilter == "Nội trú" ? 0 : x.LuotNgoaiTru),
                    In = g.Sum(x => ptFilter == "Ngoại trú" ? 0 : x.LuotNoiTru)
                })
                .OrderBy(x => x.Order)
                .ThenByDescending(x => x.Total)
                .ThenBy(x => x.Dv)
                .ToList();

            for (int i = 0; i < svcRows.Count; i++)
            {
                dtSvc.Rows.Add(i + 1, svcRows[i].Nhom, svcRows[i].PhanLoai, svcRows[i].Dv,
                    svcRows[i].Total, svcRows[i].Out, svcRows[i].In);
            }

            _gridDoctorDetail.DataSource = dtSvc;
            if (_gridDoctorDetail.Columns.Count > 0)
            {
                _gridDoctorDetail.Columns["STT"].Width = 48;
                _gridDoctorDetail.Columns["Nhóm"].Width = 96;
                _gridDoctorDetail.Columns["Phân loại"].Width = 170;
                _gridDoctorDetail.Columns["Tên dịch vụ (HIS)"].AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
                _gridDoctorDetail.Columns["Tổng ca"].Width = 80;
                _gridDoctorDetail.Columns["Ngoại trú"].Width = 80;
                _gridDoctorDetail.Columns["Nội trú"].Width = 76;
            }

            RenderDoctorHourlyGrids(docRecs, ptFilter);
            if (_doctorChartsPanel != null)
                _doctorChartsPanel.UpdateData(docRecs, ptFilter, _loggedInDoctor, "BS " + _selectedDoctorBreakdown);
        }

        private static string DescribeHourBucketType(List<CaseRecord> hourRecs, int hour)
        {
            if (hourRecs != null && hourRecs.Count > 0)
            {
                bool hasOff = hourRecs.Any(r => ShiftFilter.Matches(r.ThoiGianDuyet, ShiftFilter.Office));
                bool hasAfter = hourRecs.Any(r => ShiftFilter.Matches(r.ThoiGianDuyet, ShiftFilter.AfterHours));
                bool hasNight = hourRecs.Any(r => ShiftFilter.Matches(r.ThoiGianDuyet, ShiftFilter.NightDuty));

                if (hasOff && !hasAfter && !hasNight) return "Giờ hành chính";
                if (!hasOff && hasAfter && hasNight) return "Ngoài giờ / Trực đêm";
                if (!hasOff && hasAfter) return "Ngoài giờ";
                if (!hasOff && hasNight) return "Trực đêm";
                if (hasOff && hasAfter && !hasNight) return "HC / Ngoài giờ";
                if (hasOff && !hasAfter && hasNight) return "HC / Trực đêm";
                return "Hỗn hợp";
            }

            if (hour == 6) return "Ngoài giờ / Trực đêm";
            if (hour < 6 || hour >= 17) return "Trực đêm";
            if (hour == 12) return "Ngoài giờ";
            if (hour == 11) return "HC / Ngoài giờ";
            if (hour == 16) return "HC / Trực đêm";
            return "Giờ hành chính";
        }

        private void RenderDoctorHourlyGrids(List<CaseRecord> docRecs, string ptFilter)
        {
            if (_gridDoctorHourly == null) return;

            int docTotal = docRecs.Sum(x => GetEffectiveCount(x, ptFilter));
            int cOff = docRecs.Where(r => ShiftFilter.Matches(r.ThoiGianDuyet, ShiftFilter.Office)).Sum(x => GetEffectiveCount(x, ptFilter));
            int cSang = docRecs.Where(r => ShiftFilter.Matches(r.ThoiGianDuyet, ShiftFilter.Morning)).Sum(x => GetEffectiveCount(x, ptFilter));
            int cChieu = docRecs.Where(r => ShiftFilter.Matches(r.ThoiGianDuyet, ShiftFilter.Afternoon)).Sum(x => GetEffectiveCount(x, ptFilter));
            int cAfter = docRecs.Where(r => ShiftFilter.Matches(r.ThoiGianDuyet, ShiftFilter.AfterHours)).Sum(x => GetEffectiveCount(x, ptFilter));
            int cNight = docRecs.Where(r => ShiftFilter.Matches(r.ThoiGianDuyet, ShiftFilter.NightDuty)).Sum(x => GetEffectiveCount(x, ptFilter));

            if (_lblDoctorShiftSummary != null)
            {
                _lblDoctorShiftSummary.Text = string.Format(
                    "Hành chính: {0:N0} ca (Sáng: {1:N0}, Chiều: {2:N0})  |  Ngoài giờ (6h-7h, 11h30-13h): {3:N0}  |  Trực đêm (16h30-7h): {4:N0}",
                    cOff, cSang, cChieu, cAfter, cNight);
            }

            DataTable dtHour = new DataTable();
            dtHour.Columns.Add("STT", typeof(int));
            dtHour.Columns.Add("Khung giờ", typeof(string));
            dtHour.Columns.Add("Loại giờ", typeof(string));
            dtHour.Columns.Add("Tổng ca", typeof(int));
            dtHour.Columns.Add("Số BN", typeof(int));
            dtHour.Columns.Add("Siêu âm", typeof(int));
            dtHour.Columns.Add("X-Quang", typeof(int));
            dtHour.Columns.Add("CT", typeof(int));
            dtHour.Columns.Add("MRI", typeof(int));
            dtHour.Columns.Add("Tỷ lệ (%)", typeof(string));
            dtHour.Columns.Add("Ngoại trú", typeof(int));
            dtHour.Columns.Add("Nội trú", typeof(int));

            bool showEmpty = (_chkShowEmptyHours != null && _chkShowEmptyHours.Checked);
            int stt = 1;
            for (int h = 0; h < 24; h++)
            {
                int hour = h;
                List<CaseRecord> hRecs = docRecs
                    .Where(r => r.ThoiGianDuyet.HasValue && r.ThoiGianDuyet.Value.Hour == hour)
                    .ToList();
                int hTotal = hRecs.Sum(x => GetEffectiveCount(x, ptFilter));
                if (hTotal == 0 && !showEmpty) continue;

                int hBn = ShiftFilter.CountUniquePatients(hRecs);
                int hSa = hRecs.Where(x => x.GroupBucket == "Siêu âm").Sum(x => GetEffectiveCount(x, ptFilter));
                int hXq = hRecs.Where(x => x.GroupBucket == "X-Quang").Sum(x => GetEffectiveCount(x, ptFilter));
                int hCt = hRecs.Where(x => x.GroupBucket == "CT").Sum(x => GetEffectiveCount(x, ptFilter));
                int hMri = hRecs.Where(x => x.GroupBucket == "MRI").Sum(x => GetEffectiveCount(x, ptFilter));
                int hOut = hRecs.Sum(x => ptFilter == "Nội trú" ? 0 : x.LuotNgoaiTru);
                int hIn = hRecs.Sum(x => ptFilter == "Ngoại trú" ? 0 : x.LuotNoiTru);
                double pct = docTotal > 0 ? (hTotal * 100.0 / docTotal) : 0.0;

                dtHour.Rows.Add(
                    stt++,
                    string.Format("{0:00}:00 - {0:00}:59", hour),
                    DescribeHourBucketType(hRecs, hour),
                    hTotal, hBn, hSa, hXq, hCt, hMri,
                    pct.ToString("0.0", CultureInfo.InvariantCulture) + "%",
                    hOut, hIn);
            }

            List<CaseRecord> unknownRecs = docRecs.Where(r => !r.ThoiGianDuyet.HasValue).ToList();
            if (unknownRecs.Count > 0)
            {
                int uTotal = unknownRecs.Sum(x => GetEffectiveCount(x, ptFilter));
                double uPct = docTotal > 0 ? (uTotal * 100.0 / docTotal) : 0.0;
                dtHour.Rows.Add(
                    stt++,
                    "(Không rõ giờ)",
                    "-",
                    uTotal,
                    ShiftFilter.CountUniquePatients(unknownRecs),
                    unknownRecs.Where(x => x.GroupBucket == "Siêu âm").Sum(x => GetEffectiveCount(x, ptFilter)),
                    unknownRecs.Where(x => x.GroupBucket == "X-Quang").Sum(x => GetEffectiveCount(x, ptFilter)),
                    unknownRecs.Where(x => x.GroupBucket == "CT").Sum(x => GetEffectiveCount(x, ptFilter)),
                    unknownRecs.Where(x => x.GroupBucket == "MRI").Sum(x => GetEffectiveCount(x, ptFilter)),
                    uPct.ToString("0.0", CultureInfo.InvariantCulture) + "%",
                    unknownRecs.Sum(x => ptFilter == "Nội trú" ? 0 : x.LuotNgoaiTru),
                    unknownRecs.Sum(x => ptFilter == "Ngoại trú" ? 0 : x.LuotNoiTru));
            }

            _gridDoctorHourly.DataSource = dtHour;
            if (_gridDoctorHourly.Columns.Count > 0)
            {
                _gridDoctorHourly.Columns["STT"].Width = 44;
                _gridDoctorHourly.Columns["Khung giờ"].Width = 104;
                _gridDoctorHourly.Columns["Loại giờ"].AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
                _gridDoctorHourly.Columns["Loại giờ"].MinimumWidth = 115;
                _gridDoctorHourly.Columns["Tổng ca"].Width = 72;
                _gridDoctorHourly.Columns["Số BN"].Width = 64;
                _gridDoctorHourly.Columns["Siêu âm"].Width = 68;
                _gridDoctorHourly.Columns["X-Quang"].Width = 68;
                _gridDoctorHourly.Columns["CT"].Width = 48;
                _gridDoctorHourly.Columns["MRI"].Width = 48;
                _gridDoctorHourly.Columns["Tỷ lệ (%)"].Width = 74;
                _gridDoctorHourly.Columns["Ngoại trú"].Width = 76;
                _gridDoctorHourly.Columns["Nội trú"].Width = 70;
            }

            // Soft tint non-office rows so after-hours/night stand out immediately
            for (int r = 0; r < _gridDoctorHourly.Rows.Count; r++)
            {
                string typeText = Convert.ToString(_gridDoctorHourly.Rows[r].Cells["Loại giờ"].Value);
                if (typeText.IndexOf("Ngoài giờ", StringComparison.Ordinal) >= 0 ||
                    typeText.IndexOf("Trực đêm", StringComparison.Ordinal) >= 0)
                {
                    _gridDoctorHourly.Rows[r].DefaultCellStyle.BackColor = Color.FromArgb(255, 251, 235);
                }
            }

            RenderDoctorHourlyDetailGrid(docRecs, ptFilter);
        }

        private void OnDoctorHourlyGridClick(object sender, DataGridViewCellEventArgs e)
        {
            if (e.RowIndex < 0 || e.RowIndex >= _gridDoctorHourly.Rows.Count) return;
            string slot = Convert.ToString(_gridDoctorHourly.Rows[e.RowIndex].Cells["Khung giờ"].Value);
            int parsedHour = -1;
            if (!string.IsNullOrEmpty(slot) && slot.Length >= 2 && char.IsDigit(slot[0]) && char.IsDigit(slot[1]))
            {
                int.TryParse(slot.Substring(0, 2), out parsedHour);
            }
            else if (slot == "(Không rõ giờ)")
            {
                parsedHour = -2;
            }

            _selectedDoctorHourFilter = parsedHour;
            if (_btnResetDocHourFilter != null) _btnResetDocHourFilter.Visible = (parsedHour != -1);

            string ptFilter = _cboPatientType.SelectedItem != null ? _cboPatientType.SelectedItem.ToString() : "Tất cả";
            List<CaseRecord> docRecs = _filteredRecords
                .Where(r => string.Equals(r.NguoiDuyet, _selectedDoctorBreakdown, StringComparison.OrdinalIgnoreCase))
                .ToList();
            RenderDoctorHourlyDetailGrid(docRecs, ptFilter);
        }

        private void RenderDoctorHourlyDetailGrid(List<CaseRecord> docRecs, string ptFilter)
        {
            if (_gridDoctorHourlyDetail == null) return;

            IEnumerable<CaseRecord> q = docRecs;
            if (_selectedDoctorHourFilter >= 0 && _selectedDoctorHourFilter <= 23)
            {
                int targetH = _selectedDoctorHourFilter;
                q = q.Where(r => r.ThoiGianDuyet.HasValue && r.ThoiGianDuyet.Value.Hour == targetH);
                _lblDoctorHourlyDetailHeader.Text = string.Format("Chi tiết dịch vụ khung giờ {0:00}:00 - {0:00}:59", targetH);
                if (_btnResetDocHourFilter != null) _btnResetDocHourFilter.Visible = true;
            }
            else if (_selectedDoctorHourFilter == -2)
            {
                q = q.Where(r => !r.ThoiGianDuyet.HasValue);
                _lblDoctorHourlyDetailHeader.Text = "Chi tiết dịch vụ không rõ giờ duyệt";
                if (_btnResetDocHourFilter != null) _btnResetDocHourFilter.Visible = true;
            }
            else
            {
                _lblDoctorHourlyDetailHeader.Text = "Chi tiết dịch vụ theo khung giờ (bấm 1 dòng giờ phía trên để lọc)";
                if (_btnResetDocHourFilter != null) _btnResetDocHourFilter.Visible = false;
            }

            DataTable dt = new DataTable();
            dt.Columns.Add("STT", typeof(int));
            dt.Columns.Add("Giờ duyệt", typeof(string));
            dt.Columns.Add("Nhóm", typeof(string));
            dt.Columns.Add("Phân loại", typeof(string));
            dt.Columns.Add("Tên dịch vụ (HIS)", typeof(string));
            dt.Columns.Add("Tổng ca", typeof(int));
            dt.Columns.Add("Ngoại trú", typeof(int));
            dt.Columns.Add("Nội trú", typeof(int));

            var rows = q
                .GroupBy(r => new
                {
                    Gio = r.ThoiGianDuyet.HasValue ? r.ThoiGianDuyet.Value.ToString("HH:mm", CultureInfo.InvariantCulture) : "-",
                    Nhom = r.GroupBucket,
                    PhanLoai = UltrasoundClassifier.GetDoctorDetailSubCategory(r.GroupBucket, r.LoaiSieuAm, r.LoaiXQuang),
                    Dv = r.TenDichVu
                })
                .Select(g => new
                {
                    g.Key.Gio,
                    g.Key.Nhom,
                    g.Key.PhanLoai,
                    g.Key.Dv,
                    Total = g.Sum(x => GetEffectiveCount(x, ptFilter)),
                    Out = g.Sum(x => ptFilter == "Nội trú" ? 0 : x.LuotNgoaiTru),
                    In = g.Sum(x => ptFilter == "Ngoại trú" ? 0 : x.LuotNoiTru)
                })
                .OrderBy(x => x.Gio)
                .ThenByDescending(x => x.Total)
                .ThenBy(x => x.Dv)
                .ToList();

            for (int i = 0; i < rows.Count; i++)
            {
                dt.Rows.Add(i + 1, rows[i].Gio, rows[i].Nhom, rows[i].PhanLoai, rows[i].Dv,
                    rows[i].Total, rows[i].Out, rows[i].In);
            }

            _gridDoctorHourlyDetail.DataSource = dt;
            if (_gridDoctorHourlyDetail.Columns.Count > 0)
            {
                _gridDoctorHourlyDetail.Columns["STT"].Width = 44;
                _gridDoctorHourlyDetail.Columns["Giờ duyệt"].Width = 74;
                _gridDoctorHourlyDetail.Columns["Nhóm"].Width = 88;
                _gridDoctorHourlyDetail.Columns["Phân loại"].Width = 155;
                _gridDoctorHourlyDetail.Columns["Tên dịch vụ (HIS)"].AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
                _gridDoctorHourlyDetail.Columns["Tổng ca"].Width = 72;
                _gridDoctorHourlyDetail.Columns["Ngoại trú"].Width = 76;
                _gridDoctorHourlyDetail.Columns["Nội trú"].Width = 70;
            }
        }

        private void OnDoctorGridCellClick(object sender, DataGridViewCellEventArgs e)
        {
            if (e.RowIndex < 0 || e.RowIndex >= _gridDoctors.Rows.Count) return;
            string docName = Convert.ToString(_gridDoctors.Rows[e.RowIndex].Cells["Bác sĩ duyệt"].Value);
            if (!string.IsNullOrEmpty(docName))
                ShowDoctorDetailView(docName);
        }

        private void OnDoctorCategoryGridClick(object sender, DataGridViewCellEventArgs e)
        {
            if (e.RowIndex < 0 || e.RowIndex >= _gridDoctorCategorySummary.Rows.Count) return;
            _selectedDoctorCategoryFilter = Convert.ToString(_gridDoctorCategorySummary.Rows[e.RowIndex].Cells["Phân loại"].Value);
            string ptFilter = _cboPatientType.SelectedItem != null ? _cboPatientType.SelectedItem.ToString() : "Tất cả";
            RenderDoctorDetailGrids(ptFilter);
        }

        private void CopyDoctorDetailToClipboard()
        {
            if (string.IsNullOrEmpty(_selectedDoctorBreakdown)) return;
            string ptFilter = _cboPatientType.SelectedItem != null ? _cboPatientType.SelectedItem.ToString() : "Tất cả";
            List<CaseRecord> docRecs = _filteredRecords
                .Where(r => string.Equals(r.NguoiDuyet, _selectedDoctorBreakdown, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (docRecs.Count == 0) return;

            StringBuilder sb = new StringBuilder();
            sb.AppendLine("CHI TIẾT CA DUYỆT — BS: " + _selectedDoctorBreakdown);
            if (_currentReport != null && !string.IsNullOrEmpty(_currentReport.DateRangeSubtitle))
                sb.AppendLine(_currentReport.DateRangeSubtitle);
            sb.AppendLine(string.Format("Tổng: {0} ca (Ngoại trú: {1}, Nội trú: {2})",
                docRecs.Sum(x => GetEffectiveCount(x, ptFilter)),
                docRecs.Sum(x => ptFilter == "Nội trú" ? 0 : x.LuotNgoaiTru),
                docRecs.Sum(x => ptFilter == "Ngoại trú" ? 0 : x.LuotNoiTru)));
            sb.AppendLine();

            var cats = docRecs
                .GroupBy(r => new
                {
                    Nhom = r.GroupBucket,
                    PhanLoai = UltrasoundClassifier.GetDoctorDetailSubCategory(r.GroupBucket, r.LoaiSieuAm, r.LoaiXQuang)
                })
                .Select(g => new
                {
                    g.Key.Nhom,
                    g.Key.PhanLoai,
                    Order = UltrasoundClassifier.GetModalitySortOrder(g.Key.Nhom),
                    Total = g.Sum(x => GetEffectiveCount(x, ptFilter)),
                    Out = g.Sum(x => ptFilter == "Nội trú" ? 0 : x.LuotNgoaiTru),
                    In = g.Sum(x => ptFilter == "Ngoại trú" ? 0 : x.LuotNoiTru)
                })
                .OrderBy(x => x.Order)
                .ThenByDescending(x => x.Total)
                .ToList();

            for (int i = 0; i < cats.Count; i++)
            {
                sb.AppendLine(string.Format("- {0}: {1} ca (Ngoại: {2}, Nội: {3})",
                    cats[i].PhanLoai, cats[i].Total, cats[i].Out, cats[i].In));
            }

            sb.AppendLine();
            sb.AppendLine("PHÂN BỐ THEO KHUNG GIỜ:");
            int cOff = docRecs.Where(r => ShiftFilter.Matches(r.ThoiGianDuyet, ShiftFilter.Office)).Sum(x => GetEffectiveCount(x, ptFilter));
            int cAfter = docRecs.Where(r => ShiftFilter.Matches(r.ThoiGianDuyet, ShiftFilter.AfterHours)).Sum(x => GetEffectiveCount(x, ptFilter));
            int cNight = docRecs.Where(r => ShiftFilter.Matches(r.ThoiGianDuyet, ShiftFilter.NightDuty)).Sum(x => GetEffectiveCount(x, ptFilter));
            sb.AppendLine(string.Format("- Hành chính: {0} ca | Ngoài giờ: {1} ca | Trực đêm: {2} ca", cOff, cAfter, cNight));
            for (int h = 0; h < 24; h++)
            {
                int hour = h;
                int cnt = docRecs.Where(r => r.ThoiGianDuyet.HasValue && r.ThoiGianDuyet.Value.Hour == hour).Sum(x => GetEffectiveCount(x, ptFilter));
                if (cnt > 0)
                    sb.AppendLine(string.Format("  • {0:00}:00-{0:00}:59: {1} ca", hour, cnt));
            }

            try
            {
                Clipboard.SetText(sb.ToString());
                _lblStatus.Text = "Đã copy chi tiết BS " + _selectedDoctorBreakdown + " vào Clipboard!";
            }
            catch (Exception ex)
            {
                MessageBox.Show(GetDialogOwner(), "Không copy được Clipboard: " + ex.Message, "Lỗi", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void RenderUltrasoundTypesGrid(string ptFilter)
        {
            DataTable dt = new DataTable();
            dt.Columns.Add("STT", typeof(int));
            dt.Columns.Add("Loại Siêu âm", typeof(string));
            dt.Columns.Add("Tổng ca", typeof(int));
            dt.Columns.Add("Số BN", typeof(int));
            dt.Columns.Add("Trực (0h-6h)", typeof(int));
            dt.Columns.Add("Ngoài giờ (6h-7h)", typeof(int));
            dt.Columns.Add("Hành chính (sau 7h)", typeof(int));
            dt.Columns.Add("Tỷ lệ (%)", typeof(string));
            dt.Columns.Add("Số bác sĩ", typeof(int));
            dt.Columns.Add("Ngoại trú", typeof(int));
            dt.Columns.Add("Nội trú", typeof(int));

            List<CaseRecord> usRecs = _filteredRecords.Where(r => r.IsUltrasound).ToList();
            int totalUs = usRecs.Sum(x => GetEffectiveCount(x, ptFilter));
            int totalUsBn = ShiftFilter.CountUniquePatients(usRecs);
            int totalSaTim = usRecs.Where(x => x.LoaiSieuAm == "Siêu âm Tim").Sum(x => GetEffectiveCount(x, ptFilter));
            int total0to6 = usRecs.Where(x => ShiftFilter.ClassifyUltrasoundDayTimeBucket(x.ThoiGianDuyet) == ShiftFilter.UsBucketDuty0To6).Sum(x => GetEffectiveCount(x, ptFilter));
            int total6to7 = usRecs.Where(x => ShiftFilter.ClassifyUltrasoundDayTimeBucket(x.ThoiGianDuyet) == ShiftFilter.UsBucketAfter6To7).Sum(x => GetEffectiveCount(x, ptFilter));
            int totalAfter7 = usRecs.Where(x => ShiftFilter.ClassifyUltrasoundDayTimeBucket(x.ThoiGianDuyet) == ShiftFilter.UsBucketOfficeAfter7).Sum(x => GetEffectiveCount(x, ptFilter));
            int totalUnknown = usRecs.Where(x => ShiftFilter.ClassifyUltrasoundDayTimeBucket(x.ThoiGianDuyet) == ShiftFilter.UsBucketUnknown).Sum(x => GetEffectiveCount(x, ptFilter));

            if (_lblUsCardAllVal != null)
            {
                _lblUsCardAllVal.Text = totalUs.ToString("N0");
                _lblUsCardAllSub.Text = string.Format("{0:N0} BN • SA Tim: {1:N0}", totalUsBn, totalSaTim);
            }
            if (_lblUsCard0To6Val != null)
            {
                double pct = totalUs > 0 ? (total0to6 * 100.0 / totalUs) : 0.0;
                _lblUsCard0To6Val.Text = total0to6.ToString("N0");
                _lblUsCard0To6Sub.Text = pct.ToString("0.0", CultureInfo.InvariantCulture) + "% tổng SA";
            }
            if (_lblUsCard6To7Val != null)
            {
                double pct = totalUs > 0 ? (total6to7 * 100.0 / totalUs) : 0.0;
                _lblUsCard6To7Val.Text = total6to7.ToString("N0");
                _lblUsCard6To7Sub.Text = pct.ToString("0.0", CultureInfo.InvariantCulture) + "% tổng SA";
            }
            if (_lblUsCardAfter7Val != null)
            {
                double pct = totalUs > 0 ? (totalAfter7 * 100.0 / totalUs) : 0.0;
                _lblUsCardAfter7Val.Text = totalAfter7.ToString("N0");
                _lblUsCardAfter7Sub.Text = pct.ToString("0.0", CultureInfo.InvariantCulture) + "% tổng SA" +
                    (totalUnknown > 0 ? (" • " + totalUnknown + " rõ?") : "");
            }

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
                .ToList();

            for (int i = 0; i < rows.Count; i++)
            {
                double pct = totalUs > 0 ? (rows[i].Total * 100.0 / totalUs) : 0.0;
                dt.Rows.Add(
                    i + 1, rows[i].Loai, rows[i].Total, rows[i].Patients,
                    rows[i].B0to6, rows[i].B6to7, rows[i].BAfter7,
                    pct.ToString("0.0", CultureInfo.InvariantCulture) + "%",
                    rows[i].Docs, rows[i].Out, rows[i].In);
            }

            _gridUsTypes.DataSource = dt;
            if (_gridUsTypes.Columns.Count > 0)
            {
                _gridUsTypes.Columns["STT"].Width = 42;
                _gridUsTypes.Columns["Loại Siêu âm"].AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
                _gridUsTypes.Columns["Loại Siêu âm"].MinimumWidth = 140;
                _gridUsTypes.Columns["Tổng ca"].Width = 68;
                _gridUsTypes.Columns["Số BN"].Width = 60;
                _gridUsTypes.Columns["Trực (0h-6h)"].Width = 82;
                _gridUsTypes.Columns["Ngoài giờ (6h-7h)"].Width = 86;
                _gridUsTypes.Columns["Hành chính (sau 7h)"].Width = 96;
                _gridUsTypes.Columns["Tỷ lệ (%)"].Width = 68;
                _gridUsTypes.Columns["Số bác sĩ"].Width = 66;
                _gridUsTypes.Columns["Ngoại trú"].Width = 72;
                _gridUsTypes.Columns["Nội trú"].Width = 66;
                for (int c = 2; c < _gridUsTypes.Columns.Count; c++)
                {
                    _gridUsTypes.Columns[c].DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
                }
            }
        }

        private void OnUsTypesGridCellFormatting(object sender, DataGridViewCellFormattingEventArgs e)
        {
            if (e.RowIndex < 0 || e.ColumnIndex < 2 || _gridUsTypes == null) return;
            string colName = _gridUsTypes.Columns[e.ColumnIndex].Name;
            if (colName == "Tổng ca")
            {
                e.CellStyle.Font = _gridBoldFont;
                e.CellStyle.ForeColor = Color.FromArgb(15, 23, 42);
            }
            else if (colName == "Trực (0h-6h)" || colName == "Ngoài giờ (6h-7h)" || colName == "Hành chính (sau 7h)")
            {
                int v;
                if (e.Value != null && int.TryParse(Convert.ToString(e.Value), out v) && v == 0)
                    e.CellStyle.ForeColor = Color.FromArgb(180, 190, 204);
                else if (colName == "Trực (0h-6h)")
                    e.CellStyle.ForeColor = Color.FromArgb(109, 40, 217);
                else if (colName == "Ngoài giờ (6h-7h)")
                    e.CellStyle.ForeColor = Color.FromArgb(180, 83, 9);
                else
                    e.CellStyle.ForeColor = Color.FromArgb(4, 120, 87);
            }
            else if (e.Value != null)
            {
                int v;
                if (int.TryParse(Convert.ToString(e.Value), out v) && v == 0)
                    e.CellStyle.ForeColor = Color.FromArgb(180, 190, 204);
            }
        }

        private void OnUsTypesGridClick(object sender, DataGridViewCellEventArgs e)
        {
            if (e.RowIndex < 0 || e.RowIndex >= _gridUsTypes.Rows.Count) return;
            _selectedUsTypeDrilldown = Convert.ToString(_gridUsTypes.Rows[e.RowIndex].Cells["Loại Siêu âm"].Value);
            _btnResetUsFilter.Visible = true;
            RenderUltrasoundDetailGrid();
        }

        private void RenderUltrasoundDetailGrid()
        {
            string ptFilter = _cboPatientType.SelectedItem != null ? _cboPatientType.SelectedItem.ToString() : "Tất cả";
            DataTable dt = new DataTable();
            dt.Columns.Add("STT", typeof(int));
            dt.Columns.Add("Loại Siêu âm", typeof(string));
            dt.Columns.Add("Tên dịch vụ (HIS)", typeof(string));
            dt.Columns.Add("Bác sĩ duyệt", typeof(string));
            dt.Columns.Add("Tổng ca", typeof(int));
            dt.Columns.Add("Trực (0-6h)", typeof(int));
            dt.Columns.Add("NG (6-7h)", typeof(int));
            dt.Columns.Add("HC (>7h)", typeof(int));
            dt.Columns.Add("Ngoại trú", typeof(int));
            dt.Columns.Add("Nội trú", typeof(int));

            IEnumerable<CaseRecord> q = _filteredRecords.Where(r => r.IsUltrasound);
            List<string> filterParts = new List<string>();
            if (!string.IsNullOrEmpty(_selectedUsTypeDrilldown))
            {
                q = q.Where(r => string.Equals(
                    string.IsNullOrEmpty(r.LoaiSieuAm) ? "Siêu âm khác" : r.LoaiSieuAm,
                    _selectedUsTypeDrilldown,
                    StringComparison.OrdinalIgnoreCase));
                filterParts.Add(_selectedUsTypeDrilldown);
            }
            if (!string.IsNullOrEmpty(_selectedUsTimeBucketDrilldown) &&
                _selectedUsTimeBucketDrilldown != ShiftFilter.UsBucketAll)
            {
                string targetBucket = _selectedUsTimeBucketDrilldown;
                q = q.Where(r => ShiftFilter.ClassifyUltrasoundDayTimeBucket(r.ThoiGianDuyet) == targetBucket);
                filterParts.Add(ShiftFilter.GetUltrasoundDayTimeBucketLabel(targetBucket));
            }

            if (filterParts.Count > 0)
            {
                _lblUsDetailHeader.Text = "Chi tiết Siêu âm — " + string.Join(" • ", filterParts.ToArray());
                if (_btnResetUsFilter != null) _btnResetUsFilter.Visible = true;
            }
            else
            {
                _lblUsDetailHeader.Text = "Chi tiết dịch vụ Siêu âm theo tên HIS & bác sĩ duyệt (bấm ô giờ hoặc dòng loại ở trên để lọc)";
                if (_btnResetUsFilter != null) _btnResetUsFilter.Visible = false;
            }

            var rows = q
                .GroupBy(r => new { Loai = r.LoaiSieuAm, Dv = r.TenDichVu, Doc = r.NguoiDuyet })
                .Select(g => new
                {
                    g.Key.Loai,
                    g.Key.Dv,
                    g.Key.Doc,
                    Total = g.Sum(x => GetEffectiveCount(x, ptFilter)),
                    B0to6 = g.Where(x => ShiftFilter.ClassifyUltrasoundDayTimeBucket(x.ThoiGianDuyet) == ShiftFilter.UsBucketDuty0To6).Sum(x => GetEffectiveCount(x, ptFilter)),
                    B6to7 = g.Where(x => ShiftFilter.ClassifyUltrasoundDayTimeBucket(x.ThoiGianDuyet) == ShiftFilter.UsBucketAfter6To7).Sum(x => GetEffectiveCount(x, ptFilter)),
                    BAfter7 = g.Where(x => ShiftFilter.ClassifyUltrasoundDayTimeBucket(x.ThoiGianDuyet) == ShiftFilter.UsBucketOfficeAfter7).Sum(x => GetEffectiveCount(x, ptFilter)),
                    Out = g.Sum(x => ptFilter == "Nội trú" ? 0 : x.LuotNgoaiTru),
                    In = g.Sum(x => ptFilter == "Ngoại trú" ? 0 : x.LuotNoiTru)
                })
                .OrderByDescending(x => x.Total)
                .ThenBy(x => x.Dv)
                .ToList();

            for (int i = 0; i < rows.Count; i++)
            {
                dt.Rows.Add(i + 1, rows[i].Loai, rows[i].Dv, rows[i].Doc,
                    rows[i].Total, rows[i].B0to6, rows[i].B6to7, rows[i].BAfter7,
                    rows[i].Out, rows[i].In);
            }

            _gridUsDetail.DataSource = dt;
            if (_gridUsDetail.Columns.Count > 0)
            {
                _gridUsDetail.Columns["STT"].Width = 42;
                _gridUsDetail.Columns["Loại Siêu âm"].Width = 152;
                _gridUsDetail.Columns["Tên dịch vụ (HIS)"].AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
                _gridUsDetail.Columns["Bác sĩ duyệt"].Width = 165;
                _gridUsDetail.Columns["Tổng ca"].Width = 62;
                _gridUsDetail.Columns["Trực (0-6h)"].Width = 74;
                _gridUsDetail.Columns["NG (6-7h)"].Width = 66;
                _gridUsDetail.Columns["HC (>7h)"].Width = 64;
                _gridUsDetail.Columns["Ngoại trú"].Width = 68;
                _gridUsDetail.Columns["Nội trú"].Width = 62;
                for (int c = 4; c < _gridUsDetail.Columns.Count; c++)
                {
                    _gridUsDetail.Columns[c].DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
                }
            }
        }

        private static bool IsSingleMetricCardClean(Panel panel, Label titleLbl, Label valLbl, Label subLbl)
        {
            if (panel == null || titleLbl == null || valLbl == null || subLbl == null)
                return false;
            if (!valLbl.Visible || valLbl.Width <= 0 || valLbl.Height <= 0)
                return false;
            if (!panel.ClientRectangle.Contains(valLbl.Bounds))
                return false;
            if (titleLbl.Bounds.IntersectsWith(valLbl.Bounds))
                return false;
            if (subLbl.Bounds.IntersectsWith(valLbl.Bounds))
                return false;
            Size measured = TextRenderer.MeasureText(
                valLbl.Text ?? "",
                valLbl.Font,
                new Size(int.MaxValue, int.MaxValue),
                TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
            return valLbl.Width >= measured.Width;
        }

        internal bool VerifyAllMetricCardsVisibleNoOverlapForTest()
        {
            bool kpiOk =
                IsSingleMetricCardClean(_kpiCard1, _kpiTotalTitle, _kpiTotalVal, _kpiTotalSub) &&
                IsSingleMetricCardClean(_kpiCard2, _kpiDoctorsTitle, _kpiDoctorsVal, _kpiDoctorsSub) &&
                IsSingleMetricCardClean(_kpiCard3, _kpiOutInTitle, _kpiOutInVal, _kpiOutInSub) &&
                IsSingleMetricCardClean(_kpiCard4, _kpiUsTitle, _kpiUsVal, _kpiUsSub);
            if (!kpiOk) return false;

            if (_tabs != null && _tabs.SelectedIndex == 3)
            {
                bool usCardsOk =
                    IsSingleMetricCardClean(_pnlUsCardAll, _lblUsCardAllTitle, _lblUsCardAllVal, _lblUsCardAllSub) &&
                    IsSingleMetricCardClean(_pnlUsCard0To6, _lblUsCard0To6Title, _lblUsCard0To6Val, _lblUsCard0To6Sub) &&
                    IsSingleMetricCardClean(_pnlUsCard6To7, _lblUsCard6To7Title, _lblUsCard6To7Val, _lblUsCard6To7Sub) &&
                    IsSingleMetricCardClean(_pnlUsCardAfter7, _lblUsCardAfter7Title, _lblUsCardAfter7Val, _lblUsCardAfter7Sub);
                if (!usCardsOk) return false;
            }
            return true;
        }

        internal bool VerifyUltrasoundSummaryAndCompactLayoutForTest(ParsedReportResult rep)
        {
            if (_tabs == null || _tabs.TabPages.Count < 8) return false;
            if (_tabs.TabPages[3].Text != "Siêu âm") return false;

            _currentReport = rep;
            _selectedUsTypeDrilldown = "";
            _selectedUsTimeBucketDrilldown = ShiftFilter.UsBucketAll;
            PopulateFilterCombosFromReport();
            ApplyFiltersAndRender();
            Application.DoEvents();

            // 1) All tabs fit without truncation AND are clickable via real WM_NCHITTEST + WM_LBUTTONDOWN
            ModernTabControl mt = _tabs as ModernTabControl;
            bool tabsNoTruncOk = (mt != null) && mt.VerifyAllTabsNoTruncationForTest();
            bool tabsClickableOk = (mt != null) && mt.VerifyAllTabsClickableForTest();

            // 2) Group dropdown eliminates duplicate "SIÊU ÂM" and filters cleanly
            bool hasTongSa = _cboGroup.Items.Contains(OnlyUltrasoundToken);
            bool hasSaTq = _cboGroup.Items.Contains(GeneralUltrasoundToken);
            bool hasRawDupSa = false;
            for (int i = 0; i < _cboGroup.Items.Count; i++)
            {
                if (string.Equals(Convert.ToString(_cboGroup.Items[i]), "SIÊU ÂM", StringComparison.OrdinalIgnoreCase))
                    hasRawDupSa = true;
            }
            int idxSaTq = _cboGroup.Items.IndexOf(GeneralUltrasoundToken);
            _cboGroup.SelectedIndex = idxSaTq;
            int cntSaTq = _filteredRecords.Count;
            int idxTongSa = _cboGroup.Items.IndexOf(OnlyUltrasoundToken);
            _cboGroup.SelectedIndex = idxTongSa;
            int cntTongSa = _filteredRecords.Count;
            _cboGroup.SelectedIndex = 0;
            bool groupFilterOk = hasTongSa && hasSaTq && !hasRawDupSa && cntSaTq == 4 && cntTongSa == 6;

            // 3) Tab-aware KPI strip & visible/unobstructed card numbers across Tab 0, Tab 3, Tab 4
            _tabs.SelectedIndex = 0;
            Application.DoEvents();
            bool kpiAllOk = (_kpiTotalTitle.Text == "TỔNG CA ĐÃ DUYỆT") &&
                            (_kpiTotalVal.Text == "7") &&
                            (_kpiTotalSub.Text.IndexOf("Chỉ định đã duyệt", StringComparison.Ordinal) >= 0) &&
                            VerifyAllMetricCardsVisibleNoOverlapForTest();

            _tabs.SelectedIndex = 3;
            Application.DoEvents();
            bool kpiUsOk = (_kpiTotalTitle.Text == "TỔNG SIÊU ÂM ĐÃ DUYỆT") &&
                           (_kpiTotalVal.Text == "6") &&
                           (_kpiUsVal.Text == "4 / 2") &&
                           VerifyAllMetricCardsVisibleNoOverlapForTest();

            _tabs.SelectedIndex = 4;
            Application.DoEvents();
            bool kpiXqOk = (_kpiTotalTitle.Text == "TỔNG X-QUANG ĐÃ DUYỆT") &&
                           (_kpiTotalVal.Text == "1") &&
                           (_kpiUsVal.Text == "1 / 0") &&
                           VerifyAllMetricCardsVisibleNoOverlapForTest();

            // 4) Switch back to Tab 3 ('Siêu âm') and verify summary cards + time-bucket drilldown
            _tabs.SelectedIndex = 3;
            Application.DoEvents();
            bool totalsOk = (_lblUsCardAllVal.Text == "6") &&
                            (_lblUsCard0To6Val.Text == "2") &&
                            (_lblUsCard6To7Val.Text == "1") &&
                            (_lblUsCardAfter7Val.Text == "3") &&
                            _lblUsCardAllSub.Text.Contains("SA Tim: 2");

            bool gridColsOk = _gridUsTypes != null &&
                              _gridUsTypes.Columns.Contains("Trực (0h-6h)") &&
                              _gridUsTypes.Columns.Contains("Ngoài giờ (6h-7h)") &&
                              _gridUsTypes.Columns.Contains("Hành chính (sau 7h)");

            // Drilldown by time bucket 0h-6h -> expect 2 rows (1 SA thường + 1 SA Tim)
            SelectUsTimeBucketFilter(ShiftFilter.UsBucketDuty0To6);
            int rows0to6 = _gridUsDetail.Rows.Count;
            bool drill0to6Ok = (rows0to6 == 2) && _btnResetUsFilter.Visible;

            // Reset back to All
            SelectUsTimeBucketFilter(ShiftFilter.UsBucketAll);
            bool drillResetOk = (_gridUsDetail.Rows.Count == 6) && !_btnResetUsFilter.Visible;

            // Collapse/expand top bar check
            int expandedH = _pnlTop.Height;
            SetTopCardCollapsed(true);
            int collapsedH = _pnlTop.Height;
            SetTopCardCollapsed(false);
            int restoredH = _pnlTop.Height;
            bool collapseOk = (collapsedH < expandedH) && (restoredH == expandedH);

            return tabsNoTruncOk && tabsClickableOk && groupFilterOk && kpiAllOk && kpiUsOk && kpiXqOk &&
                   totalsOk && gridColsOk && drill0to6Ok && drillResetOk && collapseOk;
        }

        private void RenderXQuangTypesGrid(string ptFilter)
        {
            DataTable dt = new DataTable();
            dt.Columns.Add("STT", typeof(int));
            dt.Columns.Add("Loại X-Quang", typeof(string));
            dt.Columns.Add("Tổng ca", typeof(int));
            dt.Columns.Add("Số BN", typeof(int));
            dt.Columns.Add("Tỷ lệ (%)", typeof(string));
            dt.Columns.Add("Số bác sĩ", typeof(int));
            dt.Columns.Add("Ngoại trú", typeof(int));
            dt.Columns.Add("Nội trú", typeof(int));

            List<CaseRecord> xqRecs = _filteredRecords.Where(r => r.GroupBucket == "X-Quang").ToList();
            int totalXq = xqRecs.Sum(x => GetEffectiveCount(x, ptFilter));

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
                dt.Rows.Add(i + 1, rows[i].Loai, rows[i].Total, rows[i].Patients,
                    pct.ToString("0.0", CultureInfo.InvariantCulture) + "%", rows[i].Docs, rows[i].Out, rows[i].In);
            }

            _gridXqTypes.DataSource = dt;
            if (_gridXqTypes.Columns.Count > 0)
            {
                _gridXqTypes.Columns["STT"].Width = 48;
                _gridXqTypes.Columns["Loại X-Quang"].AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
                _gridXqTypes.Columns["Tổng ca"].Width = 82;
                _gridXqTypes.Columns["Số BN"].Width = 76;
                _gridXqTypes.Columns["Tỷ lệ (%)"].Width = 82;
                _gridXqTypes.Columns["Số bác sĩ"].Width = 82;
                _gridXqTypes.Columns["Ngoại trú"].Width = 82;
                _gridXqTypes.Columns["Nội trú"].Width = 82;
            }
        }

        private void OnXqTypesGridClick(object sender, DataGridViewCellEventArgs e)
        {
            if (e.RowIndex < 0 || e.RowIndex >= _gridXqTypes.Rows.Count) return;
            _selectedXqTypeDrilldown = Convert.ToString(_gridXqTypes.Rows[e.RowIndex].Cells["Loại X-Quang"].Value);
            _btnResetXqFilter.Visible = true;
            RenderXQuangDetailGrid();
        }

        private void RenderXQuangDetailGrid()
        {
            string ptFilter = _cboPatientType.SelectedItem != null ? _cboPatientType.SelectedItem.ToString() : "Tất cả";
            DataTable dt = new DataTable();
            dt.Columns.Add("STT", typeof(int));
            dt.Columns.Add("Loại X-Quang", typeof(string));
            dt.Columns.Add("Tên dịch vụ (HIS)", typeof(string));
            dt.Columns.Add("Bác sĩ duyệt", typeof(string));
            dt.Columns.Add("Tổng ca", typeof(int));
            dt.Columns.Add("Ngoại trú", typeof(int));
            dt.Columns.Add("Nội trú", typeof(int));

            IEnumerable<CaseRecord> q = _filteredRecords.Where(r => r.GroupBucket == "X-Quang");
            if (!string.IsNullOrEmpty(_selectedXqTypeDrilldown))
            {
                q = q.Where(r => string.Equals(
                    string.IsNullOrEmpty(r.LoaiXQuang) ? "X-Quang khác" : r.LoaiXQuang,
                    _selectedXqTypeDrilldown,
                    StringComparison.OrdinalIgnoreCase));
                _lblXqDetailHeader.Text = "Chi tiết loại X-Quang: " + _selectedXqTypeDrilldown;
            }
            else
            {
                _lblXqDetailHeader.Text = "Chi tiết dịch vụ X-Quang theo tên HIS & bác sĩ duyệt";
            }

            var rows = q
                .GroupBy(r => new { Loai = r.LoaiXQuang, Dv = r.TenDichVu, Doc = r.NguoiDuyet })
                .Select(g => new
                {
                    g.Key.Loai,
                    g.Key.Dv,
                    g.Key.Doc,
                    Total = g.Sum(x => GetEffectiveCount(x, ptFilter)),
                    Out = g.Sum(x => ptFilter == "Nội trú" ? 0 : x.LuotNgoaiTru),
                    In = g.Sum(x => ptFilter == "Ngoại trú" ? 0 : x.LuotNoiTru)
                })
                .OrderByDescending(x => x.Total)
                .ThenBy(x => x.Dv)
                .ToList();

            for (int i = 0; i < rows.Count; i++)
            {
                dt.Rows.Add(i + 1, rows[i].Loai, rows[i].Dv, rows[i].Doc, rows[i].Total, rows[i].Out, rows[i].In);
            }

            _gridXqDetail.DataSource = dt;
            if (_gridXqDetail.Columns.Count > 0)
            {
                _gridXqDetail.Columns["STT"].Width = 48;
                _gridXqDetail.Columns["Loại X-Quang"].Width = 140;
                _gridXqDetail.Columns["Tên dịch vụ (HIS)"].AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
                _gridXqDetail.Columns["Bác sĩ duyệt"].Width = 180;
                _gridXqDetail.Columns["Tổng ca"].Width = 76;
                _gridXqDetail.Columns["Ngoại trú"].Width = 76;
                _gridXqDetail.Columns["Nội trú"].Width = 76;
            }
        }

        private void RenderDailyGrid(string ptFilter)
        {
            if (_gridDaily == null) return;

            DataTable dt = new DataTable();
            dt.Columns.Add("STT", typeof(int));
            dt.Columns.Add("Ngày", typeof(string));
            dt.Columns.Add("Thứ", typeof(string));
            dt.Columns.Add("Tổng ca", typeof(int));
            dt.Columns.Add("Số BN", typeof(int));
            dt.Columns.Add("Siêu âm", typeof(int));
            dt.Columns.Add("X-Quang", typeof(int));
            dt.Columns.Add("CT", typeof(int));
            dt.Columns.Add("MRI", typeof(int));
            dt.Columns.Add("Số BS", typeof(int));
            dt.Columns.Add("Ngoại trú", typeof(int));
            dt.Columns.Add("Nội trú", typeof(int));

            var rows = _filteredRecords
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

            for (int i = 0; i < rows.Count; i++)
            {
                string dateLabel = rows[i].Date == DateTime.MinValue
                    ? "(Không rõ ngày)"
                    : rows[i].Date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
                string dowLabel = rows[i].Date == DateTime.MinValue
                    ? "-"
                    : ShiftFilter.GetVietnameseDayOfWeek(rows[i].Date);
                dt.Rows.Add(i + 1, dateLabel, dowLabel, rows[i].Total, rows[i].Patients,
                    rows[i].Us, rows[i].Xq, rows[i].Ct, rows[i].Mri, rows[i].Docs, rows[i].Out, rows[i].In);
            }

            _gridDaily.DataSource = dt;
            if (_gridDaily.Columns.Count > 0)
            {
                _gridDaily.Columns["STT"].Width = 46;
                _gridDaily.Columns["Ngày"].AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
                _gridDaily.Columns["Ngày"].MinimumWidth = 104;
                _gridDaily.Columns["Thứ"].Width = 54;
                _gridDaily.Columns["Tổng ca"].Width = 80;
                _gridDaily.Columns["Số BN"].Width = 74;
                _gridDaily.Columns["Siêu âm"].Width = 78;
                _gridDaily.Columns["X-Quang"].Width = 78;
                _gridDaily.Columns["CT"].Width = 58;
                _gridDaily.Columns["MRI"].Width = 58;
                _gridDaily.Columns["Số BS"].Width = 68;
                _gridDaily.Columns["Ngoại trú"].Width = 82;
                _gridDaily.Columns["Nội trú"].Width = 76;
            }
        }

        private void OnDailyGridCellClick(object sender, DataGridViewCellEventArgs e)
        {
            if (e.RowIndex < 0 || e.RowIndex >= _gridDaily.Rows.Count) return;
            _selectedDailyDateKey = Convert.ToString(_gridDaily.Rows[e.RowIndex].Cells["Ngày"].Value);
            if (_btnResetDailyFilter != null) _btnResetDailyFilter.Visible = true;
            string ptFilter = _cboPatientType.SelectedItem != null ? _cboPatientType.SelectedItem.ToString() : "Tất cả";
            RenderDailyDetailGrid(ptFilter);
        }

        private void RenderDailyDetailGrid(string ptFilter)
        {
            if (_gridDailyDoctors == null) return;

            DataTable dt = new DataTable();
            dt.Columns.Add("STT", typeof(int));
            dt.Columns.Add("Ngày", typeof(string));
            dt.Columns.Add("Bác sĩ duyệt", typeof(string));
            dt.Columns.Add("Tổng ca", typeof(int));
            dt.Columns.Add("Số BN", typeof(int));
            dt.Columns.Add("Siêu âm", typeof(int));
            dt.Columns.Add("X-Quang", typeof(int));
            dt.Columns.Add("CT", typeof(int));
            dt.Columns.Add("MRI", typeof(int));
            dt.Columns.Add("Ngoại trú", typeof(int));
            dt.Columns.Add("Nội trú", typeof(int));

            IEnumerable<CaseRecord> q = _filteredRecords;
            if (!string.IsNullOrEmpty(_selectedDailyDateKey))
            {
                q = q.Where(r =>
                {
                    string lbl = r.ThoiGianDuyet.HasValue
                        ? r.ThoiGianDuyet.Value.Date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)
                        : "(Không rõ ngày)";
                    return string.Equals(lbl, _selectedDailyDateKey, StringComparison.OrdinalIgnoreCase);
                });
                _lblDailyDetailHeader.Text = "Chi tiết bác sĩ duyệt ngày: " + _selectedDailyDateKey;
                if (_btnResetDailyFilter != null) _btnResetDailyFilter.Visible = true;
            }
            else
            {
                _lblDailyDetailHeader.Text = "Chi tiết theo ngày & bác sĩ duyệt (bấm 1 ngày phía trên để lọc)";
                if (_btnResetDailyFilter != null) _btnResetDailyFilter.Visible = false;
            }

            var rows = q
                .GroupBy(r => new
                {
                    Date = r.ThoiGianDuyet.HasValue ? r.ThoiGianDuyet.Value.Date : DateTime.MinValue,
                    Doctor = r.NguoiDuyet
                })
                .Select(g => new
                {
                    g.Key.Date,
                    g.Key.Doctor,
                    Total = g.Sum(x => GetEffectiveCount(x, ptFilter)),
                    Patients = ShiftFilter.CountUniquePatients(g),
                    Out = g.Sum(x => ptFilter == "Nội trú" ? 0 : x.LuotNgoaiTru),
                    In = g.Sum(x => ptFilter == "Ngoại trú" ? 0 : x.LuotNoiTru),
                    Us = g.Where(x => x.GroupBucket == "Siêu âm").Sum(x => GetEffectiveCount(x, ptFilter)),
                    Xq = g.Where(x => x.GroupBucket == "X-Quang").Sum(x => GetEffectiveCount(x, ptFilter)),
                    Ct = g.Where(x => x.GroupBucket == "CT").Sum(x => GetEffectiveCount(x, ptFilter)),
                    Mri = g.Where(x => x.GroupBucket == "MRI").Sum(x => GetEffectiveCount(x, ptFilter))
                })
                .OrderByDescending(x => x.Date)
                .ThenByDescending(x => x.Total)
                .ThenBy(x => x.Doctor)
                .ToList();

            for (int i = 0; i < rows.Count; i++)
            {
                string dateLabel = rows[i].Date == DateTime.MinValue
                    ? "(Không rõ ngày)"
                    : rows[i].Date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
                dt.Rows.Add(i + 1, dateLabel, rows[i].Doctor, rows[i].Total, rows[i].Patients,
                    rows[i].Us, rows[i].Xq, rows[i].Ct, rows[i].Mri, rows[i].Out, rows[i].In);
            }

            _gridDailyDoctors.DataSource = dt;
            if (_gridDailyDoctors.Columns.Count > 0)
            {
                _gridDailyDoctors.Columns["STT"].Width = 46;
                _gridDailyDoctors.Columns["Ngày"].Width = 104;
                _gridDailyDoctors.Columns["Bác sĩ duyệt"].AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
                _gridDailyDoctors.Columns["Tổng ca"].Width = 78;
                _gridDailyDoctors.Columns["Số BN"].Width = 72;
                _gridDailyDoctors.Columns["Siêu âm"].Width = 76;
                _gridDailyDoctors.Columns["X-Quang"].Width = 76;
                _gridDailyDoctors.Columns["CT"].Width = 58;
                _gridDailyDoctors.Columns["MRI"].Width = 58;
                _gridDailyDoctors.Columns["Ngoại trú"].Width = 78;
                _gridDailyDoctors.Columns["Nội trú"].Width = 74;
            }
        }

        private void RenderServiceDetailGrid(string ptFilter)
        {
            DataTable dt = new DataTable();
            dt.Columns.Add("STT", typeof(int));
            dt.Columns.Add("Nhóm dịch vụ", typeof(string));
            dt.Columns.Add("Phân loại", typeof(string));
            dt.Columns.Add("Tên dịch vụ", typeof(string));
            dt.Columns.Add("Bác sĩ duyệt", typeof(string));
            dt.Columns.Add("Tổng ca", typeof(int));
            dt.Columns.Add("Ngoại trú", typeof(int));
            dt.Columns.Add("Nội trú", typeof(int));

            var rows = _filteredRecords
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

            for (int i = 0; i < rows.Count; i++)
            {
                dt.Rows.Add(i + 1, rows[i].Nhom, rows[i].PhanLoai,
                    rows[i].Dv, rows[i].Doc, rows[i].Total, rows[i].Out, rows[i].In);
            }

            _gridServiceDetail.DataSource = dt;
            if (_gridServiceDetail.Columns.Count > 0)
            {
                _gridServiceDetail.Columns["STT"].Width = 48;
                _gridServiceDetail.Columns["Nhóm dịch vụ"].Width = 140;
                _gridServiceDetail.Columns["Phân loại"].Width = 155;
                _gridServiceDetail.Columns["Tên dịch vụ"].AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
                _gridServiceDetail.Columns["Bác sĩ duyệt"].Width = 175;
                _gridServiceDetail.Columns["Tổng ca"].Width = 76;
                _gridServiceDetail.Columns["Ngoại trú"].Width = 76;
                _gridServiceDetail.Columns["Nội trú"].Width = 76;
            }
        }

        private void CopySummaryToClipboard()
        {
            if (_filteredRecords == null || _filteredRecords.Count == 0)
            {
                MessageBox.Show(GetDialogOwner(), "Không có dữ liệu để copy.", "Thông báo", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            string ptFilter = _cboPatientType.SelectedItem != null ? _cboPatientType.SelectedItem.ToString() : "Tất cả";
            string shiftFilter = (_cboShift != null && _cboShift.SelectedItem != null) ? _cboShift.SelectedItem.ToString() : ShiftFilter.All;
            int sumTotal = _filteredRecords.Sum(r => GetEffectiveCount(r, ptFilter));
            int uniquePatients = ShiftFilter.CountUniquePatients(_filteredRecords);
            int sumOut = _filteredRecords.Sum(r => ptFilter == "Nội trú" ? 0 : r.LuotNgoaiTru);
            int sumIn = _filteredRecords.Sum(r => ptFilter == "Ngoại trú" ? 0 : r.LuotNoiTru);
            int sumUs = _filteredRecords.Where(r => r.GroupBucket == "Siêu âm").Sum(r => GetEffectiveCount(r, ptFilter));
            int sumXq = _filteredRecords.Where(r => r.GroupBucket == "X-Quang").Sum(r => GetEffectiveCount(r, ptFilter));
            int sumCt = _filteredRecords.Where(r => r.GroupBucket == "CT").Sum(r => GetEffectiveCount(r, ptFilter));
            int sumMri = _filteredRecords.Where(r => r.GroupBucket == "MRI").Sum(r => GetEffectiveCount(r, ptFilter));

            StringBuilder sb = new StringBuilder();
            sb.AppendLine("THỐNG KÊ CA DUYỆT CĐHA (RIS00B0300302)");
            if (_currentReport != null && !string.IsNullOrEmpty(_currentReport.DateRangeSubtitle))
                sb.AppendLine(_currentReport.DateRangeSubtitle);
            if (shiftFilter != ShiftFilter.All)
                sb.AppendLine("Khung giờ: " + shiftFilter);
            sb.AppendLine(string.Format(
                "Tổng số ca: {0} ca / {1} BN (Siêu âm: {2}, X-Quang: {3}, CT: {4}, MRI: {5} | Ngoại trú: {6}, Nội trú: {7})",
                sumTotal, uniquePatients, sumUs, sumXq, sumCt, sumMri, sumOut, sumIn));
            sb.AppendLine();
            sb.AppendLine("THEO BÁC SĨ DUYỆT:");
            var docs = _filteredRecords
                .GroupBy(r => r.NguoiDuyet, StringComparer.OrdinalIgnoreCase)
                .Select(g => new
                {
                    Doc = g.Key,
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
                .ToList();
            for (int i = 0; i < docs.Count; i++)
            {
                sb.AppendLine(string.Format(
                    "- {0}: {1} ca / {2} BN (SA: {3}, XQ: {4}, CT: {5}, MRI: {6} | Ngoại: {7}, Nội: {8})",
                    docs[i].Doc, docs[i].Total, docs[i].Patients, docs[i].Us, docs[i].Xq, docs[i].Ct, docs[i].Mri, docs[i].Out, docs[i].In));
            }

            var dayList = _filteredRecords
                .GroupBy(r => r.ThoiGianDuyet.HasValue ? r.ThoiGianDuyet.Value.Date : DateTime.MinValue)
                .Select(g => new
                {
                    Date = g.Key,
                    Total = g.Sum(x => GetEffectiveCount(x, ptFilter)),
                    Patients = ShiftFilter.CountUniquePatients(g),
                    Us = g.Where(x => x.GroupBucket == "Siêu âm").Sum(x => GetEffectiveCount(x, ptFilter)),
                    Xq = g.Where(x => x.GroupBucket == "X-Quang").Sum(x => GetEffectiveCount(x, ptFilter)),
                    Ct = g.Where(x => x.GroupBucket == "CT").Sum(x => GetEffectiveCount(x, ptFilter)),
                    Mri = g.Where(x => x.GroupBucket == "MRI").Sum(x => GetEffectiveCount(x, ptFilter))
                })
                .OrderByDescending(x => x.Date)
                .ToList();
            if (dayList.Count > 1)
            {
                sb.AppendLine();
                sb.AppendLine("THEO NGÀY:");
                for (int i = 0; i < dayList.Count; i++)
                {
                    string dl = dayList[i].Date == DateTime.MinValue
                        ? "(Không rõ ngày)"
                        : (dayList[i].Date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) + " (" + ShiftFilter.GetVietnameseDayOfWeek(dayList[i].Date) + ")");
                    sb.AppendLine(string.Format("- {0}: {1} ca / {2} BN (SA: {3}, XQ: {4}, CT: {5}, MRI: {6})",
                        dl, dayList[i].Total, dayList[i].Patients, dayList[i].Us, dayList[i].Xq, dayList[i].Ct, dayList[i].Mri));
                }
            }

            List<CaseRecord> usRecs = _filteredRecords.Where(r => r.IsUltrasound).ToList();
            if (usRecs.Count > 0)
            {
                int usTotalAll = usRecs.Sum(x => GetEffectiveCount(x, ptFilter));
                int us06 = usRecs.Where(x => ShiftFilter.ClassifyUltrasoundDayTimeBucket(x.ThoiGianDuyet) == ShiftFilter.UsBucketDuty0To6).Sum(x => GetEffectiveCount(x, ptFilter));
                int us67 = usRecs.Where(x => ShiftFilter.ClassifyUltrasoundDayTimeBucket(x.ThoiGianDuyet) == ShiftFilter.UsBucketAfter6To7).Sum(x => GetEffectiveCount(x, ptFilter));
                int us7p = usRecs.Where(x => ShiftFilter.ClassifyUltrasoundDayTimeBucket(x.ThoiGianDuyet) == ShiftFilter.UsBucketOfficeAfter7).Sum(x => GetEffectiveCount(x, ptFilter));
                sb.AppendLine();
                sb.AppendLine(string.Format("SIÊU ÂM (GỒM CẢ TIM): {0} ca (Trực 0h-6h: {1} | Ngoài giờ 6h-7h: {2} | Hành chính sau 7h: {3}):", usTotalAll, us06, us67, us7p));
                var usList = usRecs
                    .GroupBy(r => r.LoaiSieuAm)
                    .Select(g => new { Loai = g.Key, Total = g.Sum(x => GetEffectiveCount(x, ptFilter)) })
                    .OrderByDescending(x => x.Total)
                    .ToList();
                for (int i = 0; i < usList.Count; i++)
                    sb.AppendLine("- " + usList[i].Loai + ": " + usList[i].Total + " ca");
            }

            List<CaseRecord> xqRecs = _filteredRecords.Where(r => r.GroupBucket == "X-Quang").ToList();
            if (xqRecs.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("PHÂN LOẠI X-QUANG (" + xqRecs.Sum(x => GetEffectiveCount(x, ptFilter)) + " ca):");
                var xqList = xqRecs
                    .GroupBy(r => string.IsNullOrEmpty(r.LoaiXQuang) ? "X-Quang khác" : r.LoaiXQuang)
                    .Select(g => new { Loai = g.Key, Order = g.Key == "X-Quang (KTS)" ? 0 : 1, Total = g.Sum(x => GetEffectiveCount(x, ptFilter)) })
                    .OrderBy(x => x.Order)
                    .ThenByDescending(x => x.Total)
                    .ToList();
                for (int i = 0; i < xqList.Count; i++)
                    sb.AppendLine("- " + xqList[i].Loai + ": " + xqList[i].Total + " ca");
            }

            try
            {
                Clipboard.SetText(sb.ToString());
                _lblStatus.Text = "Đã copy tóm tắt vào Clipboard!";
            }
            catch (Exception ex)
            {
                MessageBox.Show(GetDialogOwner(), "Không copy được Clipboard: " + ex.Message, "Lỗi", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private string BuildActiveFilterSummary()
        {
            List<string> parts = new List<string>();
            string docFilter = GetSelectedDoctorName();
            if (!string.IsNullOrEmpty(docFilter)) parts.Add("BS=" + docFilter);
            string grpFilter = _cboGroup.SelectedItem != null ? _cboGroup.SelectedItem.ToString() : AllCdhaToken;
            if (grpFilter != AllCdhaToken) parts.Add("Nhóm=" + grpFilter);
            string usFilter = _cboUsType.SelectedItem != null ? _cboUsType.SelectedItem.ToString() : AllUsTypesToken;
            if (usFilter != AllUsTypesToken) parts.Add("LoạiSA=" + usFilter);
            string ptFilter = _cboPatientType.SelectedItem != null ? _cboPatientType.SelectedItem.ToString() : "Tất cả";
            if (ptFilter != "Tất cả") parts.Add("ĐT=" + ptFilter);
            string shiftFilter = (_cboShift != null && _cboShift.SelectedItem != null) ? _cboShift.SelectedItem.ToString() : ShiftFilter.All;
            if (shiftFilter != ShiftFilter.All) parts.Add("KhungGio=" + shiftFilter);
            string search = (_txtSearchService.Text ?? "").Trim();
            if (!string.IsNullOrEmpty(search)) parts.Add("Tìm='" + search + "'");
            return parts.Count > 0 ? string.Join(", ", parts.ToArray()) : "Toàn khoa CĐHA";
        }

        private void ExportReport()
        {
            if (_filteredRecords == null || _filteredRecords.Count == 0)
            {
                MessageBox.Show(GetDialogOwner(), "Không có dữ liệu để xuất Excel.", "Thông báo", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            using (SaveFileDialog sfd = new SaveFileDialog())
            {
                sfd.Title = "Xuất báo cáo thống kê CĐHA";
                sfd.Filter = "Excel Workbook (*.xlsx)|*.xlsx|CSV (UTF-8) (*.csv)|*.csv";
                sfd.DefaultExt = "xlsx";
                sfd.FileName = "ThongKe_CDHA_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".xlsx";
                if (sfd.ShowDialog(GetDialogOwner()) != DialogResult.OK) return;

                string ext = Path.GetExtension(sfd.FileName) ?? "";
                if (string.Equals(ext, ".csv", StringComparison.OrdinalIgnoreCase))
                {
                    ExportCsvToPath(sfd.FileName);
                    return;
                }

                try
                {
                    string ptFilter = _cboPatientType.SelectedItem != null ? _cboPatientType.SelectedItem.ToString() : "Tất cả";
                    string subtitle = _currentReport != null ? (_currentReport.DateRangeSubtitle ?? "") : "";
                    string filterSummary = BuildActiveFilterSummary();
                    RisExcelExporter.ExportWorkbook(sfd.FileName, _filteredRecords, ptFilter, subtitle, filterSummary);
                    _lblStatus.Text = "Đã xuất Excel (6 sheet): " + Path.GetFileName(sfd.FileName);

                    DialogResult openRes = MessageBox.Show(
                        this,
                        "Đã xuất file Excel 6 sheet thành công!\nBạn có muốn mở file ngay không?",
                        "Xuất Excel thành công",
                        MessageBoxButtons.YesNo,
                        MessageBoxIcon.Information);
                    if (openRes == DialogResult.Yes)
                    {
                        try { System.Diagnostics.Process.Start(sfd.FileName); } catch { }
                    }
                }
                catch (Exception ex)
                {
                    MessageBox.Show(GetDialogOwner(), "Lỗi khi xuất Excel: " + ex.Message, "Lỗi", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        }

        private void OpenDataCleanupDialog()
        {
            string activePath = _currentReport != null ? (_currentReport.SourceFilePath ?? "") : "";
            using (DataCleanupDialog dlg = new DataCleanupDialog(_config.GetEffectiveExportFolder(), activePath, _dpiScale))
            {
                dlg.ShowDialog(GetDialogOwner());
                if (dlg.TotalDeletedCount > 0)
                {
                    _lblStatus.Text = string.Format(
                        "Đã xoá {0:N0} file DATA, giải phóng {1}.",
                        dlg.TotalDeletedCount,
                        DataCleanupHelper.FormatFileSize(dlg.TotalFreedBytes));
                    if (dlg.DeletedActiveFile)
                    {
                        _config.LastExcelPath = "";
                        _config.Save();
                        UpdateExportTimeBadge();
                    }
                }
            }
        }

        private void ExportCsvToPath(string csvPath)
        {
            try
            {
                DataGridView activeGrid = _gridServiceDetail;
                if (_tabs.SelectedIndex == 0)
                {
                    if (_pnlDoctorDetailView.Visible)
                        activeGrid = (_doctorDetailTabs != null && _doctorDetailTabs.SelectedIndex == 1)
                            ? (DataGridView)_gridDoctorHourly
                            : _gridDoctorCategorySummary;
                    else
                        activeGrid = _gridDoctors;
                }
                else if (_tabs.SelectedIndex == 1)
                {
                    activeGrid = (_pnlUsDocDetailView != null && _pnlUsDocDetailView.Visible)
                        ? (DataGridView)_gridUsDocCategorySummary
                        : _gridUsDoctors;
                }
                else if (_tabs.SelectedIndex == 2)
                    activeGrid = _gridMatrix;
                else if (_tabs.SelectedIndex == 3)
                    activeGrid = _gridUsTypes;
                else if (_tabs.SelectedIndex == 4)
                    activeGrid = _gridXqTypes;
                else if (_tabs.SelectedIndex == 5)
                    activeGrid = _gridDaily;
                else if (_tabs.SelectedIndex == 6)
                    activeGrid = _gridDoctors;

                StringBuilder sb = new StringBuilder();
                List<string> headers = new List<string>();
                for (int c = 0; c < activeGrid.Columns.Count; c++)
                    headers.Add(CsvEscape(activeGrid.Columns[c].HeaderText));
                sb.AppendLine(string.Join(",", headers.ToArray()));

                for (int r = 0; r < activeGrid.Rows.Count; r++)
                {
                    List<string> vals = new List<string>();
                    for (int c = 0; c < activeGrid.Columns.Count; c++)
                        vals.Add(CsvEscape(Convert.ToString(activeGrid.Rows[r].Cells[c].Value)));
                    sb.AppendLine(string.Join(",", vals.ToArray()));
                }

                // Append TỔNG CỘNG summary row summing numeric count columns
                string[] sumCols = new string[] {
                    "Tổng ca", "Ngoại trú", "Nội trú", "Siêu âm", "X-Quang", "CT", "MRI",
                    "SA thường", "SA Mạch máu", "SA Doppler thai", "SA Xơ gan", "SA 3D/4D", "SA Tim",
                    "XQ (KTS)", "XQ khác"
                };
                List<string> totalRow = new List<string>();
                for (int c = 0; c < activeGrid.Columns.Count; c++)
                {
                    string hdr = activeGrid.Columns[c].HeaderText;
                    if (c == 0)
                    {
                        totalRow.Add("");
                    }
                    else if (c == 1)
                    {
                        totalRow.Add(CsvEscape("TỔNG CỘNG"));
                    }
                    else if (hdr == "Số BN")
                    {
                        totalRow.Add(ShiftFilter.CountUniquePatients(_filteredRecords).ToString(CultureInfo.InvariantCulture));
                    }
                    else if (sumCols.Contains(hdr))
                    {
                        int sum = 0;
                        for (int r = 0; r < activeGrid.Rows.Count; r++)
                        {
                            int v;
                            if (int.TryParse(Convert.ToString(activeGrid.Rows[r].Cells[c].Value), out v))
                                sum += v;
                        }
                        totalRow.Add(sum.ToString(CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        totalRow.Add("");
                    }
                }
                sb.AppendLine(string.Join(",", totalRow.ToArray()));

                // UTF-8 with BOM so Excel renders Vietnamese accurately
                File.WriteAllText(csvPath, sb.ToString(), new UTF8Encoding(true));
                _lblStatus.Text = "Đã xuất CSV: " + Path.GetFileName(csvPath);
            }
            catch (Exception ex)
            {
                MessageBox.Show(GetDialogOwner(), "Lỗi khi xuất CSV: " + ex.Message, "Lỗi", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private static string CsvEscape(string s)
        {
            if (s == null) return "";
            if (s.IndexOf(',') >= 0 || s.IndexOf('"') >= 0 || s.IndexOf('\n') >= 0 || s.IndexOf('\r') >= 0)
                return "\"" + s.Replace("\"", "\"\"") + "\"";
            return s;
        }

        private void SafeInvoke(Action act)
        {
            if (IsDisposed || !IsHandleCreated) return;
            try { BeginInvoke(act); } catch { }
        }
    }
}
