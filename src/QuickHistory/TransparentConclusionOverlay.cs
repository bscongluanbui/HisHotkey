using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Windows.Forms;

namespace HisQuickHistory
{
    public class TransparentConclusionOverlay : Form
    {
        private readonly HistoryConfig _config;
        private CdhaRecord _record;
        private int _index = 0;
        private int _totalCount = 0;
        private bool _isAllMode = false;
        private int _allTotalCount = 0;
        private string _emptyText = "";
        private bool _isHovered = false;
        private bool _showing = false;
        private bool _hasRenderedOnce = false;
        private int _scrollOffset = 0;
        private int _maxScroll = 0;
        private int _hoverBtn = 0; // 1=prev, 2=next, 3=all, 4=detail, 5=close, 6=copy
        private bool _copiedFlash = false;
        private System.Windows.Forms.Timer _copyTimer;
        private Point _lastScreenPos;

        // Cached hit rectangles (client coords)
        private Rectangle _btnPrevRc;
        private Rectangle _btnNextRc;
        private Rectangle _btnAllRc;
        private Rectangle _btnDetailRc;
        private Rectangle _btnCloseRc;
        private Rectangle _btnCopyRc;
        private Rectangle _bodyRc;
        private Rectangle _footerDetailRc;

        // Cached drawing fonts (disposed cleanly on Form dispose)
        private Font _fPage;
        private Font _fBadge;
        private Font _fDate;
        private Font _fBody;
        private Font _fFooterBold;
        private Font _fFooterItalic;
        private Font _fEmpty;
        private Font _fMiniSingle;
        private Font _fMiniMulti;

        private void EnsureCachedFonts()
        {
            if (_fPage != null) return;
            _fPage = new Font("Segoe UI", 7.5F, FontStyle.Bold);
            _fBadge = new Font("Segoe UI", 7.5F, FontStyle.Bold);
            _fDate = new Font("Segoe UI", 8.0F, FontStyle.Bold);
            _fBody = new Font("Segoe UI", 8.75F, FontStyle.Regular);
            _fFooterBold = new Font("Segoe UI", 7.5F, FontStyle.Bold);
            _fFooterItalic = new Font("Segoe UI", 7.25F, FontStyle.Italic);
            _fEmpty = new Font("Segoe UI", 8.5F, FontStyle.Italic);
            _fMiniSingle = new Font("Segoe UI", 7.75F, FontStyle.Bold);
            _fMiniMulti = new Font("Segoe UI", 7.25F, FontStyle.Bold);
        }

        public event Action PrevRequested;
        public event Action NextRequested;
        public event Action ToggleAllRequested;
        public event Action<CdhaRecord> OpenDetailRequested;
        public event Action CloseRequested;

        public bool IsShowing { get { return _showing; } }

        public TransparentConclusionOverlay(HistoryConfig config)
        {
            _config = config;

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            Size = new Size(340, 124);
            DoubleBuffered = false; // UpdateLayeredWindow owns the surface

            _copyTimer = new System.Windows.Forms.Timer();
            _copyTimer.Interval = 1100;
            _copyTimer.Tick += delegate
            {
                _copyTimer.Stop();
                _copiedFlash = false;
                if (_showing) RenderLayered();
            };
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= Win32Helper.WS_EX_LAYERED | Win32Helper.WS_EX_TOOLWINDOW | Win32Helper.WS_EX_NOACTIVATE;
                return cp;
            }
        }

        protected override bool ShowWithoutActivation
        {
            get { return true; }
        }

        public void SetRecord(CdhaRecord record, int index, int totalCount, bool isAllMode, int allTotalCount, string emptyFallback)
        {
            string nextEmpty = emptyFallback ?? "";
            if (_hasRenderedOnce &&
                object.ReferenceEquals(_record, record) &&
                _index == index &&
                _totalCount == totalCount &&
                _isAllMode == isAllMode &&
                _allTotalCount == allTotalCount &&
                string.Equals(_emptyText, nextEmpty, StringComparison.Ordinal))
            {
                return;
            }

            bool changedRecord = !object.ReferenceEquals(_record, record);
            _record = record;
            _index = index;
            _totalCount = totalCount;
            _isAllMode = isAllMode;
            _allTotalCount = allTotalCount;
            _emptyText = nextEmpty;
            if (changedRecord) _scrollOffset = 0;
            if (_showing) RenderLayered();
        }

        public void RefreshAppearance()
        {
            if (_showing) RenderLayered();
        }

        public void ShowAt(Rectangle targetRect, IntPtr hisHwnd)
        {
            if (targetRect.Width < 120 || targetRect.Height < 60)
            {
                HideOverlay();
                return;
            }

            if (!IsHandleCreated)
                CreateHandle();

            bool changedSize = (Width != targetRect.Width || Height != targetRect.Height);
            bool changedPos = (_lastScreenPos.X != targetRect.X || _lastScreenPos.Y != targetRect.Y);
            _lastScreenPos = new Point(targetRect.X, targetRect.Y);

            if (changedSize)
            {
                Size = new Size(targetRect.Width, targetRect.Height);
                _scrollOffset = 0;
            }

            if (!_showing || changedSize || changedPos || !Win32Helper.IsWindowVisible(Handle))
            {
                RenderLayered();
                Win32Helper.SetWindowPos(
                    Handle,
                    Win32Helper.HWND_TOPMOST,
                    targetRect.X,
                    targetRect.Y,
                    targetRect.Width,
                    targetRect.Height,
                    Win32Helper.SWP_NOACTIVATE | Win32Helper.SWP_SHOWWINDOW);
                _showing = true;
            }
            else if (hisHwnd != IntPtr.Zero && !Win32Helper.IsWindowAbove(Handle, hisHwnd))
            {
                Win32Helper.SetWindowPos(
                    Handle,
                    Win32Helper.HWND_TOPMOST,
                    targetRect.X,
                    targetRect.Y,
                    targetRect.Width,
                    targetRect.Height,
                    Win32Helper.SWP_NOACTIVATE | Win32Helper.SWP_SHOWWINDOW);
            }
        }

        public void HideOverlay()
        {
            if (_showing || (IsHandleCreated && Win32Helper.IsWindowVisible(Handle)))
            {
                Win32Helper.ShowWindow(Handle, Win32Helper.SW_HIDE);
                _showing = false;
                _hasRenderedOnce = false;
                _isHovered = false;
                _hoverBtn = 0;
            }
        }

        private float CurrentDpi
        {
            get { return IsHandleCreated ? Win32Helper.GetMonitorDpiForWindow(Handle) : (Win32Helper.GetSystemDpiScale() * 96f); }
        }

        private void RenderLayered()
        {
            if (!IsHandleCreated || Width <= 0 || Height <= 0)
                return;

            using (Bitmap bmp = RenderToBitmapInternal(Width, Height, CurrentDpi, _config, _record, _index, _totalCount, _isAllMode, _allTotalCount, _emptyText, _isHovered, _hoverBtn, _scrollOffset, _copiedFlash, out _maxScroll))
            {
                Win32Helper.ApplyLayeredBitmap(Handle, bmp, _lastScreenPos);
                _hasRenderedOnce = true;
            }
        }

        public Bitmap RenderToBitmapForTest(int width, int height, HistoryConfig cfg, CdhaRecord sample, bool hovered)
        {
            int maxS;
            float dpi = Win32Helper.GetSystemDpiScale() * 96f;
            return RenderToBitmapInternal(width, height, dpi, cfg, sample, 0, sample != null ? 2 : 0, false, 5, "Không có lịch sử", hovered, 0, 0, false, out maxS);
        }

        private int ComputeEffectiveAlpha(HistoryConfig cfg, bool hovered)
        {
            if (hovered)
            {
                return (int)Math.Round(cfg.HoverOpacityPercent * 2.55);
            }
            if (cfg.BackdropStyle == OverlayBackdropStyle.Solid)
            {
                return 248;
            }
            if (cfg.BackdropStyle == OverlayBackdropStyle.FrostedGlass)
            {
                return Math.Max(175, (int)Math.Round(cfg.BackgroundOpacityPercent * 2.55));
            }
            // Transparent mode: keep >= 6 inside card body so hover/scroll/double-click still work
            int raw = (int)Math.Round(cfg.BackgroundOpacityPercent * 2.55);
            return Math.Max(6, Math.Min(255, raw));
        }

        private static int S(int px, float scale)
        {
            return (int)Math.Round(px * scale);
        }

        private Bitmap RenderToBitmapInternal(
            int width,
            int height,
            float dpi,
            HistoryConfig cfg,
            CdhaRecord record,
            int index,
            int totalCount,
            bool isAllMode,
            int allTotalCount,
            string emptyText,
            bool hovered,
            int hoverBtn,
            int scrollOffset,
            bool copiedFlash,
            out int maxScrollOut)
        {
            maxScrollOut = 0;
            EnsureCachedFonts();
            float scale = (dpi >= 72f ? dpi : 96f) / 96f;
            Bitmap bmp = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
            bmp.SetResolution(dpi >= 72f ? dpi : 96f, dpi >= 72f ? dpi : 96f);

            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.PageUnit = GraphicsUnit.Pixel;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                g.TextContrast = 1;
                g.Clear(Color.Transparent);

                int bgAlpha = ComputeEffectiveAlpha(cfg, hovered);
                bool useTextHalo = (bgAlpha < 105);

                Color accent = (record != null)
                    ? ModalityClassifier.GetBadgeColor(record.Modality)
                    : Color.FromArgb(71, 85, 105);

                int hdrH = S(24, scale);
                int padX = S(9, scale);
                int cardInset = Math.Max(1, S(1, scale));
                int radius = S(7, scale);
                int stripeW = Math.Max(3, S(3, scale));

                Rectangle cardRect = new Rectangle(cardInset, cardInset, width - cardInset * 2 - 1, height - cardInset * 2 - 1);
                using (GraphicsPath path = CreateRoundRect(cardRect, radius))
                {
                    using (SolidBrush bgBr = new SolidBrush(Color.FromArgb(bgAlpha, 250, 252, 255)))
                        g.FillPath(bgBr, path);

                    Rectangle hdrTint = new Rectangle(cardRect.Left, cardRect.Top, cardRect.Width, hdrH);
                    int hdrAlpha = Math.Min(255, bgAlpha + (hovered ? 12 : 28));
                    g.SetClip(path);
                    using (SolidBrush hdrBr = new SolidBrush(Color.FromArgb(hdrAlpha, 241, 245, 249)))
                        g.FillRectangle(hdrBr, hdrTint);
                    using (SolidBrush barBr = new SolidBrush(Color.FromArgb(Math.Min(255, hovered ? 245 : 205), accent)))
                        g.FillRectangle(barBr, cardRect.Left, cardRect.Top, stripeW, cardRect.Height);
                    g.ResetClip();

                    int borderAlpha = hovered ? 215 : Math.Max(105, Math.Min(185, bgAlpha + 70));
                    using (Pen borderPen = new Pen(Color.FromArgb(borderAlpha, accent), Math.Max(1f, scale * 0.7f)))
                        g.DrawPath(borderPen, path);
                }

                // Reset hit rects
                _btnPrevRc = Rectangle.Empty;
                _btnNextRc = Rectangle.Empty;
                _btnAllRc = Rectangle.Empty;
                _btnDetailRc = Rectangle.Empty;
                _btnCloseRc = Rectangle.Empty;
                _btnCopyRc = Rectangle.Empty;
                _footerDetailRc = Rectangle.Empty;

                // Header right buttons (all DPI-scaled in physical px)
                int btnTop = S(4, scale);
                int btnH = S(18, scale);
                int rx = width - S(8, scale);
                int closeW = S(18, scale);
                _btnCloseRc = new Rectangle(rx - closeW, btnTop, closeW, btnH);
                rx -= (closeW + S(2, scale));
                DrawMiniButton(g, _btnCloseRc, "−", hovered && hoverBtn == 5, false, Color.FromArgb(71, 85, 105), bgAlpha, scale);

                if (record != null)
                {
                    int detW = S(30, scale);
                    _btnDetailRc = new Rectangle(rx - detW, btnTop, detW, btnH);
                    rx -= (detW + S(2, scale));
                    DrawMiniButton(g, _btnDetailRc, "Xem", hovered && hoverBtn == 4, false, Color.FromArgb(3, 105, 161), bgAlpha, scale);
                }

                if (allTotalCount > 0 || isAllMode)
                {
                    int allW = S(28, scale);
                    _btnAllRc = new Rectangle(rx - allW, btnTop, allW, btnH);
                    rx -= (allW + S(2, scale));
                    DrawMiniButton(g, _btnAllRc, "All", hovered && hoverBtn == 3, isAllMode, isAllMode ? Color.White : Color.FromArgb(51, 65, 85), bgAlpha, scale);
                }

                if (totalCount > 1)
                {
                    int navW = S(16, scale);
                    _btnNextRc = new Rectangle(rx - navW, btnTop, navW, btnH);
                    rx -= (navW + S(2, scale));
                    string pageLbl = (index + 1) + "/" + totalCount;
                    SizeF psz = g.MeasureString(pageLbl, _fPage);
                    int pW = Math.Max(S(22, scale), (int)Math.Ceiling(psz.Width) + S(2, scale));
                    Rectangle pageRc = new Rectangle(rx - pW, btnTop, pW, btnH);
                    rx -= (pW + S(1, scale));
                    _btnPrevRc = new Rectangle(rx - navW, btnTop, navW, btnH);
                    rx -= (navW + S(2, scale));

                    DrawMiniButton(g, _btnPrevRc, "◀", hovered && hoverBtn == 1, false, Color.FromArgb(30, 41, 59), bgAlpha, scale);
                    DrawCrispText(g, pageLbl, _fPage, pageRc, Color.FromArgb(30, 41, 59), useTextHalo, StringAlignment.Center, StringAlignment.Center, false);
                    DrawMiniButton(g, _btnNextRc, "▶", hovered && hoverBtn == 2, false, Color.FromArgb(30, 41, 59), bgAlpha, scale);
                }

                // Header left: modality badge + date
                int lx = padX;
                if (record != null)
                {
                    string badge = ModalityClassifier.GetRecordBadge(record);
                    SizeF bsz = g.MeasureString(badge, _fBadge);
                    int maxBadgeW = Math.Max(S(40, scale), rx - lx - S(72, scale));
                    int bw = Math.Min(maxBadgeW, Math.Max(S(26, scale), (int)Math.Ceiling(bsz.Width) + S(8, scale)));
                    Rectangle badgeRc = new Rectangle(lx, S(5, scale), bw, S(16, scale));
                    using (GraphicsPath bp = CreateRoundRect(badgeRc, S(3, scale)))
                    using (SolidBrush bb = new SolidBrush(Color.FromArgb(Math.Min(255, hovered ? 245 : 225), accent)))
                        g.FillPath(bb, bp);
                    using (SolidBrush wbr = new SolidBrush(Color.White))
                    using (StringFormat sf = new StringFormat
                    {
                        Alignment = StringAlignment.Center,
                        LineAlignment = StringAlignment.Center,
                        Trimming = StringTrimming.EllipsisCharacter,
                        FormatFlags = StringFormatFlags.NoWrap
                    })
                    {
                        g.DrawString(badge, _fBadge, wbr, badgeRc, sf);
                    }
                    lx += bw + S(6, scale);

                    string dateText = record.ShortDateText;
                    int avail = Math.Max(S(10, scale), rx - lx - S(2, scale));
                    Rectangle dateRc = new Rectangle(lx, btnTop, avail, btnH);
                    DrawCrispText(g, dateText, _fDate, dateRc, Color.FromArgb(15, 23, 42), useTextHalo, StringAlignment.Near, StringAlignment.Center, true);
                }
                else
                {
                    int avail = Math.Max(S(10, scale), rx - lx - S(2, scale));
                    Rectangle titleRc = new Rectangle(lx, btnTop, avail, btnH);
                    DrawCrispText(g, "Lịch sử nhanh", _fDate, titleRc, Color.FromArgb(51, 65, 85), useTextHalo, StringAlignment.Near, StringAlignment.Center, true);
                }

                // Hairline under header
                int hairY = hdrH + S(1, scale);
                using (Pen hPen = new Pen(Color.FromArgb(Math.Max(55, Math.Min(155, bgAlpha + 30)), 148, 163, 184), 1f))
                    g.DrawLine(hPen, S(6, scale), hairY, width - S(7, scale), hairY);

                // Body area: ONLY Conclusion (Kết luận)
                int footerH = (record != null && hovered) ? S(20, scale) : S(16, scale);
                int bodyTop = hairY + S(3, scale);
                _bodyRc = new Rectangle(padX, bodyTop, width - S(20, scale), Math.Max(S(20, scale), height - bodyTop - footerH - S(2, scale)));

                if (record != null)
                {
                    string concl = string.IsNullOrWhiteSpace(record.Conclusion)
                        ? "(Chưa có kết luận)"
                        : record.Conclusion.Replace("\r\n", "\n").Trim();

                    using (StringFormat bodySf = new StringFormat
                    {
                        Alignment = StringAlignment.Near,
                        LineAlignment = StringAlignment.Near,
                        Trimming = StringTrimming.None
                    })
                    {
                        SizeF measured = g.MeasureString(concl, _fBody, _bodyRc.Width, bodySf);
                        int contentH = (int)Math.Ceiling(measured.Height) + S(2, scale);
                        maxScrollOut = Math.Max(0, contentH - _bodyRc.Height);
                        int clampedScroll = Math.Max(0, Math.Min(scrollOffset, maxScrollOut));

                        g.SetClip(_bodyRc);
                        RectangleF drawRc = new RectangleF(_bodyRc.X, _bodyRc.Y - clampedScroll, _bodyRc.Width, contentH + S(6, scale));
                        DrawCrispTextF(g, concl, _fBody, drawRc, Color.FromArgb(15, 23, 42), useTextHalo, bodySf);
                        g.ResetClip();

                        // Subtle scrollbar thumb when scrollable
                        if (maxScrollOut > 0)
                        {
                            int trackW = Math.Max(2, S(3, scale));
                            int trackX = width - S(7, scale);
                            int trackH = _bodyRc.Height;
                            int thumbH = Math.Max(S(14, scale), (int)((float)_bodyRc.Height / contentH * trackH));
                            int thumbY = _bodyRc.Y + (int)((float)clampedScroll / maxScrollOut * (trackH - thumbH));
                            using (SolidBrush trBr = new SolidBrush(Color.FromArgb(hovered ? 70 : 35, 100, 116, 139)))
                                g.FillRectangle(trBr, trackX, _bodyRc.Y, trackW, trackH);
                            using (SolidBrush thBr = new SolidBrush(Color.FromArgb(hovered ? 185 : 110, accent)))
                                g.FillRectangle(thBr, trackX, thumbY, trackW, thumbH);
                        }
                    }

                    // Footer: Doctor name + hover action hints
                    int fy = height - footerH - S(2, scale);
                    int rightFooterX = width - S(8, scale);
                    if (hovered)
                    {
                        string detailLbl = "Chi tiết mô tả";
                        int detLblW = S(82, scale);
                        _footerDetailRc = new Rectangle(rightFooterX - detLblW, fy, detLblW, footerH);
                        rightFooterX -= (detLblW + S(4, scale));
                        Color dColor = (hoverBtn == 4) ? Color.FromArgb(2, 132, 199) : Color.FromArgb(3, 105, 161);
                        DrawCrispText(g, detailLbl, _fFooterBold, _footerDetailRc, dColor, false, StringAlignment.Far, StringAlignment.Center, true);

                        string copyLbl = copiedFlash ? "✓ Đã copy" : "Copy";
                        int cpW = S(56, scale);
                        _btnCopyRc = new Rectangle(rightFooterX - cpW, fy, cpW, footerH);
                        rightFooterX -= (cpW + S(4, scale));
                        Color cColor = copiedFlash
                            ? Color.FromArgb(5, 150, 105)
                            : ((hoverBtn == 6) ? Color.FromArgb(15, 23, 42) : Color.FromArgb(71, 85, 105));
                        DrawCrispText(g, copyLbl, _fFooterBold, _btnCopyRc, cColor, false, StringAlignment.Far, StringAlignment.Center, true);
                    }

                    string docTxt = string.IsNullOrEmpty(record.DoctorName) ? "" : ("BS: " + record.DoctorName);
                    if (!string.IsNullOrEmpty(docTxt))
                    {
                        Rectangle docRc = new Rectangle(padX, fy, Math.Max(S(10, scale), rightFooterX - padX - S(3, scale)), footerH);
                        DrawCrispText(g, docTxt, _fFooterItalic, docRc, Color.FromArgb(51, 65, 85), useTextHalo, StringAlignment.Near, StringAlignment.Center, true);
                    }
                }
                else
                {
                    using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    {
                        DrawCrispTextF(g, string.IsNullOrEmpty(emptyText) ? "Chưa có lịch sử CLS tương ứng." : emptyText, _fEmpty, _bodyRc, Color.FromArgb(51, 65, 85), useTextHalo, sf);
                    }
                }
            }
            return bmp;
        }

        private void DrawMiniButton(Graphics g, Rectangle rc, string text, bool hot, bool active, Color fg, int bgAlpha, float scale)
        {
            if (active)
            {
                using (GraphicsPath p = CreateRoundRect(rc, S(3, scale)))
                using (SolidBrush br = new SolidBrush(Color.FromArgb(235, 3, 105, 161)))
                    g.FillPath(br, p);
            }
            else if (hot)
            {
                using (GraphicsPath p = CreateRoundRect(rc, S(3, scale)))
                using (SolidBrush br = new SolidBrush(Color.FromArgb(230, 224, 242, 254)))
                    g.FillPath(br, p);
            }
            else if (bgAlpha < 115)
            {
                using (GraphicsPath p = CreateRoundRect(rc, S(3, scale)))
                using (SolidBrush br = new SolidBrush(Color.FromArgb(145, 255, 255, 255)))
                    g.FillPath(br, p);
            }

            Font f = (text.Length > 1) ? _fMiniMulti : _fMiniSingle;
            using (SolidBrush b = new SolidBrush(fg))
            using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            {
                g.DrawString(text, f, b, rc, sf);
            }
        }

        private static void DrawCrispText(Graphics g, string text, Font font, Rectangle rc, Color color, bool halo, StringAlignment hAlign, StringAlignment vAlign, bool ellipsis)
        {
            using (StringFormat sf = new StringFormat
            {
                Alignment = hAlign,
                LineAlignment = vAlign,
                Trimming = ellipsis ? StringTrimming.EllipsisCharacter : StringTrimming.None,
                FormatFlags = ellipsis ? StringFormatFlags.NoWrap : 0
            })
            {
                DrawCrispTextF(g, text, font, rc, color, halo, sf);
            }
        }

        private static void DrawCrispTextF(Graphics g, string text, Font font, RectangleF rc, Color color, bool halo, StringFormat sf)
        {
            if (string.IsNullOrEmpty(text)) return;
            // Subtle single 0,+1px highlight instead of 4-way halo so Vietnamese diacritics stay razor-sharp
            if (halo)
            {
                using (SolidBrush haloBr = new SolidBrush(Color.FromArgb(110, 255, 255, 255)))
                {
                    g.DrawString(text, font, haloBr, new RectangleF(rc.X, rc.Y + 1, rc.Width, rc.Height), sf);
                }
            }
            using (SolidBrush br = new SolidBrush(color))
            {
                g.DrawString(text, font, br, rc, sf);
            }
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

        private int HitButton(Point p)
        {
            if (_btnPrevRc.Contains(p)) return 1;
            if (_btnNextRc.Contains(p)) return 2;
            if (_btnAllRc.Contains(p)) return 3;
            if (_btnDetailRc.Contains(p) || _footerDetailRc.Contains(p)) return 4;
            if (_btnCloseRc.Contains(p)) return 5;
            if (_btnCopyRc.Contains(p)) return 6;
            return 0;
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == (int)Win32Helper.WM_MOUSEWHEEL)
            {
                if (_maxScroll > 0)
                {
                    int delta = (short)((m.WParam.ToInt64() >> 16) & 0xFFFF);
                    int stepPx = (int)Math.Round(24 * (CurrentDpi / 96f));
                    int step = (delta > 0) ? -stepPx : stepPx;
                    int next = Math.Max(0, Math.Min(_maxScroll, _scrollOffset + step));
                    if (next != _scrollOffset)
                    {
                        _scrollOffset = next;
                        RenderLayered();
                    }
                }
                m.Result = IntPtr.Zero;
                return;
            }
            base.WndProc(ref m);
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            if (!_isHovered)
            {
                _isHovered = true;
                RenderLayered();
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_isHovered || _hoverBtn != 0)
            {
                _isHovered = false;
                _hoverBtn = 0;
                RenderLayered();
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int hit = HitButton(e.Location);
            bool need = false;
            if (!_isHovered) { _isHovered = true; need = true; }
            if (hit != _hoverBtn) { _hoverBtn = hit; need = true; }
            Cursor = (hit > 0) ? Cursors.Hand : Cursors.Default;
            if (need) RenderLayered();
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (e.Button != MouseButtons.Left) return;
            int hit = HitButton(e.Location);
            if (hit == 1)
            {
                Action h = PrevRequested;
                if (h != null) h();
            }
            else if (hit == 2)
            {
                Action h = NextRequested;
                if (h != null) h();
            }
            else if (hit == 3)
            {
                Action h = ToggleAllRequested;
                if (h != null) h();
            }
            else if (hit == 4 && _record != null)
            {
                Action<CdhaRecord> h = OpenDetailRequested;
                if (h != null) h(_record);
            }
            else if (hit == 5)
            {
                Action h = CloseRequested;
                if (h != null) h();
            }
            else if (hit == 6 && _record != null && !string.IsNullOrEmpty(_record.Conclusion))
            {
                try
                {
                    Clipboard.SetText(_record.Conclusion);
                    _copiedFlash = true;
                    _copyTimer.Stop();
                    _copyTimer.Start();
                    RenderLayered();
                }
                catch { }
            }
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            if (e.Button == MouseButtons.Left && _record != null && _bodyRc.Contains(e.Location))
            {
                Action<CdhaRecord> h = OpenDetailRequested;
                if (h != null) h(_record);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _copyTimer.Stop();
                _copyTimer.Dispose();
                if (_fPage != null) { _fPage.Dispose(); _fPage = null; }
                if (_fBadge != null) { _fBadge.Dispose(); _fBadge = null; }
                if (_fDate != null) { _fDate.Dispose(); _fDate = null; }
                if (_fBody != null) { _fBody.Dispose(); _fBody = null; }
                if (_fFooterBold != null) { _fFooterBold.Dispose(); _fFooterBold = null; }
                if (_fFooterItalic != null) { _fFooterItalic.Dispose(); _fFooterItalic = null; }
                if (_fEmpty != null) { _fEmpty.Dispose(); _fEmpty = null; }
                if (_fMiniSingle != null) { _fMiniSingle.Dispose(); _fMiniSingle = null; }
                if (_fMiniMulti != null) { _fMiniMulti.Dispose(); _fMiniMulti = null; }
            }
            base.Dispose(disposing);
        }
    }
}
