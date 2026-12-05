using System;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace DesktopDock.Services
{
    /// <summary>
    /// 在线歌词：本地没有 .lrc 时，按「歌名 + 歌手」搜网易云，取 LRC 缓存到本地。
    /// 走直连（不走系统代理），避免 VPN 系统代理把国内接口拖慢。
    /// </summary>
    public static class OnlineLyrics
    {
        private static readonly HttpClient Http = CreateClient();

        private static HttpClient CreateClient()
        {
            var handler = new HttpClientHandler
            {
                UseProxy = false,
                AutomaticDecompression = System.Net.DecompressionMethods.GZip | System.Net.DecompressionMethods.Deflate
            };
            var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(12) };
            client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Mozilla/5.0");
            client.DefaultRequestHeaders.TryAddWithoutValidation("Referer", "https://music.163.com/");
            return client;
        }

        public static string CacheDir
        {
            get
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DesktopDock", "lyrics");
                Directory.CreateDirectory(dir);
                return dir;
            }
        }

        private static string SafeName(string text)
        {
            var sb = new StringBuilder();
            foreach (char c in text ?? "")
            {
                if (char.IsLetterOrDigit(c) || c == ' ' || c == '-' || c == '_' || c > 0x2E80) sb.Append(c);
            }
            string s = sb.ToString().Trim();
            if (s.Length > 80) s = s.Substring(0, 80);
            return s.Length == 0 ? "untitled" : s;
        }

        public static string PathFor(string title, string artist)
        {
            return Path.Combine(CacheDir, SafeName(title + " - " + artist) + ".lrc");
        }

        public static string Cached(string title, string artist)
        {
            try
            {
                string path = PathFor(title, artist);
                return File.Exists(path) ? path : null;
            }
            catch { return null; }
        }

        /// <summary>联网取歌词并落盘；成功返回 lrc 路径，失败/无结果返回 null</summary>
        public static async Task<string> FetchAsync(string title, string artist)
        {
            if (string.IsNullOrWhiteSpace(title)) return null;

            string cached = Cached(title, artist);
            if (cached != null) return cached;

            string query = (title + " " + artist).Trim();
            string searchUrl = "https://music.163.com/api/search/get/web?s=" + Uri.EscapeDataString(query)
                               + "&type=1&offset=0&limit=5";

            string searchJson = await Http.GetStringAsync(searchUrl).ConfigureAwait(false);
            long id = 0;
            using (JsonDocument doc = JsonDocument.Parse(searchJson))
            {
                if (!doc.RootElement.TryGetProperty("result", out JsonElement result)) return null;
                if (!result.TryGetProperty("songs", out JsonElement songs) || songs.ValueKind != JsonValueKind.Array)
                    return null;

                foreach (JsonElement song in songs.EnumerateArray())
                {
                    if (!song.TryGetProperty("id", out JsonElement idEl)) continue;
                    string name = song.TryGetProperty("name", out JsonElement n) ? (n.GetString() ?? "") : "";
                    if (!string.IsNullOrEmpty(name) &&
                        name.IndexOf(title, StringComparison.OrdinalIgnoreCase) < 0 &&
                        title.IndexOf(name, StringComparison.OrdinalIgnoreCase) < 0)
                        continue;

                    id = idEl.GetInt64();
                    break;
                }
            }

            if (id <= 0) return null;

            string lyricUrl = "https://music.163.com/api/song/lyric?id=" + id + "&lv=-1&kv=-1&tv=-1";
            string lyricJson = await Http.GetStringAsync(lyricUrl).ConfigureAwait(false);

            string lrc = null;
            using (JsonDocument doc = JsonDocument.Parse(lyricJson))
            {
                if (doc.RootElement.TryGetProperty("lrc", out JsonElement l) &&
                    l.TryGetProperty("lyric", out JsonElement text))
                    lrc = text.GetString();
            }

            if (string.IsNullOrWhiteSpace(lrc)) return null;
            if (lrc.IndexOf('[') < 0) return null;   // 不是带时间轴的歌词，丢掉

            string path = PathFor(title, artist);
            File.WriteAllText(path, lrc, new UTF8Encoding(false));
            return path;
        }
    }
}
