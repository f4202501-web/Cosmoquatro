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

