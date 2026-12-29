using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace CosmoWin
{
    public class RustBridgeEngine : IOptimizerEngine
    {
        private readonly ManagedMaxEngine _fallback;

        public RustBridgeEngine(ManagedMaxEngine fallback) { _fallback = fallback; }
        public string EngineName { get { return "Rust Native Core (cosmo_core.dll)"; } }
        public bool IsNative { get { return true; } }

        public SystemSnapshot AnalyzeAndOptimize()
        {
            SystemSnapshot snap = _fallback.CollectBaseMetrics();
            snap.CoreEngineName = EngineName;
            snap.IsRustCoreLoaded = true;
            try
            {
                StringBuilder sb = new StringBuilder(512);
                int code = NativeApi.cosmo_run_cycle(sb, sb.Capacity);
                snap.Verdict = sb.Length > 0 ? sb.ToString() : "Rust Core активен (код " + code + ")";
            }
            catch (Exception ex) { snap.Verdict = "Ошибка Rust FFI: " + ex.Message; }
            return snap;
        }

        public List<string> GetRecentLogs() { return _fallback.GetRecentLogs(); }
        public void ApplyDeepSystemTweaks() { _fallback.ApplyDeepSystemTweaks(); }
        public void RunAbBenchmark() { _fallback.RunAbBenchmark(); }
        public void ShutdownCleanup() { _fallback.ShutdownCleanup(); }
    }

    public partial class ManagedMaxEngine : IOptimizerEngine
    {
        private readonly List<string> _logs = new List<string>();
        private readonly HashSet<string> _whitelist = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<int, ulong> _lastIoBytes = new Dictionary<int, ulong>();
        private readonly Dictionary<string, int> _habitScores = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<int> _throttledPids = new HashSet<int>();
        private readonly List<string> _pausedServices = new List<string>();

        private readonly string _whitelistPath;
        private readonly string _habitsPath;
        private readonly bool _isWin10OrNewer;
        private readonly string _hardwareTier;
        private readonly string _osName;
        private readonly int _cpuCount;

        private long _freedRamSessionMb = 0;
        private int _stuttersAbsorbed = 0;
        private string _lastActiveProc = "";
        private bool _highTimerActive = false;
        private double _currentTimerMs = 15.6;
        private bool _servicesPausedForBoost = false;
        private uint _currentQuantumMode = 0;
        private volatile bool _running = true;

        public string EngineName { get { return "CosmoMax Zero-Overhead v2.0"; } }
        public bool IsNative { get { return false; } }
        public ManagedMaxEngine()
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            _whitelistPath = Path.Combine(baseDir, "whitelist.txt");
            _habitsPath = Path.Combine(baseDir, "habits.dat");
            _cpuCount = Environment.ProcessorCount;

            NativeApi.MEMORYSTATUSEX mem = new NativeApi.MEMORYSTATUSEX();
            NativeApi.GlobalMemoryStatusEx(mem);
            long totalRamGb = (long)(mem.ullTotalPhys / 1073741824);

            _hardwareTier = totalRamGb + " ГБ ОЗУ / " + _cpuCount + " потоков";

            Version osVer = Environment.OSVersion.Version;
            _isWin10OrNewer = osVer.Major >= 10;
            _osName = DetectOsName(osVer);

            InitWhitelist();
            LoadHabits();
            StartShockAbsorberThread();
            AddLog("Zero-Overhead ядро запущено (" + _hardwareTier + ")");
        }

        private string DetectOsName(Version v)
        {
            if (v.Major == 10 && v.Build >= 22000) return "Windows 11 (Build " + v.Build + ")";
            if (v.Major == 10) return "Windows 10 (Build " + v.Build + ")";
            if (v.Major == 6 && v.Minor == 3) return "Windows 8.1";
            if (v.Major == 6 && v.Minor == 2) return "Windows 8";
            if (v.Major == 6 && v.Minor == 1) return "Windows 7";
            return "Windows NT " + v.Major + "." + v.Minor;
        }
    }
}
