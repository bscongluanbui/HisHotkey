using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Media;
using System.Threading;
using System.Windows.Forms;

namespace HisHotkey
{
    public enum ModernAlertKind
    {
        Error = 0,
        Warning = 1,
        Info = 2
    }

    public sealed class ModernAlertDialog : Form
    {
        private const int CS_DROPSHADOW = 0x00020000;

        private readonly ModernAlertKind _kind;
        private readonly float _scale;
        private readonly bool _isUnapprovedBlock;
        private readonly Color _accent;
        private readonly Color _accentHover;
        private readonly Color _headerBg;
        private readonly Color _badgeBg;
        private readonly Color _badgeFg;
        private Color _borderColor;
        private float _borderWidth;

        private readonly Font _fBadge;
        private readonly Font _fTitle;
        private readonly Font _fBody;
        private readonly Font _fHint;
        private readonly Font _fTime;
        private readonly Font _fBtn;
        private readonly Font _fClose;

        private readonly Panel _pnlHeader;
        private readonly Panel _pnlFooter;
        private readonly Panel _pnlHint;
        private readonly Control _bodyControl;
        private readonly Button _btnPrimary;
        private readonly Label _lblClose;
        private readonly System.Windows.Forms.Timer _pulseTimer;
        private int _pulseTicks = 0;

        private bool _dragging = false;
        private Point _dragStartMouse;
        private Point _dragStartForm;

        private int S(int px)
        {
            return (int)Math.Round(px * _scale);
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ClassStyle |= CS_DROPSHADOW;
                return cp;
            }
        }

        public ModernAlertDialog(string title, string detail, ModernAlertKind kind)
            : this(title, detail, kind, IntPtr.Zero)
        {
        }

        public ModernAlertDialog(string title, string detail, ModernAlertKind kind, IntPtr targetMonitorHwnd)
        {
            _kind = kind;
            string safeTitle = string.IsNullOrWhiteSpace(title) ? "Thông báo từ HIS Hotkey" : title.Trim();
            string safeDetail = string.IsNullOrWhiteSpace(detail) ? "" : detail.Trim();

            _isUnapprovedBlock = (kind == ModernAlertKind.Error) &&
                (safeTitle.IndexOf("Chưa duyệt", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 safeDetail.IndexOf("CHƯA DUYỆT", StringComparison.OrdinalIgnoreCase) >= 0);

            IntPtr monHwnd = targetMonitorHwnd != IntPtr.Zero ? targetMonitorHwnd : Win32Interop.GetForegroundWindow();
            float dpi = (monHwnd != IntPtr.Zero && Win32Interop.IsWindow(monHwnd))
                ? HisQuickHistory.Win32Helper.GetMonitorDpiForWindow(monHwnd)
                : (HisQuickHistory.Win32Helper.GetSystemDpiScale() * 96f);
            _scale = (dpi >= 72f && dpi <= 480f) ? (dpi / 96f) : 1f;

            if (kind == ModernAlertKind.Error)
            {
                _accent = Color.FromArgb(220, 38, 38);
                _accentHover = Color.FromArgb(185, 28, 28);
                _headerBg = Color.FromArgb(254, 242, 242);
                _badgeBg = Color.FromArgb(254, 226, 226);
                _badgeFg = Color.FromArgb(153, 27, 27);
                _borderColor = Color.FromArgb(220, 38, 38);
                _borderWidth = Math.Max(1.5f, 2f * _scale);
            }
            else if (kind == ModernAlertKind.Warning)
            {
                _accent = Color.FromArgb(217, 119, 6);
                _accentHover = Color.FromArgb(180, 83, 9);
                _headerBg = Color.FromArgb(255, 251, 235);
                _badgeBg = Color.FromArgb(254, 243, 199);
                _badgeFg = Color.FromArgb(146, 64, 14);
                _borderColor = Color.FromArgb(217, 119, 6);
                _borderWidth = Math.Max(1.2f, 1.5f * _scale);
            }
            else
            {
                _accent = Color.FromArgb(2, 132, 199);
                _accentHover = Color.FromArgb(3, 105, 161);
                _headerBg = Color.FromArgb(240, 249, 255);
                _badgeBg = Color.FromArgb(224, 242, 254);
                _badgeFg = Color.FromArgb(7, 89, 133);
                _borderColor = Color.FromArgb(2, 132, 199);
                _borderWidth = Math.Max(1.2f, 1.5f * _scale);
            }

            _fBadge = new Font("Segoe UI", Math.Max(9.5f, (float)Math.Round(10.3f * _scale)), FontStyle.Bold, GraphicsUnit.Pixel);
            _fTitle = new Font("Segoe UI", Math.Max(13f, (float)Math.Round(15.0f * _scale)), FontStyle.Bold, GraphicsUnit.Pixel);
            _fBody = new Font("Segoe UI", Math.Max(11.5f, (float)Math.Round(12.7f * _scale)), FontStyle.Regular, GraphicsUnit.Pixel);
            _fHint = new Font("Segoe UI", Math.Max(10.5f, (float)Math.Round(11.7f * _scale)), FontStyle.Regular, GraphicsUnit.Pixel);
            _fTime = new Font("Segoe UI", Math.Max(10f, (float)Math.Round(11.0f * _scale)), FontStyle.Regular, GraphicsUnit.Pixel);
            _fBtn = new Font("Segoe UI", Math.Max(11f, (float)Math.Round(12.3f * _scale)), FontStyle.Bold, GraphicsUnit.Pixel);
            _fClose = new Font("Segoe UI", Math.Max(12f, (float)Math.Round(14.0f * _scale)), FontStyle.Bold, GraphicsUnit.Pixel);

            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = true;
            TopMost = true;
            KeyPreview = true;
            DoubleBuffered = true;
            BackColor = Color.White;
            Text = safeTitle;

            Screen scr = (monHwnd != IntPtr.Zero && Win32Interop.IsWindow(monHwnd))
                ? Screen.FromHandle(monHwnd)
                : Screen.FromPoint(Cursor.Position);
            Rectangle wa = scr.WorkingArea;

            int dlgW = Math.Min(Math.Max(S(380), wa.Width - S(40)), S(476));
            int stripeH = S(5);
            int headerH = S(72);
            int footerH = S(56);
            int bodyPadX = S(22);
            int bodyPadTop = S(16);
            int bodyPadBot = S(16);
            int bodyTextW = Math.Max(S(200), dlgW - bodyPadX * 2);

            Size measuredBody = TextRenderer.MeasureText(
                safeDetail,
                _fBody,
                new Size(bodyTextW, 2000),
                TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl);
            int bodyH = Math.Max(S(40), measuredBody.Height + S(4));

            int hintGap = _isUnapprovedBlock ? S(12) : 0;
            int hintH = 0;
            string hintText = "Cách xử lý: Kiểm tra lại eHospital, bấm 'Duyệt' (đợi đổi sang 'Bỏ duyệt') rồi bấm phím tắt lại.";
            if (_isUnapprovedBlock)
            {
                Size measuredHint = TextRenderer.MeasureText(
                    hintText,
                    _fHint,
                    new Size(Math.Max(S(180), bodyTextW - S(20)), 600),
                    TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
                hintH = Math.Max(S(40), measuredHint.Height + S(14));
            }

            int totalH = stripeH + headerH + bodyPadTop + bodyH + hintGap + hintH + bodyPadBot + footerH;
            totalH = Math.Max(S(216), Math.Min(Math.Max(S(240), wa.Height - S(64)), totalH));
            Size = new Size(dlgW, totalH);

            int cx = wa.Left + (wa.Width - dlgW) / 2;
            int cy = wa.Top + (wa.Height - totalH) / 2;
            Location = new Point(Math.Max(wa.Left + 8, cx), Math.Max(wa.Top + 8, cy));

            // Top color stripe
            Panel pnlStripe = new Panel();
            pnlStripe.Bounds = new Rectangle(0, 0, dlgW, stripeH);
            pnlStripe.BackColor = _accent;
            pnlStripe.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            Controls.Add(pnlStripe);

            // Header section (vector icon + status pill + title + close button)
            _pnlHeader = new Panel();
            _pnlHeader.Bounds = new Rectangle(1, stripeH, dlgW - 2, headerH);
            _pnlHeader.BackColor = _headerBg;
            _pnlHeader.Paint += OnHeaderPaint;
            _pnlHeader.MouseDown += OnDragMouseDown;
            _pnlHeader.MouseMove += OnDragMouseMove;
            _pnlHeader.MouseUp += OnDragMouseUp;
            Controls.Add(_pnlHeader);

            string badgeText = _isUnapprovedBlock
                ? "CHẶN KÝ SỐ — CHƯA DUYỆT"
                : (kind == ModernAlertKind.Error ? "THẤT BẠI" : (kind == ModernAlertKind.Warning ? "MẠNG CHẬM / CẢNH BÁO" : "THÔNG BÁO"));
            Size badgeSz = TextRenderer.MeasureText(badgeText, _fBadge);
            Label lblBadge = new Label();
            lblBadge.Text = badgeText;
            lblBadge.Font = _fBadge;
            lblBadge.ForeColor = _badgeFg;
            lblBadge.BackColor = _badgeBg;
            lblBadge.UseMnemonic = false;
            lblBadge.TextAlign = ContentAlignment.MiddleCenter;
            lblBadge.Bounds = new Rectangle(S(74), S(12), Math.Min(dlgW - S(124), badgeSz.Width + S(12)), S(20));
            lblBadge.MouseDown += OnDragMouseDown;
            lblBadge.MouseMove += OnDragMouseMove;
            lblBadge.MouseUp += OnDragMouseUp;
            _pnlHeader.Controls.Add(lblBadge);

            Label lblTitle = new Label();
            lblTitle.Text = safeTitle;
            lblTitle.Font = _fTitle;
            lblTitle.ForeColor = Color.FromArgb(15, 23, 42);
            lblTitle.BackColor = Color.Transparent;
            lblTitle.UseMnemonic = false;
            lblTitle.AutoEllipsis = true;
            lblTitle.Bounds = new Rectangle(S(74), S(35), Math.Max(S(140), dlgW - S(116)), S(28));
            lblTitle.MouseDown += OnDragMouseDown;
            lblTitle.MouseMove += OnDragMouseMove;
            lblTitle.MouseUp += OnDragMouseUp;
            _pnlHeader.Controls.Add(lblTitle);

            _lblClose = new Label();
            _lblClose.Text = "×";
            _lblClose.Font = _fClose;
            _lblClose.ForeColor = Color.FromArgb(100, 116, 139);
            _lblClose.BackColor = Color.Transparent;
            _lblClose.TextAlign = ContentAlignment.MiddleCenter;
            _lblClose.Bounds = new Rectangle(dlgW - S(36), S(8), S(26), S(26));
            _lblClose.Cursor = Cursors.Hand;
            _lblClose.MouseEnter += delegate { _lblClose.ForeColor = _accent; _lblClose.BackColor = _badgeBg; };
            _lblClose.MouseLeave += delegate { _lblClose.ForeColor = Color.FromArgb(100, 116, 139); _lblClose.BackColor = Color.Transparent; };
            _lblClose.Click += delegate { DialogResult = DialogResult.Cancel; Close(); };
            _pnlHeader.Controls.Add(_lblClose);

            // Body section
            int bodyTop = stripeH + headerH + bodyPadTop;
            int maxBodyH = Math.Max(S(40), totalH - footerH - bodyTop - bodyPadBot - hintGap - hintH);
            int effectiveBodyH = Math.Min(bodyH, maxBodyH);
            if (bodyH > maxBodyH)
            {
                TextBox txtBody = new TextBox();
                txtBody.Multiline = true;
                txtBody.ReadOnly = true;
                txtBody.BorderStyle = BorderStyle.None;
                txtBody.ScrollBars = ScrollBars.Vertical;
                txtBody.TabStop = false;
                txtBody.Font = _fBody;
                txtBody.ForeColor = Color.FromArgb(51, 65, 85);
                txtBody.BackColor = Color.White;
                txtBody.Text = safeDetail.Replace("\r\n", "\n").Replace("\n", Environment.NewLine);
                txtBody.Bounds = new Rectangle(bodyPadX, bodyTop, bodyTextW, maxBodyH);
                Controls.Add(txtBody);
                _bodyControl = txtBody;
            }
            else
            {
                Label lblBody = new Label();
                lblBody.Text = safeDetail;
                lblBody.Font = _fBody;
                lblBody.ForeColor = Color.FromArgb(51, 65, 85);
                lblBody.BackColor = Color.White;
                lblBody.UseMnemonic = false;
                lblBody.Bounds = new Rectangle(bodyPadX, bodyTop, bodyTextW, effectiveBodyH);
                Controls.Add(lblBody);
                _bodyControl = lblBody;
            }

            // Optional rose callout box for unapproved error
            if (_isUnapprovedBlock)
            {
                int hintTop = bodyTop + effectiveBodyH + hintGap;
                Panel pnlHint = new Panel();
                pnlHint.Bounds = new Rectangle(bodyPadX, hintTop, bodyTextW, hintH);
                pnlHint.BackColor = Color.FromArgb(255, 241, 242);
                pnlHint.Paint += delegate(object s, PaintEventArgs e)
                {
                    using (Pen pen = new Pen(Color.FromArgb(254, 205, 211), 1f))
                        e.Graphics.DrawRectangle(pen, 0, 0, pnlHint.Width - 1, pnlHint.Height - 1);
                };
                Controls.Add(pnlHint);
                _pnlHint = pnlHint;

                Label lblHint = new Label();
                lblHint.Text = hintText;
                lblHint.Font = _fHint;
                lblHint.ForeColor = Color.FromArgb(159, 18, 57);
                lblHint.BackColor = Color.Transparent;
                lblHint.UseMnemonic = false;
                lblHint.TextAlign = ContentAlignment.MiddleLeft;
                lblHint.Padding = new Padding(S(10), S(4), S(10), S(4));
                lblHint.Dock = DockStyle.Fill;
                pnlHint.Controls.Add(lblHint);
            }

            // Footer strip
            Panel pnlFooter = new Panel();
            pnlFooter.Bounds = new Rectangle(1, totalH - footerH - 1, dlgW - 2, footerH);
            pnlFooter.BackColor = Color.FromArgb(248, 250, 252);
            pnlFooter.Paint += delegate(object s, PaintEventArgs e)
            {
                using (Pen pen = new Pen(Color.FromArgb(226, 232, 240), 1f))
                    e.Graphics.DrawLine(pen, 0, 0, pnlFooter.Width, 0);
            };
            Controls.Add(pnlFooter);
            _pnlFooter = pnlFooter;

            Label lblTime = new Label();
            lblTime.Text = "● HIS Hotkey  •  " + DateTime.Now.ToString("HH:mm:ss");
            lblTime.Font = _fTime;
            lblTime.ForeColor = Color.FromArgb(100, 116, 139);
            lblTime.BackColor = Color.Transparent;
            lblTime.UseMnemonic = false;
            lblTime.AutoSize = true;
            lblTime.Location = new Point(S(20), (footerH - S(18)) / 2);
            pnlFooter.Controls.Add(lblTime);

            _btnPrimary = new Button();
            _btnPrimary.Text = "Đã hiểu (Enter)";
            _btnPrimary.Font = _fBtn;
            _btnPrimary.Size = new Size(S(140), S(34));
            _btnPrimary.Location = new Point(pnlFooter.Width - S(140) - S(18), (footerH - S(34)) / 2);
            _btnPrimary.FlatStyle = FlatStyle.Flat;
            _btnPrimary.FlatAppearance.BorderSize = 0;
            _btnPrimary.FlatAppearance.MouseOverBackColor = _accentHover;
            _btnPrimary.BackColor = _accent;
            _btnPrimary.ForeColor = Color.White;
            _btnPrimary.Cursor = Cursors.Hand;
            _btnPrimary.DialogResult = DialogResult.OK;
            pnlFooter.Controls.Add(_btnPrimary);

            AcceptButton = _btnPrimary;
            CancelButton = _btnPrimary;

            _pulseTimer = new System.Windows.Forms.Timer();
            _pulseTimer.Interval = 180;
            _pulseTimer.Tick += OnPulseTick;
        }

        private void OnHeaderPaint(object sender, PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            int iconSize = S(42);
            int ix = S(20);
            int iy = (_pnlHeader.Height - iconSize) / 2;

            using (SolidBrush circleBr = new SolidBrush(_accent))
                g.FillEllipse(circleBr, ix, iy, iconSize, iconSize);

            float stroke = Math.Max(2.2f, 3.0f * _scale);
            using (Pen whitePen = new Pen(Color.White, stroke))
            {
                whitePen.StartCap = LineCap.Round;
                whitePen.EndCap = LineCap.Round;
                float cx = ix + iconSize / 2f;
                float cy = iy + iconSize / 2f;

                if (_kind == ModernAlertKind.Error)
                {
                    float r = iconSize * 0.21f;
                    g.DrawLine(whitePen, cx - r, cy - r, cx + r, cy + r);
                    g.DrawLine(whitePen, cx + r, cy - r, cx - r, cy + r);
                }
                else if (_kind == ModernAlertKind.Warning)
                {
                    g.DrawLine(whitePen, cx, iy + iconSize * 0.24f, cx, iy + iconSize * 0.57f);
                    float dot = Math.Max(2.5f, 3.4f * _scale);
                    using (SolidBrush dotBr = new SolidBrush(Color.White))
                        g.FillEllipse(dotBr, cx - dot / 2f, iy + iconSize * 0.69f, dot, dot);
                }
                else
                {
                    float dot = Math.Max(2.5f, 3.4f * _scale);
                    using (SolidBrush dotBr = new SolidBrush(Color.White))
                        g.FillEllipse(dotBr, cx - dot / 2f, iy + iconSize * 0.23f, dot, dot);
                    g.DrawLine(whitePen, cx, iy + iconSize * 0.43f, cx, iy + iconSize * 0.74f);
                }
            }

            using (Pen botPen = new Pen(Color.FromArgb(226, 232, 240), 1f))
                g.DrawLine(botPen, 0, _pnlHeader.Height - 1, _pnlHeader.Width, _pnlHeader.Height - 1);
        }

        private void OnPulseTick(object sender, EventArgs e)
        {
            _pulseTicks++;
            if (_pulseTicks >= 4)
            {
                _pulseTimer.Stop();
                _borderColor = _accent;
                _borderWidth = Math.Max(1.5f, 1.8f * _scale);
            }
            else if (_pulseTicks % 2 == 1)
            {
                _borderColor = Color.FromArgb(248, 113, 113);
                _borderWidth = Math.Max(2.5f, 3.2f * _scale);
            }
            else
            {
                _borderColor = _accent;
                _borderWidth = Math.Max(1.5f, 2.0f * _scale);
            }
            Invalidate();
        }

        private void OnDragMouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            _dragging = true;
            _dragStartMouse = Cursor.Position;
            _dragStartForm = Location;
        }

        private void OnDragMouseMove(object sender, MouseEventArgs e)
        {
            if (!_dragging) return;
            Point cur = Cursor.Position;
            Rectangle wa = Screen.FromPoint(cur).WorkingArea;
            int nx = _dragStartForm.X + (cur.X - _dragStartMouse.X);
            int ny = _dragStartForm.Y + (cur.Y - _dragStartMouse.Y);
            nx = Math.Max(wa.Left + 2, Math.Min(wa.Right - Width - 2, nx));
            ny = Math.Max(wa.Top + 2, Math.Min(wa.Bottom - Height - 2, ny));
            Location = new Point(nx, ny);
        }

        private void OnDragMouseUp(object sender, MouseEventArgs e)
        {
            _dragging = false;
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (!Capture)
                _dragging = false;
        }

        internal bool VerifyLayoutNoOverlapForTest()
        {
            if (_bodyControl == null || _pnlFooter == null)
                return false;
            if (_bodyControl.Bottom > _pnlFooter.Top)
                return false;
            if (_isUnapprovedBlock)
            {
                if (_pnlHint == null) return false;
                if (_pnlHint.Top < _bodyControl.Bottom) return false;
                if (_pnlHint.Bottom > _pnlFooter.Top) return false;
            }
            return true;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using (Pen pen = new Pen(_borderColor, _borderWidth))
            {
                float inset = _borderWidth / 2f;
                e.Graphics.DrawRectangle(pen, inset, inset, Width - _borderWidth, Height - _borderWidth);
            }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            try
            {
                if (_kind == ModernAlertKind.Error)
                    SystemSounds.Hand.Play();
                else if (_kind == ModernAlertKind.Warning)
                    SystemSounds.Exclamation.Play();
            }
            catch { }

            try
            {
                Win32Interop.BringDialogToFrontPriority(Handle);
                Activate();
                if (_btnPrimary != null && _btnPrimary.CanFocus)
                    _btnPrimary.Focus();
            }
            catch { }

            if (_kind == ModernAlertKind.Error)
            {
                _pulseTicks = 0;
                _pulseTimer.Start();
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_pulseTimer != null) { _pulseTimer.Stop(); _pulseTimer.Dispose(); }
                if (_fBadge != null) _fBadge.Dispose();
                if (_fTitle != null) _fTitle.Dispose();
                if (_fBody != null) _fBody.Dispose();
                if (_fHint != null) _fHint.Dispose();
                if (_fTime != null) _fTime.Dispose();
                if (_fBtn != null) _fBtn.Dispose();
                if (_fClose != null) _fClose.Dispose();
            }
            base.Dispose(disposing);
        }

        public static void ShowPriorityAsync(string title, string detail, ModernAlertKind kind, Action onClosed)
        {
            IntPtr fg = IntPtr.Zero;
            try { fg = Win32Interop.GetForegroundWindow(); } catch { }

            Thread t = new Thread(delegate()
            {
                Exception threadErr = null;
                try
                {
                    using (ModernAlertDialog dlg = new ModernAlertDialog(title, detail, kind, fg))
                    {
                        dlg.ShowDialog();
                    }
                }
                catch (Exception ex)
                {
                    threadErr = ex;
                }
                finally
                {
                    if (onClosed != null)
                    {
                        try { onClosed(); } catch { }
                    }
                }

                if (threadErr != null)
                {
                    uint icon = (kind == ModernAlertKind.Warning) ? 0x00000030u : (kind == ModernAlertKind.Info ? 0x00000040u : Win32Interop.MB_ICONERROR);
                    Win32Interop.MessageBox(IntPtr.Zero, detail ?? "", title ?? "HIS Hotkey", Win32Interop.MB_OK | icon | Win32Interop.MB_TOPMOST | Win32Interop.MB_SETFOREGROUND);
                }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.IsBackground = true;
            t.Name = "ModernAlertDialogAsyncThread";
            t.Start();
        }

        public static void ShowPriorityModal(string title, string detail, ModernAlertKind kind)
        {
            IntPtr fg = IntPtr.Zero;
            try { fg = Win32Interop.GetForegroundWindow(); } catch { }

            Exception threadErr = null;
            Thread t = new Thread(delegate()
            {
                try
                {
                    using (ModernAlertDialog dlg = new ModernAlertDialog(title, detail, kind, fg))
                    {
                        dlg.ShowDialog();
                    }
                }
                catch (Exception ex)
                {
                    threadErr = ex;
                }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.IsBackground = true;
            t.Name = "ModernAlertDialogThread";
            t.Start();
            t.Join();

            if (threadErr != null)
            {
                uint icon = (kind == ModernAlertKind.Warning) ? 0x00000030u : (kind == ModernAlertKind.Info ? 0x00000040u : Win32Interop.MB_ICONERROR);
                Win32Interop.MessageBox(IntPtr.Zero, detail ?? "", title ?? "HIS Hotkey", Win32Interop.MB_OK | icon | Win32Interop.MB_TOPMOST | Win32Interop.MB_SETFOREGROUND);
            }
        }
    }
}
