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
            public float EffectiveScale;
            public Win32Helper.RECT TabChuaRect;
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
        private readonly ContextMenuStrip _menu;
        private readonly ToolStripMenuItem _miMove;
        private readonly ToolStripMenuItem _miResetPos;
        private readonly System.Windows.Forms.Timer _menuDismissTimer;
        private readonly System.Windows.Forms.Timer _editWatchTimer;
        private DateTime _menuOpenedUtc = DateTime.MinValue;
        private volatile bool _menuOpen = false;
        private volatile bool _moveMode = false;
        private volatile bool _isDragging = false;
        private Point _dragStartMouse;
        private Rectangle _dragStartBounds;
        private Rectangle _preEditBounds;
        private Win32Helper.RECT _lastTabChuaRect;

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
        private float _currentScale = 1f;
        private float _cachedFontPx = 0f;
        private Font _buttonFont;

        public event Action<IntPtr, int> StatsButtonClicked;

        public bool IsInteracting { get { return _moveMode || _isDragging || _menuOpen; } }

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
            _currentScale = HisQuickHistory.Win32Helper.GetSystemDpiScale();
            EnsureButtonFont(12f * _currentScale);

            _toolTip = new ToolTip();
            _toolTip.ShowAlways = true;
            _toolTip.InitialDelay = 250;
            _toolTip.ReshowDelay = 100;
            _toolTip.AutoPopDelay = 12000;
            _toolTip.SetToolTip(this, "Bấm để mở bảng thống kê ca duyệt CĐHA (RIS00B0300302)\nChuột phải để di chuyển vị trí nút.");

            _menu = new ContextMenuStrip();
            _menu.Font = new Font("Segoe UI", 9F, FontStyle.Regular);
            _miMove = new ToolStripMenuItem("→ Di chuyển vị trí nút Thống kê");
            _miMove.Click += delegate { BeginMoveMode(); };
            _miResetPos = new ToolStripMenuItem("↺ Đặt lại vị trí mặc định");
            _miResetPos.Click += delegate { ResetCustomPosition(); };
            _menu.Items.Add(_miMove);
            _menu.Items.Add(_miResetPos);

            _menuDismissTimer = new System.Windows.Forms.Timer();
            _menuDismissTimer.Interval = 40;
            _menuDismissTimer.Tick += OnMenuDismissTick;

            _editWatchTimer = new System.Windows.Forms.Timer();
            _editWatchTimer.Interval = 40;
            _editWatchTimer.Tick += OnEditWatchTick;

            _menu.Opened += delegate
            {
                _menuOpen = true;
                _menuOpenedUtc = DateTime.UtcNow;
                HisQuickHistory.Win32Helper.GetAsyncKeyState(HisQuickHistory.Win32Helper.VK_LBUTTON);
                HisQuickHistory.Win32Helper.GetAsyncKeyState(HisQuickHistory.Win32Helper.VK_RBUTTON);
                HisQuickHistory.Win32Helper.GetAsyncKeyState(HisQuickHistory.Win32Helper.VK_ESCAPE);
                _menuDismissTimer.Start();
            };
            _menu.Closed += delegate
            {
                _menuOpen = false;
                _menuDismissTimer.Stop();
            };
        }

        private void EnsureButtonFont(float targetPx)
        {
            float px = Math.Max(10f, Math.Min(28f, (float)Math.Round(targetPx)));
            if (_buttonFont != null && Math.Abs(_cachedFontPx - px) < 0.5f)
                return;
            Font old = _buttonFont;
            _buttonFont = new Font("Segoe UI", px, FontStyle.Bold, GraphicsUnit.Pixel);
            _cachedFontPx = px;
            Font = _buttonFont;
            if (old != null)
            {
                try { old.Dispose(); } catch { }
            }
        }

        private void ShowContextMenuAt(Point clientPt)
        {
            _miMove.Checked = _moveMode;
            _miResetPos.Enabled = (_config != null && _config.HasCustomButtonPosition);
            HisQuickHistory.Win32Helper.GetAsyncKeyState(HisQuickHistory.Win32Helper.VK_LBUTTON);
            HisQuickHistory.Win32Helper.GetAsyncKeyState(HisQuickHistory.Win32Helper.VK_RBUTTON);
            HisQuickHistory.Win32Helper.GetAsyncKeyState(HisQuickHistory.Win32Helper.VK_ESCAPE);
            _menu.Show(this, clientPt);
            if (_menu.IsHandleCreated)
                Win32Helper.SetForegroundWindow(_menu.Handle);
        }

        private void OnMenuDismissTick(object sender, EventArgs e)
        {
            if (!_menu.Visible)
            {
                _menuDismissTimer.Stop();
                _menuOpen = false;
                return;
            }
            if ((HisQuickHistory.Win32Helper.GetAsyncKeyState(HisQuickHistory.Win32Helper.VK_ESCAPE) & 0x8001) != 0)
            {
                _menu.Close(ToolStripDropDownCloseReason.Keyboard);
                return;
            }
            if ((DateTime.UtcNow - _menuOpenedUtc).TotalMilliseconds < 150)
            {
                HisQuickHistory.Win32Helper.GetAsyncKeyState(HisQuickHistory.Win32Helper.VK_LBUTTON);
                HisQuickHistory.Win32Helper.GetAsyncKeyState(HisQuickHistory.Win32Helper.VK_RBUTTON);
                return;
            }
            bool clicked = ((HisQuickHistory.Win32Helper.GetAsyncKeyState(HisQuickHistory.Win32Helper.VK_LBUTTON) |
                             HisQuickHistory.Win32Helper.GetAsyncKeyState(HisQuickHistory.Win32Helper.VK_RBUTTON)) & 0x8001) != 0;
            if (clicked && !_menu.Bounds.Contains(Cursor.Position))
            {
                _menu.Close(ToolStripDropDownCloseReason.AppClicked);
            }
        }

        private void BeginMoveMode()
        {
            _preEditBounds = Bounds;
            _moveMode = true;
            _isDragging = false;
            _isPressed = false;
            Cursor = Cursors.SizeAll;
            HisQuickHistory.Win32Helper.GetAsyncKeyState(HisQuickHistory.Win32Helper.VK_ESCAPE);
            _editWatchTimer.Start();
            Invalidate();
        }

        private void CancelMoveMode()
        {
            if (!_moveMode && !_isDragging) return;
            Capture = false;
            _isDragging = false;
            _moveMode = false;
            _editWatchTimer.Stop();
            Cursor = Cursors.Hand;
            if (IsHandleCreated && _preEditBounds.Width > 0 && _preEditBounds.Height > 0)
            {
                Win32Helper.SetWindowPos(
                    Handle,
                    Win32Helper.HWND_TOPMOST,
                    _preEditBounds.X,
                    _preEditBounds.Y,
                    _preEditBounds.Width,
                    _preEditBounds.Height,
                    Win32Helper.SWP_NOACTIVATE);
            }
            Invalidate();
            RefreshVisibilityNow();
        }

        private void ResetCustomPosition()
        {
            CancelMoveMode();
            if (_config != null)
            {
                _config.ResetCustomButtonPosition();
                _config.Save();
            }
            RefreshVisibilityNow();
        }

        private void OnEditWatchTick(object sender, EventArgs e)
        {
            if (!_moveMode)
            {
                _editWatchTimer.Stop();
                return;
            }
            if ((HisQuickHistory.Win32Helper.GetAsyncKeyState(HisQuickHistory.Win32Helper.VK_ESCAPE) & 0x8001) != 0)
            {
                CancelMoveMode();
                return;
            }
            if (!_isDragging &&
                (HisQuickHistory.Win32Helper.GetAsyncKeyState(HisQuickHistory.Win32Helper.VK_RBUTTON) & 0x8001) != 0 &&
                !Bounds.Contains(Cursor.Position))
            {
                CancelMoveMode();
            }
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
            return ComputeDesiredWidth(text, font, HisQuickHistory.Win32Helper.GetSystemDpiScale());
        }

        public static int ComputeDesiredWidth(string text, Font font, float dpiScale)
        {
            float scale = (dpiScale >= 0.75f && dpiScale <= 4f) ? dpiScale : 1f;
            int minW = Math.Max(78, (int)Math.Round(90 * scale));
            int maxW = Math.Max(160, (int)Math.Round(210 * scale));
            if (string.IsNullOrWhiteSpace(text))
                return minW;

            Size measured;
            if (font != null)
            {
                measured = TextRenderer.MeasureText(text.Trim(), font);
            }
            else
            {
                float px = Math.Max(10f, Math.Min(28f, (float)Math.Round(12f * scale)));
                using (Font tmpFont = new Font("Segoe UI", px, FontStyle.Bold, GraphicsUnit.Pixel))
                {
                    measured = TextRenderer.MeasureText(text.Trim(), tmpFont);
                }
            }

            int width = measured.Width + (int)Math.Round(22 * scale);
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
            return ComputeAnchorRect(
                hisRect,
                radio4Rect,
                tabChuaRect,
                new Win32Helper.RECT(),
                desiredWidth,
                HisQuickHistory.Win32Helper.GetSystemDpiScale(),
                Rectangle.Empty,
                null);
        }

        public static Rectangle ComputeAnchorRect(
            Win32Helper.RECT hisRect,
            Win32Helper.RECT radio4Rect,
            Win32Helper.RECT tabChuaRect,
            Win32Helper.RECT radioListRect,
            int desiredWidth,
            float monitorDpiScale,
            Rectangle workArea,
            StatsConfig cfg)
        {
            float baseScale = (monitorDpiScale >= 0.75f && monitorDpiScale <= 4f) ? monitorDpiScale : 1f;
            float effectiveScale = baseScale;
            if (tabChuaRect.Height >= 16 && tabChuaRect.Height <= 100)
            {
                float ctrlScale = tabChuaRect.Height / 25f;
                if (ctrlScale >= 0.75f && ctrlScale <= 3.5f)
                    effectiveScale = ctrlScale;
            }

            int minW = Math.Max(76, (int)Math.Round(90 * effectiveScale));
            int maxW = Math.Max(160, (int)Math.Round(210 * effectiveScale));
            int width = Math.Max(minW, Math.Min(maxW, desiredWidth));

            int minH = Math.Max(18, (int)Math.Round(18 * effectiveScale));
            int maxH = Math.Max(28, (int)Math.Round(48 * effectiveScale));
            int height = Math.Max(minH, Math.Min(maxH, tabChuaRect.Height));

            int minRadioRight = radio4Rect.Left + (int)Math.Round(74 * effectiveScale);
            int anchorRight = Math.Max(radio4Rect.Right, minRadioRight);
            if (radioListRect.Width > radio4Rect.Width &&
                radioListRect.Right > anchorRight &&
                (radioListRect.Right - radio4Rect.Right) <= (int)Math.Round(95 * effectiveScale))
            {
                anchorRight = Math.Max(anchorRight, radioListRect.Right);
            }

            int gap = Math.Max(8, (int)Math.Round(10 * effectiveScale));
            int x = anchorRight + gap;
            int y = tabChuaRect.Top;

            if (cfg != null && cfg.HasCustomButtonPosition)
            {
                x = tabChuaRect.Right + (int)Math.Round(cfg.ButtonOffsetX * effectiveScale);
                y = tabChuaRect.Top + (int)Math.Round(cfg.ButtonOffsetY * effectiveScale);
            }

            Rectangle clamp = Rectangle.Empty;
            if (hisRect.Width > 0 && hisRect.Height > 0)
            {
                clamp = new Rectangle(hisRect.Left, hisRect.Top, hisRect.Width, hisRect.Height);
                if (workArea.Width > 0 && workArea.Height > 0)
                {
                    Rectangle inter = Rectangle.Intersect(clamp, workArea);
                    if (inter.Width >= width + 16 && inter.Height >= height + 8)
                        clamp = inter;
                }
            }
            else if (workArea.Width > 0 && workArea.Height > 0)
            {
                clamp = workArea;
            }

            if (clamp.Width > 0 && clamp.Height > 0)
            {
                int maxX = Math.Max(clamp.Left + 4, clamp.Right - width - 4);
                int minX = clamp.Left + 4;
                if (x > maxX) x = maxX;
                if (x < minX) x = minX;

                int maxY = Math.Max(clamp.Top + 2, clamp.Bottom - height - 2);
                int minY = clamp.Top + 2;
                if (y > maxY) y = maxY;
                if (y < minY) y = minY;
            }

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
            bool fgIsSelfButton = (selfHwnd != IntPtr.Zero && fg == selfHwnd) || _menuOpen || _moveMode || _isDragging;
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

            Win32Helper.RECT radioListRect = new Win32Helper.RECT();
            IntPtr radioParent = Win32Helper.GetParent(_cachedRadio4Hwnd);
            if (radioParent != IntPtr.Zero && Win32Helper.IsWindow(radioParent))
                Win32Helper.GetWindowRect(radioParent, out radioListRect);

            float hisScale = HisQuickHistory.Win32Helper.GetDpiScaleForWindow(hisHwnd);
            float effectiveScale = hisScale;
            if (tabChuaRect.Height >= 16 && tabChuaRect.Height <= 100)
            {
                float cs = tabChuaRect.Height / 25f;
                if (cs >= 0.75f && cs <= 3.5f) effectiveScale = cs;
            }

            int scaledW = ComputeDesiredWidth(_displayText, null, effectiveScale);
            Rectangle hisBounds = new Rectangle(hisRect.Left, hisRect.Top, hisRect.Width, hisRect.Height);
            Rectangle workArea = (hisBounds.Width > 0 && hisBounds.Height > 0)
                ? Screen.FromRectangle(hisBounds).WorkingArea
                : Rectangle.Empty;

            Rectangle target = ComputeAnchorRect(hisRect, radio4Rect, tabChuaRect, radioListRect, scaledW, hisScale, workArea, _config);

            // Do not show if our dashboard window is currently covering that spot AND sitting ABOVE eHospital in Z-order
            IntPtr dashHwnd = _dashboardHwnd;
            if (!(_menuOpen || _moveMode || _isDragging) &&
                dashHwnd != IntPtr.Zero &&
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
                HisPid = hisPid,
                EffectiveScale = effectiveScale,
                TabChuaRect = tabChuaRect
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

            if (_menuOpen || _moveMode || _isDragging)
                return;

            TrackerSnapshot snap = Interlocked.Exchange(ref _latestSnapshot, null);
            if (snap == null || !snap.ShouldShow || !_trackingActive)
            {
                HideButton();
                return;
            }

            _currentHisHwnd = snap.HisHwnd;
            _currentHisPid = snap.HisPid;
            _currentScale = (snap.EffectiveScale >= 0.75f && snap.EffectiveScale <= 4f) ? snap.EffectiveScale : _currentScale;
            _lastTabChuaRect = snap.TabChuaRect;

            Rectangle target = snap.TargetRect;
            float fontPx = Math.Max(10f, Math.Min(target.Height * 0.50f, 12f * _currentScale));
            EnsureButtonFont(fontPx);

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
            if (_menuOpen || _moveMode || _isDragging) return;
            if (_showing || (IsHandleCreated && Win32Helper.IsWindowVisible(Handle)))
            {
                Win32Helper.ShowWindow(Handle, Win32Helper.SW_HIDE);
                _showing = false;
            }
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (!Capture && _isDragging)
                CancelMoveMode();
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
            if (!_isDragging)
            {
                _isHovered = false;
                _isPressed = false;
                Invalidate();
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Right)
            {
                if (_moveMode)
                {
                    CancelMoveMode();
                    return;
                }
                ShowContextMenuAt(new Point(e.X, Height));
                return;
            }
            if (e.Button == MouseButtons.Left)
            {
                if (_moveMode)
                {
                    _isDragging = true;
                    _dragStartMouse = Cursor.Position;
                    _dragStartBounds = Bounds;
                    Capture = true;
                    return;
                }
                _isPressed = true;
                Invalidate();
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_moveMode && _isDragging)
            {
                Point cur = Cursor.Position;
                int nx = _dragStartBounds.X + (cur.X - _dragStartMouse.X);
                int ny = _dragStartBounds.Y + (cur.Y - _dragStartMouse.Y);
                Rectangle wa = Screen.FromPoint(cur).WorkingArea;
                nx = Math.Max(wa.Left + 2, Math.Min(wa.Right - Width - 2, nx));
                ny = Math.Max(wa.Top + 2, Math.Min(wa.Bottom - Height - 2, ny));
                Win32Helper.SetWindowPos(Handle, Win32Helper.HWND_TOPMOST, nx, ny, Width, Height, Win32Helper.SWP_NOACTIVATE | Win32Helper.SWP_NOSIZE);
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Left)
            {
                if (_moveMode && _isDragging)
                {
                    Capture = false;
                    _isDragging = false;
                    _moveMode = false;
                    _editWatchTimer.Stop();
                    Cursor = Cursors.Hand;
                    if (_config != null && _lastTabChuaRect.Height > 0)
                    {
                        float sc = (_currentScale >= 0.75f && _currentScale <= 4f) ? _currentScale : 1f;
                        _config.HasCustomButtonPosition = true;
                        _config.ButtonOffsetX = (int)Math.Round((Bounds.Left - _lastTabChuaRect.Right) / sc);
                        _config.ButtonOffsetY = (int)Math.Round((Bounds.Top - _lastTabChuaRect.Top) / sc);
                        _config.ClampValues();
                        _config.Save();
                    }
                    Invalidate();
                    RefreshVisibilityNow();
                    return;
                }
                if (_isPressed)
                {
                    _isPressed = false;
                    Invalidate();
                    Action<IntPtr, int> handler = StatsButtonClicked;
                    if (handler != null)
                        handler(_currentHisHwnd, _currentHisPid);
                }
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            float fontPx = Math.Max(10f, Math.Min(Height * 0.50f, 12f * _currentScale));
            EnsureButtonFont(fontPx);

            Color bg;
            Color border;
            Color fg;
            string label;
            if (_moveMode)
            {
                bg = Color.FromArgb(254, 243, 199);
                border = Color.FromArgb(217, 119, 6);
                fg = Color.FromArgb(146, 64, 14);
                label = "→ Kéo để chuyển";
            }
            else
            {
                bg = _isPressed
                    ? Color.FromArgb(7, 89, 133)
                    : (_isHovered ? Color.FromArgb(3, 105, 161) : Color.FromArgb(2, 132, 199));
                border = Color.FromArgb(3, 105, 161);
                fg = Color.White;
                label = _displayText;
            }

            using (SolidBrush br = new SolidBrush(bg))
            {
                g.FillRectangle(br, 0, 0, Width, Height);
            }
            using (Pen pen = new Pen(border, _moveMode ? 2f : 1f))
            {
                g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
            }

            TextRenderer.DrawText(
                g,
                label,
                _buttonFont,
                new Rectangle(2, 0, Math.Max(10, Width - 4), Height),
                fg,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _disposed = true;
                _trackingActive = false;
                try { _menuDismissTimer.Stop(); _menuDismissTimer.Dispose(); } catch { }
                try { _editWatchTimer.Stop(); _editWatchTimer.Dispose(); } catch { }
                try { _menu.Dispose(); } catch { }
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
