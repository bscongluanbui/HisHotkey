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
        private float _targetDpi = 96f;

        // Right-click menu & interactive move/resize state
        private readonly ContextMenuStrip _menu;
        private readonly System.Windows.Forms.Timer _menuDismissTimer;
        private readonly System.Windows.Forms.Timer _editWatchTimer;
        private readonly ToolStripMenuItem _miMove;
        private readonly ToolStripMenuItem _miResize;
        private readonly ToolStripMenuItem _miResetLayout;
        private readonly ToolStripMenuItem _miTransparent;
        private readonly ToolStripMenuItem _miFrosted;
        private readonly ToolStripMenuItem _miSolid;
        private readonly ToolStripMenuItem _miCopy;
        private DateTime _menuOpenedUtc = DateTime.MinValue;
        private DateTime _editStartedUtc = DateTime.MinValue;
        private DateTime _lastResizeRenderUtc = DateTime.MinValue;
        private volatile FloatingEditMode _editMode = FloatingEditMode.None;
        private volatile bool _isDragging = false;
        private bool _dragMoved = false;
        private bool _suppressNextClick = false;
        private int _resizeEdge = 0; // 1=left, 2=right, 3=bottom, 4=bottom-right corner
        private Point _dragStartMouse;
        private Rectangle _dragStartBounds;
        private Rectangle _preEditBounds;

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
        public event Action MenuVisibilityChanged;
        public event Action EditStateChanged;
        public event Action<Rectangle, bool, bool> LayoutCommitted;
        public event Action ResetLayoutRequested;
        public event Action<OverlayBackdropStyle> BackdropStyleSelected;

        public bool IsShowing { get { return _showing; } }
        public bool IsMenuVisible { get { return _menu != null && _menu.Visible; } }
        public IntPtr MenuHandle { get { return (_menu != null && _menu.IsHandleCreated) ? _menu.Handle : IntPtr.Zero; } }
        public FloatingEditMode EditMode { get { return _editMode; } }
        public bool IsInteracting { get { return _editMode != FloatingEditMode.None || _isDragging; } }

        public TransparentConclusionOverlay(HistoryConfig config)
        {
            _config = config;
            _targetDpi = Win32Helper.GetSystemDpiScale() * 96f;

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

            _miMove = new ToolStripMenuItem("→ Di chuyển vị trí ô bệnh sử");
            _miMove.Click += delegate { BeginMoveMode(); };
            _miResize = new ToolStripMenuItem("↔ Điều chỉnh độ rộng / kích thước");
            _miResize.Click += delegate { BeginResizeWidthMode(); };
            _miResetLayout = new ToolStripMenuItem("↺ Đặt lại vị trí && kích thước mặc định");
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

            _miCopy = new ToolStripMenuItem("» Copy kết luận");
            _miCopy.Click += delegate { CopyCurrentConclusion(); };

            ToolStripMenuItem miClose = new ToolStripMenuItem("− Thu gọn ô kết luận");
            miClose.Click += delegate
            {
                CancelEditMode();
                Action h = CloseRequested;
                if (h != null) h();
            };

            _menu.Items.Add(_miMove);
            _menu.Items.Add(_miResize);
            _menu.Items.Add(_miResetLayout);
            _menu.Items.Add(new ToolStripSeparator());
            _menu.Items.Add(_miTransparent);
            _menu.Items.Add(_miFrosted);
            _menu.Items.Add(_miSolid);
            _menu.Items.Add(new ToolStripSeparator());
            _menu.Items.Add(_miCopy);
            _menu.Items.Add(miClose);
        }

        private void RaiseBackdrop(OverlayBackdropStyle style)
        {
            Action<OverlayBackdropStyle> h = BackdropStyleSelected;
            if (h != null) h(style);
        }

        private void CopyCurrentConclusion()
        {
            if (_record == null || string.IsNullOrEmpty(_record.Conclusion)) return;
            try
            {
                Clipboard.SetText(_record.Conclusion);
                _copiedFlash = true;
                _copyTimer.Stop();
                _copyTimer.Start();
                if (_showing) RenderLayered();
            }
            catch { }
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
            _miMove.Checked = (_editMode == FloatingEditMode.Move);
            _miResize.Checked = (_editMode == FloatingEditMode.ResizeWidth);
            _miResetLayout.Enabled = (_config.HasCustomOverlayPosition || _config.OverlayCustomWidth > 0 || _config.OverlayCustomHeight > 0);
            _miTransparent.Checked = (_config.BackdropStyle == OverlayBackdropStyle.Transparent);
            _miFrosted.Checked = (_config.BackdropStyle == OverlayBackdropStyle.FrostedGlass);
            _miSolid.Checked = (_config.BackdropStyle == OverlayBackdropStyle.Solid);
            _miCopy.Enabled = (_record != null && !string.IsNullOrEmpty(_record.Conclusion));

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

        public void BeginMoveMode()
        {
            CloseMenu();
            _preEditBounds = new Rectangle(_lastScreenPos.X, _lastScreenPos.Y, Width, Height);
            if (!IsHandleCreated) CreateHandle();
            if (_preEditBounds.Width <= 0 || _preEditBounds.Height <= 0)
                _preEditBounds = Bounds;
            else
                _lastScreenPos = new Point(_preEditBounds.X, _preEditBounds.Y);

            _editMode = FloatingEditMode.Move;
            _isDragging = false;
            _dragMoved = false;
            _editStartedUtc = DateTime.UtcNow;
            Cursor = Cursors.SizeAll;
            Win32Helper.GetAsyncKeyState(Win32Helper.VK_LBUTTON);
            Win32Helper.GetAsyncKeyState(Win32Helper.VK_RBUTTON);
            Win32Helper.GetAsyncKeyState(Win32Helper.VK_ESCAPE);
            Win32Helper.GetAsyncKeyState(0x0D);
            _editWatchTimer.Start();
            if (_showing) RenderLayered();
            Action h = EditStateChanged;
            if (h != null) h();
        }

        public void BeginResizeWidthMode()
        {
            CloseMenu();
            _preEditBounds = new Rectangle(_lastScreenPos.X, _lastScreenPos.Y, Width, Height);
            if (!IsHandleCreated) CreateHandle();
            if (_preEditBounds.Width <= 0 || _preEditBounds.Height <= 0)
                _preEditBounds = Bounds;
            else
                _lastScreenPos = new Point(_preEditBounds.X, _preEditBounds.Y);

            _editMode = FloatingEditMode.ResizeWidth;
            _isDragging = false;
            _dragMoved = false;
            _resizeEdge = 0;
            _editStartedUtc = DateTime.UtcNow;
            Cursor = Cursors.SizeWE;
            Win32Helper.GetAsyncKeyState(Win32Helper.VK_LBUTTON);
            Win32Helper.GetAsyncKeyState(Win32Helper.VK_RBUTTON);
            Win32Helper.GetAsyncKeyState(Win32Helper.VK_ESCAPE);
            Win32Helper.GetAsyncKeyState(0x0D);
            _editWatchTimer.Start();
            if (_showing) RenderLayered();
            Action h = EditStateChanged;
            if (h != null) h();
        }

        public void CancelEditMode()
        {
            if (_editMode == FloatingEditMode.None && !_isDragging)
                return;
            Capture = false;
            _isDragging = false;
            _dragMoved = false;
            _editMode = FloatingEditMode.None;
            _resizeEdge = 0;
            _editWatchTimer.Stop();
            Cursor = Cursors.Default;
            if (IsHandleCreated && _preEditBounds.Width > 0 && _preEditBounds.Height > 0 && _showing)
            {
                _lastScreenPos = new Point(_preEditBounds.X, _preEditBounds.Y);
                if (Width != _preEditBounds.Width || Height != _preEditBounds.Height)
                    Size = new Size(_preEditBounds.Width, _preEditBounds.Height);
                RenderLayered();
            }
            Action h = EditStateChanged;
            if (h != null) h();
        }

        private void CommitAndExitEditMode(Rectangle finalBounds, bool moved, bool resized)
        {
            Capture = false;
            _isDragging = false;
            _dragMoved = false;
            _editMode = FloatingEditMode.None;
            _resizeEdge = 0;
            _editWatchTimer.Stop();
            Cursor = Cursors.Default;
            _lastScreenPos = new Point(finalBounds.X, finalBounds.Y);
            if (_showing) RenderLayered();

            if (moved || resized)
            {
                Action<Rectangle, bool, bool> hCommit = LayoutCommitted;
                if (hCommit != null) hCommit(finalBounds, moved, resized);
            }

            Action hEdit = EditStateChanged;
            if (hEdit != null) hEdit();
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

            Rectangle curBounds = new Rectangle(_lastScreenPos.X, _lastScreenPos.Y, Width, Height);
            if (_editMode == FloatingEditMode.ResizeWidth)
            {
                if ((Win32Helper.GetAsyncKeyState(0x0D) & 0x8001) != 0)
                {
                    bool moved = _config.HasCustomOverlayPosition && (curBounds.Left != _preEditBounds.Left || curBounds.Top != _preEditBounds.Top);
                    bool resized = (curBounds.Width != _preEditBounds.Width || curBounds.Height != _preEditBounds.Height);
                    CommitAndExitEditMode(curBounds, moved, resized);
                    return;
                }
                bool clicked = ((Win32Helper.GetAsyncKeyState(Win32Helper.VK_LBUTTON) | Win32Helper.GetAsyncKeyState(Win32Helper.VK_RBUTTON)) & 0x8001) != 0;
                if (clicked && !curBounds.Contains(Cursor.Position))
                {
                    bool moved = _config.HasCustomOverlayPosition && (curBounds.Left != _preEditBounds.Left || curBounds.Top != _preEditBounds.Top);
                    bool resized = (curBounds.Width != _preEditBounds.Width || curBounds.Height != _preEditBounds.Height);
                    CommitAndExitEditMode(curBounds, moved, resized);
                }
            }
            else if (_editMode == FloatingEditMode.Move)
            {
                bool rClicked = (Win32Helper.GetAsyncKeyState(Win32Helper.VK_RBUTTON) & 0x8001) != 0;
                if (rClicked && !curBounds.Contains(Cursor.Position))
                {
                    CancelEditMode();
                }
            }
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

            if (_editMode != FloatingEditMode.None || _isDragging)
                return;

            if (!IsHandleCreated)
                CreateHandle();

            float targetDpi = Win32Helper.GetMonitorDpiForWindow(hisHwnd != IntPtr.Zero ? hisHwnd : Handle);
            if (targetDpi < 72f) targetDpi = Win32Helper.GetSystemDpiScale() * 96f;
            bool changedDpi = Math.Abs(targetDpi - _targetDpi) > 2f;
            _targetDpi = targetDpi;

            bool changedSize = (Width != targetRect.Width || Height != targetRect.Height);
            bool changedPos = (_lastScreenPos.X != targetRect.X || _lastScreenPos.Y != targetRect.Y);
            _lastScreenPos = new Point(targetRect.X, targetRect.Y);

            if (changedSize)
            {
                Size = new Size(targetRect.Width, targetRect.Height);
                _scrollOffset = 0;
            }

            if (!_showing || changedSize || changedPos || changedDpi || !Win32Helper.IsWindowVisible(Handle))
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
            _editWatchTimer.Stop();
            if (_editMode != FloatingEditMode.None || _isDragging)
            {
                Capture = false;
                _isDragging = false;
                _dragMoved = false;
                _editMode = FloatingEditMode.None;
                _resizeEdge = 0;
                Cursor = Cursors.Default;
                Action h = EditStateChanged;
                if (h != null) h();
            }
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
            get
            {
                if (_targetDpi >= 72f && _targetDpi <= 480f)
                    return _targetDpi;
                return IsHandleCreated ? Win32Helper.GetMonitorDpiForWindow(Handle) : (Win32Helper.GetSystemDpiScale() * 96f);
            }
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

                int bgAlpha = (_editMode != FloatingEditMode.None)
                    ? Math.Max(205, ComputeEffectiveAlpha(cfg, true))
                    : ComputeEffectiveAlpha(cfg, hovered);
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

                // Edit mode overlays (Move / Resize Width & Height)
                if (_editMode == FloatingEditMode.Move)
                {
                    Rectangle bannerRc = new Rectangle(cardInset, cardInset, cardRect.Width, S(22, scale));
                    using (SolidBrush tint = new SolidBrush(Color.FromArgb(242, 255, 251, 235)))
                        g.FillRectangle(tint, bannerRc);
                    using (SolidBrush bodyTint = new SolidBrush(Color.FromArgb(45, 254, 243, 199)))
                        g.FillRectangle(bodyTint, cardInset, bannerRc.Bottom, cardRect.Width, Math.Max(0, cardRect.Height - bannerRc.Height));
                    using (Pen pen = new Pen(Color.FromArgb(255, 217, 119, 6), Math.Max(2f, 2.2f * scale)))
                        g.DrawRectangle(pen, cardInset + 1, cardInset + 1, Math.Max(1, cardRect.Width - 2), Math.Max(1, cardRect.Height - 2));
                    DrawCrispText(g, "→ Kéo chuột trái để di chuyển ô kết luận • ESC hủy", _fFooterBold, bannerRc, Color.FromArgb(146, 64, 14), false, StringAlignment.Center, StringAlignment.Center, true);
                }
                else if (_editMode == FloatingEditMode.ResizeWidth)
                {
                    int gripW = Math.Max(5, S(6, scale));
                    int gripH = Math.Max(5, S(6, scale));
                    using (SolidBrush bodyTint = new SolidBrush(Color.FromArgb(38, 224, 242, 254)))
                        g.FillRectangle(bodyTint, cardRect);
                    using (SolidBrush gripBr = new SolidBrush(Color.FromArgb(245, 2, 132, 199)))
                    {
                        g.FillRectangle(gripBr, cardInset, cardInset, gripW, cardRect.Height);
                        g.FillRectangle(gripBr, width - cardInset - gripW, cardInset, gripW, cardRect.Height);
                        g.FillRectangle(gripBr, cardInset, height - cardInset - gripH, cardRect.Width, gripH);
                    }
                    using (Pen pen = new Pen(Color.FromArgb(255, 2, 132, 199), Math.Max(2f, 2.2f * scale)))
                        g.DrawRectangle(pen, cardInset + 1, cardInset + 1, Math.Max(1, cardRect.Width - 2), Math.Max(1, cardRect.Height - 2));

                    // Bottom-right corner diagonal grip
                    using (Pen wPen = new Pen(Color.White, Math.Max(1f, scale)))
                    {
                        int cr = width - cardInset - S(3, scale);
                        int cb = height - cardInset - S(3, scale);
                        g.DrawLine(wPen, cr - S(8, scale), cb, cr, cb - S(8, scale));
                        g.DrawLine(wPen, cr - S(4, scale), cb, cr, cb - S(4, scale));
                    }

                    int logW = (int)Math.Round(width / Math.Max(0.75f, scale));
                    int logH = (int)Math.Round(height / Math.Max(0.75f, scale));
                    string dimTxt = "↔ " + logW + " × " + logH + " px • Kéo mép trái / phải / dưới (ESC hủy)";
                    Rectangle badgeRc = new Rectangle(gripW + S(4, scale), cardInset + S(2, scale), Math.Max(20, width - gripW * 2 - S(8, scale)), S(20, scale));
                    using (GraphicsPath bp = CreateRoundRect(badgeRc, S(4, scale)))
                    using (SolidBrush bb = new SolidBrush(Color.FromArgb(238, 3, 105, 161)))
                        g.FillPath(bb, bp);
                    DrawCrispText(g, dimTxt, _fFooterBold, badgeRc, Color.White, false, StringAlignment.Center, StringAlignment.Center, true);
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

        private int HitResizeEdge(Point p)
        {
            float scale = CurrentDpi / 96f;
            int bBand = Math.Max(14, S(16, scale));
            int cornerBand = Math.Max(22, S(24, scale));
            if (p.X >= Width - cornerBand && p.Y >= Height - cornerBand)
                return 4; // bottom-right
            if (p.Y >= Height - bBand)
                return 3; // bottom
            if (p.X <= Math.Max(S(24, scale), Width / 3))
                return 1; // left
            return 2; // right
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (!Capture && _isDragging)
                CancelEditMode();
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            if (_editMode != FloatingEditMode.None) return;
            if (!_isHovered)
            {
                _isHovered = true;
                RenderLayered();
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_editMode != FloatingEditMode.None || _isDragging) return;
            if (_isHovered || _hoverBtn != 0)
            {
                _isHovered = false;
                _hoverBtn = 0;
                RenderLayered();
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
                ShowContextMenuAt(e.Location);
                return;
            }
            if (e.Button == MouseButtons.Left)
            {
                if (_editMode == FloatingEditMode.Move)
                {
                    _isDragging = true;
                    _dragMoved = false;
                    _dragStartMouse = Cursor.Position;
                    _dragStartBounds = new Rectangle(_lastScreenPos.X, _lastScreenPos.Y, Width, Height);
                    Capture = true;
                    return;
                }
                if (_editMode == FloatingEditMode.ResizeWidth)
                {
                    _resizeEdge = HitResizeEdge(e.Location);
                    _isDragging = true;
                    _dragMoved = false;
                    _dragStartMouse = Cursor.Position;
                    _dragStartBounds = new Rectangle(_lastScreenPos.X, _lastScreenPos.Y, Width, Height);
                    Capture = true;
                    return;
                }
            }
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
                    _lastScreenPos = new Point(nx, ny);
                    Win32Helper.SetWindowPos(Handle, Win32Helper.HWND_TOPMOST, nx, ny, Width, Height, Win32Helper.SWP_NOACTIVATE | Win32Helper.SWP_NOSIZE);
                }
                return;
            }

            if (_editMode == FloatingEditMode.ResizeWidth)
            {
                if (!_isDragging)
                {
                    int edge = HitResizeEdge(e.Location);
                    Cursor = (edge == 4) ? Cursors.SizeNWSE : (edge == 3 ? Cursors.SizeNS : Cursors.SizeWE);
                    return;
                }

                Point cur = Cursor.Position;
                int dx = cur.X - _dragStartMouse.X;
                int dy = cur.Y - _dragStartMouse.Y;
                if (Math.Abs(dx) >= 3 || Math.Abs(dy) >= 3) _dragMoved = true;

                float scale = CurrentDpi / 96f;
                Rectangle wa = Screen.FromRectangle(_dragStartBounds).WorkingArea;
                int minW = S(220, scale);
                int maxW = Math.Min(S(760, scale), Math.Max(minW, wa.Width - S(8, scale)));
                int minH = S(80, scale);
                int maxH = Math.Min(S(420, scale), Math.Max(minH, wa.Height - S(8, scale)));

                int newX = _dragStartBounds.Left;
                int newY = _dragStartBounds.Top;
                int newW = _dragStartBounds.Width;
                int newH = _dragStartBounds.Height;

                if (_resizeEdge == 1)
                {
                    newW = Math.Max(minW, Math.Min(maxW, _dragStartBounds.Width - dx));
                    newX = _dragStartBounds.Right - newW;
                    if (newX < wa.Left + 2)
                    {
                        newX = wa.Left + 2;
                        newW = Math.Max(minW, Math.Min(maxW, _dragStartBounds.Right - newX));
                    }
                }
                else if (_resizeEdge == 2 || _resizeEdge == 4)
                {
                    newW = Math.Max(minW, Math.Min(maxW, _dragStartBounds.Width + dx));
                    if (newX + newW > wa.Right - 2)
                        newW = Math.Max(minW, wa.Right - 2 - newX);
                }

                if (_resizeEdge == 3 || _resizeEdge == 4)
                {
                    newH = Math.Max(minH, Math.Min(maxH, _dragStartBounds.Height + dy));
                    if (newY + newH > wa.Bottom - 2)
                        newH = Math.Max(minH, wa.Bottom - 2 - newY);
                }

                if (newX != _lastScreenPos.X || newY != _lastScreenPos.Y || newW != Width || newH != Height)
                {
                    _lastScreenPos = new Point(newX, newY);
                    if (newW != Width || newH != Height)
                        Size = new Size(newW, newH);
                    if ((DateTime.UtcNow - _lastResizeRenderUtc).TotalMilliseconds >= 22)
                    {
                        _lastResizeRenderUtc = DateTime.UtcNow;
                        RenderLayered();
                    }
                }
                return;
            }

            int hit = HitButton(e.Location);
            bool need = false;
            if (!_isHovered) { _isHovered = true; need = true; }
            if (hit != _hoverBtn) { _hoverBtn = hit; need = true; }
            Cursor = (hit > 0) ? Cursors.Hand : Cursors.Default;
            if (need) RenderLayered();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Left)
            {
                if (_editMode == FloatingEditMode.Move && _isDragging)
                {
                    _suppressNextClick = true;
                    CommitAndExitEditMode(new Rectangle(_lastScreenPos.X, _lastScreenPos.Y, Width, Height), true, false);
                    return;
                }
                if (_editMode == FloatingEditMode.ResizeWidth && _isDragging)
                {
                    Capture = false;
                    _isDragging = false;
                    _suppressNextClick = true;
                    if (_dragMoved)
                    {
                        bool movedLeft = (_resizeEdge == 1) && _config.HasCustomOverlayPosition;
                        CommitAndExitEditMode(new Rectangle(_lastScreenPos.X, _lastScreenPos.Y, Width, Height), movedLeft, true);
                    }
                    else
                    {
                        RenderLayered();
                    }
                    return;
                }
            }
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (_suppressNextClick)
            {
                _suppressNextClick = false;
                return;
            }
            if (_editMode != FloatingEditMode.None) return;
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
                CopyCurrentConclusion();
            }
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            if (_editMode != FloatingEditMode.None) return;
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
                _menuDismissTimer.Stop();
                _menuDismissTimer.Dispose();
                _editWatchTimer.Stop();
                _editWatchTimer.Dispose();
                _menu.Dispose();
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
