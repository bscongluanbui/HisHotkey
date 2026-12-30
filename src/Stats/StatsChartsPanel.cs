using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace HisStats
{
    public class StatsChartsPanel : Panel
    {
        private class HitRegion
        {
            public RectangleF Bounds;
            public GraphicsPath Path;
            public string TooltipText;
        }

        private class ChartCanvas : Panel
        {
            public Action<Graphics, Rectangle, List<HitRegion>> DrawAction;
            private readonly List<HitRegion> _hits = new List<HitRegion>();
            private readonly ToolTip _toolTip;
            private string _lastTip = "";

            public ChartCanvas(ToolTip toolTip)
            {
                _toolTip = toolTip;
                DoubleBuffered = true;
                BackColor = Color.White;
                ResizeRedraw = true;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                ClearHits();
                Graphics g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
                if (DrawAction != null)
                    DrawAction(g, new Rectangle(0, 0, Width, Height), _hits);
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                string found = "";
                for (int i = _hits.Count - 1; i >= 0; i--)
                {
                    HitRegion hr = _hits[i];
                    if (hr.Path != null)
                    {
                        if (hr.Path.IsVisible(e.Location))
                        {
                            found = hr.TooltipText;
                            break;
                        }
                    }
                    else if (hr.Bounds.Contains(e.Location))
                    {
                        found = hr.TooltipText;
                        break;
                    }
                }

                if (found != _lastTip)
                {
                    _lastTip = found;
                    if (string.IsNullOrEmpty(found))
                        _toolTip.Hide(this);
                    else
                        _toolTip.SetToolTip(this, found);
                }
            }

            protected override void OnMouseLeave(EventArgs e)
            {
                base.OnMouseLeave(e);
                _lastTip = "";
                _toolTip.Hide(this);
            }

            private void ClearHits()
            {
                for (int i = 0; i < _hits.Count; i++)
                {
                    if (_hits[i].Path != null)
                    {
                        _hits[i].Path.Dispose();
                        _hits[i].Path = null;
                    }
                }
                _hits.Clear();
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing) ClearHits();
                base.Dispose(disposing);
            }
        }

        private class ModalityItem
        {
            public string Name;
            public int Count;
            public int Patients;
            public int Out;
            public int In;
            public Color Color;
        }

        private class DoctorBarItem
        {
            public string Name;
            public int Total;
            public int Patients;
            public int Sa;
            public int Xq;
            public int Ct;
            public int Mri;
            public int Out;
            public int In;
            public bool IsMe;
        }

        private class ServiceBarItem
        {
            public string Name;
            public string Group;
            public string SubCategory;
            public int Total;
            public int Patients;
            public int Out;
            public int In;
            public Color Color;
        }

        private class CategoryBarItem
        {
            public string Name;
            public string Group;
            public int Count;
            public int Patients;
            public int Out;
            public int In;
            public Color Color;
        }

        private class TimeBucketItem
        {
            public string Label;
            public string SubLabel;
            public string TooltipTitle;
            public int Total;
            public int Patients;
            public int Sa;
            public int Xq;
            public int Ct;
            public int Mri;
            public bool IsNonOffice;
        }

        private static readonly Color ColSa = Color.FromArgb(2, 132, 199);
        private static readonly Color ColXq = Color.FromArgb(16, 185, 129);
        private static readonly Color ColCt = Color.FromArgb(245, 158, 11);
        private static readonly Color ColMri = Color.FromArgb(139, 92, 246);
        private static readonly Color ColOut = Color.FromArgb(14, 165, 233);
        private static readonly Color ColIn = Color.FromArgb(99, 102, 241);
        private static readonly Color ColNight = Color.FromArgb(245, 158, 11);
        private static readonly Color ColText = Color.FromArgb(15, 23, 42);
        private static readonly Color ColMuted = Color.FromArgb(100, 116, 139);
        private static readonly Color ColBorder = Color.FromArgb(226, 232, 240);

        private readonly ToolTip _toolTip;
        private readonly Label _lblSummary;
        private readonly TableLayoutPanel _chartGrid;
        private readonly ChartCanvas _canvasModality;
        private readonly ChartCanvas _canvasDoctors;
        private readonly ChartCanvas _canvasCategories;
        private readonly ChartCanvas _canvasTime;

        private Button _btnCatAll;
        private Button _btnCatUs;
        private Button _btnCatXq;
        private Button _btnTimeHour;
        private Button _btnTimeDay;

        private readonly bool _singleDoctorMode;
        private string _subjectLabel = "";
        private string _catMode = "ALL"; // ALL, SA, XQ
        private string _timeMode = "HOUR"; // HOUR, DAY
        private int _lastDistinctDates = -1;

        private int _totalCases = 0;
        private int _totalPatients = 0;
        private int _totalOut = 0;
        private int _totalIn = 0;
        private List<ModalityItem> _modalityItems = new List<ModalityItem>();
        private List<DoctorBarItem> _doctorItems = new List<DoctorBarItem>();
        private List<ServiceBarItem> _serviceItems = new List<ServiceBarItem>();
        private List<CategoryBarItem> _categoryAllItems = new List<CategoryBarItem>();
        private List<TimeBucketItem> _hourItems = new List<TimeBucketItem>();
        private List<TimeBucketItem> _dayItems = new List<TimeBucketItem>();

        private readonly float _dpiScale;

        private int S(int px)
        {
            return (int)Math.Round(px * _dpiScale);
        }

        public StatsChartsPanel() : this(false, HisQuickHistory.Win32Helper.GetSystemDpiScale())
        {
        }

        public StatsChartsPanel(bool singleDoctorMode) : this(singleDoctorMode, HisQuickHistory.Win32Helper.GetSystemDpiScale())
        {
        }

        public StatsChartsPanel(bool singleDoctorMode, float dpiScale)
        {
            _singleDoctorMode = singleDoctorMode;
            _dpiScale = (dpiScale >= 0.9f && dpiScale <= 4.0f) ? dpiScale : 1f;
            BackColor = Color.FromArgb(241, 245, 249);
            DoubleBuffered = true;

            _toolTip = new ToolTip();
            _toolTip.InitialDelay = 120;
            _toolTip.ReshowDelay = 60;
            _toolTip.AutoPopDelay = 15000;

            Panel toolbar = new Panel();
            toolbar.Dock = DockStyle.Top;
            toolbar.Height = S(36);
            toolbar.BackColor = Color.FromArgb(248, 250, 252);
            toolbar.Paint += delegate(object s, PaintEventArgs e)
            {
                using (Pen p = new Pen(ColBorder))
                    e.Graphics.DrawLine(p, 0, toolbar.Height - 1, toolbar.Width, toolbar.Height - 1);
            };
            Controls.Add(toolbar);

            _lblSummary = new Label();
            _lblSummary.Text = "Biểu đồ trực quan: 0 ca / 0 BN";
            _lblSummary.Font = new Font("Segoe UI", 9F, FontStyle.Bold);
            _lblSummary.ForeColor = Color.FromArgb(30, 41, 59);
            _lblSummary.AutoSize = true;
            _lblSummary.Location = new Point(S(10), S(9));
            toolbar.Controls.Add(_lblSummary);

            Button btnSavePng = new Button();
            btnSavePng.Text = "Lưu ảnh biểu đồ (.png)";
            btnSavePng.Size = new Size(S(162), S(26));
            btnSavePng.FlatStyle = FlatStyle.Flat;
            btnSavePng.FlatAppearance.BorderSize = 0;
            btnSavePng.BackColor = Color.FromArgb(2, 132, 199);
            btnSavePng.ForeColor = Color.White;
            btnSavePng.Font = new Font("Segoe UI", 8.5F, FontStyle.Bold);
            btnSavePng.Cursor = Cursors.Hand;
            btnSavePng.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            btnSavePng.Location = new Point(toolbar.Width - S(172), S(5));
            btnSavePng.Click += delegate { SaveChartsPng(); };
            toolbar.Controls.Add(btnSavePng);

            _chartGrid = new TableLayoutPanel();
            _chartGrid.Dock = DockStyle.Fill;
            _chartGrid.BackColor = Color.FromArgb(241, 245, 249);
            _chartGrid.Padding = new Padding(6);
            _chartGrid.ColumnCount = 2;
            _chartGrid.RowCount = 2;
            _chartGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
            _chartGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
            _chartGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 50f));
            _chartGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 50f));
            Controls.Add(_chartGrid);
            _chartGrid.BringToFront();

            // Card 1: Modality donut + Out/In bar
            _canvasModality = new ChartCanvas(_toolTip);
            _canvasModality.DrawAction = DrawModalityChart;
            _chartGrid.Controls.Add(BuildCard("Tỷ trọng theo Nhóm CĐHA", _canvasModality, null), 0, 0);

            // Card 2: Top doctors stacked bar (or top services in single-doctor mode)
            _canvasDoctors = new ChartCanvas(_toolTip);
            _canvasDoctors.DrawAction = _singleDoctorMode
                ? (Action<Graphics, Rectangle, List<HitRegion>>)DrawTopServicesChart
                : DrawDoctorsChart;
            Panel docLegend = BuildDocLegendPanel();
            _chartGrid.Controls.Add(
                BuildCard(_singleDoctorMode ? "Top Dịch vụ duyệt nhiều nhất (HIS)" : "Top Bác sĩ duyệt (theo nhóm CĐHA)", _canvasDoctors, docLegend),
                1, 0);

            // Card 3: US & X-Quang subtypes with mode toggles
            _canvasCategories = new ChartCanvas(_toolTip);
            _canvasCategories.DrawAction = DrawCategoriesChart;
            Panel catToggles = BuildCategoryTogglePanel();
            _chartGrid.Controls.Add(BuildCard("Phân loại Siêu âm & X-Quang", _canvasCategories, catToggles), 0, 1);

            // Card 4: Hourly / Daily distribution with mode toggles
            _canvasTime = new ChartCanvas(_toolTip);
            _canvasTime.DrawAction = DrawTimeChart;
            Panel timeToggles = BuildTimeTogglePanel();
            _chartGrid.Controls.Add(BuildCard("Phân bố theo Giờ / Theo Ngày", _canvasTime, timeToggles), 1, 1);

            UpdateToggleStyles();
        }

        private Panel BuildCard(string title, ChartCanvas canvas, Control rightHeaderControl)
        {
            Panel card = new Panel();
            card.Dock = DockStyle.Fill;
            card.Margin = new Padding(4);
            card.Padding = new Padding(1);
            card.BackColor = Color.White;
            card.Paint += delegate(object s, PaintEventArgs e)
            {
                using (Pen p = new Pen(ColBorder))
                    e.Graphics.DrawRectangle(p, 0, 0, card.Width - 1, card.Height - 1);
            };

            Panel hdr = new Panel();
            hdr.Dock = DockStyle.Top;
            hdr.Height = S(30);
            hdr.BackColor = Color.FromArgb(248, 250, 252);
            hdr.Paint += delegate(object s, PaintEventArgs e)
            {
                using (Pen p = new Pen(Color.FromArgb(226, 232, 240)))
                    e.Graphics.DrawLine(p, 0, hdr.Height - 1, hdr.Width, hdr.Height - 1);
            };
            card.Controls.Add(hdr);

            Label lbl = new Label();
            lbl.Text = title;
            lbl.Font = new Font("Segoe UI", 8.75F, FontStyle.Bold);
            lbl.ForeColor = Color.FromArgb(30, 41, 59);
            lbl.AutoSize = true;
            lbl.Location = new Point(S(10), S(7));
            hdr.Controls.Add(lbl);

            if (rightHeaderControl != null)
            {
                rightHeaderControl.Anchor = AnchorStyles.Top | AnchorStyles.Right;
                rightHeaderControl.Location = new Point(hdr.Width - rightHeaderControl.Width - S(6), S(4));
                hdr.Controls.Add(rightHeaderControl);
            }

            canvas.Dock = DockStyle.Fill;
            card.Controls.Add(canvas);
            canvas.BringToFront();
            return card;
        }

        private Panel BuildDocLegendPanel()
        {
            Panel p = new Panel();
            p.Size = new Size(S(168), S(22));
            p.BackColor = Color.Transparent;
            p.Paint += delegate(object s, PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                string[] labels = new string[] { "SA", "XQ", "CT", "MRI" };
                Color[] colors = new Color[] { ColSa, ColXq, ColCt, ColMri };
                int x = S(2);
                using (Font f = new Font("Segoe UI", 7.5F, FontStyle.Regular))
                {
                    for (int i = 0; i < labels.Length; i++)
                    {
                        using (SolidBrush br = new SolidBrush(colors[i]))
                            g.FillRectangle(br, x, S(6), S(9), S(9));
                        TextRenderer.DrawText(g, labels[i], f, new Point(x + S(11), S(3)), ColMuted);
                        x += S(i == 3 ? 40 : 38);
                    }
                }
            };
            return p;
        }

        private Panel BuildCategoryTogglePanel()
        {
            Panel p = new Panel();
            p.Size = new Size(S(168), S(22));
            p.BackColor = Color.Transparent;

            _btnCatAll = CreateMiniToggle("Tất cả", S(52), 0);
            _btnCatAll.Click += delegate { _catMode = "ALL"; UpdateToggleStyles(); _canvasCategories.Invalidate(); };
            _btnCatUs = CreateMiniToggle("Siêu âm", S(56), S(54));
            _btnCatUs.Click += delegate { _catMode = "SA"; UpdateToggleStyles(); _canvasCategories.Invalidate(); };
            _btnCatXq = CreateMiniToggle("X-Quang", S(56), S(112));
            _btnCatXq.Click += delegate { _catMode = "XQ"; UpdateToggleStyles(); _canvasCategories.Invalidate(); };

            p.Controls.Add(_btnCatAll);
            p.Controls.Add(_btnCatUs);
            p.Controls.Add(_btnCatXq);
            return p;
        }

        private Panel BuildTimeTogglePanel()
        {
            Panel p = new Panel();
            p.Size = new Size(S(124), S(22));
            p.BackColor = Color.Transparent;

            _btnTimeHour = CreateMiniToggle("Theo giờ", S(60), 0);
            _btnTimeHour.Click += delegate { _timeMode = "HOUR"; UpdateToggleStyles(); _canvasTime.Invalidate(); };
            _btnTimeDay = CreateMiniToggle("Theo ngày", S(62), S(62));
            _btnTimeDay.Click += delegate { _timeMode = "DAY"; UpdateToggleStyles(); _canvasTime.Invalidate(); };

            p.Controls.Add(_btnTimeHour);
            p.Controls.Add(_btnTimeDay);
            return p;
        }

        private Button CreateMiniToggle(string text, int width, int x)
        {
            Button b = new Button();
            b.Text = text;
            b.Size = new Size(width, S(21));
            b.Location = new Point(x, 0);
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderSize = 1;
            b.Font = new Font("Segoe UI", 7.25F, FontStyle.Bold);
            b.Cursor = Cursors.Hand;
            return b;
        }

        private void UpdateToggleStyles()
        {
            ApplyMiniToggleStyle(_btnCatAll, _catMode == "ALL");
            ApplyMiniToggleStyle(_btnCatUs, _catMode == "SA");
            ApplyMiniToggleStyle(_btnCatXq, _catMode == "XQ");
            ApplyMiniToggleStyle(_btnTimeHour, _timeMode == "HOUR");
            ApplyMiniToggleStyle(_btnTimeDay, _timeMode == "DAY");
        }

        private static void ApplyMiniToggleStyle(Button b, bool active)
        {
            if (b == null) return;
            if (active)
            {
                b.BackColor = Color.FromArgb(2, 132, 199);
                b.ForeColor = Color.White;
                b.FlatAppearance.BorderColor = Color.FromArgb(2, 132, 199);
            }
            else
            {
                b.BackColor = Color.White;
                b.ForeColor = Color.FromArgb(71, 85, 105);
                b.FlatAppearance.BorderColor = Color.FromArgb(203, 213, 225);
            }
        }

        private static int GetEffectiveCount(CaseRecord r, string ptFilter)
        {
            if (ptFilter == "Ngoại trú") return r.LuotNgoaiTru;
            if (ptFilter == "Nội trú") return r.LuotNoiTru;
            return r.TongLuot;
        }

        public void UpdateData(List<CaseRecord> records, string patientTypeFilter, string loggedInDoctor)
        {
            UpdateData(records, patientTypeFilter, loggedInDoctor, "");
        }

        public void UpdateData(List<CaseRecord> records, string patientTypeFilter, string loggedInDoctor, string subjectLabel)
        {
            List<CaseRecord> list = records ?? new List<CaseRecord>();
            string ptFilter = string.IsNullOrEmpty(patientTypeFilter) ? "Tất cả" : patientTypeFilter;
            string meNorm = UltrasoundClassifier.NormalizeText(loggedInDoctor ?? "");
            _subjectLabel = subjectLabel ?? "";

            _totalCases = list.Sum(r => GetEffectiveCount(r, ptFilter));
            _totalPatients = ShiftFilter.CountUniquePatients(list);
            _totalOut = list.Sum(r => ptFilter == "Nội trú" ? 0 : r.LuotNgoaiTru);
            _totalIn = list.Sum(r => ptFilter == "Ngoại trú" ? 0 : r.LuotNoiTru);

            if (!string.IsNullOrEmpty(_subjectLabel))
            {
                _lblSummary.Text = string.Format(
                    "Biểu đồ {0}: {1:N0} ca / {2:N0} BN  (Ngoại trú: {3:N0} • Nội trú: {4:N0})",
                    _subjectLabel, _totalCases, _totalPatients, _totalOut, _totalIn);
            }
            else
            {
                _lblSummary.Text = string.Format(
                    "Biểu đồ trực quan: {0:N0} ca / {1:N0} BN  (Ngoại trú: {2:N0} • Nội trú: {3:N0})",
                    _totalCases, _totalPatients, _totalOut, _totalIn);
            }

            // 1. Modality breakdown
            _modalityItems = new List<ModalityItem>();
            string[] mods = new string[] { "Siêu âm", "X-Quang", "CT", "MRI" };
            Color[] modColors = new Color[] { ColSa, ColXq, ColCt, ColMri };
            for (int i = 0; i < mods.Length; i++)
            {
                string mName = mods[i];
                List<CaseRecord> sub = list.Where(r => r.GroupBucket == mName).ToList();
                int cnt = sub.Sum(r => GetEffectiveCount(r, ptFilter));
                if (cnt > 0)
                {
                    _modalityItems.Add(new ModalityItem
                    {
                        Name = mName,
                        Count = cnt,
                        Patients = ShiftFilter.CountUniquePatients(sub),
                        Out = sub.Sum(r => ptFilter == "Nội trú" ? 0 : r.LuotNgoaiTru),
                        In = sub.Sum(r => ptFilter == "Ngoại trú" ? 0 : r.LuotNoiTru),
                        Color = modColors[i]
                    });
                }
            }

            // 2. Top 9 doctors stacked bar (or top 9 services in single-doctor mode)
            if (_singleDoctorMode)
            {
                _serviceItems = list
                    .GroupBy(r => new { Dv = r.TenDichVu, Grp = r.GroupBucket })
                    .Select(g => new ServiceBarItem
                    {
                        Name = g.Key.Dv,
                        Group = g.Key.Grp,
                        SubCategory = UltrasoundClassifier.GetDoctorDetailSubCategory(
                            g.Key.Grp,
                            g.First().LoaiSieuAm,
                            g.First().LoaiXQuang),
                        Total = g.Sum(x => GetEffectiveCount(x, ptFilter)),
                        Patients = ShiftFilter.CountUniquePatients(g),
                        Out = g.Sum(x => ptFilter == "Nội trú" ? 0 : x.LuotNgoaiTru),
                        In = g.Sum(x => ptFilter == "Ngoại trú" ? 0 : x.LuotNoiTru),
                        Color = GetModalityColor(g.Key.Grp)
                    })
                    .OrderByDescending(x => x.Total)
                    .ThenBy(x => x.Name)
                    .Take(9)
                    .ToList();
                _doctorItems = new List<DoctorBarItem>();
            }
            else
            {
                _doctorItems = list
                    .GroupBy(r => r.NguoiDuyet, StringComparer.OrdinalIgnoreCase)
                    .Select(g => new DoctorBarItem
                    {
                        Name = g.Key,
                        Total = g.Sum(x => GetEffectiveCount(x, ptFilter)),
                        Patients = ShiftFilter.CountUniquePatients(g),
                        Sa = g.Where(x => x.GroupBucket == "Siêu âm").Sum(x => GetEffectiveCount(x, ptFilter)),
                        Xq = g.Where(x => x.GroupBucket == "X-Quang").Sum(x => GetEffectiveCount(x, ptFilter)),
                        Ct = g.Where(x => x.GroupBucket == "CT").Sum(x => GetEffectiveCount(x, ptFilter)),
                        Mri = g.Where(x => x.GroupBucket == "MRI").Sum(x => GetEffectiveCount(x, ptFilter)),
                        Out = g.Sum(x => ptFilter == "Nội trú" ? 0 : x.LuotNgoaiTru),
                        In = g.Sum(x => ptFilter == "Ngoại trú" ? 0 : x.LuotNoiTru),
                        IsMe = !string.IsNullOrEmpty(meNorm) && UltrasoundClassifier.NormalizeText(g.Key) == meNorm
                    })
                    .OrderByDescending(x => x.Total)
                    .ThenBy(x => x.Name)
                    .Take(9)
                    .ToList();
                _serviceItems = new List<ServiceBarItem>();
            }

            // 3. Subtypes (SA + X-Quang)
            _categoryAllItems = new List<CategoryBarItem>();
            string[] usNames = new string[] {
                "Siêu âm thường", "Siêu âm đầu dò", "Siêu âm Mạch máu", "Siêu âm Doppler thai",
                "Siêu âm Xơ gan", "Siêu âm 3D/4D", "Siêu âm Tim"
            };
            Color[] usColors = new Color[] {
                Color.FromArgb(2, 132, 199),
                Color.FromArgb(20, 184, 166),
                Color.FromArgb(14, 165, 233),
                Color.FromArgb(56, 189, 248),
                Color.FromArgb(99, 102, 241),
                Color.FromArgb(139, 92, 246),
                Color.FromArgb(236, 72, 153)
            };
            for (int i = 0; i < usNames.Length; i++)
            {
                string nm = usNames[i];
                List<CaseRecord> sub = list.Where(r => r.GroupBucket == "Siêu âm" &&
                    (string.IsNullOrEmpty(r.LoaiSieuAm) ? "Siêu âm thường" : r.LoaiSieuAm) == nm).ToList();
                int cnt = sub.Sum(r => GetEffectiveCount(r, ptFilter));
                if (cnt > 0)
                {
                    _categoryAllItems.Add(new CategoryBarItem
                    {
                        Name = nm,
                        Group = "Siêu âm",
                        Count = cnt,
                        Patients = ShiftFilter.CountUniquePatients(sub),
                        Out = sub.Sum(r => ptFilter == "Nội trú" ? 0 : r.LuotNgoaiTru),
                        In = sub.Sum(r => ptFilter == "Ngoại trú" ? 0 : r.LuotNoiTru),
                        Color = usColors[i]
                    });
                }
            }
            string[] xqNames = new string[] { "X-Quang (KTS)", "X-Quang khác" };
            Color[] xqColors = new Color[] { Color.FromArgb(16, 185, 129), Color.FromArgb(20, 184, 166) };
            for (int i = 0; i < xqNames.Length; i++)
            {
                string nm = xqNames[i];
                List<CaseRecord> sub = list.Where(r => r.GroupBucket == "X-Quang" &&
                    (r.LoaiXQuang == "X-Quang (KTS)" ? "X-Quang (KTS)" : "X-Quang khác") == nm).ToList();
                int cnt = sub.Sum(r => GetEffectiveCount(r, ptFilter));
                if (cnt > 0)
                {
                    _categoryAllItems.Add(new CategoryBarItem
                    {
                        Name = nm,
                        Group = "X-Quang",
                        Count = cnt,
                        Patients = ShiftFilter.CountUniquePatients(sub),
                        Out = sub.Sum(r => ptFilter == "Nội trú" ? 0 : r.LuotNgoaiTru),
                        In = sub.Sum(r => ptFilter == "Ngoại trú" ? 0 : r.LuotNoiTru),
                        Color = xqColors[i]
                    });
                }
            }
            _categoryAllItems = _categoryAllItems.OrderByDescending(x => x.Count).ThenBy(x => x.Name).ToList();

            // 4. Hourly buckets (0..23)
            _hourItems = new List<TimeBucketItem>();
            for (int h = 0; h < 24; h++)
            {
                int hour = h;
                List<CaseRecord> sub = list.Where(r => r.ThoiGianDuyet.HasValue && r.ThoiGianDuyet.Value.Hour == hour).ToList();
                int nonOff = sub.Where(r => ShiftFilter.Matches(r.ThoiGianDuyet, ShiftFilter.NonOffice)).Sum(r => GetEffectiveCount(r, ptFilter));
                int tot = sub.Sum(r => GetEffectiveCount(r, ptFilter));
                _hourItems.Add(new TimeBucketItem
                {
                    Label = hour.ToString("00"),
                    SubLabel = "",
                    TooltipTitle = string.Format("Khung {0:00}:00 - {0:00}:59", hour),
                    Total = tot,
                    Patients = ShiftFilter.CountUniquePatients(sub),
                    Sa = sub.Where(r => r.GroupBucket == "Siêu âm").Sum(r => GetEffectiveCount(r, ptFilter)),
                    Xq = sub.Where(r => r.GroupBucket == "X-Quang").Sum(r => GetEffectiveCount(r, ptFilter)),
                    Ct = sub.Where(r => r.GroupBucket == "CT").Sum(r => GetEffectiveCount(r, ptFilter)),
                    Mri = sub.Where(r => r.GroupBucket == "MRI").Sum(r => GetEffectiveCount(r, ptFilter)),
                    IsNonOffice = (tot > 0 ? nonOff >= (tot - nonOff) : (hour < 7 || hour == 12 || hour >= 17))
                });
            }

            // 5. Daily buckets (up to 14 most recent, shown left-to-right chronologically)
            var datedGroups = list
                .Where(r => r.ThoiGianDuyet.HasValue)
                .GroupBy(r => r.ThoiGianDuyet.Value.Date)
                .OrderByDescending(g => g.Key)
                .Take(14)
                .OrderBy(g => g.Key)
                .ToList();
            _dayItems = new List<TimeBucketItem>();
            for (int i = 0; i < datedGroups.Count; i++)
            {
                var g = datedGroups[i];
                _dayItems.Add(new TimeBucketItem
                {
                    Label = g.Key.ToString("dd/MM", CultureInfo.InvariantCulture),
                    SubLabel = ShiftFilter.GetVietnameseDayOfWeek(g.Key),
                    TooltipTitle = g.Key.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) + " (" + ShiftFilter.GetVietnameseDayOfWeek(g.Key) + ")",
                    Total = g.Sum(r => GetEffectiveCount(r, ptFilter)),
                    Patients = ShiftFilter.CountUniquePatients(g),
                    Sa = g.Where(r => r.GroupBucket == "Siêu âm").Sum(r => GetEffectiveCount(r, ptFilter)),
                    Xq = g.Where(r => r.GroupBucket == "X-Quang").Sum(r => GetEffectiveCount(r, ptFilter)),
                    Ct = g.Where(r => r.GroupBucket == "CT").Sum(r => GetEffectiveCount(r, ptFilter)),
                    Mri = g.Where(r => r.GroupBucket == "MRI").Sum(r => GetEffectiveCount(r, ptFilter)),
                    IsNonOffice = (g.Key.DayOfWeek == DayOfWeek.Saturday || g.Key.DayOfWeek == DayOfWeek.Sunday)
                });
            }

            int distinctDates = list.Where(r => r.ThoiGianDuyet.HasValue).Select(r => r.ThoiGianDuyet.Value.Date).Distinct().Count();
            if (distinctDates != _lastDistinctDates)
            {
                _lastDistinctDates = distinctDates;
                _timeMode = distinctDates > 1 ? "DAY" : "HOUR";
                UpdateToggleStyles();
            }

            _canvasModality.Invalidate();
            _canvasDoctors.Invalidate();
            _canvasCategories.Invalidate();
            _canvasTime.Invalidate();
        }

        public Bitmap RenderChartsToBitmap()
        {
            int w = Math.Max(400, _chartGrid.Width > 0 ? _chartGrid.Width : Width);
            int h = Math.Max(300, _chartGrid.Height > 0 ? _chartGrid.Height : Height);
            Bitmap bmp = new Bitmap(w, h);
            _chartGrid.DrawToBitmap(bmp, new Rectangle(0, 0, w, h));
            return bmp;
        }

        private void SaveChartsPng()
        {
            IWin32Window owner = FindForm() ?? (IWin32Window)this;
            if (_totalCases <= 0)
            {
                MessageBox.Show(owner, "Chưa có dữ liệu để lưu ảnh biểu đồ.", "Thông báo", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            using (SaveFileDialog sfd = new SaveFileDialog())
            {
                sfd.Title = "Lưu ảnh biểu đồ thống kê CĐHA";
                sfd.Filter = "PNG Image (*.png)|*.png";
                sfd.DefaultExt = "png";
                string prefix = (_singleDoctorMode && !string.IsNullOrEmpty(_subjectLabel)) ? "BieuDo_BS_" : "BieuDo_CDHA_";
                sfd.FileName = prefix + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".png";
                if (sfd.ShowDialog(owner) != DialogResult.OK) return;
                try
                {
                    using (Bitmap bmp = RenderChartsToBitmap())
                    {
                        bmp.Save(sfd.FileName, ImageFormat.Png);
                    }
                    MessageBox.Show(owner, "Đã lưu ảnh biểu đồ:\n" + sfd.FileName, "Thành công", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(owner, "Không lưu được ảnh biểu đồ: " + ex.Message, "Lỗi", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        }

        private void DrawEmptyState(Graphics g, Rectangle bounds)
        {
            using (Font f = new Font("Segoe UI", 9F, FontStyle.Italic))
            {
                TextRenderer.DrawText(g, "Chưa có dữ liệu để vẽ biểu đồ", f, bounds,
                    Color.FromArgb(148, 163, 184),
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }
        }

        private void DrawModalityChart(Graphics g, Rectangle bounds, List<HitRegion> hits)
        {
            if (_totalCases <= 0 || _modalityItems.Count == 0)
            {
                DrawEmptyState(g, bounds);
                return;
            }

            int pad = 14;
            int barSectionH = 38;
            Rectangle chartArea = new Rectangle(pad, pad, Math.Max(100, bounds.Width - pad * 2), Math.Max(80, bounds.Height - pad * 2 - barSectionH));

            int dia = Math.Max(80, Math.Min(chartArea.Height - 6, (int)(chartArea.Width * 0.44)));
            Rectangle donutRect = new Rectangle(chartArea.Left + 4, chartArea.Top + (chartArea.Height - dia) / 2, dia, dia);
            float startAngle = -90f;

            for (int i = 0; i < _modalityItems.Count; i++)
            {
                ModalityItem item = _modalityItems[i];
                float sweep = (float)(item.Count * 360.0 / _totalCases);
                if (sweep < 0.8f && item.Count > 0) sweep = 0.8f;

                using (SolidBrush br = new SolidBrush(item.Color))
                    g.FillPie(br, donutRect, startAngle, sweep);

                if (_modalityItems.Count > 1)
                {
                    using (Pen sep = new Pen(Color.White, 1.5f))
                        g.DrawPie(sep, donutRect, startAngle, sweep);
                }

                GraphicsPath slicePath = new GraphicsPath();
                slicePath.AddPie(donutRect, startAngle, sweep);
                double pct = item.Count * 100.0 / _totalCases;
                hits.Add(new HitRegion
                {
                    Path = slicePath,
                    TooltipText = string.Format("{0}\nSố ca: {1:N0} ({2:0.0}%)\nSố BN: {3:N0}\nNgoại trú: {4:N0} | Nội trú: {5:N0}",
                        item.Name, item.Count, pct, item.Patients, item.Out, item.In)
                });

                startAngle += sweep;
            }

            // Cut donut hole
            int hole = (int)(dia * 0.56);
            Rectangle holeRect = new Rectangle(donutRect.Left + (dia - hole) / 2, donutRect.Top + (dia - hole) / 2, hole, hole);
            using (SolidBrush wb = new SolidBrush(Color.White))
                g.FillEllipse(wb, holeRect);

            using (Font fNum = new Font("Segoe UI", dia >= 130 ? 15F : 12F, FontStyle.Bold))
            using (Font fSub = new Font("Segoe UI", 7.75F, FontStyle.Regular))
            {
                Rectangle topHalf = new Rectangle(holeRect.Left, holeRect.Top + hole / 5, holeRect.Width, hole / 2);
                TextRenderer.DrawText(g, _totalCases.ToString("N0"), fNum, topHalf, ColText,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.Bottom);
                Rectangle botHalf = new Rectangle(holeRect.Left, holeRect.Top + (int)(hole * 0.57), holeRect.Width, hole / 3);
                TextRenderer.DrawText(g, _totalPatients.ToString("N0") + " BN", fSub, botHalf, ColMuted,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.Top);
            }

            // Right legend
            int lx = donutRect.Right + 22;
            int ly = donutRect.Top + Math.Max(4, (dia - _modalityItems.Count * 28) / 2);
            using (Font fName = new Font("Segoe UI", 8.75F, FontStyle.Bold))
            using (Font fVal = new Font("Segoe UI", 8.25F, FontStyle.Regular))
            {
                for (int i = 0; i < _modalityItems.Count; i++)
                {
                    ModalityItem item = _modalityItems[i];
                    double pct = item.Count * 100.0 / _totalCases;
                    using (SolidBrush br = new SolidBrush(item.Color))
                        g.FillRectangle(br, lx, ly + 4, 12, 12);

                    string txt = string.Format("{0}: {1:N0} ({2:0.0}%)", item.Name, item.Count, pct);
                    int maxW = Math.Max(80, bounds.Right - lx - 10);
                    TextRenderer.DrawText(g, txt, fName, new Rectangle(lx + 18, ly, maxW, 20), ColText,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);

                    hits.Add(new HitRegion
                    {
                        Bounds = new RectangleF(lx, ly, maxW + 18, 22),
                        TooltipText = string.Format("{0}\nSố ca: {1:N0} ({2:0.0}%)\nSố BN: {3:N0}\nNgoại trú: {4:N0} | Nội trú: {5:N0}",
                            item.Name, item.Count, pct, item.Patients, item.Out, item.In)
                    });
                    ly += 28;
                }
            }

            // Bottom Out / In ratio bar
            int barTop = bounds.Height - barSectionH;
            int barW = Math.Max(80, bounds.Width - pad * 2);
            int totalOI = _totalOut + _totalIn;
            if (totalOI > 0)
            {
                float outPct = (float)(_totalOut * 100.0 / totalOI);
                float inPct = 100f - outPct;
                using (Font fLbl = new Font("Segoe UI", 7.75F, FontStyle.Regular))
                {
                    string lText = string.Format("Ngoại trú: {0:N0} ({1:0.0}%)", _totalOut, outPct);
                    string rText = string.Format("Nội trú: {0:N0} ({1:0.0}%)", _totalIn, inPct);
                    TextRenderer.DrawText(g, lText, fLbl, new Point(pad, barTop), ColOut);
                    Size rs = TextRenderer.MeasureText(rText, fLbl);
                    TextRenderer.DrawText(g, rText, fLbl, new Point(bounds.Right - pad - rs.Width, barTop), ColIn);
                }

                Rectangle fullBar = new Rectangle(pad, barTop + 17, barW, 11);
                int outW = (int)Math.Round(barW * (_totalOut / (double)totalOI));
                if (outW > 0)
                {
                    using (SolidBrush br = new SolidBrush(ColOut))
                        g.FillRectangle(br, fullBar.Left, fullBar.Top, outW, fullBar.Height);
                }
                if (barW - outW > 0)
                {
                    using (SolidBrush br = new SolidBrush(ColIn))
                        g.FillRectangle(br, fullBar.Left + outW, fullBar.Top, barW - outW, fullBar.Height);
                }
            }
        }

        private static Color GetModalityColor(string groupBucket)
        {
            if (groupBucket == "Siêu âm") return ColSa;
            if (groupBucket == "X-Quang") return ColXq;
            if (groupBucket == "CT") return ColCt;
            if (groupBucket == "MRI") return ColMri;
            return Color.FromArgb(100, 116, 139);
        }

        private void DrawTopServicesChart(Graphics g, Rectangle bounds, List<HitRegion> hits)
        {
            if (_serviceItems.Count == 0 || _totalCases <= 0)
            {
                DrawEmptyState(g, bounds);
                return;
            }

            int padL = 12;
            int padR = 12;
            int padT = 10;
            int padB = 10;
            int nameColW = Math.Max(120, Math.Min(190, (int)(bounds.Width * 0.42)));
            int valColW = 74;
            int barMaxW = Math.Max(50, bounds.Width - padL - padR - nameColW - valColW - 8);
            int maxVal = Math.Max(1, _serviceItems.Max(x => x.Total));
            int rowCount = _serviceItems.Count;
            int availH = Math.Max(60, bounds.Height - padT - padB);
            int rowStep = Math.Max(20, Math.Min(28, availH / rowCount));
            int barH = Math.Max(12, rowStep - 8);

            using (Font fName = new Font("Segoe UI", 8F, FontStyle.Regular))
            using (Font fVal = new Font("Segoe UI", 7.75F, FontStyle.Bold))
            {
                for (int i = 0; i < rowCount; i++)
                {
                    ServiceBarItem item = _serviceItems[i];
                    int y = padT + i * rowStep;
                    int barX = padL + nameColW + 4;
                    int barY = y + (rowStep - barH) / 2;

                    TextRenderer.DrawText(
                        g,
                        item.Name,
                        fName,
                        new Rectangle(padL, y, nameColW, rowStep),
                        ColText,
                        TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);

                    using (SolidBrush track = new SolidBrush(Color.FromArgb(241, 245, 249)))
                        g.FillRectangle(track, barX, barY, barMaxW, barH);

                    int barW = Math.Max(2, (int)Math.Round(barMaxW * (item.Total / (double)maxVal)));
                    using (SolidBrush br = new SolidBrush(item.Color))
                        g.FillRectangle(br, barX, barY, barW, barH);

                    double pct = item.Total * 100.0 / _totalCases;
                    TextRenderer.DrawText(
                        g,
                        string.Format("{0:N0} ({1:0.0}%)", item.Total, pct),
                        fVal,
                        new Rectangle(barX + barMaxW + 4, y, valColW, rowStep),
                        ColText,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter);

                    hits.Add(new HitRegion
                    {
                        Bounds = new RectangleF(padL, y, bounds.Width - padL - padR, rowStep),
                        TooltipText = string.Format("{0}\nNhóm: {1} ({2})\nSố ca: {3:N0} ({4:0.0}%)\nSố BN: {5:N0}\nNgoại trú: {6:N0} | Nội trú: {7:N0}",
                            item.Name, item.Group, item.SubCategory, item.Total, pct, item.Patients, item.Out, item.In)
                    });
                }
            }
        }

        private void DrawDoctorsChart(Graphics g, Rectangle bounds, List<HitRegion> hits)
        {
            if (_doctorItems.Count == 0)
            {
                DrawEmptyState(g, bounds);
                return;
            }

            int padL = 12;
            int padR = 12;
            int padT = 10;
            int padB = 10;
            int nameColW = Math.Max(110, Math.Min(155, bounds.Width / 3));
            int valColW = 54;
            int barMaxW = Math.Max(60, bounds.Width - padL - padR - nameColW - valColW - 8);
            int maxVal = Math.Max(1, _doctorItems.Max(x => x.Total));
            int rowCount = _doctorItems.Count;
            int availH = Math.Max(60, bounds.Height - padT - padB);
            int rowStep = Math.Max(20, Math.Min(28, availH / rowCount));
            int barH = Math.Max(12, rowStep - 8);

            using (Font fName = new Font("Segoe UI", 8F, FontStyle.Regular))
            using (Font fNameBold = new Font("Segoe UI", 8F, FontStyle.Bold))
            using (Font fVal = new Font("Segoe UI", 7.75F, FontStyle.Bold))
            {
                for (int i = 0; i < rowCount; i++)
                {
                    DoctorBarItem d = _doctorItems[i];
                    int y = padT + i * rowStep;
                    int barX = padL + nameColW + 4;
                    int barY = y + (rowStep - barH) / 2;

                    string display = d.Name;
                    TextRenderer.DrawText(
                        g,
                        display,
                        d.IsMe ? fNameBold : fName,
                        new Rectangle(padL, y, nameColW, rowStep),
                        d.IsMe ? Color.FromArgb(3, 105, 161) : ColText,
                        TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);

                    // Subtle track
                    using (SolidBrush track = new SolidBrush(Color.FromArgb(241, 245, 249)))
                        g.FillRectangle(track, barX, barY, barMaxW, barH);

                    int totalBarW = Math.Max(2, (int)Math.Round(barMaxW * (d.Total / (double)maxVal)));
                    int curX = barX;
                    int[] segs = new int[] { d.Sa, d.Xq, d.Ct, d.Mri };
                    Color[] cols = new Color[] { ColSa, ColXq, ColCt, ColMri };
                    for (int s = 0; s < segs.Length; s++)
                    {
                        if (segs[s] <= 0) continue;
                        int segW = (int)Math.Round(totalBarW * (segs[s] / (double)d.Total));
                        if (segW < 2) segW = 2;
                        if (curX + segW > barX + totalBarW) segW = (barX + totalBarW) - curX;
                        if (segW > 0)
                        {
                            using (SolidBrush br = new SolidBrush(cols[s]))
                                g.FillRectangle(br, curX, barY, segW, barH);
                            curX += segW;
                        }
                    }

                    TextRenderer.DrawText(
                        g,
                        d.Total.ToString("N0"),
                        fVal,
                        new Rectangle(barX + barMaxW + 4, y, valColW, rowStep),
                        ColText,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter);

                    hits.Add(new HitRegion
                    {
                        Bounds = new RectangleF(padL, y, bounds.Width - padL - padR, rowStep),
                        TooltipText = string.Format("{0}\nTổng: {1:N0} ca / {2:N0} BN\nSA: {3:N0} | XQ: {4:N0} | CT: {5:N0} | MRI: {6:N0}\nNgoại trú: {7:N0} | Nội trú: {8:N0}",
                            d.Name, d.Total, d.Patients, d.Sa, d.Xq, d.Ct, d.Mri, d.Out, d.In)
                    });
                }
            }
        }

        private void DrawCategoriesChart(Graphics g, Rectangle bounds, List<HitRegion> hits)
        {
            IEnumerable<CategoryBarItem> q = _categoryAllItems;
            if (_catMode == "SA") q = q.Where(x => x.Group == "Siêu âm");
            else if (_catMode == "XQ") q = q.Where(x => x.Group == "X-Quang");
            List<CategoryBarItem> items = q.ToList();

            if (items.Count == 0)
            {
                DrawEmptyState(g, bounds);
                return;
            }

            int modeSum = Math.Max(1, items.Sum(x => x.Count));
            int maxVal = Math.Max(1, items.Max(x => x.Count));
            int padL = 12;
            int padR = 12;
            int padT = 12;
            int padB = 12;
            int nameColW = Math.Max(115, Math.Min(148, bounds.Width / 3));
            int valColW = 76;
            int barMaxW = Math.Max(50, bounds.Width - padL - padR - nameColW - valColW - 8);
            int availH = Math.Max(60, bounds.Height - padT - padB);
            int rowStep = Math.Max(22, Math.Min(32, availH / items.Count));
            int barH = Math.Max(13, rowStep - 10);

            using (Font fName = new Font("Segoe UI", 8F, FontStyle.Regular))
            using (Font fVal = new Font("Segoe UI", 7.75F, FontStyle.Bold))
            {
                for (int i = 0; i < items.Count; i++)
                {
                    CategoryBarItem item = items[i];
                    int y = padT + i * rowStep;
                    int barX = padL + nameColW + 4;
                    int barY = y + (rowStep - barH) / 2;

                    TextRenderer.DrawText(
                        g,
                        item.Name,
                        fName,
                        new Rectangle(padL, y, nameColW, rowStep),
                        ColText,
                        TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);

                    using (SolidBrush track = new SolidBrush(Color.FromArgb(241, 245, 249)))
                        g.FillRectangle(track, barX, barY, barMaxW, barH);

                    int barW = Math.Max(2, (int)Math.Round(barMaxW * (item.Count / (double)maxVal)));
                    using (SolidBrush br = new SolidBrush(item.Color))
                        g.FillRectangle(br, barX, barY, barW, barH);

                    double pct = item.Count * 100.0 / modeSum;
                    TextRenderer.DrawText(
                        g,
                        string.Format("{0:N0} ({1:0.0}%)", item.Count, pct),
                        fVal,
                        new Rectangle(barX + barMaxW + 4, y, valColW, rowStep),
                        ColText,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter);

                    hits.Add(new HitRegion
                    {
                        Bounds = new RectangleF(padL, y, bounds.Width - padL - padR, rowStep),
                        TooltipText = string.Format("{0}\nSố ca: {1:N0} ({2:0.0}%)\nSố BN: {3:N0}\nNgoại trú: {4:N0} | Nội trú: {5:N0}",
                            item.Name, item.Count, pct, item.Patients, item.Out, item.In)
                    });
                }
            }
        }

        private void DrawTimeChart(Graphics g, Rectangle bounds, List<HitRegion> hits)
        {
            List<TimeBucketItem> items = (_timeMode == "DAY") ? _dayItems : _hourItems;
            int totalInItems = items.Sum(x => x.Total);
            if (items.Count == 0 || totalInItems <= 0)
            {
                DrawEmptyState(g, bounds);
                return;
            }

            int padL = 34;
            int padR = 14;
            int padT = 24;
            int padB = _timeMode == "DAY" ? 36 : 24;
            Rectangle plot = new Rectangle(padL, padT, Math.Max(80, bounds.Width - padL - padR), Math.Max(60, bounds.Height - padT - padB));
            int maxVal = Math.Max(1, items.Max(x => x.Total));

            // Legend row at top-right
            using (Font fLeg = new Font("Segoe UI", 7.25F, FontStyle.Regular))
            {
                string l1 = _timeMode == "DAY" ? "Ngày thường" : "Giờ HC";
                string l2 = _timeMode == "DAY" ? "Cuối tuần" : "Ngoài giờ / Đêm";
                int lx = bounds.Right - padR - 165;
                using (SolidBrush b1 = new SolidBrush(ColSa))
                    g.FillRectangle(b1, lx, 6, 9, 9);
                TextRenderer.DrawText(g, l1, fLeg, new Point(lx + 11, 3), ColMuted);
                using (SolidBrush b2 = new SolidBrush(ColNight))
                    g.FillRectangle(b2, lx + 74, 6, 9, 9);
                TextRenderer.DrawText(g, l2, fLeg, new Point(lx + 85, 3), ColMuted);
            }

            // Grid lines + Y labels
            using (Pen gridPen = new Pen(Color.FromArgb(241, 245, 249)))
            using (Font fAxis = new Font("Segoe UI", 7F, FontStyle.Regular))
            {
                for (int step = 0; step <= 2; step++)
                {
                    int gy = plot.Bottom - (int)Math.Round(plot.Height * (step / 2.0));
                    g.DrawLine(gridPen, plot.Left, gy, plot.Right, gy);
                    int yVal = (int)Math.Round(maxVal * (step / 2.0));
                    TextRenderer.DrawText(g, yVal.ToString("N0"), fAxis,
                        new Rectangle(0, gy - 8, padL - 4, 16), ColMuted,
                        TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
                }
            }

            float slotW = plot.Width / (float)items.Count;
            float barW = Math.Max(4f, Math.Min(34f, slotW * 0.72f));

            using (Font fLbl = new Font("Segoe UI", _timeMode == "DAY" ? 7.25F : 6.75F, FontStyle.Regular))
            using (Font fVal = new Font("Segoe UI", 6.75F, FontStyle.Bold))
            {
                for (int i = 0; i < items.Count; i++)
                {
                    TimeBucketItem item = items[i];
                    float cx = plot.Left + i * slotW;

                    // Soft tinted background for after-hours/night in hourly mode
                    if (_timeMode == "HOUR" && item.IsNonOffice)
                    {
                        using (SolidBrush tint = new SolidBrush(Color.FromArgb(28, 245, 158, 11)))
                            g.FillRectangle(tint, cx, plot.Top, slotW, plot.Height);
                    }

                    if (item.Total > 0)
                    {
                        float bh = Math.Max(3f, plot.Height * (item.Total / (float)maxVal));
                        float bx = cx + (slotW - barW) / 2f;
                        float by = plot.Bottom - bh;
                        using (SolidBrush br = new SolidBrush(item.IsNonOffice ? ColNight : ColSa))
                            g.FillRectangle(br, bx, by, barW, bh);

                        if (slotW >= 18 || item.Total == maxVal)
                        {
                            string vt = item.Total.ToString("N0");
                            TextRenderer.DrawText(g, vt, fVal,
                                new Rectangle((int)cx - 6, (int)by - 14, (int)slotW + 12, 13),
                                ColText, TextFormatFlags.HorizontalCenter | TextFormatFlags.Bottom);
                        }
                    }

                    // X-axis label
                    bool showLabel = (_timeMode == "DAY") || (plot.Width >= 340) || (i % 2 == 0);
                    if (showLabel)
                    {
                        TextRenderer.DrawText(g, item.Label, fLbl,
                            new Rectangle((int)cx - 4, plot.Bottom + 3, (int)slotW + 8, 14),
                            ColMuted, TextFormatFlags.HorizontalCenter | TextFormatFlags.Top);
                        if (!string.IsNullOrEmpty(item.SubLabel))
                        {
                            TextRenderer.DrawText(g, item.SubLabel, fLbl,
                                new Rectangle((int)cx - 4, plot.Bottom + 16, (int)slotW + 8, 14),
                                item.IsNonOffice ? Color.FromArgb(217, 119, 6) : Color.FromArgb(148, 163, 184),
                                TextFormatFlags.HorizontalCenter | TextFormatFlags.Top);
                        }
                    }

                    hits.Add(new HitRegion
                    {
                        Bounds = new RectangleF(cx, plot.Top, slotW, plot.Height + 18),
                        TooltipText = string.Format("{0}\nTổng: {1:N0} ca / {2:N0} BN\nSA: {3:N0} | XQ: {4:N0} | CT: {5:N0} | MRI: {6:N0}",
                            item.TooltipTitle, item.Total, item.Patients, item.Sa, item.Xq, item.Ct, item.Mri)
                    });
                }
            }

            using (Pen axisPen = new Pen(Color.FromArgb(203, 213, 225)))
                g.DrawLine(axisPen, plot.Left, plot.Bottom, plot.Right, plot.Bottom);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _toolTip.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
