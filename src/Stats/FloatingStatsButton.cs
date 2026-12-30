using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Threading;
using System.Windows.Forms;

namespace HisStats
{
    public class FloatingStatsButton : Form
    {
        private sealed class TrackerSnapshot
        {
            public bool ShouldShow;
            public Rectangle TargetRect;
            public IntPtr HisHwnd;
            public int HisPid;
        }

        private readonly StatsConfig _config;
        private readonly Form _dashboardForm;
        private readonly Func<bool> _isMasterEnabled;
        private readonly Func<int, bool> _isHotkeyBusyForPid;
        private readonly ManualResetEvent _stopEvent = new ManualResetEvent(false);
        private readonly AutoResetEvent _wakeEvent = new AutoResetEvent(false);
        private Thread _trackerThread;
        private volatile bool _disposed = false;
        private volatile bool _trackingActive = false;
        private volatile int _desiredWidth = 96;
        private int _forceRescan = 0;
        private int _uiApplyQueued = 0;
        private IntPtr _selfHwnd = IntPtr.Zero;
        private IntPtr _dashboardHwnd = IntPtr.Zero;
        private TrackerSnapshot _latestSnapshot = null;

        private bool _isHovered = false;
        private bool _isPressed = false;
        private bool _showing = false;
        private string _displayText = "Thống kê";
        private readonly ToolTip _toolTip;

        // Background tracker thread-only state
        private IntPtr _cachedHisHwnd = IntPtr.Zero;
        private int _cachedHisPid = 0;
        private IntPtr _cachedRadio4Hwnd = IntPtr.Zero;
        private IntPtr _cachedTabChuaHwnd = IntPtr.Zero;
        private DateTime _lastPidScanUtc = DateTime.MinValue;
        private IntPtr _lastTrackedHisHwnd = IntPtr.Zero;
        private int _lastTrackedHisPid = 0;

        // UI thread-only state
        private int _currentHisPid = 0;
        private IntPtr _currentHisHwnd = IntPtr.Zero;
        private Font _buttonFont;

        public event Action<IntPtr, int> StatsButtonClicked;

        public FloatingStatsButton(StatsConfig config, Form dashboardForm)
            : this(config, dashboardForm, null, null)
        {
        }

        public FloatingStatsButton(StatsConfig config, Form dashboardForm, Func<bool> isMasterEnabled, Func<int, bool> isHotkeyBusyForPid)
        {
            _config = config;
            _dashboardForm = dashboardForm;
            _isMasterEnabled = isMasterEnabled;
            _isHotkeyBusyForPid = isHotkeyBusyForPid;

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            DoubleBuffered = true;
            StartPosition = FormStartPosition.Manual;
            Size = new Size(96, 26);
            Cursor = Cursors.Hand;
            Text = "Thống kê";
            _buttonFont = new Font("Segoe UI", 9F, FontStyle.Bold);
            Font = _buttonFont;

            _toolTip = new ToolTip();
            _toolTip.ShowAlways = true;
            _toolTip.InitialDelay = 250;
            _toolTip.ReshowDelay = 100;
            _toolTip.AutoPopDelay = 12000;
            _toolTip.SetToolTip(this, "Bấm để mở bảng thống kê ca duyệt CĐHA (RIS00B0300302)");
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

        public void StartTracking()
        {
            if (_disposed) return;
            if (!IsHandleCreated) CreateHandle();
            _selfHwnd = Handle;
            _dashboardHwnd = (_dashboardForm != null && !_dashboardForm.IsDisposed && _dashboardForm.IsHandleCreated)
                ? _dashboardForm.Handle
                : IntPtr.Zero;

            _trackingActive = true;
            try { _stopEvent.Reset(); } catch { }

            if (_trackerThread == null || !_trackerThread.IsAlive)
            {
                _trackerThread = new Thread(TrackerLoop);
                _trackerThread.IsBackground = true;
                _trackerThread.Name = "HisStatsTrackerThread";
                try { _trackerThread.SetApartmentState(ApartmentState.STA); } catch { }
                _trackerThread.Start();
            }

            try { _wakeEvent.Set(); } catch { }
        }

        public void StopTracking()
        {
            _trackingActive = false;
            try { _stopEvent.Set(); } catch { }
            if (_trackerThread != null && _trackerThread.IsAlive && _trackerThread != Thread.CurrentThread)
            {
                try { _trackerThread.Join(400); } catch { }
            }
            _trackerThread = null;
            HideButton();
        }

        public void RefreshVisibilityNow()
        {
            if (!InvokeRequired && _dashboardForm != null && !_dashboardForm.IsDisposed && _dashboardForm.IsHandleCreated)
                _dashboardHwnd = _dashboardForm.Handle;
            Interlocked.Exchange(ref _forceRescan, 1);
            try { _wakeEvent.Set(); } catch { }
        }

        public void OnMasterEnabledChanged(bool enabled)
        {
            RefreshVisibilityNow();
        }

        public static int ComputeDesiredWidth(string text, Font font)
        {
            float dpiScale = HisQuickHistory.Win32Helper.GetSystemDpiScale();
            int minW = Math.Max(96, (int)Math.Round(96 * dpiScale));
            int maxW = Math.Max(196, (int)Math.Round(210 * dpiScale));
            if (string.IsNullOrWhiteSpace(text))
                return minW;
            Font measureFont = font ?? SystemFonts.DefaultFont;
            Size measured = TextRenderer.MeasureText(text.Trim(), measureFont);
            int width = measured.Width + (int)Math.Round(24 * dpiScale);
            if (width < minW) width = minW;
            if (width > maxW) width = maxW;
            return width;
        }

        public static Rectangle ComputeAnchorRect(Win32Helper.RECT hisRect, Win32Helper.RECT radio4Rect, Win32Helper.RECT tabChuaRect)
        {
            return ComputeAnchorRect(hisRect, radio4Rect, tabChuaRect, 96);
        }

        public static Rectangle ComputeAnchorRect(Win32Helper.RECT hisRect, Win32Helper.RECT radio4Rect, Win32Helper.RECT tabChuaRect, int desiredWidth)
        {
            float dpiScale = HisQuickHistory.Win32Helper.GetSystemDpiScale();
            int minW = Math.Max(96, (int)Math.Round(96 * dpiScale));
            int maxW = Math.Max(196, (int)Math.Round(210 * dpiScale));
            int width = Math.Max(minW, Math.Min(maxW, desiredWidth));
            int minH = Math.Max(25, (int)Math.Round(25 * dpiScale));
            int maxH = Math.Max(34, (int)Math.Round(34 * dpiScale));
            int height = Math.Max(minH, Math.Min(maxH, tabChuaRect.Height));
            int x = radio4Rect.Right + 14;
            int y = tabChuaRect.Top;

            if (hisRect.Width > 0 && x + width > hisRect.Right - 8)
                x = Math.Max(hisRect.Left + 8, hisRect.Right - width - 8);

            return new Rectangle(x, y, width, height);
        }

        public void UpdateStatsBadge(string displayText, string tooltipText)
        {
            string nextText = string.IsNullOrWhiteSpace(displayText) ? "Thống kê" : displayText.Trim();
            _displayText = nextText;
            _desiredWidth = ComputeDesiredWidth(_displayText, Font);
            _toolTip.SetToolTip(this, string.IsNullOrEmpty(tooltipText) ? "Bấm để mở bảng thống kê ca duyệt" : tooltipText);
            Invalidate();
            if (_showing)
                RefreshVisibilityNow();
        }

        private void TrackerLoop()
        {
            WaitHandle[] waits = new WaitHandle[] { _stopEvent, _wakeEvent };
            while (!_disposed && _trackingActive)
            {
                TrackerSnapshot snap;
                try
                {
                    snap = EvaluateTrackerTick();
                }
                catch
                {
                    snap = new TrackerSnapshot { ShouldShow = false };
                }

                if (snap != null)
                    QueueSnapshotToUi(snap);

                int signaled;
                try
                {
                    signaled = WaitHandle.WaitAny(waits, 180);
                }
                catch
                {
                    break;
                }
                if (signaled == 0)
                    break;
            }
        }

        private void QueueSnapshotToUi(TrackerSnapshot snap)
        {
            if (_disposed || !_trackingActive) return;
            Interlocked.Exchange(ref _latestSnapshot, snap);
            if (Interlocked.CompareExchange(ref _uiApplyQueued, 1, 0) != 0)
                return;

            try
            {
                if (!IsDisposed && IsHandleCreated)
                {
                    BeginInvoke(new Action(ApplyTrackerSnapshotOnUi));
                }
                else
                {
                    Interlocked.Exchange(ref _uiApplyQueued, 0);
                }
            }
            catch
            {
                Interlocked.Exchange(ref _uiApplyQueued, 0);
            }
        }

        private TrackerSnapshot EvaluateTrackerTick()
        {
            if (!_config.ShowFloatingButton)
                return new TrackerSnapshot { ShouldShow = false };
            if (_isMasterEnabled != null && !_isMasterEnabled())
                return new TrackerSnapshot { ShouldShow = false };

            IntPtr fg = Win32Helper.GetForegroundWindow();
            if (fg == IntPtr.Zero)
                return new TrackerSnapshot { ShouldShow = false };

            int fgPid = Win32Helper.GetWindowPid(fg);
            IntPtr selfHwnd = _selfHwnd;
            bool fgIsSelfButton = (selfHwnd != IntPtr.Zero && fg == selfHwnd);
            bool fgIsHis = Win32Helper.IsHisProcess(fgPid);

            if (!fgIsHis && !fgIsSelfButton)
                return new TrackerSnapshot { ShouldShow = false };

            IntPtr hisHwnd = IntPtr.Zero;
            int hisPid = 0;

            if (fgIsHis)
            {
                hisHwnd = Win32Helper.GetAncestor(fg, Win32Helper.GA_ROOT);
                if (hisHwnd == IntPtr.Zero) hisHwnd = fg;
                hisPid = fgPid;
            }
            else
            {
                hisHwnd = _lastTrackedHisHwnd;
                hisPid = _lastTrackedHisPid;
            }

            if (hisHwnd == IntPtr.Zero || !Win32Helper.IsWindow(hisHwnd) || Win32Helper.IsIconic(hisHwnd))
                return new TrackerSnapshot { ShouldShow = false };

            if (Interlocked.Exchange(ref _forceRescan, 0) != 0)
                _lastPidScanUtc = DateTime.MinValue;

            // Refresh cached RIS03 anchor handles only when window changed or cached handles became invalid/hidden
            bool needFullScan =
                hisHwnd != _cachedHisHwnd ||
                hisPid != _cachedHisPid ||
                _cachedRadio4Hwnd == IntPtr.Zero ||
                _cachedTabChuaHwnd == IntPtr.Zero ||
                !Win32Helper.IsWindow(_cachedRadio4Hwnd) ||
                !Win32Helper.IsWindow(_cachedTabChuaHwnd) ||
                !Win32Helper.IsWindowVisible(_cachedRadio4Hwnd) ||
                !Win32Helper.IsWindowVisible(_cachedTabChuaHwnd) ||
                Win32Helper.GetAncestor(_cachedRadio4Hwnd, Win32Helper.GA_ROOT) != hisHwnd;

            if (needFullScan)
            {
                if (_isHotkeyBusyForPid != null && _isHotkeyBusyForPid(hisPid))
                    return null;
                if ((DateTime.UtcNow - _lastPidScanUtc).TotalMilliseconds < 200 && hisHwnd == _cachedHisHwnd)
                    return null;

                _lastPidScanUtc = DateTime.UtcNow;

                IntPtr r4Hwnd, tcHwnd;
                Win32Helper.RECT r4Rc, tcRc;
                if (HisReportRunner.TryFindRis03Anchor(hisHwnd, hisPid, out r4Hwnd, out tcHwnd, out r4Rc, out tcRc))
                {
                    _cachedHisHwnd = hisHwnd;
                    _cachedHisPid = hisPid;
                    _cachedRadio4Hwnd = r4Hwnd;
                    _cachedTabChuaHwnd = tcHwnd;
                }
                else
                {
                    _cachedHisHwnd = hisHwnd;
                    _cachedHisPid = hisPid;
                    _cachedRadio4Hwnd = IntPtr.Zero;
                    _cachedTabChuaHwnd = IntPtr.Zero;
                    return new TrackerSnapshot { ShouldShow = false };
                }
            }

            Win32Helper.RECT hisRect, radio4Rect, tabChuaRect;
            if (!Win32Helper.GetWindowRect(hisHwnd, out hisRect) ||
                !Win32Helper.GetWindowRect(_cachedRadio4Hwnd, out radio4Rect) ||
                !Win32Helper.GetWindowRect(_cachedTabChuaHwnd, out tabChuaRect))
            {
                return new TrackerSnapshot { ShouldShow = false };
            }

            Rectangle target = ComputeAnchorRect(hisRect, radio4Rect, tabChuaRect, _desiredWidth);

            // Do not show if our dashboard window is currently covering that spot AND sitting ABOVE eHospital in Z-order
            IntPtr dashHwnd = _dashboardHwnd;
            if (dashHwnd != IntPtr.Zero &&
                Win32Helper.IsWindow(dashHwnd) &&
                Win32Helper.IsWindowVisible(dashHwnd) &&
                !Win32Helper.IsIconic(dashHwnd) &&
                Win32Helper.IsWindowAbove(dashHwnd, hisHwnd))
            {
                Win32Helper.RECT dashRc;
                if (Win32Helper.GetWindowRect(dashHwnd, out dashRc))
                {
                    int cx = target.Left + target.Width / 2;
                    int cy = target.Top + target.Height / 2;
                    if (cx >= dashRc.Left && cx <= dashRc.Right && cy >= dashRc.Top && cy <= dashRc.Bottom)
                        return new TrackerSnapshot { ShouldShow = false };
                }
            }

            _lastTrackedHisHwnd = hisHwnd;
            _lastTrackedHisPid = hisPid;

            return new TrackerSnapshot
            {
                ShouldShow = true,
                TargetRect = target,
                HisHwnd = hisHwnd,
                HisPid = hisPid
            };
        }

        private void ApplyTrackerSnapshotOnUi()
        {
            Interlocked.Exchange(ref _uiApplyQueued, 0);
            if (_disposed || IsDisposed || !IsHandleCreated) return;

            _selfHwnd = Handle;
            _dashboardHwnd = (_dashboardForm != null && !_dashboardForm.IsDisposed && _dashboardForm.IsHandleCreated)
                ? _dashboardForm.Handle
                : IntPtr.Zero;

            TrackerSnapshot snap = Interlocked.Exchange(ref _latestSnapshot, null);
            if (snap == null || !snap.ShouldShow || !_trackingActive)
            {
                HideButton();
                return;
            }

            _currentHisHwnd = snap.HisHwnd;
            _currentHisPid = snap.HisPid;

            Rectangle target = snap.TargetRect;
            Win32Helper.RECT curRc;
            Win32Helper.GetWindowRect(Handle, out curRc);
            bool nativeVis = Win32Helper.IsWindowVisible(Handle);
            bool aboveHis = Win32Helper.IsWindowAbove(Handle, snap.HisHwnd);

            if (!_showing || !nativeVis || !aboveHis ||
                curRc.Left != target.X || curRc.Top != target.Y ||
                curRc.Width != target.Width || curRc.Height != target.Height)
            {
                Win32Helper.SetWindowPos(
                    Handle,
                    Win32Helper.HWND_TOPMOST,
                    target.X,
                    target.Y,
                    target.Width,
                    target.Height,
                    Win32Helper.SWP_NOACTIVATE | Win32Helper.SWP_SHOWWINDOW);
                _showing = true;
                Invalidate();
            }
        }

        private void HideButton()
        {
            if (_showing || (IsHandleCreated && Win32Helper.IsWindowVisible(Handle)))
            {
                Win32Helper.ShowWindow(Handle, Win32Helper.SW_HIDE);
                _showing = false;
            }
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            _isHovered = true;
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _isHovered = false;
            _isPressed = false;
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left)
            {
                _isPressed = true;
                Invalidate();
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Left && _isPressed)
            {
                _isPressed = false;
                Invalidate();
                Action<IntPtr, int> handler = StatsButtonClicked;
                if (handler != null)
                    handler(_currentHisHwnd, _currentHisPid);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            Color bg = _isPressed
                ? Color.FromArgb(7, 89, 133)
                : (_isHovered ? Color.FromArgb(3, 105, 161) : Color.FromArgb(2, 132, 199));

            using (SolidBrush br = new SolidBrush(bg))
            {
                g.FillRectangle(br, 0, 0, Width, Height);
            }
            using (Pen pen = new Pen(Color.FromArgb(3, 105, 161), 1f))
            {
                g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
            }

            TextRenderer.DrawText(
                g,
                _displayText,
                Font,
                new Rectangle(0, 0, Width, Height),
                Color.White,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _disposed = true;
                _trackingActive = false;
                try { _stopEvent.Set(); } catch { }
                if (_trackerThread != null && _trackerThread.IsAlive && _trackerThread != Thread.CurrentThread)
                {
                    try { _trackerThread.Join(400); } catch { }
                }
                _trackerThread = null;
                try { _stopEvent.Dispose(); } catch { }
                try { _wakeEvent.Dispose(); } catch { }
                _toolTip.Dispose();
                if (_buttonFont != null) { _buttonFont.Dispose(); _buttonFont = null; }
            }
            base.Dispose(disposing);
        }
    }
}
