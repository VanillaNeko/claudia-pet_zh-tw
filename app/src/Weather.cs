using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;

namespace Claudia
{
    /// <summary>窗外的天氣（2026-12-12 使用者定：預設關，在設定「互動 → 閒著時」打開）。移植自 DeskShardling 的 Weather.cs。
    /// 用來讓時令小動作跟著實際天氣走：下雨才撐傘、接雨滴，熱天多搖扇、吃刨冰，冷天多抱暖手爐（規則在網頁 whenOk / idleWeight）。
    /// 兩步、都不用金鑰：先按 IP 問大概的位置（geojs.io，每任負責人只問一次，經緯度只放記憶體），再問那裡現在的天氣（Open-Meteo）。
    /// IP 定位不準時可以在設定裡手動指定位置（共用設定 weatherPlace = {name, lat, lon}，2026-12-12）：搜尋城市名（Open-Meteo 的地名搜尋）或直接貼座標；
    /// 指定了就不再問 geojs。除了這些請求不送別的；User-Agent 只寫程式名。
    /// 由負責人做（一台電腦只問一次）：開著時一小時最多一次，當上負責人 10 秒後才第一次問。
    /// 結果記在資料目錄的 weather.json：{checkedAt 上次問的時間（秒）, at 上次問到的時間（秒）, rain 在下雨, temp 氣溫 °C, code WMO 天氣代碼, error 上次沒問成的原因,
    /// for 問的是哪個位置（"ip" 或 "m:緯度,經度"，換了位置負責人馬上重問）, place 位置的名字（IP 判斷的城市名，或手動指定的名字）}。
    /// 每隻讀這個檔案交給自己的網頁（setWeather）；問到的超過 3 小時就當不知道，網頁退回原來按月份的規則</summary>
    static class Weather
    {
        const string PlaceUrl = "https://get.geojs.io/v1/ip/geo.json";
        const string WeatherUrl = "https://api.open-meteo.com/v1/forecast?latitude={0}&longitude={1}&current=temperature_2m,weather_code,is_day";
        public const int IntervalS = 3600, FirstDelayS = 10, KeepS = 12 * 3600;
        static string StateFile => Path.Combine(Store.Data, "weather.json");

        const string SearchUrl = "https://geocoding-api.open-meteo.com/v1/search?name={0}&count=8&language=zh&format=json";
        static (double lat, double lon, string name)? place;   // 這一任負責人按 IP 問到的位置，經緯度不寫進檔案

        /// <summary>手動指定的位置（共用設定 weatherPlace）；沒指定或認不出來是 null</summary>
        public static (double lat, double lon, string name)? Manual
        {
            get
            {
                if (!(Store.App.TryGetValue("weatherPlace", out var v) && v is Dictionary<string, object> d)) return null;
                if (!(Coord(d, "lat") is double lat) || !(Coord(d, "lon") is double lon) || Math.Abs(lat) > 90 || Math.Abs(lon) > 180) return null;
                return (lat, lon, d.TryGetValue("name", out var n) && n is string s && s != "" ? s : Fmt(lat) + ", " + Fmt(lon));
            }
        }
        /// <summary>現在該問哪個位置的記號：IP 判斷是 "ip"，手動是 "m:緯度,經度"（記在 weather.json 的 for，對不上就重問）</summary>
        public static string PlaceKey() => Manual is var m && m.HasValue ? "m:" + Fmt(m.Value.lat) + "," + Fmt(m.Value.lon) : "ip";
        static string Fmt(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);

        /// <summary>WMO 天氣代碼裡的毛毛雨、雨、凍雨、陣雨、雷雨</summary>
        public static bool Raining(int code) => (code >= 51 && code <= 67) || (code >= 80 && code <= 82) || code >= 95;

        public static Dictionary<string, object> Load() => Store.ReadJson(StateFile) ?? new Dictionary<string, object>();
        public static void Save(Dictionary<string, object> state) { try { Store.WriteJson(StateFile, state); } catch (Exception e) { Store.Log("記不下天氣: " + e.Message); } }

        /// <summary>兩個開關任一個開著就要問：跟著天氣（weather，時令動作和台詞）、頭上顯示天氣（weatherShow，見網頁 renderWeatherBadge）</summary>
        public static bool Wanted => Store.AppOn("weather") || Store.AppOn("weatherShow");

        /// <summary>給網頁 setWeather 的參數：(資料, 跟著天氣, 頭上顯示)。資料沒開、沒問到過或超過 12 小時是 null，否則 {rain, temp, code, day, at（毫秒）}；
        /// 多舊算「不知道」由網頁判斷（動作和台詞 3 小時，頭上的貼紙超過 3 小時變淡）</summary>
        public static string WebArgs()
        {
            string Flags() => $"{(Store.AppOn("weather") ? "true" : "false")}, {(Store.AppOn("weatherShow") ? "true" : "false")}";
            var d = Wanted ? Load() : null;
            var at = d == null ? 0 : UpdateCheck.Num(d, "at");
            if (at <= 0 || DateTimeOffset.UtcNow.ToUnixTimeSeconds() - at > KeepS || !d.ContainsKey("temp")) return "null, " + Flags();
            return Store.Json.Serialize(new Dictionary<string, object>
            {
                ["rain"] = d.TryGetValue("rain", out var r) && r is bool b && b,
                ["temp"] = UpdateCheck.Num(d, "temp"),
                ["code"] = (int)UpdateCheck.Num(d, "code"),
                ["day"] = !(d.TryGetValue("day", out var dy) && dy is bool db && !db),
                ["at"] = (long)at * 1000,
            }) + ", " + Flags();
        }

        /// <summary>背景問一次（不在介面執行緒上等）。成功返回 (在下雨, 氣溫, 代碼, 白天) 和位置的名字；沒問成返回 null，error 是原因</summary>
        public static async Task<((bool rain, double temp, int code, bool day)? now, string placeName, string error)> Fetch()
        {
            try
            {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;   // .NET Framework 預設可能還沒開 TLS 1.2
                using (var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) })
                {
                    http.DefaultRequestHeaders.UserAgent.ParseAdd("claudia-pet");
                    var at = Manual;
                    if (at == null)
                    {
                        if (place == null)
                        {
                            var geo = Store.Json.DeserializeObject(await http.GetStringAsync(PlaceUrl).ConfigureAwait(false)) as Dictionary<string, object>;
                            // geojs 的經緯度是字串
                            if (geo == null || !(Coord(geo, "latitude") is double lat) || !(Coord(geo, "longitude") is double lon)) return (null, null, "沒認出 IP 對應的位置");
                            var city = string.Join(", ", new[] { "city", "region", "country" }.Select(k => geo.TryGetValue(k, out var x) ? x as string : null)
                                .Where(x => !string.IsNullOrWhiteSpace(x)).Distinct());
                            place = (lat, lon, city);
                        }
                        at = place;
                    }
                    var url = string.Format(CultureInfo.InvariantCulture, WeatherUrl, at.Value.lat, at.Value.lon);
                    var doc = Store.Json.DeserializeObject(await http.GetStringAsync(url).ConfigureAwait(false)) as Dictionary<string, object>;
                    if (doc == null || !(doc.TryGetValue("current", out var c) && c is Dictionary<string, object> cur)
                        || !cur.TryGetValue("temperature_2m", out var t) || t == null || !cur.TryGetValue("weather_code", out var w) || w == null)
                        return (null, null, "沒認出天氣資料");
                    var code = Convert.ToInt32(w, CultureInfo.InvariantCulture);
                    var day = !(cur.TryGetValue("is_day", out var dy) && dy != null && Convert.ToInt32(dy, CultureInfo.InvariantCulture) == 0);
                    return ((Raining(code), Convert.ToDouble(t, CultureInfo.InvariantCulture), code, day), at.Value.name, null);
                }
            }
            catch (Exception e) { return (null, null, "沒問到天氣（" + e.GetBaseException().Message + "）"); }
        }

        /// <summary>設定裡搜尋城市名（Open-Meteo 的地名搜尋，只送打的字）。返回最多 8 個 {name 名字, label 帶縣市和國家的說明, lat, lon}；沒找到是空清單</summary>
        public static async Task<(List<Dictionary<string, object>> results, string error)> Search(string q)
        {
            try
            {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                using (var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) })
                {
                    http.DefaultRequestHeaders.UserAgent.ParseAdd("claudia-pet");
                    var doc = Store.Json.DeserializeObject(await http.GetStringAsync(string.Format(SearchUrl, Uri.EscapeDataString(q))).ConfigureAwait(false)) as Dictionary<string, object>;
                    var list = new List<Dictionary<string, object>>();
                    if (doc != null && doc.TryGetValue("results", out var r) && r is System.Collections.IEnumerable items)
                        foreach (var item in items)
                        {
                            if (!(item is Dictionary<string, object> x) || !(x.TryGetValue("name", out var n) && n is string name)) continue;
                            if (!(Coord(x, "latitude") is double lat) || !(Coord(x, "longitude") is double lon)) continue;
                            string S(string k) => x.TryGetValue(k, out var v) ? (v as string ?? "").Trim() : "";
                            // admin1 常是「臺灣省 or 台灣省」這種，帶 or 的不列
                            var parts = new[] { S("admin2"), S("admin1"), S("country") }.Where(s => s != "" && s != name && !s.Contains(" or ")).Distinct();
                            list.Add(new Dictionary<string, object> { ["name"] = name, ["label"] = string.Join(" · ", new[] { name }.Concat(parts)), ["lat"] = lat, ["lon"] = lon });
                        }
                    return (list, null);
                }
            }
            catch (Exception e) { return (null, "沒搜到（" + e.GetBaseException().Message + "）"); }
        }

        static double? Coord(Dictionary<string, object> d, string key) =>
            d.TryGetValue(key, out var v) && v != null && double.TryParse(Convert.ToString(v, CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture, out var x) ? x : (double?)null;
    }
}
