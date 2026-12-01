using System;
using System.Collections.Generic;
using LibreHardwareMonitor.Hardware;
using DesktopDock.Services;

namespace DesktopDock.Services
{
    /// <summary>
    /// GPU 温度 / 核心频率：走 LibreHardwareMonitor 的 GPU 传感器（ADL/NVML，不需要管理员）。
    /// CPU 温度需要内核驱动 + 管理员，Medium 权限读不到，这里不碰。
    /// 每 2 秒更新一次；LHM 打不开就把 Available 置 false，界面显示“—”。
    /// </summary>
    public static class GpuSensors
    {
        public sealed class AdapterInfo
        {
            public string Name;
            public HardwareType Type;
            public bool Discrete;
            public double TempC;
            public double CoreMhz;
        }

        private static Computer _computer;
        private static IHardware _gpu;
        private static DateTime _nextTry = DateTime.MinValue;
        private static bool _logged;

        public static List<AdapterInfo> Adapters { get; } = new List<AdapterInfo>();

        public static bool Available => _gpu != null;
        public static double TempC { get; private set; }
        public static double CoreMhz { get; private set; }

        private static bool IsGpu(HardwareType t) =>
            t == HardwareType.GpuAmd || t == HardwareType.GpuNvidia || t == HardwareType.GpuIntel;

        public static void Sample()
        {
            try
            {
                if (_computer == null)
                {
                    if (DateTime.Now < _nextTry) return;
                    _nextTry = DateTime.Now.AddSeconds(30);

                    _computer = new Computer { IsGpuEnabled = true };
                    _computer.Open();

                    foreach (IHardware hw in _computer.Hardware)
                    {
                        if (hw.HardwareType == HardwareType.GpuAmd || hw.HardwareType == HardwareType.GpuNvidia)
                        {
                            _gpu = hw;
                            break;
                        }
                    }

                    if (_gpu == null)
                    {
                        foreach (IHardware hw in _computer.Hardware)
                        {
                            if (hw.HardwareType == HardwareType.GpuIntel) { _gpu = hw; break; }
                        }
                    }

                    if (!_logged)
                    {
                        _logged = true;
                        SettingsStore.Log(_gpu != null
                            ? "GPU 传感器: " + _gpu.Name
                            : "GPU 传感器: 没有可识别的显卡");
                    }
                }

                if (_computer == null) return;

                Adapters.Clear();
                foreach (IHardware hw in _computer.Hardware)
                {
                    if (!IsGpu(hw.HardwareType)) continue;

                    hw.Update();
                    var ai = new AdapterInfo
                    {
                        Name = hw.Name,
                        Type = hw.HardwareType,
                        Discrete = hw.HardwareType == HardwareType.GpuAmd || hw.HardwareType == HardwareType.GpuNvidia
                    };

                    foreach (ISensor s in hw.Sensors)
                    {
                        if (!s.Value.HasValue) continue;

                        bool isCore = s.Name.IndexOf("Core", StringComparison.OrdinalIgnoreCase) >= 0;

                        if (s.SensorType == SensorType.Temperature && isCore && ai.TempC <= 0)
                            ai.TempC = s.Value.Value;
                        else if (s.SensorType == SensorType.Clock && isCore && ai.CoreMhz <= 0)
                            ai.CoreMhz = s.Value.Value;
                    }

                    Adapters.Add(ai);

                    if (hw == _gpu)
                    {
                        TempC = ai.TempC;
                        CoreMhz = ai.CoreMhz;
                    }
                }
            }
            catch (Exception ex)
            {
                _gpu = null;
                Adapters.Clear();
                try { _computer?.Close(); } catch { }
                _computer = null;
                SettingsStore.Log("GPU 传感器读取失败: " + ex.Message);
            }
        }
    }
}
