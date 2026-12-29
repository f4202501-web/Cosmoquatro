using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32;

namespace CosmoWin
{
    public partial class ManagedMaxEngine
    {
        private DateTime _lastStandbyPurge = DateTime.MinValue;

        private void StartShockAbsorberThread()
        {
            Thread sensor = new Thread(() =>
            {
                DateTime lastAbsorb = DateTime.MinValue;
                while (_running)
                {
                    Thread.Sleep(250);
                    if (!_highTimerActive) continue;
                    double jitter = MeasureSystemMspt();
                    if (jitter > 4.0 && (DateTime.Now - lastAbsorb).TotalSeconds > 5)
                    {
                        lastAbsorb = DateTime.Now;
                        _stuttersAbsorbed++;
                        AbsorbIoSpike(jitter);
                    }
                }
            });
            sensor.IsBackground = true;
            sensor.Priority = ThreadPriority.AboveNormal;
            sensor.Start();
        }

        private void AbsorbIoSpike(double spikeMs)
        {
            uint fgPid = 0;
            IntPtr hWnd = NativeApi.GetForegroundWindow();
            if (hWnd != IntPtr.Zero) NativeApi.GetWindowThreadProcessId(hWnd, out fgPid);

            string culprit = "";
            ulong maxDelta = 0;
            foreach (Process p in Process.GetProcesses())
            {
                try
                {
                    if (p.Id <= 4 || p.Id == fgPid || _whitelist.Contains(p.ProcessName)) continue;
                    NativeApi.IO_COUNTERS io;
                    if (NativeApi.GetProcessIoCounters(p.Handle, out io))
                    {
                        ulong total = io.ReadTransferCount + io.WriteTransferCount;
                        ulong prev;
                        if (_lastIoBytes.TryGetValue(p.Id, out prev) && total > prev)
                        {
                            ulong delta = total - prev;
                            if (delta > maxDelta) { maxDelta = delta; culprit = p.ProcessName; }
                            if (delta > 5 * 1048576)
                            {
                                int lowIo = NativeApi.IoPriorityVeryLow;
                                NativeApi.NtSetInformationProcess(p.Handle, NativeApi.ProcessIoPriority, ref lowIo, sizeof(int));
                            }
                        }
                        _lastIoBytes[p.Id] = total;
                    }
                }
                catch { }
                finally { p.Dispose(); }
            }
            if (!string.IsNullOrEmpty(culprit) && maxDelta > 5 * 1048576)
                AddLog("Anti-Stutter: погашен дисковый всплеск (" + spikeMs + " мс) у " + culprit + ".exe");
        }

        public double MeasureSystemMspt()
        {
            long freq = Stopwatch.Frequency;
            long t1 = Stopwatch.GetTimestamp();
            Thread.Sleep(1);
            long t2 = Stopwatch.GetTimestamp();
            return Math.Round((t2 - t1) * 1000.0 / freq, 2);
        }

        public SystemSnapshot CollectBaseMetrics()
        {
            NativeApi.MEMORYSTATUSEX mem = new NativeApi.MEMORYSTATUSEX();
            NativeApi.GlobalMemoryStatusEx(mem);

            uint fgPid = 0;
            IntPtr hWnd = NativeApi.GetForegroundWindow();
            if (hWnd != IntPtr.Zero) NativeApi.GetWindowThreadProcessId(hWnd, out fgPid);

            string activeName = "Рабочий стол";
            if (fgPid > 0)
            {
                try { activeName = Process.GetProcessById((int)fgPid).ProcessName; }
                catch { }
            }

            bool isFs = IsForegroundFullscreen(hWnd, activeName);
            SystemSnapshot snap = new SystemSnapshot();
            snap.OsName = _osName;
            snap.HardwareTier = _hardwareTier;
            snap.CoreEngineName = EngineName;
            snap.IsRustCoreLoaded = false;
            snap.IsFullscreenBoostActive = isFs;
            snap.CurrentTimerMs = _currentTimerMs;
            snap.SystemMspt = MeasureSystemMspt();
            snap.StuttersAbsorbed = _stuttersAbsorbed;
            snap.RamLoadPercent = (int)mem.dwMemoryLoad;
            snap.FreeRamMb = (long)(mem.ullAvailPhys / 1048576);
            snap.TotalRamMb = (long)(mem.ullTotalPhys / 1048576);
            snap.FreedRamSessionMb = _freedRamSessionMb;
            snap.ThrottledCount = _throttledPids.Count;
            snap.ActiveProcessName = activeName;
            return snap;
        }
        public SystemSnapshot AnalyzeAndOptimize()
        {
            SystemSnapshot snap = CollectBaseMetrics();
            uint fgPid = 0;
            IntPtr hWnd = NativeApi.GetForegroundWindow();
            if (hWnd != IntPtr.Zero) NativeApi.GetWindowThreadProcessId(hWnd, out fgPid);

            bool windowChanged = !string.Equals(_lastActiveProc, snap.ActiveProcessName, StringComparison.OrdinalIgnoreCase);
            _lastActiveProc = snap.ActiveProcessName;

            // 1. Точный таймер 1.0 мс и быстрые кванты планировщика только в полноэкранном режиме
            UpdateTimerResolution(snap.IsFullscreenBoostActive);
            UpdateSchedulerQuantums(snap.IsFullscreenBoostActive);
            ManageBackgroundServices(snap.IsFullscreenBoostActive);

            // 2. Сброс мертвого кэша ожидания (Standby List) только при критическом дефиците ОЗУ (>90%) и не чаще раза в 10 мин
            if (snap.RamLoadPercent >= 90 && (DateTime.Now - _lastStandbyPurge).TotalMinutes >= 10)
            {
                PurgeStandbyCache(snap.FreeRamMb);
            }

            // 3. Бережный I/O щит: снижаем только приоритет диска у процессов, которые грузят диск в фоне, не трогая их CPU и RAM
            _throttledPids.Clear();
            foreach (Process p in Process.GetProcesses())
            {
                try
                {
                    if (p.Id <= 4) continue;
                    if (p.Id == fgPid || string.Equals(p.ProcessName, snap.ActiveProcessName, StringComparison.OrdinalIgnoreCase))
                    {
                        if (snap.IsFullscreenBoostActive && p.PriorityClass == ProcessPriorityClass.Normal)
                            p.PriorityClass = ProcessPriorityClass.AboveNormal;
                        else if (!snap.IsFullscreenBoostActive && p.PriorityClass == ProcessPriorityClass.AboveNormal)
                            p.PriorityClass = ProcessPriorityClass.Normal;
                        continue;
                    }

                    if (_whitelist.Contains(p.ProcessName)) continue;

                    if (CheckAndThrottleIoSpam(p))
                    {
                        _throttledPids.Add(p.Id);
                        RecordHabit(p.ProcessName, 1);
                    }
                }
                catch { }
                finally { p.Dispose(); }
            }

            if (windowChanged) SaveHabits();
            snap.FreedRamSessionMb = _freedRamSessionMb;
            snap.ThrottledCount = _throttledPids.Count;
            snap.CurrentTimerMs = _currentTimerMs;
            snap.SystemMspt = MeasureSystemMspt();
            snap.StuttersAbsorbed = _stuttersAbsorbed;
            snap.Verdict = BuildSmartVerdict(snap);
            return snap;
        }

        private void UpdateSchedulerQuantums(bool gameMode)
        {
            uint targetMode = gameMode ? 0x26u : 0x18u;
            if (_currentQuantumMode == targetMode) return;
            try
            {
                using (RegistryKey key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\PriorityControl", true))
                {
                    if (key != null)
                    {
                        key.SetValue("Win32PrioritySeparation", (int)targetMode, RegistryValueKind.DWord);
                        _currentQuantumMode = targetMode;
                        AddLog("Quantum Guard: кванты планировщика -> 0x" + targetMode.ToString("X"));
                    }
                }
            }
            catch { }
        }

        private void PurgeStandbyCache(long freeBeforeMb)
        {
            try
            {
                int cmd = NativeApi.MemoryPurgeStandbyList;
                if (NativeApi.NtSetSystemInformation(NativeApi.SystemMemoryListInformation, ref cmd, sizeof(int)) == 0)
                {
                    _lastStandbyPurge = DateTime.Now;
                    NativeApi.MEMORYSTATUSEX memAfter = new NativeApi.MEMORYSTATUSEX();
                    NativeApi.GlobalMemoryStatusEx(memAfter);
                    long freeAfterMb = (long)(memAfter.ullAvailPhys / 1048576);
                    long gained = Math.Max(0, freeAfterMb - freeBeforeMb);
                    _freedRamSessionMb += gained;
                    AddLog("Standby Purger: освобождено " + gained + " МБ мертвого кэша ОС.");
                }
            }
            catch { }
        }

        private bool CheckAndThrottleIoSpam(Process p)
        {
            NativeApi.IO_COUNTERS io;
            if (!NativeApi.GetProcessIoCounters(p.Handle, out io)) return false;

            ulong totalBytes = io.ReadTransferCount + io.WriteTransferCount;
            ulong prevBytes;
            bool isSpamming = false;

            if (_lastIoBytes.TryGetValue(p.Id, out prevBytes) && totalBytes > prevBytes)
            {
                ulong deltaMb = (totalBytes - prevBytes) / 1048576;
                if (deltaMb >= 20)
                {
                    int lowIo = NativeApi.IoPriorityVeryLow;
                    NativeApi.NtSetInformationProcess(p.Handle, NativeApi.ProcessIoPriority, ref lowIo, sizeof(int));
                    AddLog("I/O Shield: снижен приоритет диска у " + p.ProcessName + ".exe (" + deltaMb + " МБ)");
                    isSpamming = true;
                }
            }
            _lastIoBytes[p.Id] = totalBytes;
            return isSpamming;
        }

        private void RecordHabit(string procName, int weight)
        {
            int current;
            _habitScores.TryGetValue(procName, out current);
            if (current < 100) _habitScores[procName] = current + weight;
        }

        private string BuildSmartVerdict(SystemSnapshot s)
        {
            string head = "MSPT: " + s.SystemMspt + " мс | Погашено I/O-фризов: " + s.StuttersAbsorbed;
            if (s.IsFullscreenBoostActive)
                return head + " | Игровой буст (" + s.ActiveProcessName + ", 1.0 мс).";
            return head + " | Zero-Overhead режим (" + s.ActiveProcessName + ").";
        }

        public void RunAbBenchmark()
        {
            AddLog("=== ЗАПУСК A/B ТЕСТА ОТКЛИКА ПЛАНИРОВЩИКА ===");
            bool wasHigh = _highTimerActive;
            UpdateTimerResolution(false);
            Thread.Sleep(50);
            double msptBefore = MeasureSystemMspt();
            UpdateTimerResolution(true);
            Thread.Sleep(50);
            double msptAfter = MeasureSystemMspt();
            UpdateTimerResolution(wasHigh);
            double gain = Math.Round(msptBefore / Math.Max(0.1, msptAfter), 1);
            AddLog("A/B Результат: задержка тика снижена с " + msptBefore + " мс до " + msptAfter + " мс (отклик быстрее в " + gain + "x раз)");
        }

        public void ApplyDeepSystemTweaks()
        {
            try
            {
                using (RegistryKey key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile", true))
                {
                    if (key != null) key.SetValue("SystemResponsiveness", 10, RegistryValueKind.DWord);
                }
                using (RegistryKey tcpKey = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces", true))
                {
                    if (tcpKey != null)
                    {
                        foreach (string subName in tcpKey.GetSubKeyNames())
                        {
                            using (RegistryKey iface = tcpKey.OpenSubKey(subName, true))
                            {
                                if (iface != null && iface.GetValue("DhcpIPAddress") != null)
                                {
                                    iface.SetValue("TcpAckFrequency", 1, RegistryValueKind.DWord);
                                    iface.SetValue("TCPNoDelay", 1, RegistryValueKind.DWord);
                                }
                            }
                        }
                    }
                }
                AddLog("Системный тюнинг: SystemResponsiveness и TCPNoDelay применены.");
            }
            catch (Exception ex) { AddLog("Тюнинг: запустите от администратора (" + ex.Message + ")"); }
        }

        public void ShutdownCleanup()
        {
            _running = false;
            UpdateTimerResolution(false);
            ManageBackgroundServices(false);
            SaveHabits();
        }
    }
}
