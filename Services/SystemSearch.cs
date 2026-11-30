using System;
using System.Collections.Generic;
using System.IO;

namespace DesktopDock.Services
{
    /// <summary>一条搜索结果：显示名 + 完整路径</summary>
    public sealed class SearchHit
    {
        public string Name;
        public string Path;
        public string Dir;
    }

    /// <summary>
    /// 整机搜索：开始菜单/桌面（本地，毫秒级）+ Windows 搜索索引（SYSTEMINDEX，覆盖已索引的磁盘位置）。
    /// 用 ADODB 连 Search.CollatorDSO，不引入额外 NuGet 依赖。
    /// </summary>
    public static class SystemSearch
    {
        private static List<SearchHit> _local;

        public static List<SearchHit> Query(string text, int limit)
        {
            var results = new List<SearchHit>();
            string q = (text ?? "").Trim();
            if (q.Length == 0) return results;

            // 1) 本地：开始菜单 + 桌面（程序为主，几乎无延迟）
            try
            {
                foreach (SearchHit hit in LocalIndex())
                {
                    if (hit.Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        results.Add(new SearchHit { Name = hit.Name, Path = hit.Path, Dir = hit.Dir });
                        if (results.Count >= limit) break;
                    }
                }
            }
            catch (Exception ex) { SettingsStore.Log("本地搜索失败: " + ex.Message); }

            // 2) Windows 搜索索引：整机范围
            try
            {
                foreach (SearchHit hit in QueryWindowsIndex(q, limit))
                {
                    bool dup = false;
                    foreach (SearchHit r in results)
                    {
                        if (string.Equals(r.Path, hit.Path, StringComparison.OrdinalIgnoreCase)) { dup = true; break; }
                    }
                    if (!dup) results.Add(hit);
                    if (results.Count >= limit * 2) break;
                }
            }
            catch (Exception ex) { SettingsStore.Log("整机搜索失败: " + ex.Message); }

            // 前缀命中排前面，其余按名字
            results.Sort((a, b) =>
            {
                bool pa = a.Name.StartsWith(q, StringComparison.OrdinalIgnoreCase);
                bool pb = b.Name.StartsWith(q, StringComparison.OrdinalIgnoreCase);
                if (pa != pb) return pa ? -1 : 1;
                return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            });

            if (results.Count > limit) results.RemoveRange(limit, results.Count - limit);
            return results;
        }

        private static List<SearchHit> LocalIndex()
        {
            if (_local != null) return _local;

            var list = new List<SearchHit>();
            string[] roots =
            {
                Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu),
                Environment.GetFolderPath(Environment.SpecialFolder.StartMenu),
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory)
            };

            foreach (string root in roots)
            {
                if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) continue;
                try
                {
                    foreach (string file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
                    {
                        string ext = Path.GetExtension(file).ToLowerInvariant();
                        if (ext != ".lnk" && ext != ".url" && ext != ".exe" && ext != ".appref-ms") continue;
                        string name = Path.GetFileNameWithoutExtension(file);
                        if (string.IsNullOrWhiteSpace(name)) continue;
                        list.Add(new SearchHit { Name = name, Path = file, Dir = Path.GetDirectoryName(file) });
                    }
                }
                catch { }
            }

            _local = list;
            return list;
        }

        /// <summary>file:C:/Users/... → C:\Users\...</summary>
        private static string UrlToPath(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return "";
            try
            {
                if (url.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
                {
                    string p = url.Substring(5).TrimStart('/').Replace('/', '\\');
                    return Uri.UnescapeDataString(p);
                }
            }
            catch { }
            return url;
        }

        private static List<SearchHit> QueryWindowsIndex(string q, int limit)        {
            var list = new List<SearchHit>();

            Type type = Type.GetTypeFromProgID("ADODB.Connection");
            if (type == null) return list;

            dynamic conn = null;
            dynamic rs = null;
            try
            {
                conn = Activator.CreateInstance(type);
                conn.CommandTimeout = 6;
                conn.Open("Provider=Search.CollatorDSO;Extended Properties=\"Application=Windows\"");

                string safe = q.Replace("'", "''");
                string sql = "SELECT TOP " + Math.Max(12, limit) +
                             " System.ItemNameDisplay, System.ItemUrl " +
                             "FROM SYSTEMINDEX WHERE System.ItemNameDisplay LIKE '%" + safe + "%'";

                rs = conn.Execute(sql);
                while (rs != null && !(bool)rs.EOF)
                {
                    string name = Convert.ToString(rs.Fields.Item("System.ItemNameDisplay").Value);
                    // 索引里的 ItemPathDisplay 是「显示名」（用户/桌面/音乐），不能直接打开；
                    // ItemUrl 才是真实路径：file:C:/Users/...
                    string url = Convert.ToString(rs.Fields.Item("System.ItemUrl").Value);
                    string path = UrlToPath(url);
                    if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(path))
                        list.Add(new SearchHit { Name = name, Path = path, Dir = Path.GetDirectoryName(path) });
                    rs.MoveNext();
                }
            }
            finally
            {
                try { if (rs != null) rs.Close(); } catch { }
                try { if (conn != null) conn.Close(); } catch { }
            }

            return list;
        }
    }
}
