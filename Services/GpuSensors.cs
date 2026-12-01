using System;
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
        private static Computer _computer;
        private static IHardware _gpu;
        private static DateTime _nextTry = DateTime.MinValue;
        private static bool _logged;

        public static bool Available => _gpu != null;
        public static double TempC { get; private set; }
        public static double CoreMhz { get; private set; }

        public static void Sample()
        {
            try
            {
                if (_gpu == null)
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

                    if (!_logged)
                    {
                        _logged = true;
                        SettingsStore.Log(_gpu != null
                            ? "GPU 传感器: " + _gpu.Name
                            : "GPU 传感器: 没有独立显卡");
                    }
                }

                if (_gpu == null) return;

                _gpu.Update();
                foreach (ISensor s in _gpu.Sensors)
                {
                    if (!s.Value.HasValue) continue;

                    if (s.SensorType == SensorType.Temperature &&
                        s.Name.IndexOf("Core", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        TempC = s.Value.Value;
                    }
                    else if (s.SensorType == SensorType.Clock &&
                             s.Name.IndexOf("Core", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        CoreMhz = s.Value.Value;
                    }
                }
            }
            catch (Exception ex)
            {
                _gpu = null;
                try { _computer?.Close(); } catch { }
                _computer = null;
                SettingsStore.Log("GPU 传感器读取失败: " + ex.Message);
            }
        }
    }
}
