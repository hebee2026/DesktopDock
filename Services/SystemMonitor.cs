using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace DesktopDock.Services
{
    /// <summary>
    /// 壁纸左下角那排 CPU / RAM / GPU 的数据源。
    ///
    /// - CPU：GetSystemTimes 前后差值（不依赖性能计数器，零权限）
    /// - RAM：GlobalMemoryStatusEx 的 dwMemoryLoad
    /// - GPU：性能计数器 "GPU Engine / Utilization Percentage"，把所有引擎加起来（封顶 100）
    ///   GPU 计数器实例会随进程增删变化，所以定期对齐实例名单，避免读到已消失的实例。
    /// </summary>
    public static class SystemMonitor
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct FILEIDTIME
        {
            public uint Low;
            public uint High;
            public ulong Value => ((ulong)High << 32) | Low;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MEMORYSTATUSEX
        {
            public uint dwLength;
            public uint dwMemoryLoad;
            public ulong ullTotalPhys;
            public ulong ullAvailPhys;
            public ulong ullTotalPageFile;
            public ulong ullAvailPageFile;
            public ulong ullTotalVirtual;
            public ulong ullAvailVirtual;
            public ulong ullAvailExtendedVirtual;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetSystemTimes(out FILEIDTIME idleTime, out FILEIDTIME kernelTime, out FILEIDTIME userTime);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

        public static double CpuPercent { get; private set; }

        /// <summary>两块显卡的显示顺序反了就把这个打开</summary>
        public static bool SwapGpuOrder { get; set; }
        public static double RamPercent { get; private set; }
        public static double GpuPercent { get; private set; }

        /// <summary>按显示适配器拆开的 GPU 占用（0 = 第一个适配器，通常是核显）</summary>
        public static double Gpu0Percent { get; private set; }
        public static double Gpu1Percent { get; private set; }

        /// <summary>磁盘活动时间（%）</summary>
        public static double DiskPercent { get; private set; }

        /// <summary>CPU 实时频率（MHz，按 PDH 性能百分比 × 基准频率估算）</summary>
        public static double CpuMhz { get; private set; }

        /// <summary>基准频率（MHz）</summary>
        public static int CpuBaseMhz { get; private set; }

        /// <summary>每个逻辑处理器的占用率（任务管理器那种 24 格小图的数据源）</summary>
        public static double[] CpuCores { get; } = new double[Environment.ProcessorCount];

        private static PerformanceCounterCategory _cpuCoreCategory;
        private static DateTime _cpuCoreCategoryAt = DateTime.MinValue;
        private static readonly Dictionary<string, CounterSample> _cpuCorePrev =
            new Dictionary<string, CounterSample>(StringComparer.Ordinal);

        private static void SampleCpuCores()
        {
            try
            {
                if (_cpuCoreCategory == null || DateTime.Now - _cpuCoreCategoryAt > TimeSpan.FromSeconds(10))
                {
                    _cpuCoreCategoryAt = DateTime.Now;
                    _cpuCoreCategory = new PerformanceCounterCategory("Processor Information");
                }

                InstanceDataCollectionCollection data = _cpuCoreCategory.ReadCategory();
                InstanceDataCollection coll = FindCounter(data, "% Processor Time");
                if (coll == null) return;

                var next = new Dictionary<string, CounterSample>(StringComparer.Ordinal);
                foreach (InstanceData inst in coll.Values)
                {
                    string name = inst.InstanceName;
                    int comma = name.IndexOf(',');
                    if (comma <= 0) continue;

                    if (!int.TryParse(name.Substring(0, comma), out int cpu) || cpu != 0) continue;
                    if (!int.TryParse(name.Substring(comma + 1), out int core)) continue;
                    if (core < 0 || core >= CpuCores.Length) continue;

                    double v = 0;
                    if (_cpuCorePrev.TryGetValue(name, out CounterSample prev))
                        v = CounterSample.Calculate(prev, inst.Sample);

                    next[name] = inst.Sample;
                    CpuCores[core] = Math.Max(0, Math.Min(100, v));
                }

                _cpuCorePrev.Clear();
                foreach (var kv in next) _cpuCorePrev[kv.Key] = kv.Value;
            }
            catch { }
        }

        /// <summary>内存用量（GB）</summary>
        public static double RamUsedGb { get; private set; }
        public static double RamTotalGb { get; private set; }
        public static double RamAvailGb { get; private set; }
        public static double RamCommittedGb { get; private set; }

        /// <summary>磁盘读写速度（字节/秒）</summary>
        public static double DiskReadBps { get; private set; }
        public static double DiskWriteBps { get; private set; }

        /// <summary>以太网上传/下载速度（字节/秒）</summary>
        public static double NetDownBps { get; private set; }
        public static double NetUpBps { get; private set; }

        /// <summary>显存：所有适配器里占用最高的那块（MB）与占比</summary>
        public static double VramUsedMb { get; private set; }
        public static double SharedVramUsedMb { get; private set; }
        public static double VramTotalMb { get; private set; }
        public static double VramPercent { get; private set; }

        private static PerformanceCounterCategory _vramCategory;
        private static DateTime _vramCategoryAt = DateTime.MinValue;
        private static double _vramTotalBytes;
        private static bool _vramLogged;

        private static ulong _lastIdle;
        private static ulong _lastKernel;
        private static ulong _lastUser;
        private static bool _hasCpuBaseline;

        private static PerformanceCounterCategory _gpuCategory;
        private static DateTime _gpuCategoryAt = DateTime.MinValue;
        private static DateTime _gpuLogAt = DateTime.MinValue;
        private static readonly Dictionary<string, CounterSample> _gpuPrev =
            new Dictionary<string, CounterSample>(StringComparer.Ordinal);

        // 每个适配器见过的最高占用：用来把"Microsoft Basic Render Driver"这类幽灵适配器筛掉
        private static readonly Dictionary<string, double> _luidPeak =
            new Dictionary<string, double>(StringComparer.Ordinal);

        private static readonly bool _diagnoseNoGpu = Environment.GetEnvironmentVariable("DD_NO_GPU_SAMPLE") == "1";
        private static readonly object _sampleLock = new object();

        public static void Sample()
        {
            // 定时器在后台线程采样，启动阶段 UI 线程也会调一次，串行化避免计数器并发访问
            lock (_sampleLock)
            {
                SampleCpu();
                SampleRam();
                SampleCpuPerf();
                SampleCpuCores();
                SampleDisk();
                SampleDiskSpeed();
                SampleNet();
                if (!_diagnoseNoGpu) { SampleGpu(); SampleVram(); }

                if (DateTime.Now - _gpuSensorAt > TimeSpan.FromSeconds(2))
                {
                    _gpuSensorAt = DateTime.Now;
                    try { GpuSensors.Sample(); } catch { }
                }
            }
        }

        private static void SampleCpu()
        {
            try
            {
                if (!GetSystemTimes(out FILEIDTIME idle, out FILEIDTIME kernel, out FILEIDTIME user)) return;

                ulong idleNow = idle.Value;
                ulong kernelNow = kernel.Value;
                ulong userNow = user.Value;

                if (!_hasCpuBaseline)
                {
                    _lastIdle = idleNow;
                    _lastKernel = kernelNow;
                    _lastUser = userNow;
                    _hasCpuBaseline = true;
                    return;
                }

                ulong dIdle = idleNow - _lastIdle;
                ulong dKernel = kernelNow - _lastKernel;
                ulong dUser = userNow - _lastUser;

                _lastIdle = idleNow;
                _lastKernel = kernelNow;
                _lastUser = userNow;

                // kernel 时间里包含 idle，所以总时间就是 kernel + user
                ulong total = dKernel + dUser;
                if (total == 0) return;

                double busy = 1.0 - (double)dIdle / total;
                CpuPercent = Math.Max(0, Math.Min(100, busy * 100));
            }
            catch
            {
                // 采集失败保持上一次的值
            }
        }

        private static void SampleRam()
        {
            try
            {
                var status = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX)) };
                if (!GlobalMemoryStatusEx(ref status)) return;
                RamPercent = Math.Max(0, Math.Min(100, status.dwMemoryLoad));
                RamTotalGb = status.ullTotalPhys / 1073741824.0;
                RamUsedGb = (status.ullTotalPhys - status.ullAvailPhys) / 1073741824.0;
                RamAvailGb = status.ullAvailPhys / 1073741824.0;
                RamCommittedGb = (status.ullTotalPageFile - status.ullAvailPageFile) / 1073741824.0;
            }
            catch
            {
                // 忽略
            }
        }

        private static void SampleGpu()
        {
            try
            {
                if (_gpuCategory == null || DateTime.Now - _gpuCategoryAt > TimeSpan.FromSeconds(10))
                {
                    _gpuCategoryAt = DateTime.Now;
                    _gpuCategory = new PerformanceCounterCategory("GPU Engine");
                }

                // 一次 ReadCategory 把整类实例读完：之前给每个引擎实例建一个 PerformanceCounter
                // 再逐个 NextValue，几十上百次 PDH 查询会让显卡驱动停顿，表现为每秒卡一下。
                InstanceDataCollectionCollection data = _gpuCategory.ReadCategory();
                InstanceDataCollection util = FindCounter(data, "Utilization");
                if (util == null)
                {
                    GpuPercent = 0;
                    return;
                }

                // 实例名形如 pid_1234_luid_0x00000000_0x0000F6AC_phys_0_eng_0_engtype_3D
                // 同一个 LUID = 同一块显卡。注意：任务管理器显示的是"最忙的那个引擎"，
                // 不是所有引擎相加（相加会轻松超过 100%）。
                var byLuid = new Dictionary<string, double>(StringComparer.Ordinal);
                var engineByLuid = new Dictionary<string, Dictionary<string, double>>(StringComparer.Ordinal);
                var nextPrev = new Dictionary<string, CounterSample>(StringComparer.Ordinal);
                foreach (InstanceData inst in util.Values)
                {
                    double v = 0;
                    if (_gpuPrev.TryGetValue(inst.InstanceName, out CounterSample prev))
                        v = CounterSample.Calculate(prev, inst.Sample);   // 占有率是速率计数器，要两次采样
                    nextPrev[inst.InstanceName] = inst.Sample;

                    if (v <= 0 || v > 100) continue;

                    string key = LuidKey(inst.InstanceName);
                    if (!byLuid.TryGetValue(key, out double prevVal)) byLuid[key] = v;
                    else if (v > prevVal) byLuid[key] = v;      // 取最大，不求和

                    string eng = EngType(inst.InstanceName);
                    if (eng != null)
                    {
                        if (!engineByLuid.TryGetValue(key, out Dictionary<string, double> map))
                        {
                            map = new Dictionary<string, double>(StringComparer.Ordinal);
                            engineByLuid[key] = map;
                        }
                        if (!map.TryGetValue(eng, out double ep) || v > ep) map[eng] = v;
                    }
                }

                _gpuPrev.Clear();
                foreach (var kv in nextPrev) _gpuPrev[kv.Key] = kv.Value;


                // 每 30 秒打一条诊断日志：哪个 LUID 现在多少，便于确认哪块是哪块
                if ((DateTime.Now - _gpuLogAt).TotalSeconds > 30)
                {
                    _gpuLogAt = DateTime.Now;
                    var sb = new System.Text.StringBuilder("GPU 采样:");
                    foreach (var kv in byLuid)
                        sb.Append("  " + kv.Key + "=" + Math.Round(kv.Value, 1) + "%(峰" + Math.Round(_luidPeak.TryGetValue(kv.Key, out double pv) ? pv : 0, 1) + ")");
                    SettingsStore.Log(sb.ToString());
                }

                // 按"历史峰值"排序：真实显卡峰值高，幽灵适配器永远是 0
                foreach (var kv in byLuid)
                {
                    if (!_luidPeak.TryGetValue(kv.Key, out double pk) || kv.Value > pk)
                        _luidPeak[kv.Key] = kv.Value;
                }

                var keys = new List<string>(byLuid.Keys);
                keys.Sort((x, y) =>
                {
                    double px = _luidPeak.TryGetValue(x, out double a1) ? a1 : 0;
                    double py = _luidPeak.TryGetValue(y, out double b1) ? b1 : 0;
                    if (Math.Abs(px - py) > 0.01) return py.CompareTo(px);   // 峰值大的在前
                    return string.CompareOrdinal(x, y);
                });

                double a = keys.Count > 0 ? Math.Max(0, Math.Min(100, byLuid[keys[0]])) : 0;
                double b = keys.Count > 1 ? Math.Max(0, Math.Min(100, byLuid[keys[1]])) : 0;

                _engineByLuid = engineByLuid;

                if (SwapGpuOrder)
                {
                    Gpu0Percent = b; Gpu1Percent = a;
                    Gpu0Luid = keys.Count > 1 ? keys[1] : "";
                    Gpu1Luid = keys.Count > 0 ? keys[0] : "";
                }
                else
                {
                    Gpu0Percent = a; Gpu1Percent = b;
                    Gpu0Luid = keys.Count > 0 ? keys[0] : "";
                    Gpu1Luid = keys.Count > 1 ? keys[1] : "";
                }

                // 总占用 = 两块真卡之和，上限 200
                GpuPercent = Math.Max(0, Math.Min(200, Gpu0Percent + Gpu1Percent));
            }
            catch (Exception ex)
            {
                SettingsStore.Log("GPU 采集失败: " + ex.Message);
                GpuPercent = 0;
            }
        }

        private static readonly System.Text.RegularExpressions.Regex LuidRe =
            new System.Text.RegularExpressions.Regex(@"luid_0x([0-9A-Fa-f]+)_0x([0-9A-Fa-f]+)");

        private static string LuidKey(string instance)
        {
            var m = LuidRe.Match(instance ?? "");
            return m.Success ? (m.Groups[1].Value + "_" + m.Groups[2].Value).ToUpperInvariant() : "?";
        }

        private static readonly System.Text.RegularExpressions.Regex EngRe =
            new System.Text.RegularExpressions.Regex(@"engtype_([A-Za-z0-9]+)");

        private static string EngType(string instance)
        {
            var m = EngRe.Match(instance ?? "");
            return m.Success ? m.Groups[1].Value : null;
        }

        /// <summary>按 LUID 分引擎的占用（3D / Copy / Compute / VideoDecode …），键是 engtype</summary>
        private static Dictionary<string, Dictionary<string, double>> _engineByLuid =
            new Dictionary<string, Dictionary<string, double>>(StringComparer.Ordinal);

        public static string Gpu0Luid { get; private set; } = "";
        public static string Gpu1Luid { get; private set; } = "";

        public static double EnginePercent(string luid, string eng)
        {
            if (string.IsNullOrEmpty(luid) || string.IsNullOrEmpty(eng)) return 0;
            if (_engineByLuid.TryGetValue(luid, out Dictionary<string, double> map) &&
                map.TryGetValue(eng, out double v)) return v;
            return 0;
        }

        public static IEnumerable<string> EngineTypes(string luid)
        {
            if (string.IsNullOrEmpty(luid)) yield break;
            if (!_engineByLuid.TryGetValue(luid, out Dictionary<string, double> map)) yield break;
            foreach (string k in map.Keys) yield return k;
        }

        // ── 显存：GPU Adapter Memory / Dedicated Usage（字节），容量取注册表里最大的一块 ──
        private static void SampleVram()
        {
            try
            {
                if (_vramTotalBytes <= 0) _vramTotalBytes = ReadVramTotalBytes();

                if (_vramCategory == null || DateTime.Now - _vramCategoryAt > TimeSpan.FromSeconds(60))
                {
                    _vramCategoryAt = DateTime.Now;
                    _vramCategory = new PerformanceCounterCategory("GPU Adapter Memory");
                }

                double max = 0;
                double maxShared = 0;
                InstanceDataCollectionCollection vramData = _vramCategory.ReadCategory();

                InstanceDataCollection ded = FindCounter(vramData, "Dedicated");
                if (ded != null)
                {
                    foreach (InstanceData inst in ded.Values)
                    {
                        double v = CounterSample.Calculate(inst.Sample);
                        if (v > max) max = v;
                    }
                }

                InstanceDataCollection shared = FindCounter(vramData, "Shared");
                if (shared != null)
                {
                    foreach (InstanceData inst in shared.Values)
                    {
                        double v = CounterSample.Calculate(inst.Sample);
                        if (v > maxShared) maxShared = v;
                    }
                }

                SharedVramUsedMb = maxShared / 1048576.0;
                VramUsedMb = max / 1048576.0;
                if (_vramTotalBytes > 0)
                {
                    VramTotalMb = _vramTotalBytes / 1048576.0;
                    VramPercent = Math.Max(0, Math.Min(100, VramUsedMb / VramTotalMb * 100));
                }

                if (!_vramLogged)
                {
                    _vramLogged = true;
                    SettingsStore.Log(string.Format("显存: used={0:F0}MB total={1:F0}MB pct={2:F1}",
                        VramUsedMb, VramTotalMb, VramPercent));
                }
            }
            catch { }
        }

        private static double ReadVramTotalBytes()
        {
            try
            {
                using (var baseKey = Microsoft.Win32.RegistryKey.OpenBaseKey(
                    Microsoft.Win32.RegistryHive.LocalMachine, Microsoft.Win32.RegistryView.Registry64))
                using (var key = baseKey.OpenSubKey(
                    @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}"))
                {
                    if (key == null)
                    {
                        SettingsStore.Log("显存: 注册表键打不开");
                        return 0;
                    }

                    long max = 0;
                    foreach (string sub in key.GetSubKeyNames())
                    {
                        using (var sk = key.OpenSubKey(sub))
                        {
                            object v = sk?.GetValue("HardwareInformation.qwMemorySize");
                            if (v is long l && l > max) max = l;
                            else if (v is int i && i > max) max = i;
                            else if (v is byte[] bytes && bytes.Length >= 8)
                            {
                                long b = BitConverter.ToInt64(bytes, 0);
                                if (b > max) max = b;
                            }
                        }
                    }
                    SettingsStore.Log("显存: 注册表容量 " + (max / 1073741824.0).ToString("F2") + " GB");
                    return max;
                }
            }
            catch (Exception ex)
            {
                SettingsStore.Log("显存: 读注册表失败 " + ex.Message);
                return ReadVramTotalBytesDxgi();
            }
        }

        // 注册表读不到（权限）时退到 DXGI：EnumAdapters1 → GetDesc1.DedicatedVideoMemory
        [DllImport("dxgi.dll")]
        private static extern int CreateDXGIFactory1(ref Guid riid, out IntPtr factory);

        private delegate int EnumAdapters1Delegate(IntPtr self, uint index, out IntPtr adapter);
        private delegate int GetDesc1Delegate(IntPtr self, IntPtr desc);

        private static double ReadVramTotalBytesDxgi()
        {
            IntPtr factory = IntPtr.Zero;
            try
            {
                var iid = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
                if (CreateDXGIFactory1(ref iid, out factory) != 0 || factory == IntPtr.Zero) return 0;

                IntPtr vtbl = Marshal.ReadIntPtr(factory);
                IntPtr enumPtr = Marshal.ReadIntPtr(vtbl, 12 * IntPtr.Size);
                var enumAdapters = (EnumAdapters1Delegate)Marshal.GetDelegateForFunctionPointer(
                    enumPtr, typeof(EnumAdapters1Delegate));

                long max = 0;
                IntPtr adapter;
                uint index = 0;
                while (enumAdapters(factory, index++, out adapter) == 0 && adapter != IntPtr.Zero)
                {
                    IntPtr avtbl = Marshal.ReadIntPtr(adapter);
                    IntPtr descPtr = Marshal.ReadIntPtr(avtbl, 10 * IntPtr.Size);
                    var getDesc = (GetDesc1Delegate)Marshal.GetDelegateForFunctionPointer(
                        descPtr, typeof(GetDesc1Delegate));

                    IntPtr desc = Marshal.AllocHGlobal(400);
                    try
                    {
                        if (getDesc(adapter, desc) == 0)
                        {
                            long dedicated = Marshal.ReadInt64(desc, 272);
                            if (dedicated > max) max = dedicated;
                        }
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(desc);
                        Marshal.Release(adapter);
                    }
                }

                SettingsStore.Log("显存: DXGI 容量 " + (max / 1073741824.0).ToString("F2") + " GB");
                return max;
            }
            catch (Exception ex)
            {
                SettingsStore.Log("显存: DXGI 失败 " + ex.Message);
                return 0;
            }
            finally
            {
                if (factory != IntPtr.Zero) Marshal.Release(factory);
            }
        }

        /// <summary>在 ReadCategory 的结果里按名字找一条计数器（英文/本地化都能命中）</summary>
        private static InstanceDataCollection FindCounter(InstanceDataCollectionCollection data, string contains)
        {
            if (data == null) return null;
            foreach (InstanceDataCollection collection in data.Values)
            {
                if (collection?.CounterName == null) continue;
                if (collection.CounterName.IndexOf(contains, StringComparison.OrdinalIgnoreCase) >= 0)
                    return collection;
            }
            return null;
        }

        private static PerformanceCounter _diskCounter;
        private static PerformanceCounter _cpuPerf;
        private static int _cpuBaseMhz;
        private static PerformanceCounter _diskReadCounter, _diskWriteCounter;
        private static PerformanceCounter _netRecvCounter, _netSendCounter;
        private static string _netInstance = "";
        private static DateTime _netSyncAt = DateTime.MinValue;
        private static DateTime _gpuSensorAt = DateTime.MinValue;

        /// <summary>CPU 频率：% Processor Performance × 基准 MHz</summary>
        private static void SampleCpuPerf()
        {
            try
            {
                if (_cpuBaseMhz <= 0) _cpuBaseMhz = ReadBaseMhz();
                if (_cpuBaseMhz <= 0) return;
                CpuBaseMhz = _cpuBaseMhz;

                if (_cpuPerf == null)
                    _cpuPerf = new PerformanceCounter("Processor Information", "% Processor Performance", "_Total", true);

                double pct = _cpuPerf.NextValue();
                if (pct > 0 && pct < 400) CpuMhz = _cpuBaseMhz * pct / 100.0;
            }
            catch { }
        }

        private static int ReadBaseMhz()
        {
            try
            {
                using (var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                    @"HARDWARE\DESCRIPTION\System\CentralProcessor\0"))
                {
                    object v = key?.GetValue("~MHz");
                    if (v is int i) return i;
                    if (v != null) return Convert.ToInt32(v);
                }
            }
            catch { }
            return 0;
        }

        private static void SampleDiskSpeed()
        {
            try
            {
                if (_diskReadCounter == null)
                {
                    _diskReadCounter = new PerformanceCounter("PhysicalDisk", "Disk Read Bytes/sec", "_Total", true);
                    _diskWriteCounter = new PerformanceCounter("PhysicalDisk", "Disk Write Bytes/sec", "_Total", true);
                }

                double r = _diskReadCounter.NextValue();
                double w = _diskWriteCounter.NextValue();
                if (r >= 0) DiskReadBps = r;
                if (w >= 0) DiskWriteBps = w;
            }
            catch { }
        }

        private static void SampleNet()
        {
            try
            {
                if (_netRecvCounter == null || DateTime.Now - _netSyncAt > TimeSpan.FromSeconds(30))
                    SyncNet();

                if (_netRecvCounter == null) return;

                double down = _netRecvCounter.NextValue();
                double up = _netSendCounter.NextValue();
                if (down >= 0) NetDownBps = down;
                if (up >= 0) NetUpBps = up;
            }
            catch { }
        }

        private static void SyncNet()
        {
            _netSyncAt = DateTime.Now;
            try
            {
                string[] names = new PerformanceCounterCategory("Network Interface").GetInstanceNames();
                string pick = null;
                foreach (string n in names)
                {
                    if (n.IndexOf("Loopback", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                    if (n.IndexOf("isatap", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                    if (n.IndexOf("Teredo", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                    if (n.IndexOf("Bluetooth", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                    if (n.IndexOf("vEthernet", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                    pick = n;
                    break;
                }

                if (pick == null || pick == _netInstance) return;

                try { _netRecvCounter?.Dispose(); } catch { }
                try { _netSendCounter?.Dispose(); } catch { }

                _netRecvCounter = new PerformanceCounter("Network Interface", "Bytes Received/sec", pick, true);
                _netSendCounter = new PerformanceCounter("Network Interface", "Bytes Sent/sec", pick, true);
                _netInstance = pick;
                SettingsStore.Log("网卡计数器: " + pick);
            }
            catch (Exception ex) { SettingsStore.Log("网卡计数器失败: " + ex.Message); }
        }

        private static void SampleDisk()
        {
            try
            {
                if (_diskCounter == null)
                    _diskCounter = new PerformanceCounter("PhysicalDisk", "% Disk Time", "_Total", true);
                double v = _diskCounter.NextValue();
                DiskPercent = Math.Max(0, Math.Min(100, v));
            }
            catch
            {
                DiskPercent = 0;
            }
        }

    }
}
