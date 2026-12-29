using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.ServiceProcess;

namespace CosmoWin
{
    public partial class ManagedMaxEngine
    {
        private void InitWhitelist()
        {
            string[] defaults = new string[] {
                "idle", "system", "csrss", "smss", "wininit", "services", "lsass",
                "svchost", "dwm", "explorer", "taskmgr", "audiodg", "conhost", "winlogon",
                "discord", "telegram", "teamspeak", "ts3client_win64", "skype", "zoom",
                "cosmowin", "cosmoquatro"
            };
            foreach (string d in defaults) _whitelist.Add(d);

            if (!File.Exists(_whitelistPath))
            {
                File.WriteAllLines(_whitelistPath, new string[] {
                    "# Белый список процессов (по одному на строку без .exe)",
                    "discord",
                    "telegram"
                });
            }
            else
            {
                foreach (string line in File.ReadAllLines(_whitelistPath))
                {
                    string clean = line.Trim().Replace(".exe", "");
                    if (!string.IsNullOrEmpty(clean) && !clean.StartsWith("#"))
                        _whitelist.Add(clean);
                }
            }
        }

        private void LoadHabits()
        {
            if (!File.Exists(_habitsPath)) return;
            try
            {
                foreach (string line in File.ReadAllLines(_habitsPath))
                {
                    string[] parts = line.Split('=');
                    int val;
                    if (parts.Length == 2 && int.TryParse(parts[1], out val))
                        _habitScores[parts[0]] = val;
                }
            }
            catch { }
        }

        private void SaveHabits()
        {
            try
            {
                string[] lines = _habitScores.Select(kv => kv.Key + "=" + kv.Value).ToArray();
                File.WriteAllLines(_habitsPath, lines);
            }
            catch { }
        }

        public void AddLog(string msg)
        {
            lock (_logs)
            {
                string entry = "[" + DateTime.Now.ToString("HH:mm:ss") + "] " + msg;
                _logs.Insert(0, entry);
                if (_logs.Count > 80) _logs.RemoveAt(_logs.Count - 1);
            }
        }

        public List<string> GetRecentLogs()
        {
            lock (_logs) { return new List<string>(_logs); }
        }

        private bool IsForegroundFullscreen(IntPtr hWnd, string procName)
        {
            if (hWnd == IntPtr.Zero) return false;
            if (procName.Equals("explorer", StringComparison.OrdinalIgnoreCase)) return false;

            NativeApi.RECT rect;
            if (!NativeApi.GetWindowRect(hWnd, out rect)) return false;

            int screenW = NativeApi.GetSystemMetrics(0);
            int screenH = NativeApi.GetSystemMetrics(1);
            return (rect.Right - rect.Left) >= screenW && (rect.Bottom - rect.Top) >= screenH;
        }

        private void UpdateTimerResolution(bool enableHighPrecision)
        {
            if (enableHighPrecision && !_highTimerActive)
            {
                uint current;
                if (NativeApi.NtSetTimerResolution(10000, true, out current) == 0)
                {
                    _highTimerActive = true;
                    _currentTimerMs = Math.Round(current / 10000.0, 2);
                    AddLog("Kernel Timer: точность " + _currentTimerMs + " мс");
                }
            }
            else if (!enableHighPrecision && _highTimerActive)
            {
                uint current;
                NativeApi.NtSetTimerResolution(156250, false, out current);
                _highTimerActive = false;
                _currentTimerMs = 15.6;
                AddLog("Kernel Timer: возврат к 15.6 мс");
            }
        }

        private void ManageBackgroundServices(bool pauseForFullscreen)
        {
            string[] targetServices = new string[] { "WSearch", "BITS" };
            if (pauseForFullscreen && !_servicesPausedForBoost)
            {
                foreach (string svcName in targetServices)
                {
                    try
                    {
                        using (ServiceController sc = new ServiceController(svcName))
                        {
                            if (sc.Status == ServiceControllerStatus.Running && sc.CanPauseAndContinue)
                            {
                                sc.Pause();
                                _pausedServices.Add(svcName);
                            }
                        }
                    }
                    catch { }
                }
                _servicesPausedForBoost = true;
                if (_pausedServices.Count > 0)
                    AddLog("Службы: пауза (" + string.Join(", ", _pausedServices.ToArray()) + ")");
            }
            else if (!pauseForFullscreen && _servicesPausedForBoost)
            {
                foreach (string svcName in _pausedServices)
                {
                    try
                    {
                        using (ServiceController sc = new ServiceController(svcName))
                        {
                            if (sc.Status == ServiceControllerStatus.Paused)
                                sc.Continue();
                        }
                    }
                    catch { }
                }
                if (_pausedServices.Count > 0)
                    AddLog("Службы: возобновлены (" + string.Join(", ", _pausedServices.ToArray()) + ")");
                _pausedServices.Clear();
                _servicesPausedForBoost = false;
            }
        }
    }
}
