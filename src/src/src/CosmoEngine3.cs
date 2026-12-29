using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace CosmoWin
{
    public partial class ManagedMaxEngine
    {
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
            snap.CoreEngineName = EngineName;
            snap.IsRustCoreLoaded = false;
            snap.IsFullscreenBoostActive = isFs;
            snap.CurrentTimerMs = _currentTimerMs;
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

            UpdateTimerResolution(snap.IsFullscreenBoostActive);
            ManageBackgroundServices(snap.IsFullscreenBoostActive);

            bool highMem = snap.RamLoadPercent >= 80;
            int actions = 0;
            _throttledPids.Clear();

            Process[] allProcs = Process.GetProcesses();
            foreach (Process p in allProcs)
            {
                try
                {
                    if (p.Id <= 4) continue;
                    if (p.Id == fgPid)
                    {
                        BoostActiveProcess(p, snap.IsFullscreenBoostActive);
                        continue;
                    }

                    string name = p.ProcessName;
                    if (_whitelist.Contains(name)) continue;

                    long ramMb = p.WorkingSet64 / 1048576;
                    bool isHeavyBg = ramMb > 160;
                    int habitWeight = _habitScores.ContainsKey(name) ? _habitScores[name] : 0;

                    if (CheckAndThrottleIoSpam(p))
                    {
                        RecordHabit(name, 2);
                        actions++;
                    }

                    if (isHeavyBg || habitWeight >= 5 || snap.IsFullscreenBoostActive)
                    {
                        ThrottleBackgroundProcess(p, windowChanged && habitWeight >= 5);
                        _throttledPids.Add(p.Id);
                        if (isHeavyBg) RecordHabit(name, 1);
                    }

                    if (highMem && ramMb > 140 && CanCleanRam(p.Id))
                    {
                        long before = p.WorkingSet64;
                        if (NativeApi.EmptyWorkingSet(p.Handle))
                        {
                            p.Refresh();
                            long savedMb = Math.Max(0, (before - p.WorkingSet64) / 1048576);
                            if (savedMb > 12)
                            {
                                _freedRamSessionMb += savedMb;
                                _ramCooldowns[p.Id] = DateTime.Now.AddMinutes(15);
                                AddLog("ОЗУ: сжато " + savedMb + " МБ у " + name + ".exe");
                                actions++;
                            }
                        }
                    }
                }
                catch { }
                finally { p.Dispose(); }
            }

            if (windowChanged) SaveHabits();

            snap.FreedRamSessionMb = _freedRamSessionMb;
            snap.ThrottledCount = _throttledPids.Count;
            snap.CurrentTimerMs = _currentTimerMs;
            snap.Verdict = BuildVerdict(snap, highMem, actions);
            return snap;
        }
        private bool CheckAndThrottleIoSpam(Process p)
        {
            NativeApi.IO_COUNTERS io;
            if (!NativeApi.GetProcessIoCounters(p.Handle, out io)) return false;

            ulong totalBytes = io.ReadTransferCount + io.WriteTransferCount;
            ulong prevBytes;
            bool isSpamming = false;

            if (_lastIoBytes.TryGetValue(p.Id, out prevBytes))
            {
                ulong deltaMb = (totalBytes - prevBytes) / 1048576;
                if (deltaMb >= 12)
                {
                    int lowIo = NativeApi.IoPriorityVeryLow;
                    NativeApi.NtSetInformationProcess(p.Handle, NativeApi.ProcessIoPriority, ref lowIo, sizeof(int));
                    AddLog("I/O Shield: снижен диск у " + p.ProcessName + ".exe (" + deltaMb + " МБ)");
                    isSpamming = true;
                }
            }
            _lastIoBytes[p.Id] = totalBytes;
            return isSpamming;
        }

        private void ThrottleBackgroundProcess(Process p, bool predictive)
        {
            if (_isWin10OrNewer)
            {
                NativeApi.PROCESS_POWER_THROTTLING_STATE state = new NativeApi.PROCESS_POWER_THROTTLING_STATE();
                state.Version = NativeApi.PROCESS_POWER_THROTTLING_CURRENT_VERSION;
                state.ControlMask = NativeApi.PROCESS_POWER_THROTTLING_EXECUTION_SPEED;
                state.StateMask = NativeApi.PROCESS_POWER_THROTTLING_EXECUTION_SPEED;
                NativeApi.SetProcessInformation(p.Handle, NativeApi.ProcessPowerThrottling, ref state, Marshal.SizeOf(state));
            }
            else if (p.PriorityClass == ProcessPriorityClass.Normal)
            {
                p.PriorityClass = ProcessPriorityClass.BelowNormal;
            }

            int lowIo = NativeApi.IoPriorityVeryLow;
            NativeApi.NtSetInformationProcess(p.Handle, NativeApi.ProcessIoPriority, ref lowIo, sizeof(int));

            if (_cpuCount >= 2)
            {
                long allMask = (1L << Math.Min(_cpuCount, 62)) - 1;
                long noCore0 = allMask & ~1L;
                if (noCore0 > 0)
                {
                    try { p.ProcessorAffinity = (IntPtr)noCore0; }
                    catch { }
                }
            }

            if (predictive) AddLog("Предиктив: усыплен потребитель " + p.ProcessName + ".exe");
        }

        private void BoostActiveProcess(Process p, bool isFullscreen)
        {
            try
            {
                if (_isWin10OrNewer)
                {
                    NativeApi.PROCESS_POWER_THROTTLING_STATE state = new NativeApi.PROCESS_POWER_THROTTLING_STATE();
                    state.Version = NativeApi.PROCESS_POWER_THROTTLING_CURRENT_VERSION;
                    state.ControlMask = NativeApi.PROCESS_POWER_THROTTLING_EXECUTION_SPEED;
                    state.StateMask = 0;
                    NativeApi.SetProcessInformation(p.Handle, NativeApi.ProcessPowerThrottling, ref state, Marshal.SizeOf(state));
                }

                if (_cpuCount >= 2)
                {
                    long allMask = (1L << Math.Min(_cpuCount, 62)) - 1;
                    try { p.ProcessorAffinity = (IntPtr)allMask; }
                    catch { }
                }

                if (isFullscreen && p.PriorityClass == ProcessPriorityClass.Normal)
                    p.PriorityClass = ProcessPriorityClass.AboveNormal;
                else if (!isFullscreen && p.PriorityClass == ProcessPriorityClass.BelowNormal)
                    p.PriorityClass = ProcessPriorityClass.Normal;
            }
            catch { }
        }
        private bool CanCleanRam(int pid)
        {
            DateTime until;
            return !_ramCooldowns.TryGetValue(pid, out until) || DateTime.Now >= until;
        }

        private void RecordHabit(string procName, int weight)
        {
            int current;
            _habitScores.TryGetValue(procName, out current);
            if (current < 100) _habitScores[procName] = current + weight;
        }

        private string BuildVerdict(SystemSnapshot s, bool highMem, int actions)
        {
            if (s.IsFullscreenBoostActive)
                return "Полный экран (" + s.ActiveProcessName + "): таймер " + s.CurrentTimerMs + " мс, Core 0 чист.";
            if (highMem)
                return "Высокая загрузка ОЗУ (" + s.RamLoadPercent + "%): активное сжатие фона.";
            if (actions > 0)
                return "Подавлены фоновые всплески (" + actions + "), фризы предотвращены.";
            return "Система сбалансирована | Активно: " + s.ActiveProcessName + " | В Eco-фоне: " + s.ThrottledCount;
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

                if (_isWin10OrNewer)
                {
                    using (RegistryKey bgKey = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\BackgroundAccessApplications"))
                    {
                        if (bgKey != null) bgKey.SetValue("GlobalUserDisabled", 1, RegistryValueKind.DWord);
                    }
                }

                AddLog("Глубокий тюнинг: SystemResponsiveness, TCPNoDelay и UWP применены.");
            }
            catch (Exception ex)
            {
                AddLog("Тюнинг: нужны права администратора для HKLM (" + ex.Message + ")");
            }
        }

        public void ShutdownCleanup()
        {
            UpdateTimerResolution(false);
            ManageBackgroundServices(false);
            SaveHabits();
        }
    }
}
