using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;

namespace TbaLauncher
{
    internal sealed class NewsItem
    {
        public string Id = "";
        public string Slug = "";
        public string Title = "";
        public string Summary = "";
        public string Body = "";
        public long PublishedAt;
        public bool Pinned;

        public override string ToString()
        {
            return (Pinned ? "[置顶] " : "") + Title + "  " + NewsTime.Format(PublishedAt);
        }
    }

    internal static class NewsTime
    {
        public static string Format(long value)
        {
            try
            {
                if (value <= 0) return "";
                if (value > 100000000000L) value /= 1000;
                return new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)
                    .AddSeconds(value).ToLocalTime().ToString("yyyy-MM-dd HH:mm");
            }
            catch { return ""; }
        }
    }

    /// <summary>hub 公告 API 的纯文本读取器；不请求网页，不解析/执行 HTML。</summary>
    internal sealed class NewsService
    {
        private readonly HttpClient _http;
        private readonly string _central;
        private readonly Action<string> _debug;

        public NewsService(HttpClient http, string central, Action<string> debug)
        {
            _http = http;
            _central = (central ?? "").TrimEnd('/');
            _debug = debug;
        }

        public async Task<List<NewsItem>> FetchListAsync()
        {
            var text = await GetAsync(_central + "/api/v1/news?limit=100");
            if (text == null) return null;
            var root = Json.ParseAny(text);
            var result = new List<NewsItem>();
            foreach (var o in ExtractItems(root))
            {
                var d = o as Dictionary<string, object>;
                if (d == null) continue;
                if (d.ContainsKey("published") && !Json.Bool(d, "published", true)) continue;
                var item = ParseItem(d);
                if (item != null) result.Add(item);
            }
            result.Sort((a, b) =>
            {
                if (a.Pinned != b.Pinned) return a.Pinned ? -1 : 1;
                return b.PublishedAt.CompareTo(a.PublishedAt);
            });
            return result;
        }

        public async Task<string> FetchBodyAsync(NewsItem item)
        {
            if (item == null) return null;
            var key = string.IsNullOrEmpty(item.Slug) ? item.Id : item.Slug;
            var text = await GetAsync(_central + "/api/v1/news/" + Uri.EscapeDataString(key));
            if (text == null) return null;
            var root = Json.ParseAny(text);
            var d = root as Dictionary<string, object>;
            if (d != null)
            {
                var inner = Json.Dict(d, "news") ?? Json.Dict(d, "data");
                if (inner != null) d = inner;
                var body = ReadText(d, "body");
                if (body != null) return body;
            }
            return null;
        }

        private async Task<string> GetAsync(string url)
        {
            try
            {
                using (var response = await _http.GetAsync(url))
                {
                    if (!response.IsSuccessStatusCode)
                    {
                        _debug?.Invoke("news GET " + url + " -> HTTP " + (int)response.StatusCode);
                        return null;
                    }
                    return await response.Content.ReadAsStringAsync();
                }
            }
            catch (Exception ex)
            {
                _debug?.Invoke("news GET " + url + " failed: " + ex.Message);
                return null;
            }
        }

        private static IEnumerable<object> ExtractItems(object root)
        {
            var arr = root as object[];
            if (arr != null) return arr;
            var d = root as Dictionary<string, object>;
            if (d == null) return new object[0];
            foreach (var key in new[] { "news", "items", "data", "list" })
            {
                var child = Json.Arr(d, key);
                if (child != null) return child;
                var data = Json.Dict(d, "data");
                if (data != null)
                {
                    child = Json.Arr(data, key);
                    if (child != null) return child;
                }
            }
            return new object[0];
        }

        private static NewsItem ParseItem(Dictionary<string, object> d)
        {
            var id = Json.Str(d, "id").Trim();
            var slug = Json.Str(d, "slug").Trim();
            if (id == "") id = slug;
            if (slug == "") slug = id;
            if (id == "") return null;
            var item = new NewsItem
            {
                Id = id,
                Slug = slug,
                Title = Json.Str(d, "title"),
                Summary = Json.Str(d, "summary"),
                Body = ReadText(d, "body") ?? "",
                PublishedAt = ReadTime(d, "published_at"),
                Pinned = Json.Bool(d, "pinned") || Json.Bool(d, "is_pinned")
            };
            if (item.Summary == "") item.Summary = Json.Str(d, "excerpt");
            if (item.Title == "") item.Title = "(无标题)";
            return item;
        }

        private static long ReadTime(Dictionary<string, object> d, string key)
        {
            object v;
            if (d == null || !d.TryGetValue(key, out v) || v == null) return 0;
            try
            {
                if (v is string)
                {
                    long n;
                    if (long.TryParse((string)v, out n))
                        return n > 100000000000L ? n / 1000 : n;
                    DateTime dt;
                    if (DateTime.TryParse((string)v, out dt))
                        return (long)(dt.ToUniversalTime() - new DateTime(1970, 1, 1)).TotalSeconds;
                    return 0;
                }
                var raw = Convert.ToInt64(v, System.Globalization.CultureInfo.InvariantCulture);
                return raw > 100000000000L ? raw / 1000 : raw;
            }
            catch { return 0; }
        }

        private static string ReadText(Dictionary<string, object> d, string key)
        {
            object v;
            if (d == null || !d.TryGetValue(key, out v) || v == null) return null;
            var s = v as string;
            if (s != null) return s;
            var arr = v as object[];
            if (arr != null)
            {
                var sb = new StringBuilder();
                foreach (var o in arr)
                {
                    if (sb.Length > 0) sb.Append("\n");
                    var od = o as Dictionary<string, object>;
                    if (od != null)
                    {
                        var t = Json.Str(od, "text");
                        if (t == "") t = Json.Str(od, "content");
                        sb.Append(t);
                    }
                    else sb.Append(Convert.ToString(o, System.Globalization.CultureInfo.InvariantCulture));
                }
                return sb.ToString();
            }
            var obj = v as Dictionary<string, object>;
            if (obj != null)
            {
                var t = Json.Str(obj, "text");
                if (t == "") t = Json.Str(obj, "content");
                if (t == "") t = Json.Str(obj, "body");
                return t;
            }
            return Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture);
        }
    }

    internal sealed class NewsReadStore
    {
        public bool Initialized;
        private readonly List<string> _read = new List<string>();

        public static NewsReadStore Load(string path)
        {
            var result = new NewsReadStore();
            try
            {
                var d = Json.LoadObject(path);
                if (d == null) return result;
                result.Initialized = Json.Bool(d, "initialized");
                foreach (var id in Json.Strings(d, "read_ids"))
                    if (id != "" && !result._read.Contains(id)) result._read.Add(id);
                result.Trim();
            }
            catch { }
            return result;
        }

        public bool IsRead(string id) { return id != null && _read.Contains(id); }
        public int Count { get { return _read.Count; } }

        public void MarkAll(IEnumerable<string> ids)
        {
            if (ids == null) return;
            foreach (var id in ids)
                if (!string.IsNullOrEmpty(id) && !_read.Contains(id)) _read.Add(id);
            Trim();
        }

        public void Save(string path)
        {
            try
            {
                var d = new Dictionary<string, object>
                {
                    { "initialized", Initialized },
                    { "read_ids", _read.ToArray() }
                };
                Json.Save(path, d);
            }
            catch { }
        }

        private void Trim()
        {
            while (_read.Count > 200) _read.RemoveAt(0);
        }
    }
}
