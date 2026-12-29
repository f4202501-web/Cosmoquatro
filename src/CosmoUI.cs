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
        private Label _lblEngineBadge;
        private ListBox _logBox;
        private string _lastLogHead = "";

        public CosmoTrayApp()
        {
            _managedFallback = new ManagedMaxEngine();
            string rustDllPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "cosmo_core.dll");
            _engine = File.Exists(rustDllPath) ? (IOptimizerEngine)new RustBridgeEngine(_managedFallback) : _managedFallback;

            _popupForm = BuildMainWindow();

            _trayIcon = new NotifyIcon();
            _trayIcon.Icon = SystemIcons.Shield;
            _trayIcon.Text = "CosmoQuatro — Zero-Overhead";
            _trayIcon.Visible = true;
            _trayIcon.Click += (s, e) => ToggleWindow();

            ContextMenu menu = new ContextMenu();
            menu.MenuItems.Add("Открыть отчет", (s, e) => ShowWindow());
            menu.MenuItems.Add("Тест эффективности (До / После MSPT)", (s, e) => { ShowWindow(); _engine.RunAbBenchmark(); RunCycle(); });
            menu.MenuItems.Add("Системный тюнинг (TCP / Реестр)", (s, e) => { _engine.ApplyDeepSystemTweaks(); RunCycle(); });
            menu.MenuItems.Add("Тихий автозапуск (Планировщик)", (s, e) => InstallSilentTask());
            menu.MenuItems.Add("Открыть папку (whitelist.txt)", (s, e) => Process.Start("explorer.exe", AppDomain.CurrentDomain.BaseDirectory));
            menu.MenuItems.Add("-");
            menu.MenuItems.Add("Выход", (s, e) => ExitApp());
            _trayIcon.ContextMenu = menu;

            _analyzeTimer = new Timer();
            _analyzeTimer.Interval = 4000;
            _analyzeTimer.Tick += (s, e) => RunCycle();
            _analyzeTimer.Start();

            RunCycle();
        }

        private Form BuildMainWindow()
        {
            Form f = new Form();
            f.Text = "CosmoQuatro Analyzer";
            f.Size = new Size(440, 420);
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

            Panel root = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12) };

            _lblEngineBadge = new Label
            {
                Dock = DockStyle.Top,
                Height = 22,
                ForeColor = _engine.IsNative ? Color.LightGreen : Color.Gray,
                Font = new Font("Segoe UI", 8F),
                Text = "Ядро: " + _engine.EngineName
            };

            _lblVerdict = new Label
            {
                Dock = DockStyle.Top,
                Height = 38,
                Font = new Font("Segoe UI", 9.5F, FontStyle.Bold),
                ForeColor = Color.FromArgb(96, 205, 255),
                Text = "Инициализация..."
            };

            _lblMetrics = new Label
            {
                Dock = DockStyle.Top,
                Height = 54,
                BackColor = Color.FromArgb(32, 32, 38),
                Padding = new Padding(8),
                Text = "ОЗУ: --%"
            };

            Label lblLogTitle = new Label
            {
                Dock = DockStyle.Top,
                Height = 24,
                Padding = new Padding(0, 6, 0, 0),
                ForeColor = Color.Gray,
                Text = "Отчет анализатора (ПКМ по иконке в трее -> Тест MSPT):"
            };

            _logBox = new ListBox
            {
                Dock = DockStyle.Fill,
                BackColor = Color.FromArgb(18, 18, 21),
                ForeColor = Color.FromArgb(210, 210, 220),
                BorderStyle = BorderStyle.None,
                Font = new Font("Consolas", 8.2F)
            };

            root.Controls.Add(_logBox);
            root.Controls.Add(lblLogTitle);
            root.Controls.Add(_lblMetrics);
            root.Controls.Add(_lblVerdict);
            root.Controls.Add(_lblEngineBadge);
            f.Controls.Add(root);
            return f;
        }

        private void RunCycle()
        {
            SystemSnapshot snap = _engine.AnalyzeAndOptimize();
            _trayIcon.Text = "CosmoQuatro | MSPT: " + snap.SystemMspt + " мс | ОЗУ: " + snap.RamLoadPercent + "%";
            if (!_popupForm.Visible) return;

            _lblEngineBadge.Text = snap.CoreEngineName + " | " + snap.HardwareTier;
            _lblVerdict.Text = snap.Verdict;
            _lblMetrics.Text = string.Format(
                "ОЗУ: {0}% ({1}/{2} МБ) | Кэш очищен: {3} МБ\nТаймер: {4} мс | MSPT: {5} мс | Погашено I/O-фризов: {6}",
                snap.RamLoadPercent, snap.FreeRamMb, snap.TotalRamMb,
                snap.FreedRamSessionMb, snap.CurrentTimerMs, snap.SystemMspt, snap.StuttersAbsorbed);

            List<string> logs = _engine.GetRecentLogs();
            string currentHead = logs.Count > 0 ? logs[0] : "";
            if (currentHead != _lastLogHead)
            {
                _lastLogHead = currentHead;
                _logBox.BeginUpdate();
                _logBox.Items.Clear();
                foreach (string line in logs) _logBox.Items.Add(line);
                _logBox.EndUpdate();
            }
        }

        private void ToggleWindow()
        {
            if (_popupForm.Visible) _popupForm.Hide();
            else ShowWindow();
        }

        private void ShowWindow()
        {
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            _popupForm.Location = new Point(wa.Right - _popupForm.Width - 12, wa.Bottom - _popupForm.Height - 12);
            _popupForm.Show();
            _popupForm.Activate();
            _lastLogHead = "";
            RunCycle();
        }

        private void InstallSilentTask()
        {
            try
            {
                string args = "/Create /TN \"CosmoQuatroOptimizer\" /TR \"\\\"" + Application.ExecutablePath + "\\\"\" /SC ONLOGON /RL HIGHEST /F";
                Process.Start(new ProcessStartInfo("schtasks.exe", args) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden });
                _managedFallback.AddLog("Автозапуск: задача CosmoQuatroOptimizer создана.");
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

