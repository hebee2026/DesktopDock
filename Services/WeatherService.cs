using System;
using System.Globalization;
using System.Text.Json;
using System.Threading.Tasks;
using DesktopDock.Models;

namespace DesktopDock.Services
{
    /// <summary>WMO 天气代码 → 中文描述 / 符号 / 配色</summary>
    public static class WeatherCodes
    {
        public static (string Text, string Glyph, string Color) Describe(int code, bool isDay)
        {
            switch (code)
            {
                case 0: return ("晴", isDay ? "☀" : "☾", "#FFD479");
                case 1: return ("晴间少云", isDay ? "☀" : "☾", "#FFD479");
                case 2: return ("局部多云", "⛅", "#EBD9A8");
                case 3: return ("阴", "☁", "#C9D6E3");
                case 45:
                case 48: return ("雾", "≋", "#B9C6D2");
                case 51:
                case 53:
                case 55: return ("毛毛雨", "☂", "#8FD0FF");
                case 56:
                case 57: return ("冻毛毛雨", "☂", "#A8DEFF");
                case 61: return ("小雨", "☂", "#8FD0FF");
                case 63: return ("中雨", "☂", "#7CC5FF");
                case 65: return ("大雨", "☔", "#5FB4F5");
                case 66:
                case 67: return ("冻雨", "☔", "#9CD8FF");
                case 71: return ("小雪", "❄", "#D6ECFF");
                case 73: return ("中雪", "❄", "#D6ECFF");
                case 75: return ("大雪", "❄", "#E8F5FF");
                case 77: return ("雪粒", "❄", "#D6ECFF");
                case 80: return ("阵雨", "☂", "#8FD0FF");
                case 81: return ("强阵雨", "☂", "#6FBEFA");
                case 82: return ("暴雨", "☔", "#5FB4F5");
                case 85:
                case 86: return ("阵雪", "❄", "#D6ECFF");
                case 95: return ("雷阵雨", "⚡", "#FFE066");
                case 96:
                case 99: return ("雷暴冰雹", "⚡", "#FFD166");
                default: return ("未知", "◌", "#C9D6E3");
            }
        }
    }

    public sealed class WeatherService
    {
        private static string CachePath => System.IO.Path.Combine(SettingsStore.DataDir, "weather.json");

        // 主源（open-meteo）在国内经常超时，超时设短一点，失败了快速切备用源
        private readonly System.Net.Http.HttpClient _http = new System.Net.Http.HttpClient
        {
            Timeout = TimeSpan.FromSeconds(8)
        };

        // 备用源（wttr.in）首次可能慢，给长一点
        private readonly System.Net.Http.HttpClient _backupHttp = new System.Net.Http.HttpClient
        {
            Timeout = TimeSpan.FromSeconds(20)
        };

        private string _lastGeoQuery;
        private (double Lat, double Lon, string City, string Region)? _lastGeo;

        public WeatherService()
        {
            try
            {
                _http.DefaultRequestHeaders.UserAgent.ParseAdd("DesktopDock/1.0");
                _backupHttp.DefaultRequestHeaders.UserAgent.ParseAdd("DesktopDock/1.0");
            }
            catch
            {
                // 忽略
            }
        }

        public async Task<WeatherInfo> FetchAsync(AppSettings settings)
        {
            try
            {
                var geo = await ResolveCityAsync(settings.WeatherCity).ConfigureAwait(false);
                if (geo == null)
                    return WeatherInfo.Failure("找不到城市：" + settings.WeatherCity);

                string unit = settings.UseCelsius ? "celsius" : "fahrenheit";
                string url = "https://api.open-meteo.com/v1/forecast"
                             + "?latitude=" + geo.Value.Lat.ToString("0.####", CultureInfo.InvariantCulture)
                             + "&longitude=" + geo.Value.Lon.ToString("0.####", CultureInfo.InvariantCulture)
                             + "&current=temperature_2m,relative_humidity_2m,apparent_temperature,is_day,weather_code,wind_speed_10m"
                             + "&daily=weather_code,temperature_2m_max,temperature_2m_min,precipitation_probability_max"
                             + "&timezone=auto&forecast_days=5&temperature_unit=" + unit;

                string json = await _http.GetStringAsync(url).ConfigureAwait(false);
                var info = Parse(json, geo.Value.City, geo.Value.Region);
                SaveCache(info);
                return info;
            }
            catch (Exception ex)
            {
                SettingsStore.Log("open-meteo 失败，改用备用天气源: " + ex.Message);

                try
                {
                    var backup = await FetchFromWttrAsync(settings).ConfigureAwait(false);
                    if (backup != null)
                    {
                        SaveCache(backup);
                        return backup;
                    }
                }
                catch (Exception ex2)
                {
                    SettingsStore.Log("备用天气源也失败: " + ex2.Message);
                }

                var cached = LoadCache();
                if (cached != null)
                {
                    cached.Error = "离线缓存：" + ex.Message;
                    return cached;
                }

                return WeatherInfo.Failure("天气获取失败：" + ex.Message);
            }
        }

        private async Task<(double Lat, double Lon, string City, string Region)?> ResolveCityAsync(string city)
        {
            city = (city ?? "").Trim();
            if (city.Length == 0) city = "上海";

            if (_lastGeo != null && string.Equals(_lastGeoQuery, city, StringComparison.OrdinalIgnoreCase))
                return _lastGeo;

            // 中文城市名有时必须带后缀（"漳州"查不到，"漳州市"才行）
            string[] candidates = { city, city + "市", city + "区", city + "县" };
            JsonDocument doc = null;
            JsonElement results = default;
            bool found = false;

            foreach (string candidate in candidates)
            {
                string tryUrl = "https://geocoding-api.open-meteo.com/v1/search?name="
                    + Uri.EscapeDataString(candidate) + "&count=1&language=zh&format=json";
                try
                {
                    string body = await _http.GetStringAsync(tryUrl).ConfigureAwait(false);
                    doc?.Dispose();
                    doc = JsonDocument.Parse(body);
                    if (doc.RootElement.TryGetProperty("results", out var rr) && rr.GetArrayLength() > 0)
                    {
                        results = rr;
                        found = true;
                        break;
                    }
                }
                catch (Exception ex)
                {
                    SettingsStore.Log("天气：地理编码失败(" + candidate + "): " + ex.Message);
                }
            }

            if (!found)
            {
                SettingsStore.Log("天气：找不到城市 " + city);
                doc?.Dispose();
                return null;
            }

            using (doc)
            {
                var r = results[0];
                double lat = r.GetProperty("latitude").GetDouble();
                double lon = r.GetProperty("longitude").GetDouble();
                string name = r.TryGetProperty("name", out var n) ? n.GetString() : city;
                string region = r.TryGetProperty("admin1", out var a1) ? a1.GetString()
                    : (r.TryGetProperty("country", out var c) ? c.GetString() : "");

                var result = (lat, lon, name, region);
                _lastGeoQuery = city;
                _lastGeo = result;
                return result;
            }
        }

        /// <summary>
        /// 备用源：wttr.in（国内可用）。返回 null 表示拿不到。
        /// 天气代码从 WW 映射到 open-meteo 的 WMO 码，图标才能复用。
        /// </summary>
        private async Task<WeatherInfo> FetchFromWttrAsync(AppSettings settings)
        {
            string city = (settings.WeatherCity ?? "").Trim();
            if (city.Length == 0) city = "Shanghai";

            string url = "https://wttr.in/" + Uri.EscapeDataString(city) + "?format=j1&lang=zh";
            string body = await _backupHttp.GetStringAsync(url).ConfigureAwait(false);

            using (var doc = JsonDocument.Parse(body))
            {
                if (!doc.RootElement.TryGetProperty("current_condition", out var arr) || arr.GetArrayLength() == 0)
                    return null;

                var cur = arr[0];

                var info = new WeatherInfo
                {
                    City = city,
                    Region = "",
                    UpdatedAt = DateTime.Now,
                    Temp = GetWttrDouble(cur, "temp_C"),
                    Feels = GetWttrDouble(cur, "FeelsLikeC"),
                    Humidity = (int)Math.Round(GetWttrDouble(cur, "humidity")),
                    Wind = GetWttrDouble(cur, "windspeedKmph"),
                    Code = WwToWmo((int)Math.Round(GetWttrDouble(cur, "weatherCode"))),
                    IsDay = true
                };

                // 今日/未来几天
                if (doc.RootElement.TryGetProperty("weather", out var days))
                {
                    foreach (var d in days.EnumerateArray())
                    {
                        if (info.Daily.Count >= 5) break;
                        double max = 0, min = 0;
                        try { max = double.Parse(d.GetProperty("maxtempC").GetString(), CultureInfo.InvariantCulture); } catch { }
                        try { min = double.Parse(d.GetProperty("mintempC").GetString(), CultureInfo.InvariantCulture); } catch { }
                        info.Daily.Add(new DesktopDock.Models.DailyWeather
                        {
                            Label = (info.Daily.Count == 0 ? "今天" : "+" + info.Daily.Count + "天"),
                            Max = max,
                            Min = min,
                            Code = 0
                        });
                    }
                }

                if (info.Daily.Count > 0)
                {
                    info.High = info.Daily[0].Max;
                    info.Low = info.Daily[0].Min;
                }

                SettingsStore.Log("天气已用备用源获取: " + city + " " + info.Temp + "°C");
                return info;
            }
        }

        private static double GetWttrDouble(JsonElement e, string name)
        {
            if (!e.TryGetProperty(name, out var p)) return 0;
            if (p.ValueKind == JsonValueKind.Number) return p.GetDouble();
            if (p.ValueKind == JsonValueKind.String && double.TryParse(p.GetString(), NumberStyles.Any, CultureInfo.InvariantCulture, out double v)) return v;
            return 0;
        }

        /// <summary>WorldWeatherOnline 代码 → WMO 代码（够用即可）</summary>
        private static int WwToWmo(int ww)
        {
            switch (ww)
            {
                case 113: return 0;                    // 晴
                case 116: return 2;                    // 多云
                case 119: case 122: return 3;          // 阴
                case 143: case 248: case 260: return 45; // 雾
                case 176: case 263: case 266: case 293: case 296: case 299:
                case 302: case 305: case 308: case 353: case 356: case 359: return 61; // 雨
                case 179: case 227: case 230: case 323: case 326: case 329:
                case 332: case 335: case 338: case 368: case 371: return 71;           // 雪
                case 200: case 386: case 389: case 392: case 395: return 95;            // 雷
                default: return 3;
            }
        }

        private static WeatherInfo Parse(string json, string city, string region)
        {
            using (var doc = JsonDocument.Parse(json))
            {
                var root = doc.RootElement;
                var info = new WeatherInfo
                {
                    City = city,
                    Region = region,
                    UpdatedAt = DateTime.Now
                };

                if (root.TryGetProperty("current", out var cur))
                {
                    info.Temp = GetDouble(cur, "temperature_2m");
                    info.Feels = GetDouble(cur, "apparent_temperature");
                    info.Humidity = (int)Math.Round(GetDouble(cur, "relative_humidity_2m"));
                    info.Wind = GetDouble(cur, "wind_speed_10m");
                    info.Code = (int)Math.Round(GetDouble(cur, "weather_code"));
                    info.IsDay = cur.TryGetProperty("is_day", out var d) ? d.GetInt32() == 1 : true;
                }

                if (root.TryGetProperty("daily", out var daily))
                {
                    var times = daily.GetProperty("time");
                    var codes = daily.GetProperty("weather_code");
                    var maxs = daily.GetProperty("temperature_2m_max");
                    var mins = daily.GetProperty("temperature_2m_min");
                    JsonElement? prec = daily.TryGetProperty("precipitation_probability_max", out var pp) ? pp : (JsonElement?)null;

                    int n = Math.Min(5, times.GetArrayLength());
                    for (int i = 0; i < n; i++)
                    {
                        var item = new DailyWeather
                        {
                            Code = codes[i].ValueKind == JsonValueKind.Number ? codes[i].GetInt32() : 0,
                            Max = maxs[i].ValueKind == JsonValueKind.Number ? maxs[i].GetDouble() : 0,
                            Min = mins[i].ValueKind == JsonValueKind.Number ? mins[i].GetDouble() : 0,
                            Label = DayLabel(i, times[i].GetString())
                        };

                        if (prec.HasValue && prec.Value.GetArrayLength() > i && prec.Value[i].ValueKind == JsonValueKind.Number)
                            item.PrecipProb = prec.Value[i].GetInt32();

                        info.Daily.Add(item);
                    }

                    if (info.Daily.Count > 0)
                    {
                        info.High = info.Daily[0].Max;
                        info.Low = info.Daily[0].Min;
                    }
                }

                return info;
            }
        }

        private static string DayLabel(int index, string isoDate)
        {
            if (index == 0) return "今天";
            if (DateTime.TryParse(isoDate, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
            {
                var zh = new CultureInfo("zh-CN");
                return dt.ToString("ddd", zh);
            }

            return isoDate;
        }

        private static double GetDouble(JsonElement element, string property)
        {
            if (!element.TryGetProperty(property, out var v)) return 0;
            return v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
        }

        private static void SaveCache(WeatherInfo info)
        {
            try
            {
                System.IO.Directory.CreateDirectory(SettingsStore.DataDir);
                System.IO.File.WriteAllText(CachePath, JsonSerializer.Serialize(info));
            }
            catch
            {
                // 缓存失败忽略
            }
        }

        public static WeatherInfo LoadCache()
        {
            try
            {
                if (!System.IO.File.Exists(CachePath)) return null;
                var info = JsonSerializer.Deserialize<WeatherInfo>(System.IO.File.ReadAllText(CachePath));
                return info;
            }
            catch
            {
                return null;
            }
        }
    }
}