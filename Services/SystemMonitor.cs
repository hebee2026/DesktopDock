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

        /// <summary>显存：所有适配器里占用最高的那块（MB）与占比</summary>
        public static double VramUsedMb { get; private set; }
        public static double VramTotalMb { get; private set; }
        public static double VramPercent { get; private set; }

        private static PerformanceCounter[] _vramCounters = Array.Empty<PerformanceCounter>();
        private static string[] _vramInstances = Array.Empty<string>();
        private static DateTime _vramSyncAt = DateTime.MinValue;
        private static double _vramTotalBytes;
        private static bool _vramLogged;

        private static ulong _lastIdle;
        private static ulong _lastKernel;
        private static ulong _lastUser;
        private static bool _hasCpuBaseline;

        private static PerformanceCounter[] _gpuCounters = Array.Empty<PerformanceCounter>();
        private static string[] _gpuInstances = Array.Empty<string>();
        private static DateTime _gpuSyncAt = DateTime.MinValue;
        private static DateTime _gpuLogAt = DateTime.MinValue;

        // 每个适配器见过的最高占用：用来把"Microsoft Basic Render Driver"这类幽灵适配器筛掉
        private static readonly Dictionary<string, double> _luidPeak =
            new Dictionary<string, double>(StringComparer.Ordinal);

        public static void Sample()
        {
            SampleCpu();
            SampleRam();
            SampleGpu();
            SampleDisk();
            SampleVram();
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
                if (DateTime.Now - _gpuSyncAt > TimeSpan.FromSeconds(5))
                    SyncGpuCounters();

                if (_gpuCounters.Length == 0)
                {
                    GpuPercent = 0;
                    return;
                }

                // 实例名形如 pid_1234_luid_0x00000000_0x0000F6AC_phys_0_eng_0_engtype_3D
                // 同一个 LUID = 同一块显卡。注意：任务管理器显示的是"最忙的那个引擎"，
                // 不是所有引擎相加（相加会轻松超过 100%）。
                var byLuid = new Dictionary<string, double>(StringComparer.Ordinal);
                for (int i = 0; i < _gpuCounters.Length; i++)
                {
                    double v = 0;
                    try { v = _gpuCounters[i].NextValue(); }
                    catch { continue; }
                    if (v < 0 || v > 100) continue;

                    string key = LuidKey(_gpuInstances[i]);
                    if (!byLuid.TryGetValue(key, out double prev)) byLuid[key] = v;
                    else if (v > prev) byLuid[key] = v;      // 取最大，不求和
                }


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

                if (SwapGpuOrder) { Gpu0Percent = b; Gpu1Percent = a; }
                else { Gpu0Percent = a; Gpu1Percent = b; }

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

        // ── 显存：GPU Adapter Memory / Dedicated Usage（字节），容量取注册表里最大的一块 ──
        private static void SampleVram()
        {
            try
            {
                if (_vramTotalBytes <= 0) _vramTotalBytes = ReadVramTotalBytes();

                if (DateTime.Now - _vramSyncAt > TimeSpan.FromSeconds(10)) SyncVramCounters();

                double max = 0;
                foreach (PerformanceCounter counter in _vramCounters)
                {
                    try
                    {
                        double v = counter.NextValue();
                        if (v > max) max = v;
                    }
                    catch { }
                }

                VramUsedMb = max / 1048576.0;
                if (_vramTotalBytes > 0)
                {
                    VramTotalMb = _vramTotalBytes / 1048576.0;
                    VramPercent = Math.Max(0, Math.Min(100, VramUsedMb / VramTotalMb * 100));
                }

                if (!_vramLogged)
                {
                    _vramLogged = true;
                    SettingsStore.Log(string.Format("显存: used={0:F0}MB total={1:F0}MB pct={2:F1} counters={3}",
                        VramUsedMb, VramTotalMb, VramPercent, _vramCounters.Length));
                }
            }
            catch { }
        }

        private static void SyncVramCounters()
        {
            _vramSyncAt = DateTime.Now;
            try
            {
                string[] names = new PerformanceCounterCategory("GPU Adapter Memory").GetInstanceNames();
                if (names.Length == 0) return;
                if (names.Length == _vramInstances.Length && SameNames(names, _vramInstances)) return;

                var counters = new List<PerformanceCounter>();
                foreach (string name in names)
                {
                    try { counters.Add(new PerformanceCounter("GPU Adapter Memory", "Dedicated Usage", name, true)); }
                    catch { }
                }

                _vramCounters = counters.ToArray();
                _vramInstances = names;
            }
            catch (Exception ex)
            {
                SettingsStore.Log("显存计数器初始化失败: " + ex.Message);
                _vramCounters = Array.Empty<PerformanceCounter>();
                _vramInstances = Array.Empty<string>();
            }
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

        private static PerformanceCounter _diskCounter;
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

        /// <summary>实例名单变了才重建计数器（创建 PerformanceCounter 比较贵）</summary>
        private static void SyncGpuCounters()
        {
            _gpuSyncAt = DateTime.Now;

            try
            {
                string[] names = new PerformanceCounterCategory("GPU Engine").GetInstanceNames();
                if (names.Length == 0) return;

                if (names.Length == _gpuInstances.Length && SameNames(names, _gpuInstances)) return;

                var counters = new List<PerformanceCounter>();
                foreach (string name in names)
                {
                    try
                    {
                        counters.Add(new PerformanceCounter("GPU Engine", "Utilization Percentage", name, true));
                    }
                    catch
                    {
                        // 个别实例读不到就跳过
                    }
                }

                _gpuCounters = counters.ToArray();
                _gpuInstances = names;
            }
            catch (Exception ex)
            {
                SettingsStore.Log("GPU 计数器初始化失败: " + ex.Message);
                _gpuCounters = Array.Empty<PerformanceCounter>();
                _gpuInstances = Array.Empty<string>();
            }
        }

        private static bool SameNames(string[] a, string[] b)
        {
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++)
                if (!string.Equals(a[i], b[i], StringComparison.Ordinal)) return false;
            return true;
        }
    }
}
