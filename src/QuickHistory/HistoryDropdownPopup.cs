using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace HisQuickHistory
{
    public class HistoryDropdownPopup : Form
    {
        private class LayoutItem
        {
            public bool IsDivider;
            public string DividerText;
            public CdhaRecord Record;
            public Rectangle RowRect;
            public Rectangle DetailBtnRect;
        }

        private HistoryBuckets _buckets = new HistoryBuckets();
        private ModalityGroup _activeModality = ModalityGroup.SieuAmKhac;
        private string _activeBadge = "";
        private bool _showAll = false;
        private CdhaRecord _selectedRecord;
        private bool _showing = false;

        private readonly List<LayoutItem> _items = new List<LayoutItem>();
        private Rectangle _tabPrimaryRect;
        private Rectangle _tabAllRect;
        private Rectangle _btnRefreshRect;
        private Rectangle _listRect;
        private int _headerHeight = 32;
        private int _contentHeight = 0;
        private int _scrollOffset = 0;
        private int _maxScroll = 0;

        private int _hoverHeaderBtn = 0; // 1=primary, 2=all, 3=refresh
        private int _hoverRowIdx = -1;
        private bool _hoverRowDetail = false;

        // Cached drawing fonts
        private readonly Font _fTab = new Font("Segoe UI", 8F, FontStyle.Bold);
        private readonly Font _fEmpty = new Font("Segoe UI", 8.25F, FontStyle.Italic);
        private readonly Font _fBadge = new Font("Segoe UI", 7F, FontStyle.Bold);
        private readonly Font _fDate = new Font("Segoe UI", 8F, FontStyle.Bold);
        private readonly Font _fSvc = new Font("Segoe UI", 8.25F, FontStyle.Regular);
        private readonly Font _fDet = new Font("Segoe UI", 7.25F, FontStyle.Bold);
        private readonly Font _fDiv = new Font("Segoe UI", 7.5F, FontStyle.Bold);

        public event Action<CdhaRecord, bool> RecordSelected;
        public event Action<CdhaRecord> OpenDetailRequested;
        public event Action RefreshRequested;
        public event Action<bool> FilterModeChanged;

        public bool IsShowing { get { return _showing; } }

        private float DpiScale
        {
            get { return (IsHandleCreated ? Win32Helper.GetDpiScaleForWindow(Handle) : Win32Helper.GetSystemDpiScale()); }
        }

        private int S(int px)
        {
            return (int)Math.Round(px * DpiScale);
        }

        public HistoryDropdownPopup()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            DoubleBuffered = true;
            StartPosition = FormStartPosition.Manual;
            Size = new Size(S(520), S(160));
            BackColor = Color.White;
            Font = new Font("Segoe UI", 8.25F, FontStyle.Regular);
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= Win32Helper.WS_EX_TOOLWINDOW | Win32Helper.WS_EX_NOACTIVATE;
                return cp;
            }
        }

        protected override bool ShowWithoutActivation
        {
            get { return true; }
        }

        public void SetData(HistoryBuckets buckets, ModalityGroup activeMod, bool showAll, CdhaRecord selected)
        {
            SetData(buckets, activeMod, ModalityClassifier.GetShortBadge(activeMod), showAll, selected);
        }

        public void SetData(HistoryBuckets buckets, ModalityGroup activeMod, string activeBadge, bool showAll, CdhaRecord selected)
        {
            _buckets = buckets ?? new HistoryBuckets();
            _activeModality = activeMod;
            _activeBadge = activeBadge ?? "";
            _showAll = showAll;
            _selectedRecord = selected;
            _scrollOffset = 0;
            RebuildLayout();
            if (_showing)
            {
                Invalidate();
                Update();
            }
        }

        private void RebuildLayout()
        {
            _items.Clear();
            _headerHeight = S(32);

            int pad = S(6);
            int tabH = S(22);
            int tabY = (_headerHeight - tabH) / 2;

            string badge = !string.IsNullOrEmpty(_activeBadge) ? _activeBadge : ModalityClassifier.GetShortBadge(_activeModality);
            int primaryCnt = _buckets.PrimaryMatches.Count;
            int relCnt = _buckets.RelatedUltrasound.Count;
            string tab1Txt = badge + " (" + primaryCnt + (relCnt > 0 ? "+" + relCnt : "") + ")";
            string tab2Txt = "Tất cả CĐHA (" + _buckets.AllRecords.Count + ")";

            int w1 = Math.Max(S(78), TextRenderer.MeasureText(tab1Txt, _fTab).Width + S(16));
            int w2 = Math.Max(S(112), TextRenderer.MeasureText(tab2Txt, _fTab).Width + S(16));
            _tabPrimaryRect = new Rectangle(pad, tabY, w1, tabH);
            _tabAllRect = new Rectangle(_tabPrimaryRect.Right + S(5), tabY, w2, tabH);

            int refW = S(26);
            _btnRefreshRect = new Rectangle(Width - pad - refW, tabY, refW, tabH);

            int y = 0;
            int rowH = S(28);
            int divH = S(21);
            int detW = S(52);
            int detH = S(20);
            int scrollReserve = S(8);
            int innerW = Math.Max(S(180), Width - scrollReserve);

            if (_showAll)
            {
                for (int i = 0; i < _buckets.AllRecords.Count; i++)
                {
                    AddRecordLayout(_buckets.AllRecords[i], ref y, rowH, innerW, detW, detH);
                }
            }
            else
            {
                for (int i = 0; i < _buckets.PrimaryMatches.Count; i++)
                {
                    AddRecordLayout(_buckets.PrimaryMatches[i], ref y, rowH, innerW, detW, detH);
                }

                if (_buckets.RelatedUltrasound.Count > 0)
                {
                    _items.Add(new LayoutItem
                    {
                        IsDivider = true,
                        DividerText = "Siêu âm khác (" + _buckets.RelatedUltrasound.Count + ")",
                        RowRect = new Rectangle(0, y, Width, divH)
                    });
                    y += divH;

                    for (int i = 0; i < _buckets.RelatedUltrasound.Count; i++)
                    {
                        AddRecordLayout(_buckets.RelatedUltrasound[i], ref y, rowH, innerW, detW, detH);
                    }
                }
            }

            _contentHeight = y;
            _listRect = new Rectangle(0, _headerHeight, Width, Math.Max(S(32), Height - _headerHeight));
            _maxScroll = Math.Max(0, _contentHeight - _listRect.Height);
            if (_scrollOffset > _maxScroll) _scrollOffset = _maxScroll;
        }

        private void AddRecordLayout(CdhaRecord rec, ref int y, int rowH, int innerW, int detW, int detH)
        {
            Rectangle rowRc = new Rectangle(0, y, innerW, rowH);
            Rectangle detRc = new Rectangle(innerW - detW - S(4), y + (rowH - detH) / 2, detW, detH);
            _items.Add(new LayoutItem
            {
                IsDivider = false,
                Record = rec,
                RowRect = rowRc,
                DetailBtnRect = detRc
            });
            y += rowH;
        }

        public void ShowBelow(Rectangle anchorBarRect, IntPtr hisHwnd)
        {
            Screen scr = Screen.FromRectangle(anchorBarRect);
            Rectangle wa = scr.WorkingArea;

            float scale = Win32Helper.GetDpiScaleForWindow(hisHwnd != IntPtr.Zero ? hisHwnd : Handle);
            int w = Math.Max(anchorBarRect.Width, (int)Math.Round(520 * scale));
            w = Math.Min(w, Math.Max((int)Math.Round(220 * scale), wa.Width - (int)Math.Round(12 * scale)));
            int hdrH = (int)Math.Round(32 * scale);

            int itemCount = _showAll
                ? _buckets.AllRecords.Count
                : (_buckets.PrimaryMatches.Count + _buckets.RelatedUltrasound.Count);
            int divExtra = (!_showAll && _buckets.RelatedUltrasound.Count > 0) ? (int)Math.Round(21 * scale) : 0;
            int contentH = itemCount > 0
                ? (itemCount * (int)Math.Round(28 * scale) + divExtra)
                : (int)Math.Round(48 * scale);

            int minH = (int)Math.Round(78 * scale);
            int maxH = (int)Math.Round(320 * scale);
            int h = Math.Max(minH, Math.Min(maxH, hdrH + contentH + (int)Math.Round(4 * scale)));

            int gap = (int)Math.Round(3 * scale);
            int pad = (int)Math.Round(6 * scale);
            int x = Math.Min(wa.Right - w - pad, Math.Max(wa.Left + pad, anchorBarRect.Right - w));
            int y = anchorBarRect.Bottom + gap;
            if (y + h > wa.Bottom - pad)
            {
                int aboveY = anchorBarRect.Top - h - gap;
                if (aboveY >= wa.Top + pad)
                    y = aboveY;
                else
                    y = Math.Max(wa.Top + pad, wa.Bottom - h - pad);
            }

            if (!IsHandleCreated)
                CreateHandle();

            Size = new Size(w, h);
            RebuildLayout();

            Win32Helper.SetWindowPos(
                Handle,
                Win32Helper.HWND_TOPMOST,
                x,
                y,
                w,
                h,
                Win32Helper.SWP_NOACTIVATE | Win32Helper.SWP_SHOWWINDOW);
            _showing = true;
            Invalidate();
            Update();
        }

        public void HidePopup()
        {
            if (_showing || (IsHandleCreated && Win32Helper.IsWindowVisible(Handle)))
            {
                Win32Helper.ShowWindow(Handle, Win32Helper.SW_HIDE);
                _showing = false;
                _hoverHeaderBtn = 0;
                _hoverRowIdx = -1;
                _hoverRowDetail = false;
            }
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            RebuildLayout();
            if (_showing) Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            PaintDropdown(e.Graphics, Width, Height);
        }

        public Bitmap RenderSnapshotForTest(int width, int height)
        {
            Size = new Size(width, height);
            RebuildLayout();
            Bitmap bmp = new Bitmap(width, height);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                PaintDropdown(g, width, height);
            }
            return bmp;
        }

        private void PaintDropdown(Graphics g, int width, int height)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.White);

            // Header bar background
            Rectangle hdrRc = new Rectangle(0, 0, width, _headerHeight);
            using (SolidBrush hbr = new SolidBrush(Color.FromArgb(241, 245, 249)))
                g.FillRectangle(hbr, hdrRc);
            using (Pen divPen = new Pen(Color.FromArgb(203, 213, 225), 1f))
                g.DrawLine(divPen, 0, _headerHeight - 1, width, _headerHeight - 1);

            string badge = !string.IsNullOrEmpty(_activeBadge) ? _activeBadge : ModalityClassifier.GetShortBadge(_activeModality);
            int primaryCnt = _buckets.PrimaryMatches.Count;
            int relCnt = _buckets.RelatedUltrasound.Count;
            string tab1Txt = badge + " (" + primaryCnt + (relCnt > 0 ? "+" + relCnt : "") + ")";
            string tab2Txt = "Tất cả CĐHA (" + _buckets.AllRecords.Count + ")";

            DrawHeaderTab(g, _tabPrimaryRect, tab1Txt, !_showAll, _hoverHeaderBtn == 1, _fTab);
            DrawHeaderTab(g, _tabAllRect, tab2Txt, _showAll, _hoverHeaderBtn == 2, _fTab);
            DrawRefreshBtn(g, _btnRefreshRect, _hoverHeaderBtn == 3, _fTab);

            // List region
            g.SetClip(new Rectangle(1, _headerHeight, width - 2, Math.Max(1, height - _headerHeight - 1)));

            if (_items.Count == 0)
            {
                string emptyMsg = (!_showAll && _buckets.AllRecords.Count > 0)
                    ? "Không có lịch sử cùng nhóm (" + badge + "). Bấm 'Tất cả CĐHA (" + _buckets.AllRecords.Count + ")' để xem."
                    : "Bệnh nhân chưa có lịch sử CĐHA/TDCN nào.";
                TextRenderer.DrawText(
                    g,
                    emptyMsg,
                    _fEmpty,
                    new Rectangle(S(10), _headerHeight + S(6), width - S(20), Math.Max(S(24), height - _headerHeight - S(12))),
                    Color.FromArgb(100, 116, 139),
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            }
            else
            {
                using (Pen rowSep = new Pen(Color.FromArgb(226, 232, 240), 1f))
                {
                    for (int i = 0; i < _items.Count; i++)
                    {
                        LayoutItem it = _items[i];
                        Rectangle r = it.RowRect;
                        r.Offset(0, _headerHeight - _scrollOffset);
                        if (r.Bottom < _headerHeight || r.Top > height)
                            continue;

                        if (it.IsDivider)
                        {
                            using (SolidBrush dbr = new SolidBrush(Color.FromArgb(241, 245, 249)))
                                g.FillRectangle(dbr, r);
                            TextRenderer.DrawText(
                                g,
                                it.DividerText,
                                _fDiv,
                                new Rectangle(S(10), r.Top, r.Width - S(16), r.Height),
                                Color.FromArgb(71, 85, 105),
                                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix);
                            g.DrawLine(rowSep, 1, r.Bottom - 1, width - 2, r.Bottom - 1);
                            continue;
                        }

                        CdhaRecord rec = it.Record;
                        bool isSelected = object.ReferenceEquals(rec, _selectedRecord);
                        bool isHot = (i == _hoverRowIdx);

                        Color rowBg = isSelected
                            ? Color.FromArgb(224, 242, 254)
                            : (isHot ? Color.FromArgb(240, 249, 255) : Color.White);
                        using (SolidBrush bgBr = new SolidBrush(rowBg))
                            g.FillRectangle(bgBr, new Rectangle(1, r.Top, width - 2, r.Height));

                        Color modColor = ModalityClassifier.GetBadgeColor(rec.Modality);
                        using (SolidBrush stBr = new SolidBrush(modColor))
                            g.FillRectangle(stBr, 1, r.Top + S(4), Math.Max(2, S(3)), r.Height - S(8));

                        // Date column first (aligned left across all rows)
                        int x = S(8);
                        int dateW = S(68);
                        Rectangle dateRc = new Rectangle(x, r.Top, dateW, r.Height);
                        TextRenderer.DrawText(
                            g,
                            rec.ShortDateText,
                            _fDate,
                            dateRc,
                            Color.FromArgb(15, 23, 42),
                            TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix);
                        x = dateRc.Right + S(4);

                        // Dynamic modality pill sized to its label text (handles [FAV] up to [SA mạch máu chi dưới])
                        string mTxt = ModalityClassifier.GetRecordBadge(rec);
                        int pillW = Math.Max(S(36), Math.Min(S(138), TextRenderer.MeasureText(mTxt, _fBadge).Width + S(10)));
                        int pillH = S(17);
                        Rectangle pillRc = new Rectangle(x, r.Top + (r.Height - pillH) / 2, pillW, pillH);
                        using (GraphicsPath pp = CreateRoundRect(pillRc, S(3)))
                        using (SolidBrush pb = new SolidBrush(modColor))
                            g.FillPath(pb, pp);
                        TextRenderer.DrawText(
                            g,
                            mTxt,
                            _fBadge,
                            pillRc,
                            Color.White,
                            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                        x = pillRc.Right + S(6);

                        // Detail button on right
                        Rectangle detRc = it.DetailBtnRect;
                        detRc.Offset(0, _headerHeight - _scrollOffset);
                        bool detHot = isHot && _hoverRowDetail;
                        using (GraphicsPath dp = CreateRoundRect(detRc, S(3)))
                        using (SolidBrush dbb = new SolidBrush(detHot ? Color.FromArgb(3, 105, 161) : Color.FromArgb(239, 246, 255)))
                        using (Pen dpen = new Pen(detHot ? Color.FromArgb(3, 105, 161) : Color.FromArgb(147, 197, 253), 1f))
                        {
                            g.FillPath(dbb, dp);
                            g.DrawPath(dpen, dp);
                        }
                        TextRenderer.DrawText(
                            g,
                            "Chi tiết",
                            _fDet,
                            detRc,
                            detHot ? Color.White : Color.FromArgb(3, 105, 161),
                            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);

                        // Service name (fills middle cleanly with ellipsis)
                        int svcW = Math.Max(S(30), detRc.Left - x - S(6));
                        string svcText = (rec.ServiceName ?? "") + (rec.IsCurrentCase ? " [Hiện tại]" : "");
                        Rectangle svcRc = new Rectangle(x, r.Top, svcW, r.Height);
                        TextRenderer.DrawText(
                            g,
                            svcText,
                            _fSvc,
                            svcRc,
                            Color.FromArgb(30, 41, 59),
                            TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

                        g.DrawLine(rowSep, S(6), r.Bottom - 1, width - S(6), r.Bottom - 1);
                    }
                }

                // Thin scrollbar when overflowing
                if (_maxScroll > 0)
                {
                    int trackW = Math.Max(3, S(4));
                    int trackX = width - trackW - S(2);
                    int trackY = _headerHeight + S(2);
                    int trackH = Math.Max(S(16), height - _headerHeight - S(4));
                    int thumbH = Math.Max(S(18), (int)((float)_listRect.Height / _contentHeight * trackH));
                    int thumbY = trackY + (int)((float)_scrollOffset / _maxScroll * (trackH - thumbH));
                    using (SolidBrush trBr = new SolidBrush(Color.FromArgb(226, 232, 240)))
                        g.FillRectangle(trBr, trackX, trackY, trackW, trackH);
                    using (SolidBrush thBr = new SolidBrush(Color.FromArgb(148, 163, 184)))
                        g.FillRectangle(thBr, trackX, thumbY, trackW, thumbH);
                }
            }

            g.ResetClip();

            // Outer border
            using (Pen bp = new Pen(Color.FromArgb(3, 105, 161), Math.Max(1f, DpiScale * 0.65f)))
                g.DrawRectangle(bp, 0, 0, width - 1, height - 1);
        }

        private void DrawHeaderTab(Graphics g, Rectangle rc, string text, bool active, bool hot, Font font)
        {
            Color bg = active
                ? Color.FromArgb(3, 105, 161)
                : (hot ? Color.FromArgb(224, 242, 254) : Color.White);
            Color fg = active ? Color.White : Color.FromArgb(51, 65, 85);
            Color bd = active ? Color.FromArgb(3, 105, 161) : Color.FromArgb(203, 213, 225);
            using (GraphicsPath p = CreateRoundRect(rc, S(4)))
            using (SolidBrush br = new SolidBrush(bg))
            using (Pen pen = new Pen(bd, 1f))
            {
                g.FillPath(br, p);
                g.DrawPath(pen, p);
            }
            TextRenderer.DrawText(g, text, font, rc, fg, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }

        private void DrawRefreshBtn(Graphics g, Rectangle rc, bool hot, Font font)
        {
            Color bg = hot ? Color.FromArgb(224, 242, 254) : Color.White;
            using (GraphicsPath p = CreateRoundRect(rc, S(4)))
            using (SolidBrush br = new SolidBrush(bg))
            using (Pen pen = new Pen(Color.FromArgb(203, 213, 225), 1f))
            {
                g.FillPath(br, p);
                g.DrawPath(pen, p);
            }
            TextRenderer.DrawText(g, "↻", font, rc, Color.FromArgb(30, 41, 59), TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }

        internal static GraphicsPath CreateRoundRect(Rectangle rect, int radius)
        {
            GraphicsPath path = new GraphicsPath();
            int maxD = Math.Min(rect.Width, rect.Height);
            if (radius <= 0 || maxD < 2)
            {
                if (rect.Width > 0 && rect.Height > 0)
                    path.AddRectangle(rect);
                return path;
            }
            int d = Math.Min(radius * 2, maxD);
            path.AddArc(rect.X, rect.Y, d, d, 180, 90);
            path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
            path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
            path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == (int)Win32Helper.WM_MOUSEWHEEL)
            {
                if (_maxScroll > 0)
                {
                    int delta = (short)((m.WParam.ToInt64() >> 16) & 0xFFFF);
                    int step = (delta > 0) ? -S(28) : S(28);
                    int next = Math.Max(0, Math.Min(_maxScroll, _scrollOffset + step));
                    if (next != _scrollOffset)
                    {
                        _scrollOffset = next;
                        Invalidate();
                    }
                }
                m.Result = IntPtr.Zero;
                return;
            }
            base.WndProc(ref m);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int hBtn = 0;
            if (_tabPrimaryRect.Contains(e.Location)) hBtn = 1;
            else if (_tabAllRect.Contains(e.Location)) hBtn = 2;
            else if (_btnRefreshRect.Contains(e.Location)) hBtn = 3;

            int hRow = -1;
            bool hDet = false;
            if (hBtn == 0 && e.Y >= _headerHeight)
            {
                int virtualY = e.Y - _headerHeight + _scrollOffset;
                for (int i = 0; i < _items.Count; i++)
                {
                    LayoutItem it = _items[i];
                    if (it.IsDivider) continue;
                    if (virtualY >= it.RowRect.Top && virtualY < it.RowRect.Bottom)
                    {
                        hRow = i;
                        hDet = it.DetailBtnRect.Contains(e.X, virtualY);
                        break;
                    }
                }
            }

            if (hBtn != _hoverHeaderBtn || hRow != _hoverRowIdx || hDet != _hoverRowDetail)
            {
                _hoverHeaderBtn = hBtn;
                _hoverRowIdx = hRow;
                _hoverRowDetail = hDet;
                Cursor = (hBtn > 0 || hRow >= 0) ? Cursors.Hand : Cursors.Default;
                Invalidate();
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hoverHeaderBtn != 0 || _hoverRowIdx != -1 || _hoverRowDetail)
            {
                _hoverHeaderBtn = 0;
                _hoverRowIdx = -1;
                _hoverRowDetail = false;
                Invalidate();
            }
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (e.Button != MouseButtons.Left) return;

            if (_tabPrimaryRect.Contains(e.Location))
            {
                if (_showAll)
                {
                    _showAll = false;
                    _scrollOffset = 0;
                    RebuildLayout();
                    Invalidate();
                    Action<bool> h = FilterModeChanged;
                    if (h != null) h(false);
                }
                return;
            }
            if (_tabAllRect.Contains(e.Location))
            {
                if (!_showAll)
                {
                    _showAll = true;
                    _scrollOffset = 0;
                    RebuildLayout();
                    Invalidate();
                    Action<bool> h = FilterModeChanged;
                    if (h != null) h(true);
                }
                return;
            }
            if (_btnRefreshRect.Contains(e.Location))
            {
                Action h = RefreshRequested;
                if (h != null) h();
                return;
            }

            if (e.Y >= _headerHeight)
            {
                int virtualY = e.Y - _headerHeight + _scrollOffset;
                for (int i = 0; i < _items.Count; i++)
                {
                    LayoutItem it = _items[i];
                    if (it.IsDivider) continue;
                    if (virtualY >= it.RowRect.Top && virtualY < it.RowRect.Bottom)
                    {
                        if (it.DetailBtnRect.Contains(e.X, virtualY))
                        {
                            Action<CdhaRecord> hd = OpenDetailRequested;
                            if (hd != null) hd(it.Record);
                        }
                        else
                        {
                            Action<CdhaRecord, bool> hs = RecordSelected;
                            if (hs != null) hs(it.Record, _showAll);
                        }
                        return;
                    }
                }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _fTab.Dispose();
                _fEmpty.Dispose();
                _fBadge.Dispose();
                _fDate.Dispose();
                _fSvc.Dispose();
                _fDet.Dispose();
                _fDiv.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
