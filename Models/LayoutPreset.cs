namespace DesktopDock.Models
{
    /// <summary>
    /// 一套 HUD 布局：整体偏移/倾角 + 各组件偏移/倾角。
    /// 内置预设和用户保存的「我的布局」都用它，序列化进 settings.json。
    /// </summary>
    public sealed class LayoutPreset
    {
        public double OffX { get; set; }
        public double OffY { get; set; }
        public double Tilt { get; set; }

        public double PerfX { get; set; }
        public double PerfY { get; set; }
        public double MusicX { get; set; }
        public double MusicY { get; set; }
        public double LyricX { get; set; }
        public double LyricY { get; set; }
        public double BeatX { get; set; }
        public double BeatY { get; set; }

        public double TiltPerf { get; set; }
        public double TiltMusic { get; set; }
        public double TiltLyric { get; set; }
        public double TiltBeat { get; set; }
    }
}
