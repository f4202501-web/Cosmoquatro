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
