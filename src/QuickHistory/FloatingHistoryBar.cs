using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace HisQuickHistory
{
    public enum FloatingEditMode
    {
        None = 0,
        Move = 1,
        ResizeWidth = 2
    }

    public class FloatingHistoryBar : Form
    {
        private readonly HistoryConfig _config;
        private readonly ContextMenuStrip _menu;
        private readonly System.Windows.Forms.Timer _menuDismissTimer;
        private readonly System.Windows.Forms.Timer _editWatchTimer;
        private DateTime _menuOpenedUtc = DateTime.MinValue;
        private DateTime _editStartedUtc = DateTime.MinValue;
        private readonly ToolStripMenuItem _miAlwaysOpen;
        private readonly ToolStripMenuItem _miCollapsed;
        private readonly ToolStripMenuItem _miOff;
        private readonly ToolStripMenuItem _miMove;
        private readonly ToolStripMenuItem _miResizeWidth;
        private readonly ToolStripMenuItem _miResetLayout;
        private readonly ToolStripMenuItem _miTransparent;
        private readonly ToolStripMenuItem _miFrosted;
        private readonly ToolStripMenuItem _miSolid;

        private string _labelText = "";
        private string _tooltipHint = "";
        private ModalityGroup _modality = ModalityGroup.SieuAmKhac;
        private int _primaryCount = 0;
        private int _relatedCount = 0;
        private int _allCount = 0;
        private float _targetScale = 1f;
        private float _cachedFontScale = 0f;
        private Font _mainPxFont;
        private Font _modePxFont;
        private Font _editHintFont;
        private bool _isLoading = false;
        private bool _overlayOpen = false;
        private bool _dropdownOpen = false;
        private int _hoverZone = 0; // 0=none, 1=main, 2=arrow, 3=mode
        private int _pressedZone = 0;
        private bool _showing = false;
        private bool _hasState = false;
        private HistoryDisplayMode _lastRenderedMode = HistoryDisplayMode.Off;

        // Interactive move/resize state
        private volatile FloatingEditMode _editMode = FloatingEditMode.None;
        private volatile bool _isDragging = false;
        private bool _dragMoved = false;
        private int _resizeEdge = 0; // -1 = left, 1 = right
        private Point _dragStartMouse;
        private Rectangle _dragStartBounds;
        private Rectangle _preEditBounds;

        private Rectangle _mainRect;
        private Rectangle _arrowRect;
        private Rectangle _modeRect;

        public event Action ToggleOverlayClicked;
        public event Action ToggleDropdownClicked;
        public event Action RefreshRequested;
        public event Action OpenSettingsRequested;
        public event Action MenuVisibilityChanged;
        public event Action EditStateChanged;
        public event Action<Rectangle, bool, bool> LayoutCommitted;
        public event Action ResetLayoutRequested;
        public event Action ResizeOverlayWidthRequested;
        public event Action<HistoryDisplayMode> DisplayModeSelected;
        public event Action<OverlayBackdropStyle> BackdropStyleSelected;

        public FloatingEditMode EditMode { get { return _editMode; } }
        public bool IsInteracting { get { return _editMode != FloatingEditMode.None || _isDragging; } }
        public bool IsOverlayResizing { get; set; }

        private float DpiScale
        {
            get
            {
                if (_targetScale >= 0.75f && _targetScale <= 4f)
                    return _targetScale;
                return (IsHandleCreated ? Win32Helper.GetDpiScaleForWindow(Handle) : Win32Helper.GetSystemDpiScale());
            }
        }

        private int S(int px)
        {
            return (int)Math.Round(px * DpiScale);
        }

        private void EnsureScaleFonts(float scale)
        {
            float sc = (scale >= 0.75f && scale <= 4f) ? scale : 1f;
            if (_mainPxFont != null && Math.Abs(_cachedFontScale - sc) <= 0.02f)
                return;
            Font oldMain = _mainPxFont;
            Font oldMode = _modePxFont;
            Font oldHint = _editHintFont;
            float mainPx = Math.Max(10f, (float)Math.Round(11.3f * sc));
            float modePx = Math.Max(9f, (float)Math.Round(10.3f * sc));
            float hintPx = Math.Max(9.5f, (float)Math.Round(10.5f * sc));
            _mainPxFont = new Font("Segoe UI", mainPx, FontStyle.Bold, GraphicsUnit.Pixel);
            _modePxFont = new Font("Segoe UI", modePx, FontStyle.Bold, GraphicsUnit.Pixel);
            _editHintFont = new Font("Segoe UI", hintPx, FontStyle.Bold, GraphicsUnit.Pixel);
            _cachedFontScale = sc;
            Font = _mainPxFont;
            if (oldMain != null) try { oldMain.Dispose(); } catch { }
            if (oldMode != null) try { oldMode.Dispose(); } catch { }
            if (oldHint != null) try { oldHint.Dispose(); } catch { }
        }

        public FloatingHistoryBar(HistoryConfig config)
        {
            _config = config;
            _targetScale = Win32Helper.GetSystemDpiScale();
            EnsureScaleFonts(_targetScale);

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            DoubleBuffered = true;
            StartPosition = FormStartPosition.Manual;
            Size = new Size(S(186), S(25));
            Cursor = Cursors.Hand;
            BackColor = Color.FromArgb(241, 245, 249);

            _menu = new ContextMenuStrip();
            _menu.Font = new Font("Segoe UI", 9F, FontStyle.Regular);
            _menuDismissTimer = new System.Windows.Forms.Timer();
            _menuDismissTimer.Interval = 40;
            _menuDismissTimer.Tick += OnMenuDismissTick;

            _editWatchTimer = new System.Windows.Forms.Timer();
            _editWatchTimer.Interval = 40;
            _editWatchTimer.Tick += OnEditWatchTick;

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

            _miMove = new ToolStripMenuItem("→ Di chuyển vị trí");
            _miMove.Click += delegate { BeginMoveMode(); };
            _miResizeWidth = new ToolStripMenuItem("↔ Điều chỉnh độ rộng ô kết luận");
            _miResizeWidth.Click += delegate
            {
                CloseMenu();
                CancelEditMode();
                Action h = ResizeOverlayWidthRequested;
                if (h != null) h();
            };
            _miResetLayout = new ToolStripMenuItem("↺ Đặt lại vị trí && độ rộng mặc định");
            _miResetLayout.Click += delegate
            {
                CancelEditMode();
                Action h = ResetLayoutRequested;
                if (h != null) h();
            };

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

            ToolStripMenuItem miSettings = new ToolStripMenuItem("≡ Mở Cài đặt && Nhật ký");
            miSettings.Click += delegate
            {
                Action h = OpenSettingsRequested;
                if (h != null) h();
            };

            _menu.Items.Add(_miAlwaysOpen);
            _menu.Items.Add(_miCollapsed);
            _menu.Items.Add(_miOff);
            _menu.Items.Add(new ToolStripSeparator());
            _menu.Items.Add(_miMove);
            _menu.Items.Add(_miResizeWidth);
            _menu.Items.Add(_miResetLayout);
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
            _miMove.Checked = (_editMode == FloatingEditMode.Move);
            _miResizeWidth.Checked = IsOverlayResizing;
            _miResetLayout.Enabled = (_config.HasCustomBarPosition || _config.BarCustomWidth > 0 || _config.HasCustomOverlayPosition || _config.OverlayCustomWidth > 0 || _config.OverlayCustomHeight > 0);
            _miTransparent.Checked = (_config.BackdropStyle == OverlayBackdropStyle.Transparent);
            _miFrosted.Checked = (_config.BackdropStyle == OverlayBackdropStyle.FrostedGlass);
            _miSolid.Checked = (_config.BackdropStyle == OverlayBackdropStyle.Solid);
        }

        public void BeginMoveMode()
        {
            CloseMenu();
            _preEditBounds = Bounds;
            _editMode = FloatingEditMode.Move;
            _isDragging = false;
            _dragMoved = false;
            _pressedZone = 0;
            _hoverZone = 0;
            _editStartedUtc = DateTime.UtcNow;
            Cursor = Cursors.SizeAll;
            Win32Helper.GetAsyncKeyState(Win32Helper.VK_LBUTTON);
            Win32Helper.GetAsyncKeyState(Win32Helper.VK_RBUTTON);
            Win32Helper.GetAsyncKeyState(Win32Helper.VK_ESCAPE);
            Win32Helper.GetAsyncKeyState(0x0D);
            _editWatchTimer.Start();
            Invalidate();
            Action h = EditStateChanged;
            if (h != null) h();
        }

        public void TriggerResizeWidthMenuForTest()
        {
            _miResizeWidth.PerformClick();
        }

        public void BeginResizeWidthMode()
        {
            CloseMenu();
            _preEditBounds = Bounds;
            _editMode = FloatingEditMode.ResizeWidth;
            _isDragging = false;
            _dragMoved = false;
            _pressedZone = 0;
            _hoverZone = 0;
            _editStartedUtc = DateTime.UtcNow;
            Cursor = Cursors.SizeWE;
            Win32Helper.GetAsyncKeyState(Win32Helper.VK_LBUTTON);
            Win32Helper.GetAsyncKeyState(Win32Helper.VK_RBUTTON);
            Win32Helper.GetAsyncKeyState(Win32Helper.VK_ESCAPE);
            Win32Helper.GetAsyncKeyState(0x0D);
            _editWatchTimer.Start();
            Invalidate();
            Action h = EditStateChanged;
            if (h != null) h();
        }

        public void CancelEditMode()
        {
            if (_editMode == FloatingEditMode.None && !_isDragging)
                return;
            bool wasActive = true;
            Capture = false;
            _isDragging = false;
            _dragMoved = false;
            _editMode = FloatingEditMode.None;
            _resizeEdge = 0;
            _editWatchTimer.Stop();
            Cursor = Cursors.Hand;
            if (IsHandleCreated && _preEditBounds.Width > 0 && _preEditBounds.Height > 0 && _showing)
            {
                Win32Helper.SetWindowPos(
                    Handle,
                    Win32Helper.HWND_TOPMOST,
                    _preEditBounds.X,
                    _preEditBounds.Y,
                    _preEditBounds.Width,
                    _preEditBounds.Height,
                    Win32Helper.SWP_NOACTIVATE);
                RecalcZones();
            }
            Invalidate();
            if (wasActive)
            {
                Action h = EditStateChanged;
                if (h != null) h();
            }
        }

        private void CommitAndExitEditMode(Rectangle finalBounds, bool moved, bool resizedWidth)
        {
            Capture = false;
            _isDragging = false;
            _dragMoved = false;
            _editMode = FloatingEditMode.None;
            _resizeEdge = 0;
            _editWatchTimer.Stop();
            Cursor = Cursors.Hand;
            RecalcZones();
            Invalidate();

            Action hEdit = EditStateChanged;
            if (hEdit != null) hEdit();

            if (moved || resizedWidth)
            {
                Action<Rectangle, bool, bool> hCommit = LayoutCommitted;
                if (hCommit != null) hCommit(finalBounds, moved, resizedWidth);
            }
        }

        private void OnEditWatchTick(object sender, EventArgs e)
        {
            if (_editMode == FloatingEditMode.None)
            {
                _editWatchTimer.Stop();
                return;
            }
            if ((Win32Helper.GetAsyncKeyState(Win32Helper.VK_ESCAPE) & 0x8001) != 0)
            {
                CancelEditMode();
                return;
            }
            if (_isDragging) return;
            if ((DateTime.UtcNow - _editStartedUtc).TotalMilliseconds < 200)
            {
                Win32Helper.GetAsyncKeyState(Win32Helper.VK_LBUTTON);
                Win32Helper.GetAsyncKeyState(Win32Helper.VK_RBUTTON);
                Win32Helper.GetAsyncKeyState(0x0D);
                return;
            }

            if (_editMode == FloatingEditMode.ResizeWidth)
            {
                if ((Win32Helper.GetAsyncKeyState(0x0D) & 0x8001) != 0)
                {
                    bool changed = (Bounds != _preEditBounds);
                    CommitAndExitEditMode(Bounds, Bounds.Left != _preEditBounds.Left, Bounds.Width != _preEditBounds.Width && changed);
                    return;
                }
                bool clicked = ((Win32Helper.GetAsyncKeyState(Win32Helper.VK_LBUTTON) | Win32Helper.GetAsyncKeyState(Win32Helper.VK_RBUTTON)) & 0x8001) != 0;
                if (clicked && !Bounds.Contains(Cursor.Position))
                {
                    bool wChanged = (Bounds.Width != _preEditBounds.Width);
                    bool xChanged = (Bounds.Left != _preEditBounds.Left);
                    CommitAndExitEditMode(Bounds, xChanged, wChanged);
                }
            }
            else if (_editMode == FloatingEditMode.Move)
            {
                bool rClicked = (Win32Helper.GetAsyncKeyState(Win32Helper.VK_RBUTTON) & 0x8001) != 0;
                if (rClicked && !Bounds.Contains(Cursor.Position))
                {
                    CancelEditMode();
                }
            }
        }

        public void UpdateState(ModalityGroup mod, string badgeLabel, int primaryCount, int relatedCount, int allCount, bool isLoading, bool overlayOpen, bool dropdownOpen, string statusNote)
        {
            string badge = !string.IsNullOrEmpty(badgeLabel) ? badgeLabel : ModalityClassifier.GetShortBadge(mod);
            string nextLabel;
            if (isLoading)
            {
                nextLabel = badge + "...";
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

            if (_editMode != FloatingEditMode.None || _isDragging)
                return;

            if (!IsHandleCreated)
                CreateHandle();

            float newScale = Win32Helper.GetDpiScaleForWindow(hisHwnd != IntPtr.Zero ? hisHwnd : Handle);
            if (Math.Abs(newScale - _targetScale) > 0.02f)
            {
                _targetScale = newScale;
                EnsureScaleFonts(_targetScale);
                RecalcZones();
                Invalidate();
            }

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
            _editWatchTimer.Stop();
            if (_editMode != FloatingEditMode.None || _isDragging)
            {
                Capture = false;
                _isDragging = false;
                _dragMoved = false;
                _editMode = FloatingEditMode.None;
                _resizeEdge = 0;
                Cursor = Cursors.Hand;
                Action h = EditStateChanged;
                if (h != null) h();
            }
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
            int arrowW = S(22);
            int modeW = S(52);
            int minMain = S(50);
            if (Width < minMain + arrowW + modeW)
            {
                arrowW = Math.Max(S(18), Width / 7);
                modeW = Math.Max(S(40), Width / 3);
            }
            int mainW = Math.Max(S(36), Width - arrowW - modeW);
            _mainRect = new Rectangle(0, 0, mainW, Height);
            _arrowRect = new Rectangle(mainW, 0, arrowW, Height);
            _modeRect = new Rectangle(mainW + arrowW, 0, Math.Max(0, Width - mainW - arrowW), Height);
        }

        private int HitZone(Point p)
        {
            if (_mainRect.Contains(p)) return 1;
            if (_arrowRect.Contains(p)) return 2;
            if (_modeRect.Contains(p)) return 3;
            return 0;
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (!Capture && _isDragging)
                CancelEditMode();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_editMode == FloatingEditMode.Move)
            {
                Cursor = Cursors.SizeAll;
                if (_isDragging)
                {
                    Point cur = Cursor.Position;
                    int nx = _dragStartBounds.X + (cur.X - _dragStartMouse.X);
                    int ny = _dragStartBounds.Y + (cur.Y - _dragStartMouse.Y);
                    Rectangle wa = Screen.FromPoint(cur).WorkingArea;
                    nx = Math.Max(wa.Left + 2, Math.Min(wa.Right - Width - 2, nx));
                    ny = Math.Max(wa.Top + 2, Math.Min(wa.Bottom - Height - 2, ny));
                    Win32Helper.SetWindowPos(Handle, Win32Helper.HWND_TOPMOST, nx, ny, Width, Height, Win32Helper.SWP_NOACTIVATE | Win32Helper.SWP_NOSIZE);
                }
                return;
            }
            if (_editMode == FloatingEditMode.ResizeWidth)
            {
                Cursor = Cursors.SizeWE;
                if (_isDragging)
                {
                    Point cur = Cursor.Position;
                    int dx = cur.X - _dragStartMouse.X;
                    if (Math.Abs(dx) >= 3) _dragMoved = true;

                    Rectangle wa = Screen.FromRectangle(_dragStartBounds).WorkingArea;
                    int minW = S(125);
                    int maxW = Math.Min(S(520), Math.Max(minW, wa.Width - S(8)));

                    int newX, newW;
                    if (_resizeEdge < 0)
                    {
                        newW = Math.Max(minW, Math.Min(maxW, _dragStartBounds.Width - dx));
                        newX = _dragStartBounds.Right - newW;
                        if (newX < wa.Left + 2)
                        {
                            newX = wa.Left + 2;
                            newW = Math.Max(minW, Math.Min(maxW, _dragStartBounds.Right - newX));
                        }
                    }
                    else
                    {
                        newX = _dragStartBounds.Left;
                        newW = Math.Max(minW, Math.Min(maxW, _dragStartBounds.Width + dx));
                        if (newX + newW > wa.Right - 2)
                            newW = Math.Max(minW, wa.Right - 2 - newX);
                    }

                    if (newX != Bounds.Left || newW != Bounds.Width)
                    {
                        Win32Helper.SetWindowPos(Handle, Win32Helper.HWND_TOPMOST, newX, _dragStartBounds.Top, newW, Height, Win32Helper.SWP_NOACTIVATE);
                        RecalcZones();
                        Invalidate();
                    }
                }
                return;
            }

            Cursor = Cursors.Hand;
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
            if (_editMode == FloatingEditMode.None && !_isDragging)
            {
                _hoverZone = 0;
                _pressedZone = 0;
                Invalidate();
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Right)
            {
                if (_editMode != FloatingEditMode.None)
                {
                    CancelEditMode();
                    return;
                }
                ShowContextMenuAt(new Point(e.X, Height));
                return;
            }
            if (e.Button == MouseButtons.Left)
            {
                if (_editMode == FloatingEditMode.Move)
                {
                    _isDragging = true;
                    _dragMoved = false;
                    _dragStartMouse = Cursor.Position;
                    _dragStartBounds = Bounds;
                    Capture = true;
                    return;
                }
                if (_editMode == FloatingEditMode.ResizeWidth)
                {
                    _resizeEdge = (e.X <= Math.Max(S(18), Width / 3)) ? -1 : 1;
                    _isDragging = true;
                    _dragMoved = false;
                    _dragStartMouse = Cursor.Position;
                    _dragStartBounds = Bounds;
                    Capture = true;
                    return;
                }
                _pressedZone = HitZone(e.Location);
                Invalidate();
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Left)
            {
                if (_editMode == FloatingEditMode.Move && _isDragging)
                {
                    CommitAndExitEditMode(Bounds, true, false);
                    return;
                }
                if (_editMode == FloatingEditMode.ResizeWidth && _isDragging)
                {
                    Capture = false;
                    _isDragging = false;
                    if (_dragMoved)
                    {
                        bool movedLeft = (_resizeEdge < 0);
                        CommitAndExitEditMode(Bounds, movedLeft, true);
                    }
                    return;
                }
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
            EnsureScaleFonts(DpiScale);

            if (_editMode == FloatingEditMode.Move)
            {
                using (SolidBrush br = new SolidBrush(Color.FromArgb(255, 251, 235)))
                    g.FillRectangle(br, 0, 0, Width, Height);
                using (Pen pen = new Pen(Color.FromArgb(217, 119, 6), 2f))
                    g.DrawRectangle(pen, 1, 1, Width - 2, Height - 2);
                string moveHint = (Width >= S(225)) ? "→ Kéo chuột trái di chuyển • ESC hủy" : "→ Kéo để di chuyển";
                TextRenderer.DrawText(
                    g,
                    moveHint,
                    _editHintFont,
                    new Rectangle(S(4), 0, Math.Max(10, Width - S(8)), Height),
                    Color.FromArgb(146, 64, 14),
                    TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                return;
            }

            if (_editMode == FloatingEditMode.ResizeWidth)
            {
                using (SolidBrush br = new SolidBrush(Color.FromArgb(240, 249, 255)))
                    g.FillRectangle(br, 0, 0, Width, Height);
                int gripW = Math.Max(5, S(6));
                using (SolidBrush gripBr = new SolidBrush(Color.FromArgb(2, 132, 199)))
                {
                    g.FillRectangle(gripBr, 0, 0, gripW, Height);
                    g.FillRectangle(gripBr, Width - gripW, 0, gripW, Height);
                }
                using (Pen gripLine = new Pen(Color.White, 1f))
                {
                    int midY = Height / 2;
                    g.DrawLine(gripLine, gripW / 2, midY - S(4), gripW / 2, midY + S(4));
                    g.DrawLine(gripLine, Width - gripW / 2 - 1, midY - S(4), Width - gripW / 2 - 1, midY + S(4));
                }
                using (Pen pen = new Pen(Color.FromArgb(2, 132, 199), 2f))
                    g.DrawRectangle(pen, 1, 1, Width - 2, Height - 2);
                int logicalW = (int)Math.Round(Width / Math.Max(0.75f, DpiScale));
                string szHint = (Width >= S(190)) ? ("↔ Kéo 2 mép (" + logicalW + " px)") : ("↔ " + logicalW + " px");
                TextRenderer.DrawText(
                    g,
                    szHint,
                    _editHintFont,
                    new Rectangle(gripW + S(2), 0, Math.Max(10, Width - gripW * 2 - S(4)), Height),
                    Color.FromArgb(3, 105, 161),
                    TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                return;
            }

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
                _mainPxFont,
                new Rectangle(padLeft, 0, Math.Max(10, _mainRect.Width - padLeft - S(2)), Height),
                Color.FromArgb(15, 23, 42),
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

            // Arrow glyph
            TextRenderer.DrawText(
                g,
                _dropdownOpen ? "▴" : "▾",
                _mainPxFont,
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
                _modePxFont,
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
                _editWatchTimer.Stop();
                _editWatchTimer.Dispose();
                _menu.Dispose();
                if (_mainPxFont != null) { _mainPxFont.Dispose(); _mainPxFont = null; }
                if (_modePxFont != null) { _modePxFont.Dispose(); _modePxFont = null; }
                if (_editHintFont != null) { _editHintFont.Dispose(); _editHintFont = null; }
            }
            base.Dispose(disposing);
        }
    }
}
