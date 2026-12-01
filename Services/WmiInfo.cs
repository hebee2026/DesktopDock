using System;
using System.Collections.Generic;
using System.Management;
using System.Threading;

namespace DesktopDock.Services
{
    /// <summary>
    /// 任务管理器同源但更底层的硬件信息：内存类型/速度/插槽、显卡驱动版本、硬盘型号、CPU 名称。
    /// 这些只能从 WMI（Win32_*）读，任务管理器没有对外接口；查询一次缓存，之后不再访问 WMI。
    /// </summary>
    public static class WmiInfo
    {
        public static bool Ready { get; private set; }
        public static string CpuName { get; private set; } = "";
        public static string MemoryType { get; private set; } = "";
        public static int MemorySpeedMhz { get; private set; }
        public static double MemoryTotalGb { get; private set; }
        public static int SlotsUsed { get; private set; }
        public static int SlotsTotal { get; private set; }
        public static string GpuDriver { get; private set; } = "";
        public static string GpuDriverDate { get; private set; } = "";
        public static string DiskModel { get; private set; } = "";

        private static int _started;

        public static void EnsureLoaded()
        {
            if (Interlocked.Exchange(ref _started, 1) == 1) return;
            ThreadPool.QueueUserWorkItem(_ => Load());
        }

        private static void Load()
        {
            try { LoadMemory(); } catch { }
            try { LoadGpu(); } catch { }
            try { LoadDisk(); } catch { }
            try { LoadCpu(); } catch { }
            Ready = true;
        }

        private static void LoadMemory()
        {
            var speeds = new List<int>();
            int typeCode = 0;
            double capacity = 0;

            using (var searcher = new ManagementObjectSearcher(
                       "SELECT SMBIOSMemoryType, Speed, ConfiguredClockSpeed, Capacity FROM Win32_PhysicalMemory"))
            using (ManagementObjectCollection rows = searcher.Get())
            {
                foreach (ManagementBaseObject row in rows)
                {
                    int code = ToInt(row["SMBIOSMemoryType"]);
                    if (code > 0 && typeCode == 0) typeCode = code;

                    capacity += ToDouble(row["Capacity"]) / 1073741824.0;
                    int speed = ToInt(row["ConfiguredClockSpeed"]);
                    if (speed <= 0) speed = ToInt(row["Speed"]);
                    if (speed > 0) speeds.Add(speed);
                }
            }

            MemoryTotalGb = capacity;
            SlotsUsed = speeds.Count;
            MemorySpeedMhz = speeds.Count > 0 ? speeds[0] : 0;
            MemoryType = MemoryTypeName(typeCode);

            try
            {
                using var searcher = new ManagementObjectSearcher(
                    "SELECT MemoryDevices FROM Win32_PhysicalMemoryArray");
                foreach (ManagementBaseObject row in searcher.Get())
                {
                    SlotsTotal = ToInt(row["MemoryDevices"]);
                    break;
                }
            }
            catch { }
        }

        private static void LoadGpu()
        {
            using var searcher = new ManagementObjectSearcher(
                "SELECT Name, DriverVersion, DriverDate FROM Win32_VideoController");
            foreach (ManagementBaseObject row in searcher.Get())
            {
                string name = Convert.ToString(row["Name"]) ?? "";
                if (name.IndexOf("Microsoft", StringComparison.OrdinalIgnoreCase) >= 0) continue;

                string ver = Convert.ToString(row["DriverVersion"]) ?? "";
                if (string.IsNullOrEmpty(ver)) continue;

                GpuDriver = ver;
                GpuDriverDate = FormatWmiDate(Convert.ToString(row["DriverDate"]));
                break;
            }
        }

        private static void LoadDisk()
        {
            using var searcher = new ManagementObjectSearcher("SELECT Model FROM Win32_DiskDrive");
            foreach (ManagementBaseObject row in searcher.Get())
            {
                string model = Convert.ToString(row["Model"]) ?? "";
                if (model.Length > 0) { DiskModel = model.Trim(); break; }
            }
        }

        private static void LoadCpu()
        {
            using var searcher = new ManagementObjectSearcher("SELECT Name FROM Win32_Processor");
            foreach (ManagementBaseObject row in searcher.Get())
            {
                CpuName = (Convert.ToString(row["Name"]) ?? "").Trim();
                break;
            }
        }

        private static int ToInt(object value)
        {
            try { return value == null ? 0 : Convert.ToInt32(value); }
            catch { return 0; }
        }

        private static double ToDouble(object value)
        {
            try { return value == null ? 0 : Convert.ToDouble(value); }
            catch { return 0; }
        }

        private static string FormatWmiDate(string raw)
        {
            // 形如 20261118000000.000000+000
            if (string.IsNullOrEmpty(raw) || raw.Length < 8) return "";
            return raw.Substring(0, 4) + "/" + raw.Substring(4, 2) + "/" + raw.Substring(6, 2);
        }

        private static string MemoryTypeName(int code) => code switch
        {
            20 => "DDR",
            21 => "DDR2",
            24 => "DDR3",
            26 => "DDR4",
            27 => "LPDDR",
            28 => "LPDDR2",
            29 => "LPDDR3",
            30 => "LPDDR4",
            34 => "DDR5",
            35 => "LPDDR5",
            _ => ""
        };
    }
}
