using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace CosmoWin
{
    public class CosmoTrayApp : ApplicationContext
    {
        private readonly NotifyIcon _trayIcon;
        private readonly Form _popupForm;
        private readonly Timer _analyzeTimer;
        private readonly IOptimizerEngine _engine;
        private readonly ManagedMaxEngine _managedFallback;

        private Label _lblVerdict;
        private Label _lblMetrics;
        private Label _lblKernelInfo;
        private ListBox _logBox;
        private Panel _panelReport;
        private Panel _panelUpgrade;
        private Button _btnTabReport;
        private Button _btnTabUpgrade;
        private Label _lblRustStatus;

        public CosmoTrayApp()
        {
            _managedFallback = new ManagedMaxEngine();
            string rustDllPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "cosmo_core.dll");
            _engine = File.Exists(rustDllPath) ? (IOptimizerEngine)new RustBridgeEngine(_managedFallback) : _managedFallback;

            _popupForm = BuildMainWindow();

            _trayIcon = new NotifyIcon();
            _trayIcon.Icon = SystemIcons.Shield;
            _trayIcon.Text = "CosmoQuatro — Автономный анализатор";
            _trayIcon.Visible = true;
            _trayIcon.Click += (s, e) => ToggleWindow();

            ContextMenu menu = new ContextMenu();
            menu.MenuItems.Add("Открыть отчет", (s, e) => ShowWindow());
            menu.MenuItems.Add("Применить глубокий тюнинг", (s, e) => { _engine.ApplyDeepSystemTweaks(); RunCycle(); });
            menu.MenuItems.Add("-");
            menu.MenuItems.Add("Выход", (s, e) => ExitApp());
            _trayIcon.ContextMenu = menu;

            _analyzeTimer = new Timer();
            _analyzeTimer.Interval = 3500;
            _analyzeTimer.Tick += (s, e) => RunCycle();
            _analyzeTimer.Start();

            RunCycle();
        }

        private Form BuildMainWindow()
        {
            Form f = new Form();
            f.Text = "CosmoQuatro Analyzer";
            f.Size = new Size(400, 460);
            f.FormBorderStyle = FormBorderStyle.FixedToolWindow;
            f.StartPosition = FormStartPosition.Manual;
            f.ShowInTaskbar = false;
            f.BackColor = Color.FromArgb(24, 24, 27);
            f.ForeColor = Color.FromArgb(240, 240, 245);
            f.Font = new Font("Segoe UI", 9F, FontStyle.Regular);

            try
            {
                int dark = 1;
                NativeApi.DwmSetWindowAttribute(f.Handle, 20, ref dark, sizeof(int));
            }
            catch { }

            f.FormClosing += (s, e) =>
            {
                if (e.CloseReason == CloseReason.UserClosing)
                {
                    e.Cancel = true;
                    f.Hide();
                }
            };

            Panel topNav = new Panel { Dock = DockStyle.Top, Height = 36, BackColor = Color.FromArgb(32, 32, 36) };
            _btnTabReport = CreateTabButton("Живой отчет", 0, true);
            _btnTabUpgrade = CreateTabButton("Апгрейд и Ядро", 200, false);
            _btnTabReport.Click += (s, e) => SwitchTab(true);
            _btnTabUpgrade.Click += (s, e) => SwitchTab(false);
            topNav.Controls.Add(_btnTabReport);
            topNav.Controls.Add(_btnTabUpgrade);
            f.Controls.Add(topNav);

            _panelReport = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12) };
            _lblVerdict = new Label { Dock = DockStyle.Top, Height = 46, Font = new Font("Segoe UI", 9.5F, FontStyle.Bold), ForeColor = Color.FromArgb(96, 205, 255), Text = "Анализ..." };
            _lblMetrics = new Label { Dock = DockStyle.Top, Height = 58, BackColor = Color.FromArgb(32, 32, 38), Padding = new Padding(8), Text = "ОЗУ: --%" };
            Label lblLogTitle = new Label { Dock = DockStyle.Top, Height = 24, Padding = new Padding(0, 6, 0, 0), ForeColor = Color.Gray, Text = "Хронология решений анализатора:" };
            _logBox = new ListBox { Dock = DockStyle.Fill, BackColor = Color.FromArgb(18, 18, 21), ForeColor = Color.FromArgb(210, 210, 220), BorderStyle = BorderStyle.None, Font = new Font("Consolas", 8.2F) };

            _panelReport.Controls.Add(_logBox);
            _panelReport.Controls.Add(lblLogTitle);
            _panelReport.Controls.Add(_lblMetrics);
            _panelReport.Controls.Add(_lblVerdict);

            _panelUpgrade = new Panel { Dock = DockStyle.Fill, Padding = new Padding(14), Visible = false };
            _lblKernelInfo = new Label { Dock = DockStyle.Top, Height = 65, Text = "Ядро: " + _engine.EngineName };
            _lblRustStatus = new Label
            {
                Dock = DockStyle.Top,
                Height = 95,
                BackColor = Color.FromArgb(32, 32, 38),
                Padding = new Padding(8),
                ForeColor = _engine.IsNative ? Color.LightGreen : Color.Silver,
                Text = _engine.IsNative
                    ? "RUST CORE ПОДКЛЮЧЕНО (cosmo_core.dll)"
                    : "СЛОТ АПГРЕЙДА (Rust FFI):\nПоместите cosmo_core.dll рядом с .exe (экспорт extern \"C\" fn cosmo_run_cycle) и перезапустите."
            };

            Button btnTweaks = CreateActionButton("Глубокий системный тюнинг (Реестр / TCP)", 190);
            btnTweaks.Click += (s, e) => { _engine.ApplyDeepSystemTweaks(); SwitchTab(true); RunCycle(); };

            Button btnAutostart = CreateActionButton("Тихий автозапуск (Планировщик SYSTEM)", 232);
            btnAutostart.Click += (s, e) => InstallSilentTask();

            Button btnOpenDir = CreateActionButton("Открыть папку ядра (whitelist / DLL)", 274);
            btnOpenDir.Click += (s, e) => Process.Start("explorer.exe", AppDomain.CurrentDomain.BaseDirectory);

            _panelUpgrade.Controls.Add(btnOpenDir);
            _panelUpgrade.Controls.Add(btnAutostart);
            _panelUpgrade.Controls.Add(btnTweaks);
            _panelUpgrade.Controls.Add(_lblRustStatus);
            _panelUpgrade.Controls.Add(_lblKernelInfo);

            f.Controls.Add(_panelReport);
            f.Controls.Add(_panelUpgrade);
            return f;
        }

        private Button CreateTabButton(string text, int left, bool active)
        {
            Button b = new Button { Text = text, Left = left, Top = 0, Width = 200, Height = 36, FlatStyle = FlatStyle.Flat, BackColor = active ? Color.FromArgb(24, 24, 27) : Color.FromArgb(32, 32, 36), ForeColor = active ? Color.White : Color.Gray };
            b.FlatAppearance.BorderSize = 0;
            return b;
        }

        private Button CreateActionButton(string text, int top)
        {
            Button b = new Button { Text = text, Left = 14, Top = top, Width = 356, Height = 34, FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(45, 45, 52), ForeColor = Color.White };
            b.FlatAppearance.BorderSize = 1;
            b.FlatAppearance.BorderColor = Color.FromArgb(65, 65, 75);
            return b;
        }

        private void SwitchTab(bool showReport)
        {
            _panelReport.Visible = showReport;
            _panelUpgrade.Visible = !showReport;
            _btnTabReport.BackColor = showReport ? Color.FromArgb(24, 24, 27) : Color.FromArgb(32, 32, 36);
            _btnTabReport.ForeColor = showReport ? Color.White : Color.Gray;
            _btnTabUpgrade.BackColor = !showReport ? Color.FromArgb(24, 24, 27) : Color.FromArgb(32, 32, 36);
            _btnTabUpgrade.ForeColor = !showReport ? Color.White : Color.Gray;
        }

        private void RunCycle()
        {
            SystemSnapshot snap = _engine.AnalyzeAndOptimize();
            _trayIcon.Text = "CosmoQuatro | ОЗУ: " + snap.RamLoadPercent + "% | Фон: " + snap.ThrottledCount;
            if (!_popupForm.Visible) return;

            _lblVerdict.Text = snap.Verdict;
            _lblMetrics.Text = string.Format("ОЗУ: {0}% ({1}/{2} МБ) | Сжато: {3} МБ\nТаймер: {4} мс | Усыплено в фоне: {5}", snap.RamLoadPercent, snap.FreeRamMb, snap.TotalRamMb, snap.FreedRamSessionMb, snap.CurrentTimerMs, snap.ThrottledCount);
            _lblKernelInfo.Text = "ОС: " + snap.OsName + "\nЯдро: " + snap.CoreEngineName;

            List<string> logs = _engine.GetRecentLogs();
            _logBox.BeginUpdate();
            _logBox.Items.Clear();
            foreach (string line in logs) _logBox.Items.Add(line);
            _logBox.EndUpdate();
        }

        private void ToggleWindow() { if (_popupForm.Visible) _popupForm.Hide(); else ShowWindow(); }

        private void ShowWindow()
        {
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            _popupForm.Location = new Point(wa.Right - _popupForm.Width - 12, wa.Bottom - _popupForm.Height - 12);
            _popupForm.Show();
            _popupForm.Activate();
            RunCycle();
        }

        private void InstallSilentTask()
        {
            try
            {
                string args = "/Create /TN \"CosmoQuatroOptimizer\" /TR \"\\\"" + Application.ExecutablePath + "\\\"\" /SC ONLOGON /RL HIGHEST /F";
                Process.Start(new ProcessStartInfo("schtasks.exe", args) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden });
                _managedFallback.AddLog("Автозапуск: задача CosmoQuatroOptimizer создана.");
                SwitchTab(true);
                RunCycle();
            }
            catch (Exception ex) { _managedFallback.AddLog("Ошибка автозапуска: " + ex.Message); }
        }

        private void ExitApp()
        {
            _analyzeTimer.Stop();
            _engine.ShutdownCleanup();
            _trayIcon.Visible = false;
            Application.Exit();
        }

        [STAThread]
        static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new CosmoTrayApp());
        }
    }
}
