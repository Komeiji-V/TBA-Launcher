using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;

namespace TbaLauncher
{
    /// <summary>PCK 增量补丁元数据（来自签名 PCK 清单的 patches[]）。</summary>
    internal sealed class PatchMeta
    {
        public string FromBuild = "";
        public string FromSha256 = "";
        public long FromSize;
        public string Algorithm = "";
        public FileMeta File;
    }

    internal sealed class HubRelease
    {
        public string Build = "";
        public string Engine = "";
        public string SecurityMin = "";
        public string Notes = "";
        public long BuildSeq;
        public long PublishedAt;
        public bool Revoked;
        public FileMeta Exe;
        public FileMeta Pck;
        public FileMeta Launcher;
        // 三通道：PCK 清单里的增量补丁、启动器/游戏 exe 的独立版本与序号。
        public readonly List<PatchMeta> Patches = new List<PatchMeta>();
        public string LauncherVersion = "";
        public long LauncherSeq;
        public string EngineId = "";
        public long EngineSeq;
    }

    internal sealed class HubPolicyInfo
    {
        public string SecurityMin = "";
        public long BuildSeq;
        public readonly List<string> Revoked = new List<string>();
        public readonly List<string> RevokedLaunchers = new List<string>();
        public readonly List<string> RevokedEngines = new List<string>();
    }

    internal sealed class HubReleaseResult
    {
        public bool Ok;
        public string Error = "";
        public HubRelease Release;
        public HubPolicyInfo Policy;
    }

    /// <summary>
    /// TBA-hub 的三通道更新契约（launcher / engine(exe) / pck）。
    /// 只验证并使用各接口的签名 payload；顶层未签名字段仅用于一致性检查，绝不作为下载依据。
    /// 旧 /latest、旧 client-build/bundle 与旧 build.files 回退已全部移除：
    /// 仅 /launcher/latest 返回 404（中央没有启动器记录）时跳过启动器更新，其余失败均直接停止。
    /// </summary>
    internal static class HubReleaseClient
    {
        public static async Task<HubReleaseResult> FetchAsync(HttpClient http, string central, RSA rsa, Action<string> debug)
        {
            var result = new HubReleaseResult();
            if (string.IsNullOrEmpty(central))
            {
                result.Error = "没有配置 TBA-hub 地址，请联系服主。";
                return result;
            }
            if (rsa == null)
            {
                result.Error = "缺少安全检查文件，无法验证官方版本。";
                return result;
            }

            var baseUrl = central.TrimEnd('/');

            // 1. PCK 清单：必须成功；404（无记录）、409（已撤销）、其他错误均直接失败。
            string error;
            var pckRes = await GetJsonAsync(http, baseUrl + "/api/v1/client/pck/latest", debug);
            if (!pckRes.Ok)
            {
                result.Error = EndpointError(pckRes, "PCK 版本",
                    "这个版本已被更新中心停用，请稍后重试。",
                    "更新中心没有发布可用的 PCK 版本，请稍后重试。");
                return result;
            }
            var rel = ParsePckDoc(pckRes.Body, central, rsa, debug, out error);
            if (rel == null)
            {
                result.Error = error;
                return result;
            }

            // 2. 安全策略：旧字段 + revoked_launchers / revoked_engines。
            var policyRes = await GetJsonAsync(http, baseUrl + "/api/v1/client/policy", debug);
            if (!policyRes.Ok)
            {
                result.Error = "无法获取更新中心的安全策略，已停止更新。";
                return result;
            }
            var policyDoc = policyRes.Body;
            var policy = VerifyEnvelope(rsa, Json.Dict(policyDoc, "envelope"), debug);
            if (policy == null || Json.Str(policy, "kind") != "security-policy")
            {
                result.Error = "更新中心安全策略签名校验失败。";
                return result;
            }
            if (!TopMatches(policyDoc, policy, "build_seq", "security_min", "revoked_builds",
                    "revoked_launchers", "revoked_engines"))
            {
                result.Error = "安全策略顶层字段与签名内容不一致。";
                return result;
            }
            var pol = new HubPolicyInfo
            {
                SecurityMin = Json.Str(policy, "security_min").Trim(),
                BuildSeq = Json.Long(policy, "build_seq")
            };
            pol.Revoked.AddRange(Json.Strings(policy, "revoked_builds"));
            pol.RevokedLaunchers.AddRange(Json.Strings(policy, "revoked_launchers"));
            pol.RevokedEngines.AddRange(Json.Strings(policy, "revoked_engines"));
            if (pol.SecurityMin == "")
            {
                result.Error = "安全策略缺少 security_min。";
                return result;
            }

            // 3. 启动器清单：404 = 中央没有启动器记录 → 跳过启动器更新；409/其他错误直接失败。
            var launcherRes = await GetJsonAsync(http, baseUrl + "/api/v1/client/launcher/latest", debug);
            if (launcherRes.Ok)
            {
                string version, launcherError;
                long launcherSeq;
                FileMeta launcherMeta;
                if (!ParseLauncherDoc(launcherRes.Body, rsa, central, debug,
                        out version, out launcherSeq, out launcherMeta, out launcherError))
                {
                    result.Error = launcherError;
                    return result;
                }
                rel.LauncherVersion = version;
                rel.LauncherSeq = launcherSeq;
                rel.Launcher = launcherMeta;
            }
            else if (launcherRes.NotFound)
            {
                debug?.Invoke("launcher/latest 404：中央没有启动器记录，跳过启动器更新");
            }
            else
            {
                result.Error = EndpointError(launcherRes, "启动器",
                    "这个启动器版本已被更新中心停用，请稍后重试。", null);
                return result;
            }

            // 4. 游戏程序 exe 清单（按 PCK.engine 取）：404 或其他错误均直接失败，必须取得 exe 清单。
            var engineUrl = baseUrl + "/api/v1/client/engine/latest?engine=" + Uri.EscapeDataString(rel.Engine);
            var engineRes = await GetJsonAsync(http, engineUrl, debug);
            if (!engineRes.Ok)
            {
                result.Error = EndpointError(engineRes, "游戏程序",
                    "这个游戏程序版本已被更新中心停用，请稍后重试。",
                    "更新中心没有提供游戏程序 exe 清单（engine/latest 返回 404）。");
                return result;
            }
            string engineId, engineError;
            long engineSeq;
            FileMeta exeMeta;
            if (!ParseEngineDoc(engineRes.Body, rel.Engine, rsa, central, debug,
                    out engineId, out engineSeq, out exeMeta, out engineError))
            {
                result.Error = engineError;
                return result;
            }
            rel.EngineId = engineId;
            rel.EngineSeq = engineSeq;
            rel.Exe = exeMeta;

            result.Ok = true;
            result.Release = rel;
            result.Policy = pol;
            debug?.Invoke("hub release build=" + rel.Build + " seq=" + rel.BuildSeq + " engine=" + rel.Engine +
                          " launcher=" + (rel.Launcher != null) +
                          " launcher_version=" + rel.LauncherVersion + " launcher_seq=" + rel.LauncherSeq +
                          " engine_id=" + rel.EngineId + " engine_seq=" + rel.EngineSeq +
                          " patches=" + rel.Patches.Count + " policy_seq=" + pol.BuildSeq);
            return result;
        }

        // ------------------------------------------------------------ 三通道清单解析

        private static HubRelease ParsePckDoc(Dictionary<string, object> doc, string central, RSA rsa,
            Action<string> debug, out string error)
        {
            error = "";
            var signed = VerifyEnvelope(rsa, Json.Dict(doc, "envelope"), debug);
            if (signed == null)
            {
                error = "更新中心签名校验失败，已停止更新。";
                return null;
            }
            if (Json.Str(signed, "kind") != "client-pck")
            {
                error = "更新中心返回的版本清单类型不正确（需要 client-pck），已停止更新。";
                return null;
            }
            var build = Json.Str(signed, "build").Trim();
            var engine = Json.Str(signed, "engine").Trim();
            var seq = Json.Long(signed, "build_seq");
            var published = Json.Long(signed, "published_at");
            var security = Json.Str(signed, "security_min").Trim();
            var files = Json.Dict(signed, "files");
            if (!IsSafeId(build) || !IsSafeId(engine) || seq <= 0 || files == null)
            {
                error = "更新中心签名的版本信息不完整。";
                return null;
            }
            // v2 契约：client-pck 不再有 bundle / min_engine / exe / launcher（顶层与签名 payload 均不得出现）。
            if (signed.ContainsKey("bundle") || signed.ContainsKey("min_engine") ||
                doc.ContainsKey("bundle") || doc.ContainsKey("min_engine"))
            {
                error = "清单包含已废弃字段（bundle/min_engine），已拒绝更新。";
                return null;
            }
            if (Json.Bool(signed, "revoked") || Json.Bool(doc, "revoked"))
            {
                error = "这个版本已被更新中心停用，请稍后重试。";
                return null;
            }

            // 顶层未签名字段不能覆盖签名 payload；只要出现就必须一致。
            if (!TopMatches(doc, signed, "build", "engine", "protocol", "notes", "mandatory",
                    "build_seq", "security_min", "published_at", "revoked", "patches"))
            {
                error = "更新中心顶层字段与签名内容不一致，已拒绝更新。";
                return null;
            }
            if (!TopFilesMatch(Json.Dict(doc, "files"), files))
            {
                error = "更新中心的文件清单与签名内容不一致，已拒绝更新。";
                return null;
            }
            foreach (var key in files.Keys)
            {
                if (key != "pck")
                {
                    error = "签名清单 files 只允许 pck，已拒绝更新。";
                    return null;
                }
            }

            var rel = new HubRelease
            {
                Build = build,
                Engine = engine,
                SecurityMin = security,
                Notes = Json.Str(signed, "notes"),
                BuildSeq = seq,
                PublishedAt = published,
                Revoked = false
            };
            rel.Pck = ParseFileMeta(Json.Dict(files, "pck"), central);
            if (rel.Pck == null)
            {
                error = "签名清单缺少有效的 PCK 文件信息。";
                return null;
            }
            if (!ParsePatches(signed, build, central, rel.Patches, out error))
                return null;
            return rel;
        }

        private static bool ParsePatches(Dictionary<string, object> signed, string targetBuild, string central,
            List<PatchMeta> patches, out string error)
        {
            error = "";
            var arr = Json.Arr(signed, "patches");
            if (arr == null) return true;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in arr)
            {
                var d = item as Dictionary<string, object>;
                if (d == null)
                {
                    error = "签名清单中的增量补丁信息不合法。";
                    return false;
                }
                var fromBuild = Json.Str(d, "from_build").Trim();
                var fromSha = Json.Str(d, "from_sha256").Trim().ToLowerInvariant();
                var fromSize = Json.Long(d, "from_size");
                var algorithm = Json.Str(d, "algorithm").Trim();
                var file = ParseFileMeta(d, central);
                if (!IsSafeId(fromBuild) || fromSha.Length != 64 || fromSize < 0 ||
                    algorithm == "" || file == null)
                {
                    error = "签名清单中的增量补丁信息不合法。";
                    return false;
                }
                if (string.Equals(fromBuild, targetBuild, StringComparison.OrdinalIgnoreCase) || !seen.Add(fromBuild))
                {
                    error = "签名清单中的增量补丁来源不合法或重复。";
                    return false;
                }
                patches.Add(new PatchMeta
                {
                    FromBuild = fromBuild,
                    FromSha256 = fromSha,
                    FromSize = fromSize,
                    Algorithm = algorithm,
                    File = file
                });
            }
            return true;
        }

        private static bool ParseLauncherDoc(Dictionary<string, object> doc, RSA rsa, string central,
            Action<string> debug, out string version, out long seq, out FileMeta launcher, out string error)
        {
            version = "";
            seq = 0;
            launcher = null;
            error = "";
            var signed = VerifyEnvelope(rsa, Json.Dict(doc, "envelope"), debug);
            if (signed == null)
            {
                error = "更新中心启动器清单签名校验失败，已停止更新。";
                return false;
            }
            if (Json.Str(signed, "kind") != "client-launcher")
            {
                error = "更新中心启动器清单类型不正确（需要 client-launcher），已停止更新。";
                return false;
            }
            version = Json.Str(signed, "version").Trim();
            seq = Json.Long(signed, "build_seq");
            var files = Json.Dict(signed, "files");
            if (!IsSafeId(version) || seq <= 0 || files == null)
            {
                error = "更新中心签名的启动器信息不完整。";
                return false;
            }
            if (Json.Bool(signed, "revoked") || Json.Bool(doc, "revoked"))
            {
                error = "这个启动器版本已被更新中心停用，请稍后重试。";
                return false;
            }
            if (!TopMatches(doc, signed, "version", "build_seq", "published_at", "notes", "mandatory", "revoked"))
            {
                error = "更新中心启动器顶层字段与签名内容不一致，已拒绝更新。";
                return false;
            }
            if (!TopFilesMatch(Json.Dict(doc, "files"), files))
            {
                error = "更新中心的启动器文件清单与签名内容不一致，已拒绝更新。";
                return false;
            }
            foreach (var key in files.Keys)
            {
                if (key != "launcher")
                {
                    error = "启动器清单 files 只允许 launcher，已拒绝更新。";
                    return false;
                }
            }
            launcher = ParseFileMeta(Json.Dict(files, "launcher"), central);
            if (launcher == null)
            {
                error = "签名清单里的启动器文件信息不完整。";
                return false;
            }
            return true;
        }

        private static bool ParseEngineDoc(Dictionary<string, object> doc, string expectedEngine, RSA rsa,
            string central, Action<string> debug, out string id, out long seq, out FileMeta exe, out string error)
        {
            id = "";
            seq = 0;
            exe = null;
            error = "";
            var signed = VerifyEnvelope(rsa, Json.Dict(doc, "envelope"), debug);
            if (signed == null)
            {
                error = "更新中心游戏程序清单签名校验失败，已停止更新。";
                return false;
            }
            if (Json.Str(signed, "kind") != "client-engine")
            {
                error = "更新中心游戏程序清单类型不正确（需要 client-engine），已停止更新。";
                return false;
            }
            id = Json.Str(signed, "id").Trim();
            var engine = Json.Str(signed, "engine").Trim();
            seq = Json.Long(signed, "build_seq");
            var files = Json.Dict(signed, "files");
            if (!IsSafeId(id) || !IsSafeId(engine) || seq <= 0 || files == null)
            {
                error = "更新中心签名的游戏程序信息不完整。";
                return false;
            }
            if (!string.Equals(engine, expectedEngine, StringComparison.Ordinal))
            {
                error = "更新中心返回的游戏程序与当前游戏数据（engine " + expectedEngine + "）不匹配。";
                return false;
            }
            if (Json.Bool(signed, "revoked") || Json.Bool(doc, "revoked"))
            {
                error = "这个游戏程序版本已被更新中心停用，请稍后重试。";
                return false;
            }
            if (!TopMatches(doc, signed, "id", "engine", "build_seq", "published_at", "notes", "mandatory", "revoked"))
            {
                error = "更新中心游戏程序顶层字段与签名内容不一致，已拒绝更新。";
                return false;
            }
            if (!TopFilesMatch(Json.Dict(doc, "files"), files))
            {
                error = "更新中心的游戏程序文件清单与签名内容不一致，已拒绝更新。";
                return false;
            }
            foreach (var key in files.Keys)
            {
                if (key != "exe")
                {
                    error = "游戏程序清单 files 只允许 exe，已拒绝更新。";
                    return false;
                }
            }
            exe = ParseFileMeta(Json.Dict(files, "exe"), central);
            if (exe == null)
            {
                error = "签名清单里的游戏程序 exe 文件信息不完整。";
                return false;
            }
            return true;
        }

        // ------------------------------------------------------------ 通用网络/验签工具

        private sealed class HttpJsonResult
        {
            public bool Ok;
            public bool NetworkError;
            public int Status;
            public Dictionary<string, object> Body;
            public bool NotFound { get { return Status == 404; } }
            public bool Conflict { get { return Status == 409; } }
        }

        private static async Task<HttpJsonResult> GetJsonAsync(HttpClient http, string url, Action<string> debug)
        {
            var result = new HttpJsonResult();
            try
            {
                using (var response = await http.GetAsync(url))
                {
                    result.Status = (int)response.StatusCode;
                    if (!response.IsSuccessStatusCode)
                    {
                        debug?.Invoke("GET " + url + " -> HTTP " + result.Status);
                        return result;
                    }
                    var text = await response.Content.ReadAsStringAsync();
                    Dictionary<string, object> obj;
                    try
                    {
                        obj = Json.ParseObject(text);
                    }
                    catch (Exception ex)
                    {
                        // 2xx 但 JSON 无法解析：属于响应内容无效，不是网络失败，不做旧接口回退。
                        debug?.Invoke("GET " + url + " invalid json: " + ex.Message);
                        result.Status = 0;
                        return result;
                    }
                    if (obj == null)
                    {
                        debug?.Invoke("GET " + url + " invalid json");
                        result.Status = 0;
                        return result;
                    }
                    result.Body = obj;
                    result.Ok = true;
                    return result;
                }
            }
            catch (Exception ex)
            {
                result.NetworkError = true;
                debug?.Invoke("GET " + url + " failed: " + ex.Message);
                return result;
            }
        }

        private static string EndpointError(HttpJsonResult res, string component, string revokedMessage, string notFoundMessage)
        {
            if (res == null) return "更新中心返回的" + component + "信息无效，请稍后重试。";
            if (res.Conflict) return revokedMessage;
            if (res.NotFound)
                return notFoundMessage ?? ("更新中心没有可用的" + component + "信息，请稍后重试。");
            if (res.NetworkError) return "连接不上更新中心，请检查网络后重试。";
            if (res.Status > 0)
                return "更新中心返回异常（HTTP " + res.Status + "），无法获取" + component + "清单，请稍后重试。";
            return "更新中心返回的" + component + "信息无效，请稍后重试。";
        }

        private static Dictionary<string, object> VerifyEnvelope(RSA rsa, Dictionary<string, object> envelope, Action<string> debug)
        {
            if (rsa == null || envelope == null) return null;
            try
            {
                var payload = Convert.FromBase64String(Json.Str(envelope, "payload"));
                var sig = Convert.FromBase64String(Json.Str(envelope, "sig"));
                if (!rsa.VerifyData(payload, sig, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
                {
                    debug?.Invoke("envelope signature verify failed");
                    return null;
                }
                return Json.ParseObject(Encoding.UTF8.GetString(payload));
            }
            catch (Exception ex)
            {
                debug?.Invoke("verify envelope: " + ex.Message);
                return null;
            }
        }

        private static bool TopMatches(Dictionary<string, object> top, Dictionary<string, object> signed, params string[] keys)
        {
            foreach (var key in keys)
            {
                if (!top.ContainsKey(key) || top[key] == null) continue;
                // 签名 payload 中没有的顶层字段不能作为依据，忽略它（例如顶层 revoked）。
                if (!signed.ContainsKey(key) || signed[key] == null) continue;
                var a = top[key];
                var b = signed[key];
                if (a is object[] || b is object[] || a is Dictionary<string, object> || b is Dictionary<string, object>)
                {
                    if (!SameValue(a, b)) return false;
                }
                else if (IsNumber(a) && IsNumber(b))
                {
                    try
                    {
                        if (Convert.ToDecimal(a, CultureInfo.InvariantCulture) !=
                            Convert.ToDecimal(b, CultureInfo.InvariantCulture)) return false;
                    }
                    catch { return false; }
                }
                else if (Convert.ToString(a, CultureInfo.InvariantCulture) !=
                         Convert.ToString(b, CultureInfo.InvariantCulture))
                {
                    return false;
                }
            }
            return true;
        }

        private static bool IsNumber(object v)
        {
            return v is byte || v is sbyte || v is short || v is ushort || v is int || v is uint ||
                   v is long || v is ulong || v is float || v is double || v is decimal;
        }

        private static bool SameValue(object a, object b)
        {
            if (a == null || b == null) return a == null && b == null;
            var ad = a as Dictionary<string, object>;
            var bd = b as Dictionary<string, object>;
            if (ad != null || bd != null)
            {
                if (ad == null || bd == null || ad.Count != bd.Count) return false;
                foreach (var kv in ad)
                {
                    object bv;
                    if (!bd.TryGetValue(kv.Key, out bv)) return false;
                    if (!SameValue(kv.Value, bv)) return false;
                }
                return true;
            }
            var aa = a as object[];
            var bb = b as object[];
            if (aa != null || bb != null)
            {
                if (aa == null || bb == null || aa.Length != bb.Length) return false;
                for (var i = 0; i < aa.Length; i++)
                    if (!SameValue(aa[i], bb[i])) return false;
                return true;
            }
            if (IsNumber(a) && IsNumber(b))
            {
                try
                {
                    return Convert.ToDecimal(a, CultureInfo.InvariantCulture) ==
                           Convert.ToDecimal(b, CultureInfo.InvariantCulture);
                }
                catch { return false; }
            }
            return a.Equals(b) || Convert.ToString(a, CultureInfo.InvariantCulture) ==
                   Convert.ToString(b, CultureInfo.InvariantCulture);
        }

        /// <summary>顶层 files 中出现的每个键都必须与签名 payload 的对应文件一致。</summary>
        private static bool TopFilesMatch(Dictionary<string, object> topFiles, Dictionary<string, object> signedFiles)
        {
            if (topFiles == null) return true;
            if (signedFiles == null) return false;
            foreach (var kv in topFiles)
            {
                var t = kv.Value as Dictionary<string, object>;
                var s = Json.Dict(signedFiles, kv.Key);
                if (t == null || s == null) return false;
                if (Json.Str(t, "sha256").Trim().ToLowerInvariant() != Json.Str(s, "sha256").Trim().ToLowerInvariant()) return false;
                if (Json.Long(t, "size") != Json.Long(s, "size")) return false;
                var ta = Json.Strings(t, "urls");
                var sa = Json.Strings(s, "urls");
                if (ta.Count != sa.Count) return false;
                for (var i = 0; i < ta.Count; i++) if (ta[i] != sa[i]) return false;
            }
            return true;
        }

        private static FileMeta ParseFileMeta(Dictionary<string, object> d, string central)
        {
            if (d == null) return null;
            var sha = Json.Str(d, "sha256").Trim().ToLowerInvariant();
            var size = Json.Long(d, "size");
            if (sha.Length != 64 || size <= 0) return null;
            var urls = Json.Strings(d, "urls");
            if (urls.Count > 5) return null;
            if (urls.Count == 0)
            {
                var single = Json.Str(d, "url").Trim();
                if (single != "") urls.Add(single);
            }
            var meta = new FileMeta { Sha256 = sha, Size = size };
            foreach (var raw in urls)
            {
                var u = ResolveUrl(central, raw);
                if (u == "" || meta.Urls.Contains(u)) continue;
                meta.Urls.Add(u);
            }
            if (meta.Urls.Count == 0) return null;
            return meta;
        }

        private static string ResolveUrl(string baseUrl, string url)
        {
            var u = (url ?? "").Trim();
            if (u == "") return "";
            if (u.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                u.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return u;
            if (string.IsNullOrEmpty(baseUrl)) return "";
            return baseUrl.TrimEnd('/') + "/" + u.TrimStart('/');
        }

        /// <summary>build/version/engine/id 只允许字母数字与 . _ -，避免被用于路径或命令行。</summary>
        private static bool IsSafeId(string value)
        {
            if (string.IsNullOrEmpty(value) || value.Length > 80) return false;
            foreach (var c in value)
            {
                if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') ||
                    c == '.' || c == '_' || c == '-') continue;
                return false;
            }
            return true;
        }
    }
}
