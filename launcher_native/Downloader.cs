using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace TbaLauncher
{
    internal sealed class DownloadOutcome
    {
        public bool Ok;
        public bool StopAll;
        public bool Retryable;
        public bool Fallback;
        public string Error = "";
        public bool Resumed;
        public long Bytes;
    }

    /// <summary>
    /// 文件下载器：与 API 请求分开，只有这里会加网盘要求的 User-Agent。
    /// 支持绝对 URL、302 手动跟随、Range 续传、If-Range、有限重试。
    /// </summary>
    internal sealed class FileDownloader : IDisposable
    {
        private readonly HttpClient _http;
        private readonly Action<string> _log;
        private readonly Action<string> _debug;
        private readonly Func<bool> _cancelled;

        public string UserAgent = "pan.baidu.com";
        public int Retries = 3;
        public int Threads = 4;
        private const long SegmentThreshold = 8L * 1024 * 1024;
        private readonly object _metaLock = new object();

        public FileDownloader(Action<string> log, Action<string> debug, Func<bool> cancelled)
        {
            _log = log ?? (s => { });
            _debug = debug ?? (s => { });
            _cancelled = cancelled ?? (() => false);
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch { }
            try
            {
                if (ServicePointManager.DefaultConnectionLimit < 8)
                    ServicePointManager.DefaultConnectionLimit = 8;
            }
            catch { }
            var handler = new HttpClientHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false
            };
            _http = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(15) };
        }

        public void Dispose()
        {
            try { _http.Dispose(); } catch { }
        }

        /// <summary>
        /// 下载到 dest+".part"，成功只表示字节已落盘，最终 sha256 由调用方校验。
        /// </summary>
        public async Task<DownloadOutcome> DownloadAsync(string url, string dest, long expectedSize, Action<long, long, string> progress)
        {
            var part = dest + ".part";
            var meta = dest + ".part.meta";
            Directory.CreateDirectory(Path.GetDirectoryName(dest));

            var singlePart = File.Exists(part) && new FileInfo(part).Length > 0;
            var hasSegments = HasSegments(part);
            if (expectedSize >= SegmentThreshold && (!singlePart || hasSegments))
            {
                var segmented = await DownloadSegmentedAsync(url, part, meta, expectedSize, progress);
                if (segmented.Ok || segmented.StopAll || !segmented.Fallback)
                    return segmented;

                // 服务器不支持/忽略了 Range，退回原来的单连接下载。
                DeleteSegments(part);
                DeleteFile(meta);
            }

            return await DownloadSingleAsync(url, part, meta, expectedSize, progress);
        }

        private async Task<DownloadOutcome> DownloadSingleAsync(string url, string part, string meta, long expectedSize,
            Action<long, long, string> progress)
        {
            var result = new DownloadOutcome();
            var attempts = Math.Max(0, Math.Min(10, Retries));
            for (var attempt = 0; attempt <= attempts; attempt++)
            {
                if (_cancelled())
                {
                    result.StopAll = true;
                    result.Error = "下载已取消。";
                    return result;
                }

                var outcome = await TryOnceAsync(url, part, meta, expectedSize, progress);
                if (outcome.Ok)
                {
                    result.Ok = true;
                    result.Resumed = outcome.Resumed;
                    result.Bytes = outcome.Bytes;
                    return result;
                }

                result.Error = outcome.Error;
                result.StopAll = outcome.StopAll;
                result.Retryable = outcome.Retryable;

                if (outcome.StopAll) return result;
                if (!outcome.Retryable || attempt >= attempts) return result;

                var delay = attempt == 0 ? 1000 : (attempt == 1 ? 2500 : 5000);
                _log("下载暂时失败，将在 " + (delay / 1000) + " 秒后重试（第 " + (attempt + 1) + "/" + attempts + " 次）：" + outcome.Error);
                await Task.Delay(delay);
            }
            return result;
        }

        private async Task<DownloadOutcome> DownloadSegmentedAsync(string url, string part, string meta,
            long expectedSize, Action<long, long, string> progress)
        {
            var result = new DownloadOutcome();
            var n = ReadSegmentCount(meta);
            if (n < 2) n = Math.Max(2, Math.Min(8, Threads));
            var validator = ReadValidator(meta);
            var cts = new CancellationTokenSource();
            var tasks = new List<Task<DownloadOutcome>>();
            var resumed = false;
            for (var i = 0; i < n; i++)
            {
                var seg = SegmentPath(part, i);
                if (File.Exists(seg) && new FileInfo(seg).Length > 0) resumed = true;
                var start = expectedSize * i / n;
                var end = expectedSize * (i + 1) / n - 1;
                if (end < start) end = start;
                tasks.Add(DownloadSegmentAsync(url, seg, start, end, validator, n, expectedSize, meta, cts));
            }
            _log("启用 " + n + " 线程分段下载（" + FormatSize(expectedSize) + "）。");

            var all = Task.WhenAll(tasks);
            long lastReported = -1;
            while (!all.IsCompleted)
            {
                if (_cancelled())
                {
                    cts.Cancel();
                    result.StopAll = true;
                    result.Error = "下载已取消。";
                    try { await all; } catch { }
                    return result;
                }
                var got = SumSegments(part, n);
                if (got != lastReported)
                {
                    lastReported = got;
                    if (progress != null)
                        progress(got, expectedSize, FormatSize(got) + " / " + FormatSize(expectedSize));
                }
                await Task.Delay(250);
            }

            DownloadOutcome[] outcomes;
            try { outcomes = await all; }
            catch (Exception ex)
            {
                result.Error = "分段下载失败：" + ex.Message;
                return result;
            }

            DownloadOutcome failure = null;
            DownloadOutcome stopped = null;
            foreach (var o in outcomes)
            {
                if (o.Ok) continue;
                if (o.Fallback)
                {
                    result.Fallback = true;
                    result.Error = o.Error;
                    return result;
                }
                if (!string.IsNullOrEmpty(o.Error) && o.Error != "下载已取消。")
                {
                    if (failure == null) failure = o;
                }
                else if (o.StopAll && stopped == null)
                {
                    stopped = o;
                }
            }
            if (failure != null)
            {
                result.StopAll = failure.StopAll;
                result.Error = failure.Error;
                return result;
            }
            if (stopped != null)
            {
                result.StopAll = true;
                result.Error = stopped.Error;
                return result;
            }

            return MergeSegments(part, meta, n, expectedSize, resumed);
        }

        private async Task<DownloadOutcome> DownloadSegmentAsync(string url, string seg, long start, long end,
            string validator, int count, long total, string meta, CancellationTokenSource cts)
        {
            var result = new DownloadOutcome();
            var attempts = Math.Max(0, Math.Min(10, Retries));
            var want = end - start + 1;
            for (var attempt = 0; attempt <= attempts; attempt++)
            {
                if (cts.IsCancellationRequested || _cancelled())
                {
                    result.StopAll = true;
                    result.Error = "下载已取消。";
                    return result;
                }

                long offset = 0;
                try
                {
                    if (File.Exists(seg)) offset = new FileInfo(seg).Length;
                    if (offset > want) { DeleteFile(seg); offset = 0; }
                    if (offset == want)
                    {
                        result.Ok = true;
                        return result;
                    }
                }
                catch (Exception ex)
                {
                    result.Error = "读取分段文件失败：" + ex.Message;
                    cts.Cancel();
                    return result;
                }

                try
                {
                    Uri current;
                    if (!Uri.TryCreate((url ?? "").Trim(), UriKind.Absolute, out current))
                    {
                        result.Error = "下载地址无效：" + url;
                        cts.Cancel();
                        return result;
                    }

                    for (var redirect = 0; redirect < 8; redirect++)
                    {
                        using (var request = new HttpRequestMessage(HttpMethod.Get, current))
                        {
                            if (!string.IsNullOrEmpty(UserAgent))
                                request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
                            request.Headers.TryAddWithoutValidation("Range",
                                "bytes=" + (start + offset) + "-" + end);
                            if (!string.IsNullOrEmpty(validator))
                                request.Headers.TryAddWithoutValidation("If-Range", validator);

                            using (var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token))
                            {
                                var code = (int)response.StatusCode;
                                if (code == 301 || code == 302 || code == 303 || code == 307 || code == 308)
                                {
                                    var location = response.Headers.Location;
                                    if (location == null)
                                    {
                                        result.Error = "分段下载跳转缺少 Location。";
                                        cts.Cancel();
                                        return result;
                                    }
                                    current = location.IsAbsoluteUri ? location : new Uri(current, location);
                                    continue;
                                }
                                if (response.StatusCode == HttpStatusCode.Forbidden)
                                {
                                    result.StopAll = true;
                                    result.Error = "网盘拒绝下载：User-Agent 必须为 pan.baidu.com（当前 UA：" +
                                                    (string.IsNullOrEmpty(UserAgent) ? "空" : UserAgent) + "）";
                                    cts.Cancel();
                                    return result;
                                }
                                if (response.StatusCode == HttpStatusCode.NotFound || response.StatusCode == HttpStatusCode.Gone)
                                {
                                    result.Error = "下载链接已失效（HTTP " + code + "），请联系服主更新清单。";
                                    cts.Cancel();
                                    return result;
                                }
                                if (response.StatusCode == (HttpStatusCode)429 || code >= 500)
                                {
                                    result.Retryable = true;
                                    result.Error = "网盘限流或服务器错误（HTTP " + code + "）。";
                                    break;
                                }
                                if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
                                {
                                    DeleteFile(seg);
                                    result.Retryable = true;
                                    result.Error = "分段续传位置无效，将重试。";
                                    break;
                                }
                                if (response.StatusCode == HttpStatusCode.OK)
                                {
                                    // 服务器忽略 Range：让上层退回单连接下载。
                                    result.Fallback = true;
                                    result.Error = "服务器未启用 Range，改为单线程下载。";
                                    cts.Cancel();
                                    return result;
                                }
                                if (response.StatusCode != HttpStatusCode.PartialContent)
                                {
                                    result.Error = "分段下载失败：HTTP " + code + "。";
                                    cts.Cancel();
                                    return result;
                                }

                                var range = response.Content.Headers.ContentRange;
                                if (range == null || !range.From.HasValue || range.From.Value != start + offset)
                                {
                                    result.Error = "分段下载返回的 Content-Range 不匹配。";
                                    cts.Cancel();
                                    return result;
                                }

                                var etag = response.Headers.ETag == null ? "" : response.Headers.ETag.Tag;
                                if (string.IsNullOrEmpty(etag))
                                {
                                    System.Collections.Generic.IEnumerable<string> vals;
                                    if (response.Headers.TryGetValues("ETag", out vals))
                                    {
                                        foreach (var v in vals) { etag = v; break; }
                                    }
                                }
                                var lastModified = response.Content.Headers.LastModified;
                                lock (_metaLock)
                                {
                                    var oldEtag = ReadMetaField(meta, "etag");
                                    var oldLm = ReadMetaField(meta, "last_modified");
                                    var newLm = lastModified.HasValue ? lastModified.Value.ToString("R") : "";
                                    SaveSegmentMeta(meta, count, total,
                                        string.IsNullOrEmpty(etag) ? oldEtag : etag,
                                        string.IsNullOrEmpty(newLm) ? oldLm : newLm);
                                    if (!string.IsNullOrEmpty(etag)) validator = etag;
                                    else if (!string.IsNullOrEmpty(newLm)) validator = newLm;
                                }

                                using (var input = await response.Content.ReadAsStreamAsync())
                                using (var output = new FileStream(seg, FileMode.Append, FileAccess.Write, FileShare.None))
                                {
                                    var buffer = new byte[81920];
                                    int read;
                                    while ((read = await input.ReadAsync(buffer, 0, buffer.Length)) > 0)
                                    {
                                        if (cts.IsCancellationRequested || _cancelled())
                                        {
                                            result.StopAll = true;
                                            result.Error = "下载已取消。";
                                            cts.Cancel();
                                            return result;
                                        }
                                        output.Write(buffer, 0, read);
                                    }
                                    output.Flush();
                                }
                                result.Ok = true;
                                return result;
                            }
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    result.StopAll = true;
                    result.Error = "下载已取消。";
                    return result;
                }
                catch (Exception ex)
                {
                    result.Error = "分段下载失败：" + ex.Message;
                }

                if (!result.Retryable || attempt >= attempts)
                {
                    cts.Cancel();
                    return result;
                }
                var delay = attempt == 0 ? 1000 : (attempt == 1 ? 2500 : 5000);
                try { await Task.Delay(delay, cts.Token); }
                catch { result.StopAll = true; result.Error = "下载已取消。"; return result; }
            }
            cts.Cancel();
            return result;
        }

        private DownloadOutcome MergeSegments(string part, string meta, int count, long total, bool resumed)
        {
            var result = new DownloadOutcome();
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(part));
                using (var output = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    for (var i = 0; i < count; i++)
                    {
                        using (var input = File.OpenRead(SegmentPath(part, i)))
                            input.CopyTo(output);
                    }
                    output.Flush();
                    if (total > 0 && output.Length != total)
                    {
                        result.Error = "分段合并后大小不匹配。";
                        return result;
                    }
                }
                DeleteSegments(part);
                DeleteFile(meta);
                result.Ok = true;
                result.Resumed = resumed;
                result.Bytes = total;
                return result;
            }
            catch (Exception ex)
            {
                result.Error = "合并分段文件失败：" + ex.Message;
                return result;
            }
        }

        private static string SegmentPath(string part, int i) { return part + "." + i; }

        private bool HasSegments(string part)
        {
            for (var i = 0; i < 8; i++)
            {
                try { if (File.Exists(SegmentPath(part, i))) return true; }
                catch { }
            }
            return false;
        }

        private void DeleteSegments(string part)
        {
            for (var i = 0; i < 8; i++)
            {
                try { if (File.Exists(SegmentPath(part, i))) File.Delete(SegmentPath(part, i)); }
                catch { }
            }
        }

        private static long SumSegments(string part, int count)
        {
            long total = 0;
            for (var i = 0; i < count; i++)
            {
                try
                {
                    var p = SegmentPath(part, i);
                    if (File.Exists(p)) total += new FileInfo(p).Length;
                }
                catch { }
            }
            return total;
        }

        private int ReadSegmentCount(string meta)
        {
            try
            {
                if (!File.Exists(meta)) return Math.Max(2, Math.Min(8, Threads));
                foreach (var raw in File.ReadAllText(meta, Encoding.UTF8).Split('\n'))
                {
                    var line = raw.Trim();
                    if (line.StartsWith("segments=", StringComparison.OrdinalIgnoreCase))
                    {
                        int n;
                        if (int.TryParse(line.Substring(9), out n))
                            return Math.Max(2, Math.Min(8, n));
                    }
                }
            }
            catch { }
            return Math.Max(2, Math.Min(8, Threads));
        }

        private static string ReadMetaField(string meta, string key)
        {
            try
            {
                if (!File.Exists(meta)) return "";
                var prefix = key + "=";
                foreach (var raw in File.ReadAllText(meta, Encoding.UTF8).Split('\n'))
                {
                    var line = raw.Trim();
                    if (line.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                        return line.Substring(prefix.Length).Trim();
                }
            }
            catch { }
            return "";
        }

        private static void SaveSegmentMeta(string meta, int count, long total, string etag, string lastModified)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(meta));
                File.WriteAllText(meta,
                    "mode=segmented\nsegments=" + count + "\ntotal=" + total + "\n" +
                    "etag=" + (etag ?? "") + "\nlast_modified=" + (lastModified ?? "") + "\n",
                    new UTF8Encoding(false));
            }
            catch { }
        }

        private async Task<DownloadOutcome> TryOnceAsync(string url, string part, string meta, long expectedSize,
            Action<long, long, string> progress)
        {
            var result = new DownloadOutcome();
            Uri current;
            if (!Uri.TryCreate((url ?? "").Trim(), UriKind.Absolute, out current))
            {
                result.Error = "下载地址无效：" + url;
                return result;
            }

            long offset = 0;
            string etag = "";
            try
            {
                if (File.Exists(part))
                {
                    offset = new FileInfo(part).Length;
                    etag = ReadValidator(meta);
                }
                if (offset > 0 && expectedSize > 0 && offset >= expectedSize)
                {
                    // 已经等于或超过目标大小，交给调用方做最终校验；超过则删掉重来。
                    if (offset == expectedSize)
                    {
                        result.Ok = true;
                        result.Resumed = true;
                        result.Bytes = offset;
                        return result;
                    }
                    DeleteFile(part);
                    DeleteFile(meta);
                    offset = 0;
                    etag = "";
                }
            }
            catch (Exception ex)
            {
                _debug("resume inspect: " + ex.Message);
            }

            if (offset > 0)
            {
                _log("检测到未完成下载，尝试续传：已下载 " + FormatSize(offset) +
                     (expectedSize > 0 ? " / " + FormatSize(expectedSize) : ""));
                result.Resumed = true;
            }

            for (var redirect = 0; redirect < 8; redirect++)
            {
                if (_cancelled())
                {
                    result.StopAll = true;
                    result.Error = "下载已取消。";
                    return result;
                }

                using (var request = new HttpRequestMessage(HttpMethod.Get, current))
                {
                    // "pan.baidu.com" 不是标准 product 语法，必须绕过解析校验。
                    if (!string.IsNullOrEmpty(UserAgent))
                        request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
                    // 首次也发 bytes=0-：百度会回 206 + ETag，后续续传才能带 If-Range。
                    request.Headers.TryAddWithoutValidation("Range", "bytes=" + offset + "-");
                    if (offset > 0 && !string.IsNullOrEmpty(etag))
                    {
                        request.Headers.TryAddWithoutValidation("If-Range", etag);
                        _debug("if-range " + etag);
                    }

                    using (var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead))
                    {
                        var code = (int)response.StatusCode;
                        _debug("download " + code + " " + current);

                        if (code == 301 || code == 302 || code == 303 || code == 307 || code == 308)
                        {
                            var location = response.Headers.Location;
                            if (location == null)
                            {
                                result.Error = "下载跳转缺少 Location：HTTP " + code;
                                return result;
                            }
                            current = location.IsAbsoluteUri ? location : new Uri(current, location);
                            continue;
                        }

                        if (response.StatusCode == HttpStatusCode.Forbidden)
                        {
                            result.StopAll = true;
                            result.Error = "网盘拒绝下载：User-Agent 必须为 pan.baidu.com（当前 UA：" +
                                            (string.IsNullOrWhiteSpace(UserAgent) ? "空" : UserAgent) + "）";
                            return result;
                        }
                        if (response.StatusCode == HttpStatusCode.NotFound || response.StatusCode == HttpStatusCode.Gone)
                        {
                            result.Error = "下载链接已失效（HTTP " + code + "），请联系服主更新清单。";
                            return result;
                        }
                        if (response.StatusCode == (HttpStatusCode)429 || code >= 500)
                        {
                            result.Retryable = true;
                            result.Error = "网盘限流或服务器错误（HTTP " + code + "）。";
                            return result;
                        }
                        if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
                        {
                            DeleteFile(part);
                            DeleteFile(meta);
                            offset = 0;
                            etag = "";
                            result.Retryable = true;
                            result.Error = "服务器拒绝了续传范围，将从头下载。";
                            return result;
                        }
                        if (code < 200 || code >= 300)
                        {
                            result.Error = "下载失败：HTTP " + code + "。";
                            return result;
                        }

                        var partial = response.StatusCode == HttpStatusCode.PartialContent;
                        if (partial)
                        {
                            var range = response.Content.Headers.ContentRange;
                            if (range != null && range.From.HasValue && range.From.Value != offset)
                            {
                                _log("续传位置不一致，改为从头下载。");
                                DeleteFile(part);
                                DeleteFile(meta);
                                offset = 0;
                                etag = "";
                                result.Retryable = true;
                                result.Error = "续传位置不一致。";
                                return result;
                            }
                            result.Resumed = offset > 0;
                        }
                        else
                        {
                            if (offset > 0) _log("服务器未返回 206，改为从头下载。");
                            offset = 0;
                            result.Resumed = false;
                        }

                        var total = expectedSize;
                        if (total <= 0 && response.Content.Headers.ContentLength.HasValue)
                            total = offset + response.Content.Headers.ContentLength.Value;
                        var newEtag = response.Headers.ETag == null ? "" : response.Headers.ETag.Tag;
                        if (string.IsNullOrEmpty(newEtag))
                        {
                            System.Collections.Generic.IEnumerable<string> vals;
                            if (response.Headers.TryGetValues("ETag", out vals))
                            {
                                foreach (var v in vals) { newEtag = v; break; }
                            }
                        }
                        var lastModified = response.Content.Headers.LastModified;
                        SaveValidator(meta, newEtag,
                            lastModified.HasValue ? lastModified.Value.ToString("R") : "");

                        using (var input = await response.Content.ReadAsStreamAsync())
                        using (var output = new FileStream(part, offset > 0 ? FileMode.Append : FileMode.Create,
                                   FileAccess.Write, FileShare.None))
                        {
                            var buffer = new byte[81920];
                            long got = offset;
                            int read;
                            while ((read = await input.ReadAsync(buffer, 0, buffer.Length)) > 0)
                            {
                                if (_cancelled())
                                {
                                    result.StopAll = true;
                                    result.Error = "下载已取消。";
                                    return result;
                                }
                                output.Write(buffer, 0, read);
                                got += read;
                                if (progress != null)
                                {
                                    var pct = total > 0 ? (int)Math.Min(100, got * 100 / total) : 0;
                                    progress(got, total, FormatSize(got) + (total > 0 ? " / " + FormatSize(total) : ""));
                                }
                            }
                            output.Flush();
                            result.Bytes = got;
                        }

                        result.Ok = true;
                        return result;
                    }
                }
            }

            result.Error = "下载跳转次数过多。";
            return result;
        }

        private static string ReadValidator(string meta)
        {
            try
            {
                if (!File.Exists(meta)) return "";
                foreach (var raw in File.ReadAllText(meta, Encoding.UTF8).Split('\n'))
                {
                    var line = raw.Trim();
                    if (line.StartsWith("etag=", StringComparison.OrdinalIgnoreCase))
                    {
                        var etag = line.Substring(5).Trim();
                        if (etag != "") return etag;
                    }
                    else if (line.StartsWith("last_modified=", StringComparison.OrdinalIgnoreCase))
                    {
                        var lm = line.Substring("last_modified=".Length).Trim();
                        if (lm != "") return lm;
                    }
                }
                return "";
            }
            catch { return ""; }
        }

        private static void SaveValidator(string meta, string etag, string lastModified)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(meta));
                File.WriteAllText(meta,
                    "etag=" + (etag ?? "") + "\nlast_modified=" + (lastModified ?? "") + "\n",
                    new UTF8Encoding(false));
            }
            catch { }
        }

        private static void DeleteFile(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }

        private static string FormatSize(long n)
        {
            if (n < 0) return "—";
            if (n >= 1024L * 1024L) return (n / 1024.0 / 1024.0).ToString("0.0") + " MB";
            if (n >= 1024) return (n / 1024.0).ToString("0") + " KB";
            return n + " B";
        }
    }
}
