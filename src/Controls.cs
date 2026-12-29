using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace HisHotkey
{
    public class ToggleSwitch : Control
    {
        private bool _checked = true;
        private Color _onColor = Color.FromArgb(16, 185, 129);
        private Color _offColor = Color.FromArgb(148, 163, 184);

        public event EventHandler CheckedChanged;

        public ToggleSwitch()
        {
            SetStyle(ControlStyles.UserPaint |
                     ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw |
                     ControlStyles.SupportsTransparentBackColor, true);
            Size = new Size(48, 24);
            Cursor = Cursors.Hand;
            TabStop = true;
        }

        public bool Checked
        {
            get { return _checked; }
            set
            {
                if (_checked != value)
                {
                    _checked = value;
                    Invalidate();
                    EventHandler handler = CheckedChanged;
                    if (handler != null) handler(this, EventArgs.Empty);
                }
            }
        }

        public Color OnColor
        {
            get { return _onColor; }
            set { _onColor = value; Invalidate(); }
        }

        public Color OffColor
        {
            get { return _offColor; }
            set { _offColor = value; Invalidate(); }
        }

        protected override void OnClick(EventArgs e)
        {
            Checked = !Checked;
            base.OnClick(e);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter)
            {
                Checked = !Checked;
                e.Handled = true;
            }
            base.OnKeyDown(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            Color bg = (Parent != null) ? Parent.BackColor : SystemColors.Control;
            using (SolidBrush parentBrush = new SolidBrush(bg))
            {
                g.FillRectangle(parentBrush, ClientRectangle);
            }

            int h = Height - 2;
            int w = Width - 2;
            Rectangle track = new Rectangle(1, 1, w, h);
            Color trackColor = Enabled ? (_checked ? _onColor : _offColor) : Color.FromArgb(203, 213, 225);

            using (GraphicsPath path = CreatePillPath(track))
            using (SolidBrush brush = new SolidBrush(trackColor))
            {
                g.FillPath(brush, path);
            }

            int pad = Math.Max(3, Height / 6);
            int thumbSize = Math.Max(8, Height - pad * 2);
            int thumbX = _checked ? (Width - thumbSize - pad) : pad;
            Rectangle thumb = new Rectangle(thumbX, pad, thumbSize, thumbSize);
            using (SolidBrush thumbBrush = new SolidBrush(Color.White))
            {
                g.FillEllipse(thumbBrush, thumb);
            }
        }

        private static GraphicsPath CreatePillPath(Rectangle rect)
        {
            int d = rect.Height;
            GraphicsPath path = new GraphicsPath();
            path.AddArc(rect.X, rect.Y, d, d, 90, 180);
            path.AddArc(rect.Right - d, rect.Y, d, d, 270, 180);
            path.CloseFigure();
            return path;
        }
    }

    public class HotkeyBox : TextBox
    {
        private Keys _modifiers = Keys.Control;
        private Keys _key = Keys.D1;
        private bool _recording = false;

        public event EventHandler HotkeyChanged;
        public event Action<bool> RecordingStateChanged;

        public HotkeyBox()
        {
            ReadOnly = true;
            TextAlign = HorizontalAlignment.Center;
            Font = new Font("Segoe UI", 9.75F, FontStyle.Bold);
            BackColor = Color.FromArgb(248, 250, 252);
            ForeColor = Color.FromArgb(15, 23, 42);
            Cursor = Cursors.Hand;
            ShortcutsEnabled = false;
            UpdateDisplay();
        }

        public Keys HotkeyModifiers
        {
            get { return _modifiers; }
        }

        public Keys HotkeyKey
        {
            get { return _key; }
        }

        public void SetHotkey(Keys modifiers, Keys key, bool raiseEvent)
        {
            _modifiers = modifiers;
            _key = key;
            UpdateDisplay();
            if (raiseEvent)
            {
                EventHandler h = HotkeyChanged;
                if (h != null) h(this, EventArgs.Empty);
            }
        }

        private void UpdateDisplay()
        {
            if (_recording)
            {
                Text = "Nhấn tổ hợp phím... (Esc hủy)";
                BackColor = Color.FromArgb(254, 243, 199);
                ForeColor = Color.FromArgb(180, 83, 9);
            }
            else
            {
                Text = AppConfig.FormatHotkey(_modifiers, _key);
                BackColor = Color.FromArgb(248, 250, 252);
                ForeColor = Color.FromArgb(15, 23, 42);
            }
        }

        private void SetRecording(bool value)
        {
            if (_recording != value)
            {
                _recording = value;
                UpdateDisplay();
                Action<bool> h = RecordingStateChanged;
                if (h != null) h(value);
            }
        }

        protected override void OnEnter(EventArgs e)
        {
            SetRecording(true);
            base.OnEnter(e);
        }

        protected override void OnLeave(EventArgs e)
        {
            SetRecording(false);
            base.OnLeave(e);
        }

        protected override void OnClick(EventArgs e)
        {
            SetRecording(true);
            base.OnClick(e);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (!_recording)
                return base.ProcessCmdKey(ref msg, keyData);

            Keys key = keyData & Keys.KeyCode;
            Keys mods = keyData & Keys.Modifiers;

            if (key == Keys.Escape)
            {
                SetRecording(false);
                if (Parent != null) Parent.Focus();
                return true;
            }

            if (key == Keys.ControlKey || key == Keys.ShiftKey || key == Keys.Menu ||
                key == Keys.LControlKey || key == Keys.RControlKey ||
                key == Keys.LShiftKey || key == Keys.RShiftKey ||
                key == Keys.LMenu || key == Keys.RMenu ||
                key == Keys.LWin || key == Keys.RWin)
            {
                return true;
            }

            // Require modifier unless F1-F12
            bool isFuncKey = (key >= Keys.F1 && key <= Keys.F12);
            if (mods == Keys.None && !isFuncKey)
            {
                return true;
            }

            _modifiers = mods;
            _key = key;
            SetRecording(false);
            if (Parent != null) Parent.Focus();

            EventHandler h = HotkeyChanged;
            if (h != null) h(this, EventArgs.Empty);
            return true;
        }
    }
}
