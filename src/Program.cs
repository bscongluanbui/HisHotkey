using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace HisHotkey
{
    static class Program
    {
        private const string MutexName = "Local\\HisHotkey_SingleInstance_eHospital";

        private const int MaxCrashLogBytes = 256 * 1024;
        private static readonly object _crashLogLock = new object();

        public static void WriteCrashLog(string logPath, string source, Exception ex)
        {
            if (string.IsNullOrEmpty(logPath)) return;
            lock (_crashLogLock)
            {
                try
                {
                    string dir = Path.GetDirectoryName(logPath);
                    if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                        Directory.CreateDirectory(dir);

                    string entry = "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "] v" +
                                   AutoUpdateManager.CurrentVersionString + " [" + (source ?? "Unknown") + "] " +
                                   (ex != null ? ex.ToString() : "(no exception details)") +
                                   Environment.NewLine + Environment.NewLine;

                    bool truncate = false;
                    if (File.Exists(logPath))
                    {
                        FileInfo fi = new FileInfo(logPath);
                        if (fi.Length + entry.Length > MaxCrashLogBytes)
                            truncate = true;
                    }

                    if (truncate)
                    {
                        string content = "[Truncated > 256KB]" + Environment.NewLine + entry;
                        File.WriteAllText(logPath, content, new UTF8Encoding(false));
                    }
                    else
                    {
                        File.AppendAllText(logPath, entry, new UTF8Encoding(false));
                    }
                }
                catch
                {
                }
            }
        }

        [DllImport("kernel32.dll")]
        private static extern bool AttachConsole(int dwProcessId);

        [STAThread]
        static int Main(string[] args)
        {
            HisQuickHistory.Win32Helper.EnablePerMonitorDpiAwareness();
            AutoUpdateManager.EnsureTlsConfigured();

            bool selfTest = false;
            bool startMinimized = false;
            bool skipUpdateApply = false;
            string updatedFromVersion = null;

            if (args != null)
            {
                for (int i = 0; i < args.Length; i++)
                {
                    if (string.Equals(args[i], "--self-test", StringComparison.OrdinalIgnoreCase))
                        selfTest = true;
                    else if (string.Equals(args[i], "--minimized", StringComparison.OrdinalIgnoreCase))
                        startMinimized = true;
                    else if (string.Equals(args[i], "--skip-update-apply", StringComparison.OrdinalIgnoreCase))
                        skipUpdateApply = true;
                    else if (args[i] != null && args[i].StartsWith("--updated-from=", StringComparison.OrdinalIgnoreCase))
                        updatedFromVersion = args[i].Substring("--updated-from=".Length).Trim();
                }
            }

            if (selfTest)
            {
                return RunSelfTest();
            }

            bool createdNew = false;
            Mutex mutex = null;
            bool alreadyRunning = false;
            try
            {
                mutex = new Mutex(true, MutexName, out createdNew);
                if (!createdNew)
                    alreadyRunning = true;
            }
            catch (UnauthorizedAccessException)
            {
                // Another instance (e.g. elevated/Admin) already holds the mutex
                alreadyRunning = true;
            }

            try
            {
                if (alreadyRunning)
                {
                    if (!startMinimized)
                    {
                        Win32Interop.ShowTopMostInfo(
                            "HIS Hotkey đã đang chạy",
                            "Phần mềm HIS Hotkey hiện đang chạy rồi (chỉ cho phép 1 tiến trình duy nhất).\n\nNhấn OK để mở lại cửa sổ đang chạy (hoặc kiểm tra biểu tượng ở khay hệ thống góc dưới bên phải).");
                        Win32Interop.NotifyExistingInstanceToShow();
                    }
                    return 0;
                }

                if (!skipUpdateApply)
                {
                    PendingUpdateMetadata stagedMeta;
                    if (AutoUpdateManager.HasValidStagedUpdate(out stagedMeta))
                    {
                        if (mutex != null)
                        {
                            if (createdNew)
                            {
                                try { mutex.ReleaseMutex(); } catch { }
                            }
                            mutex.Dispose();
                            mutex = null;
                            createdNew = false;
                        }
                        if (AutoUpdateManager.TryApplyStagedUpdateAndRelaunch(args))
                        {
                            return 0;
                        }
                        try
                        {
                            mutex = new Mutex(true, MutexName, out createdNew);
                        }
                        catch { }
                    }
                }
                AutoUpdateManager.CleanupOldBackupExeAsync();

                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
                Application.ThreadException += delegate(object s, ThreadExceptionEventArgs e)
                {
                    try { WindowCloakManager.UninstallHook(); } catch { }
                    try { Win32Interop.CleanupRemoteBuffers(); } catch { }
                    try { HisQuickHistory.Win32Helper.CleanupRemoteBuffers(); } catch { }
                    try { HisStats.Win32Helper.CleanupRemoteBuffers(); } catch { }
                    WriteCrashLog(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "crash.log"), "ThreadException", e != null ? e.Exception : null);
                };
                AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e)
                {
                    try { WindowCloakManager.UninstallHook(); } catch { }
                    try { Win32Interop.CleanupRemoteBuffers(); } catch { }
                    try { HisQuickHistory.Win32Helper.CleanupRemoteBuffers(); } catch { }
                    try { HisStats.Win32Helper.CleanupRemoteBuffers(); } catch { }
                    WriteCrashLog(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "crash.log"), "UnhandledException", e != null ? (e.ExceptionObject as Exception) : null);
                };
                AppDomain.CurrentDomain.ProcessExit += delegate
                {
                    try { WindowCloakManager.UninstallHook(); } catch { }
                    try { Win32Interop.CleanupRemoteBuffers(); } catch { }
                    try { HisQuickHistory.Win32Helper.CleanupRemoteBuffers(); } catch { }
                    try { HisStats.Win32Helper.CleanupRemoteBuffers(); } catch { }
                };

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                AppConfig cfg = AppConfig.Load();
                Application.Run(new MainForm(cfg, startMinimized, updatedFromVersion));
                if (mutex != null) GC.KeepAlive(mutex);
            }
            finally
            {
                if (mutex != null)
                {
                    if (createdNew)
                    {
                        try { mutex.ReleaseMutex(); } catch { }
                    }
                    mutex.Dispose();
                }
            }

            if (AutoUpdateManager.RestartRequestedForUpdate)
            {
                AutoUpdateManager.TryApplyStagedUpdateAndRelaunch(AutoUpdateManager.RestartArgs);
            }
            return 0;
        }

        private class MockDevice
        {
            public int Id { get; set; }
            public string Name { get; set; }
        }

        private static int RunSelfTest()
        {
            StringBuilder report = new StringBuilder();
            bool allPassed = true;

            try
            {
                // 1. Non-destructive READ-ONLY test against live eHospital
                report.AppendLine("=== 1. LIVE eHospital READ-ONLY SCAN ===");
                AppConfig cfg = new AppConfig();
                HisAutomationEngine engine = new HisAutomationEngine(cfg);
                List<HisWindowSummary> wins = engine.InspectLiveWindowsReadOnly();
                report.AppendLine("Live HIS windows detected: " + wins.Count);
                if (wins.Count == 0)
                {
                    report.AppendLine("[WARN] No live eHospital window found (maybe closed).");
                }
                else
                {
                    bool foundCore = false;
                    for (int i = 0; i < wins.Count; i++)
                    {
                        HisWindowSummary w = wins[i];
                        report.AppendLine("  PID=" + w.Pid + " Title='" + w.Title + "' Patient='" + w.PatientCode + "' Order='" + w.OrderCode + "'");
                        report.AppendLine("  ApproveBtn='" + w.ApproveButtonText + "' IsApproved=" + w.IsApproved + " HasSave=" + w.HasSaveButton + " HasView=" + w.HasViewButton + " HasDate=" + w.HasDateEntry + " HasDevice=" + w.HasDeviceCombo + " DeviceCount=" + w.DeviceCount);
                        if (w.HasSaveButton && w.HasDateEntry && w.HasDeviceCombo && w.HasViewButton && w.DeviceCount > 0)
                            foundCore = true;
                    }
                    if (!foundCore)
                    {
                        report.AppendLine("[FAIL] Live HIS window missing expected controls or device list.");
                        allPassed = false;
                    }
                    else
                    {
                        report.AppendLine("[PASS] Live eHospital controls & device list read accurately (read-only).");
                    }

                    List<string> devices = engine.RefreshDevicesNow(false);
                    report.AppendLine("Live devices fetched (" + devices.Count + "):");
                    for (int i = 0; i < devices.Count; i++)
                        report.AppendLine("  [" + i + "] " + devices[i]);
                }

                // 2. Write/click tests on an in-process mock WinForms form
                report.AppendLine("=== 2. MOCK WINFORMS AUTOMATION TESTS ===");
                bool dateOk = false;
                bool comboOk = false;
                bool clickOk = false;
                bool comboCommitted = false;
                bool comboChanged = false;
                bool dateValidated = false;
                string newDateActual = "";
                object selectedValueActual = null;

                using (Form mock = new Form())
                {
                    mock.Text = "MockHIS";
                    mock.Size = new System.Drawing.Size(420, 260);
                    mock.StartPosition = FormStartPosition.Manual;
                    mock.Location = new System.Drawing.Point(-2000, -2000);

                    Panel pnlDate = new Panel();
                    pnlDate.Name = "datNGAYKHOADULIEU";
                    pnlDate.Location = new System.Drawing.Point(10, 10);
                    pnlDate.Size = new System.Drawing.Size(180, 30);
                    mock.Controls.Add(pnlDate);

                    MaskedTextBox dateEntry = new MaskedTextBox("00/00/0000 00:00:00");
                    dateEntry.Name = "dateEntry";
                    dateEntry.Text = "22/12/2026 11:29:07";
                    dateEntry.Dock = DockStyle.Fill;
                    dateEntry.Validated += delegate { dateValidated = true; };
                    pnlDate.Controls.Add(dateEntry);

                    ComboBox cbo = new ComboBox();
                    cbo.Name = "cboThietBiA";
                    cbo.Location = new System.Drawing.Point(10, 60);
                    cbo.Size = new System.Drawing.Size(300, 26);
                    List<MockDevice> mockData = new List<MockDevice>();
                    mockData.Add(new MockDevice { Id = 1, Name = "LOGIQ P3 -Máy siêu âm màu 3 đầu dò" });
                    mockData.Add(new MockDevice { Id = 2, Name = "Xario 100 - Máy siêu âm 3 đầu dò" });
                    mockData.Add(new MockDevice { Id = 3, Name = "Máy SA  XT Versana Active GE" });
                    cbo.DisplayMember = "Name";
                    cbo.ValueMember = "Id";
                    cbo.DataSource = mockData;
                    cbo.SelectedIndex = -1;
                    cbo.SelectionChangeCommitted += delegate { comboCommitted = true; };
                    cbo.SelectedIndexChanged += delegate { comboChanged = true; };
                    mock.Controls.Add(cbo);

                    Button btn = new Button();
                    btn.Name = "LOGT_btnKhoa";
                    btn.Text = "Duyệt";
                    btn.FlatStyle = FlatStyle.Flat;
                    btn.Location = new System.Drawing.Point(10, 110);
                    btn.Size = new System.Drawing.Size(100, 36);
                    btn.Click += delegate { clickOk = true; };
                    mock.Controls.Add(btn);

                    mock.Show();
                    Application.DoEvents();

                    // Test 2a: Date increment +1 min
                    string oldVal, newVal;
                    bool incRet = Win32Interop.TryIncrementApprovalMinute(dateEntry.Handle, btn.Handle, out oldVal, out newVal);
                    Application.DoEvents();
                    newDateActual = dateEntry.Text;
                    dateOk = incRet && newDateActual == "22/12/2026 11:30:07";
                    report.AppendLine((dateOk ? "[PASS]" : "[FAIL]") + " Date +1 min: '" + oldVal + "' -> '" + newDateActual + "' (Validated=" + dateValidated + ")");
                    if (!dateOk) allPassed = false;

                    // Test 2b: Bound ComboBox selection
                    bool selRet = Win32Interop.SelectComboItem(cbo.Handle, 2);
                    Application.DoEvents();
                    selectedValueActual = cbo.SelectedValue;
                    comboOk = selRet && cbo.SelectedIndex == 2 && selectedValueActual != null && (int)selectedValueActual == 3 && comboChanged && comboCommitted;
                    report.AppendLine((comboOk ? "[PASS]" : "[FAIL]") + " Bound ComboBox: Idx=" + cbo.SelectedIndex + " SelectedValue=" + selectedValueActual + " Changed=" + comboChanged + " Committed=" + comboCommitted);
                    if (!comboOk) allPassed = false;

                    // Test 2c: Flat button click async
                    Win32Interop.ClickControlAsync(btn.Handle);
                    for (int k = 0; k < 20; k++)
                    {
                        Thread.Sleep(15);
                        Application.DoEvents();
                        if (clickOk) break;
                    }
                    report.AppendLine((clickOk ? "[PASS]" : "[FAIL]") + " Flat Button BM_CLICK async: Clicked=" + clickOk);
                    if (!clickOk) allPassed = false;

                    mock.Close();
                }

                // Test 2d: Stealth Cloaking (Fast mode) on Maximized popup keeps window layered zero-alpha yet visible & clickable
                using (Form popup = new Form())
                {
                    popup.Text = "MockReviewPopup";
                    popup.WindowState = FormWindowState.Maximized;

                    bool cloakedBtnClicked = false;
                    Button btnSign = new Button();
                    btnSign.Name = "BTNKYSOVAIN";
                    btnSign.Text = "Ký số và in";
                    btnSign.FlatStyle = FlatStyle.Flat;
                    btnSign.Location = new System.Drawing.Point(20, 20);
                    btnSign.Size = new System.Drawing.Size(120, 34);
                    btnSign.Click += delegate { cloakedBtnClicked = true; };
                    popup.Controls.Add(btnSign);

                    popup.Show();
                    Application.DoEvents();

                    bool cloakRet = WindowCloakManager.CloakWindow(popup.Handle);
                    Application.DoEvents();
                    int exAfterCloak = Win32Interop.GetWindowLong(popup.Handle, Win32Interop.GWL_EXSTYLE);
                    bool isLayered = (exAfterCloak & Win32Interop.WS_EX_LAYERED) != 0;
                    bool stillVis = Win32Interop.IsWindowVisible(popup.Handle);

                    Win32Interop.ClickControlAsync(btnSign.Handle);
                    for (int k = 0; k < 20; k++)
                    {
                        Thread.Sleep(15);
                        Application.DoEvents();
                        if (cloakedBtnClicked) break;
                    }

                    WindowCloakManager.UncloakWindow(popup.Handle);
                    Application.DoEvents();
                    int exAfterUncloak = Win32Interop.GetWindowLong(popup.Handle, Win32Interop.GWL_EXSTYLE);
                    bool restoredOk = (exAfterUncloak & Win32Interop.WS_EX_TOOLWINDOW) == 0;

                    bool cloakOk = cloakRet && isLayered && stillVis && cloakedBtnClicked && restoredOk;
                    report.AppendLine((cloakOk ? "[PASS]" : "[FAIL]") + " Fast Mode Layered Cloak: Alpha=" + cloakRet + " Layered=" + isLayered + " Vis=" + stillVis + " Clicked=" + cloakedBtnClicked + " Restored=" + restoredOk);
                    if (!cloakOk) allPassed = false;

                    popup.Close();
                }

                // 3. Test Config save/load & Hotkey formatting
                string fmt1 = AppConfig.FormatHotkey(Keys.Control, Keys.D1);
                string fmt2 = AppConfig.FormatHotkey(Keys.Control, Keys.D2);
                bool fmtOk = (fmt1 == "Ctrl + 1" && fmt2 == "Ctrl + 2");
                report.AppendLine((fmtOk ? "[PASS]" : "[FAIL]") + " Hotkey format: '" + fmt1 + "', '" + fmt2 + "'");
                if (!fmtOk) allPassed = false;

                // Test 2e: Single-instance mutex rejects duplicate acquisition
                bool m1Created = false;
                bool m2Created = false;
                string testMutexName = "Local\\HisHotkey_SelfTest_" + Guid.NewGuid().ToString("N");
                using (Mutex m1 = new Mutex(true, testMutexName, out m1Created))
                {
                    using (Mutex m2 = new Mutex(true, testMutexName, out m2Created))
                    {
                        bool singleOk = m1Created && !m2Created;
                        report.AppendLine((singleOk ? "[PASS]" : "[FAIL]") + " Single-instance mutex: FirstCreated=" + m1Created + " SecondCreated=" + m2Created);
                        if (!singleOk) allPassed = false;
                    }
                    if (m1Created)
                    {
                        try { m1.ReleaseMutex(); } catch { }
                    }
                }

                // Test 2f: CommitFocusedEditor triggers LostFocus before BM_CLICK so model receives edited text
                using (Form mockEditorForm = new Form())
                {
                    mockEditorForm.Text = "MockEditorHIS";
                    mockEditorForm.Size = new System.Drawing.Size(420, 220);
                    mockEditorForm.StartPosition = FormStartPosition.Manual;
                    mockEditorForm.Location = new System.Drawing.Point(-2000, -2000);

                    string modelMota = "FORM_MAU_BAN_DAU";
                    string savedMota = "";
                    bool lostFocusFired = false;

                    RichTextBox editor = new RichTextBox();
                    editor.Name = "richTextEntryControl1";
                    editor.Location = new System.Drawing.Point(10, 10);
                    editor.Size = new System.Drawing.Size(380, 90);
                    editor.Text = modelMota;
                    editor.LostFocus += delegate
                    {
                        lostFocusFired = true;
                        modelMota = editor.Text;
                    };
                    mockEditorForm.Controls.Add(editor);

                    Button btnLuu = new Button();
                    btnLuu.Name = "LOGT_btnLuu";
                    btnLuu.Text = "Lưu";
                    btnLuu.FlatStyle = FlatStyle.Flat;
                    btnLuu.Location = new System.Drawing.Point(10, 115);
                    btnLuu.Size = new System.Drawing.Size(100, 34);
                    btnLuu.Click += delegate
                    {
                        savedMota = modelMota;
                    };
                    mockEditorForm.Controls.Add(btnLuu);

                    mockEditorForm.Show();
                    mockEditorForm.Activate();
                    editor.Focus();
                    Application.DoEvents();

                    // Simulate user typing new findings while focus stays in editor
                    editor.Text = "KET_QUA_MOI_DA_DANH";
                    Application.DoEvents();

                    IntPtr mockHandle = mockEditorForm.Handle;
                    IntPtr btnLuuHandle = btnLuu.Handle;
                    bool commitDone = false;
                    bool commitRet = false;
                    Thread bgThread = new Thread(delegate()
                    {
                        commitRet = Win32Interop.CommitFocusedEditor(mockHandle, btnLuuHandle, 25);
                        commitDone = true;
                    });
                    bgThread.IsBackground = true;
                    bgThread.Start();

                    for (int k = 0; k < 60; k++)
                    {
                        Thread.Sleep(15);
                        Application.DoEvents();
                        if (commitDone) break;
                    }

                    Win32Interop.ClickControlAsync(btnLuuHandle);
                    for (int k = 0; k < 20; k++)
                    {
                        Thread.Sleep(15);
                        Application.DoEvents();
                        if (savedMota.Length > 0) break;
                    }

                    bool commitOk = commitDone && commitRet && lostFocusFired && savedMota == "KET_QUA_MOI_DA_DANH";
                    report.AppendLine((commitOk ? "[PASS]" : "[FAIL]") + " CommitFocusedEditor LostFocus before BM_CLICK: Commit=" + commitRet + " LostFocus=" + lostFocusFired + " Saved='" + savedMota + "'");
                    if (!commitOk) allPassed = false;

                    mockEditorForm.Close();
                }

                // Test 2g: SaveAssistEnabled default & JSON roundtrip
                AppConfig defaultCfg = new AppConfig();
                bool defaultSaOk = defaultCfg.SaveAssistEnabled;
                System.Web.Script.Serialization.JavaScriptSerializer ser = new System.Web.Script.Serialization.JavaScriptSerializer();
                defaultCfg.SaveAssistEnabled = false;
                string jsonStr = ser.Serialize(defaultCfg);
                AppConfig loadedCfg = ser.Deserialize<AppConfig>(jsonStr);
                bool roundtripSaOk = (loadedCfg != null && !loadedCfg.SaveAssistEnabled);
                AppConfig legacyCfg = ser.Deserialize<AppConfig>("{\"MasterEnabled\":true,\"HotkeyEnabled\":true}");
                bool legacySaOk = (legacyCfg != null && legacyCfg.SaveAssistEnabled);
                bool saConfigOk = defaultSaOk && roundtripSaOk && legacySaOk;
                report.AppendLine((saConfigOk ? "[PASS]" : "[FAIL]") + " SaveAssistEnabled config: Default=" + defaultSaOk + " RoundtripFalse=" + roundtripSaOk + " LegacyDefaultTrue=" + legacySaOk);
                if (!saConfigOk) allPassed = false;

                int currentPid = System.Diagnostics.Process.GetCurrentProcess().Id;

                // Test 2h: WindowCloakManager skips hidden & tiny windows and always restores live cloaked windows on EndSession(pid, false)
                using (Form hiddenForm = new Form())
                using (Form tinyForm = new Form())
                using (Form liveModal = new Form())
                {
                    hiddenForm.Size = new System.Drawing.Size(200, 150);
                    hiddenForm.CreateControl();
                    IntPtr hiddenHandle = hiddenForm.Handle;
                    bool cloakHidden = WindowCloakManager.CloakWindow(hiddenHandle);

                    tinyForm.FormBorderStyle = FormBorderStyle.None;
                    tinyForm.StartPosition = FormStartPosition.Manual;
                    tinyForm.Location = new System.Drawing.Point(-2000, -2000);
                    tinyForm.Show();
                    tinyForm.Size = new System.Drawing.Size(16, 16);
                    Application.DoEvents();
                    Win32Interop.RECT tinyRc;
                    Win32Interop.GetWindowRect(tinyForm.Handle, out tinyRc);
                    bool cloakTiny = WindowCloakManager.CloakWindow(tinyForm.Handle);

                    liveModal.Text = "MockLiveModal";
                    liveModal.StartPosition = FormStartPosition.Manual;
                    liveModal.Location = new System.Drawing.Point(100, 100);
                    liveModal.Size = new System.Drawing.Size(260, 180);
                    liveModal.Show();
                    Application.DoEvents();

                    WindowCloakManager.BeginSession(currentPid, IntPtr.Zero, new IntPtr[] { tinyForm.Handle });
                    WindowCloakManager.SweepPid(currentPid);
                    Application.DoEvents();
                    int exWhileCloaked = Win32Interop.GetWindowLong(liveModal.Handle, Win32Interop.GWL_EXSTYLE);
                    bool modalWasCloaked = (exWhileCloaked & Win32Interop.WS_EX_LAYERED) != 0 && (exWhileCloaked & Win32Interop.WS_EX_TOOLWINDOW) != 0;

                    // EndSession with uncloakRemaining=false MUST still restore any still-visible modal popup
                    WindowCloakManager.EndSession(currentPid, false);
                    Application.DoEvents();
                    int exAfterEnd = Win32Interop.GetWindowLong(liveModal.Handle, Win32Interop.GWL_EXSTYLE);
                    bool modalRestored = (exAfterEnd & Win32Interop.WS_EX_TOOLWINDOW) == 0;

                    bool test2hOk = !cloakHidden && !cloakTiny && modalWasCloaked && modalRestored;
                    report.AppendLine((test2hOk ? "[PASS]" : "[FAIL]") + " Cloak safety: SkipHidden=" + (!cloakHidden) + " SkipTiny(" + tinyRc.Width + "x" + tinyRc.Height + ")=" + (!cloakTiny) + " Cloaked=" + modalWasCloaked + " AlwaysRestored=" + modalRestored);
                    if (!test2hOk) allPassed = false;

                    tinyForm.Close();
                    liveModal.Close();
                }

                // Test 2i: Stress 10 rapid BeginSession + EndSession cycles without ObjectDisposedException
                bool stressOk = true;
                try
                {
                    for (int iter = 0; iter < 10; iter++)
                    {
                        WindowCloakManager.BeginSession(currentPid, IntPtr.Zero, null);
                        Thread.Sleep(5);
                        WindowCloakManager.EndSession(currentPid, true);
                    }
                }
                catch (Exception exStress)
                {
                    stressOk = false;
                    report.AppendLine("  Stress exception: " + exStress.Message);
                }
                report.AppendLine((stressOk ? "[PASS]" : "[FAIL]") + " Cloak session stress (10x Begin/End): Ok=" + stressOk);
                if (!stressOk) allPassed = false;

                // Test 2j: QueryFullProcessImageName, ScanWindowControls maxControls limit, CleanupRemoteBuffers
                string selfImg = Win32Interop.GetProcessImagePathFast(currentPid);
                bool imgOk = !string.IsNullOrEmpty(selfImg) && selfImg.EndsWith("HisHotkey.exe", StringComparison.OrdinalIgnoreCase);
                bool limitOk = false;
                using (Form limitForm = new Form())
                {
                    limitForm.StartPosition = FormStartPosition.Manual;
                    limitForm.Location = new System.Drawing.Point(-2000, -2000);
                    limitForm.Size = new System.Drawing.Size(300, 200);
                    for (int b = 0; b < 5; b++)
                    {
                        Button bt = new Button();
                        bt.Name = "btn" + b;
                        bt.Text = "B" + b;
                        bt.Location = new System.Drawing.Point(10, 10 + b * 28);
                        limitForm.Controls.Add(bt);
                    }
                    limitForm.Show();
                    Application.DoEvents();
                    List<HisControlInfo> capped = Win32Interop.ScanWindowControls(limitForm.Handle, currentPid, 2);
                    List<HisControlInfo> full = Win32Interop.ScanWindowControls(limitForm.Handle, currentPid);
                    limitOk = (capped.Count <= 2 && full.Count >= 5);
                    limitForm.Close();
                }
                bool cleanupOk = true;
                try { Win32Interop.CleanupRemoteBuffers(); } catch { cleanupOk = false; }
                bool test2jOk = imgOk && limitOk && cleanupOk;
                report.AppendLine((test2jOk ? "[PASS]" : "[FAIL]") + " Fast image path & Scan cap & Cleanup: Img=" + imgOk + " CapOk=" + limitOk + " Cleanup=" + cleanupOk);
                if (!test2jOk) allPassed = false;

                // Test 2k: F3 Keep-Popup hotkey default, formatting, JSON roundtrip, and legacy fallback
                AppConfig kpDefault = new AppConfig();
                bool kpDefOk = (kpDefault.HotkeySignKeepPopupKey == (int)Keys.F3 && kpDefault.HotkeySignKeepPopupModifiers == (int)Keys.None);
                string kpFmt = AppConfig.FormatHotkey((Keys)kpDefault.HotkeySignKeepPopupModifiers, (Keys)kpDefault.HotkeySignKeepPopupKey);
                bool kpFmtOk = (kpFmt == "F3");
                kpDefault.HotkeySignKeepPopupKey = (int)Keys.F4;
                kpDefault.HotkeySignKeepPopupModifiers = (int)Keys.Alt;
                AppConfig kpRoundtrip = ser.Deserialize<AppConfig>(ser.Serialize(kpDefault));
                bool kpRtOk = (kpRoundtrip != null && kpRoundtrip.HotkeySignKeepPopupKey == (int)Keys.F4 && kpRoundtrip.HotkeySignKeepPopupModifiers == (int)Keys.Alt);
                AppConfig kpLegacy = ser.Deserialize<AppConfig>("{\"MasterEnabled\":true,\"HotkeyEnabled\":true}");
                bool kpLegOk = (kpLegacy != null && kpLegacy.HotkeySignKeepPopupKey == (int)Keys.F3 && kpLegacy.HotkeySignKeepPopupModifiers == (int)Keys.None);
                bool test2kOk = kpDefOk && kpFmtOk && kpRtOk && kpLegOk;
                report.AppendLine((test2kOk ? "[PASS]" : "[FAIL]") + " KeepPopup hotkey (F3): Default=" + kpDefOk + " Fmt='" + kpFmt + "' Roundtrip=" + kpRtOk + " LegacyDefaultF3=" + kpLegOk);
                if (!test2kOk) allPassed = false;

                // Test 2l: Multi-tab visible-control preference in FindDeviceCombo and FindControlByName
                using (Form tabForm = new Form())
                {
                    tabForm.StartPosition = FormStartPosition.Manual;
                    tabForm.Location = new System.Drawing.Point(-2000, -2000);
                    tabForm.Size = new System.Drawing.Size(360, 220);

                    ComboBox hiddenCbo = new ComboBox();
                    hiddenCbo.Name = "cboThietBiA";
                    hiddenCbo.Location = new System.Drawing.Point(10, 10);
                    hiddenCbo.Visible = false;
                    tabForm.Controls.Add(hiddenCbo);

                    TextBox hiddenEntry = new TextBox();
                    hiddenEntry.Name = "Entry";
                    hiddenEntry.Location = new System.Drawing.Point(10, 45);
                    hiddenEntry.Visible = false;
                    tabForm.Controls.Add(hiddenEntry);

                    ComboBox visibleCbo = new ComboBox();
                    visibleCbo.Name = "cboThietBiA";
                    visibleCbo.Location = new System.Drawing.Point(10, 80);
                    visibleCbo.Visible = true;
                    tabForm.Controls.Add(visibleCbo);

                    TextBox visibleEntry = new TextBox();
                    visibleEntry.Name = "Entry";
                    visibleEntry.Location = new System.Drawing.Point(10, 115);
                    visibleEntry.Visible = true;
                    tabForm.Controls.Add(visibleEntry);

                    tabForm.Show();
                    Application.DoEvents();

                    List<HisControlInfo> tabCtrls = Win32Interop.ScanWindowControls(tabForm.Handle, currentPid);
                    HisControlInfo pickedCbo = HisAutomationEngine.FindDeviceCombo(tabCtrls);
                    HisControlInfo pickedEntry = HisAutomationEngine.FindControlByName(tabCtrls, "Entry");
                    bool test2lOk = (pickedCbo != null && pickedCbo.Hwnd == visibleCbo.Handle &&
                                     pickedEntry != null && pickedEntry.Hwnd == visibleEntry.Handle);
                    report.AppendLine((test2lOk ? "[PASS]" : "[FAIL]") + " Multi-tab visible preference: CboMatch=" + (pickedCbo != null && pickedCbo.Hwnd == visibleCbo.Handle) + " EntryMatch=" + (pickedEntry != null && pickedEntry.Hwnd == visibleEntry.Handle));
                    if (!test2lOk) allPassed = false;

                    tabForm.Close();
                }

                // Test 2m: TryGetComboSelectedIndex & ReadComboItems safety
                using (Form cboTestForm = new Form())
                {
                    cboTestForm.StartPosition = FormStartPosition.Manual;
                    cboTestForm.Location = new System.Drawing.Point(-2000, -2000);
                    cboTestForm.Size = new System.Drawing.Size(300, 120);

                    ComboBox cb = new ComboBox();
                    cb.Items.Add("Dev A");
                    cb.Items.Add("Dev B");
                    cb.Location = new System.Drawing.Point(10, 10);
                    cboTestForm.Controls.Add(cb);
                    cboTestForm.Show();
                    cb.SelectedIndex = 1;
                    Application.DoEvents();

                    int validIdx;
                    bool validOk = Win32Interop.TryGetComboSelectedIndex(cb.Handle, out validIdx) && validIdx == 1;
                    int invalidIdx;
                    bool invalidOk = !Win32Interop.TryGetComboSelectedIndex(IntPtr.Zero, out invalidIdx) && invalidIdx == -1;
                    List<string> readItems = Win32Interop.ReadComboItems(cb.Handle);
                    bool test2mOk = validOk && invalidOk && readItems.Count == 2;
                    report.AppendLine((test2mOk ? "[PASS]" : "[FAIL]") + " Combo safety: ValidIdx=" + validOk + " InvalidReturnsFalse=" + invalidOk + " Items=" + readItems.Count);
                    if (!test2mOk) allPassed = false;

                    cboTestForm.Close();
                }

                // Test 2n: EnsureEditorCommitted and ClickControlMouseAsync fallback fire LostFocus before Click
                using (Form fbForm = new Form())
                {
                    fbForm.Text = "MockFallbackHIS";
                    fbForm.StartPosition = FormStartPosition.Manual;
                    fbForm.Location = new System.Drawing.Point(-2000, -2000);
                    fbForm.Size = new System.Drawing.Size(420, 220);

                    string modelText = "MAU_BAN_DAU";
                    string savedText = "";
                    bool lostFired = false;

                    RichTextBox fbEditor = new RichTextBox();
                    fbEditor.Name = "richTextEntryControl1";
                    fbEditor.Location = new System.Drawing.Point(10, 10);
                    fbEditor.Size = new System.Drawing.Size(380, 90);
                    fbEditor.Text = modelText;
                    fbEditor.LostFocus += delegate
                    {
                        lostFired = true;
                        modelText = fbEditor.Text;
                    };
                    fbForm.Controls.Add(fbEditor);

                    Button fbBtn = new Button();
                    fbBtn.Name = "LOGT_btnLuu";
                    fbBtn.Text = "Lưu";
                    fbBtn.FlatStyle = FlatStyle.Flat;
                    fbBtn.Location = new System.Drawing.Point(10, 115);
                    fbBtn.Size = new System.Drawing.Size(100, 34);
                    fbBtn.Click += delegate
                    {
                        savedText = modelText;
                    };
                    fbForm.Controls.Add(fbBtn);

                    fbForm.Show();
                    fbForm.Activate();
                    fbEditor.Focus();
                    Application.DoEvents();

                    fbEditor.Text = "KET_QUA_FALLBACK_MOUSE";
                    Application.DoEvents();

                    Win32Interop.ClickControlMouseAsync(fbBtn.Handle);
                    for (int k = 0; k < 25; k++)
                    {
                        Thread.Sleep(15);
                        Application.DoEvents();
                        if (savedText.Length > 0) break;
                    }

                    bool ensureOk = Win32Interop.EnsureEditorCommitted(fbForm.Handle, fbBtn.Handle, 10);
                    bool test2nOk = lostFired && savedText == "KET_QUA_FALLBACK_MOUSE" && ensureOk;
                    report.AppendLine((test2nOk ? "[PASS]" : "[FAIL]") + " Editor fallback mouse click & EnsureEditorCommitted: LostFocus=" + lostFired + " Saved='" + savedText + "' EnsureOk=" + ensureOk);
                    if (!test2nOk) allPassed = false;

                    fbForm.Close();
                }

                // 4. Integrated Quick History tests
                report.AppendLine("=== 4. INTEGRATED QUICK HISTORY TESTS ===");
                report.AppendLine("  SystemDpiScale=" + HisQuickHistory.Win32Helper.GetSystemDpiScale());

                HisQuickHistory.HistoryConfig qOrig = new HisQuickHistory.HistoryConfig
                {
                    DisplayMode = HisQuickHistory.HistoryDisplayMode.Collapsed,
                    BackdropStyle = HisQuickHistory.OverlayBackdropStyle.Transparent,
                    BackgroundOpacityPercent = 18,
                    HoverOpacityPercent = 90,
                    EnableSieuAm = true,
                    EnableXQuang = true,
                    EnableCT = true,
                    EnableMRI = true,
                    ExcludeCurrentExam = true
                };
                HisQuickHistory.HistoryConfig qBack = HisQuickHistory.HistoryConfig.Deserialize(qOrig.Serialize());
                bool qCfgOk = qBack.DisplayMode == HisQuickHistory.HistoryDisplayMode.Collapsed &&
                              qBack.BackgroundOpacityPercent == 18 &&
                              qBack.ExcludeCurrentExam;
                report.AppendLine((qCfgOk ? "[PASS]" : "[FAIL]") + " QuickHistory HistoryConfig JSON roundtrip");
                if (!qCfgOk) allPassed = false;

                List<HisQuickHistory.CdhaRecord> qList = new List<HisQuickHistory.CdhaRecord>
                {
                    new HisQuickHistory.CdhaRecord { Modality = HisQuickHistory.ModalityGroup.SieuAmKhac, ServiceName = "Siêu âm Doppler động mạch cảnh", Conclusion = "", ApproveTimeRaw = "", RequestDateRaw = "12/28/2026 12:00:00 AM", RequestDate = HisQuickHistory.ModalityClassifier.TryParseHisDate("12/28/2026 12:00:00 AM"), RowIndex = 1 },
                    new HisQuickHistory.CdhaRecord { Modality = HisQuickHistory.ModalityGroup.SieuAmKhac, ServiceName = "Siêu âm ổ bụng", Conclusion = "Gan nhiễm mỡ", ApproveTimeRaw = "23/12/2026 17:59:02", ApproveTime = HisQuickHistory.ModalityClassifier.TryParseHisDate("23/12/2026 17:59:02"), DoctorName = "BS A", RowIndex = 2 },
                    new HisQuickHistory.CdhaRecord { Modality = HisQuickHistory.ModalityGroup.XQuang, ServiceName = "Phổi thẳng (KTS)", Conclusion = "Bình thường", ApproveTimeRaw = "23/12/2026 17:58:00", ApproveTime = HisQuickHistory.ModalityClassifier.TryParseHisDate("23/12/2026 17:58:00"), RowIndex = 3 },
                    new HisQuickHistory.CdhaRecord { Modality = HisQuickHistory.ModalityGroup.NoiSoi, ServiceName = "Nội soi dạ dày", Conclusion = "Viêm hang vị", ApproveTimeRaw = "22/12/2026 09:00:00", ApproveTime = HisQuickHistory.ModalityClassifier.TryParseHisDate("22/12/2026 09:00:00"), RowIndex = 4 },
                    new HisQuickHistory.CdhaRecord { Modality = HisQuickHistory.ModalityGroup.DienTim, ServiceName = "Đo điện tâm đồ", Conclusion = "Nhịp xoang", ApproveTimeRaw = "28/12/2026 08:00:00", ApproveTime = HisQuickHistory.ModalityClassifier.TryParseHisDate("28/12/2026 08:00:00"), RowIndex = 5 }
                };
                HisQuickHistory.ActiveCaseContext qCtx = new HisQuickHistory.ActiveCaseContext
                {
                    Modality = HisQuickHistory.ModalityGroup.SieuAmKhac,
                    ServiceName = "Siêu âm Doppler động mạch cảnh",
                    IsApproved = false,
                    RequestDateText = "28/12/2026 07:50:00"
                };
                HisQuickHistory.HistoryBuckets qBuckets = HisQuickHistory.ModalityClassifier.BuildDisplayBuckets(qList, qCtx, true);
                bool qFilterOk = qList[0].IsCurrentCase &&
                                 qBuckets.PrimaryMatches.Count == 0 &&
                                 qBuckets.RelatedUltrasound.Count == 1 &&
                                 qBuckets.AllRecords.Count == 3;
                report.AppendLine((qFilterOk ? "[PASS]" : "[FAIL]") + " QuickHistory filter (exclude unapproved current + exclude DienTim + separate SA subtype): Prim=" + qBuckets.PrimaryMatches.Count + " Rel=" + qBuckets.RelatedUltrasound.Count + " All=" + qBuckets.AllRecords.Count);
                if (!qFilterOk) allPassed = false;

                // Subtype priority & taxonomy tests
                List<HisQuickHistory.CdhaRecord> usHist = new List<HisQuickHistory.CdhaRecord>
                {
                    new HisQuickHistory.CdhaRecord { Modality = HisQuickHistory.ModalityGroup.SieuAmKhac, ServiceName = "Siêu âm ổ bụng (gan mật, tụy, lách, thận, bàng quang)", Conclusion = "Gan bình thường", ApproveTimeRaw = "28/12/2026 10:43:00", ApproveTime = HisQuickHistory.ModalityClassifier.TryParseHisDate("28/12/2026 10:43:00"), RowIndex = 1 },
                    new HisQuickHistory.CdhaRecord { Modality = HisQuickHistory.ModalityGroup.SieuAmKhac, ServiceName = "Siêu âm tử cung buồng trứng qua đường âm đạo", Conclusion = "Tử cung bình thường", ApproveTimeRaw = "15/08/2026 09:00:00", ApproveTime = HisQuickHistory.ModalityClassifier.TryParseHisDate("15/08/2026 09:00:00"), RowIndex = 2 },
                    new HisQuickHistory.CdhaRecord { Modality = HisQuickHistory.ModalityGroup.SieuAmKhac, ServiceName = "Siêu âm tuyến vú hai bên", Conclusion = "BIRADS 2", ApproveTimeRaw = "10/06/2026 08:30:00", ApproveTime = HisQuickHistory.ModalityClassifier.TryParseHisDate("10/06/2026 08:30:00"), RowIndex = 3 }
                };
                HisQuickHistory.ActiveCaseContext ctxBreast = new HisQuickHistory.ActiveCaseContext
                {
                    Modality = HisQuickHistory.ModalityGroup.SieuAmKhac,
                    ServiceName = "Siêu âm tuyến vú hai bên",
                    IsApproved = false,
                    RequestDateText = "28/12/2026 11:00:00"
                };
                HisQuickHistory.HistoryBuckets bBreast = HisQuickHistory.ModalityClassifier.BuildDisplayBuckets(usHist, ctxBreast, true);
                bool breastOk = bBreast.PrimaryMatches.Count == 1 &&
                                bBreast.PrimaryMatches[0].ShortDateText == "10/06/2026" &&
                                bBreast.RelatedUltrasound.Count == 2 &&
                                bBreast.RelatedUltrasound[0].ShortDateText == "28/12/2026" &&
                                bBreast.RelatedUltrasound[1].ShortDateText == "15/08/2026" &&
                                HisQuickHistory.ModalityClassifier.GetContextBadge(ctxBreast) == "SA tuyến vú";
                report.AppendLine((breastOk ? "[PASS]" : "[FAIL]") + " Subtype priority: SA tuyen vu prioritizes older SA tuyen vu over newer SA bung (Badge=" + HisQuickHistory.ModalityClassifier.GetContextBadge(ctxBreast) + ")");
                if (!breastOk) allPassed = false;

                // Abdomen matches both ổ bụng and hệ tiết niệu; excludes vú and đầu dò
                List<HisQuickHistory.CdhaRecord> abdHist = new List<HisQuickHistory.CdhaRecord>
                {
                    new HisQuickHistory.CdhaRecord { Modality = HisQuickHistory.ModalityGroup.SieuAmKhac, ServiceName = "Siêu âm hệ tiết niệu", Conclusion = "Thận bình thường", ApproveTimeRaw = "01/11/2026 09:00:00", ApproveTime = HisQuickHistory.ModalityClassifier.TryParseHisDate("01/11/2026 09:00:00"), RowIndex = 1 },
                    new HisQuickHistory.CdhaRecord { Modality = HisQuickHistory.ModalityGroup.SieuAmKhac, ServiceName = "Siêu âm màu (bụng: u, sỏi, nang...)", Conclusion = "Gan nhiễm mỡ", ApproveTimeRaw = "05/09/2026 08:00:00", ApproveTime = HisQuickHistory.ModalityClassifier.TryParseHisDate("05/09/2026 08:00:00"), RowIndex = 2 },
                    new HisQuickHistory.CdhaRecord { Modality = HisQuickHistory.ModalityGroup.SieuAmKhac, ServiceName = "Siêu âm tuyến vú hai bên", Conclusion = "BIRADS 1", ApproveTimeRaw = "20/12/2026 08:00:00", ApproveTime = HisQuickHistory.ModalityClassifier.TryParseHisDate("20/12/2026 08:00:00"), RowIndex = 3 },
                    new HisQuickHistory.CdhaRecord { Modality = HisQuickHistory.ModalityGroup.SieuAmKhac, ServiceName = "Siêu âm tử cung buồng trứng qua đường âm đạo", Conclusion = "BT", ApproveTimeRaw = "21/12/2026 08:00:00", ApproveTime = HisQuickHistory.ModalityClassifier.TryParseHisDate("21/12/2026 08:00:00"), RowIndex = 4 }
                };
                HisQuickHistory.ActiveCaseContext ctxAbd = new HisQuickHistory.ActiveCaseContext
                {
                    Modality = HisQuickHistory.ModalityGroup.SieuAmKhac,
                    ServiceName = "Siêu âm ổ bụng (gan mật, tụy, lách, thận, bàng quang)",
                    IsApproved = false,
                    RequestDateText = "28/12/2026 11:00:00"
                };
                HisQuickHistory.HistoryBuckets bAbd = HisQuickHistory.ModalityClassifier.BuildDisplayBuckets(abdHist, ctxAbd, true);
                bool abdOk = bAbd.PrimaryMatches.Count == 2 &&
                             bAbd.RelatedUltrasound.Count == 2 &&
                             HisQuickHistory.ModalityClassifier.GetContextBadge(ctxAbd) == "SA bụng";
                report.AppendLine((abdOk ? "[PASS]" : "[FAIL]") + " Subtype priority: SA bung matches bung/mau bung/tiet nieu, separates vu/dau do");
                if (!abdOk) allPassed = false;

                // All 4 OB ultrasound types grouped under SA thai vs SA dau do
                List<HisQuickHistory.CdhaRecord> obGynHist = new List<HisQuickHistory.CdhaRecord>
                {
                    new HisQuickHistory.CdhaRecord { Modality = HisQuickHistory.ModalityGroup.SieuAmKhac, ServiceName = "Siêu âm thai (thai, nhau thai, nước ối)", Conclusion = "Thai 20 tuần", ApproveTimeRaw = "10/11/2026 09:00:00", ApproveTime = HisQuickHistory.ModalityClassifier.TryParseHisDate("10/11/2026 09:00:00"), RowIndex = 1 },
                    new HisQuickHistory.CdhaRecord { Modality = HisQuickHistory.ModalityGroup.SieuAmKhac, ServiceName = "Siêu âm Doppler thai nhi", Conclusion = "Doppler BT", ApproveTimeRaw = "11/11/2026 09:00:00", ApproveTime = HisQuickHistory.ModalityClassifier.TryParseHisDate("11/11/2026 09:00:00"), RowIndex = 2 },
                    new HisQuickHistory.CdhaRecord { Modality = HisQuickHistory.ModalityGroup.SieuAmKhac, ServiceName = "Siêu âm 3D/4D thai nhi", Conclusion = "Hình thái BT", ApproveTimeRaw = "12/11/2026 09:00:00", ApproveTime = HisQuickHistory.ModalityClassifier.TryParseHisDate("12/11/2026 09:00:00"), RowIndex = 3 },
                    new HisQuickHistory.CdhaRecord { Modality = HisQuickHistory.ModalityGroup.SieuAmKhac, ServiceName = "Siêu âm đo độ mờ da gáy", Conclusion = "NT 1.2mm", ApproveTimeRaw = "13/11/2026 09:00:00", ApproveTime = HisQuickHistory.ModalityClassifier.TryParseHisDate("13/11/2026 09:00:00"), RowIndex = 4 },
                    new HisQuickHistory.CdhaRecord { Modality = HisQuickHistory.ModalityGroup.SieuAmKhac, ServiceName = "Siêu âm tử cung buồng trứng qua đường âm đạo", Conclusion = "Tử cung BT", ApproveTimeRaw = "15/11/2026 09:00:00", ApproveTime = HisQuickHistory.ModalityClassifier.TryParseHisDate("15/11/2026 09:00:00"), RowIndex = 5 },
                    new HisQuickHistory.CdhaRecord { Modality = HisQuickHistory.ModalityGroup.SieuAmKhac, ServiceName = "Siêu âm đầu dò (đo chiều dài kênh cổ tử cung)", Conclusion = "CTC 35mm", ApproveTimeRaw = "20/11/2026 09:00:00", ApproveTime = HisQuickHistory.ModalityClassifier.TryParseHisDate("20/11/2026 09:00:00"), RowIndex = 6 },
                    new HisQuickHistory.CdhaRecord { Modality = HisQuickHistory.ModalityGroup.SieuAmKhac, ServiceName = "Siêu âm ổ bụng", Conclusion = "BT", ApproveTimeRaw = "25/11/2026 09:00:00", ApproveTime = HisQuickHistory.ModalityClassifier.TryParseHisDate("25/11/2026 09:00:00"), RowIndex = 7 }
                };
                HisQuickHistory.ActiveCaseContext ctxThai = new HisQuickHistory.ActiveCaseContext
                {
                    Modality = HisQuickHistory.ModalityGroup.SieuAmKhac,
                    ServiceName = "Siêu âm thai (thai, nhau thai, nước ối)",
                    IsApproved = false,
                    RequestDateText = "28/12/2026 11:00:00"
                };
                HisQuickHistory.ActiveCaseContext ctxDauDo = new HisQuickHistory.ActiveCaseContext
                {
                    Modality = HisQuickHistory.ModalityGroup.SieuAmKhac,
                    ServiceName = "Siêu âm tử cung buồng trứng qua đường âm đạo",
                    IsApproved = false,
                    RequestDateText = "28/12/2026 11:00:00"
                };
                HisQuickHistory.HistoryBuckets bThai = HisQuickHistory.ModalityClassifier.BuildDisplayBuckets(obGynHist, ctxThai, true);
                HisQuickHistory.HistoryBuckets bDauDo = HisQuickHistory.ModalityClassifier.BuildDisplayBuckets(obGynHist, ctxDauDo, true);
                bool obGynOk = bThai.PrimaryMatches.Count == 4 && bThai.RelatedUltrasound.Count == 3 &&
                               HisQuickHistory.ModalityClassifier.GetContextBadge(ctxThai) == "SA thai" &&
                               bDauDo.PrimaryMatches.Count == 2 && bDauDo.RelatedUltrasound.Count == 5 &&
                               HisQuickHistory.ModalityClassifier.GetContextBadge(ctxDauDo) == "SA đầu dò";
                report.AppendLine((obGynOk ? "[PASS]" : "[FAIL]") + " Subtype separation: SA thai (4 grouped) vs SA dau do (2 grouped)");
                if (!obGynOk) allPassed = false;

                // Vascular subtype separation: chi duoi vs mach canh vs chi tren vs FAV
                List<HisQuickHistory.CdhaRecord> vascHist = new List<HisQuickHistory.CdhaRecord>
                {
                    new HisQuickHistory.CdhaRecord { Modality = HisQuickHistory.ModalityGroup.SieuAmKhac, ServiceName = "Siêu âm Doppler động mạch, tĩnh mạch chi dưới", Conclusion = "Suy van nhẹ", ApproveTimeRaw = "01/12/2026 08:00:00", ApproveTime = HisQuickHistory.ModalityClassifier.TryParseHisDate("01/12/2026 08:00:00"), RowIndex = 1 },
                    new HisQuickHistory.CdhaRecord { Modality = HisQuickHistory.ModalityGroup.SieuAmKhac, ServiceName = "Siêu âm Doppler động mạch cảnh", Conclusion = "Không hẹp", ApproveTimeRaw = "10/12/2026 08:00:00", ApproveTime = HisQuickHistory.ModalityClassifier.TryParseHisDate("10/12/2026 08:00:00"), RowIndex = 2 },
                    new HisQuickHistory.CdhaRecord { Modality = HisQuickHistory.ModalityGroup.SieuAmKhac, ServiceName = "Siêu âm Doppler mạch máu chi trên", Conclusion = "Thông thoáng", ApproveTimeRaw = "12/12/2026 08:00:00", ApproveTime = HisQuickHistory.ModalityClassifier.TryParseHisDate("12/12/2026 08:00:00"), RowIndex = 3 },
                    new HisQuickHistory.CdhaRecord { Modality = HisQuickHistory.ModalityGroup.SieuAmKhac, ServiceName = "Siêu âm cầu nối động mạch tĩnh mạch", Conclusion = "FAV hoạt động tốt", ApproveTimeRaw = "15/12/2026 08:00:00", ApproveTime = HisQuickHistory.ModalityClassifier.TryParseHisDate("15/12/2026 08:00:00"), RowIndex = 4 }
                };
                HisQuickHistory.ActiveCaseContext ctxChiDuoi = new HisQuickHistory.ActiveCaseContext
                {
                    Modality = HisQuickHistory.ModalityGroup.SieuAmKhac,
                    ServiceName = "Siêu âm Doppler động mạch, tĩnh mạch chi dưới",
                    IsApproved = false,
                    RequestDateText = "28/12/2026 11:00:00"
                };
                HisQuickHistory.ActiveCaseContext ctxFav = new HisQuickHistory.ActiveCaseContext
                {
                    Modality = HisQuickHistory.ModalityGroup.SieuAmKhac,
                    ServiceName = "Siêu âm cầu nối động mạch tĩnh mạch",
                    IsApproved = false,
                    RequestDateText = "28/12/2026 11:00:00"
                };
                HisQuickHistory.HistoryBuckets bChiDuoi = HisQuickHistory.ModalityClassifier.BuildDisplayBuckets(vascHist, ctxChiDuoi, true);
                HisQuickHistory.HistoryBuckets bFav = HisQuickHistory.ModalityClassifier.BuildDisplayBuckets(vascHist, ctxFav, true);
                bool vascOk = bChiDuoi.PrimaryMatches.Count == 1 && bChiDuoi.RelatedUltrasound.Count == 3 &&
                              HisQuickHistory.ModalityClassifier.GetContextBadge(ctxChiDuoi) == "SA MM chi dưới" &&
                              bFav.PrimaryMatches.Count == 1 && bFav.RelatedUltrasound.Count == 3 &&
                              HisQuickHistory.ModalityClassifier.GetContextBadge(ctxFav) == "FAV";
                report.AppendLine((vascOk ? "[PASS]" : "[FAIL]") + " Vascular separation: chi duoi vs mach canh vs chi tren vs FAV");
                if (!vascOk) allPassed = false;

                // All 20 real hospital service names from sa.xlsx + SA tim + regressions
                string[,] saCases = new string[,]
                {
                    { "Siêu âm ổ bụng (gan mật, tụy, lách, thận, bàng quang)", "obung", "SA bụng" },
                    { "Siêu âm màu (bụng: u, sỏi, nang...)", "obung", "SA bụng" },
                    { "Siêu âm tử cung buồng trứng qua đường âm đạo", "daudo", "SA đầu dò" },
                    { "Siêu âm đầu dò (đo chiều dài kênh cổ tử cung)", "daudo", "SA đầu dò" },
                    { "Siêu âm thai (thai, nhau thai, nước ối)", "thai", "SA thai" },
                    { "Siêu âm Doppler thai nhi", "thai", "SA thai" },
                    { "Siêu âm 3D/4D thai nhi", "thai", "SA thai" },
                    { "Siêu âm đo độ mờ da gáy", "thai", "SA thai" },
                    { "Siêu âm Doppler động mạch, tĩnh mạch chi dưới", "machchiduoi", "SA MM chi dưới" },
                    { "Siêu âm Doppler mạch máu chi trên", "machchitren", "SA MM chi trên" },
                    { "Siêu âm Doppler động mạch cảnh", "machcanh", "SA mạch cảnh" },
                    { "Siêu âm Doppler mạch máu thận", "machmau", "SA MM" },
                    { "Siêu âm cầu nối động mạch tĩnh mạch", "fav", "FAV" },
                    { "Siêu âm đinh lượng xơ gan", "xogan", "SA xơ gan" },
                    { "Siêu âm phần mềm (da, tổ chức dưới da, cơ….)", "phanmem", "SA phần mềm" },
                    { "Siêu âm màu (phần mềm)", "phanmem", "SA phần mềm" },
                    { "Siêu âm gân gót", "phanmem", "SA phần mềm" },
                    { "Siêu âm tuyến giáp", "giap", "SA tuyến giáp" },
                    { "Siêu âm màu (tuyến giáp)", "giap", "SA tuyến giáp" },
                    { "Siêu âm tuyến vú hai bên", "vu", "SA tuyến vú" },
                    { "Siêu âm màu tuyến vú hai bên", "vu", "SA tuyến vú" },
                    { "Siêu âm Doppler tinh hoàn, mào tinh hoàn hai bên", "biu", "SA bìu" },
                    { "Siêu âm màng phổi hai bên", "phoi", "SA phổi" },
                    { "Siêu âm Doppler màu tim", "tim", "SA tim" },
                    { "Siêu âm phần mềm cạnh cổ", "phanmem", "SA phần mềm" }
                };
                bool saAllOk = true;
                for (int sc = 0; sc < saCases.GetLength(0); sc++)
                {
                    string svc = saCases[sc, 0];
                    string expKey = saCases[sc, 1];
                    string expBadge = saCases[sc, 2];
                    HisQuickHistory.ModalityGroup mg = HisQuickHistory.ModalityClassifier.ClassifyHistoryRow("SIÊU ÂM", svc);
                    string gotKey = HisQuickHistory.ModalityClassifier.ExtractSubOrganKey(svc);
                    string gotBadge = HisQuickHistory.ModalityClassifier.GetSubOrganShortLabel(mg, gotKey);
                    if (gotKey != expKey || gotBadge != expBadge)
                    {
                        saAllOk = false;
                        report.AppendLine("  [MISMATCH] '" + svc + "' -> got key='" + gotKey + "' badge='" + gotBadge + "' (expected key='" + expKey + "' badge='" + expBadge + "')");
                    }
                }
                report.AppendLine((saAllOk ? "[PASS]" : "[FAIL]") + " All 20 sa.xlsx services + SA tim + regressions (" + saCases.GetLength(0) + " cases)");
                if (!saAllOk) allPassed = false;

                using (HisQuickHistory.TransparentConclusionOverlay qOv = new HisQuickHistory.TransparentConclusionOverlay(new HisQuickHistory.HistoryConfig()))
                using (System.Drawing.Bitmap bmpOv = qOv.RenderToBitmapForTest(400, 126, qOrig, vascHist[0], false))
                {
                    bool ovOk = bmpOv.PixelFormat == System.Drawing.Imaging.PixelFormat.Format32bppPArgb &&
                                bmpOv.GetPixel(200, 63).A >= 6 &&
                                bmpOv.GetPixel(0, 0).A == 0;
                    report.AppendLine((ovOk ? "[PASS]" : "[FAIL]") + " QuickHistory transparent 32bpp PArgb overlay render");
                    if (!ovOk) allPassed = false;
                }

                using (HisQuickHistory.HistoryDropdownPopup qDd = new HisQuickHistory.HistoryDropdownPopup())
                {
                    qDd.SetData(bChiDuoi, HisQuickHistory.ModalityGroup.SieuAmKhac, "SA MM chi dưới", false, bChiDuoi.PrimaryMatches[0]);
                    using (System.Drawing.Bitmap ddBmp = qDd.RenderSnapshotForTest(520, 160))
                    {
                        int nonWhite = 0, darkPx = 0;
                        for (int py = 0; py < ddBmp.Height; py++)
                        {
                            for (int px = 0; px < ddBmp.Width; px++)
                            {
                                System.Drawing.Color c = ddBmp.GetPixel(px, py);
                                if (c.R < 245 || c.G < 245 || c.B < 245) nonWhite++;
                                if (c.R < 90 && c.G < 90 && c.B < 110) darkPx++;
                            }
                        }
                        bool ddOk = nonWhite > 5000 && darkPx > 200;
                        report.AppendLine((ddOk ? "[PASS]" : "[FAIL]") + " QuickHistory dropdown render (SA mach mau chi duoi + FAV): nonWhite=" + nonWhite + " dark=" + darkPx);
                        if (!ddOk) allPassed = false;
                    }
                }

                // 5. Audit hardening & patient identity tests
                report.AppendLine("=== 5. AUDIT HARDENING & MA Y TE IDENTITY TESTS ===");

                // 5a. Strict Mã y tế + demographics verification (same-name & prefix rejections)
                bool codeMatchOk =
                    HisQuickHistory.ModalityClassifier.PatientCodesMatch(" 260027403 ", "260027403") &&
                    !HisQuickHistory.ModalityClassifier.PatientCodesMatch("123456", "1234560") &&
                    !HisQuickHistory.ModalityClassifier.PatientCodesMatch("", "260027403") &&
                    HisQuickHistory.ModalityClassifier.ExtractBirthYear("12/04/1974") == "1974" &&
                    HisQuickHistory.ModalityClassifier.ExtractBirthYear("1974") == "1974" &&
                    !HisQuickHistory.ModalityClassifier.NamesMatchExact("LÊ AN", "LÊ ANH TUẤN");

                HisQuickHistory.ActiveCaseContext ctxHung74 = new HisQuickHistory.ActiveCaseContext
                {
                    PatientCode = "26001111",
                    PatientName = "NGUYỄN VĂN HÙNG",
                    PatientBirthYear = "12/04/1974",
                    PatientGender = "Nam",
                    PatientAddress = "145/21 Điện Biên Phủ, Phường Thạnh Mỹ Tây, TP.HCM"
                };
                bool sameNameDiffBirthOk =
                    !HisQuickHistory.ModalityClassifier.DemographicsMatchStrict("NGUYỄN VĂN HÙNG", "1985", "Nam", "145/21 Điện Biên Phủ, Phường Thạnh Mỹ Tây, TP.HCM", ctxHung74) &&
                    !HisQuickHistory.ModalityClassifier.DemographicsMatchStrict("NGUYỄN VĂN HÙNG", "1974", "Nam", "99 Xô Viết Nghệ Tĩnh, Bình Thạnh", ctxHung74) &&
                    HisQuickHistory.ModalityClassifier.DemographicsMatchStrict("NGUYỄN VĂN HÙNG", "1974", "Nam", "145/21 Điện Biên Phủ...", ctxHung74);

                bool idTestOk = codeMatchOk && sameNameDiffBirthOk;
                report.AppendLine((idTestOk ? "[PASS]" : "[FAIL]") + " Strict Ma y te & same-name demographic verification");
                if (!idTestOk) allPassed = false;

                // 5b. IsSuccessApprovalMessage regression
                bool appMsgOk =
                    HisAutomationEngine.IsSuccessApprovalMessage("Duyệt thành công") &&
                    !HisAutomationEngine.IsSuccessApprovalMessage("Duyệt không thành công") &&
                    !HisAutomationEngine.IsSuccessApprovalMessage("Lỗi: duyệt không thành công") &&
                    !HisAutomationEngine.IsSuccessApprovalMessage("Không thể duyệt thành công lúc này");
                report.AppendLine((appMsgOk ? "[PASS]" : "[FAIL]") + " IsSuccessApprovalMessage rejects failure text");
                if (!appMsgOk) allPassed = false;

                // 5c. Siêu âm tim thai consistency between ClassifyHistoryRow & ExtractSubOrganKey
                HisQuickHistory.ModalityGroup ttMod = HisQuickHistory.ModalityClassifier.ClassifyHistoryRow("SIÊU ÂM", "Siêu âm tim thai");
                string ttKey = HisQuickHistory.ModalityClassifier.ExtractSubOrganKey("Siêu âm tim thai");
                string ttBadge = HisQuickHistory.ModalityClassifier.GetSubOrganShortLabel(ttMod, ttKey);
                bool ttOk = (ttMod == HisQuickHistory.ModalityGroup.SieuAmKhac && ttKey == "thai" && ttBadge == "SA thai");
                report.AppendLine((ttOk ? "[PASS]" : "[FAIL]") + " 'Siêu âm tim thai' consistency: Mod=" + ttMod + " Key=" + ttKey + " Badge=" + ttBadge);
                if (!ttOk) allPassed = false;

                // 5d. Overlay dirty-check & 50x GDI render stress (no StringFormat leak / exception)
                bool ovStressOk = true;
                try
                {
                    using (HisQuickHistory.TransparentConclusionOverlay stressOv = new HisQuickHistory.TransparentConclusionOverlay(new HisQuickHistory.HistoryConfig()))
                    {
                        for (int r = 0; r < 50; r++)
                        {
                            stressOv.SetRecord(vascHist[0], 0, 1, false, 1, "");
                            using (System.Drawing.Bitmap sb = stressOv.RenderToBitmapForTest(380, 126, qOrig, vascHist[0], (r % 2 == 0)))
                            {
                                if (sb.Width != 380) ovStressOk = false;
                            }
                        }
                    }
                }
                catch (Exception exOv)
                {
                    ovStressOk = false;
                    report.AppendLine("  Overlay stress error: " + exOv.Message);
                }
                report.AppendLine((ovStressOk ? "[PASS]" : "[FAIL]") + " Overlay dirty-check & 50x GDI+ render stress");
                if (!ovStressOk) allPassed = false;

                // 5e. ScopedAutocompleteCloak 10x create/dispose stress + PIN/Password dialog exemption
                bool cloakHardOk = true;
                try
                {
                    HisQuickHistory.Win32Helper.RECT dummyAnchor = new HisQuickHistory.Win32Helper.RECT { Left = 100, Top = 100, Right = 220, Bottom = 126 };
                    for (int ci = 0; ci < 10; ci++)
                    {
                        using (HisQuickHistory.ScopedAutocompleteCloak sc = new HisQuickHistory.ScopedAutocompleteCloak(currentPid, IntPtr.Zero, dummyAnchor))
                        {
                            sc.SweepNow();
                        }
                    }

                    using (Form pinForm = new Form())
                    {
                        pinForm.Text = "Xác nhận thông tin";
                        pinForm.StartPosition = FormStartPosition.Manual;
                        pinForm.Location = new System.Drawing.Point(-2000, -2000);
                        pinForm.Size = new System.Drawing.Size(280, 140);
                        TextBox pwdBox = new TextBox();
                        pwdBox.UseSystemPasswordChar = true;
                        pwdBox.Location = new System.Drawing.Point(20, 20);
                        pwdBox.Size = new System.Drawing.Size(200, 24);
                        pinForm.Controls.Add(pwdBox);
                        pinForm.Show();
                        Application.DoEvents();

                        bool detectedPin = Win32Interop.IsSensitivePinOrPasswordDialog(pinForm.Handle);
                        bool cloakRefused = !WindowCloakManager.CloakWindow(pinForm.Handle);
                        cloakHardOk = detectedPin && cloakRefused;
                        pinForm.Close();
                    }
                }
                catch (Exception exCl)
                {
                    cloakHardOk = false;
                    report.AppendLine("  Cloak hardening error: " + exCl.Message);
                }
                report.AppendLine((cloakHardOk ? "[PASS]" : "[FAIL]") + " ScopedAutocompleteCloak 10x stress & ES_PASSWORD PIN dialog exemption");
                if (!cloakHardOk) allPassed = false;

                // 5f. Atomic Config Save (preserve existing user config bytes)
                bool atomicOk = true;
                try
                {
                    string cfgPath = AppConfig.ConfigPath;
                    string hCfgPath = HisQuickHistory.HistoryConfig.ConfigPath;
                    string bakCfg = File.Exists(cfgPath) ? File.ReadAllText(cfgPath, Encoding.UTF8) : null;
                    string bakHCfg = File.Exists(hCfgPath) ? File.ReadAllText(hCfgPath, Encoding.UTF8) : null;
                    try
                    {
                        AppConfig aTest = AppConfig.Load();
                        aTest.Save();
                        HisQuickHistory.HistoryConfig hTest = HisQuickHistory.HistoryConfig.Load();
                        hTest.Save();
                        atomicOk = File.Exists(cfgPath) && !File.Exists(cfgPath + ".tmp") &&
                                   File.Exists(hCfgPath) && !File.Exists(hCfgPath + ".tmp");
                    }
                    finally
                    {
                        if (bakCfg != null) File.WriteAllText(cfgPath, bakCfg, Encoding.UTF8);
                        if (bakHCfg != null) File.WriteAllText(hCfgPath, bakHCfg, Encoding.UTF8);
                    }
                }
                catch (Exception exAt)
                {
                    atomicOk = false;
                    report.AppendLine("  Atomic save error: " + exAt.Message);
                }
                report.AppendLine((atomicOk ? "[PASS]" : "[FAIL]") + " Atomic config save (no .tmp leftover)");
                if (!atomicOk) allPassed = false;

                // 5g. Strict Approval Gate before signing & fast DebounceMs defaults
                bool gateOk =
                    HisAutomationEngine.IsStrictlyApprovedState("Bỏ duyệt", "") &&
                    HisAutomationEngine.IsStrictlyApprovedState("Hủy duyệt", "") &&
                    !HisAutomationEngine.IsStrictlyApprovedState("Duyệt", "") &&
                    !HisAutomationEngine.IsStrictlyApprovedState("Duyệt", "BS A - 29/12/2026") &&
                    !HisAutomationEngine.IsStrictlyApprovedState("", "BS A") &&
                    !HisAutomationEngine.IsStrictlyApprovedState("", "");
                HisQuickHistory.HistoryConfig defFastCfg = new HisQuickHistory.HistoryConfig();
                HisQuickHistory.HistoryConfig lowClampCfg = new HisQuickHistory.HistoryConfig { DebounceMs = 10 };
                lowClampCfg.ClampValues();
                bool speedCfgOk = (defFastCfg.DebounceMs == 100 && lowClampCfg.DebounceMs == 50);
                bool test5gOk = gateOk && speedCfgOk;
                report.AppendLine((test5gOk ? "[PASS]" : "[FAIL]") + " Strict approval gate & fast DebounceMs (Gate=" + gateOk + " Def=" + defFastCfg.DebounceMs + " MinClamp=" + lowClampCfg.DebounceMs + ")");
                if (!test5gOk) allPassed = false;

                // 5h. EvaluateStableGridDecision patient/case accuracy guards
                bool staleWaitAt520 =
                    HisQuickHistory.CdhaHistoryService.EvaluateStableGridDecision(false, false, 3, true, 3, "3", true, 520, 140, 2200, true) ==
                    HisQuickHistory.GridStableDecision.Wait;
                bool staleRejectAtTimeout =
                    HisQuickHistory.CdhaHistoryService.EvaluateStableGridDecision(false, false, 3, true, 3, "3", true, 2200, 2000, 2200, true) ==
                    HisQuickHistory.GridStableDecision.RejectStale;
                bool freshAcceptFast =
                    HisQuickHistory.CdhaHistoryService.EvaluateStableGridDecision(true, false, 3, true, 2, "2", false, 140, 105, 2200, true) ==
                    HisQuickHistory.GridStableDecision.Accept;
                bool emptyWaitAt350 =
                    HisQuickHistory.CdhaHistoryService.EvaluateStableGridDecision(true, false, 3, true, 0, "0", false, 350, 140, 2200, true) ==
                    HisQuickHistory.GridStableDecision.Wait;
                bool emptyAcceptAt550 =
                    HisQuickHistory.CdhaHistoryService.EvaluateStableGridDecision(true, false, 3, true, 0, "0", false, 550, 175, 2200, true) ==
                    HisQuickHistory.GridStableDecision.Accept;
                bool samePatientAccept450 =
                    HisQuickHistory.CdhaHistoryService.EvaluateStableGridDecision(false, true, 3, true, 3, "3", true, 450, 140, 2200, true) ==
                    HisQuickHistory.GridStableDecision.Accept;
                bool test5hOk = staleWaitAt520 && staleRejectAtTimeout && freshAcceptFast && emptyWaitAt350 && emptyAcceptAt550 && samePatientAccept450;
                report.AppendLine((test5hOk ? "[PASS]" : "[FAIL]") + " Grid stability patient-accuracy guards (StaleWait=" + staleWaitAt520 + " RejectStale=" + staleRejectAtTimeout + " FreshFast=" + freshAcceptFast + " EmptyWait=" + emptyWaitAt350 + " EmptyAccept=" + emptyAcceptAt550 + " SamePt=" + samePatientAccept450 + ")");
                if (!test5hOk) allPassed = false;

                // 5i. Deep PIN dialog (>24 children) detection & 20x ScopedAutocompleteCloak stress
                bool test5iOk = true;
                try
                {
                    using (Form deepPinForm = new Form())
                    {
                        deepPinForm.Text = "Xác nhận chữ ký";
                        deepPinForm.StartPosition = FormStartPosition.Manual;
                        deepPinForm.Location = new System.Drawing.Point(-2000, -2000);
                        deepPinForm.Size = new System.Drawing.Size(320, 240);
                        for (int li = 0; li < 35; li++)
                        {
                            Label lbl = new Label();
                            lbl.Text = "L" + li;
                            lbl.Location = new System.Drawing.Point(5, (li % 10) * 16);
                            lbl.Size = new System.Drawing.Size(20, 14);
                            deepPinForm.Controls.Add(lbl);
                        }
                        TextBox deepPwd = new TextBox();
                        deepPwd.UseSystemPasswordChar = true;
                        deepPwd.Location = new System.Drawing.Point(40, 20);
                        deepPwd.Size = new System.Drawing.Size(180, 24);
                        deepPinForm.Controls.Add(deepPwd);
                        deepPinForm.Show();
                        Application.DoEvents();
                        test5iOk = Win32Interop.IsSensitivePinOrPasswordDialog(deepPinForm.Handle);
                        deepPinForm.Close();
                    }

                    HisQuickHistory.Win32Helper.RECT anchor2 = new HisQuickHistory.Win32Helper.RECT { Left = 100, Top = 100, Right = 220, Bottom = 126 };
                    for (int ci = 0; ci < 20; ci++)
                    {
                        using (HisQuickHistory.ScopedAutocompleteCloak sc = new HisQuickHistory.ScopedAutocompleteCloak(currentPid, IntPtr.Zero, anchor2))
                        {
                            sc.SweepNow();
                        }
                    }
                }
                catch (Exception ex5i)
                {
                    test5iOk = false;
                    report.AppendLine("  5i error: " + ex5i.Message);
                }
                report.AppendLine((test5iOk ? "[PASS]" : "[FAIL]") + " Deep PIN dialog (>24 children) & 20x ScopedAutocompleteCloak stress");
                if (!test5iOk) allPassed = false;

                // 6. Auto-Update verification tests
                report.AppendLine("=== 6. AUTO-UPDATE TESTS ===");
                Version v100 = new Version(1, 0, 0, 0);
                Version parsedBeta;
                bool verOk =
                    AutoUpdateManager.IsNewerVersion("v1.2.0", v100) &&
                    !AutoUpdateManager.IsNewerVersion("1.0.0", v100) &&
                    !AutoUpdateManager.IsNewerVersion("0.9.9", v100) &&
                    AutoUpdateManager.IsNewerVersion("v1.0.1-beta", v100) &&
                    AutoUpdateManager.TryParseVersion("v2.3.4", out parsedBeta) && parsedBeta.Major == 2 &&
                    !AutoUpdateManager.TryParseVersion("invalid", out parsedBeta);
                report.AppendLine((verOk ? "[PASS]" : "[FAIL]") + " 6a. Version parse & compare (cur=" + AutoUpdateManager.CurrentVersionString + ")");
                if (!verOk) allPassed = false;

                string sampleManifest = "{\"version\":\"1.2.3\",\"downloadUrl\":\"https://example.com/HisHotkey.exe\",\"sha256\":\"abcdef\",\"releaseNotes\":\"Fix bugs\"}";
                UpdateManifest updM1 = AutoUpdateManager.ParseManifestJson(sampleManifest);
                string sampleGh = "{\"tag_name\":\"v1.3.0\",\"body\":\"New features\",\"published_at\":\"2026-12-29T00:00:00Z\",\"assets\":[{\"name\":\"version.json\",\"browser_download_url\":\"https://example.com/version.json\"},{\"name\":\"HisHotkey.exe\",\"browser_download_url\":\"https://example.com/HisHotkey.exe\",\"digest\":\"sha256:0123456789abcdef\"}]}";
                UpdateManifest updM2 = AutoUpdateManager.ParseGithubReleaseJson(sampleGh);
                bool parseOk = updM1 != null && updM1.version == "1.2.3" && updM1.sha256 == "abcdef" && updM1.releaseNotes == "Fix bugs" &&
                               updM2 != null && updM2.version == "v1.3.0" && updM2.downloadUrl == "https://example.com/HisHotkey.exe" && updM2.sha256 == "0123456789abcdef";
                report.AppendLine((parseOk ? "[PASS]" : "[FAIL]") + " 6b. Manifest & GitHub Release JSON parsing");
                if (!parseOk) allPassed = false;

                bool swapOk = false;
                string tmpUpdateDir = Path.Combine(Path.GetTempPath(), "HisHotkeyUpdateTest_" + Guid.NewGuid().ToString("N"));
                try
                {
                    Directory.CreateDirectory(tmpUpdateDir);
                    string targetExe = Path.Combine(tmpUpdateDir, "HisHotkey.exe");
                    string fakeHtml = Path.Combine(tmpUpdateDir, "fake.exe");
                    string goodNew = Path.Combine(tmpUpdateDir, "good.exe");

                    byte[] oldBytes = new byte[5000];
                    oldBytes[0] = 0x4D; oldBytes[1] = 0x5A; oldBytes[10] = 0x11;
                    File.WriteAllBytes(targetExe, oldBytes);

                    File.WriteAllText(fakeHtml, "<html>not an exe</html>", Encoding.UTF8);

                    byte[] newBytes = new byte[6000];
                    newBytes[0] = 0x4D; newBytes[1] = 0x5A; newBytes[10] = 0x22;
                    File.WriteAllBytes(goodNew, newBytes);
                    string goodSha = AutoUpdateManager.ComputeFileSha256(goodNew);

                    string e1, e2, e3;
                    bool rejFake = !AutoUpdateManager.ApplyStagedFileSwap(targetExe, fakeHtml, goodSha, out e1);
                    bool rejEmptySha = !AutoUpdateManager.VerifyStagedFile(goodNew, "") &&
                                       !AutoUpdateManager.VerifyStagedFile(goodNew, "badhex");
                    bool urlCheckOk = !AutoUpdateManager.IsAllowedDownloadUrl("http://example.com/HisHotkey.exe") &&
                                      AutoUpdateManager.IsAllowedDownloadUrl("https://example.com/HisHotkey.exe");
                    bool rejBadSha = !AutoUpdateManager.ApplyStagedFileSwap(targetExe, goodNew, "0000000000000000000000000000000000000000000000000000000000000000", out e2);
                    bool doSwap = AutoUpdateManager.ApplyStagedFileSwap(targetExe, goodNew, goodSha, out e3);
                    byte[] afterBytes = File.ReadAllBytes(targetExe);
                    bool backupExists = File.Exists(targetExe + ".old");
                    swapOk = rejFake && rejEmptySha && urlCheckOk && rejBadSha && doSwap && backupExists && afterBytes.Length == 6000 && afterBytes[10] == 0x22;
                }
                catch (Exception exUp)
                {
                    swapOk = false;
                    report.AppendLine("  6c error: " + exUp.Message);
                }
                finally
                {
                    try { if (Directory.Exists(tmpUpdateDir)) Directory.Delete(tmpUpdateDir, true); } catch { }
                }
                report.AppendLine((swapOk ? "[PASS]" : "[FAIL]") + " 6c. Safe staged PE/SHA-256 verification & atomic swap");
                if (!swapOk) allPassed = false;

                string cb1 = AutoUpdateManager.AppendCacheBuster("https://github.com/bscongluanbui/HisHotkey/releases/latest/download/version.json", 12345);
                string cb2 = AutoUpdateManager.AppendCacheBuster("https://example.com/v.json?a=1", 12345);
                string signedUrl = "https://release-assets.githubusercontent.com/x?sig=abc";
                string cb3 = AutoUpdateManager.AppendCacheBuster(signedUrl, 12345);
                bool cbOk = cb1.EndsWith("?_ts=12345", StringComparison.Ordinal) &&
                            cb2.EndsWith("&_ts=12345", StringComparison.Ordinal) &&
                            cb3 == signedUrl;

                string ghUrl = "https://github.com/bscongluanbui/HisHotkey/releases/latest/download/version.json";
                bool fbOk =
                    AutoUpdateManager.ShouldFallbackToGithubApi(ghUrl, false, false, "The operation has timed out", true) &&
                    !AutoUpdateManager.ShouldFallbackToGithubApi(ghUrl, false, true, "Name resolution failure", true) &&
                    !AutoUpdateManager.ShouldFallbackToGithubApi(ghUrl, false, false, "The operation has timed out", false) &&
                    AutoUpdateManager.ShouldFallbackToGithubApi(ghUrl, true, false, "404", false) &&
                    !AutoUpdateManager.ShouldFallbackToGithubApi("https://example.com/version.json", true, false, "404", true);

                bool tlsOk = true;
                System.Net.SecurityProtocolType prevProto = System.Net.ServicePointManager.SecurityProtocol;
                try
                {
                    System.Net.ServicePointManager.SecurityProtocol = System.Net.SecurityProtocolType.SystemDefault;
                    AutoUpdateManager.EnsureTlsConfigured();
                    tlsOk = (System.Net.ServicePointManager.SecurityProtocol == System.Net.SecurityProtocolType.SystemDefault);
                }
                catch
                {
                    tlsOk = false;
                }
                finally
                {
                    try { System.Net.ServicePointManager.SecurityProtocol = prevProto; } catch { }
                }

                bool test6dOk = cbOk && fbOk && tlsOk;
                report.AppendLine((test6dOk ? "[PASS]" : "[FAIL]") + " 6d. Update cache-buster, API fallback policy & TLS default (CB=" + cbOk + " FB=" + fbOk + " TLS=" + tlsOk + ")");
                if (!test6dOk) allPassed = false;

                // 7. Workflow optimization tests (1-shot date, auto status, config)
                report.AppendLine("=== 7. WORKFLOW OPTIMIZATION TESTS ===");
                DateTime t1, t2, t3;
                bool hs1, hs2, hs3;
                bool os1 = HisAutomationEngine.ComputeOneShotApprovalTarget("29/12/2026 07:40:00", "29/12/2026 07:46:25", "29/12/2026 07:29:04", false, out t1, out hs1)
                           && t1.Hour == 7 && t1.Minute == 47 && t1.Second == 25 && hs1;
                bool os2 = !HisAutomationEngine.ComputeOneShotApprovalTarget("29/12/2026 07:49:44", "29/12/2026 07:46:25", "29/12/2026 07:29:04", false, out t2, out hs2);
                bool os3 = HisAutomationEngine.ComputeOneShotApprovalTarget("29/12/2026 07:40:00", "29/12/2026 07:46:25", "29/12/2026 07:29:04", true, out t3, out hs3)
                           && t3.Hour == 7 && t3.Minute == 47 && t3.Second == 25;
                bool test7aOk = os1 && os2 && os3;
                report.AppendLine((test7aOk ? "[PASS]" : "[FAIL]") + " 7a. 1-shot approval date alignment (jump=" + os1 + " skipValid=" + os2 + " forceJump=" + os3 + ")");
                if (!test7aOk) allPassed = false;

                bool test7bOk =
                    !HisAutomationEngine.ShouldAutoMarkSuspected("CHƯA PHÁT HIỆN BẤT THƯỜNG TRÊN X QUANG NGỰC THẲNG", "Bình thường") &&
                    !HisAutomationEngine.ShouldAutoMarkSuspected("Chưa ghi nhận bất thường ổ bụng", "Bình thường") &&
                    !HisAutomationEngine.ShouldAutoMarkSuspected("Trong giới hạn bình thường", "Bình thường") &&
                    HisAutomationEngine.ShouldAutoMarkSuspected("Gan nhiễm mỡ độ I", "Bình thường") &&
                    HisAutomationEngine.ShouldAutoMarkSuspected("Gan nhiễm mỡ độ I", "Chưa chọn") &&
                    !HisAutomationEngine.ShouldAutoMarkSuspected("Gan nhiễm mỡ độ I", "") &&
                    !HisAutomationEngine.ShouldAutoMarkSuspected("Gan nhiễm mỡ độ I", "Bệnh lý") &&
                    !HisAutomationEngine.ShouldAutoMarkSuspected("Gan nhiễm mỡ độ I", "Nghi ngờ") &&
                    HisAutomationEngine.ShouldAutoMarkSuspected("Hình ảnh không bình thường vùng hạ sườn phải", "Bình thường") &&
                    HisAutomationEngine.ShouldAutoMarkSuspected("Gan bình thường. Sỏi túi mật 10mm.", "Bình thường") &&
                    HisAutomationEngine.ShouldAutoMarkSuspected("Thận trái bình thường. Thận phải ứ nước độ II.", "Bình thường") &&
                    HisAutomationEngine.ShouldAutoMarkSuspected("Gan nhiễm mỡ độ I; thận hai bên bình thường", "Bình thường") &&
                    HisAutomationEngine.ShouldAutoMarkSuspected("Gan bình thường nhưng túi mật có sỏi 1.5cm", "Bình thường") &&
                    !HisAutomationEngine.ShouldAutoMarkSuspected("1. Gan bình thường.\r\n2. Thận hai bên chưa ghi nhận bất thường.", "Bình thường") &&
                    !HisAutomationEngine.ShouldAutoMarkSuspected("", "Bình thường");
                report.AppendLine((test7bOk ? "[PASS]" : "[FAIL]") + " 7b. Auto 'Nghi ngờ' conclusion classifier");
                if (!test7bOk) allPassed = false;

                bool test7cOk = false;
                using (Form dForm = new Form())
                {
                    dForm.Text = "MockDateOneShot";
                    dForm.StartPosition = FormStartPosition.Manual;
                    dForm.Location = new System.Drawing.Point(-2000, -2000);
                    dForm.Size = new System.Drawing.Size(320, 120);
                    MaskedTextBox mDate = new MaskedTextBox("00/00/0000 00:00:00");
                    mDate.Text = "29/12/2026 07:40:00";
                    mDate.Location = new System.Drawing.Point(10, 10);
                    mDate.Size = new System.Drawing.Size(180, 26);
                    dForm.Controls.Add(mDate);
                    dForm.Show();
                    Application.DoEvents();
                    string ov, nv;
                    bool setOk = Win32Interop.TrySetApprovalDateTime(mDate.Handle, new DateTime(2026, 12, 29, 7, 47, 25), true, IntPtr.Zero, out ov, out nv);
                    Application.DoEvents();
                    test7cOk = setOk && mDate.Text == "29/12/2026 07:47:25";
                    dForm.Close();
                }
                AppConfig wfCfg = new AppConfig();
                System.Web.Script.Serialization.JavaScriptSerializer wfSer = new System.Web.Script.Serialization.JavaScriptSerializer();
                AppConfig legacyWfCfg = wfSer.Deserialize<AppConfig>("{}");
                bool wfDefOk = wfCfg.AutoReturnToListEnabled && !wfCfg.AutoAbnormalStatusEnabled &&
                               legacyWfCfg != null && legacyWfCfg.AutoReturnToListEnabled && !legacyWfCfg.AutoAbnormalStatusEnabled;
                test7cOk = test7cOk && wfDefOk;
                report.AppendLine((test7cOk ? "[PASS]" : "[FAIL]") + " 7c. Mock MaskedTextBox 1-shot jump (+7m) & AppConfig defaults (AutoReturn=" + wfCfg.AutoReturnToListEnabled + " AutoSuspectDef=" + wfCfg.AutoAbnormalStatusEnabled + ")");
                if (!test7cOk) allPassed = false;

                // 7d. Mock WinForms Standard-FlatStyle RadioList (BM_GETCHECK=0 & container Text='Phân loại kết quả')
                bool test7dOk = false;
                using (Form rForm = new Form())
                {
                    rForm.Text = "MockRadioList";
                    rForm.StartPosition = FormStartPosition.Manual;
                    rForm.Location = new System.Drawing.Point(-2000, -2000);
                    rForm.Size = new System.Drawing.Size(420, 180);

                    Panel pnlRadio = new Panel();
                    pnlRadio.Name = "RadioList2";
                    pnlRadio.Text = "Phân loại kết quả";
                    pnlRadio.Location = new System.Drawing.Point(10, 10);
                    pnlRadio.Size = new System.Drawing.Size(360, 30);

                    RadioButton rBt = new RadioButton { Name = "RadioButton1", Text = "Bình thường", FlatStyle = FlatStyle.Standard, Location = new System.Drawing.Point(4, 4), AutoSize = true };
                    RadioButton rNn = new RadioButton { Name = "RadioButton2", Text = "Nghi ngờ", FlatStyle = FlatStyle.Standard, Location = new System.Drawing.Point(110, 4), AutoSize = true };
                    RadioButton rBl = new RadioButton { Name = "RadioButton3", Text = "Bệnh lý", FlatStyle = FlatStyle.Standard, Location = new System.Drawing.Point(210, 4), AutoSize = true };
                    pnlRadio.Controls.Add(rBt);
                    pnlRadio.Controls.Add(rNn);
                    pnlRadio.Controls.Add(rBl);

                    RichTextBox rtbKl = new RichTextBox { Location = new System.Drawing.Point(10, 50), Size = new System.Drawing.Size(360, 70), Text = "Gan nhiễm mỡ độ II" };
                    rForm.Controls.Add(pnlRadio);
                    rForm.Controls.Add(rtbKl);
                    rForm.Show();
                    Application.DoEvents();

                    // Case 1: None checked initially -> "Chưa chọn"
                    string stUnchecked = HisAutomationEngine.ReadConclusionRadioStatus(pnlRadio.Handle, rBt.Handle, rNn.Handle, rBl.Handle);

                    // Case 2: BindData sets rBt.Checked = true while pnlRadio.Text stays "Phân loại kết quả" and BM_GETCHECK == 0
                    rBt.Checked = true;
                    rtbKl.Focus();
                    Application.DoEvents();
                    bool bmZero = !Win32Interop.IsButtonChecked(rBt.Handle);
                    string stNormal = HisAutomationEngine.ReadConclusionRadioStatus(pnlRadio.Handle, rBt.Handle, rNn.Handle, rBl.Handle);

                    // Case 3: TrySelectSuspectedRadio (non-focus-stealing) from background MTA thread while message loop pumps
                    bool selectRes = false;
                    Thread bgTick = new Thread(delegate()
                    {
                        selectRes = HisAutomationEngine.TrySelectSuspectedRadio(pnlRadio.Handle, rBt.Handle, rNn.Handle, rBl.Handle, false);
                    });
                    bgTick.SetApartmentState(ApartmentState.MTA);
                    bgTick.Start();
                    int wait7d = 0;
                    while (bgTick.IsAlive && wait7d < 2000)
                    {
                        Application.DoEvents();
                        Thread.Sleep(15);
                        wait7d += 15;
                    }
                    Application.DoEvents();
                    string stAfter = HisAutomationEngine.ReadConclusionRadioStatus(pnlRadio.Handle, rBt.Handle, rNn.Handle, rBl.Handle);
                    bool nnCheckedAfter = rNn.Checked;
                    bool focusKept = rtbKl.Focused;

                    // Case 4: Bệnh lý checked -> read accurately and never downgraded
                    rBl.Checked = true;
                    Application.DoEvents();
                    string stPath = HisAutomationEngine.ReadConclusionRadioStatus(pnlRadio.Handle, rBt.Handle, rNn.Handle, rBl.Handle);

                    test7dOk = bmZero &&
                               stUnchecked == "Chưa chọn" &&
                               stNormal == "Bình thường" &&
                               selectRes && nnCheckedAfter && stAfter == "Nghi ngờ" && focusKept &&
                               stPath == "Bệnh lý" && !HisAutomationEngine.ShouldAutoMarkSuspected(rtbKl.Text, stPath);
                    report.AppendLine((test7dOk ? "[PASS]" : "[FAIL]") + " 7d. MSAA RadioList state & non-focus-stealing auto-tick (Bm0=" + bmZero + " Unchk='" + stUnchecked + "' Norm='" + stNormal + "' Sel=" + selectRes + " After='" + stAfter + "' FocusKept=" + focusKept + " Path='" + stPath + "')");
                    rForm.Close();
                }
                if (!test7dOk) allPassed = false;

                // 8. Repo audit hardening tests
                report.AppendLine("=== 8. REPO AUDIT HARDENING TESTS ===");

                // 8a. IsHisProcessFast must not poison _hisPidCache with false + 64-bit wParam helper
                bool test8aOk = false;
                try
                {
                    Win32Interop.ClearPidCache();
                    int nonHisPid = 0;
                    System.Diagnostics.Process[] svcs = System.Diagnostics.Process.GetProcessesByName("explorer");
                    if (svcs != null && svcs.Length > 0)
                        nonHisPid = svcs[0].Id;
                    else
                        nonHisPid = System.Diagnostics.Process.GetCurrentProcess().Id;

                    bool fastRes = Win32Interop.IsHisProcessFast(nonHisPid);
                    bool notPoisoned = !fastRes && !Win32Interop.HasPidCacheEntry(nonHisPid);
                    bool msgOk = (KeyboardHook.ExtractMessageId(new IntPtr(0x0100)) == 0x0100) &&
                                 (KeyboardHook.ExtractMessageId(new IntPtr(unchecked((long)0xFFFFFFFF00000104))) == 0x0104);
                    test8aOk = notPoisoned && msgOk;
                    Win32Interop.ClearPidCache();
                }
                catch (Exception ex8a)
                {
                    test8aOk = false;
                    report.AppendLine("  8a error: " + ex8a.Message);
                }
                report.AppendLine((test8aOk ? "[PASS]" : "[FAIL]") + " 8a. IsHisProcessFast no-false-cache & 64-bit ExtractMessageId");
                if (!test8aOk) allPassed = false;

                // 8b. MSAA responsiveness guards safely handle zero/invalid HWNDs
                bool test8bOk = false;
                try
                {
                    int rc8; string gs8; bool ha8;
                    HisQuickHistory.CdhaHistoryService.GetMsaaGridSignature(IntPtr.Zero, out rc8, out gs8, out ha8);
                    test8bOk = (HisQuickHistory.Win32Helper.GetHisTabs(IntPtr.Zero).Count == 0) &&
                               (HisQuickHistory.CdhaHistoryService.ReadLstCdhaViaMsaa(IntPtr.Zero, 1).Count == 0) &&
                               (rc8 == -1);
                }
                catch (Exception ex8b)
                {
                    test8bOk = false;
                    report.AppendLine("  8b error: " + ex8b.Message);
                }
                report.AppendLine((test8bOk ? "[PASS]" : "[FAIL]") + " 8b. MSAA responsiveness guards safe on invalid HWNDs");
                if (!test8bOk) allPassed = false;

                // 8c. CdhaHistoryService.PruneExpiredCache() TTL + MaxCacheEntries(64) cap
                bool test8cOk = false;
                try
                {
                    HisQuickHistory.CdhaHistoryService pruneSvc = new HisQuickHistory.CdhaHistoryService(new HisQuickHistory.HistoryConfig());
                    List<HisQuickHistory.CdhaRecord> oneRec = new List<HisQuickHistory.CdhaRecord> { new HisQuickHistory.CdhaRecord { ServiceName = "SA bung" } };
                    DateTime nowUtc = DateTime.UtcNow;
                    pruneSvc.SeedCacheForTest("EXPIRED_FULL", nowUtc.AddMinutes(-10), oneRec);
                    pruneSvc.SeedCacheForTest("EXPIRED_EMPTY", nowUtc.AddSeconds(-30), new List<HisQuickHistory.CdhaRecord>());
                    pruneSvc.SeedCacheForTest("FRESH_KEEP", nowUtc, oneRec);
                    int p1 = pruneSvc.PruneExpiredCache();
                    List<HisQuickHistory.CdhaRecord> keptCheck;
                    bool ttlOk = (p1 == 2) && pruneSvc.GetCacheCountForTest() == 1 && pruneSvc.TryGetCached("FRESH_KEEP", out keptCheck);

                    for (int ci = 0; ci < 70; ci++)
                        pruneSvc.SeedCacheForTest("BN_" + ci, nowUtc.AddSeconds(ci), oneRec);
                    pruneSvc.PruneExpiredCache();
                    bool capOk = (pruneSvc.GetCacheCountForTest() <= 64);
                    test8cOk = ttlOk && capOk;
                }
                catch (Exception ex8c)
                {
                    test8cOk = false;
                    report.AppendLine("  8c error: " + ex8c.Message);
                }
                report.AppendLine((test8cOk ? "[PASS]" : "[FAIL]") + " 8c. Cache TTL pruning & 64-entry cap");
                if (!test8cOk) allPassed = false;

                // 8d. Program.WriteCrashLog creation & 256KB truncation cap
                bool test8dOk = false;
                string tmpCrashDir = Path.Combine(Path.GetTempPath(), "HisHotkeyCrashTest_" + Guid.NewGuid().ToString("N"));
                try
                {
                    Directory.CreateDirectory(tmpCrashDir);
                    string crashPath = Path.Combine(tmpCrashDir, "crash.log");
                    Program.WriteCrashLog(crashPath, "UnitTest", new InvalidOperationException("sample boom"));
                    bool createdOk = File.Exists(crashPath) && File.ReadAllText(crashPath, Encoding.UTF8).IndexOf("sample boom", StringComparison.Ordinal) >= 0;

                    File.WriteAllText(crashPath, new string('X', 270 * 1024), Encoding.UTF8);
                    Program.WriteCrashLog(crashPath, "RotateTest", new InvalidOperationException("after rotate"));
                    FileInfo fiAfter = new FileInfo(crashPath);
                    string afterText = File.ReadAllText(crashPath, Encoding.UTF8);
                    test8dOk = createdOk && fiAfter.Length < 4096 && afterText.IndexOf("[Truncated > 256KB]", StringComparison.Ordinal) >= 0 && afterText.IndexOf("after rotate", StringComparison.Ordinal) >= 0;
                }
                catch (Exception ex8d)
                {
                    test8dOk = false;
                    report.AppendLine("  8d error: " + ex8d.Message);
                }
                finally
                {
                    try { if (Directory.Exists(tmpCrashDir)) Directory.Delete(tmpCrashDir, true); } catch { }
                }
                report.AppendLine((test8dOk ? "[PASS]" : "[FAIL]") + " 8d. Crash log write & 256KB truncation cap");
                if (!test8dOk) allPassed = false;

                // 8e. Cached GDI+ fonts stress render on Overlay + Dropdown + Bar
                bool test8eOk = false;
                try
                {
                    HisQuickHistory.HistoryConfig hCfg8 = new HisQuickHistory.HistoryConfig();
                    HisQuickHistory.CdhaRecord sample8 = new HisQuickHistory.CdhaRecord
                    {
                        Modality = HisQuickHistory.ModalityGroup.SieuAmKhac,
                        ServiceName = "Siêu âm ổ bụng",
                        Conclusion = "Gan nhiễm mỡ độ I",
                        DoctorName = "BS TEST",
                        ApproveTimeRaw = "30/12/2026 09:00:00",
                        ApproveTime = new DateTime(2026, 12, 30, 9, 0, 0)
                    };
                    using (HisQuickHistory.TransparentConclusionOverlay ov8 = new HisQuickHistory.TransparentConclusionOverlay(hCfg8))
                    {
                        for (int oi = 0; oi < 50; oi++)
                        {
                            using (System.Drawing.Bitmap b = ov8.RenderToBitmapForTest(360, 120, hCfg8, sample8, (oi % 2) == 0))
                            {
                                if (b.Width != 360) throw new InvalidOperationException("Bad overlay width");
                            }
                        }
                    }
                    using (HisQuickHistory.HistoryDropdownPopup dd8 = new HisQuickHistory.HistoryDropdownPopup())
                    {
                        HisQuickHistory.HistoryBuckets hb8 = new HisQuickHistory.HistoryBuckets();
                        hb8.PrimaryMatches.Add(sample8);
                        hb8.AllRecords.Add(sample8);
                        dd8.SetData(hb8, HisQuickHistory.ModalityGroup.SieuAmKhac, false, sample8);
                        for (int di = 0; di < 30; di++)
                        {
                            using (System.Drawing.Bitmap b = dd8.RenderSnapshotForTest(520, 120))
                            {
                                if (b.Width != 520) throw new InvalidOperationException("Bad dropdown width");
                            }
                        }
                    }
                    using (HisQuickHistory.FloatingHistoryBar bar8 = new HisQuickHistory.FloatingHistoryBar(hCfg8))
                    {
                        bar8.UpdateState(HisQuickHistory.ModalityGroup.SieuAmKhac, "SA bụng", 1, 2, 3, false, false, false, "");
                        bar8.UpdateState(HisQuickHistory.ModalityGroup.SieuAmKhac, "SA bụng", 0, 2, 3, false, false, false, "");
                        bar8.UpdateState(HisQuickHistory.ModalityGroup.SieuAmKhac, "SA bụng", 0, 1, 3, false, false, false, "");
                    }
                    test8eOk = true;
                }
                catch (Exception ex8e)
                {
                    test8eOk = false;
                    report.AppendLine("  8e error: " + ex8e.Message);
                }
                report.AppendLine((test8eOk ? "[PASS]" : "[FAIL]") + " 8e. Cached GDI+ fonts stress render (50x overlay + 30x dropdown + bar)");
                if (!test8eOk) allPassed = false;

                // 8f. Approval-before-sign edge-case guards: hidden tab rejection + GW_OWNER multi-window isolation
                bool test8fOk = false;
                try
                {
                    int selfPid = System.Diagnostics.Process.GetCurrentProcess().Id;

                    // Case 1: Hidden tab ("DANH SÁCH") with hidden "Bỏ duyệt" & "btnXem" must fail closed
                    using (Form hiddenTabForm = new Form())
                    {
                        hiddenTabForm.StartPosition = FormStartPosition.Manual;
                        hiddenTabForm.Location = new System.Drawing.Point(-2600, -2600);
                        hiddenTabForm.Size = new System.Drawing.Size(320, 180);
                        Button hKhoa = new Button { Name = "LOGT_btnKhoa", Text = "Bỏ duyệt", Visible = false, Location = new System.Drawing.Point(10, 10), Size = new System.Drawing.Size(90, 28) };
                        Button hXem = new Button { Name = "btnXem", Text = "Xem phiếu", Visible = false, Location = new System.Drawing.Point(110, 10), Size = new System.Drawing.Size(90, 28) };
                        hiddenTabForm.Controls.Add(hKhoa);
                        hiddenTabForm.Controls.Add(hXem);
                        hiddenTabForm.Show();
                        Application.DoEvents();

                        List<HisControlInfo> csHidden = Win32Interop.ScanWindowControls(hiddenTabForm.Handle, selfPid);
                        bool hiddenRejected =
                            HisAutomationEngine.FindApproveButton(csHidden, true) == null &&
                            HisAutomationEngine.FindViewButton(csHidden, true) == null &&
                            !HisAutomationEngine.VerifyMainWindowStrictlyApproved(hiddenTabForm.Handle, selfPid, hKhoa.Handle, IntPtr.Zero);

                        hKhoa.Visible = true;
                        hXem.Visible = true;
                        Application.DoEvents();

                        List<HisControlInfo> csVis = Win32Interop.ScanWindowControls(hiddenTabForm.Handle, selfPid);
                        bool visibleAccepted =
                            HisAutomationEngine.FindApproveButton(csVis, true) != null &&
                            HisAutomationEngine.FindViewButton(csVis, true) != null &&
                            HisAutomationEngine.VerifyMainWindowStrictlyApproved(hiddenTabForm.Handle, selfPid, hKhoa.Handle, IntPtr.Zero);

                        hiddenTabForm.Close();

                        // Case 2: Multi-window same-PID GW_OWNER isolation + ambiguous unowned fail-closed
                        using (Form mainA = new Form())
                        using (Form mainB = new Form())
                        using (Form popupB = new Form())
                        using (Form popupUnowned = new Form())
                        {
                            mainA.StartPosition = FormStartPosition.Manual; mainA.Location = new System.Drawing.Point(-2600, -2600); mainA.Size = new System.Drawing.Size(260, 140);
                            mainB.StartPosition = FormStartPosition.Manual; mainB.Location = new System.Drawing.Point(-2600, -2400); mainB.Size = new System.Drawing.Size(260, 140);
                            popupB.StartPosition = FormStartPosition.Manual; popupB.Location = new System.Drawing.Point(-2300, -2400); popupB.Size = new System.Drawing.Size(200, 100);
                            popupUnowned.StartPosition = FormStartPosition.Manual; popupUnowned.Location = new System.Drawing.Point(-2300, -2200); popupUnowned.Size = new System.Drawing.Size(200, 100);

                            mainA.Controls.Add(new Button { Name = "LOGT_btnKhoa", Text = "Bỏ duyệt", Visible = true, Location = new System.Drawing.Point(10, 10), Size = new System.Drawing.Size(90, 28) });
                            mainB.Controls.Add(new Button { Name = "LOGT_btnKhoa", Text = "Duyệt", Visible = true, Location = new System.Drawing.Point(10, 10), Size = new System.Drawing.Size(90, 28) });

                            mainA.Show();
                            mainB.Show();
                            popupB.Show(mainB);
                            popupUnowned.Show();
                            Application.DoEvents();

                            IntPtr mH, bH, lH;
                            bool ownedFound = HisAutomationEngine.FindMainHisApprovalHandles(selfPid, popupB.Handle, out mH, out bH, out lH);
                            bool ownedLockedToB = ownedFound && mH == mainB.Handle && !HisAutomationEngine.VerifyMainWindowStrictlyApproved(mH, selfPid, bH, lH);

                            IntPtr mU, bU, lU;
                            bool unownedRejected = !HisAutomationEngine.FindMainHisApprovalHandles(selfPid, popupUnowned.Handle, out mU, out bU, out lU);

                            popupUnowned.Close();
                            popupB.Close();
                            mainB.Close();
                            mainA.Close();

                            test8fOk = hiddenRejected && visibleAccepted && ownedLockedToB && unownedRejected;
                        }
                    }
                }
                catch (Exception ex8f)
                {
                    test8fOk = false;
                    report.AppendLine("  8f error: " + ex8f.Message);
                }
                report.AppendLine((test8fOk ? "[PASS]" : "[FAIL]") + " 8f. Approval-before-sign hidden tab rejection & GW_OWNER multi-window isolation");
                if (!test8fOk) allPassed = false;

                // 8g. CreateRoundRect geometry clamping (no ArgumentException on tiny/zero rects)
                bool test8gOk = false;
                try
                {
                    System.Drawing.Rectangle[] testRects = new System.Drawing.Rectangle[] {
                        new System.Drawing.Rectangle(0, 0, 2, 2),
                        new System.Drawing.Rectangle(0, 0, 10, 4),
                        new System.Drawing.Rectangle(0, 0, 20, 20)
                    };
                    int[] testRadii = new int[] { 10, 8, 0 };
                    for (int i = 0; i < testRects.Length; i++)
                    {
                        using (System.Drawing.Drawing2D.GraphicsPath p1 = HisQuickHistory.TransparentConclusionOverlay.CreateRoundRect(testRects[i], testRadii[i]))
                        using (System.Drawing.Drawing2D.GraphicsPath p2 = HisQuickHistory.HistoryDropdownPopup.CreateRoundRect(testRects[i], testRadii[i]))
                        {
                            if (p1 == null || p2 == null) throw new InvalidOperationException("Null GraphicsPath");
                        }
                    }
                    test8gOk = true;
                }
                catch (Exception ex8g)
                {
                    test8gOk = false;
                    report.AppendLine("  8g error: " + ex8g.Message);
                }
                report.AppendLine((test8gOk ? "[PASS]" : "[FAIL]") + " 8g. CreateRoundRect clamping safety (no ArgumentException)");
                if (!test8gOk) allPassed = false;

                // 9. Integrated Stats tab (HisStats merged into HisHotkey)
                report.AppendLine("=== 9. INTEGRATED STATS TAB TESTS ===");

                // 9a. UltrasoundClassifier & ShiftFilter & patient dedup
                bool test9aOk = false;
                try
                {
                    bool clsOk =
                        HisStats.UltrasoundClassifier.IsImagingBucket(HisStats.UltrasoundClassifier.ClassifyServiceGroupBucket("SIÊU ÂM", "")) &&
                        HisStats.UltrasoundClassifier.IsImagingBucket(HisStats.UltrasoundClassifier.ClassifyServiceGroupBucket("X-QUANG", "")) &&
                        HisStats.UltrasoundClassifier.IsImagingBucket(HisStats.UltrasoundClassifier.ClassifyServiceGroupBucket("CT SCANNER", "")) &&
                        HisStats.UltrasoundClassifier.IsImagingBucket(HisStats.UltrasoundClassifier.ClassifyServiceGroupBucket("CỘNG HƯỞNG TỪ", "")) &&
                        !HisStats.UltrasoundClassifier.IsImagingBucket(HisStats.UltrasoundClassifier.ClassifyServiceGroupBucket("XÉT NGHIỆM", "")) &&
                        HisStats.UltrasoundClassifier.ClassifyUltrasoundType("SIÊU ÂM", "Siêu âm Doppler mạch máu chi dưới") == "Siêu âm Mạch máu" &&
                        HisStats.UltrasoundClassifier.ClassifyUltrasoundType("SIÊU ÂM", "Siêu âm động mạch thận") == "Siêu âm Mạch máu" &&
                        HisStats.UltrasoundClassifier.ClassifyUltrasoundType("SIÊU ÂM", "Siêu âm Doppler động mạch thận hai bên") == "Siêu âm Mạch máu" &&
                        HisStats.UltrasoundClassifier.ClassifyUltrasoundType("SIÊU ÂM", "Siêu âm Doppler tinh hoàn, mào tinh hoàn hai bên") == "Siêu âm Mạch máu" &&
                        HisStats.UltrasoundClassifier.ClassifyUltrasoundType("SIÊU ÂM", "Siêu âm tử cung buồng trứng qua đường âm đạo") == "Siêu âm đầu dò" &&
                        HisStats.UltrasoundClassifier.ClassifyUltrasoundType("SIÊU ÂM", "Siêu âm đầu dò (đo chiều dài kênh cổ tử cung)") == "Siêu âm đầu dò" &&
                        HisStats.UltrasoundClassifier.ClassifyUltrasoundType("SIÊU ÂM", "Siêu âm Doppler thai") == "Siêu âm Doppler thai" &&
                        HisStats.UltrasoundClassifier.ClassifyUltrasoundType("SIÊU ÂM", "Siêu âm đàn hồi mô gan (xơ gan)") == "Siêu âm Xơ gan" &&
                        HisStats.UltrasoundClassifier.ClassifyUltrasoundType("SIÊU ÂM", "Siêu âm thai 4D") == "Siêu âm 3D/4D" &&
                        HisStats.UltrasoundClassifier.ClassifyUltrasoundType("SIÊU ÂM", "Siêu âm Doppler màu tim") == "Siêu âm Tim" &&
                        HisStats.UltrasoundClassifier.ClassifyUltrasoundType("SIÊU ÂM", "Siêu âm ổ bụng tổng quát") == "Siêu âm thường" &&
                        HisStats.UltrasoundClassifier.ClassifyXQuangType("X-QUANG", "Chụp X-quang ngực thẳng (KTS)") == "X-Quang (KTS)" &&
                        HisStats.UltrasoundClassifier.ClassifyXQuangType("X-QUANG", "Chụp X-quang răng") == "X-Quang khác";
                    bool shiftOk =
                        HisStats.ShiftFilter.Matches(new DateTime(2026, 12, 30, 6, 30, 0), HisStats.ShiftFilter.AfterHours) &&
                        HisStats.ShiftFilter.Matches(new DateTime(2026, 12, 30, 12, 0, 0), HisStats.ShiftFilter.AfterHours) &&
                        HisStats.ShiftFilter.Matches(new DateTime(2026, 12, 30, 22, 0, 0), HisStats.ShiftFilter.NightDuty) &&
                        HisStats.ShiftFilter.Matches(new DateTime(2026, 12, 30, 8, 30, 0), HisStats.ShiftFilter.Morning);
                    List<HisStats.CaseRecord> dedupSample = new List<HisStats.CaseRecord> {
                        new HisStats.CaseRecord { MaYTe = "BN001", TenBenhNhan = "Nguyen A", TongLuot = 1 },
                        new HisStats.CaseRecord { MaYTe = "BN001", TenBenhNhan = "Nguyen A", TongLuot = 1 },
                        new HisStats.CaseRecord { MaYTe = "BN002", TenBenhNhan = "Tran B", TongLuot = 1 }
                    };
                    bool dedupOk = HisStats.ShiftFilter.CountUniquePatients(dedupSample) == 2;
                    test9aOk = clsOk && shiftOk && dedupOk;
                }
                catch (Exception ex9a)
                {
                    test9aOk = false;
                    report.AppendLine("  9a error: " + ex9a.Message);
                }
                report.AppendLine((test9aOk ? "[PASS]" : "[FAIL]") + " 9a. Integrated Ultrasound/XQ classifier, ShiftFilter & patient dedup");
                if (!test9aOk) allPassed = false;

                // 9b. RisExcelExporter 6-sheet OpenXML round-trip
                bool test9bOk = false;
                string tmpXlsx9 = Path.Combine(Path.GetTempPath(), "hishotkey_stats_test_" + Guid.NewGuid().ToString("N") + ".xlsx");
                try
                {
                    List<HisStats.CaseRecord> syn9 = new List<HisStats.CaseRecord> {
                        new HisStats.CaseRecord { Stt = 1, MaYTe = "BN01", TenBenhNhan = "BN Mot", NhomDichVu = "SIÊU ÂM", GroupBucket = "Siêu âm", TenDichVu = "Siêu âm ổ bụng", IsUltrasound = true, LoaiSieuAm = "Siêu âm thường", HasApprover = true, NguoiDuyet = "BS A", ThoiGianDuyet = new DateTime(2026, 12, 30, 8, 15, 0), LuotNgoaiTru = 1, TongLuot = 1 },
                        new HisStats.CaseRecord { Stt = 2, MaYTe = "BN01", TenBenhNhan = "BN Mot", NhomDichVu = "X-QUANG", GroupBucket = "X-Quang", TenDichVu = "Chụp X-quang ngực thẳng (KTS)", LoaiXQuang = "X-Quang (KTS)", HasApprover = true, NguoiDuyet = "BS A", ThoiGianDuyet = new DateTime(2026, 12, 30, 8, 25, 0), LuotNgoaiTru = 1, TongLuot = 1 },
                        new HisStats.CaseRecord { Stt = 3, MaYTe = "BN02", TenBenhNhan = "BN Hai", NhomDichVu = "CT", GroupBucket = "CT", TenDichVu = "CT sọ não", HasApprover = true, NguoiDuyet = "BS B", ThoiGianDuyet = new DateTime(2026, 12, 30, 17, 10, 0), LuotNoiTru = 1, TongLuot = 1 },
                        new HisStats.CaseRecord { Stt = 4, MaYTe = "BN03", TenBenhNhan = "BN Ba", NhomDichVu = "MRI", GroupBucket = "MRI", TenDichVu = "MRI cột sống thắt lưng", HasApprover = true, NguoiDuyet = "BS B", ThoiGianDuyet = new DateTime(2026, 12, 30, 19, 30, 0), LuotNoiTru = 1, TongLuot = 1 },
                        new HisStats.CaseRecord { Stt = 5, MaYTe = "BN04", TenBenhNhan = "BN Bon", NhomDichVu = "SIÊU ÂM", GroupBucket = "Siêu âm", TenDichVu = "Siêu âm tử cung buồng trứng qua đường âm đạo", IsUltrasound = true, LoaiSieuAm = "Siêu âm đầu dò", HasApprover = true, NguoiDuyet = "BS A", ThoiGianDuyet = new DateTime(2026, 12, 30, 10, 0, 0), LuotNgoaiTru = 1, TongLuot = 1 }
                    };
                    HisStats.RisExcelExporter.ExportWorkbook(tmpXlsx9, syn9, "Tất cả", "30/12/2026", "Toàn khoa");
                    using (System.IO.Compression.ZipArchive zip = System.IO.Compression.ZipFile.OpenRead(tmpXlsx9))
                    {
                        int sheetCount = 0;
                        foreach (System.IO.Compression.ZipArchiveEntry ent in zip.Entries)
                        {
                            if (ent.FullName.StartsWith("xl/worksheets/sheet", StringComparison.OrdinalIgnoreCase) && ent.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
                                sheetCount++;
                        }
                        test9bOk = (new FileInfo(tmpXlsx9).Length > 2000) && (sheetCount == 7);
                    }
                }
                catch (Exception ex9b)
                {
                    test9bOk = false;
                    report.AppendLine("  9b error: " + ex9b.Message);
                }
                finally
                {
                    try { if (File.Exists(tmpXlsx9)) File.Delete(tmpXlsx9); } catch { }
                }
                report.AppendLine((test9bOk ? "[PASS]" : "[FAIL]") + " 9b. Integrated RisExcelExporter 7-sheet OpenXML export");
                if (!test9bOk) allPassed = false;

                // 9c. DataCleanupHelper & DataCleanupDialog folder-row non-overlap
                bool test9cOk = false;
                try
                {
                    float sc9 = HisQuickHistory.Win32Helper.GetSystemDpiScale();
                    string dummyDef = Path.Combine(Path.GetTempPath(), "hishotkey_cleanup_dummy");
                    using (HisStats.DataCleanupDialog dlg = new HisStats.DataCleanupDialog(dummyDef, "", sc9))
                    {
                        dlg.StartPosition = FormStartPosition.Manual;
                        dlg.Location = new System.Drawing.Point(-2600, -2600);
                        dlg.Show();
                        Application.DoEvents();
                        bool okMin = true, okMid = true, okWide = true;
                        dlg.Width = (int)Math.Round(640 * sc9); Application.DoEvents();
                        okMin = dlg.VerifyFolderRowLayoutNoOverlap(false) && dlg.VerifyFolderRowLayoutNoOverlap(true);
                        dlg.Width = (int)Math.Round(740 * sc9); Application.DoEvents();
                        okMid = dlg.VerifyFolderRowLayoutNoOverlap(false) && dlg.VerifyFolderRowLayoutNoOverlap(true);
                        dlg.Width = (int)Math.Round(920 * sc9); Application.DoEvents();
                        okWide = dlg.VerifyFolderRowLayoutNoOverlap(false) && dlg.VerifyFolderRowLayoutNoOverlap(true);
                        dlg.Close();
                        test9cOk = okMin && okMid && okWide;
                    }
                }
                catch (Exception ex9c)
                {
                    test9cOk = false;
                    report.AppendLine("  9c error: " + ex9c.Message);
                }
                report.AppendLine((test9cOk ? "[PASS]" : "[FAIL]") + " 9c. Integrated DataCleanupDialog DPI non-overlap (640/740/920)");
                if (!test9cOk) allPassed = false;

                // 9d. StatsChartsPanel GDI+ render (department + single-doctor modes)
                bool test9dOk = false;
                try
                {
                    float sc9 = HisQuickHistory.Win32Helper.GetSystemDpiScale();
                    List<HisStats.CaseRecord> cRecs = new List<HisStats.CaseRecord> {
                        new HisStats.CaseRecord { MaYTe = "P1", TenBenhNhan = "A", GroupBucket = "Siêu âm", IsUltrasound = true, LoaiSieuAm = "Siêu âm thường", TenDichVu = "Siêu âm ổ bụng", HasApprover = true, NguoiDuyet = "BS A", ThoiGianDuyet = new DateTime(2026, 12, 30, 8, 10, 0), LuotNgoaiTru = 1, TongLuot = 1 },
                        new HisStats.CaseRecord { MaYTe = "P2", TenBenhNhan = "B", GroupBucket = "X-Quang", LoaiXQuang = "X-Quang (KTS)", TenDichVu = "XQ ngực KTS", HasApprover = true, NguoiDuyet = "BS A", ThoiGianDuyet = new DateTime(2026, 12, 30, 17, 10, 0), LuotNoiTru = 1, TongLuot = 1 },
                        new HisStats.CaseRecord { MaYTe = "P3", TenBenhNhan = "C", GroupBucket = "CT", TenDichVu = "CT sọ não", HasApprover = true, NguoiDuyet = "BS B", ThoiGianDuyet = new DateTime(2026, 12, 30, 9, 0, 0), LuotNgoaiTru = 1, TongLuot = 1 }
                    };
                    using (Form cHost = new Form())
                    {
                        cHost.StartPosition = FormStartPosition.Manual;
                        cHost.Location = new System.Drawing.Point(-2600, -2600);
                        cHost.Size = new System.Drawing.Size(960, 620);
                        cHost.Show();
                        using (HisStats.StatsChartsPanel cp = new HisStats.StatsChartsPanel(false, sc9))
                        {
                            cp.Dock = DockStyle.Fill;
                            cHost.Controls.Add(cp);
                            cp.UpdateData(cRecs, "Tất cả", "BS A");
                            Application.DoEvents();
                            using (System.Drawing.Bitmap b1 = cp.RenderChartsToBitmap())
                            {
                                test9dOk = (b1 != null && b1.Width >= 400 && b1.Height >= 300);
                            }
                            cHost.Controls.Remove(cp);
                        }
                        using (HisStats.StatsChartsPanel dcp = new HisStats.StatsChartsPanel(true, sc9))
                        {
                            dcp.Dock = DockStyle.Fill;
                            cHost.Controls.Add(dcp);
                            dcp.UpdateData(cRecs, "Tất cả", "BS A", "BS A");
                            Application.DoEvents();
                            using (System.Drawing.Bitmap b2 = dcp.RenderChartsToBitmap())
                            {
                                test9dOk = test9dOk && (b2 != null && b2.Width >= 400 && b2.Height >= 300);
                            }
                            cHost.Controls.Remove(dcp);
                        }
                        cHost.Close();
                    }
                }
                catch (Exception ex9d)
                {
                    test9dOk = false;
                    report.AppendLine("  9d error: " + ex9d.Message);
                }
                report.AppendLine((test9dOk ? "[PASS]" : "[FAIL]") + " 9d. Integrated StatsChartsPanel GDI+ render (dept + doctor)");
                if (!test9dOk) allPassed = false;

                // 9e. StatsDashboardPanel cached bold Font + FloatingStatsButton STA 3x lifecycle
                bool test9eOk = false;
                try
                {
                    float sc9 = HisQuickHistory.Win32Helper.GetSystemDpiScale();
                    HisStats.StatsConfig fCfg9 = new HisStats.StatsConfig { ShowFloatingButton = false };
                    using (Form host9 = new Form())
                    {
                        host9.StartPosition = FormStartPosition.Manual;
                        host9.Location = new System.Drawing.Point(-2600, -2600);
                        host9.Size = new System.Drawing.Size(1100, 700);
                        host9.Show();
                        for (int i = 0; i < 3; i++)
                        {
                            using (HisStats.FloatingStatsButton fb9 = new HisStats.FloatingStatsButton(fCfg9, host9, delegate { return true; }, delegate { return false; }))
                            {
                                fb9.StartTracking();
                                fb9.RefreshVisibilityNow();
                                Application.DoEvents();
                                fb9.StopTracking();
                            }
                        }
                        using (HisStats.StatsDashboardPanel sp9 = new HisStats.StatsDashboardPanel(host9, sc9, delegate { return true; }, delegate { return false; }, null, null))
                        {
                            host9.Controls.Add(sp9);
                            Application.DoEvents();
                            System.Drawing.Font expF = sp9.GridBoldFontForTest;
                            System.Drawing.Font f1 = sp9.FormatMatrixTotalCellFontForTest();
                            System.Drawing.Font f2 = sp9.FormatMatrixTotalCellFontForTest();
                            test9eOk = expF != null && object.ReferenceEquals(expF, f1) && object.ReferenceEquals(f1, f2);
                            sp9.Shutdown();
                            host9.Controls.Remove(sp9);
                        }
                        host9.Close();
                    }
                }
                catch (Exception ex9e)
                {
                    test9eOk = false;
                    report.AppendLine("  9e error: " + ex9e.Message);
                }
                report.AppendLine((test9eOk ? "[PASS]" : "[FAIL]") + " 9e. StatsDashboardPanel cached bold Font & FloatingStatsButton STA 3x lifecycle");
                if (!test9eOk) allPassed = false;

                // 9f. FloatingStatsButton multi-DPI & narrow-RadioButton4 anchor safety
                bool test9fOk = false;
                try
                {
                    float[] scales9f = new float[] { 1.0f, 1.25f, 1.5f, 2.0f };
                    bool allScalesOk = true;
                    for (int si = 0; si < scales9f.Length; si++)
                    {
                        float sc = scales9f[si];
                        int tabH = (int)Math.Round(25 * sc);
                        int tabRight = (int)Math.Round(460 * sc);
                        int tabTop = (int)Math.Round(127 * sc);
                        int rListLeft = (int)Math.Round(469 * sc);
                        int rListRight = (int)Math.Round(782 * sc); // RadioList2 wider than RadioButton4!
                        int r4Left = (int)Math.Round(688 * sc);
                        int r4Right = r4Left + (int)Math.Round(40 * sc); // intentionally narrow RadioButton4
                        HisStats.Win32Helper.RECT hisRc = new HisStats.Win32Helper.RECT { Left = 0, Top = 0, Right = (int)Math.Round(1366 * sc), Bottom = (int)Math.Round(768 * sc) };
                        HisStats.Win32Helper.RECT tabRc = new HisStats.Win32Helper.RECT { Left = (int)Math.Round(315 * sc), Top = tabTop, Right = tabRight, Bottom = tabTop + tabH };
                        HisStats.Win32Helper.RECT rListRc = new HisStats.Win32Helper.RECT { Left = rListLeft, Top = tabTop - 4, Right = rListRight, Bottom = tabTop + tabH + 4 };
                        HisStats.Win32Helper.RECT r4Rc = new HisStats.Win32Helper.RECT { Left = r4Left, Top = tabTop + 1, Right = r4Right, Bottom = tabTop + tabH - 1 };
                        System.Drawing.Rectangle wa = new System.Drawing.Rectangle(0, 0, (int)Math.Round(1366 * sc), (int)Math.Round(728 * sc));

                        int wantW = HisStats.FloatingStatsButton.ComputeDesiredWidth("Thống kê", null, sc);
                        System.Drawing.Rectangle btnRc = HisStats.FloatingStatsButton.ComputeAnchorRect(hisRc, r4Rc, tabRc, rListRc, wantW, sc, wa, null);

                        float ctrlScale = tabH / 25f;
                        bool hOk = (btnRc.Height == tabRc.Height);
                        bool xClearList = (btnRc.Left >= rListRc.Right);
                        bool xClearText = (btnRc.Left >= r4Rc.Left + (int)Math.Round(74 * ctrlScale));
                        bool inWa = wa.Contains(btnRc);
                        if (!hOk || !xClearList || !xClearText || !inWa)
                        {
                            allScalesOk = false;
                            report.AppendLine("  9f scale=" + sc + " fail: hOk=" + hOk + " xList=" + xClearList + " xText=" + xClearText + " inWa=" + inWa + " btn=" + btnRc.ToString());
                        }
                    }

                    // Custom position offset + clamp check
                    HisStats.StatsConfig posCfg = new HisStats.StatsConfig { HasCustomButtonPosition = true, ButtonOffsetX = 9999, ButtonOffsetY = 9999 };
                    posCfg.ClampValues();
                    HisStats.Win32Helper.RECT hisRc2 = new HisStats.Win32Helper.RECT { Left = 0, Top = 0, Right = 1366, Bottom = 768 };
                    HisStats.Win32Helper.RECT tabRc2 = new HisStats.Win32Helper.RECT { Left = 315, Top = 127, Right = 460, Bottom = 152 };
                    HisStats.Win32Helper.RECT r4Rc2 = new HisStats.Win32Helper.RECT { Left = 688, Top = 128, Right = 749, Bottom = 149 };
                    HisStats.Win32Helper.RECT rListRc2 = new HisStats.Win32Helper.RECT { Left = 469, Top = 122, Right = 782, Bottom = 158 };
                    System.Drawing.Rectangle wa2 = new System.Drawing.Rectangle(0, 0, 1366, 728);
                    System.Drawing.Rectangle clampedBtn = HisStats.FloatingStatsButton.ComputeAnchorRect(hisRc2, r4Rc2, tabRc2, rListRc2, 96, 1.0f, wa2, posCfg);
                    bool clampOk = (clampedBtn.Right <= wa2.Right && clampedBtn.Bottom <= wa2.Bottom && clampedBtn.Left >= wa2.Left && clampedBtn.Top >= wa2.Top);

                    // Scaled custom offset check (1.0x vs 2.0x)
                    HisStats.StatsConfig offCfg = new HisStats.StatsConfig { HasCustomButtonPosition = true, ButtonOffsetX = 120, ButtonOffsetY = 10 };
                    System.Drawing.Rectangle off1 = HisStats.FloatingStatsButton.ComputeAnchorRect(hisRc2, r4Rc2, tabRc2, rListRc2, 96, 1.0f, wa2, offCfg);
                    bool off1Ok = (off1.Left == 460 + 120 && off1.Top == 127 + 10);

                    test9fOk = allScalesOk && clampOk && off1Ok;
                }
                catch (Exception ex9f)
                {
                    test9fOk = false;
                    report.AppendLine("  9f error: " + ex9f.Message);
                }
                report.AppendLine((test9fOk ? "[PASS]" : "[FAIL]") + " 9f. FloatingStatsButton multi-DPI & narrow-RadioButton4 anchor safety");
                if (!test9fOk) allPassed = false;

                // 9g. QuickHistory obstacle-free X-Quang layout, HistoryConfig custom move/resize round-trip & edit modes
                bool test9gOk = false;
                try
                {
                    // 1) HistoryConfig serialize/deserialize & clamping
                    HisQuickHistory.HistoryConfig rawCfg = new HisQuickHistory.HistoryConfig
                    {
                        HasCustomBarPosition = true,
                        BarOffsetX = -9999,
                        BarOffsetY = 9999,
                        BarCustomWidth = 50, // below min 125
                        HasCustomOverlayPosition = true,
                        OverlayOffsetX = 9999,
                        OverlayOffsetY = -9999,
                        OverlayCustomWidth = 9999, // above max 760
                        OverlayCustomHeight = 10   // below min 80
                    };
                    string json9g = rawCfg.Serialize();
                    HisQuickHistory.HistoryConfig loadedCfg9g = HisQuickHistory.HistoryConfig.Deserialize(json9g);
                    bool cfgOk = loadedCfg9g.HasCustomBarPosition &&
                                 loadedCfg9g.BarOffsetX == -2400 &&
                                 loadedCfg9g.BarOffsetY == 1600 &&
                                 loadedCfg9g.BarCustomWidth == 125 &&
                                 loadedCfg9g.HasCustomOverlayPosition &&
                                 loadedCfg9g.OverlayOffsetX == 1200 &&
                                 loadedCfg9g.OverlayOffsetY == -600 &&
                                 loadedCfg9g.OverlayCustomWidth == 760 &&
                                 loadedCfg9g.OverlayCustomHeight == 80;

                    // 2) Ultrasound layout (hasGhiNhan = true)
                    HisQuickHistory.Win32Helper.RECT hisU = new HisQuickHistory.Win32Helper.RECT { Left = 0, Top = 0, Right = 1536, Bottom = 864 };
                    System.Drawing.Rectangle waU = new System.Drawing.Rectangle(0, 0, 1536, 824);
                    HisQuickHistory.Win32Helper.RECT pnlU = new HisQuickHistory.Win32Helper.RECT { Left = 513, Top = 133, Right = 1534, Bottom = 810 };
                    HisQuickHistory.Win32Helper.RECT gnU = new HisQuickHistory.Win32Helper.RECT { Left = 1194, Top = 136, Right = 1253, Bottom = 161 };
                    HisQuickHistory.Win32Helper.RECT richU = new HisQuickHistory.Win32Helper.RECT { Left = 513, Top = 298, Right = 1453, Bottom = 702 };
                    HisQuickHistory.Win32Helper.RECT barU, ovU;
                    HisQuickHistory.CdhaHistoryService.ComputeQuickHistoryLayout(
                        hisU, waU, pnlU,
                        true, gnU,
                        false, new HisQuickHistory.Win32Helper.RECT(),
                        false, new HisQuickHistory.Win32Helper.RECT(), 0,
                        true, richU,
                        1.0f, new HisQuickHistory.HistoryConfig(),
                        out barU, out ovU);
                    bool usOk = barU.Left >= gnU.Right && !barU.IntersectsWith(gnU) && waU.Contains(barU.ToRectangle()) && waU.Contains(ovU.ToRectangle());

                    // 3) X-Quang layout (hasGhiNhan = false, hasZoom = true at top-right of pnlMoTa)
                    HisQuickHistory.Win32Helper.RECT hisX = new HisQuickHistory.Win32Helper.RECT { Left = 0, Top = 0, Right = 1366, Bottom = 768 };
                    System.Drawing.Rectangle waX = new System.Drawing.Rectangle(0, 0, 1366, 728);
                    HisQuickHistory.Win32Helper.RECT pnlX = new HisQuickHistory.Win32Helper.RECT { Left = 260, Top = 190, Right = 1356, Bottom = 680 };
                    HisQuickHistory.Win32Helper.RECT zoomX = new HisQuickHistory.Win32Helper.RECT { Left = 1295, Top = 195, Right = 1350, Bottom = 220 };
                    HisQuickHistory.Win32Helper.RECT diUngX = new HisQuickHistory.Win32Helper.RECT { Left = 1170, Top = 152, Right = 1225, Bottom = 186 };
                    HisQuickHistory.Win32Helper.RECT barX1, ovX1, barX2, ovX2;
                    HisQuickHistory.CdhaHistoryService.ComputeQuickHistoryLayout(
                        hisX, waX, pnlX,
                        false, new HisQuickHistory.Win32Helper.RECT(),
                        true, zoomX,
                        false, new HisQuickHistory.Win32Helper.RECT(), 0,
                        false, new HisQuickHistory.Win32Helper.RECT(),
                        1.0f, new HisQuickHistory.HistoryConfig(),
                        out barX1, out ovX1);
                    HisQuickHistory.CdhaHistoryService.ComputeQuickHistoryLayout(
                        hisX, waX, pnlX,
                        false, new HisQuickHistory.Win32Helper.RECT(),
                        true, zoomX,
                        true, diUngX, 400,
                        false, new HisQuickHistory.Win32Helper.RECT(),
                        1.0f, new HisQuickHistory.HistoryConfig(),
                        out barX2, out ovX2);
                    bool xqOk = !barX1.IntersectsWith(zoomX) && !ovX1.IntersectsWith(zoomX) &&
                                !barX2.IntersectsWith(zoomX) && !ovX2.IntersectsWith(zoomX) &&
                                !barX2.IntersectsWith(diUngX) &&
                                waX.Contains(barX1.ToRectangle()) && waX.Contains(barX2.ToRectangle());

                    // 4) Custom move + width scaling (1.0x and 2.0x) + bottom flip + offscreen clamp
                    HisQuickHistory.HistoryConfig moveCfg = new HisQuickHistory.HistoryConfig
                    {
                        HasCustomBarPosition = true,
                        BarOffsetX = -300,
                        BarOffsetY = 40,
                        BarCustomWidth = 240
                    };
                    HisQuickHistory.Win32Helper.RECT bar1x, ov1x, bar2x, ov2x;
                    HisQuickHistory.CdhaHistoryService.ComputeQuickHistoryLayout(
                        hisX, waX, pnlX,
                        false, new HisQuickHistory.Win32Helper.RECT(),
                        false, new HisQuickHistory.Win32Helper.RECT(),
                        false, new HisQuickHistory.Win32Helper.RECT(), 0,
                        false, new HisQuickHistory.Win32Helper.RECT(),
                        1.0f, moveCfg, out bar1x, out ov1x);
                    System.Drawing.Rectangle wa2x = new System.Drawing.Rectangle(0, 0, 2732, 1456);
                    HisQuickHistory.Win32Helper.RECT his2x = new HisQuickHistory.Win32Helper.RECT { Left = 0, Top = 0, Right = 2732, Bottom = 1536 };
                    HisQuickHistory.Win32Helper.RECT pnl2x = new HisQuickHistory.Win32Helper.RECT { Left = 520, Top = 380, Right = 2712, Bottom = 1360 };
                    HisQuickHistory.CdhaHistoryService.ComputeQuickHistoryLayout(
                        his2x, wa2x, pnl2x,
                        false, new HisQuickHistory.Win32Helper.RECT(),
                        false, new HisQuickHistory.Win32Helper.RECT(),
                        false, new HisQuickHistory.Win32Helper.RECT(), 0,
                        false, new HisQuickHistory.Win32Helper.RECT(),
                        2.0f, moveCfg, out bar2x, out ov2x);
                    bool scaleOk = (bar1x.Width == 240) && (bar2x.Width == 480) &&
                                   (bar1x.Left == pnlX.Right - 300) && (bar2x.Left == pnl2x.Right - 600);

                    HisQuickHistory.HistoryConfig bottomCfg = new HisQuickHistory.HistoryConfig
                    {
                        HasCustomBarPosition = true,
                        BarOffsetX = 9999,
                        BarOffsetY = 9999,
                        BarCustomWidth = 200
                    };
                    HisQuickHistory.Win32Helper.RECT barClamp, ovClamp;
                    HisQuickHistory.CdhaHistoryService.ComputeQuickHistoryLayout(
                        hisX, waX, pnlX,
                        false, new HisQuickHistory.Win32Helper.RECT(),
                        false, new HisQuickHistory.Win32Helper.RECT(),
                        false, new HisQuickHistory.Win32Helper.RECT(), 0,
                        false, new HisQuickHistory.Win32Helper.RECT(),
                        1.0f, bottomCfg, out barClamp, out ovClamp);
                    bool flipClampOk = waX.Contains(barClamp.ToRectangle()) && waX.Contains(ovClamp.ToRectangle()) && ovClamp.Bottom <= barClamp.Top;

                    // 4b) OverlayCustomWidth/Height scales independently while bar stays default width and right-aligned
                    HisQuickHistory.HistoryConfig ovSizeCfg = new HisQuickHistory.HistoryConfig
                    {
                        HasCustomBarPosition = true,
                        BarOffsetX = -200,
                        BarOffsetY = -19,
                        BarCustomWidth = 0,
                        HasCustomOverlayPosition = false,
                        OverlayCustomWidth = 500,
                        OverlayCustomHeight = 180
                    };
                    HisQuickHistory.Win32Helper.RECT barOv1x, ovSz1x, barOv2x, ovSz2x;
                    HisQuickHistory.CdhaHistoryService.ComputeQuickHistoryLayout(
                        hisX, waX, pnlX,
                        false, new HisQuickHistory.Win32Helper.RECT(),
                        false, new HisQuickHistory.Win32Helper.RECT(),
                        false, new HisQuickHistory.Win32Helper.RECT(), 0,
                        false, new HisQuickHistory.Win32Helper.RECT(),
                        1.0f, ovSizeCfg, out barOv1x, out ovSz1x);
                    HisQuickHistory.CdhaHistoryService.ComputeQuickHistoryLayout(
                        his2x, wa2x, pnl2x,
                        false, new HisQuickHistory.Win32Helper.RECT(),
                        false, new HisQuickHistory.Win32Helper.RECT(),
                        false, new HisQuickHistory.Win32Helper.RECT(), 0,
                        false, new HisQuickHistory.Win32Helper.RECT(),
                        2.0f, ovSizeCfg, out barOv2x, out ovSz2x);
                    bool ovScaleOk = (barOv1x.Width == 186) &&
                                     (ovSz1x.Width == 500) && (ovSz1x.Height == 180) &&
                                     (ovSz2x.Width == 1000) && (ovSz2x.Height == 360) &&
                                     (ovSz1x.Right == barOv1x.Right);

                    // 5) FloatingHistoryBar & TransparentConclusionOverlay Move/Resize edit-mode transitions & menu routing
                    HisQuickHistory.HistoryConfig editCfg = new HisQuickHistory.HistoryConfig();
                    bool editModeOk = false;
                    bool resizeRouted = false;
                    bool menuRouteOk = false;
                    using (HisQuickHistory.FloatingHistoryBar testBar = new HisQuickHistory.FloatingHistoryBar(editCfg))
                    using (HisQuickHistory.TransparentConclusionOverlay testOv = new HisQuickHistory.TransparentConclusionOverlay(editCfg))
                    {
                        testBar.Location = new System.Drawing.Point(-2600, -2600);
                        testOv.Location = new System.Drawing.Point(-2600, -2600);
                        testBar.BeginMoveMode();
                        bool b1 = testBar.IsInteracting && testBar.EditMode == HisQuickHistory.FloatingEditMode.Move;
                        testBar.BeginResizeWidthMode();
                        bool b2 = testBar.IsInteracting && testBar.EditMode == HisQuickHistory.FloatingEditMode.ResizeWidth;
                        testBar.CancelEditMode();
                        bool b3 = !testBar.IsInteracting && testBar.EditMode == HisQuickHistory.FloatingEditMode.None;

                        testOv.BeginMoveMode();
                        bool o1 = testOv.IsInteracting && testOv.EditMode == HisQuickHistory.FloatingEditMode.Move;
                        testOv.BeginResizeWidthMode();
                        bool o2 = testOv.IsInteracting && testOv.EditMode == HisQuickHistory.FloatingEditMode.ResizeWidth;
                        testOv.CancelEditMode();
                        bool o3 = !testOv.IsInteracting && testOv.EditMode == HisQuickHistory.FloatingEditMode.None;

                        testBar.ResizeOverlayWidthRequested += delegate
                        {
                            resizeRouted = true;
                            testOv.BeginResizeWidthMode();
                            testBar.IsOverlayResizing = true;
                        };
                        testBar.TriggerResizeWidthMenuForTest();
                        bool r1 = resizeRouted &&
                                  testBar.EditMode == HisQuickHistory.FloatingEditMode.None &&
                                  testOv.EditMode == HisQuickHistory.FloatingEditMode.ResizeWidth &&
                                  testBar.IsOverlayResizing;
                        testOv.CancelEditMode();
                        bool r2 = testOv.EditMode == HisQuickHistory.FloatingEditMode.None;
                        menuRouteOk = r1 && r2;

                        editModeOk = b1 && b2 && b3 && o1 && o2 && o3;
                    }

                    test9gOk = cfgOk && usOk && xqOk && scaleOk && flipClampOk && ovScaleOk && editModeOk && menuRouteOk;
                    if (!test9gOk)
                        report.AppendLine("  9g detail: cfg=" + cfgOk + " us=" + usOk + " xq=" + xqOk + " scale=" + scaleOk + " flipClamp=" + flipClampOk + " ovScale=" + ovScaleOk + " editMode=" + editModeOk + " menuRoute=" + menuRouteOk);
                }
                catch (Exception ex9g)
                {
                    test9gOk = false;
                    report.AppendLine("  9g error: " + ex9g.Message);
                }
                report.AppendLine((test9gOk ? "[PASS]" : "[FAIL]") + " 9g. QuickHistory obstacle-free X-Quang layout, custom move/resize round-trip & edit modes");
                if (!test9gOk) allPassed = false;

                // 9h. Export timestamp badge formatting & top-card non-overlap layout
                bool test9hOk = false;
                try
                {
                    DateTime refNow = new DateTime(2026, 12, 30, 14, 30, 0);
                    string sNull = HisStats.StatsDashboardPanel.FormatExportTimeLabel(null, refNow);
                    string sSec = HisStats.StatsDashboardPanel.FormatExportTimeLabel(refNow.AddSeconds(-20), refNow);
                    string sMin = HisStats.StatsDashboardPanel.FormatExportTimeLabel(refNow.AddMinutes(-15), refNow);
                    string sHr = HisStats.StatsDashboardPanel.FormatExportTimeLabel(refNow.AddHours(-3), refNow);
                    string sYest = HisStats.StatsDashboardPanel.FormatExportTimeLabel(refNow.AddDays(-1), refNow);
                    string sOld = HisStats.StatsDashboardPanel.FormatExportTimeLabel(refNow.AddDays(-3), refNow);
                    bool fmt9hOk = sNull.Contains("Chưa có dữ liệu") &&
                                 sSec.Contains("vừa xong") &&
                                 sMin.Contains("15 phút trước") &&
                                 sHr.Contains("3 giờ trước") &&
                                 sYest.Contains("hôm qua") &&
                                 sOld.Contains("3 ngày trước");

                    float sc9h = HisQuickHistory.Win32Helper.GetSystemDpiScale();
                    bool layoutOk = false;
                    using (Form h9h = new Form())
                    {
                        h9h.StartPosition = FormStartPosition.Manual;
                        h9h.Location = new System.Drawing.Point(-2600, -2600);
                        h9h.Size = new System.Drawing.Size((int)Math.Round(1140 * sc9h), (int)Math.Round(720 * sc9h));
                        h9h.Show();
                        using (HisStats.StatsDashboardPanel sp9h = new HisStats.StatsDashboardPanel(h9h, sc9h, delegate { return true; }, delegate { return false; }, null, null))
                        {
                            h9h.Controls.Add(sp9h);
                            Application.DoEvents();
                            bool w1140 = sp9h.VerifyTopCardExportTimeLayoutForTest();
                            h9h.Size = new System.Drawing.Size((int)Math.Round(960 * sc9h), (int)Math.Round(720 * sc9h));
                            Application.DoEvents();
                            bool w960 = sp9h.VerifyTopCardExportTimeLayoutForTest();
                            h9h.Size = new System.Drawing.Size((int)Math.Round(900 * sc9h), (int)Math.Round(720 * sc9h));
                            Application.DoEvents();
                            bool w900 = sp9h.VerifyTopCardExportTimeLayoutForTest();
                            layoutOk = w1140 && w960 && w900;
                            if (!layoutOk)
                                report.AppendLine("  9h width detail: w1140=" + w1140 + " w960=" + w960 + " w900=" + w900);
                            sp9h.Shutdown();
                            h9h.Controls.Remove(sp9h);
                        }
                        h9h.Close();
                    }
                    test9hOk = fmt9hOk && layoutOk;
                    if (!test9hOk)
                        report.AppendLine("  9h detail: fmt=" + fmt9hOk + " layout=" + layoutOk);
                }
                catch (Exception ex9h)
                {
                    test9hOk = false;
                    report.AppendLine("  9h error: " + ex9h.Message);
                }
                report.AppendLine((test9hOk ? "[PASS]" : "[FAIL]") + " 9h. Export timestamp badge formatting & non-overlap layout (1140/960)");
                if (!test9hOk) allPassed = false;

                // 9i. Safe 2-tier hidden-tab fast export config, eligibility, hidden control detection & cloak restore
                bool test9iOk = false;
                try
                {
                    // 1) StatsConfig EnableHiddenFastExport round-trip + legacy default true
                    HisStats.StatsConfig scDef = new HisStats.StatsConfig();
                    HisStats.StatsConfig scFalse = new HisStats.StatsConfig { EnableHiddenFastExport = false };
                    HisStats.StatsConfig scRt = HisStats.StatsConfig.Deserialize(scFalse.Serialize());
                    HisStats.StatsConfig scLegacy = HisStats.StatsConfig.Deserialize("{\"ShowFloatingButton\":true}");
                    bool cfg9iOk = scDef.EnableHiddenFastExport && !scRt.EnableHiddenFastExport && scLegacy.EnableHiddenFastExport;

                    // 2) Synthetic hidden RPT02 controls + overlapping fake visible RIS03 controls under another parent
                    IntPtr hDyn = new IntPtr(1001);
                    IntPtr hRis03 = new IntPtr(9999);
                    List<HisStats.ControlInfo> synHidden = new List<HisStats.ControlInfo>
                    {
                        new HisStats.ControlInfo { Hwnd = new IntPtr(1000), ControlName = "txtTim", ClassName = "WindowsForms10.EDIT", Visible = false, Enabled = true, Rect = new HisStats.Win32Helper.RECT { Left = 50, Top = 60, Right = 300, Bottom = 85 } },
                        new HisStats.ControlInfo { Hwnd = new IntPtr(1009), ControlName = "btnExport", ClassName = "WindowsForms10.BUTTON", Visible = false, Enabled = true, Rect = new HisStats.Win32Helper.RECT { Left = 160, Top = 850, Right = 230, Bottom = 888 } },
                        new HisStats.ControlInfo { Hwnd = hDyn, ControlName = "DynamicLayoutPanel", ClassName = "WindowsForms10.Window.88", Visible = false, Enabled = true, Rect = new HisStats.Win32Helper.RECT { Left = 310, Top = 90, Right = 1300, Bottom = 850 } },
                        new HisStats.ControlInfo { Hwnd = new IntPtr(1011), ParentHwnd = hDyn, ClassName = "WindowsForms10.STATIC", Text = "Từ ngày", Visible = false, Enabled = true, Rect = new HisStats.Win32Helper.RECT { Left = 320, Top = 105, Right = 400, Bottom = 130 } },
                        new HisStats.ControlInfo { Hwnd = new IntPtr(1012), ParentHwnd = hDyn, ClassName = "WindowsForms10.EDIT", ControlName = "dateEntry", Text = "30/12/2026", Visible = false, Enabled = true, Rect = new HisStats.Win32Helper.RECT { Left = 405, Top = 105, Right = 780, Bottom = 130 } },
                        new HisStats.ControlInfo { Hwnd = new IntPtr(1013), ParentHwnd = hDyn, ClassName = "WindowsForms10.STATIC", Text = "Đến ngày", Visible = false, Enabled = true, Rect = new HisStats.Win32Helper.RECT { Left = 320, Top = 135, Right = 400, Bottom = 160 } },
                        new HisStats.ControlInfo { Hwnd = new IntPtr(1014), ParentHwnd = hDyn, ClassName = "WindowsForms10.EDIT", ControlName = "dateEntry", Text = "30/12/2026", Visible = false, Enabled = true, Rect = new HisStats.Win32Helper.RECT { Left = 405, Top = 135, Right = 780, Bottom = 160 } },
                        new HisStats.ControlInfo { Hwnd = new IntPtr(1015), ParentHwnd = hDyn, ClassName = "WindowsForms10.STATIC", Text = "Nhóm dịch vụ", Visible = false, Enabled = true, Rect = new HisStats.Win32Helper.RECT { Left = 320, Top = 165, Right = 400, Bottom = 190 } },
                        new HisStats.ControlInfo { Hwnd = new IntPtr(1016), ParentHwnd = hDyn, ClassName = "WindowsForms10.COMBOBOX", Text = "", Visible = false, Enabled = true, Rect = new HisStats.Win32Helper.RECT { Left = 405, Top = 165, Right = 780, Bottom = 190 } },
                        new HisStats.ControlInfo { Hwnd = new IntPtr(1017), ParentHwnd = hDyn, ClassName = "WindowsForms10.STATIC", Text = "Người duyệt", Visible = false, Enabled = true, Rect = new HisStats.Win32Helper.RECT { Left = 320, Top = 195, Right = 400, Bottom = 220 } },
                        new HisStats.ControlInfo { Hwnd = new IntPtr(1018), ParentHwnd = hDyn, ClassName = "WindowsForms10.COMBOBOX", Text = "", Visible = false, Enabled = true, Rect = new HisStats.Win32Helper.RECT { Left = 405, Top = 195, Right = 780, Bottom = 220 } },
                        new HisStats.ControlInfo { Hwnd = new IntPtr(1019), ParentHwnd = hDyn, ClassName = "WindowsForms10.STATIC", Text = "Trạng thái duyệt", Visible = false, Enabled = true, Rect = new HisStats.Win32Helper.RECT { Left = 320, Top = 225, Right = 400, Bottom = 250 } },
                        new HisStats.ControlInfo { Hwnd = new IntPtr(1020), ParentHwnd = hDyn, ClassName = "WindowsForms10.COMBOBOX", Text = "Đã duyệt", Visible = false, Enabled = true, Rect = new HisStats.Win32Helper.RECT { Left = 405, Top = 225, Right = 780, Bottom = 250 } },
                        // Overlapping RIS03 controls that MUST be ignored by hidden RPT02 detection
                        new HisStats.ControlInfo { Hwnd = new IntPtr(9001), ParentHwnd = hRis03, ClassName = "WindowsForms10.STATIC", Text = "Từ ngày", Visible = true, Enabled = true, Rect = new HisStats.Win32Helper.RECT { Left = 320, Top = 105, Right = 400, Bottom = 130 } },
                        new HisStats.ControlInfo { Hwnd = new IntPtr(9002), ParentHwnd = hRis03, ClassName = "WindowsForms10.EDIT", ControlName = "dateEntry", Text = "01/01/2026", Visible = true, Enabled = true, Rect = new HisStats.Win32Helper.RECT { Left = 405, Top = 105, Right = 780, Bottom = 130 } },
                        new HisStats.ControlInfo { Hwnd = new IntPtr(9003), ParentHwnd = hRis03, ClassName = "WindowsForms10.STATIC", Text = "Nhóm dịch vụ", Visible = true, Enabled = true, Rect = new HisStats.Win32Helper.RECT { Left = 320, Top = 165, Right = 400, Bottom = 190 } },
                        new HisStats.ControlInfo { Hwnd = new IntPtr(9004), ParentHwnd = hRis03, ClassName = "WindowsForms10.COMBOBOX", Text = "SIÊU ÂM", Visible = true, Enabled = true, Rect = new HisStats.Win32Helper.RECT { Left = 405, Top = 165, Right = 780, Bottom = 190 } }
                    };
                    HisStats.Rpt02Controls rVis = HisStats.HisReportRunner.FindRpt02Controls(synHidden, false);
                    HisStats.Rpt02Controls rHid = HisStats.HisReportRunner.FindRpt02Controls(synHidden, true);
                    bool detect9iOk = !rVis.HasCoreParams && rHid.HasCoreParams && rHid.IsHidden &&
                                      rHid.BtnExportHwnd == new IntPtr(1009) &&
                                      rHid.DateFromHwnd == new IntPtr(1012) &&
                                      rHid.NhomDichVuComboHwnd == new IntPtr(1016) &&
                                      HisStats.HisReportRunner.LooksLikeSaveFileDialog("Save As", new List<HisStats.ControlInfo>()) &&
                                      HisStats.HisReportRunner.LooksLikeSaveFileDialog("Lưu tệp", new List<HisStats.ControlInfo>()) &&
                                      !HisStats.HisReportRunner.LooksLikeSaveFileDialog("Thông báo lỗi", new List<HisStats.ControlInfo>());

                    // 3) CanUseHiddenFastReExport guard checks
                    DateTime dToday = new DateTime(2026, 12, 30);
                    string codeTxt = "CLS - 02 (RIS00B0300302)";
                    bool okExact = HisStats.HisReportRunner.CanUseHiddenFastReExport(rHid, codeTxt, "30/12/2026", "30/12/2026", "", "", "Đã duyệt", dToday, dToday, false);
                    bool noDiffDay = !HisStats.HisReportRunner.CanUseHiddenFastReExport(rHid, codeTxt, "29/12/2026", "30/12/2026", "", "", "Đã duyệt", dToday, dToday, false);
                    bool noNhom = !HisStats.HisReportRunner.CanUseHiddenFastReExport(rHid, codeTxt, "30/12/2026", "30/12/2026", "SIÊU ÂM", "", "Đã duyệt", dToday, dToday, false);
                    bool noStateMismatch = !HisStats.HisReportRunner.CanUseHiddenFastReExport(rHid, codeTxt, "30/12/2026", "30/12/2026", "", "", "", dToday, dToday, false);
                    bool okUnappr = HisStats.HisReportRunner.CanUseHiddenFastReExport(rHid, codeTxt, "30/12/2026", "30/12/2026", "", "", "", dToday, dToday, true);
                    rHid.BtnExportEnabled = false;
                    bool noDisabled = !HisStats.HisReportRunner.CanUseHiddenFastReExport(rHid, codeTxt, "30/12/2026", "30/12/2026", "", "", "Đã duyệt", dToday, dToday, false);
                    bool elig9iOk = okExact && noDiffDay && noNhom && noStateMismatch && okUnappr && noDisabled;

                    // 4) ScopedSaveDialogCloak apply & restore
                    bool cloak9iOk = false;
                    using (Form cDlg = new Form())
                    {
                        cDlg.StartPosition = FormStartPosition.Manual;
                        cDlg.Location = new System.Drawing.Point(-2600, -2600);
                        cDlg.Size = new System.Drawing.Size(320, 200);
                        cDlg.Show();
                        long beforeEx = HisStats.Win32Helper.GetWindowLongPtr(cDlg.Handle, HisStats.Win32Helper.GWL_EXSTYLE).ToInt64();
                        bool insideLayered = false;
                        using (HisStats.ScopedSaveDialogCloak clk = new HisStats.ScopedSaveDialogCloak(cDlg.Handle, true))
                        {
                            long midEx = HisStats.Win32Helper.GetWindowLongPtr(cDlg.Handle, HisStats.Win32Helper.GWL_EXSTYLE).ToInt64();
                            insideLayered = clk.IsCloaked && ((midEx & HisStats.Win32Helper.WS_EX_LAYERED) != 0);
                        }
                        long afterEx = HisStats.Win32Helper.GetWindowLongPtr(cDlg.Handle, HisStats.Win32Helper.GWL_EXSTYLE).ToInt64();
                        cloak9iOk = insideLayered && (afterEx == beforeEx);
                        cDlg.Close();
                    }

                    // 5) DPI-safe MSAA client offset calculation for PMv2 -> DPI-unaware PostMessage(WM_LBUTTONDOWN)
                    int accCx1, accCy1, accCx2, accCy2;
                    bool accOffOk = HisStats.Win32Helper.ComputeAccClientOffset(3, 93, 4 + 80, 245 + 12, 1.0f, out accCx1, out accCy1) &&
                                    accCx1 == 81 && accCy1 == 164 &&
                                    HisStats.Win32Helper.ComputeAccClientOffset(3, 93, 4 + 80, 245 + 12, 2.0f, out accCx2, out accCy2) &&
                                    accCx2 == 162 && accCy2 == 328;

                    test9iOk = cfg9iOk && detect9iOk && elig9iOk && cloak9iOk && accOffOk;
                    if (!test9iOk)
                        report.AppendLine("  9i detail: cfg=" + cfg9iOk + " detect=" + detect9iOk + " elig=" + elig9iOk + " cloak=" + cloak9iOk + " accOff=" + accOffOk);
                }
                catch (Exception ex9i)
                {
                    test9iOk = false;
                    report.AppendLine("  9i error: " + ex9i.Message);
                }
                report.AppendLine((test9iOk ? "[PASS]" : "[FAIL]") + " 9i. Safe 2-tier hidden-tab fast export config, detection, guards & cloak restore");
                if (!test9iOk) allPassed = false;

                // 9j. Lag-resilient approval classification, timeout reader & ModernAlertDialog render
                bool test9jOk = false;
                try
                {
                    bool cls9jOk =
                        HisAutomationEngine.ClassifyApprovalRead("Bỏ duyệt", false, false) == HisAutomationEngine.ApprovalVerificationStatus.Approved &&
                        HisAutomationEngine.ClassifyApprovalRead("Hủy duyệt", false, false) == HisAutomationEngine.ApprovalVerificationStatus.Approved &&
                        HisAutomationEngine.ClassifyApprovalRead("Duyệt", false, false) == HisAutomationEngine.ApprovalVerificationStatus.NotApproved &&
                        HisAutomationEngine.ClassifyApprovalRead("", true, false) == HisAutomationEngine.ApprovalVerificationStatus.BusyOrTimeout &&
                        HisAutomationEngine.ClassifyApprovalRead("", false, false) == HisAutomationEngine.ApprovalVerificationStatus.BusyOrTimeout &&
                        HisAutomationEngine.ClassifyApprovalRead("Duyệt", false, true) == HisAutomationEngine.ApprovalVerificationStatus.BusyOrTimeout &&
                        HisAutomationEngine.ClassifyApprovalRead("Bỏ duyệt", true, false) == HisAutomationEngine.ApprovalVerificationStatus.BusyOrTimeout &&
                        HisAutomationEngine.IsApproveActionText("Duyệt") &&
                        !HisAutomationEngine.IsApproveActionText("Bỏ duyệt") &&
                        !HisAutomationEngine.IsApproveActionText("") &&
                        HisAutomationEngine.ShouldBlockAutoConfirmDialog("Bạn có chắc muốn bỏ duyệt ca bệnh này?") &&
                        HisAutomationEngine.ShouldBlockAutoConfirmDialog("Bạn có muốn hủy duyệt?") &&
                        !HisAutomationEngine.ShouldBlockAutoConfirmDialog("Bạn có muốn lưu dữ liệu?");

                    bool readerOk = false;
                    using (Form f9j = new Form())
                    {
                        f9j.StartPosition = FormStartPosition.Manual;
                        f9j.Location = new System.Drawing.Point(-2600, -2600);
                        Button b9j = new Button { Text = "Bỏ duyệt", Visible = true, Location = new System.Drawing.Point(10, 10), Size = new System.Drawing.Size(90, 28) };
                        f9j.Controls.Add(b9j);
                        f9j.Show();
                        Application.DoEvents();
                        bool to1;
                        string txt9j1 = Win32Interop.GetWindowTextWithTimeout(b9j.Handle, 250, out to1);
                        bool to2;
                        string txt9j2 = Win32Interop.GetWindowTextWithTimeout(IntPtr.Zero, 250, out to2);
                        readerOk = (!to1 && txt9j1 == "Bỏ duyệt" && !to2 && txt9j2 == "");
                        f9j.Close();
                    }

                    bool dlgOk = true;
                    ModernAlertKind[] kinds = new ModernAlertKind[] { ModernAlertKind.Error, ModernAlertKind.Warning, ModernAlertKind.Info };
                    string[] titles = new string[] {
                        "Chưa duyệt ca bệnh (Dừng ký số)",
                        "eHospital đang phản hồi chậm (Tạm dừng ký số)",
                        "Thông báo cập nhật"
                    };
                    string[] details = new string[] {
                        "Ca bệnh hiện vẫn ở trạng thái CHƯA DUYỆT ('Duyệt') trên màn hình chính eHospital — đã tự động chặn ký số để tránh ký phiếu chưa duyệt.",
                        "eHospital đang bận tải dữ liệu hoặc mạng chậm nên chưa xác minh kịp trạng thái 'Bỏ duyệt' sau ~2,6 giây.",
                        "Đã hoàn tất thao tác."
                    };
                    for (int k = 0; k < kinds.Length; k++)
                    {
                        using (ModernAlertDialog md = new ModernAlertDialog(titles[k], details[k], kinds[k]))
                        {
                            if (!md.TopMost || md.Width < 300 || md.Height < 180 || !md.VerifyLayoutNoOverlapForTest())
                                dlgOk = false;
                            md.CreateControl();
                        }
                    }

                    // Very long multi-line error message must clamp body cleanly and never overlap footer/hint
                    StringBuilder longErr = new StringBuilder();
                    for (int li = 0; li < 60; li++)
                        longErr.AppendLine("Dòng thông báo lỗi chi tiết số " + (li + 1) + ": Ca bệnh CHƯA DUYỆT trên eHospital.");
                    using (ModernAlertDialog mdLong = new ModernAlertDialog("Chưa duyệt ca bệnh (Dừng ký số)", longErr.ToString(), ModernAlertKind.Error))
                    {
                        if (!mdLong.VerifyLayoutNoOverlapForTest())
                            dlgOk = false;
                        mdLong.CreateControl();
                    }

                    int qhCx, qhCy;
                    bool qhAccOk = HisQuickHistory.Win32Helper.ComputeAccClientOffset(10, 20, 60, 120, 2.0f, out qhCx, out qhCy) &&
                                   qhCx == 100 && qhCy == 200;

                    test9jOk = cls9jOk && readerOk && dlgOk && qhAccOk;
                    if (!test9jOk)
                        report.AppendLine("  9j detail: cls=" + cls9jOk + " reader=" + readerOk + " dlg=" + dlgOk + " qhAcc=" + qhAccOk);
                }
                catch (Exception ex9j)
                {
                    test9jOk = false;
                    report.AppendLine("  9j error: " + ex9j.Message);
                }
                report.AppendLine((test9jOk ? "[PASS]" : "[FAIL]") + " 9j. Lag-resilient approval classification, timeout reader & ModernAlertDialog");
                if (!test9jOk) allPassed = false;

                // 9k. Windows 7/8.1/10 TLS 1.2 protocol selection & error classifier
                bool test9kOk = false;
                try
                {
                    System.Net.SecurityProtocolType tls12 = (System.Net.SecurityProtocolType)3072;
                    System.Net.SecurityProtocolType pWin7SysDef = AutoUpdateManager.ComputeTargetSecurityProtocol(new Version(6, 1, 7601), System.Net.SecurityProtocolType.SystemDefault);
                    System.Net.SecurityProtocolType pWin7Tls10 = AutoUpdateManager.ComputeTargetSecurityProtocol(new Version(6, 1, 7601), System.Net.SecurityProtocolType.Tls);
                    System.Net.SecurityProtocolType pWin81 = AutoUpdateManager.ComputeTargetSecurityProtocol(new Version(6, 3, 9600), System.Net.SecurityProtocolType.SystemDefault);
                    System.Net.SecurityProtocolType pWin10SysDef = AutoUpdateManager.ComputeTargetSecurityProtocol(new Version(10, 0, 19045), System.Net.SecurityProtocolType.SystemDefault);
                    System.Net.SecurityProtocolType pWin10Tls10 = AutoUpdateManager.ComputeTargetSecurityProtocol(new Version(10, 0, 22631), System.Net.SecurityProtocolType.Tls);

                    Version realOs = AutoUpdateManager.GetRealWindowsVersion();
                    AutoUpdateManager.EnsureTlsConfigured();
                    System.Net.WebException wexTls = new System.Net.WebException(
                        "The request was aborted: Could not create SSL/TLS secure channel.",
                        System.Net.WebExceptionStatus.SecureChannelFailure);
                    System.Net.WebException wexDns = new System.Net.WebException(
                        "The remote name could not be resolved.",
                        System.Net.WebExceptionStatus.NameResolutionFailure);

                    test9kOk = (pWin7SysDef == tls12) &&
                               (pWin7Tls10 == tls12) &&
                               (pWin81 == tls12) &&
                               (pWin10SysDef == System.Net.SecurityProtocolType.SystemDefault) &&
                               (((int)pWin10Tls10 & 3072) != 0) &&
                               (realOs != null && realOs.Major >= 6) &&
                               AutoUpdateManager.IsTlsChannelError(wexTls) &&
                               !AutoUpdateManager.IsTlsChannelError(wexDns);
                    if (!test9kOk)
                        report.AppendLine("  9k detail: win7Def=" + (int)pWin7SysDef + " win7Tls10=" + (int)pWin7Tls10 + " win81=" + (int)pWin81 + " realOs=" + (realOs != null ? realOs.ToString() : "null"));
                }
                catch (Exception ex9k)
                {
                    test9kOk = false;
                    report.AppendLine("  9k error: " + ex9k.Message);
                }
                report.AppendLine((test9kOk ? "[PASS]" : "[FAIL]") + " 9k. Windows 7/8.1/10 TLS 1.2 protocol selection & error classifier");
                if (!test9kOk) allPassed = false;

                // 9l. Long-range export adaptive timeouts, file completion lock check, open-file prompt & streaming XmlReader parser
                bool test9lOk = false;
                string tmp9lDir = Path.Combine(Path.GetTempPath(), "HisHotkeyLongExportTest_" + Guid.NewGuid().ToString("N"));
                try
                {
                    DateTime d9lBase = new DateTime(2026, 12, 1);
                    int i1, h1, i7, h7, i14, h14, i31, h31;
                    HisStats.HisReportRunner.ComputeExportTimeouts(d9lBase, d9lBase, out i1, out h1);
                    HisStats.HisReportRunner.ComputeExportTimeouts(d9lBase, d9lBase.AddDays(6), out i7, out h7);
                    HisStats.HisReportRunner.ComputeExportTimeouts(d9lBase, d9lBase.AddDays(13), out i14, out h14);
                    HisStats.HisReportRunner.ComputeExportTimeouts(d9lBase, d9lBase.AddDays(30), out i31, out h31);
                    bool timeout9lOk = (i1 == 90000 && h1 == 240000) &&
                                       (i7 == 180000 && h7 == 420000) &&
                                       (i14 == 300000 && h14 == 720000) &&
                                       (i31 == 480000 && h31 == 1200000);

                    bool fmt9lOk =
                        HisStats.HisReportRunner.FormatElapsedMmSs(TimeSpan.FromSeconds(75)) == "01:15" &&
                        HisStats.HisReportRunner.FormatElapsedMmSs(TimeSpan.Zero) == "00:00" &&
                        HisStats.HisReportRunner.FormatElapsedMmSs(TimeSpan.FromSeconds(725)) == "12:05";

                    bool prompt9lOk =
                        HisStats.HisReportRunner.IsOpenExportedFilePrompt("Xuất file thành công. Bạn có muốn mở file vừa xuất?") &&
                        HisStats.HisReportRunner.IsOpenExportedFilePrompt("Bạn có muốn mở tệp không?") &&
                        HisStats.HisReportRunner.IsOpenExportedFilePrompt("Export completed. Do you want to open file?") &&
                        HisStats.HisReportRunner.IsOpenExportedFilePrompt("Bạn có muốn xem file?") &&
                        !HisStats.HisReportRunner.IsOpenExportedFilePrompt("Không có dữ liệu để xuất");

                    Directory.CreateDirectory(tmp9lDir);
                    string trunc9l = Path.Combine(tmp9lDir, "trunc.xlsx");
                    File.WriteAllBytes(trunc9l, new byte[50]);
                    string miss9l = Path.Combine(tmp9lDir, "missing.xlsx");
                    string valid9l = Path.Combine(tmp9lDir, "valid_3000.xlsx");

                    using (FileStream fs9l = new FileStream(valid9l, FileMode.Create, FileAccess.Write, FileShare.None))
                    using (System.IO.Compression.ZipArchive zip9l = new System.IO.Compression.ZipArchive(fs9l, System.IO.Compression.ZipArchiveMode.Create, false))
                    {
                        System.IO.Compression.ZipArchiveEntry eSs = zip9l.CreateEntry("xl/sharedStrings.xml");
                        using (StreamWriter sw = new StreamWriter(eSs.Open(), Encoding.UTF8))
                        {
                            sw.Write("<?xml version=\"1.0\" encoding=\"UTF-8\"?><sst xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">");
                            sw.Write("<si><t>Từ ngày 01/12/2026 đến ngày 30/12/2026</t></si>"); // 0
                            sw.Write("<si><t>STT</t></si>"); // 1
                            sw.Write("<si><t>Mã y tế</t></si>"); // 2
                            sw.Write("<si><t>Tên bệnh nhân</t></si>"); // 3
                            sw.Write("<si><t>Nhóm dịch vụ</t></si>"); // 4
                            sw.Write("<si><t>Tên dịch vụ</t></si>"); // 5
                            sw.Write("<si><t>Người duyệt</t></si>"); // 6
                            sw.Write("<si><t>Thời gian duyệt</t></si>"); // 7
                            sw.Write("<si><t>Ngoại trú</t></si>"); // 8
                            sw.Write("<si><t>Nội trú</t></si>"); // 9
                            sw.Write("<si><t>Tổng lượt</t></si>"); // 10
                            sw.Write("<si><t>Bác sĩ chỉ định • BS CHỈ ĐỊNH TEST (ID 101)</t></si>"); // 11
                            sw.Write("<si><r><t>SIÊU </t></r><r><t>ÂM</t></r><rPh><t>IGNORED_PHONETIC</t></rPh></si>"); // 12
                            sw.Write("<si><t>Siêu âm ổ bụng tổng quát</t></si>"); // 13
                            sw.Write("<si><t>BS DUYỆT MẪU</t></si>"); // 14
                            sw.Write("<si><t>TỔNG CỘNG</t></si>"); // 15
                            sw.Write("<si/>"); // 16 empty
                            sw.Write("</sst>");
                        }

                        System.IO.Compression.ZipArchiveEntry eSh = zip9l.CreateEntry("xl/worksheets/sheet1.xml");
                        using (StreamWriter sw = new StreamWriter(eSh.Open(), Encoding.UTF8))
                        {
                            sw.Write("<?xml version=\"1.0\" encoding=\"UTF-8\"?><worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetData>");
                            sw.Write("<row r=\"1\"><c r=\"A1\" t=\"s\"><v>0</v></c></row>");
                            sw.Write("<row r=\"2\">" +
                                     "<c r=\"A2\" t=\"s\"><v>1</v></c>" +
                                     "<c r=\"B2\" t=\"s\"><v>2</v></c>" +
                                     "<c r=\"C2\" t=\"s\"><v>3</v></c>" +
                                     "<c r=\"D2\" t=\"s\"><v>4</v></c>" +
                                     "<c r=\"E2\" t=\"s\"><v>5</v></c>" +
                                     "<c r=\"F2\" t=\"s\"><v>6</v></c>" +
                                     "<c r=\"G2\" t=\"s\"><v>7</v></c>" +
                                     "<c r=\"H2\" t=\"s\"><v>8</v></c>" +
                                     "<c r=\"I2\" t=\"s\"><v>9</v></c>" +
                                     "<c r=\"J2\" t=\"s\"><v>10</v></c></row>");
                            sw.Write("<row r=\"3\"><c r=\"A3\" t=\"s\"><v>11</v></c></row>");
                            for (int ri = 1; ri <= 3000; ri++)
                            {
                                int xmlRow = ri + 3;
                                sw.Write("<row r=\"");
                                sw.Write(xmlRow);
                                sw.Write("\"><c r=\"A");
                                sw.Write(xmlRow);
                                sw.Write("\"><v>");
                                sw.Write(ri);
                                sw.Write("</v></c><c r=\"B");
                                sw.Write(xmlRow);
                                sw.Write("\" t=\"inlineStr\"><is><t>BN");
                                sw.Write(ri);
                                sw.Write("</t><rPh><t>NO</t></rPh></is></c><c r=\"C");
                                sw.Write(xmlRow);
                                sw.Write("\" t=\"inlineStr\"><is><r><t>NGUYỄN </t></r><r><t>TEST</t></r></is></c><c r=\"D");
                                sw.Write(xmlRow);
                                sw.Write("\" t=\"s\"><v>12</v></c><c r=\"E");
                                sw.Write(xmlRow);
                                sw.Write("\" t=\"s\"><v>13</v></c><c r=\"F");
                                sw.Write(xmlRow);
                                sw.Write("\" t=\"s\"><v>14</v></c><c r=\"G");
                                sw.Write(xmlRow);
                                sw.Write("\" t=\"inlineStr\"><is><t>15/12/2026 09:30:00</t></is></c><c r=\"H");
                                sw.Write(xmlRow);
                                sw.Write("\"><v>1</v></c><c r=\"I");
                                sw.Write(xmlRow);
                                sw.Write("\"><v>0</v></c><c r=\"J");
                                sw.Write(xmlRow);
                                sw.Write("\"><v>1</v></c></row>");
                            }
                            sw.Write("<row r=\"3004\"><c r=\"A3004\" t=\"s\"><v>15</v></c><c r=\"H3004\"><v>3000</v></c><c r=\"I3004\"><v>0</v></c><c r=\"J3004\"><v>3000</v></c></row>");
                            sw.Write("</sheetData></worksheet>");
                        }
                    }

                    bool missComplete = HisStats.HisReportRunner.IsExcelFileWriteComplete(miss9l);
                    bool truncComplete = HisStats.HisReportRunner.IsExcelFileWriteComplete(trunc9l);
                    bool lockedComplete;
                    using (FileStream lockFs9l = new FileStream(valid9l, FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
                    {
                        lockedComplete = HisStats.HisReportRunner.IsExcelFileWriteComplete(valid9l);
                    }
                    bool unlockedComplete = HisStats.HisReportRunner.IsExcelFileWriteComplete(valid9l);
                    bool lock9lOk = !missComplete && !truncComplete && !lockedComplete && unlockedComplete;

                    System.Diagnostics.Stopwatch sw9l = System.Diagnostics.Stopwatch.StartNew();
                    HisStats.ParsedReportResult parsed9l = HisStats.RisExcelParser.ParseFile(valid9l);
                    sw9l.Stop();
                    bool parse9lOk = parsed9l.ParsedTotal == 3000 &&
                                     parsed9l.ReportGrandTotal.HasValue &&
                                     parsed9l.ReportGrandTotal.Value == 3000 &&
                                     parsed9l.Warnings.Count == 0 &&
                                     parsed9l.Records.Count == 3000 &&
                                     parsed9l.Records[0].NhomDichVu == "SIÊU ÂM" &&
                                     parsed9l.Records[0].MaYTe == "BN1" &&
                                     parsed9l.Records[0].TenBenhNhan == "NGUYỄN TEST" &&
                                     parsed9l.Records[0].BacSiChiDinh == "BS CHỈ ĐỊNH TEST" &&
                                     sw9l.ElapsedMilliseconds < 3000;

                    test9lOk = timeout9lOk && fmt9lOk && prompt9lOk && lock9lOk && parse9lOk;
                    if (!test9lOk)
                    {
                        report.AppendLine("  9l detail: to=" + timeout9lOk + " fmt=" + fmt9lOk + " prompt=" + prompt9lOk +
                                          " lock=" + lock9lOk + " parse=" + parse9lOk +
                                          " total=" + parsed9l.ParsedTotal + " grand=" + parsed9l.ReportGrandTotal +
                                          " warn=" + parsed9l.Warnings.Count + " ms=" + sw9l.ElapsedMilliseconds +
                                          " nhom='" + (parsed9l.Records.Count > 0 ? parsed9l.Records[0].NhomDichVu : "") + "'");
                    }
                }
                catch (Exception ex9l)
                {
                    test9lOk = false;
                    report.AppendLine("  9l error: " + ex9l.Message);
                }
                finally
                {
                    try { if (Directory.Exists(tmp9lDir)) Directory.Delete(tmp9lDir, true); } catch { }
                }
                report.AppendLine((test9lOk ? "[PASS]" : "[FAIL]") + " 9l. Long-range export timeouts, lock check, open-file prompt & streaming XmlReader parser (3000 rows)");
                if (!test9lOk) allPassed = false;

                // 9m. HIS-side NhomDichVu 6-group matching, no-data detection, config round-trip & lossless merged .xlsx writer
                bool test9mOk = false;
                string tmp9mDir = Path.Combine(Path.GetTempPath(), "HisHotkeyCdhaMergeTest_" + Guid.NewGuid().ToString("N"));
                try
                {
                    List<string> liveCombo9m = new List<string>
                    {
                        "XÉT NGHIỆM", "XÉT NGHIỆM HUYẾT HỌC", "XÉT NGHIỆM SINH HOÁ _ MÁU", "XÉT NGHIỆM VI SINH",
                        "XÉT NGHIỆM GIẢI PHẪU BỆNH", "XÉT NGHIỆM UNG BƯỚU - XÓA", "XÉT NGHIỆM (KSK 01)", "XÉT NGHIỆM (KSK LẺ)",
                        "CHẨN ĐOÁN HÌNH ẢNH", "SIÊU ÂM TIM DOPPLER MÀU", "X - QUANG ", "CT - SCANNER",
                        "ĐO TIM THAI - XÓA", "SIÊU ÂM", "NỘI SOI TMH", "X-QUANG (KTS)",
                        "CHỤP MRI", "NỘI SOI ĐẠI - TRỰC TRÀNG", "ĐO MẬT ĐỘ XƯƠNG ", "THĂM DÒ CHỨC NĂNG",
                        "CHỤP OCT MẮT", "NỘI SOI DẠ DÀY", "SOI CTC", "ĐIỆN TIM",
                        "ĐO ĐIỆN CƠ", "RĂNG HÀM MẶT", "PHỤ SẢN - XÓA", "NGOẠI - XÓA",
                        "KHÁC - XÓA", "KHÁM BỆNH", "PHẪU THUẬT", "MẮT",
                        "TAI MŨI HỌNG", "RĂNG HÀM MẶT", "NGOẠI", "PHỤ SẢN",
                        "NHI - XÓA                                ", "THỦ THUẬT", "MẮT", "TAI MŨI HỌNG",
                        "RĂNG HÀM MẶT", "PHỤ SẢN", "NHI                                               ", "NGOẠI ",
                        "THỦ THUẬT KHÁC", "DA LIỄU", "VẬT LÝ TRỊ LIỆU", "HỒI SỨC CẤP CỨU",
                        "KHÁM SỨC KHỎE LẺ", "DVYT", "CẤP CỨU NGOẠI VIỆN 115", "BACSIGIADINH",
                        "KHÁM SỨC KHỎE THUYỀN VIÊN", "KHÁM SỨC KHỎE KHÁCH SẠN", "TIÊM NGỪA", "KHÁM CHUYÊN KHOA",
                        "NHA KHOA KỸ THUẬT CAO - XÓA", "DV Giường Bệnh"
                    };

                    List<HisStats.HisReportRunner.MatchedComboGroup> all6 =
                        HisStats.HisReportRunner.MatchImagingComboItems(liveCombo9m, new List<string>(HisStats.StatsConfig.DefaultHisImagingGroupKeys));
                    bool matchAll6Ok = all6.Count == 6 &&
                                       all6[0].ComboIndex == 13 && all6[0].Key == "SA" &&
                                       all6[1].ComboIndex == 9 && all6[1].Key == "SA_TIM" &&
                                       all6[2].ComboIndex == 15 && all6[2].Key == "XQ_KTS" &&
                                       all6[3].ComboIndex == 10 && all6[3].Key == "XQ" &&
                                       all6[4].ComboIndex == 11 && all6[4].Key == "CT" &&
                                       all6[5].ComboIndex == 16 && all6[5].Key == "MRI";

                    List<HisStats.HisReportRunner.MatchedComboGroup> sub2 =
                        HisStats.HisReportRunner.MatchImagingComboItems(liveCombo9m, new List<string> { "CT", "MRI" });
                    bool matchSub2Ok = sub2.Count == 2 &&
                                       sub2[0].ComboIndex == 11 && sub2[0].Key == "CT" &&
                                       sub2[1].ComboIndex == 16 && sub2[1].Key == "MRI";

                    bool noData9mOk =
                        HisStats.HisReportRunner.LooksLikeNoDataMessage("Không có dữ liệu") &&
                        HisStats.HisReportRunner.LooksLikeNoDataMessage("Không tìm thấy dữ liệu để xuất") &&
                        HisStats.HisReportRunner.LooksLikeNoDataMessage("No data") &&
                        !HisStats.HisReportRunner.LooksLikeNoDataMessage("Lỗi kết nối cơ sở dữ liệu");

                    HisStats.StatsConfig cfg9m = new HisStats.StatsConfig();
                    cfg9m.FilterImagingGroupsOnHis = false;
                    cfg9m.SelectedHisImagingGroups = new List<string> { "CT", "MRI", "BAD_KEY", "ct" };
                    HisStats.StatsConfig rt9m = HisStats.StatsConfig.Deserialize(cfg9m.Serialize());
                    HisStats.StatsConfig legacy9m = HisStats.StatsConfig.Deserialize("{\"ShowFloatingButton\":true}");
                    bool cfg9mOk = !rt9m.FilterImagingGroupsOnHis &&
                                   rt9m.SelectedHisImagingGroups.Count == 2 &&
                                   rt9m.SelectedHisImagingGroups[0] == "CT" &&
                                   rt9m.SelectedHisImagingGroups[1] == "MRI" &&
                                   legacy9m.FilterImagingGroupsOnHis &&
                                   legacy9m.SelectedHisImagingGroups.Count == 6;

                    HisStats.ParsedReportResult partA9m = new HisStats.ParsedReportResult();
                    partA9m.DateRangeSubtitle = "Từ ngày 19/12/2026 đến ngày 30/12/2026";
                    partA9m.Records.Add(new HisStats.CaseRecord
                    {
                        Stt = 1, MaYTe = "BN101", TenBenhNhan = "NGUYỄN VĂN A\u000B",
                        NhomDichVu = "SIÊU ÂM", TenDichVu = "Siêu âm ổ bụng tổng quát",
                        HasApprover = true, NguoiDuyet = "BS DUYỆT 1", BacSiChiDinh = "BS CHỈ ĐỊNH A",
                        ThoiGianDuyetRaw = "20/12/2026 08:15:00", LuotNgoaiTru = 1, LuotNoiTru = 0, TongLuot = 1
                    });
                    partA9m.Records.Add(new HisStats.CaseRecord
                    {
                        Stt = 2, MaYTe = "BN102", TenBenhNhan = "TRẦN THỊ B",
                        NhomDichVu = "SIÊU ÂM", TenDichVu = "Siêu âm tuyến giáp",
                        HasApprover = true, NguoiDuyet = "BS DUYỆT 1", BacSiChiDinh = "BS CHỈ ĐỊNH A",
                        ThoiGianDuyetRaw = "21/12/2026 09:20:00", LuotNgoaiTru = 0, LuotNoiTru = 1, TongLuot = 1
                    });

                    HisStats.ParsedReportResult partB9m = new HisStats.ParsedReportResult();
                    partB9m.Records.Add(new HisStats.CaseRecord
                    {
                        Stt = 1, MaYTe = "BN201", TenBenhNhan = "LÊ VĂN C",
                        NhomDichVu = "CT - SCANNER", TenDichVu = "Chụp CT bụng chậu (Không cản quang)",
                        HasApprover = true, NguoiDuyet = "BS DUYỆT 2", BacSiChiDinh = "BS CHỈ ĐỊNH B",
                        ThoiGianDuyetRaw = "22/12/2026 14:05:00", LuotNgoaiTru = 1, LuotNoiTru = 0, TongLuot = 1
                    });

                    HisStats.ParsedReportResult merged9m = HisStats.RisExcelParser.MergeParsedReports(
                        new List<HisStats.ParsedReportResult> { partA9m, partB9m },
                        new DateTime(2026, 12, 19),
                        new DateTime(2026, 12, 30),
                        "BS LOGIN",
                        false,
                        6);

                    Directory.CreateDirectory(tmp9mDir);
                    string mergedPath9m = Path.Combine(tmp9mDir, "merged_cdha.xlsx");
                    HisStats.RisExcelParser.WriteMergedRisReportXlsx(mergedPath9m, merged9m);
                    bool fileComplete9m = HisStats.HisReportRunner.IsExcelFileWriteComplete(mergedPath9m);
                    HisStats.ParsedReportResult reloaded9m = HisStats.RisExcelParser.ParseFile(mergedPath9m);

                    bool merge9mOk = fileComplete9m &&
                                     reloaded9m.ParsedTotal == 3 &&
                                     reloaded9m.ReportGrandTotal.HasValue &&
                                     reloaded9m.ReportGrandTotal.Value == 3 &&
                                     reloaded9m.Records.Count == 3 &&
                                     reloaded9m.Warnings.Count == 0 &&
                                     reloaded9m.Records[0].BacSiChiDinh == "BS CHỈ ĐỊNH A" &&
                                     reloaded9m.Records[2].BacSiChiDinh == "BS CHỈ ĐỊNH B" &&
                                     reloaded9m.Records[0].NhomDichVu == "SIÊU ÂM" &&
                                     reloaded9m.Records[0].TenBenhNhan == "NGUYỄN VĂN A" &&
                                     reloaded9m.Records[2].NhomDichVu == "CT - SCANNER";

                    test9mOk = matchAll6Ok && matchSub2Ok && noData9mOk && cfg9mOk && merge9mOk;
                    if (!test9mOk)
                    {
                        report.AppendLine("  9m detail: all6=" + matchAll6Ok + " sub2=" + matchSub2Ok +
                                          " noData=" + noData9mOk + " cfg=" + cfg9mOk + " merge=" + merge9mOk +
                                          " all6Cnt=" + all6.Count + " rCnt=" + reloaded9m.Records.Count +
                                          " warn=" + reloaded9m.Warnings.Count);
                    }
                }
                catch (Exception ex9m)
                {
                    test9mOk = false;
                    report.AppendLine("  9m error: " + ex9m.Message);
                }
                finally
                {
                    try { if (Directory.Exists(tmp9mDir)) Directory.Delete(tmp9mDir, true); } catch { }
                }
                report.AppendLine((test9mOk ? "[PASS]" : "[FAIL]") + " 9m. HIS 6-group CĐHA matching, no-data detection, config & lossless merged .xlsx");
                if (!test9mOk) allPassed = false;

                // 9n. 'Siêu âm theo Bác sĩ' tab #2 ordering, updated subtypes, drilldown & back button
                bool test9nOk = false;
                try
                {
                    float sc9n = HisQuickHistory.Win32Helper.GetSystemDpiScale();
                    HisStats.ParsedReportResult rep9n = new HisStats.ParsedReportResult();
                    rep9n.DateRangeSubtitle = "Từ ngày 30/12/2026 đến ngày 30/12/2026";
                    rep9n.Records.Add(new HisStats.CaseRecord
                    {
                        Stt = 1, MaYTe = "U1", TenBenhNhan = "BN 1", NhomDichVu = "SIÊU ÂM", GroupBucket = "Siêu âm",
                        IsUltrasound = true, LoaiSieuAm = HisStats.UltrasoundClassifier.ClassifyUltrasoundType("SIÊU ÂM", "Siêu âm ổ bụng"),
                        TenDichVu = "Siêu âm ổ bụng", HasApprover = true, NguoiDuyet = "BS SA 1",
                        ThoiGianDuyet = new DateTime(2026, 12, 30, 8, 0, 0), LuotNgoaiTru = 1, TongLuot = 1
                    });
                    rep9n.Records.Add(new HisStats.CaseRecord
                    {
                        Stt = 2, MaYTe = "U2", TenBenhNhan = "BN 2", NhomDichVu = "SIÊU ÂM", GroupBucket = "Siêu âm",
                        IsUltrasound = true, LoaiSieuAm = HisStats.UltrasoundClassifier.ClassifyUltrasoundType("SIÊU ÂM", "Siêu âm tử cung buồng trứng qua đường âm đạo"),
                        TenDichVu = "Siêu âm tử cung buồng trứng qua đường âm đạo", HasApprover = true, NguoiDuyet = "BS SA 1",
                        ThoiGianDuyet = new DateTime(2026, 12, 30, 8, 10, 0), LuotNgoaiTru = 1, TongLuot = 1
                    });
                    rep9n.Records.Add(new HisStats.CaseRecord
                    {
                        Stt = 3, MaYTe = "U3", TenBenhNhan = "BN 3", NhomDichVu = "SIÊU ÂM", GroupBucket = "Siêu âm",
                        IsUltrasound = true, LoaiSieuAm = HisStats.UltrasoundClassifier.ClassifyUltrasoundType("SIÊU ÂM", "Siêu âm đầu dò (đo chiều dài kênh cổ tử cung)"),
                        TenDichVu = "Siêu âm đầu dò (đo chiều dài kênh cổ tử cung)", HasApprover = true, NguoiDuyet = "BS SA 1",
                        ThoiGianDuyet = new DateTime(2026, 12, 30, 8, 20, 0), LuotNgoaiTru = 1, TongLuot = 1
                    });
                    rep9n.Records.Add(new HisStats.CaseRecord
                    {
                        Stt = 4, MaYTe = "U4", TenBenhNhan = "BN 4", NhomDichVu = "SIÊU ÂM", GroupBucket = "Siêu âm",
                        IsUltrasound = true, LoaiSieuAm = HisStats.UltrasoundClassifier.ClassifyUltrasoundType("SIÊU ÂM", "Siêu âm động mạch thận"),
                        TenDichVu = "Siêu âm động mạch thận", HasApprover = true, NguoiDuyet = "BS SA 1",
                        ThoiGianDuyet = new DateTime(2026, 12, 30, 8, 30, 0), LuotNoiTru = 1, TongLuot = 1
                    });
                    rep9n.Records.Add(new HisStats.CaseRecord
                    {
                        Stt = 5, MaYTe = "U5", TenBenhNhan = "BN 5", NhomDichVu = "SIÊU ÂM", GroupBucket = "Siêu âm",
                        IsUltrasound = true, LoaiSieuAm = HisStats.UltrasoundClassifier.ClassifyUltrasoundType("SIÊU ÂM", "Siêu âm Doppler tinh hoàn, mào tinh hoàn hai bên"),
                        TenDichVu = "Siêu âm Doppler tinh hoàn, mào tinh hoàn hai bên", HasApprover = true, NguoiDuyet = "BS SA 1",
                        ThoiGianDuyet = new DateTime(2026, 12, 30, 8, 40, 0), LuotNgoaiTru = 1, TongLuot = 1
                    });
                    rep9n.Records.Add(new HisStats.CaseRecord
                    {
                        Stt = 6, MaYTe = "U6", TenBenhNhan = "BN 6", NhomDichVu = "SIÊU ÂM", GroupBucket = "Siêu âm",
                        IsUltrasound = true, LoaiSieuAm = HisStats.UltrasoundClassifier.ClassifyUltrasoundType("SIÊU ÂM", "Siêu âm tuyến giáp"),
                        TenDichVu = "Siêu âm tuyến giáp", HasApprover = true, NguoiDuyet = "BS SA 2",
                        ThoiGianDuyet = new DateTime(2026, 12, 30, 9, 0, 0), LuotNgoaiTru = 1, TongLuot = 1
                    });
                    rep9n.Records.Add(new HisStats.CaseRecord
                    {
                        Stt = 7, MaYTe = "X1", TenBenhNhan = "BN 7", NhomDichVu = "X-QUANG (KTS)", GroupBucket = "X-Quang",
                        IsUltrasound = false, LoaiXQuang = "X-Quang (KTS)",
                        TenDichVu = "Phổi thẳng (KTS)", HasApprover = true, NguoiDuyet = "BS XQ ONLY",
                        ThoiGianDuyet = new DateTime(2026, 12, 30, 9, 10, 0), LuotNgoaiTru = 1, TongLuot = 1
                    });
                    rep9n.ParsedTotal = 7;

                    using (Form h9n = new Form())
                    {
                        h9n.StartPosition = FormStartPosition.Manual;
                        h9n.Location = new System.Drawing.Point(-2600, -2600);
                        h9n.Size = new System.Drawing.Size((int)Math.Round(1140 * sc9n), (int)Math.Round(720 * sc9n));
                        h9n.Show();
                        using (HisStats.StatsDashboardPanel sp9n = new HisStats.StatsDashboardPanel(h9n, sc9n, delegate { return true; }, delegate { return false; }, null, null))
                        {
                            h9n.Controls.Add(sp9n);
                            Application.DoEvents();
                            test9nOk = sp9n.VerifyUsByDoctorTabForTest(rep9n);
                            sp9n.Shutdown();
                            h9n.Controls.Remove(sp9n);
                        }
                        h9n.Close();
                    }
                }
                catch (Exception ex9n)
                {
                    test9nOk = false;
                    report.AppendLine("  9n error: " + ex9n.Message);
                }
                report.AppendLine((test9nOk ? "[PASS]" : "[FAIL]") + " 9n. 'Siêu âm theo Bác sĩ' tab #2, đầu dò/mạch máu, drilldown & back");
                if (!test9nOk) allPassed = false;

                // 9o. 'Siêu âm' tab rename, total (incl. heart), 0-6h / 6-7h / >7h buckets, no tab truncation & Excel sheet
                bool test9oOk = false;
                string tmp9oXlsx = Path.Combine(Path.GetTempPath(), "hishotkey_us_buckets_" + Guid.NewGuid().ToString("N") + ".xlsx");
                try
                {
                    bool bucketEdgeOk =
                        HisStats.ShiftFilter.ClassifyUltrasoundDayTimeBucket(new DateTime(2027, 1, 2, 0, 0, 0)) == HisStats.ShiftFilter.UsBucketDuty0To6 &&
                        HisStats.ShiftFilter.ClassifyUltrasoundDayTimeBucket(new DateTime(2027, 1, 2, 5, 59, 59)) == HisStats.ShiftFilter.UsBucketDuty0To6 &&
                        HisStats.ShiftFilter.ClassifyUltrasoundDayTimeBucket(new DateTime(2027, 1, 2, 6, 0, 0)) == HisStats.ShiftFilter.UsBucketAfter6To7 &&
                        HisStats.ShiftFilter.ClassifyUltrasoundDayTimeBucket(new DateTime(2027, 1, 2, 6, 59, 59)) == HisStats.ShiftFilter.UsBucketAfter6To7 &&
                        HisStats.ShiftFilter.ClassifyUltrasoundDayTimeBucket(new DateTime(2027, 1, 2, 7, 0, 0)) == HisStats.ShiftFilter.UsBucketOfficeAfter7 &&
                        HisStats.ShiftFilter.ClassifyUltrasoundDayTimeBucket(new DateTime(2027, 1, 2, 14, 30, 0)) == HisStats.ShiftFilter.UsBucketOfficeAfter7 &&
                        HisStats.ShiftFilter.ClassifyUltrasoundDayTimeBucket(new DateTime(2027, 1, 2, 22, 15, 0)) == HisStats.ShiftFilter.UsBucketOfficeAfter7 &&
                        HisStats.ShiftFilter.ClassifyUltrasoundDayTimeBucket(null) == HisStats.ShiftFilter.UsBucketUnknown;

                    HisStats.ParsedReportResult rep9o = new HisStats.ParsedReportResult();
                    rep9o.DateRangeSubtitle = "Từ ngày 02/01/2027 đến ngày 02/01/2027";
                    rep9o.Records.Add(new HisStats.CaseRecord
                    {
                        Stt = 1, MaYTe = "T1", TenBenhNhan = "BN 1", NhomDichVu = "SIÊU ÂM", GroupBucket = "Siêu âm",
                        IsUltrasound = true, LoaiSieuAm = "Siêu âm thường", TenDichVu = "Siêu âm ổ bụng",
                        HasApprover = true, NguoiDuyet = "BS A", ThoiGianDuyet = new DateTime(2027, 1, 2, 2, 15, 0), LuotNoiTru = 1, TongLuot = 1
                    });
                    rep9o.Records.Add(new HisStats.CaseRecord
                    {
                        Stt = 2, MaYTe = "T2", TenBenhNhan = "BN 2", NhomDichVu = "SIÊU ÂM TIM DOPPLER MÀU", GroupBucket = "Siêu âm",
                        IsUltrasound = true, LoaiSieuAm = "Siêu âm Tim", TenDichVu = "Siêu âm tim Doppler màu",
                        HasApprover = true, NguoiDuyet = "BS A", ThoiGianDuyet = new DateTime(2027, 1, 2, 4, 45, 0), LuotNoiTru = 1, TongLuot = 1
                    });
                    rep9o.Records.Add(new HisStats.CaseRecord
                    {
                        Stt = 3, MaYTe = "T3", TenBenhNhan = "BN 3", NhomDichVu = "SIÊU ÂM", GroupBucket = "Siêu âm",
                        IsUltrasound = true, LoaiSieuAm = "Siêu âm đầu dò", TenDichVu = "Siêu âm tử cung qua đường âm đạo",
                        HasApprover = true, NguoiDuyet = "BS B", ThoiGianDuyet = new DateTime(2027, 1, 2, 6, 30, 0), LuotNgoaiTru = 1, TongLuot = 1
                    });
                    rep9o.Records.Add(new HisStats.CaseRecord
                    {
                        Stt = 4, MaYTe = "T4", TenBenhNhan = "BN 4", NhomDichVu = "SIÊU ÂM", GroupBucket = "Siêu âm",
                        IsUltrasound = true, LoaiSieuAm = "Siêu âm thường", TenDichVu = "Siêu âm tuyến giáp",
                        HasApprover = true, NguoiDuyet = "BS B", ThoiGianDuyet = new DateTime(2027, 1, 2, 8, 45, 0), LuotNgoaiTru = 1, TongLuot = 1
                    });
                    rep9o.Records.Add(new HisStats.CaseRecord
                    {
                        Stt = 5, MaYTe = "T5", TenBenhNhan = "BN 5", NhomDichVu = "SIÊU ÂM", GroupBucket = "Siêu âm",
                        IsUltrasound = true, LoaiSieuAm = "Siêu âm Mạch máu", TenDichVu = "Siêu âm động mạch thận",
                        HasApprover = true, NguoiDuyet = "BS C", ThoiGianDuyet = new DateTime(2027, 1, 2, 10, 0, 0), LuotNgoaiTru = 1, TongLuot = 1
                    });
                    rep9o.Records.Add(new HisStats.CaseRecord
                    {
                        Stt = 6, MaYTe = "T6", TenBenhNhan = "BN 6", NhomDichVu = "SIÊU ÂM TIM DOPPLER MÀU", GroupBucket = "Siêu âm",
                        IsUltrasound = true, LoaiSieuAm = "Siêu âm Tim", TenDichVu = "Siêu âm màng tim",
                        HasApprover = true, NguoiDuyet = "BS C", ThoiGianDuyet = new DateTime(2027, 1, 2, 15, 20, 0), LuotNgoaiTru = 1, TongLuot = 1
                    });
                    rep9o.Records.Add(new HisStats.CaseRecord
                    {
                        Stt = 7, MaYTe = "X1", TenBenhNhan = "BN 7", NhomDichVu = "X-QUANG (KTS)", GroupBucket = "X-Quang",
                        IsUltrasound = false, LoaiXQuang = "X-Quang (KTS)", TenDichVu = "Phổi thẳng (KTS)",
                        HasApprover = true, NguoiDuyet = "BS D", ThoiGianDuyet = new DateTime(2027, 1, 2, 9, 10, 0), LuotNgoaiTru = 1, TongLuot = 1
                    });
                    rep9o.ParsedTotal = 7;

                    bool ui9o1xOk = false;
                    float sc9o = HisQuickHistory.Win32Helper.GetSystemDpiScale();
                    using (Form h9o1 = new Form())
                    {
                        h9o1.StartPosition = FormStartPosition.Manual;
                        h9o1.Location = new System.Drawing.Point(-2600, -2600);
                        h9o1.Size = new System.Drawing.Size((int)Math.Round(1140 * sc9o), (int)Math.Round(720 * sc9o));
                        h9o1.Show();
                        using (HisStats.StatsDashboardPanel sp9o1 = new HisStats.StatsDashboardPanel(h9o1, sc9o, delegate { return true; }, delegate { return false; }, null, null))
                        {
                            h9o1.Controls.Add(sp9o1);
                            Application.DoEvents();
                            ui9o1xOk = sp9o1.VerifyUltrasoundSummaryAndCompactLayoutForTest(rep9o);
                            sp9o1.Shutdown();
                            h9o1.Controls.Remove(sp9o1);
                        }
                        h9o1.Close();
                    }

                    bool ui9o2xOk = false;
                    using (Form h9o2 = new Form())
                    {
                        h9o2.StartPosition = FormStartPosition.Manual;
                        h9o2.Location = new System.Drawing.Point(-2600, -2600);
                        h9o2.Size = new System.Drawing.Size(1800, 960);
                        h9o2.Show();
                        using (HisStats.StatsDashboardPanel sp9o2 = new HisStats.StatsDashboardPanel(h9o2, 2.0f, delegate { return true; }, delegate { return false; }, null, null))
                        {
                            h9o2.Controls.Add(sp9o2);
                            Application.DoEvents();
                            ui9o2xOk = sp9o2.VerifyUltrasoundSummaryAndCompactLayoutForTest(rep9o);
                            sp9o2.Shutdown();
                            h9o2.Controls.Remove(sp9o2);
                        }
                        h9o2.Close();
                    }

                    bool ui9oOk = ui9o1xOk && ui9o2xOk;

                    HisStats.RisExcelExporter.ExportWorkbook(tmp9oXlsx, rep9o.Records, "Tất cả", rep9o.DateRangeSubtitle, "Toàn khoa");
                    bool xlsx9oOk = false;
                    using (System.IO.Compression.ZipArchive zip = System.IO.Compression.ZipFile.OpenRead(tmp9oXlsx))
                    {
                        System.IO.Compression.ZipArchiveEntry wb = zip.GetEntry("xl/workbook.xml");
                        System.IO.Compression.ZipArchiveEntry sh4 = zip.GetEntry("xl/worksheets/sheet4.xml");
                        if (wb != null && sh4 != null)
                        {
                            string wbTxt, shTxt;
                            using (StreamReader sr = new StreamReader(wb.Open(), Encoding.UTF8)) wbTxt = sr.ReadToEnd();
                            using (StreamReader sr = new StreamReader(sh4.Open(), Encoding.UTF8)) shTxt = sr.ReadToEnd();
                            xlsx9oOk = wbTxt.Contains("name=\"SieuAm\"") && shTxt.Contains("Trực (0h-6h)") && shTxt.Contains("Ngoài giờ (6h-7h)") && shTxt.Contains("Hành chính (sau 7h)");
                        }
                    }

                    test9oOk = bucketEdgeOk && ui9oOk && xlsx9oOk;
                    if (!test9oOk)
                        report.AppendLine("  9o detail: edge=" + bucketEdgeOk + " ui=" + ui9oOk + " xlsx=" + xlsx9oOk);
                }
                catch (Exception ex9o)
                {
                    test9oOk = false;
                    report.AppendLine("  9o error: " + ex9o.Message);
                }
                finally
                {
                    try { if (File.Exists(tmp9oXlsx)) File.Delete(tmp9oXlsx); } catch { }
                }
                report.AppendLine((test9oOk ? "[PASS]" : "[FAIL]") + " 9o. 'Siêu âm' tab (incl. heart), 0-6h/6-7h/>7h buckets, no tab truncation & Excel sheet");
                if (!test9oOk) allPassed = false;

                // 9p. 1-click Close (X / SC_CLOSE) hides maximized MainForm immediately without handle recreation
                bool test9pOk = false;
                try
                {
                    AppConfig cfg9p = AppConfig.Load();
                    using (MainForm mf9p = new MainForm(cfg9p, false, null))
                    {
                        mf9p.SuppressTrayHintForTest();
                        mf9p.StartPosition = FormStartPosition.Manual;
                        mf9p.Location = new System.Drawing.Point(-2600, -2600);
                        mf9p.WindowState = FormWindowState.Maximized;
                        mf9p.Show();
                        mf9p.SelectTab(2);
                        Application.DoEvents();

                        IntPtr origHwnd = mf9p.Handle;
                        bool visBefore = mf9p.Visible && Win32Interop.IsWindowVisible(origHwnd);

                        IntPtr unused;
                        Win32Interop.SendMessageTimeout(origHwnd, 0x0112, (IntPtr)0xF060, IntPtr.Zero, Win32Interop.SMTO_ABORTIFHUNG, 1000, out unused);
                        Application.DoEvents();
                        bool hiddenAfter1st = !mf9p.IsDisposed &&
                                              !mf9p.Visible &&
                                              !Win32Interop.IsWindowVisible(mf9p.Handle) &&
                                              mf9p.Handle == origHwnd;

                        mf9p.RestoreFromTray();
                        Application.DoEvents();
                        bool visAfterRestore = mf9p.Visible &&
                                               Win32Interop.IsWindowVisible(mf9p.Handle) &&
                                               mf9p.Handle == origHwnd;

                        Win32Interop.SendMessageTimeout(origHwnd, 0x0112, (IntPtr)0xF060, IntPtr.Zero, Win32Interop.SMTO_ABORTIFHUNG, 1000, out unused);
                        Application.DoEvents();
                        bool hiddenAfter2nd = !mf9p.IsDisposed &&
                                              !mf9p.Visible &&
                                              !Win32Interop.IsWindowVisible(mf9p.Handle) &&
                                              mf9p.Handle == origHwnd;

                        test9pOk = visBefore && hiddenAfter1st && visAfterRestore && hiddenAfter2nd;
                        if (!test9pOk)
                            report.AppendLine("  9p detail: before=" + visBefore + " hide1=" + hiddenAfter1st + " restore=" + visAfterRestore + " hide2=" + hiddenAfter2nd + " sameHwnd=" + (mf9p.Handle == origHwnd));

                        mf9p.MarkExitingForTest();
                        mf9p.Close();
                    }
                }
                catch (Exception ex9p)
                {
                    test9pOk = false;
                    report.AppendLine("  9p error: " + ex9p.Message);
                }
                report.AppendLine((test9pOk ? "[PASS]" : "[FAIL]") + " 9p. 1-click Close (X / SC_CLOSE) hides maximized MainForm without handle recreation");
                if (!test9pOk) allPassed = false;

                try { HisQuickHistory.Win32Helper.CleanupRemoteBuffers(); } catch { }
                try { HisStats.Win32Helper.CleanupRemoteBuffers(); } catch { }
            }
            catch (Exception ex)
            {
                report.AppendLine("[FAIL] Exception: " + ex.ToString());
                allPassed = false;
            }

            report.AppendLine("=== RESULT: " + (allPassed ? "ALL PASS" : "FAILED") + " ===");
            string outPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "selftest_result.txt");
            File.WriteAllText(outPath, report.ToString(), Encoding.UTF8);
            try { AttachConsole(-1); Console.WriteLine(report.ToString()); } catch { }
            return allPassed ? 0 : 1;
        }
    }
}
