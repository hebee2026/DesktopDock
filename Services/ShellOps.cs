using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using DesktopDock.Models;

namespace DesktopDock.Services
{
    /// <summary>
    /// 右键菜单要用的外壳操作：系统「属性」对话框、复制/剪切到剪贴板、
    /// 以及判断并执行「以管理员身份运行」。
    /// 全部走 Windows 自己的实现，不自己模仿行为（这样和桌面右键的观感一致）。
    /// </summary>
    public static class ShellOps
    {
        /// <summary>让 ShellExecute 走 IContextMenu/属性页（不是简单 open）</summary>
        private const uint SEE_MASK_INVOKEIDLIST = 0x0000000C;

        // ───────────────────────── 属性 ─────────────────────────

        /// <summary>弹出资源管理器同款「属性」对话框（文件、快捷方式、文件夹都支持）</summary>
        public static bool ShowProperties(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            if (!File.Exists(path) && !Directory.Exists(path)) return false;

            var info = new Native.SHELLEXECUTEINFO
            {
                cbSize = Marshal.SizeOf(typeof(Native.SHELLEXECUTEINFO)),
                fMask = SEE_MASK_INVOKEIDLIST,
                lpVerb = "properties",
                lpFile = path,
                lpDirectory = Path.GetDirectoryName(path) ?? "",
                nShow = Native.SW_SHOWNORMAL
            };

            try
            {
                if (Native.ShellExecuteEx(ref info)) return true;
                SettingsStore.Log("打开属性失败 " + path + "，错误码 " + Marshal.GetLastWin32Error());
            }
            catch (Exception ex)
            {
                SettingsStore.Log("打开属性异常 " + path + ": " + ex.Message);
            }

            return false;
        }

        // ───────────────────────── 复制 / 剪切 ─────────────────────────

        /// <summary>
        /// 把文件放进剪贴板，资源管理器里可以直接「粘贴」。
        /// cut=true 为剪切；「Preferred DropEffect」是要不要粘贴后删源的关键。
        /// </summary>
        public static bool PutFilesOnClipboard(IEnumerable<string> paths, bool cut)
        {
            try
            {
                var list = new List<string>();
                foreach (string p in paths)
                {
                    if (string.IsNullOrEmpty(p)) continue;
                    if (File.Exists(p) || Directory.Exists(p)) list.Add(p);
                }
                if (list.Count == 0) return false;

                var data = new DataObject();
                data.SetData(DataFormats.FileDrop, list.ToArray());
                data.SetData("Preferred DropEffect", new MemoryStream(BitConverter.GetBytes(cut ? 2 : 1)));

                Clipboard.SetDataObject(data, true);
                return true;
            }
            catch (Exception ex)
            {
                SettingsStore.Log("复制到剪贴板失败: " + ex.Message);
                return false;
            }
        }

        // ───────────────────────── 提权启动 ─────────────────────────

        /// <summary>
        /// 用「以管理员身份运行」启动目标，会弹一次 UAC。
        /// 返回 false 时 message 里是原因（含「已取消」）。
        /// </summary>
        public static bool RunAsAdmin(string path, out string message)
        {
            message = "";

            try
            {
                var psi = new ProcessStartInfo(path)
                {
                    UseShellExecute = true,
                    Verb = "runas",
                    WorkingDirectory = Directory.Exists(path) ? path : (Path.GetDirectoryName(path) ?? "")
                };

                Process.Start(psi);
                SettingsStore.Log("提权启动: " + path);
                return true;
            }
            catch (Win32Exception ex)
            {
                if (ex.NativeErrorCode == 1223)
                {
                    message = "已取消管理员授权";
                    return false;
                }

                message = "提权启动失败：" + ex.Message;
                SettingsStore.Log("提权启动失败 " + path + " (" + ex.NativeErrorCode + "): " + ex.Message);
                return false;
            }
            catch (Exception ex)
            {
                message = "提权启动失败：" + ex.Message;
                SettingsStore.Log("提权启动失败 " + path + ": " + ex.Message);
                return false;
            }
        }

        /// <summary>
        /// 目标自己声明了需要管理员吗（exe 内嵌清单里的 requireAdministrator / highestAvailable）。
        /// .lnk 会先解析出真实目标再看。读不到就当不需要，让调用方走普通启动。
        /// </summary>
        public static bool DeclaresAdmin(string path)
        {
            try
            {
                string exe = ResolveTarget(path);
                if (string.IsNullOrEmpty(exe) || !File.Exists(exe)) return false;

                byte[] buffer;
                using (var fs = new FileStream(exe, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    int length = (int)Math.Min(fs.Length, 4L * 1024 * 1024);
                    buffer = new byte[length];
                    fs.ReadExactly(buffer, 0, length);
                }

                // 清单在资源段里是明文 XML，直接找标签就行
                string text = Encoding.UTF8.GetString(buffer);
                return text.IndexOf("requireAdministrator", StringComparison.OrdinalIgnoreCase) >= 0
                    || text.IndexOf("highestAvailable", StringComparison.OrdinalIgnoreCase) >= 0;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>把 .lnk 解析成真实目标；不是快捷方式就原样返回</summary>
        public static string ResolveTarget(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            if (path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return path;
            if (!path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) return null;

            try
            {
                Type shellType = Type.GetTypeFromProgID("WScript.Shell");
                if (shellType == null) return null;

                object shell = Activator.CreateInstance(shellType);
                object link = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { path });
                if (link == null) return null;

                return link.GetType().InvokeMember("TargetPath", BindingFlags.GetProperty, null, link, null) as string;
            }
            catch (Exception ex)
            {
                SettingsStore.Log("解析快捷方式失败 " + path + ": " + ex.Message);
                return null;
            }
        }
    }
}
