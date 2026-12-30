using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace HisStats
{
    public enum CleanupPreset
    {
        OlderThan1Day = 0,
        OlderThan1Week = 1,
        OlderThan1Month = 2,
        OlderThan1Year = 3,
        ByExactDay = 4,
        ByExactMonth = 5,
        ByExactYear = 6,
        AllFiles = 7
    }

    public class CleanupFileItem
    {
        public string FullPath { get; set; }
        public string FileName { get; set; }
        public long SizeBytes { get; set; }
        public DateTime LastWriteTime { get; set; }
        public bool IsCurrentlyLoaded { get; set; }
    }

    public class CleanupDeleteResult
    {
        public int DeletedCount { get; set; }
        public int FailedCount { get; set; }
        public long FreedBytes { get; set; }
        public bool DeletedActiveFile { get; set; }
        public List<string> Errors { get; set; }

        public CleanupDeleteResult()
        {
            Errors = new List<string>();
        }
    }

    public static class DataCleanupHelper
    {
        public static string GetPresetLabel(CleanupPreset preset)
        {
            switch (preset)
            {
                case CleanupPreset.OlderThan1Day: return "Cũ hơn 1 ngày (giữ lại hôm nay)";
                case CleanupPreset.OlderThan1Week: return "Cũ hơn 1 tuần (7 ngày)";
                case CleanupPreset.OlderThan1Month: return "Cũ hơn 1 tháng (30 ngày)";
                case CleanupPreset.OlderThan1Year: return "Cũ hơn 1 năm (365 ngày)";
                case CleanupPreset.ByExactDay: return "Theo ngày chọn...";
                case CleanupPreset.ByExactMonth: return "Theo tháng chọn...";
                case CleanupPreset.ByExactYear: return "Theo năm chọn...";
                case CleanupPreset.AllFiles: return "Tất cả file đã xuất";
                default: return "";
            }
        }

        public static List<CleanupFileItem> ScanExportFiles(string folder, string activeFilePath)
        {
            List<CleanupFileItem> list = new List<CleanupFileItem>();
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
                return list;

            string activeNorm = "";
            if (!string.IsNullOrEmpty(activeFilePath))
            {
                try { activeNorm = Path.GetFullPath(activeFilePath); } catch { activeNorm = activeFilePath; }
            }

            try
            {
                string[] all = Directory.GetFiles(folder, "*.*", SearchOption.TopDirectoryOnly);
                for (int i = 0; i < all.Length; i++)
                {
                    string ext = Path.GetExtension(all[i]) ?? "";
                    if (!string.Equals(ext, ".xlsx", StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(ext, ".csv", StringComparison.OrdinalIgnoreCase))
                        continue;

                    try
                    {
                        FileInfo fi = new FileInfo(all[i]);
                        string fullNorm = fi.FullName;
                        bool isActive = !string.IsNullOrEmpty(activeNorm) &&
                                        string.Equals(fullNorm, activeNorm, StringComparison.OrdinalIgnoreCase);
                        list.Add(new CleanupFileItem
                        {
                            FullPath = fullNorm,
                            FileName = fi.Name,
                            SizeBytes = fi.Length,
                            LastWriteTime = fi.LastWriteTime,
                            IsCurrentlyLoaded = isActive
                        });
                    }
                    catch
                    {
                    }
                }
            }
            catch
            {
            }

            return list.OrderByDescending(f => f.LastWriteTime).ThenBy(f => f.FileName).ToList();
        }

        public static List<CleanupFileItem> FilterFiles(
            List<CleanupFileItem> allFiles,
            CleanupPreset preset,
            DateTime referenceNow,
            DateTime selectedDate,
            int selectedYear,
            bool keepActiveFile)
        {
            List<CleanupFileItem> result = new List<CleanupFileItem>();
            if (allFiles == null) return result;

            for (int i = 0; i < allFiles.Count; i++)
            {
                CleanupFileItem f = allFiles[i];
                if (keepActiveFile && f.IsCurrentlyLoaded)
                    continue;

                bool match = false;
                switch (preset)
                {
                    case CleanupPreset.OlderThan1Day:
                        match = f.LastWriteTime.Date < referenceNow.Date;
                        break;
                    case CleanupPreset.OlderThan1Week:
                        match = f.LastWriteTime < referenceNow.AddDays(-7);
                        break;
                    case CleanupPreset.OlderThan1Month:
                        match = f.LastWriteTime < referenceNow.AddDays(-30);
                        break;
                    case CleanupPreset.OlderThan1Year:
                        match = f.LastWriteTime < referenceNow.AddDays(-365);
                        break;
                    case CleanupPreset.ByExactDay:
                        match = f.LastWriteTime.Date == selectedDate.Date;
                        break;
                    case CleanupPreset.ByExactMonth:
                        match = f.LastWriteTime.Year == selectedDate.Year &&
                                f.LastWriteTime.Month == selectedDate.Month;
                        break;
                    case CleanupPreset.ByExactYear:
                        match = f.LastWriteTime.Year == selectedYear;
                        break;
                    case CleanupPreset.AllFiles:
                        match = true;
                        break;
                }

                if (match) result.Add(f);
            }
            return result;
        }

        public static CleanupDeleteResult DeleteFiles(List<CleanupFileItem> selectedFiles)
        {
            CleanupDeleteResult res = new CleanupDeleteResult();
            if (selectedFiles == null) return res;

            for (int i = 0; i < selectedFiles.Count; i++)
            {
                CleanupFileItem item = selectedFiles[i];
                if (item == null || string.IsNullOrEmpty(item.FullPath)) continue;
                try
                {
                    if (File.Exists(item.FullPath))
                    {
                        long sz = item.SizeBytes;
                        try { sz = new FileInfo(item.FullPath).Length; } catch { }
                        File.Delete(item.FullPath);
                        res.DeletedCount++;
                        res.FreedBytes += sz;
                        if (item.IsCurrentlyLoaded)
                            res.DeletedActiveFile = true;
                    }
                }
                catch (Exception ex)
                {
                    res.FailedCount++;
                    res.Errors.Add(item.FileName + ": " + ex.Message);
                }
            }
            return res;
        }

        public static string FormatFileSize(long bytes)
        {
            if (bytes <= 0) return "0 B";
            if (bytes < 1024) return bytes.ToString(CultureInfo.InvariantCulture) + " B";
            double kb = bytes / 1024.0;
            if (kb < 1024.0) return kb.ToString("0.0", CultureInfo.InvariantCulture) + " KB";
            double mb = kb / 1024.0;
            if (mb < 1024.0) return mb.ToString("0.00", CultureInfo.InvariantCulture) + " MB";
            double gb = mb / 1024.0;
            return gb.ToString("0.00", CultureInfo.InvariantCulture) + " GB";
        }
    }

    public class DataCleanupDialog : Form
    {
        private readonly string _defaultFolder;
        private readonly string _activeFilePath;
        private readonly float _dpiScale;
        private string _currentFolder;

        private int S(int px)
        {
            return (int)Math.Round(px * _dpiScale);
        }
        private List<CleanupFileItem> _allFiles = new List<CleanupFileItem>();
        private List<CleanupFileItem> _displayedFiles = new List<CleanupFileItem>();
        private bool _updating = false;

        private Panel _folderCard;
        private TextBox _txtFolder;
        private Button _btnOpenDir;
        private Button _btnChangeDir;
        private Button _btnResetFolder;
        private Label _lblFolderSummary;
        private ComboBox _cboPreset;
        private DateTimePicker _dtDay;
        private DateTimePicker _dtMonth;
        private NumericUpDown _numYear;
        private CheckBox _chkKeepActive;
        private DataGridView _gridFiles;
        private Label _lblSelectionSummary;
        private Button _btnDelete;

        public int TotalDeletedCount { get; private set; }
        public long TotalFreedBytes { get; private set; }
        public bool DeletedActiveFile { get; private set; }

        public DataCleanupDialog(string defaultFolder, string activeFilePath)
            : this(defaultFolder, activeFilePath, HisQuickHistory.Win32Helper.GetSystemDpiScale())
        {
        }

        public DataCleanupDialog(string defaultFolder, string activeFilePath, float dpiScale)
        {
            _defaultFolder = defaultFolder ?? "";
            _currentFolder = _defaultFolder;
            _activeFilePath = activeFilePath ?? "";
            _dpiScale = (dpiScale >= 0.9f && dpiScale <= 4.0f) ? dpiScale : 1f;

            BuildUI();
            ReloadFolder();
        }

        private void BuildUI()
        {
            AutoScaleMode = AutoScaleMode.None;
            Text = "Quản lý & Xoá DATA Excel đã xuất";
            Size = new Size(S(740), S(520));
            MinimumSize = new Size(S(640), S(420));
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.Sizable;
            BackColor = Color.FromArgb(241, 245, 249);
            Font = new Font("Segoe UI", 9F, FontStyle.Regular);
            MinimizeBox = false;
            MaximizeBox = false;

            // Top folder & filter panel
            Panel pnlTop = new Panel();
            pnlTop.Dock = DockStyle.Top;
            pnlTop.Height = S(138);
            pnlTop.Width = ClientSize.Width;
            pnlTop.Padding = new Padding(S(12), S(10), S(12), S(6));
            Controls.Add(pnlTop);

            Panel card = new Panel();
            card.Dock = DockStyle.Fill;
            card.Width = ClientSize.Width - S(24);
            card.BackColor = Color.White;
            card.Paint += delegate(object s, PaintEventArgs e)
            {
                using (Pen p = new Pen(Color.FromArgb(226, 232, 240)))
                    e.Graphics.DrawRectangle(p, 0, 0, card.Width - 1, card.Height - 1);
            };
            card.Resize += delegate { LayoutFolderRow(_btnResetFolder != null && _btnResetFolder.Visible); };
            _folderCard = card;
            pnlTop.Controls.Add(card);

            Label lblDir = new Label();
            lblDir.Text = "Thư mục DATA:";
            lblDir.AutoSize = true;
            lblDir.Location = new Point(S(12), S(14));
            card.Controls.Add(lblDir);

            _txtFolder = new TextBox();
            _txtFolder.ReadOnly = true;
            _txtFolder.BackColor = Color.FromArgb(248, 250, 252);
            _txtFolder.Location = new Point(S(108), S(10));
            _txtFolder.Size = new Size(Math.Max(S(120), card.Width - S(368)), S(24));
            _txtFolder.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            _txtFolder.Text = _currentFolder;
            card.Controls.Add(_txtFolder);

            _btnOpenDir = CreateSmallButton("Mở thư mục", S(88));
            _btnOpenDir.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            _btnOpenDir.Click += delegate
            {
                if (Directory.Exists(_currentFolder))
                {
                    try { Process.Start("explorer.exe", _currentFolder); } catch { }
                }
            };
            card.Controls.Add(_btnOpenDir);

            _btnChangeDir = CreateSmallButton("Đổi thư mục...", S(96));
            _btnChangeDir.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            _btnChangeDir.Click += delegate { ChangeFolder(); };
            card.Controls.Add(_btnChangeDir);

            _btnResetFolder = CreateSmallButton("Mặc định", S(68));
            _btnResetFolder.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            _btnResetFolder.Visible = false;
            _btnResetFolder.Click += delegate
            {
                _currentFolder = _defaultFolder;
                _txtFolder.Text = _currentFolder;
                LayoutFolderRow(false);
                ReloadFolder();
            };
            card.Controls.Add(_btnResetFolder);

            LayoutFolderRow(false);

            _lblFolderSummary = new Label();
            _lblFolderSummary.Text = "Tổng trong thư mục: 0 file (0 B)";
            _lblFolderSummary.ForeColor = Color.FromArgb(71, 85, 105);
            _lblFolderSummary.Font = new Font("Segoe UI", 8.25F, FontStyle.Italic);
            _lblFolderSummary.AutoSize = true;
            _lblFolderSummary.Location = new Point(S(108), S(37));
            card.Controls.Add(_lblFolderSummary);

            Label lblPreset = new Label();
            lblPreset.Text = "Phạm vi xoá:";
            lblPreset.AutoSize = true;
            lblPreset.Location = new Point(S(12), S(66));
            card.Controls.Add(lblPreset);

            _cboPreset = new ComboBox();
            _cboPreset.DropDownStyle = ComboBoxStyle.DropDownList;
            _cboPreset.Location = new Point(S(108), S(62));
            _cboPreset.Size = new Size(S(240), S(24));
            for (int i = 0; i <= (int)CleanupPreset.AllFiles; i++)
                _cboPreset.Items.Add(DataCleanupHelper.GetPresetLabel((CleanupPreset)i));
            _cboPreset.SelectedIndex = (int)CleanupPreset.OlderThan1Week;
            _cboPreset.SelectedIndexChanged += delegate
            {
                if (!_updating)
                {
                    UpdateParamControlsVisibility();
                    ApplyPresetFilter();
                }
            };
            card.Controls.Add(_cboPreset);

            _dtDay = new DateTimePicker();
            _dtDay.Format = DateTimePickerFormat.Custom;
            _dtDay.CustomFormat = "dd/MM/yyyy";
            _dtDay.Location = new Point(S(358), S(62));
            _dtDay.Size = new Size(S(116), S(24));
            _dtDay.Visible = false;
            _dtDay.ValueChanged += delegate { if (!_updating) ApplyPresetFilter(); };
            card.Controls.Add(_dtDay);

            _dtMonth = new DateTimePicker();
            _dtMonth.Format = DateTimePickerFormat.Custom;
            _dtMonth.CustomFormat = "MM/yyyy";
            _dtMonth.ShowUpDown = true;
            _dtMonth.Location = new Point(S(358), S(62));
            _dtMonth.Size = new Size(S(100), S(24));
            _dtMonth.Visible = false;
            _dtMonth.ValueChanged += delegate { if (!_updating) ApplyPresetFilter(); };
            card.Controls.Add(_dtMonth);

            _numYear = new NumericUpDown();
            _numYear.Minimum = 2000;
            _numYear.Maximum = 2100;
            _numYear.Value = Math.Max(2000, Math.Min(2100, DateTime.Today.Year));
            _numYear.Location = new Point(S(358), S(62));
            _numYear.Size = new Size(S(80), S(24));
            _numYear.Visible = false;
            _numYear.ValueChanged += delegate { if (!_updating) ApplyPresetFilter(); };
            card.Controls.Add(_numYear);

            _chkKeepActive = new CheckBox();
            _chkKeepActive.Text = "Giữ lại file đang mở trên màn hình";
            _chkKeepActive.AutoSize = true;
            _chkKeepActive.Checked = false;
            _chkKeepActive.Location = new Point(S(108), S(93));
            _chkKeepActive.CheckedChanged += delegate { if (!_updating) ApplyPresetFilter(); };
            card.Controls.Add(_chkKeepActive);

            Button btnSelectAll = CreateSmallButton("Chọn tất cả", S(86));
            btnSelectAll.Location = new Point(card.Width - S(196), S(90));
            btnSelectAll.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            btnSelectAll.Click += delegate { SetAllChecked(true); };
            card.Controls.Add(btnSelectAll);

            Button btnSelectNone = CreateSmallButton("Bỏ chọn hết", S(92));
            btnSelectNone.Location = new Point(card.Width - S(104), S(90));
            btnSelectNone.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            btnSelectNone.Click += delegate { SetAllChecked(false); };
            card.Controls.Add(btnSelectNone);

            // Bottom bar
            Panel pnlBottom = new Panel();
            pnlBottom.Dock = DockStyle.Bottom;
            pnlBottom.Height = S(52);
            pnlBottom.Width = ClientSize.Width;
            pnlBottom.BackColor = Color.FromArgb(241, 245, 249);
            pnlBottom.Paint += delegate(object s, PaintEventArgs e)
            {
                using (Pen p = new Pen(Color.FromArgb(226, 232, 240)))
                    e.Graphics.DrawLine(p, 0, 0, pnlBottom.Width, 0);
            };
            Controls.Add(pnlBottom);

            _lblSelectionSummary = new Label();
            _lblSelectionSummary.Text = "Sẽ xoá: 0 file — Giải phóng: 0 B";
            _lblSelectionSummary.Font = new Font("Segoe UI", 9F, FontStyle.Bold);
            _lblSelectionSummary.ForeColor = Color.FromArgb(30, 41, 59);
            _lblSelectionSummary.AutoSize = true;
            _lblSelectionSummary.Location = new Point(S(14), S(17));
            pnlBottom.Controls.Add(_lblSelectionSummary);

            Button btnClose = new Button();
            btnClose.Text = "Đóng";
            btnClose.Size = new Size(S(86), S(32));
            btnClose.FlatStyle = FlatStyle.Flat;
            btnClose.FlatAppearance.BorderSize = 0;
            btnClose.BackColor = Color.FromArgb(100, 116, 139);
            btnClose.ForeColor = Color.White;
            btnClose.Font = new Font("Segoe UI", 9F, FontStyle.Bold);
            btnClose.Cursor = Cursors.Hand;
            btnClose.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            btnClose.Location = new Point(pnlBottom.Width - S(98), S(10));
            btnClose.Click += delegate { Close(); };
            pnlBottom.Controls.Add(btnClose);

            _btnDelete = new Button();
            _btnDelete.Text = "Xoá DATA đã chọn";
            _btnDelete.Size = new Size(S(148), S(32));
            _btnDelete.FlatStyle = FlatStyle.Flat;
            _btnDelete.FlatAppearance.BorderSize = 0;
            _btnDelete.BackColor = Color.FromArgb(220, 38, 38);
            _btnDelete.ForeColor = Color.White;
            _btnDelete.Font = new Font("Segoe UI", 9F, FontStyle.Bold);
            _btnDelete.Cursor = Cursors.Hand;
            _btnDelete.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _btnDelete.Location = new Point(pnlBottom.Width - S(254), S(10));
            _btnDelete.Enabled = false;
            _btnDelete.Click += delegate { ConfirmAndDelete(); };
            pnlBottom.Controls.Add(_btnDelete);

            // Grid preview
            Panel pnlGridWrap = new Panel();
            pnlGridWrap.Dock = DockStyle.Fill;
            pnlGridWrap.Padding = new Padding(S(12), 0, S(12), S(6));
            Controls.Add(pnlGridWrap);
            pnlGridWrap.BringToFront();

            _gridFiles = new DataGridView();
            _gridFiles.Dock = DockStyle.Fill;
            _gridFiles.AllowUserToAddRows = false;
            _gridFiles.AllowUserToDeleteRows = false;
            _gridFiles.AllowUserToResizeRows = false;
            _gridFiles.RowHeadersVisible = false;
            _gridFiles.BackgroundColor = Color.White;
            _gridFiles.BorderStyle = BorderStyle.FixedSingle;
            _gridFiles.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
            _gridFiles.GridColor = Color.FromArgb(226, 232, 240);
            _gridFiles.EnableHeadersVisualStyles = false;
            _gridFiles.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(241, 245, 249);
            _gridFiles.ColumnHeadersDefaultCellStyle.Font = new Font("Segoe UI", 8.75F, FontStyle.Bold);
            _gridFiles.ColumnHeadersHeight = S(30);
            _gridFiles.RowTemplate.Height = S(26);
            _gridFiles.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            _gridFiles.MultiSelect = false;

            DataGridViewCheckBoxColumn colChk = new DataGridViewCheckBoxColumn();
            colChk.Name = "Checked";
            colChk.HeaderText = "Chọn";
            colChk.Width = S(50);
            _gridFiles.Columns.Add(colChk);

            DataGridViewTextBoxColumn colName = new DataGridViewTextBoxColumn();
            colName.Name = "FileName";
            colName.HeaderText = "Tên file";
            colName.ReadOnly = true;
            colName.AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
            _gridFiles.Columns.Add(colName);

            DataGridViewTextBoxColumn colDate = new DataGridViewTextBoxColumn();
            colDate.Name = "LastWrite";
            colDate.HeaderText = "Ngày tạo / sửa";
            colDate.ReadOnly = true;
            colDate.Width = S(132);
            _gridFiles.Columns.Add(colDate);

            DataGridViewTextBoxColumn colSize = new DataGridViewTextBoxColumn();
            colSize.Name = "Size";
            colSize.HeaderText = "Dung lượng";
            colSize.ReadOnly = true;
            colSize.Width = S(92);
            colSize.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
            _gridFiles.Columns.Add(colSize);

            DataGridViewTextBoxColumn colNote = new DataGridViewTextBoxColumn();
            colNote.Name = "Note";
            colNote.HeaderText = "Ghi chú";
            colNote.ReadOnly = true;
            colNote.Width = S(120);
            _gridFiles.Columns.Add(colNote);

            _gridFiles.CurrentCellDirtyStateChanged += delegate
            {
                if (_gridFiles.IsCurrentCellDirty)
                    _gridFiles.CommitEdit(DataGridViewDataErrorContexts.Commit);
            };
            _gridFiles.CellValueChanged += delegate { if (!_updating) UpdateSelectionSummary(); };

            pnlGridWrap.Controls.Add(_gridFiles);
        }

        private Button CreateSmallButton(string text, int width)
        {
            Button b = new Button();
            b.Text = text;
            b.Size = new Size(width, S(25));
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderColor = Color.FromArgb(203, 213, 225);
            b.FlatAppearance.BorderSize = 1;
            b.BackColor = Color.FromArgb(248, 250, 252);
            b.ForeColor = Color.FromArgb(30, 41, 59);
            b.Font = new Font("Segoe UI", 8.25F, FontStyle.Regular);
            b.Cursor = Cursors.Hand;
            return b;
        }

        private void LayoutFolderRow(bool showReset)
        {
            if (_folderCard == null || _txtFolder == null || _btnOpenDir == null || _btnChangeDir == null || _btnResetFolder == null)
                return;
            int w = _folderCard.ClientSize.Width;
            if (w <= 0) w = _folderCard.Width;
            if (w <= 0) return;

            int marginR = S(12);
            int gap = S(6);
            int leftX = S(108);
            _btnResetFolder.Visible = showReset;

            int rightX = w - marginR;
            if (showReset)
            {
                _btnResetFolder.Location = new Point(rightX - _btnResetFolder.Width, S(9));
                rightX = _btnResetFolder.Left - gap;
            }
            _btnChangeDir.Location = new Point(rightX - _btnChangeDir.Width, S(9));
            rightX = _btnChangeDir.Left - gap;

            _btnOpenDir.Location = new Point(rightX - _btnOpenDir.Width, S(9));
            rightX = _btnOpenDir.Left - gap;

            _txtFolder.Location = new Point(leftX, S(10));
            _txtFolder.Width = Math.Max(S(120), rightX - leftX);
        }

        public bool VerifyFolderRowLayoutNoOverlap(bool simulateCustomFolder)
        {
            LayoutFolderRow(simulateCustomFolder);
            int cardW = _folderCard.ClientSize.Width > 0 ? _folderCard.ClientSize.Width : _folderCard.Width;
            Rectangle rTxt = _txtFolder.Bounds;
            Rectangle rOpen = _btnOpenDir.Bounds;
            Rectangle rChg = _btnChangeDir.Bounds;
            bool ok = rTxt.Right <= rOpen.Left && rOpen.Right <= rChg.Left && rChg.Right <= cardW;
            if (simulateCustomFolder)
            {
                Rectangle rRst = _btnResetFolder.Bounds;
                ok = ok && _btnResetFolder.Visible && rChg.Right <= rRst.Left && rRst.Right <= cardW;
            }
            return ok;
        }

        private void ChangeFolder()
        {
            using (FolderBrowserDialog fbd = new FolderBrowserDialog())
            {
                fbd.Description = "Chọn thư mục chứa file Excel/CSV thống kê cần dọn dẹp";
                if (Directory.Exists(_currentFolder))
                    fbd.SelectedPath = _currentFolder;
                if (fbd.ShowDialog(this) != DialogResult.OK) return;

                _currentFolder = fbd.SelectedPath;
                _txtFolder.Text = _currentFolder;
                bool isCustom = !string.Equals(_currentFolder.TrimEnd('\\'), _defaultFolder.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
                LayoutFolderRow(isCustom);
                ReloadFolder();
            }
        }

        private void UpdateParamControlsVisibility()
        {
            CleanupPreset p = (CleanupPreset)_cboPreset.SelectedIndex;
            _dtDay.Visible = (p == CleanupPreset.ByExactDay);
            _dtMonth.Visible = (p == CleanupPreset.ByExactMonth);
            _numYear.Visible = (p == CleanupPreset.ByExactYear);
        }

        private void ReloadFolder()
        {
            _allFiles = DataCleanupHelper.ScanExportFiles(_currentFolder, _activeFilePath);
            long totalBytes = _allFiles.Sum(f => f.SizeBytes);
            _lblFolderSummary.Text = string.Format(
                "Tổng trong thư mục: {0:N0} file ({1})",
                _allFiles.Count,
                DataCleanupHelper.FormatFileSize(totalBytes));
            UpdateParamControlsVisibility();
            ApplyPresetFilter();
        }

        private void ApplyPresetFilter()
        {
            CleanupPreset preset = (CleanupPreset)Math.Max(0, _cboPreset.SelectedIndex);
            DateTime selDate = (preset == CleanupPreset.ByExactMonth) ? _dtMonth.Value : _dtDay.Value;
            int selYear = (int)_numYear.Value;

            _displayedFiles = DataCleanupHelper.FilterFiles(
                _allFiles,
                preset,
                DateTime.Now,
                selDate,
                selYear,
                _chkKeepActive.Checked);

            _updating = true;
            _gridFiles.Rows.Clear();
            for (int i = 0; i < _displayedFiles.Count; i++)
            {
                CleanupFileItem f = _displayedFiles[i];
                string note = "";
                if (f.IsCurrentlyLoaded) note = "(Đang xem)";
                else if (f.SizeBytes == 0) note = "(File rỗng 0 B)";

                int idx = _gridFiles.Rows.Add(
                    true,
                    f.FileName,
                    f.LastWriteTime.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture),
                    DataCleanupHelper.FormatFileSize(f.SizeBytes),
                    note);
                _gridFiles.Rows[idx].Tag = f;
            }
            _updating = false;

            UpdateSelectionSummary();
        }

        private void SetAllChecked(bool check)
        {
            _updating = true;
            for (int i = 0; i < _gridFiles.Rows.Count; i++)
            {
                _gridFiles.Rows[i].Cells["Checked"].Value = check;
            }
            _updating = false;
            UpdateSelectionSummary();
        }

        private List<CleanupFileItem> GetCheckedItems()
        {
            List<CleanupFileItem> selected = new List<CleanupFileItem>();
            for (int i = 0; i < _gridFiles.Rows.Count; i++)
            {
                bool isChk = false;
                object v = _gridFiles.Rows[i].Cells["Checked"].Value;
                if (v is bool) isChk = (bool)v;
                if (isChk)
                {
                    CleanupFileItem item = _gridFiles.Rows[i].Tag as CleanupFileItem;
                    if (item != null) selected.Add(item);
                }
            }
            return selected;
        }

        private void UpdateSelectionSummary()
        {
            List<CleanupFileItem> selected = GetCheckedItems();
            long bytes = selected.Sum(f => f.SizeBytes);
            _lblSelectionSummary.Text = string.Format(
                "Sẽ xoá: {0:N0} file — Giải phóng: {1}",
                selected.Count,
                DataCleanupHelper.FormatFileSize(bytes));
            _btnDelete.Enabled = selected.Count > 0;
        }

        private void ConfirmAndDelete()
        {
            List<CleanupFileItem> selected = GetCheckedItems();
            if (selected.Count == 0) return;

            long bytes = selected.Sum(f => f.SizeBytes);
            bool hasActive = selected.Any(f => f.IsCurrentlyLoaded);
            string msg = string.Format(
                "Bạn có chắc chắn muốn XOÁ VĨNH VIỄN {0:N0} file dữ liệu?\n\n" +
                "• Thư mục: {1}\n" +
                "• Dung lượng giải phóng: {2}",
                selected.Count,
                _currentFolder,
                DataCleanupHelper.FormatFileSize(bytes));
            if (hasActive)
            {
                msg += "\n\nLưu ý: Danh sách xoá CÓ chứa file đang mở trên màn hình thống kê.";
            }
            msg += "\n\nThao tác này không thể hoàn tác!";

            DialogResult ans = MessageBox.Show(
                this,
                msg,
                "Xác nhận xoá DATA",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2);
            if (ans != DialogResult.Yes) return;

            CleanupDeleteResult res = DataCleanupHelper.DeleteFiles(selected);
            TotalDeletedCount += res.DeletedCount;
            TotalFreedBytes += res.FreedBytes;
            if (res.DeletedActiveFile) DeletedActiveFile = true;

            ReloadFolder();

            string doneMsg = string.Format(
                "Đã xoá {0:N0} file, giải phóng {1}.",
                res.DeletedCount,
                DataCleanupHelper.FormatFileSize(res.FreedBytes));
            if (res.FailedCount > 0)
            {
                doneMsg += "\n\nKhông xoá được " + res.FailedCount + " file:\n" + string.Join("\n", res.Errors.Take(5).ToArray());
                MessageBox.Show(this, doneMsg, "Hoàn tất (có lỗi)", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            else
            {
                MessageBox.Show(this, doneMsg, "Đã xoá DATA", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }
    }
}
