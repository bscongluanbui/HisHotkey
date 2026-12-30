using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace HisQuickHistory
{
    public class FloatingHistoryBar : Form
    {
        private readonly HistoryConfig _config;
        private readonly ContextMenuStrip _menu;
        private readonly System.Windows.Forms.Timer _menuDismissTimer;
        private DateTime _menuOpenedUtc = DateTime.MinValue;
        private readonly ToolStripMenuItem _miAlwaysOpen;
        private readonly ToolStripMenuItem _miCollapsed;
        private readonly ToolStripMenuItem _miOff;
        private readonly ToolStripMenuItem _miTransparent;
        private readonly ToolStripMenuItem _miFrosted;
        private readonly ToolStripMenuItem _miSolid;

        private string _labelText = "";
        private string _tooltipHint = "";
        private ModalityGroup _modality = ModalityGroup.SieuAmKhac;
        private int _primaryCount = 0;
        private int _relatedCount = 0;
        private int _allCount = 0;
        private readonly Font _modeFont = new Font("Segoe UI", 7.75F, FontStyle.Bold);
        private bool _isLoading = false;
        private bool _overlayOpen = false;
        private bool _dropdownOpen = false;
        private int _hoverZone = 0; // 0=none, 1=main, 2=arrow, 3=mode
        private int _pressedZone = 0;
        private bool _showing = false;
        private bool _hasState = false;
        private HistoryDisplayMode _lastRenderedMode = HistoryDisplayMode.Off;

        private Rectangle _mainRect;
        private Rectangle _arrowRect;
        private Rectangle _modeRect;

        public event Action ToggleOverlayClicked;
        public event Action ToggleDropdownClicked;
        public event Action RefreshRequested;
        public event Action OpenSettingsRequested;
        public event Action MenuVisibilityChanged;
        public event Action<HistoryDisplayMode> DisplayModeSelected;
        public event Action<OverlayBackdropStyle> BackdropStyleSelected;

        private float DpiScale
        {
            get { return (IsHandleCreated ? Win32Helper.GetDpiScaleForWindow(Handle) : Win32Helper.GetSystemDpiScale()); }
        }

        private int S(int px)
        {
            return (int)Math.Round(px * DpiScale);
        }

        public FloatingHistoryBar(HistoryConfig config)
        {
            _config = config;

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            DoubleBuffered = true;
            StartPosition = FormStartPosition.Manual;
            Size = new Size(S(256), S(26));
            Cursor = Cursors.Hand;
            Font = new Font("Segoe UI", 8.5F, FontStyle.Bold);
            BackColor = Color.FromArgb(241, 245, 249);

            _menu = new ContextMenuStrip();
            _menu.Font = new Font("Segoe UI", 9F, FontStyle.Regular);
            _menuDismissTimer = new System.Windows.Forms.Timer();
            _menuDismissTimer.Interval = 40;
            _menuDismissTimer.Tick += OnMenuDismissTick;
            _menu.Opened += delegate
            {
                _menuOpenedUtc = DateTime.UtcNow;
                Win32Helper.GetAsyncKeyState(Win32Helper.VK_LBUTTON);
                Win32Helper.GetAsyncKeyState(Win32Helper.VK_RBUTTON);
                Win32Helper.GetAsyncKeyState(Win32Helper.VK_ESCAPE);
                _menuDismissTimer.Start();
                Action h = MenuVisibilityChanged;
                if (h != null) h();
            };
            _menu.Closed += delegate
            {
                _menuDismissTimer.Stop();
                Action h = MenuVisibilityChanged;
                if (h != null) h();
            };

            _miAlwaysOpen = new ToolStripMenuItem("● Chế độ: Luôn mở (tự hiện kết luận)");
            _miAlwaysOpen.Click += delegate { RaiseMode(HistoryDisplayMode.AlwaysOpen); };
            _miCollapsed = new ToolStripMenuItem("◐ Chế độ: Đóng (bấm mới hiện)");
            _miCollapsed.Click += delegate { RaiseMode(HistoryDisplayMode.Collapsed); };
            _miOff = new ToolStripMenuItem("✕ Chế độ: Tắt tính năng");
            _miOff.Click += delegate { RaiseMode(HistoryDisplayMode.Off); };

            _miTransparent = new ToolStripMenuItem("Nền: Trong suốt");
            _miTransparent.Click += delegate { RaiseBackdrop(OverlayBackdropStyle.Transparent); };
            _miFrosted = new ToolStripMenuItem("Nền: Kính mờ");
            _miFrosted.Click += delegate { RaiseBackdrop(OverlayBackdropStyle.FrostedGlass); };
            _miSolid = new ToolStripMenuItem("Nền: Đặc (rõ nét)");
            _miSolid.Click += delegate { RaiseBackdrop(OverlayBackdropStyle.Solid); };

            ToolStripMenuItem miRefresh = new ToolStripMenuItem("↻ Tải lại bệnh sử ngay");
            miRefresh.Click += delegate
            {
                Action h = RefreshRequested;
                if (h != null) h();
            };

            ToolStripMenuItem miSettings = new ToolStripMenuItem("⚙ Mở Cài đặt & Nhật ký");
            miSettings.Click += delegate
            {
                Action h = OpenSettingsRequested;
                if (h != null) h();
            };

            _menu.Items.Add(_miAlwaysOpen);
            _menu.Items.Add(_miCollapsed);
            _menu.Items.Add(_miOff);
            _menu.Items.Add(new ToolStripSeparator());
            _menu.Items.Add(_miTransparent);
            _menu.Items.Add(_miFrosted);
            _menu.Items.Add(_miSolid);
            _menu.Items.Add(new ToolStripSeparator());
            _menu.Items.Add(miRefresh);
            _menu.Items.Add(miSettings);

            RecalcZones();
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

        private void RaiseMode(HistoryDisplayMode mode)
        {
            Action<HistoryDisplayMode> h = DisplayModeSelected;
            if (h != null) h(mode);
        }

        private void RaiseBackdrop(OverlayBackdropStyle style)
        {
            Action<OverlayBackdropStyle> h = BackdropStyleSelected;
            if (h != null) h(style);
        }

        public bool IsMenuVisible
        {
            get { return _menu != null && _menu.Visible; }
        }

        public IntPtr MenuHandle
        {
            get { return (_menu != null && _menu.IsHandleCreated) ? _menu.Handle : IntPtr.Zero; }
        }

        public bool IsMenuWindow(IntPtr hwnd)
        {
            return _menu != null && _menu.IsHandleCreated && _menu.Handle == hwnd;
        }

        public void CloseMenu()
        {
            if (_menu != null && _menu.Visible)
            {
                _menuDismissTimer.Stop();
                _menu.Close(ToolStripDropDownCloseReason.AppClicked);
            }
        }

        private void ShowContextMenuAt(Point clientPt)
        {
            SyncMenuChecks();
            Win32Helper.GetAsyncKeyState(Win32Helper.VK_LBUTTON);
            Win32Helper.GetAsyncKeyState(Win32Helper.VK_RBUTTON);
            Win32Helper.GetAsyncKeyState(Win32Helper.VK_ESCAPE);
            _menu.Show(this, clientPt);
            if (_menu.IsHandleCreated)
                Win32Helper.SetForegroundWindow(_menu.Handle);
        }

        private void OnMenuDismissTick(object sender, EventArgs e)
        {
            if (!_menu.Visible)
            {
                _menuDismissTimer.Stop();
                return;
            }
            if ((Win32Helper.GetAsyncKeyState(Win32Helper.VK_ESCAPE) & 0x8001) != 0)
            {
                _menu.Close(ToolStripDropDownCloseReason.Keyboard);
                return;
            }
            if ((DateTime.UtcNow - _menuOpenedUtc).TotalMilliseconds < 150)
            {
                Win32Helper.GetAsyncKeyState(Win32Helper.VK_LBUTTON);
                Win32Helper.GetAsyncKeyState(Win32Helper.VK_RBUTTON);
                return;
            }
            bool clicked = ((Win32Helper.GetAsyncKeyState(Win32Helper.VK_LBUTTON) | Win32Helper.GetAsyncKeyState(Win32Helper.VK_RBUTTON)) & 0x8001) != 0;
            if (clicked && !_menu.Bounds.Contains(Cursor.Position))
            {
                _menu.Close(ToolStripDropDownCloseReason.AppClicked);
            }
        }

        private void SyncMenuChecks()
        {
            _miAlwaysOpen.Checked = (_config.DisplayMode == HistoryDisplayMode.AlwaysOpen);
            _miCollapsed.Checked = (_config.DisplayMode == HistoryDisplayMode.Collapsed);
            _miOff.Checked = (_config.DisplayMode == HistoryDisplayMode.Off);
            _miTransparent.Checked = (_config.BackdropStyle == OverlayBackdropStyle.Transparent);
            _miFrosted.Checked = (_config.BackdropStyle == OverlayBackdropStyle.FrostedGlass);
            _miSolid.Checked = (_config.BackdropStyle == OverlayBackdropStyle.Solid);
        }

        public void UpdateState(ModalityGroup mod, string badgeLabel, int primaryCount, int relatedCount, int allCount, bool isLoading, bool overlayOpen, bool dropdownOpen, string statusNote)
        {
            string badge = !string.IsNullOrEmpty(badgeLabel) ? badgeLabel : ModalityClassifier.GetShortBadge(mod);
            string nextLabel;
            if (isLoading)
            {
                nextLabel = "⏳ " + badge + "...";
            }
            else if (primaryCount > 0)
            {
                nextLabel = badge + ": " + primaryCount;
            }
            else if (relatedCount > 0)
            {
                nextLabel = badge + ": 0 (SA khác:" + relatedCount + ")";
            }
            else if (allCount > 0)
            {
                nextLabel = badge + ": 0 (All:" + allCount + ")";
            }
            else
            {
                nextLabel = (_config.DisplayMode == HistoryDisplayMode.Collapsed && string.IsNullOrEmpty(statusNote))
                    ? badge
                    : badge + ": 0";
            }

            if (_hasState &&
                _modality == mod &&
                _primaryCount == primaryCount &&
                _relatedCount == relatedCount &&
                _allCount == allCount &&
                _isLoading == isLoading &&
                _overlayOpen == overlayOpen &&
                _dropdownOpen == dropdownOpen &&
                _lastRenderedMode == _config.DisplayMode &&
                string.Equals(_labelText, nextLabel, StringComparison.Ordinal))
            {
                _tooltipHint = statusNote ?? "";
                return;
            }

            _modality = mod;
            _primaryCount = primaryCount;
            _relatedCount = relatedCount;
            _allCount = allCount;
            _isLoading = isLoading;
            _overlayOpen = overlayOpen;
            _dropdownOpen = dropdownOpen;
            _tooltipHint = statusNote ?? "";
            _labelText = nextLabel;
            _lastRenderedMode = _config.DisplayMode;
            _hasState = true;

            Invalidate();
        }

        public void ShowAt(Rectangle targetRect, IntPtr hisHwnd)
        {
            if (targetRect.Width <= 0 || targetRect.Height <= 0)
            {
                HideBar();
                return;
            }

            if (!IsHandleCreated)
                CreateHandle();

            bool sizeChanged = (Width != targetRect.Width || Height != targetRect.Height);
            Win32Helper.RECT curRc;
            Win32Helper.GetWindowRect(Handle, out curRc);
            bool nativeVis = Win32Helper.IsWindowVisible(Handle);
            bool aboveHis = (hisHwnd == IntPtr.Zero) || Win32Helper.IsWindowAbove(Handle, hisHwnd);

            if (!_showing || !nativeVis || !aboveHis ||
                curRc.Left != targetRect.X || curRc.Top != targetRect.Y ||
                curRc.Width != targetRect.Width || curRc.Height != targetRect.Height)
            {
                Win32Helper.SetWindowPos(
                    Handle,
                    Win32Helper.HWND_TOPMOST,
                    targetRect.X,
                    targetRect.Y,
                    targetRect.Width,
                    targetRect.Height,
                    Win32Helper.SWP_NOACTIVATE | Win32Helper.SWP_SHOWWINDOW);
                _showing = true;
                if (sizeChanged)
                    RecalcZones();
                Invalidate();
            }
        }

        public void HideBar()
        {
            if (_showing || (IsHandleCreated && Win32Helper.IsWindowVisible(Handle)))
            {
                Win32Helper.ShowWindow(Handle, Win32Helper.SW_HIDE);
                _showing = false;
                _hoverZone = 0;
                _pressedZone = 0;
            }
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            RecalcZones();
        }

        private void RecalcZones()
        {
            int arrowW = S(24);
            int modeW = S(56);
            int mainW = Math.Max(S(60), Width - arrowW - modeW);
            _mainRect = new Rectangle(0, 0, mainW, Height);
            _arrowRect = new Rectangle(mainW, 0, arrowW, Height);
            _modeRect = new Rectangle(mainW + arrowW, 0, Width - mainW - arrowW, Height);
        }

        private int HitZone(Point p)
        {
            if (_mainRect.Contains(p)) return 1;
            if (_arrowRect.Contains(p)) return 2;
            if (_modeRect.Contains(p)) return 3;
            return 0;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int z = HitZone(e.Location);
            if (z != _hoverZone)
            {
                _hoverZone = z;
                Invalidate();
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _hoverZone = 0;
            _pressedZone = 0;
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Right)
            {
                ShowContextMenuAt(new Point(e.X, Height));
                return;
            }
            if (e.Button == MouseButtons.Left)
            {
                _pressedZone = HitZone(e.Location);
                Invalidate();
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Left)
            {
                int z = HitZone(e.Location);
                int prev = _pressedZone;
                _pressedZone = 0;
                Invalidate();

                if (z != prev) return;
                if (z == 1)
                {
                    Action h = ToggleOverlayClicked;
                    if (h != null) h();
                }
                else if (z == 2)
                {
                    Action h = ToggleDropdownClicked;
                    if (h != null) h();
                }
                else if (z == 3)
                {
                    HistoryDisplayMode next = (_config.DisplayMode == HistoryDisplayMode.AlwaysOpen)
                        ? HistoryDisplayMode.Collapsed
                        : HistoryDisplayMode.AlwaysOpen;
                    RaiseMode(next);
                }
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            Color accent = (_primaryCount > 0)
                ? ModalityClassifier.GetBadgeColor(_modality)
                : Color.FromArgb(71, 85, 105);

            // Base white/slate background
            Color mainBg = _overlayOpen
                ? Color.FromArgb(224, 242, 254)
                : (_hoverZone == 1 ? Color.FromArgb(240, 249, 255) : Color.White);
            if (_pressedZone == 1) mainBg = Color.FromArgb(186, 230, 253);

            Color arrowBg = _dropdownOpen
                ? Color.FromArgb(224, 242, 254)
                : (_hoverZone == 2 ? Color.FromArgb(240, 249, 255) : Color.FromArgb(248, 250, 252));
            if (_pressedZone == 2) arrowBg = Color.FromArgb(186, 230, 253);

            Color modeBg = (_hoverZone == 3)
                ? Color.FromArgb(226, 232, 240)
                : Color.FromArgb(241, 245, 249);
            if (_pressedZone == 3) modeBg = Color.FromArgb(203, 213, 225);

            using (SolidBrush brMain = new SolidBrush(mainBg))
                g.FillRectangle(brMain, _mainRect);
            using (SolidBrush brArrow = new SolidBrush(arrowBg))
                g.FillRectangle(brArrow, _arrowRect);
            using (SolidBrush brMode = new SolidBrush(modeBg))
                g.FillRectangle(brMode, _modeRect);

            // Left accent stripe
            int stripeW = Math.Max(3, S(4));
            using (SolidBrush brStripe = new SolidBrush(_isLoading ? Color.FromArgb(245, 158, 11) : accent))
                g.FillRectangle(brStripe, 0, 0, stripeW, Height);

            // Text in main zone (native ClearType at monitor DPI)
            int padLeft = S(7);
            TextRenderer.DrawText(
                g,
                _labelText,
                Font,
                new Rectangle(padLeft, 0, Math.Max(10, _mainRect.Width - padLeft - S(2)), Height),
                Color.FromArgb(15, 23, 42),
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

            // Arrow glyph
            TextRenderer.DrawText(
                g,
                _dropdownOpen ? "▴" : "▾",
                Font,
                _arrowRect,
                Color.FromArgb(30, 64, 175),
                TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPrefix);

            // Mode indicator text
            string modeTxt = (_config.DisplayMode == HistoryDisplayMode.AlwaysOpen)
                ? "● Mở"
                : "◐ Đóng";
            Color modeColor = (_config.DisplayMode == HistoryDisplayMode.AlwaysOpen)
                ? Color.FromArgb(5, 150, 105)
                : Color.FromArgb(71, 85, 105);
            TextRenderer.DrawText(
                g,
                modeTxt,
                _modeFont,
                _modeRect,
                modeColor,
                TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPrefix);

            // Dividers & border
            int divPad = S(3);
            using (Pen divPen = new Pen(Color.FromArgb(203, 213, 225), 1f))
            {
                g.DrawLine(divPen, _arrowRect.Left, divPad, _arrowRect.Left, Height - divPad - 1);
                g.DrawLine(divPen, _modeRect.Left, divPad, _modeRect.Left, Height - divPad - 1);
            }
            using (Pen borderPen = new Pen(accent, Math.Max(1f, DpiScale * 0.65f)))
            {
                g.DrawRectangle(borderPen, 0, 0, Width - 1, Height - 1);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _menuDismissTimer.Stop();
                _menuDismissTimer.Dispose();
                _menu.Dispose();
                _modeFont.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
