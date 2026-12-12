using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace TbaLauncher
{
    internal sealed partial class MainForm
    {
        private const string GamePrefix = "TBA_demo_komeijiv_";
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        // ------------------------------------------------------------ 设置

        private void LoadSettingsToUi()
        {
            _loading = true;
            try
            {
                var server = Json.Str(_settings, "server_url").Trim().TrimEnd('/');
                if (server == "") server = DefaultServer;
                _serverBox.Text = server;
                _centralBox.Text = Json.Str(_settings, "central_url").Trim().TrimEnd('/');
                _strict = Json.Bool(_settings, "strict", false) || !Json.Bool(_settings, "allow_custom", true);

                var hasUa = _settings.ContainsKey("download_user_agent");
                var ua = hasUa ? Json.Str(_settings, "download_user_agent").Trim() : "pan.baidu.com";
                _downloadUserAgent = hasUa ? ua : "pan.baidu.com";
                if (_uaBox != null) _uaBox.Text = _downloadUserAgent;
                var retries = Json.Long(_settings, "download_retries", 3);
                _downloadRetries = (int)Math.Max(0, Math.Min(10, retries));
            }
            finally
            {
                _loading = false;
            }
        }

        private bool SaveSettings()
        {
            try
            {
                _settings["server_url"] = _serverBox.Text.Trim().TrimEnd('/');
                _settings["central_url"] = _centralBox.Text.Trim().TrimEnd('/');
                if (_uaBox != null) _settings["download_user_agent"] = _uaBox.Text.Trim();
                _settings["strict"] = _strict;
                _settings["allow_custom"] = !_strict;
                Json.Save(SettingsPath, _settings);
                return true;
            }
            catch (Exception ex)
            {
                DebugLog("save settings: " + ex.Message);
                Log("保存设置失败，请检查启动器目录是否可写。", Theme.Err);
                SetStatus("保存设置失败，请检查启动器目录权限。", Theme.Err);
                return false;
            }
        }

        private void OnSettingsChanged()
        {
            if (_loading || _busy) return;
            if (_plan == null && _serverBuild == "")
            {
                Invalidate();
                return;
            }
            _plan = null;
            _serverBuild = "";
            _signed = false;
            _signedExeMeta = null;
            _exeCachePath = "";
            ApplyUpdateState(false);
            SetConnected(ConnState.Offline);
            SetStatus("设置已改变，请重新检查更新。", Theme.Muted);
            Log("设置已改变，请重新检查更新。", Theme.Muted);
        }

        // ------------------------------------------------------------ 证书

        private void LoadCert()
        {
            if (!File.Exists(CertPath))
            {
                _certText = "缺少安全检查文件，无法验证官方版本。请重新下载完整客户端。";
                _certColor = Theme.Err;
                return;
            }
            try
            {
                _cert = new X509Certificate2(CertPath);
                _rsa = _cert.GetRSAPublicKey();
                if (_rsa == null)
                {
                    _certText = "安全检查文件不可用，无法验证官方版本。";
                    _certColor = Theme.Err;
                }
                else
                {
                    _certText = "安全检查文件已加载。";
                    _certColor = Theme.Ok;
                }
            }
            catch (Exception ex)
            {
                DebugLog("load cert: " + ex.Message);
                _certText = "安全检查文件不可用，无法验证官方版本。";
                _certColor = Theme.Err;
            }
        }

        // ------------------------------------------------------------ engine / versions

        private static string ReadActiveBuild()
        {
            try
            {
                if (!File.Exists(EngineVersionPath)) return "";
                return File.ReadAllText(EngineVersionPath, Encoding.UTF8).Trim();
            }
            catch { return ""; }
        }

        private static string LocalBuild()
        {
            try
            {
                var local = Json.LoadObject(LocalManifestPath);
                return Json.Str(local, "build").Trim();
            }
            catch { return ""; }
        }

        private static string VersionBuild(string path)
        {
            var name = Path.GetFileNameWithoutExtension(path);
            return name.StartsWith(GamePrefix, StringComparison.OrdinalIgnoreCase)
                ? name.Substring(GamePrefix.Length) : name;
        }

        private string CurrentBuild
        {
            get
            {
                var build = ReadActiveBuild();
                if (build == "") build = _activeBuild;
                if (build == "") build = LocalBuild();
                return build;
            }
        }

        private static void WriteActiveBuild(string build)
        {
            try
            {
                Directory.CreateDirectory(EngineDir);
                File.WriteAllText(EngineVersionPath, build, Utf8NoBom);
            }
            catch (Exception ex) { DebugLog("write version: " + ex.Message); }
        }

        private string InferActiveBuild()
        {
            var local = LocalBuild();
            if (local != "") return local;
            var files = Directory.Exists(VersionsDir) ? Directory.GetFiles(VersionsDir, "*.pck") : new string[0];
            if (files.Length == 1) return VersionBuild(files[0]);
            if (File.Exists(EnginePckPath))
            {
                try
                {
                    var size = new FileInfo(EnginePckPath).Length;
                    var sha = HashFile(EnginePckPath);
                    foreach (var file in files)
                    {
                        if (new FileInfo(file).Length != size) continue;
                        if (HashFile(file) == sha) return VersionBuild(file);
                    }
                }
                catch { }
            }
            return "";
        }

        private static void SafeCopy(string src, string dst)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(dst));
            var tmp = dst + ".tmp";
            File.Copy(src, tmp, true);
            try
            {
                if (File.Exists(dst)) File.Replace(tmp, dst, null);
                else File.Move(tmp, dst);
            }
            catch
            {
                if (File.Exists(dst)) File.Delete(dst);
                File.Move(tmp, dst);
            }
        }

        private static bool CopyIfMissing(string src, string dst)
        {
            if (!File.Exists(src)) return false;
            if (File.Exists(dst)) return true;
            Directory.CreateDirectory(Path.GetDirectoryName(dst));
            File.Copy(src, dst, true);
            return true;
        }

        private void MigrateLayout()
        {
            try
            {
                Directory.CreateDirectory(EngineDir);
                Directory.CreateDirectory(VersionsDir);

                string migratedExe = null;
                if (!File.Exists(EngineExePath))
                {
                    var candidates = new[]
                    {
                        Path.Combine(AppDir, GamePrefix + "4.7.exe")
                    };
                    foreach (var candidate in candidates)
                    {
                        if (!File.Exists(candidate)) continue;
                        if (CopyIfMissing(candidate, EngineExePath))
                        {
                            migratedExe = candidate;
                            DebugLog("migrate exe <- " + candidate);
                        }
                        break;
                    }
                }

                var sidecar = Path.Combine(AppDir, GamePrefix + "4.7.pck");
                string sourcePck = null;
                if (File.Exists(sidecar)) sourcePck = sidecar;
                if (sourcePck == null)
                {
                    var local = LocalBuild();
                    if (local != "")
                    {
                        var candidate = Path.Combine(VersionsDir, local + ".pck");
                        if (File.Exists(candidate)) sourcePck = candidate;
                    }
                }
                if (sourcePck == null)
                {
                    var files = Directory.GetFiles(VersionsDir, "*.pck");
                    if (files.Length > 0) sourcePck = files[0];
                }
                if (sourcePck == null)
                {
                    var roots = Directory.GetFiles(AppDir, "*.pck");
                    if (roots.Length > 0) sourcePck = roots[0];
                }

                string migratedPck = null;
                if (!File.Exists(EnginePckPath) && sourcePck != null)
                {
                    if (CopyIfMissing(sourcePck, EnginePckPath))
                    {
                        migratedPck = sourcePck;
                        DebugLog("migrate pck <- " + sourcePck);
                    }
                }

                if (Directory.GetFiles(VersionsDir, "*.pck").Length == 0 && File.Exists(EnginePckPath))
                {
                    var build = LocalBuild();
                    if (build == "") build = "legacy";
                    var dst = Path.Combine(VersionsDir, build + ".pck");
                    if (CopyIfMissing(EnginePckPath, dst))
                        DebugLog("migrate versions/" + build + ".pck <- engine");
                }

                var active = ReadActiveBuild();
                if (active == "")
                {
                    active = InferActiveBuild();
                    if (active != "") WriteActiveBuild(active);
                }
                _activeBuild = active;

                // 只有确认已经复制成功且内容一致，才清理根目录旧文件，避免误删。
                var rootExe = Path.Combine(AppDir, GamePrefix + "4.7.exe");
                if (File.Exists(EngineExePath) && File.Exists(rootExe) && SameFileContent(EngineExePath, rootExe))
                {
                    try { File.Delete(rootExe); DebugLog("remove old root exe"); } catch { }
                }
                if (File.Exists(EnginePckPath) && Directory.GetFiles(VersionsDir, "*.pck").Length > 0)
                {
                    var versionBuilds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var file in Directory.GetFiles(VersionsDir, "*.pck"))
                        versionBuilds.Add(VersionBuild(file));
                    foreach (var rootPck in Directory.GetFiles(AppDir, "*.pck"))
                    {
                        var build = VersionBuild(rootPck);
                        var versionPath = Path.Combine(VersionsDir, build + ".pck");
                        if (!versionBuilds.Contains(build)) continue;
                        if (!File.Exists(versionPath) || !SameFileContent(versionPath, rootPck)) continue;
                        try { File.Delete(rootPck); DebugLog("remove old root pck " + rootPck); } catch { }
                    }
                }
                DebugLog("migrate done");
            }
            catch (Exception ex)
            {
                DebugLog("migrate error: " + ex);
            }
        }

        private static bool SameFileContent(string a, string b)
        {
            try
            {
                var fa = new FileInfo(a);
                var fb = new FileInfo(b);
                if (fa.Length != fb.Length) return false;
                return HashFile(a) == HashFile(b);
            }
            catch { return false; }
        }

        private void RefreshVersions()
        {
            _versions.Clear();
            if (!Directory.Exists(VersionsDir)) return;
            var current = CurrentBuild;
            foreach (var file in Directory.GetFiles(VersionsDir, "*.pck"))
            {
                try
                {
                    var info = new FileInfo(file);
                    _versions.Add(new VersionEntry
                    {
                        Path = file,
                        Build = VersionBuild(file),
                        Size = info.Length,
                        Modified = info.LastWriteTime,
                        IsCurrent = VersionBuild(file) == current && current != ""
                    });
                }
                catch { }
            }
            _versions.Sort((a, b) => string.CompareOrdinal(b.Build, a.Build));
        }

        private VersionEntry FindVersion(string build)
        {
            foreach (var entry in _versions)
                if (string.Equals(entry.Build, build, StringComparison.Ordinal)) return entry;
            return null;
        }

        private void UseVersion(string build)
        {
            var entry = FindVersion(build);
            if (entry == null) return;
            if (IsGameRunning())
            {
                Fail("游戏正在运行，请先关闭游戏再切换版本。");
                return;
            }
            try
            {
                Directory.CreateDirectory(EngineDir);
                var same = File.Exists(EnginePckPath) && SameFileContent(EnginePckPath, entry.Path);
                if (!same)
                {
                    if (File.Exists(EnginePckPath)) File.Delete(EnginePckPath);
                    File.Copy(entry.Path, EnginePckPath, true);
                }
                WriteActiveBuild(entry.Build);
                RefreshCurrentVersion();
                if (_serverBuild != "")
                    ApplyUpdateState(string.CompareOrdinal(_serverBuild, entry.Build) > 0);
                RefreshVersions();
                LayoutVersionOverlay();
                BuildHits();
                SetStatus("已切换当前版本：" + entry.Build, Theme.Ok);
                Log("已切换当前版本：" + entry.Build, Theme.Ok);
                Invalidate();
            }
            catch (Exception ex)
            {
                DebugLog("switch version: " + ex.Message);
                Fail("切换版本失败，请检查文件权限。");
            }
        }

        private void ConfirmDeleteVersion(string build)
        {
            var entry = FindVersion(build);
            if (entry == null) return;
            if (entry.IsCurrent) return;
            ShowConfirm("删除旧版本",
                "删除本地版本 " + entry.Build + "？\n只删除本地 pck，不会影响游戏 exe。",
                "删除", () => DeleteVersion(entry));
        }

        private void DeleteVersion(VersionEntry entry)
        {
            try
            {
                File.Delete(entry.Path);
                Log("已删除本地版本：" + entry.Build, Theme.Muted);
                RefreshVersions();
                LayoutVersionOverlay();
                BuildHits();
                Invalidate();
            }
            catch (Exception ex)
            {
                DebugLog("delete version: " + ex.Message);
                Fail("删除版本失败，请检查文件权限。");
            }
        }

        // ------------------------------------------------------------ 设置界面依赖

        // ------------------------------------------------------------ 检查更新

        private async Task OnCheckButton()
        {
            if (_busy) return;
            if (_hasUpdate && _plan != null) await DownloadUpdateAsync();
            else await CheckUpdateAsync(false);
        }

        private async Task<bool> CheckUpdateAsync(bool startup)
        {
            if (_busy) return false;
            _plan = null;
            _serverBuild = "";
            _signed = false;
            ApplyUpdateState(false);
            SaveSettings();
            SetBusy(true);
            SetProgress(false, 0, "");
            SetConnected(ConnState.Checking);
            SetStatus("检查中…", Theme.Accent);
            Log(startup ? "启动时自动检查更新…" : "开始检查更新…", Theme.Muted);

            try
            {
                var server = _serverBox.Text.Trim().TrimEnd('/');
                if (server == "")
                {
                    Fail("请先填写服务器地址。");
                    return false;
                }

                DebugLog("GET " + server + "/");
                var info = await GetJsonAsync(server + "/");
                if (info == null)
                {
                    Fail("连接不上服务器，请检查地址和网络。");
                    return false;
                }

                var client = Json.Dict(info, "client");
                var build = Json.Str(client, "build").Trim();
                var engine = Json.Str(client, "engine").Trim();
                var channel = Json.Str(client, "channel").Trim();
                if (channel == "pin") channel = "follow";
                if (channel != "follow") channel = "self";
                var hub = Json.Str(info, "hub_url").Trim().TrimEnd('/');
                if (hub == "") hub = _centralBox.Text.Trim().TrimEnd('/');
                if (hub == "") hub = DefaultCentral;

                DebugLog("GET " + server + "/api/v1/client/latest");
                var serverManifest = await GetJsonAsync(server + "/api/v1/client/latest");
                if (serverManifest != null)
                {
                    var mb = Json.Str(serverManifest, "build").Trim();
                    if (mb != "" && build != "" && mb != build)
                    {
                        Fail("服务器版本信息不一致，请联系服主。");
                        return false;
                    }
                    if (build == "") build = mb;
                    if (engine == "") engine = Json.Str(serverManifest, "engine").Trim();
                }

                Dictionary<string, object> manifest = null;
                var signed = false;
                var localOnly = false;
                var policyMin = "";
                var policyRevoked = new List<string>();

                if (channel == "follow")
                {
                    if (hub == "") { Fail("服务器没有提供更新地址，请联系服主。"); return false; }
                    if (_rsa == null) { Fail("缺少安全检查文件，无法验证官方版本。"); return false; }
                    if (build == "") { Fail("服务器没有返回游戏版本，请联系服主。"); return false; }
                    DebugLog("GET " + hub + "/api/v1/client/builds/" + build);
                    var buildDoc = await GetJsonAsync(hub + "/api/v1/client/builds/" + Uri.EscapeDataString(build));
                    if (buildDoc == null) { Fail("服务器没有提供这个版本，请联系服主。"); return false; }
                    if (Json.Bool(buildDoc, "revoked")) { Fail("这个版本已被停用，请检查更新。"); return false; }
                    var payload = VerifyEnvelope(Json.Dict(buildDoc, "envelope"));
                    if (payload == null || Json.Str(payload, "kind") != "client-build" || Json.Str(payload, "build") != build)
                    {
                        Fail("安全检查未通过，请不要继续；请联系服主。");
                        return false;
                    }
                    manifest = payload;
                    signed = true;

                    DebugLog("GET " + hub + "/api/v1/client/policy");
                    var policyDoc = await GetJsonAsync(hub + "/api/v1/client/policy");
                    if (policyDoc != null)
                    {
                        var pp = VerifyEnvelope(Json.Dict(policyDoc, "envelope"));
                        if (pp == null || Json.Str(pp, "kind") != "security-policy")
                        {
                            Fail("安全检查未通过，请联系服主。");
                            return false;
                        }
                        policyMin = Json.Str(pp, "security_min").Trim();
                        policyRevoked = Json.Strings(pp, "revoked_builds");
                    }
                }
                else
                {
                    if (_strict)
                    {
                        Fail("你开启了“只允许官方认证版本”，自建服务器无法进入。");
                        return false;
                    }
                    if (serverManifest == null)
                    {
                        var local = Json.LoadObject(LocalManifestPath);
                        if (local == null)
                        {
                            Fail("服务器没有提供游戏文件，请联系服主。");
                            return false;
                        }
                        manifest = local;
                        localOnly = true;
                        if (build == "") build = Json.Str(local, "build").Trim();
                        if (engine == "") engine = Json.Str(local, "engine").Trim();
                    }
                    else
                    {
                        manifest = serverManifest;
                    }
                }

                var manifestBuild = Json.Str(manifest, "build").Trim();
                if (manifestBuild != "" && build != "" && manifestBuild != build)
                {
                    Fail("服务器版本信息不一致，请联系服主。");
                    return false;
                }
                if (build == "") build = manifestBuild;
                if (build == "") { Fail("无法确定游戏版本，请联系服主。"); return false; }
                if (engine == "") engine = Json.Str(manifest, "engine").Trim();
                if (engine == "") engine = "4.7";

                var revoked = new List<string>();
                foreach (var b in Json.Strings(_state, "revoked_builds"))
                    if (!revoked.Contains(b)) revoked.Add(b);
                foreach (var b in policyRevoked)
                    if (!revoked.Contains(b)) revoked.Add(b);
                if (revoked.Contains(build)) { Fail("这个版本已被停用，请检查更新。"); return false; }

                var floor = "";
                if (signed)
                {
                    floor = MaxBuild(new[]
                    {
                        Json.Str(_state, "security_min"), Json.Str(manifest, "security_min"), policyMin
                    });
                    if (floor != "" && string.CompareOrdinal(build, floor) < 0)
                    {
                        Fail("这个版本太旧，请检查更新。");
                        return false;
                    }
                }

                long seq = 0;
                if (signed)
                {
                    seq = Json.Long(manifest, "build_seq");
                    if (seq > 0)
                    {
                        var prev = FindServer(server);
                        if (prev != null && Json.Long(prev, "build_seq") > seq)
                        {
                            Fail("服务器版本比本地旧，已停止；请联系服主。");
                            return false;
                        }
                    }
                }

                FileMeta pckMeta;
                FileMeta exeMeta = null;
                if (signed)
                {
                    var files = Json.Dict(manifest, "files");
                    if (files == null) { Fail("服务器上的游戏文件不完整，请联系服主。"); return false; }
                    // 只取 exe 的 sha256/size 用于本地校验，绝不读取或请求 exe.url。
                    exeMeta = ParseMetaOnly(Json.Dict(files, "exe"));
                    if (exeMeta == null || exeMeta.Sha256.Length != 64 || exeMeta.Size <= 0)
                    {
                        Fail("签名清单缺少游戏程序校验信息，请联系服主。");
                        return false;
                    }
                    // 相对 /downloads/... 是旧清单兼容，拼 server_url，不拼 hub。
                    pckMeta = ParseFile(Json.Dict(files, "pck"), true, server);
                }
                else
                {
                    pckMeta = ParseFile(Json.Dict(manifest, "pck"), false, server);
                }
                if (pckMeta == null || pckMeta.Urls.Count == 0)
                {
                    Fail("服务器上的游戏数据不完整，请联系服主。");
                    return false;
                }

                _plan = new LauncherPlan
                {
                    Server = server,
                    Build = build,
                    Engine = engine,
                    Signed = signed,
                    SecurityMin = floor,
                    BuildSeq = seq,
                    Pck = pckMeta,
                    Exe = exeMeta
                };
                _plan.Revoked.AddRange(revoked);
                // 独立保存已验签的 exe 元数据：即使后续 Fail 清掉 _plan，
                // 下一次“开始游戏”仍然必须按签名哈希校验，不能被绕过。
                _signedExeMeta = signed ? exeMeta : null;

                var current = CurrentBuild;
                _activeBuild = current;
                var hasUpdate = current == "" || string.CompareOrdinal(build, current) > 0;
                _serverBuild = build;
                _signed = signed;
                ApplyUpdateState(hasUpdate);
                SetConnected(ConnState.Online);

                if (hasUpdate)
                {
                    SetStatus("发现新版本 " + build + "，点“下载更新”下载。", Theme.Accent);
                    Log("发现新版本：" + build + "（当前 " + (current == "" ? "未知" : current) + "）", Theme.Accent);
                }
                else if (current != "" && string.CompareOrdinal(build, current) < 0)
                {
                    SetStatus("服务器版本 " + build + " 低于本地版本 " + current + "，没有可下载更新。", Theme.Muted);
                    Log("服务器版本 " + build + " 低于本地版本 " + current + "，没有可下载更新。", Theme.Muted);
                }
                else
                {
                    SetStatus("当前已是最新版本：" + build, Theme.Ok);
                    if (signed) Log("安全检查通过，当前已是最新版本。", Theme.Ok);
                    else Log("检查完成：自建服务器，版本未认证，请确认你信任服主。", Theme.Accent);
                }
                if (localOnly) Log("正在使用本地游戏文件。", Theme.Muted);
                DebugLog("ready build=" + build + " engine=" + engine + " channel=" + channel + " signed=" + signed);
                return true;
            }
            catch (Exception ex)
            {
                DebugLog("check exception: " + ex);
                Fail("检查更新失败，请稍后重试。");
                return false;
            }
            finally
            {
                SetBusy(false);
                SetProgress(false, 0, "");
                UpdatePlayEnabled();
            }
        }

        private async Task DownloadUpdateAsync()
        {
            if (_busy) return;
            if (_plan == null)
            {
                await CheckUpdateAsync(false);
                if (_plan == null) return;
            }
            SetBusy(true);
            SetStatus("下载更新…", Theme.Accent);
            try
            {
                var build = _plan.Build;
                var dest = Path.Combine(VersionsDir, build + ".pck");
                Log("正在下载游戏数据 " + build + " …", Theme.Muted);
                var pck = await EnsureFileAsync("游戏数据", _plan.Pck, dest);
                if (pck == null)
                {
                    Fail(string.IsNullOrEmpty(_lastDownloadError)
                        ? "游戏数据下载失败，请检查网络后重试。"
                        : _lastDownloadError);
                    return;
                }
                if (!File.Exists(EngineExePath))
                {
                    Fail("engine/ 缺少游戏程序，请重新放入完整客户端。");
                    return;
                }
                Log("正在切换到 engine/ …", Theme.Muted);
                SafeCopy(pck, EnginePckPath);
                WriteActiveBuild(build);
                _activeBuild = build;
                _serverBuild = build;
                _hasUpdate = false;
                ApplyUpdateState(false);
                SaveStateAfterPlay();
                SetStatus("更新完成：" + build, Theme.Ok);
                Log("更新完成：" + build, Theme.Ok);
            }
            catch (Exception ex)
            {
                DebugLog("download update: " + ex);
                Fail("更新失败，请查看 launcher.log。");
            }
            finally
            {
                SetBusy(false);
                SetProgress(false, 0, "");
                RefreshCurrentVersion();
                UpdatePlayEnabled();
            }
        }

        private async Task<string> EnsureFileAsync(string label, FileMeta meta, string dest)
        {
            _lastDownloadError = "";
            var want = (meta.Sha256 ?? "").ToLowerInvariant();
            if (want.Length != 64)
            {
                _lastDownloadError = "游戏数据信息不完整，请联系服主。";
                Log(_lastDownloadError, Theme.Err);
                return null;
            }
            var part = dest + ".part";
            var partMeta = part + ".meta";

            if (File.Exists(dest))
            {
                SetStatus("校验已有 " + label + "…", Theme.Accent);
                var existing = await Task.Run(() => HashFile(dest));
                if (existing == want)
                {
                    DebugLog(label + " exists: " + dest);
                    Log(label + " 已存在且校验通过。", Theme.Muted);
                    return dest;
                }
                Log("已有 " + label + " 哈希不匹配，重新下载。", Theme.Accent);
                try { File.Delete(dest); } catch { }
            }

            if (meta.Urls.Count == 0)
            {
                _lastDownloadError = "没有可用的下载地址，请联系服主。";
                Log(_lastDownloadError, Theme.Err);
                return null;
            }

            // 上次已经下满但还没移动：先本地校验，不重复下载。
            if (File.Exists(part) && meta.Size > 0 && new FileInfo(part).Length == meta.Size)
            {
                SetStatus("校验未完成 " + label + "…", Theme.Accent);
                var fullHash = await Task.Run(() => HashFile(part));
                if (fullHash == want)
                    return FinishPart(part, dest, partMeta, label);
                Log("未完成文件哈希不匹配，删除后重新下载。", Theme.Accent);
                DeletePart(part, partMeta);
            }

            foreach (var url in meta.Urls)
            {
                if (_closing) return null;
                Log("下载地址：" + url, Theme.Muted);
                Log("下载 User-Agent：" + (string.IsNullOrEmpty(_downloadUserAgent) ? "空（不发送）" : _downloadUserAgent), Theme.Muted);
                DebugLog("download " + label + " ua=" +
                         (string.IsNullOrEmpty(_downloadUserAgent) ? "<none>" : _downloadUserAgent) + " url=" + url);
                SetStatus(label + " 下载中…", Theme.Accent);
                SetProgress(true, 0, label + "：准备下载");

                var outcome = await _downloader.DownloadAsync(url, dest, meta.Size,
                    (got, total, text) => SetProgress(true, total > 0 ? (int)Math.Min(100, got * 100 / total) : 0,
                        label + "：" + text));

                if (!outcome.Ok)
                {
                    _lastDownloadError = outcome.Error;
                    Log("下载失败：" + outcome.Error, Theme.Err);
                    if (outcome.StopAll) return null;
                    continue;
                }

                if (!File.Exists(part))
                {
                    _lastDownloadError = "下载过程没有生成临时文件，请重试。";
                    Log(_lastDownloadError, Theme.Err);
                    continue;
                }
                if (meta.Size > 0 && new FileInfo(part).Length != meta.Size)
                {
                    _lastDownloadError = "下载文件大小不匹配（期望 " + meta.Size + " 字节，实际 " +
                                         new FileInfo(part).Length + " 字节），已删除临时文件。";
                    Log(_lastDownloadError, Theme.Err);
                    DeletePart(part, partMeta);
                    continue;
                }

                SetStatus("校验下载的 " + label + "…", Theme.Accent);
                SetProgress(true, 100, label + "：校验中");
                var actual = await Task.Run(() => HashFile(part));
                if (actual != want)
                {
                    _lastDownloadError = "下载文件 SHA-256 校验失败（期望 " + want + "，实际 " + actual + "）。";
                    Log(_lastDownloadError, Theme.Err);
                    DeletePart(part, partMeta);
                    continue;
                }

                return FinishPart(part, dest, partMeta, label);
            }

            if (string.IsNullOrEmpty(_lastDownloadError))
                _lastDownloadError = "游戏数据下载失败，请检查网络后重试。";
            Log("下载失败：" + _lastDownloadError, Theme.Err);
            return null;
        }

        private string FinishPart(string part, string dest, string partMeta, string label)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(dest));
                if (File.Exists(dest)) File.Delete(dest);
                File.Move(part, dest);
                try { if (File.Exists(partMeta)) File.Delete(partMeta); } catch { }
                for (var i = 0; i < 8; i++)
                {
                    var seg = part + "." + i;
                    try { if (File.Exists(seg)) File.Delete(seg); } catch { }
                }
                SetProgress(true, 100, label + " 已下载");
                DebugLog(label + " downloaded: " + dest);
                return dest;
            }
            catch (Exception ex)
            {
                _lastDownloadError = "保存 " + label + " 失败，请检查启动器目录权限。";
                DebugLog("move " + label + ": " + ex.Message);
                Log(_lastDownloadError, Theme.Err);
                DeletePart(part, partMeta);
                return null;
            }
        }

        private static void DeletePart(string part, string partMeta)
        {
            try { if (File.Exists(part)) File.Delete(part); } catch { }
            try { if (File.Exists(partMeta)) File.Delete(partMeta); } catch { }
            for (var i = 0; i < 8; i++)
            {
                var seg = part + "." + i;
                try { if (File.Exists(seg)) File.Delete(seg); } catch { }
            }
        }

        // ------------------------------------------------------------ 开始游戏

        private sealed class ExeCheckResult
        {
            public bool Ok;
            public bool Missing;
            public bool CacheHit;
            public string Path = "";
            public string Expected = "";
            public string Actual = "";
            public long ExpectedSize;
            public long ActualSize;
            public string Reason = "";
        }

        private async Task<ExeCheckResult> VerifyEngineExeAsync(FileMeta expected)
        {
            var result = new ExeCheckResult
            {
                Path = EngineExePath,
                Expected = expected == null ? "" : expected.Sha256,
                ExpectedSize = expected == null ? 0 : expected.Size
            };
            if (expected == null || expected.Sha256.Length != 64)
            {
                result.Reason = "签名清单缺少游戏程序校验信息。";
                return result;
            }

            FileInfo before;
            try
            {
                before = new FileInfo(EngineExePath);
                if (!before.Exists)
                {
                    result.Missing = true;
                    result.Reason = "缺少游戏程序，请使用完整分发包。";
                    return result;
                }
            }
            catch (Exception ex)
            {
                result.Reason = "无法读取游戏程序：" + ex.Message;
                return result;
            }

            result.ActualSize = before.Length;
            if (expected.Size > 0 && before.Length != expected.Size)
            {
                result.Actual = "未计算（文件大小不符）";
                result.Reason = "本地游戏程序校验失败（文件可能被替换或损坏）。";
                return result;
            }

            var mtime = before.LastWriteTimeUtc.Ticks;
            if (_exeCachePath.Equals(EngineExePath, StringComparison.OrdinalIgnoreCase) &&
                _exeCacheSize == before.Length && _exeCacheMtime == mtime &&
                string.Equals(_exeCacheSha, expected.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                result.Ok = true;
                result.CacheHit = true;
                result.Actual = expected.Sha256;
                return result;
            }

            SetStatus("正在校验本地游戏程序…", Theme.Accent);
            Log("正在校验本地游戏程序…", Theme.Muted);
            var actual = await Task.Run(() => HashFile(EngineExePath));
            if (_closing) return result;

            FileInfo after;
            try { after = new FileInfo(EngineExePath); }
            catch (Exception ex)
            {
                result.Reason = "无法读取游戏程序：" + ex.Message;
                return result;
            }
            if (!after.Exists)
            {
                result.Missing = true;
                result.Reason = "缺少游戏程序，请使用完整分发包。";
                return result;
            }
            result.ActualSize = after.Length;
            if (after.Length != before.Length || after.LastWriteTimeUtc.Ticks != mtime)
            {
                result.Actual = string.IsNullOrEmpty(actual) ? "无法计算" : actual;
                result.Reason = "本地游戏程序校验失败（文件在校验过程中发生变化）。";
                return result;
            }

            result.Actual = string.IsNullOrEmpty(actual) ? "无法计算" : actual;
            if (actual.Length != 64 || !string.Equals(actual, expected.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                result.Reason = "本地游戏程序校验失败（文件可能被替换或损坏）。";
                return result;
            }

            _exeCachePath = EngineExePath;
            _exeCacheSize = after.Length;
            _exeCacheMtime = mtime;
            _exeCacheSha = actual;
            result.Ok = true;
            result.Actual = actual;
            return result;
        }

        private void ShowExeCheckFailure(ExeCheckResult check)
        {
            var sb = new StringBuilder();
            if (check.Missing)
            {
                sb.AppendLine("engine/ 里没有找到游戏程序：");
                sb.AppendLine(check.Path);
                sb.AppendLine();
                sb.AppendLine("请使用完整分发包，把游戏程序放回 engine/。");
                sb.AppendLine("启动器不会自动下载游戏程序。");
            }
            else
            {
                sb.AppendLine("本地游戏程序校验失败（文件可能被替换或损坏）。");
                sb.AppendLine();
                sb.AppendLine("文件：" + check.Path);
                sb.AppendLine("期望 SHA-256：" + check.Expected);
                sb.AppendLine("实际 SHA-256：" + (string.IsNullOrEmpty(check.Actual) ? "无法计算" : check.Actual));
                if (check.ExpectedSize > 0)
                    sb.AppendLine("大小：期望 " + check.ExpectedSize + " 字节，实际 " + check.ActualSize + " 字节");
                sb.AppendLine();
                sb.AppendLine("启动器不会自动下载游戏程序。请重新下载完整分发包，不要单独替换 exe。");
            }
            ShowConfirm(check.Missing ? "缺少游戏程序" : "本地游戏程序校验失败",
                sb.ToString().TrimEnd(), "知道了", null);
        }

        private async Task PlayAsync(string inviteRoom, string inviteServer)
        {
            if (_busy) return;
            if (IsGameRunning())
            {
                ShowLauncher();
                Fail("游戏已经在运行，已阻止重复启动。请先关闭当前游戏窗口。");
                return;
            }
            if (!File.Exists(EngineExePath))
            {
                var missing = new ExeCheckResult
                {
                    Path = EngineExePath,
                    Missing = true,
                    Reason = "缺少游戏程序，请使用完整分发包。"
                };
                DebugLog("exe verify failed missing=True path=" + missing.Path + " expected=" +
                         (_signedExeMeta == null ? "" : _signedExeMeta.Sha256));
                Fail(missing.Reason);
                ShowExeCheckFailure(missing);
                return;
            }
            if (!File.Exists(EnginePckPath))
            {
                Fail("engine/ 里缺少游戏数据 pck。请先点“检查更新”，或放入完整客户端。");
                return;
            }
            SetBusy(true);
            SetStatus("准备中…", Theme.Accent);
            try
            {
                var expectedExe = _signedExeMeta ?? (_plan != null && _plan.Signed ? _plan.Exe : null);
                if (expectedExe != null)
                {
                    var check = await VerifyEngineExeAsync(expectedExe);
                    if (!check.Ok)
                    {
                        DebugLog("exe verify failed missing=" + check.Missing + " expected=" + check.Expected +
                                 " actual=" + check.Actual + " expected_size=" + check.ExpectedSize +
                                 " actual_size=" + check.ActualSize + " path=" + check.Path);
                        Fail(check.Reason);
                        ShowExeCheckFailure(check);
                        return;
                    }
                    DebugLog("exe verify ok cache=" + check.CacheHit + " sha=" + check.Actual + " path=" + check.Path);
                    if (check.CacheHit) Log("本地游戏程序校验通过（缓存）。", Theme.Muted);
                    else Log("本地游戏程序校验通过：sha256=" + check.Actual, Theme.Muted);
                }
                else
                {
                    Log("未获取签名清单，无法校验本地游戏程序。", Theme.Accent);
                }

                SaveSettings();
                if (_plan != null) SaveStateAfterPlay();
                var args = "";
                if (!string.IsNullOrEmpty(inviteRoom))
                    args = "-- --invite-room=" + inviteRoom + " --server=\"" + inviteServer + "\"";
                Log("启动 engine/ 当前版本：" + (CurrentBuild == "" ? "未知" : CurrentBuild), Theme.Muted);
                var psi = new ProcessStartInfo
                {
                    FileName = EngineExePath,
                    Arguments = args,
                    WorkingDirectory = EngineDir,
                    UseShellExecute = false
                };
                var proc = Process.Start(psi);
                if (proc == null)
                {
                    Fail("游戏启动失败：无法创建游戏进程。");
                    return;
                }
                var exited = await Task.Run(() => proc.WaitForExit(2500));
                if (exited && proc.ExitCode != 0)
                {
                    DebugLog("game exited early: code=" + proc.ExitCode);
                    Fail("游戏启动后立即退出（exit " + proc.ExitCode + "）。请查看游戏目录日志。");
                    return;
                }
                _gamePid = proc.Id;
                SetStatus("游戏已启动。", Theme.Ok);
                Log("游戏已启动：pid=" + proc.Id, Theme.Ok);
            }
            catch (Exception ex)
            {
                DebugLog("play exception: " + ex);
                Fail("游戏启动失败，请查看游戏目录或联系服主。");
            }
            finally
            {
                SetBusy(false);
                UpdatePlayEnabled();
            }
        }

        private bool IsGameRunning()
        {
            if (_gamePid > 0)
            {
                try
                {
                    using (var own = Process.GetProcessById(_gamePid))
                    {
                        if (!own.HasExited &&
                            own.ProcessName.StartsWith("TBA_demo", StringComparison.OrdinalIgnoreCase))
                            return true;
                    }
                }
                catch { }
                _gamePid = 0;
            }
            var list = FindGameProcesses();
            var running = list.Count > 0;
            foreach (var p in list) { try { p.Dispose(); } catch { } }
            return running;
        }

        // 只按已知的游戏 exe 名精确查询，不再遍历全部进程。
        private static List<Process> FindGameProcesses()
        {
            var result = new List<Process>();
            foreach (var name in new[] { "TBA_demo_komeijiv_4.7", "TBA_demo" })
            {
                try { result.AddRange(Process.GetProcessesByName(name)); }
                catch { }
            }
            return result;
        }

        private void KillGame()
        {
            if (_gamePid > 0)
            {
                try
                {
                    using (var own = Process.GetProcessById(_gamePid))
                    {
                        if (!own.HasExited &&
                            own.ProcessName.StartsWith("TBA_demo", StringComparison.OrdinalIgnoreCase))
                            own.Kill();
                    }
                }
                catch { }
                _gamePid = 0;
            }
            foreach (var p in FindGameProcesses())
            {
                try { if (!p.HasExited) p.Kill(); } catch { }
                finally { p.Dispose(); }
            }
        }

        private void ShowLauncher()
        {
            try
            {
                if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
                Show();
                Activate();
                BringToFront();
                SetForegroundWindow(Handle);
                TopMost = true;
                var timer = new System.Windows.Forms.Timer { Interval = 250 };
                timer.Tick += (s, e) =>
                {
                    timer.Stop();
                    timer.Dispose();
                    try { TopMost = false; } catch { }
                };
                timer.Start();
            }
            catch { }
        }

        // ------------------------------------------------------------ 邀请

        private void PollPendingInvite()
        {
            if (_busy) return;
            string message = null;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var path in PendingPaths())
            {
                if (!File.Exists(path)) continue;
                string raw;
                try
                {
                    raw = File.ReadAllText(path, Encoding.UTF8).Trim();
                    File.Delete(path);
                }
                catch { continue; }
                if (raw == "") continue;
                if (seen.Add(raw) && message == null) message = raw;
            }
            if (message == null) return;

            // 第二实例会同时写启动器目录和 %TEMP% 两份 pending；
            // 上面已把两份都消费掉，这里再对短时间内的重复消息做一次去重。
            var now = DateTime.UtcNow;
            if (message == _lastForwardedRaw && (now - _lastForwardedAt).TotalSeconds < 5.0)
                return;
            _lastForwardedRaw = message;
            _lastForwardedAt = now;
            HandleForwardedMessage(message);
        }

        private static IEnumerable<string> PendingPaths()
        {
            // 只使用启动器同目录的 pending；不再写 %TEMP%，
            // 避免“无签名程序在 Temp 落地文件”的高危特征。
            yield return Path.Combine(AppDir, "invite.pending");
        }

        private void HandleForwardedMessage(string raw)
        {
            if (raw.Equals("SHOW", StringComparison.OrdinalIgnoreCase))
            {
                ShowLauncher();
                return;
            }
            var room = ParseInviteValue(raw, "room");
            if (room == "") return;
            ShowLauncher();
            _inviteRoom = room;
            _inviteServerId = ParseInviteValue(raw, "server");
            Log("收到邀请链接：房间 " + room, Theme.Muted);
            _ = AutoInviteAsync();
        }

        private async Task AutoInviteAsync()
        {
            if (_busy || _inviteRoom == "") return;
            ShowLauncher();
            var room = _inviteRoom;
            _inviteRoom = "";
            if (room == "")
            {
                Fail("邀请链接缺少房间或格式不对。");
                return;
            }
            SetBusy(true);
            SetStatus("处理邀请…", Theme.Accent);
            Log("收到邀请链接，正在解析：房间 " + room, Theme.Muted);
            try
            {
                var server = _serverBox.Text.Trim().TrimEnd('/');
                var serverId = _inviteServerId;
                _inviteServerId = "";

                Dictionary<string, object> roomDoc = null;
                if (serverId != "")
                {
                    var central = _centralBox.Text.Trim().TrimEnd('/');
                    if (central == "") central = DefaultCentral;
                    Log("通过中央解析服务器 " + serverId + " …", Theme.Muted);
                    var srv = await GetJsonAsync(central + "/api/v1/servers/" + Uri.EscapeDataString(serverId));
                    if (srv == null)
                    {
                        Fail("邀请服务器不在默认 TBA-hub 上；请在高级设置填对应 TBA-hub 地址。");
                        return;
                    }
                    var publicUrl = Json.Str(srv, "public_url").Trim().TrimEnd('/');
                    if (!IsSafeServerUrl(publicUrl))
                    {
                        Fail("中央返回的服务器地址不是 HTTPS（或本机 HTTP），拒绝自动切换。");
                        return;
                    }
                    var info = await GetJsonAsync(publicUrl + "/");
                    if (info == null)
                    {
                        Fail("邀请服务器不可达。");
                        return;
                    }
                    var client = Json.Dict(info, "client");
                    var channel = Json.Str(client, "channel").Trim();
                    if (channel == "pin") channel = "follow";
                    if (channel != "follow")
                    {
                        Fail("邀请只允许打开已认证（follow）服务器。");
                        return;
                    }
                    var srvHub = Json.Str(info, "hub_url").Trim().TrimEnd('/');
                    if (srvHub != "" && srvHub != central)
                    {
                        Fail("邀请服务器的中央与启动器不一致，拒绝切换。");
                        return;
                    }
                    roomDoc = await GetJsonAsync(publicUrl + "/api/v1/rooms/" + Uri.EscapeDataString(room));
                    if (roomDoc == null || Json.Str(roomDoc, "address").Trim() == "")
                    {
                        Fail("房间不存在或服务器不可达。");
                        return;
                    }
                    _serverBox.Text = publicUrl;
                    if (!SaveSettings())
                    {
                        Fail("保存服务器地址失败。");
                        return;
                    }
                    server = publicUrl;
                }
                else
                {
                    Log("查询房间 " + room + " …", Theme.Muted);
                    roomDoc = await GetJsonAsync(server + "/api/v1/rooms/" + Uri.EscapeDataString(room));
                    if (roomDoc == null || Json.Str(roomDoc, "address").Trim() == "")
                    {
                        Fail("房间不存在或服务器不可达。");
                        return;
                    }
                }
                if (!IsSafeArg(server))
                {
                    Fail("服务器地址不合法，无法传给游戏。");
                    return;
                }
                SetBusy(false);
                if (IsGameRunning())
                {
                    ShowInviteModal(() => { _ = RestartGameForInvite(room, server); });
                    return;
                }
                await PlayAsync(room, server);
            }
            catch (Exception ex)
            {
                DebugLog("invite: " + ex);
                Fail("邀请加入失败：" + ex.Message);
            }
            finally
            {
                SetBusy(false);
            }
        }

        private async Task RestartGameForInvite(string room, string server)
        {
            SetBusy(true);
            try
            {
                KillGame();
                for (var i = 0; i < 10; i++)
                {
                    await Task.Delay(300);
                    if (!IsGameRunning()) break;
                }
            }
            finally
            {
                SetBusy(false);
            }
            if (IsGameRunning())
            {
                Fail("关闭当前游戏失败，请手动关闭后再点邀请链接。");
                return;
            }
            Log("已关闭当前游戏，准备通过邀请重新启动。", Theme.Muted);
            await PlayAsync(room, server);
        }

        private static string ParseInviteValue(string raw, string key)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            var text = raw.Trim().Trim('"');
            Uri uri;
            if (!Uri.TryCreate(text, UriKind.Absolute, out uri)) return "";
            if (!uri.Scheme.Equals("tba", StringComparison.OrdinalIgnoreCase)) return "";
            if (!uri.Host.Equals("join", StringComparison.OrdinalIgnoreCase)) return "";
            foreach (var part in uri.Query.TrimStart('?').Split('&'))
            {
                var kv = part.Split(new[] { '=' }, 2);
                if (kv.Length != 2 || !kv[0].Equals(key, StringComparison.OrdinalIgnoreCase)) continue;
                var value = Uri.UnescapeDataString(kv[1]).Trim();
                return IsSafeToken(value) ? value : "";
            }
            return "";
        }

        private static bool IsSafeToken(string value)
        {
            if (string.IsNullOrEmpty(value) || value.Length > 80) return false;
            foreach (var c in value)
            {
                if (!(char.IsLetterOrDigit(c) || c == '-' || c == '_')) return false;
            }
            return true;
        }

        private static bool HasUnsafeArgChars(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return true;
            foreach (var c in raw)
                if (c == '"' || c == ' ' || c == '\t' || c == '\r' || c == '\n') return true;
            return false;
        }

        private static bool IsSafeServerUrl(string raw)
        {
            if (HasUnsafeArgChars(raw)) return false;
            Uri uri;
            if (!Uri.TryCreate((raw ?? "").Trim(), UriKind.Absolute, out uri)) return false;
            if (uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase)) return true;
            if (!uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase)) return false;
            var host = uri.Host.ToLowerInvariant();
            return host == "localhost" || host == "127.0.0.1" || host == "::1";
        }

        private static bool IsSafeArg(string raw)
        {
            if (HasUnsafeArgChars(raw)) return false;
            Uri uri;
            if (!Uri.TryCreate(raw.Trim(), UriKind.Absolute, out uri)) return false;
            return uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) ||
                   uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase);
        }

        // ------------------------------------------------------------ 注册表

        private static string InviteCommand()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Classes\tba\shell\open\command"))
                    return key == null ? "" : Convert.ToString(key.GetValue("")) ?? "";
            }
            catch { return ""; }
        }

        private static bool HasUrlProtocol()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Classes\tba"))
                    return key != null && key.GetValue("URL Protocol") != null;
            }
            catch { return false; }
        }

        private static int InviteRegistrationState()
        {
            var command = InviteCommand();
            var exe = Application.ExecutablePath.Replace('/', '\\').ToLowerInvariant();
            var okCommand = command.ToLowerInvariant().Replace('/', '\\').Contains(exe);
            var okProto = HasUrlProtocol();
            return okCommand && okProto ? 2 : (okCommand || okProto ? 1 : 0);
        }

        private void RefreshInviteStatus(bool relayout)
        {
            var state = InviteRegistrationState();
            _inviteKeyPresent = state > 0;
            _inviteRegistered = state == 2;
            if (state == 2)
            {
                _inviteTopText = "邀请链接：已注册。";
                _inviteTopColor = Theme.Ok;
                _inviteStatusText = "tba:// 已注册";
                _inviteStatusColor = Theme.Ok;
            }
            else if (state == 1)
            {
                _inviteTopText = "邀请链接：注册不完整，请重新注册。";
                _inviteTopColor = Theme.Err;
                _inviteStatusText = "tba:// 注册不完整，请重新注册";
                _inviteStatusColor = Theme.Err;
            }
            else
            {
                _inviteTopText = "邀请链接：未注册；在“高级设置”里注册 tba://。";
                _inviteTopColor = Theme.Muted;
                _inviteStatusText = "tba:// 未注册";
                _inviteStatusColor = Theme.Muted;
            }
            if (relayout && IsHandleCreated) Relayout();
            else Invalidate();
        }

        private void RegisterInviteScheme()
        {
            try
            {
                using (var key = Registry.CurrentUser.CreateSubKey(@"Software\Classes\tba"))
                {
                    key.SetValue("", "URL:TBA 邀请链接");
                    key.SetValue("URL Protocol", "");
                    using (var cmd = key.CreateSubKey(@"shell\open\command"))
                        cmd.SetValue("", "\"" + Application.ExecutablePath + "\" \"%1\"");
                }
                RefreshInviteStatus(true);
                if (_inviteRegistered)
                {
                    Log("已注册 tba:// 邀请链接。", Theme.Ok);
                    SetStatus("tba:// 已注册。", Theme.Muted);
                }
                else
                {
                    Fail("注册 tba:// 失败或不完整，请检查注册表权限。");
                }
            }
            catch (Exception ex)
            {
                DebugLog("register uri: " + ex.Message);
                RefreshInviteStatus(true);
                Fail("注册失败，请检查当前用户注册表权限。");
            }
        }

        private void UnregisterInviteScheme()
        {
            try
            {
                Registry.CurrentUser.DeleteSubKeyTree(@"Software\Classes\tba", false);
                RefreshInviteStatus(true);
                Log("已删除 tba:// 注册。", Theme.Ok);
                SetStatus("已删除 tba:// 注册。", Theme.Muted);
            }
            catch (Exception ex)
            {
                DebugLog("unregister uri: " + ex.Message);
                RefreshInviteStatus(true);
                Fail("删除 tba:// 注册失败。");
            }
        }

        // ------------------------------------------------------------ 状态持久化

        private void SaveStateAfterPlay()
        {
            if (_plan == null) return;
            var servers = new List<object>();
            var old = Json.Arr(_state, "servers");
            if (old != null)
            {
                foreach (var o in old)
                {
                    var d = o as Dictionary<string, object>;
                    if (d != null) servers.Add(d);
                }
            }
            var existing = servers.OfType<Dictionary<string, object>>()
                .FirstOrDefault(d => Json.Str(d, "url") == _plan.Server);
            if (existing == null)
            {
                existing = new Dictionary<string, object>();
                servers.Add(existing);
            }
            existing["url"] = _plan.Server;
            existing["build"] = _plan.Build;
            existing["build_seq"] = _plan.BuildSeq;
            existing["updated_at"] = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalSeconds;
            _state["servers"] = servers.ToArray();
            if (_plan.Signed)
            {
                var current = Json.Str(_state, "security_min");
                if (_plan.SecurityMin != "" && (current == "" || string.CompareOrdinal(_plan.SecurityMin, current) > 0))
                    _state["security_min"] = _plan.SecurityMin;
                _state["revoked_builds"] = _plan.Revoked.ToArray();
            }
            try { Json.Save(StatePath, _state); }
            catch (Exception ex) { DebugLog("save state: " + ex.Message); }
        }

        private Dictionary<string, object> FindServer(string url)
        {
            var arr = Json.Arr(_state, "servers");
            if (arr == null) return null;
            foreach (var o in arr)
            {
                var d = o as Dictionary<string, object>;
                if (d != null && Json.Str(d, "url") == url) return d;
            }
            return null;
        }

        // ------------------------------------------------------------ 服务器数据

        private FileMeta ParseFile(Dictionary<string, object> d, bool hasUrls, string baseUrl)
        {
            var meta = ParseMetaOnly(d);
            if (meta == null) return null;
            if (hasUrls)
            {
                foreach (var u in Json.Strings(d, "urls"))
                {
                    var url = ResolveUrl(baseUrl, u);
                    if (url != "" && !meta.Urls.Contains(url)) meta.Urls.Add(url);
                }
                if (meta.Urls.Count == 0)
                {
                    var url = ResolveUrl(baseUrl, Json.Str(d, "url"));
                    if (url != "") meta.Urls.Add(url);
                }
            }
            else
            {
                var url = ResolveUrl(baseUrl, Json.Str(d, "url"));
                if (url != "") meta.Urls.Add(url);
            }
            return meta;
        }

        /// <summary>只解析 sha256/size，不保存任何 URL；用于本地 exe 校验。</summary>
        private static FileMeta ParseMetaOnly(Dictionary<string, object> d)
        {
            if (d == null) return null;
            var meta = new FileMeta
            {
                Sha256 = Json.Str(d, "sha256").Trim().ToLowerInvariant(),
                Size = Json.Long(d, "size")
            };
            if (meta.Sha256.Length != 64) return null;
            return meta;
        }

        private static string ResolveUrl(string baseUrl, string url)
        {
            var u = (url ?? "").Trim();
            if (u == "") return "";
            if (u.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                u.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return u;
            if ((baseUrl ?? "").Trim() == "") return "";
            return baseUrl.TrimEnd('/') + "/" + u.TrimStart('/');
        }

        private static string MaxBuild(IEnumerable<string> values)
        {
            var result = "";
            foreach (var value in values)
            {
                var s = (value ?? "").Trim();
                if (s != "" && (result == "" || string.CompareOrdinal(s, result) > 0)) result = s;
            }
            return result;
        }

        private async Task<Dictionary<string, object>> GetJsonAsync(string url)
        {
            try
            {
                using (var response = await _http.GetAsync(url))
                {
                    if (!response.IsSuccessStatusCode)
                    {
                        DebugLog("HTTP " + (int)response.StatusCode + ": " + url);
                        return null;
                    }
                    var text = await response.Content.ReadAsStringAsync();
                    return Json.ParseObject(text);
                }
            }
            catch (Exception ex)
            {
                DebugLog("request failed " + url + ": " + ex.Message);
                return null;
            }
        }

        private Dictionary<string, object> VerifyEnvelope(Dictionary<string, object> envelope)
        {
            if (_rsa == null || envelope == null) return null;
            try
            {
                var payload = Convert.FromBase64String(Json.Str(envelope, "payload"));
                var sig = Convert.FromBase64String(Json.Str(envelope, "sig"));
                if (!_rsa.VerifyData(payload, sig, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
                {
                    DebugLog("signature verify failed");
                    return null;
                }
                return Json.ParseObject(Encoding.UTF8.GetString(payload));
            }
            catch (Exception ex)
            {
                DebugLog("verify envelope: " + ex.Message);
                return null;
            }
        }

        private static string HashFile(string path)
        {
            try
            {
                using (var sha = SHA256.Create())
                using (var fs = File.OpenRead(path))
                {
                    var hash = sha.ComputeHash(fs);
                    var sb = new StringBuilder(hash.Length * 2);
                    foreach (var b in hash) sb.Append(b.ToString("x2"));
                    return sb.ToString();
                }
            }
            catch (Exception ex)
            {
                DebugLog("hash " + path + ": " + ex.Message);
                return "";
            }
        }

        private static string FormatSize(long n)
        {
            if (n < 0) return "—";
            if (n >= 1024L * 1024L) return (n / 1024.0 / 1024.0).ToString("0.0") + " MB";
            if (n >= 1024) return (n / 1024.0).ToString("0") + " KB";
            return n + " B";
        }

        // ------------------------------------------------------------ 失败处理

        private void Fail(string message)
        {
            if (_closing) return;
            _plan = null;
            _hasUpdate = false;
            SetBusy(false);
            SetProgress(false, 0, "");
            SetConnected(ConnState.Offline);
            SetStatus(message, Theme.Err);
            Log("✖ " + message, Theme.Err);
            DebugLog("FAIL: " + message);
            UpdatePlayEnabled();
        }
    }
}
