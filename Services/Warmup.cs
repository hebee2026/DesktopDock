using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;

namespace DesktopDock.Services
{
    /// <summary>
    /// 开机预热（命令行参数 <c>--warmup</c>）。
    ///
    /// 为什么需要：开机后第一次启动主程序，从「进程创建」到「第一行日志」要花 8 秒
    /// （2026-12-01 12:14 实测：15.264 创建 → 23.148 才进 OnStartup），这段全部耗在
    /// CLR/WPF/依赖 DLL 的冷盘读取与首次执行扫描上——代码里改不到。
    /// 而同一份程序在开机两分钟后再启动只要 0.33 秒。
    ///
    /// 对策：开机阶段（用户还没登录）以 SYSTEM 跑一次本参数，把程序目录的文件读一遍、
    /// 把依赖程序集加载一遍，让它们进系统文件缓存与 CLR 缓存。登录时真正启动就只剩热读。
    ///
    /// 本参数的行为边界：
    ///   · 不建任何窗口（Session 0 里本来也没有桌面）
    ///   · 不碰单实例锁、不碰自启对账、不读写用户设置
    ///   · 只在程序目录追加一行 warmup.log 便于验证
    /// </summary>
    public static class Warmup
    {
        public const string Arg = "--warmup";

        public static int Run()
        {
            var total = Stopwatch.StartNew();
            var sb = new StringBuilder();
            var slow = new List<string>();
            long bytes = 0;
            int failed = 0;

            string dir = AppContext.BaseDirectory;

            try
            {
                // ① 先把程序目录的每个文件顺序读一遍：把内容拉进系统文件缓存
                var files = new List<string>();
                files.AddRange(Directory.GetFiles(dir, "*.dll"));
                files.AddRange(Directory.GetFiles(dir, "*.exe"));
                files.AddRange(Directory.GetFiles(dir, "*.json"));

                foreach (string f in files)
                {
                    var sw = Stopwatch.StartNew();
                    try
                    {
                        bytes += ReadFully(f);
                    }
                    catch
                    {
                        failed++;
                    }

                    sw.Stop();
                    if (sw.ElapsedMilliseconds >= 30) slow.Add(Path.GetFileName(f) + "=" + sw.ElapsedMilliseconds + "ms");
                }

                // ② 再把托管程序集 load 一遍：让 CLR 建立映射（比纯读文件更接近真实启动路径）
                foreach (string f in files)
                {
                    if (!f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) continue;
                    var sw = Stopwatch.StartNew();
                    try
                    {
                        Assembly.LoadFrom(f);
                    }
                    catch
                    {
                        // 原生 DLL / 已加载的同名程序集会失败，忽略
                    }

                    sw.Stop();
                    if (sw.ElapsedMilliseconds >= 100) slow.Add("load:" + Path.GetFileName(f) + "=" + sw.ElapsedMilliseconds + "ms");
                }
            }
            catch (Exception ex)
            {
                sb.AppendLine("warmup 异常: " + ex.Message);
            }

            total.Stop();

            sb.AppendLine(string.Format(
                "{0}  warmup 完成: {1:N1} MB / {2:N0} ms / 失败 {3}",
                DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff"),
                bytes / 1024.0 / 1024.0,
                total.ElapsedMilliseconds,
                failed));

            foreach (string s in slow) sb.AppendLine("    慢: " + s);

            try
            {
                File.AppendAllText(Path.Combine(dir, "warmup.log"), sb.ToString(), Encoding.UTF8);
            }
            catch
            {
                // 写不了就算了，预热本身已经生效
            }

            return 0;
        }

        private static long ReadFully(string path)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read,
                       FileShare.ReadWrite | FileShare.Delete, 1 << 20, FileOptions.SequentialScan))
            {
                var buffer = new byte[1 << 20];
                long n = 0;
                int read;
                while ((read = fs.Read(buffer, 0, buffer.Length)) > 0) n += read;
                return n;
            }
        }
    }
}
