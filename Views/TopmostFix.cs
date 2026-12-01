using System;
using System.Windows;
using System.Windows.Interop;
using DesktopDock.Services;

namespace DesktopDock.Views
{
    internal static class TopmostFix
    {
        /// <summary>WPF 的 Topmost 在这台机器上偶尔抢不过普通窗口，这里强制 HWND_TOPMOST 一下。</summary>
        public static void Apply(Window w)
        {
            try
            {
                IntPtr h = new WindowInteropHelper(w).Handle;
                if (h == IntPtr.Zero) h = new WindowInteropHelper(w).EnsureHandle();
                Native.SetWindowPos(h, Native.HWND_TOPMOST, 0, 0, 0, 0,
                    Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
            }
            catch { }
        }
    }
}
