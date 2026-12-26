using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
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
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        // ------------------------------------------------------------ 设置

        private void LoadSettingsToUi()
        {
            _loading = true;
            try
            {
                var server = Json.Str(_settings, "server_url").Trim().TrimEnd('/');
                _serverUrl = server == "" ? DefaultServer : server;
                _centralBox.Text = Json.Str(_settings, "central_url").Trim().TrimEnd('/');
                _strict = Json.Bool(_settings, "strict", false) || !Json.Bool(_settings, "allow_custom", true);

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
                _settings["server_url"] = _serverUrl;
                _settings["central_url"] = _centralBox.Text.Trim().TrimEnd('/');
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
            _exeCachePath = "";
            ApplyUpdateState(false);
            SetConnected(ConnState.Offline);
            SetStatus("设置已改变，请重新检查更新。", Theme.Muted);
            Log("设置已改变，请重新检查更新。", Theme.Muted);
        }

        // ------------------------------------------------------------ 证书

        private void LoadCert()
        {
            const string embeddedName = "TBA_release.cer";

            // 发布版的权威信任根：优先使用 exe 内嵌的 production 公钥证书。
            // 只有内嵌资源不存在时才回退到外部文件；外部文件绝不能覆盖内置证书。
            try
            {
                using (var embedded = Assembly.GetExecutingAssembly().GetManifestResourceStream(embeddedName))
                {
                    if (embedded != null)
                    {
                        using (var ms = new MemoryStream())
                        {
                            embedded.CopyTo(ms);
                            _cert = new X509Certificate2(ms.ToArray());
                        }
                        _rsa = _cert.GetRSAPublicKey();
                        if (_rsa == null)
                        {
                            _certText = "安全检查文件不可用，无法验证官方版本。";
                            _certColor = Theme.Err;
                        }
                        else
                        {
                            _certText = "安全检查文件已加载（内置）。";
                            _certColor = Theme.Ok;
                        }
                        return;
                    }
                }
            }
            catch (Exception ex)
            {
                // 内嵌资源存在但损坏/无法读取时，同样不回退到外部证书（避免降级信任根）。
                DebugLog("load embedded cert: " + ex.Message);
                _certText = "安全检查文件不可用，无法验证官方版本。";
                _certColor = Theme.Err;
                return;
            }

            // 开发构建/旧包兜底：仅当没有内嵌证书时才读取同目录外部文件。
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

        // ------------------------------------------------------------ installed engine metadata

        private static EngineInstallInfo ReadInstallInfo()
        {
            try
            {
                var d = Json.LoadObject(EngineInstallPath);
                if (d == null) return null;
                return new EngineInstallInfo
                {
                    Build = Json.Str(d, "build").Trim(),
                    Engine = Json.Str(d, "engine").Trim(),
                    BuildSeq = Json.Long(d, "build_seq"),
                    ExeSha256 = Json.Str(d, "exe_sha256").Trim().ToLowerInvariant(),
                    PckSha256 = Json.Str(d, "pck_sha256").Trim().ToLowerInvariant(),
                    ExeSize = Json.Long(d, "exe_size"),
                    PckSize = Json.Long(d, "pck_size"),
                    EngineId = Json.Str(d, "engine_id").Trim(),
                    EngineSeq = Json.Long(d, "engine_seq")
                };
            }
            catch { return null; }
        }

        private static void SaveInstallInfo(EngineInstallInfo info)
        {
            WriteInstallInfoAt(EngineDir, info);
        }

        private static void WriteInstallInfoAt(string dir, EngineInstallInfo info)
        {
            var d = new Dictionary<string, object>
            {
                { "build", info.Build ?? "" },
                { "build_seq", info.BuildSeq },
                { "engine", info.Engine ?? "" },
                { "exe_sha256", info.ExeSha256 ?? "" },
                { "pck_sha256", info.PckSha256 ?? "" },
                { "exe_size", info.ExeSize },
                { "pck_size", info.PckSize },
                { "engine_id", info.EngineId ?? "" },
                { "engine_seq", info.EngineSeq }
            };
            Json.Save(Path.Combine(dir, "install.json"), d);
            try { File.WriteAllText(Path.Combine(dir, "engine.txt"), info.Engine ?? "", Utf8NoBom); } catch { }
        }

        private static EngineInstallInfo ReadVersionInfo(string build)
        {
            try
            {
                var d = Json.LoadObject(VersionInfoPath(build));
                if (d == null) return null;
                return new EngineInstallInfo
                {
                    Build = build,
                    Engine = Json.Str(d, "engine").Trim(),
                    BuildSeq = Json.Long(d, "build_seq"),
                    ExeSha256 = Json.Str(d, "exe_sha256").Trim().ToLowerInvariant(),
                    PckSha256 = Json.Str(d, "pck_sha256").Trim().ToLowerInvariant(),
                    ExeSize = Json.Long(d, "exe_size"),
                    PckSize = Json.Long(d, "pck_size"),
                    EngineId = Json.Str(d, "engine_id").Trim(),
                    EngineSeq = Json.Long(d, "engine_seq")
                };
            }
            catch { return null; }
        }

        private static void SaveVersionInfo(EngineInstallInfo info)
        {
            try
            {
                var d = new Dictionary<string, object>
                {
                    { "build", info.Build ?? "" },
                    { "build_seq", info.BuildSeq },
                    { "engine", info.Engine ?? "" },
                    { "exe_sha256", info.ExeSha256 ?? "" },
                    { "pck_sha256", info.PckSha256 ?? "" },
                    { "exe_size", info.ExeSize },
                    { "pck_size", info.PckSize },
                    { "engine_id", info.EngineId ?? "" },
                    { "engine_seq", info.EngineSeq }
                };
                Json.Save(VersionInfoPath(info.Build), d);
            }
            catch (Exception ex) { DebugLog("save version info: " + ex.Message); }
        }

        private static string VersionInfoPath(string build)
        {
            return string.IsNullOrEmpty(build) ? "" : Path.Combine(VersionsDir, build + ".json");
        }

        private static bool IsManagedEngineFile(string name)
        {
            if (name.Equals("version.txt", StringComparison.OrdinalIgnoreCase)) return true;
            if (name.Equals("install.json", StringComparison.OrdinalIgnoreCase)) return true;
            if (name.Equals("engine.txt", StringComparison.OrdinalIgnoreCase)) return true;
            if (name.StartsWith(GamePrefix, StringComparison.OrdinalIgnoreCase) &&
                (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
                 name.EndsWith(".pck", StringComparison.OrdinalIgnoreCase))) return true;
            return false;
        }

        private static void CopyDirectoryContents(string src, string dst)
        {
            Directory.CreateDirectory(dst);
            foreach (var f in Directory.GetFiles(src))
            {
                if (IsManagedEngineFile(Path.GetFileName(f))) continue;
                File.Copy(f, Path.Combine(dst, Path.GetFileName(f)), true);
            }
            foreach (var d in Directory.GetDirectories(src))
            {
                var name = Path.GetFileName(d);
                CopyDirectoryContents(d, Path.Combine(dst, name));
            }
        }

        /// <summary>
        /// 下载/校验完 exe+pck 后，在游戏未运行时用 engine 目录整目录替换，避免半套文件。
        /// 仅 engine 或仅 PCK 更新时，未变化的那个组件直接复用 engine/ 里的现有文件。
        /// </summary>
        private bool InstallEngineBuild(string build, string engine, long seq, string exeSource, string pckSource,
            string exeSha, string pckSha, string engineId, long engineSeq, out string error)
        {
            error = "";
            if (IsGameRunning())
            {
                error = "游戏正在运行，请先关闭游戏再更新。";
                return false;
            }
            if (string.IsNullOrEmpty(build) || string.IsNullOrEmpty(engine) ||
                !File.Exists(exeSource) || !File.Exists(pckSource))
            {
                error = "更新文件不完整，请重试。";
                return false;
            }
            string stage = Path.Combine(AppDir, "engine.stage." + Guid.NewGuid().ToString("N"));
            string backup = Path.Combine(AppDir, "engine.backup." + Guid.NewGuid().ToString("N"));
            var exeSize = new FileInfo(exeSource).Length;
            var pckSize = new FileInfo(pckSource).Length;
            try
            {
                // 保留旧版本 exe，供“版本管理”切换回去。
                var oldBuild = ReadActiveBuild();
                if (oldBuild != "" && File.Exists(EngineExePath) &&
                    !File.Exists(Path.Combine(VersionsDir, oldBuild + ".exe")))
                {
                    try { File.Copy(EngineExePath, Path.Combine(VersionsDir, oldBuild + ".exe"), false); }
                    catch (Exception ex) { DebugLog("preserve old exe: " + ex.Message); }
                }
                var oldInst = ReadInstallInfo();
                if (oldBuild != "" && oldInst != null && ReadVersionInfo(oldBuild) == null)
                    SaveVersionInfo(oldInst);

                Directory.CreateDirectory(stage);
                if (Directory.Exists(EngineDir))
                    CopyDirectoryContents(EngineDir, stage);
                File.Copy(exeSource, Path.Combine(stage, GamePrefix + engine + ".exe"), true);
                File.Copy(pckSource, Path.Combine(stage, GamePrefix + engine + ".pck"), true);
                File.WriteAllText(Path.Combine(stage, "version.txt"), build, Utf8NoBom);
                var info = new EngineInstallInfo
                {
                    Build = build,
                    Engine = engine,
                    BuildSeq = seq,
                    ExeSha256 = exeSha,
                    PckSha256 = pckSha,
                    ExeSize = exeSize,
                    PckSize = pckSize,
                    EngineId = engineId ?? "",
                    EngineSeq = engineSeq
                };
                WriteInstallInfoAt(stage, info);

                try
                {
                    Directory.CreateDirectory(VersionsDir);
                    var verExe = Path.Combine(VersionsDir, build + ".exe");
                    if (!string.Equals(Path.GetFullPath(exeSource), Path.GetFullPath(verExe), StringComparison.OrdinalIgnoreCase))
                        File.Copy(exeSource, verExe, true);
                    // 确保 versions/<build>.pck 存在：PCK 更新时它通常已在 versions/；
                    // 仅 engine 更新（PCK build 不变）时 engine/ 里的当前 PCK 就是目标 PCK。
                    var verPck = Path.Combine(VersionsDir, build + ".pck");
                    if (!string.Equals(Path.GetFullPath(pckSource), Path.GetFullPath(verPck), StringComparison.OrdinalIgnoreCase) &&
                        !(File.Exists(verPck) && new FileInfo(verPck).Length == pckSize && HashFile(verPck) == pckSha))
                    {
                        File.Copy(pckSource, verPck, true);
                    }
                    SaveVersionInfo(info);
                }
                catch (Exception ex) { DebugLog("save version exe: " + ex.Message); }

                var hadOld = Directory.Exists(EngineDir);
                if (hadOld) Directory.Move(EngineDir, backup);
                try
                {
                    Directory.Move(stage, EngineDir);
                }
                catch
                {
                    if (hadOld && Directory.Exists(backup) && !Directory.Exists(EngineDir))
                    {
                        try { Directory.Move(backup, EngineDir); } catch { }
                    }
                    throw;
                }
                if (hadOld)
                {
                    try { Directory.Delete(backup, true); }
                    catch (Exception ex) { DebugLog("delete engine backup: " + ex.Message); }
                }
                _engineName = engine;
                _exeCachePath = "";
                _localHashes.Clear();
                // 当前已安装 build 的期望值（来自刚校验过的下载文件/清单）。
                _signedExeMeta = IsSha256Hex(exeSha)
                    ? new FileMeta { Sha256 = exeSha.ToLowerInvariant(), Size = exeSize } : null;
                _signedPckMeta = IsSha256Hex(pckSha)
                    ? new FileMeta { Sha256 = pckSha.ToLowerInvariant(), Size = pckSize } : null;
                return true;
            }
            catch (Exception ex)
            {
                error = "切换游戏文件失败，请检查启动器目录权限或关闭游戏。";
                DebugLog("install engine: " + ex);
                try { if (Directory.Exists(stage)) Directory.Delete(stage, true); } catch { }
                return false;
            }
        }

        private void LoadEngineIdentity()
        {
            try
            {
                var inst = ReadInstallInfo();
                if (inst != null && inst.Engine != "") { _engineName = inst.Engine; return; }
                if (File.Exists(EngineNamePath))
                {
                    var n = File.ReadAllText(EngineNamePath, Encoding.UTF8).Trim();
                    if (n != "") { _engineName = n; return; }
                }
                if (Directory.Exists(EngineDir))
                {
                    foreach (var f in Directory.GetFiles(EngineDir, GamePrefix + "*.exe"))
                    {
                        var name = Path.GetFileNameWithoutExtension(f);
                        var n = name.Substring(GamePrefix.Length);
                        if (n != "") { _engineName = n; return; }
                    }
                }
            }
            catch { }
            _engineName = "";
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
                // 上次切换若在两次 rename 之间崩溃，优先恢复备份目录。
                if (!Directory.Exists(EngineDir) && Directory.Exists(AppDir))
                {
                    var backups = Directory.GetDirectories(AppDir, "engine.backup.*");
                    if (backups.Length > 0)
                    {
                        Array.Sort(backups, (a, b) => Directory.GetLastWriteTimeUtc(b).CompareTo(Directory.GetLastWriteTimeUtc(a)));
                        try { Directory.Move(backups[0], EngineDir); DebugLog("recovered engine backup " + backups[0]); }
                        catch (Exception ex) { DebugLog("recover engine backup: " + ex.Message); }
                    }
                }
                Directory.CreateDirectory(EngineDir);
                Directory.CreateDirectory(VersionsDir);

                // 老包可能只有根目录的 TBA_demo_komeijiv_<engine>.exe；从文件名识别 engine。
                if (!File.Exists(EngineExePath))
                {
                    foreach (var f in Directory.GetFiles(AppDir, GamePrefix + "*.exe"))
                    {
                        var n = Path.GetFileNameWithoutExtension(f);
                        if (n.StartsWith(GamePrefix, StringComparison.OrdinalIgnoreCase))
                        {
                            _engineName = n.Substring(GamePrefix.Length);
                            break;
                        }
                    }
                }

                string migratedExe = null;
                if (!File.Exists(EngineExePath))
                {
                    var candidates = new[]
                    {
                        Path.Combine(AppDir, GamePrefix + _engineName + ".exe")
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

                var sidecar = Path.Combine(AppDir, GamePrefix + _engineName + ".pck");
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
                var rootExe = Path.Combine(AppDir, GamePrefix + _engineName + ".exe");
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
                EnsureInstalledMetadata();
                DebugLog("migrate done");
            }
            catch (Exception ex)
            {
                DebugLog("migrate error: " + ex);
            }
        }

        private long LocalHighWaterSeq()
        {
            long seq = Json.Long(_state, "build_seq");
            var arr = Json.Arr(_state, "servers");
            if (arr != null)
            {
                foreach (var o in arr)
                {
                    var d = o as Dictionary<string, object>;
                    if (d != null)
                    {
                        var s = Json.Long(d, "build_seq");
                        if (s > seq) seq = s;
                    }
                }
            }
            return seq;
        }

        private static bool IsSha256Hex(string value)
        {
            if (string.IsNullOrEmpty(value) || value.Length != 64) return false;
            foreach (var c in value)
            {
                var hex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
                if (!hex) return false;
            }
            return true;
        }

        private void EnsureInstalledMetadata()
        {
            try
            {
                if (!File.Exists(EngineExePath) || !File.Exists(EnginePckPath)) return;
                var old = ReadInstallInfo();
                var exeOk = old != null && IsSha256Hex(old.ExeSha256) && old.ExeSize > 0;
                var pckOk = old != null && IsSha256Hex(old.PckSha256) && old.PckSize > 0;
                // 安装时写下的期望值（exe 和 PCK 都齐全）是校验依据，绝不能用当前
                // （可能已被截断/损坏）的文件重算覆盖。文件与期望不符时留给启动前校验
                // 报错，提示检查更新或切换版本。
                if (exeOk && pckOk) return;

                var build = old != null && old.Build != "" ? old.Build : ReadActiveBuild();
                if (build == "")
                {
                    build = InferActiveBuild();
                    if (build == "") build = "legacy";
                    WriteActiveBuild(build);
                }
                var exeInfo = new FileInfo(EngineExePath);
                var pckInfo = new FileInfo(EnginePckPath);
                var info = old ?? new EngineInstallInfo
                {
                    Build = build,
                    Engine = _engineName,
                    BuildSeq = LocalHighWaterSeq()
                };
                if (info.Engine == "") info.Engine = _engineName;
                if (info.Build == "") info.Build = build;

                // 只有缺失/不完整的旧字段才用当前文件建立基线（TOFU，非签名校验）。
                if (!exeOk)
                {
                    var exeSha = HashFile(EngineExePath);
                    if (!IsSha256Hex(exeSha)) { DebugLog("install metadata baseline exe failed: hash error"); return; }
                    info.ExeSha256 = exeSha;
                    info.ExeSize = exeInfo.Length;
                    DebugLog("install metadata baseline（TOFU），非签名校验：exe sha256=" + exeSha +
                             " size=" + info.ExeSize + " build=" + info.Build);
                }
                if (!pckOk)
                {
                    var pckSha = HashFile(EnginePckPath);
                    if (!IsSha256Hex(pckSha)) { DebugLog("install metadata baseline pck failed: hash error"); return; }
                    info.PckSha256 = pckSha;
                    info.PckSize = pckInfo.Length;
                    DebugLog("install metadata baseline（TOFU），非签名校验：pck sha256=" + pckSha +
                             " size=" + info.PckSize + " build=" + info.Build);
                }
                SaveInstallInfo(info);
            }
            catch (Exception ex) { DebugLog("install metadata: " + ex.Message); }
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
                var info = ReadVersionInfo(build);
                var engine = info != null && info.Engine != "" ? info.Engine : _engineName;
                var verExe = Path.Combine(VersionsDir, build + ".exe");
                string exeSource = null;
                if (File.Exists(verExe)) exeSource = verExe;
                else if (engine == _engineName && File.Exists(EngineExePath)) exeSource = EngineExePath;
                if (exeSource == null)
                {
                    Fail("缺少该版本的游戏程序，请重新下载完整分发包。");
                    return;
                }
                var exeSha = info != null && info.ExeSha256.Length == 64 ? info.ExeSha256 : HashFile(exeSource);
                var pckSha = info != null && info.PckSha256.Length == 64 ? info.PckSha256 : HashFile(entry.Path);
                var expectedExeSize = info != null && info.ExeSize > 0 ? info.ExeSize : new FileInfo(exeSource).Length;
                var expectedPckSize = info != null && info.PckSize > 0 ? info.PckSize
                    : (entry.Size > 0 ? entry.Size : new FileInfo(entry.Path).Length);
                var seq = info == null ? 0 : info.BuildSeq;
                var engineId = info == null ? "" : info.EngineId;
                var engineSeq = info == null ? 0 : info.EngineSeq;
                string error;
                if (!InstallEngineBuild(build, engine, seq, exeSource, entry.Path, exeSha, pckSha,
                        engineId, engineSeq, out error))
                {
                    Fail(error);
                    return;
                }
                if (info == null || info.ExeSha256.Length != 64)
                {
                    info = new EngineInstallInfo
                    {
                        Build = build, Engine = engine, BuildSeq = seq,
                        ExeSha256 = exeSha, PckSha256 = pckSha,
                        ExeSize = new FileInfo(exeSource).Length, PckSize = new FileInfo(entry.Path).Length,
                        EngineId = engineId, EngineSeq = engineSeq
                    };
                    SaveVersionInfo(info);
                }
                _signedExeMeta = IsSha256Hex(exeSha)
                    ? new FileMeta { Sha256 = exeSha.ToLowerInvariant(), Size = expectedExeSize }
                    : null;
                _signedPckMeta = IsSha256Hex(pckSha)
                    ? new FileMeta { Sha256 = pckSha.ToLowerInvariant(), Size = expectedPckSize }
                    : null;
                _exeCachePath = "";
                _localHashes.Clear();
                WriteActiveBuild(build);
                RefreshCurrentVersion();
                ApplyUpdateState(ComputeNeedsUpdate());
                RefreshVersions();
                LayoutVersionOverlay();
                BuildHits();
                SetStatus("已切换当前版本：" + build, Theme.Ok);
                Log("已切换当前版本：" + build, Theme.Ok);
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

        private bool IsLauncherUpdateNeeded(FileMeta launcher)
        {
            if (launcher == null) return false;
            var current = HashFile(LauncherPath);
            return current.Length != 64 || !string.Equals(current, launcher.Sha256, StringComparison.OrdinalIgnoreCase);
        }

        private sealed class LocalHashEntry
        {
            public long Size;
            public long MtimeUtcTicks;
            public string Sha = "";
        }

        private readonly Dictionary<string, LocalHashEntry> _localHashes =
            new Dictionary<string, LocalHashEntry>(StringComparer.OrdinalIgnoreCase);

        /// <summary>本地文件 SHA-256；同一会话内按 路径+大小+mtime 缓存，避免重复读取大文件。</summary>
        private string LocalHash(string path, long size, long mtimeTicks)
        {
            LocalHashEntry entry;
            if (_localHashes.TryGetValue(path, out entry) && entry.Size == size &&
                entry.MtimeUtcTicks == mtimeTicks && entry.Sha.Length == 64)
                return entry.Sha;
            var sha = HashFile(path);
            if (sha.Length == 64)
                _localHashes[path] = new LocalHashEntry { Size = size, MtimeUtcTicks = mtimeTicks, Sha = sha };
            return sha;
        }

        private bool TryLocalFileMeta(string path, out long size, out string sha)
        {
            size = 0;
            sha = "";
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
                var info = new FileInfo(path);
                size = info.Length;
                sha = LocalHash(path, size, info.LastWriteTimeUtc.Ticks);
                return sha.Length == 64;
            }
            catch { return false; }
        }

        /// <summary>拆成启动器 / 游戏程序 exe / 游戏数据 PCK 三个组件分别判定是否需要更新。</summary>
        private bool ComputeNeedsUpdate()
        {
            if (_plan == null) return false;
            var plan = _plan;
            var inst = ReadInstallInfo();

            long exeSize;
            string exeSha;
            var exeExists = TryLocalFileMeta(EngineExePath, out exeSize, out exeSha);
            plan.NeedsEngineUpdate = UpdateLogic.NeedsEngineUpdate(plan, inst, exeExists, exeSize, exeSha);

            long pckSize;
            string pckSha;
            var pckExists = TryLocalFileMeta(EnginePckPath, out pckSize, out pckSha);
            plan.NeedsPckUpdate = UpdateLogic.NeedsPckUpdate(plan, inst, pckExists, pckSize, pckSha);

            // NeedsGameUpdate 保留为兼容字段/旧文案：任一游戏组件需要更新即为 true。
            plan.NeedsGameUpdate = plan.NeedsEngineUpdate || plan.NeedsPckUpdate;
            plan.NeedsLauncherUpdate = IsLauncherUpdateNeeded(plan.Launcher);
            return plan.NeedsGameUpdate || plan.NeedsLauncherUpdate;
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
                var central = _centralBox.Text.Trim().TrimEnd('/');
                if (central == "") central = DefaultCentral;
                DebugLog("hub latest " + central + "/api/v1/client/pck/latest");
                var hub = await HubReleaseClient.FetchAsync(_http, central, _rsa, DebugLog);
                if (!hub.Ok)
                {
                    Fail(hub.Error);
                    return false;
                }
                var rel = hub.Release;
                var policy = hub.Policy;

                var installed = ReadInstallInfo();
                // PCK 安全策略 + 启动器/游戏 exe 的分组件撤销与防降级判定（纯逻辑，便于测试）。
                var guardInput = new ReleaseGuardInput
                {
                    Release = rel,
                    Policy = policy,
                    LocalBuildHighWater = LocalHighWaterSeq(),
                    LocalLauncherSeq = Json.Long(_state, "launcher_seq"),
                    LocalEngineSeq = Json.Long(_state, "engine_seq"),
                    LocalSecurityMin = Json.Str(_state, "security_min").Trim(),
                    Installed = installed
                };
                guardInput.StateRevokedBuilds.AddRange(Json.Strings(_state, "revoked_builds"));
                guardInput.StateRevokedLaunchers.AddRange(Json.Strings(_state, "revoked_launchers"));
                guardInput.StateRevokedEngines.AddRange(Json.Strings(_state, "revoked_engines"));
                var guard = UpdateLogic.EvaluateRelease(guardInput);
                if (!guard.Ok)
                {
                    Fail(guard.Error);
                    return false;
                }

                var plan = new LauncherPlan
                {
                    Server = _serverUrl,
                    Build = rel.Build,
                    Engine = rel.Engine,
                    Signed = true,
                    SecurityMin = guard.SecurityMin,
                    BuildSeq = rel.BuildSeq,
                    Pck = rel.Pck,
                    Exe = rel.Exe,
                    Launcher = rel.Launcher,
                    PublishedAt = rel.PublishedAt,
                    LauncherVersion = rel.LauncherVersion,
                    LauncherSeq = rel.LauncherSeq,
                    EngineId = rel.EngineId,
                    EngineSeq = rel.EngineSeq
                };
                plan.Patches.AddRange(rel.Patches);
                plan.Revoked.AddRange(guard.RevokedBuilds);
                plan.RevokedLaunchers.AddRange(guard.RevokedLaunchers);
                plan.RevokedEngines.AddRange(guard.RevokedEngines);
                _plan = plan;
                _serverBuild = rel.Build;
                _signed = true;

                // 高水位与撤销列表只增不减：保存失败就 fail-closed。
                _state["build_seq"] = guard.BuildSeqHighWater;
                _state["security_min"] = guard.SecurityMin;
                _state["revoked_builds"] = guard.RevokedBuilds.ToArray();
                _state["revoked_launchers"] = guard.RevokedLaunchers.ToArray();
                _state["revoked_engines"] = guard.RevokedEngines.ToArray();
                _state["launcher_seq"] = guard.LauncherSeqHighWater;
                _state["engine_seq"] = guard.EngineSeqHighWater;
                try { Json.Save(StatePath, _state); }
                catch (Exception ex)
                {
                    DebugLog("save high water: " + ex.Message);
                    Fail("无法保存安全高水位，已停止更新。请检查启动器目录权限。");
                    return false;
                }

                _hasUpdate = await Task.Run(() => ComputeNeedsUpdate());
                ApplyUpdateState(_hasUpdate);
                SetConnected(ConnState.Online);
                if (_hasUpdate)
                {
                    var parts = new List<string>();
                    if (plan.NeedsLauncherUpdate)
                        parts.Add("启动器" + (plan.LauncherVersion != "" ? " " + plan.LauncherVersion : ""));
                    if (plan.NeedsEngineUpdate) parts.Add("游戏程序 exe");
                    if (plan.NeedsPckUpdate) parts.Add("游戏数据 PCK");
                    SetStatus("发现更新（" + string.Join("、", parts) + "），点“下载更新”。", Theme.Accent);
                    Log("发现更新：" + rel.Build + "（" + string.Join("、", parts) + "）", Theme.Accent);
                }
                else
                {
                    SetStatus("当前已是最新版本：" + rel.Build, Theme.Ok);
                    Log("安全检查通过，当前已是最新版本。", Theme.Ok);
                }
                DebugLog("ready hub build=" + rel.Build + " seq=" + rel.BuildSeq + " engine=" + rel.Engine +
                          " patches=" + rel.Patches.Count +
                          " engine_id=" + rel.EngineId + " engine_seq=" + rel.EngineSeq +
                          " launcher_version=" + rel.LauncherVersion + " launcher_seq=" + rel.LauncherSeq +
                          " engine_update=" + plan.NeedsEngineUpdate + " pck_update=" + plan.NeedsPckUpdate +
                          " game_update=" + plan.NeedsGameUpdate + " launcher_update=" + plan.NeedsLauncherUpdate);
                _ = RefreshNewsAsync(false);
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
            if (IsGameRunning())
            {
                Fail("游戏正在运行，请先关闭游戏再更新。");
                return;
            }
            SetBusy(true);
            SetStatus("下载更新…", Theme.Accent);
            try
            {
                // 进入下载前重新判定一次，避免使用过期的组件标记。
                _hasUpdate = await Task.Run(() => ComputeNeedsUpdate());
                ApplyUpdateState(_hasUpdate);
                var plan = _plan;
                if (plan == null) return;
                if (!plan.NeedsLauncherUpdate && !plan.NeedsEngineUpdate && !plan.NeedsPckUpdate)
                {
                    SetStatus("当前已是最新版本：" + plan.Build, Theme.Ok);
                    Log("当前已是最新版本，无需更新。", Theme.Muted);
                    return;
                }
                var build = plan.Build;
                var updatedParts = new List<string>();
                string launcherStaged = null;

                // 1. 启动器：暂存下载并校验；统一在最后启动自更新 helper（保持原行为）。
                if (plan.NeedsLauncherUpdate && plan.Launcher != null)
                {
                    try
                    {
                        var updateDir = SelfUpdate.UpdateDir(AppDir);
                        Directory.CreateDirectory(updateDir);
                        var probe = Path.Combine(updateDir, ".write-test");
                        File.WriteAllText(probe, "ok");
                        File.Delete(probe);
                    }
                    catch (Exception ex)
                    {
                        DebugLog("update dir not writable: " + ex.Message);
                        Fail("启动器目录不可写，无法安装启动器更新。请检查目录权限或以可写位置运行。");
                        return;
                    }
                    launcherStaged = SelfUpdate.StagedPath(AppDir, plan.Launcher.Sha256);
                    var launcherLabel = plan.LauncherVersion != "" ? "（" + plan.LauncherVersion + "）" : "";
                    Log("正在下载启动器更新" + launcherLabel + " …", Theme.Muted);
                    var lr = await EnsureFileAsync("启动器", plan.Launcher, launcherStaged);
                    if (lr == null)
                    {
                        Fail(string.IsNullOrEmpty(_lastDownloadError)
                            ? "启动器更新下载失败，请检查网络和启动器目录权限。"
                            : "启动器更新失败：" + _lastDownloadError);
                        return;
                    }
                    if (new FileInfo(launcherStaged).Length != plan.Launcher.Size ||
                        !string.Equals(HashFile(launcherStaged), plan.Launcher.Sha256, StringComparison.OrdinalIgnoreCase))
                    {
                        Fail("启动器更新包校验失败，已停止安装。");
                        return;
                    }
                    updatedParts.Add("启动器" + launcherLabel);
                }

                // 2. 游戏程序 exe（engine）与 3. 游戏数据 PCK：按组件分别获取。
                string exeSource = null;
                string pckSource = null;
                if (plan.NeedsEngineUpdate)
                {
                    var exeDest = Path.Combine(VersionsDir, build + ".exe");
                    Log("正在下载游戏程序 exe（engine " + plan.Engine + "）…", Theme.Muted);
                    var exe = await EnsureFileAsync("游戏程序 exe", plan.Exe, exeDest);
                    if (exe == null)
                    {
                        Fail(string.IsNullOrEmpty(_lastDownloadError)
                            ? "游戏程序 exe 下载失败，请检查网络后重试。"
                            : "游戏程序 exe 下载失败：" + _lastDownloadError);
                        return;
                    }
                    if (!await FileMatchesAsync(exe, plan.Exe))
                    {
                        Fail("下载后的游戏程序 exe 校验失败，未切换 engine/。");
                        return;
                    }
                    exeSource = exe;
                    updatedParts.Add("游戏程序 exe");
                }
                if (plan.NeedsPckUpdate)
                {
                    var pckDest = Path.Combine(VersionsDir, build + ".pck");
                    pckSource = await AcquirePckAsync(plan, pckDest);
                    if (pckSource == null)
                    {
                        Fail(string.IsNullOrEmpty(_lastDownloadError)
                            ? "游戏数据 PCK 下载失败，请检查网络后重试。"
                            : "游戏数据 PCK 更新失败：" + _lastDownloadError);
                        return;
                    }
                    updatedParts.Add(_lastPckIncremental ? "游戏数据 PCK（增量）" : "游戏数据 PCK");
                }

                if (plan.NeedsEngineUpdate || plan.NeedsPckUpdate)
                {
                    var inst = ReadInstallInfo();
                    // 未变化的组件直接复用 engine/ 里的现有文件（仅更新另一组件）。
                    if (exeSource == null)
                    {
                        exeSource = EngineExePath;
                        if (!await FileMatchesAsync(exeSource, plan.Exe))
                        {
                            Fail("本地游戏程序 exe 与清单不一致，请重新检查更新。");
                            return;
                        }
                    }
                    if (pckSource == null)
                    {
                        pckSource = EnginePckPath;
                        if (!await FileMatchesAsync(pckSource, plan.Pck))
                        {
                            Fail("本地游戏数据 PCK 与清单不一致，请重新检查更新。");
                            return;
                        }
                    }

                    // engine_id/engine_seq：exe 变了以清单为准；exe 未变则清单缺省时保留旧值。
                    var engineChanged = inst == null || !string.Equals(inst.Engine, plan.Engine, StringComparison.Ordinal);
                    string newEngineId;
                    long newEngineSeq;
                    if (plan.NeedsEngineUpdate || engineChanged)
                    {
                        newEngineId = plan.EngineId;
                        newEngineSeq = plan.EngineSeq;
                    }
                    else
                    {
                        newEngineId = plan.EngineId != "" ? plan.EngineId : inst.EngineId;
                        newEngineSeq = plan.EngineSeq > 0 ? plan.EngineSeq : inst.EngineSeq;
                    }
                    string error;
                    if (!InstallEngineBuild(build, plan.Engine, plan.BuildSeq, exeSource, pckSource,
                            plan.Exe.Sha256, plan.Pck.Sha256, newEngineId, newEngineSeq, out error))
                    {
                        Fail(error);
                        return;
                    }
                    _signedExeMeta = plan.Exe;
                    _signedPckMeta = plan.Pck;
                    _exeCachePath = "";
                    _localHashes.Clear();
                    _activeBuild = build;
                    _serverBuild = build;
                    Log("已切换游戏文件：" + build + "（engine " + plan.Engine +
                        (newEngineId != "" ? "，engine_id " + newEngineId : "") +
                        (newEngineSeq > 0 ? "，engine_seq " + newEngineSeq : "") + "）", Theme.Ok);
                    RefreshCurrentVersion();
                }

                _hasUpdate = await Task.Run(() => ComputeNeedsUpdate());
                ApplyUpdateState(_hasUpdate);

                if (plan.NeedsLauncherUpdate && launcherStaged != null)
                {
                    if (IsGameRunning())
                    {
                        Fail("游戏正在运行，已取消启动器更新。");
                        return;
                    }
                    string err;
                    if (!SelfUpdate.TryStart(AppDir, LauncherPath, launcherStaged,
                            plan.Launcher.Sha256, Process.GetCurrentProcess().Id, out err))
                    {
                        Fail(err);
                        return;
                    }
                    SetStatus("启动器已更新，正在重启…", Theme.Ok);
                    Log("启动器已更新，正在重启…", Theme.Ok);
                    DebugLog("self-update helper started");
                    BeginInvoke(new Action(() => Close()));
                    return;
                }

                var doneParts = updatedParts.Count > 0 ? "（" + string.Join("、", updatedParts) + "）" : "";
                SetStatus("更新完成：" + build + doneParts, Theme.Ok);
                Log("更新完成：" + build + doneParts, Theme.Ok);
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
                if (!_closing)
                {
                    RefreshCurrentVersion();
                    UpdatePlayEnabled();
                }
            }
        }

        // ------------------------------------------------------------ 三通道文件获取与增量应用

        private static async Task<bool> FileMatchesAsync(string path, FileMeta meta)
        {
            if (meta == null || string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
            try
            {
                if (meta.Size > 0 && new FileInfo(path).Length != meta.Size) return false;
                var sha = await Task.Run(() => HashFile(path));
                return sha.Length == 64 &&
                       string.Equals(sha, meta.Sha256, StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        /// <summary>
        /// 获取目标 PCK：目标已存在且校验通过则直接使用；否则优先匹配当前有效 PCK 的
        /// tba-delta-v1 增量补丁（匹配 from_size/from_sha256），应用失败/不支持/无匹配时
        /// 回退下载完整 PCK。成功后 _lastPckIncremental 标记是否走了增量。
        /// </summary>
        private async Task<string> AcquirePckAsync(LauncherPlan plan, string pckDest)
        {
            _lastPckIncremental = false;
            var meta = plan.Pck;

            // 目标 PCK 已存在且哈希/大小正确：直接使用，不重复下载或应用补丁。
            if (File.Exists(pckDest))
            {
                SetStatus("校验已有游戏数据 PCK…", Theme.Accent);
                if (await FileMatchesAsync(pckDest, meta))
                {
                    DebugLog("pck exists: " + pckDest);
                    Log("游戏数据 PCK 已存在且校验通过。", Theme.Muted);
                    return pckDest;
                }
                Log("已有游戏数据 PCK 哈希不匹配，重新获取。", Theme.Accent);
                try { File.Delete(pckDest); } catch { }
            }

            // 当前有效 PCK：engine/ 下当前 engine 的 pck（用于匹配增量补丁的来源）。
            var currentPck = EnginePckPath;
            long currentSize = 0;
            string currentSha = "";
            var hasCurrent = File.Exists(currentPck) && TryLocalFileMeta(currentPck, out currentSize, out currentSha);
            if (hasCurrent)
            {
                // 当前 PCK 已与目标 PCK 一致（例如只是 build 元数据或 engine 变化）：直接复用。
                if (meta.Size > 0 && currentSize == meta.Size &&
                    string.Equals(currentSha, meta.Sha256, StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(Path.GetFullPath(currentPck), Path.GetFullPath(pckDest), StringComparison.OrdinalIgnoreCase))
                {
                    Log("当前游戏数据 PCK 已与清单一致，直接复用。", Theme.Muted);
                    DebugLog("reuse current pck: " + currentPck);
                    return currentPck;
                }
                SetStatus("检查游戏数据增量补丁…", Theme.Accent);
                var patch = UpdateLogic.SelectPatch(plan.Patches, currentSize, currentSha);
                if (patch != null)
                {
                    var patchDest = Path.Combine(VersionsDir, plan.Build + ".patch");
                    Log("发现匹配当前游戏数据的增量补丁：" + patch.FromBuild + " → " + plan.Build +
                        "（" + patch.Algorithm + "，" + FormatSize(patch.File.Size) + "）", Theme.Muted);
                    Log("正在下载游戏数据 PCK 增量补丁…", Theme.Muted);
                    var got = await EnsureFileAsync("游戏数据增量补丁", patch.File, patchDest);
                    if (got != null)
                    {
                        try
                        {
                            SetStatus("正在应用游戏数据 PCK 增量补丁…", Theme.Accent);
                            SetProgress(true, 100, "游戏数据 PCK：应用增量补丁");
                            var oldPath = currentPck;
                            var outPath = pckDest;
                            var expectedSize = meta.Size;
                            var expectedSha = meta.Sha256;
                            DebugLog("apply delta patch: from=" + patch.FromBuild + " to=" + plan.Build +
                                     " old=" + oldPath + " patch=" + got + " out=" + outPath);
                            await Task.Run(() => DeltaPatch.Apply(oldPath, got, outPath, expectedSize, expectedSha));
                            if (await FileMatchesAsync(outPath, meta))
                            {
                                Log("增量补丁应用成功：" + patch.FromBuild + " → " + plan.Build, Theme.Ok);
                                DebugLog("delta patch applied: patch_bytes=" + patch.File.Size +
                                         " full_bytes=" + meta.Size);
                                _lastPckIncremental = true;
                                CleanupPatchFiles(patchDest);
                                // 清理之前可能留下的完整 PCK 分段临时文件。
                                DeletePart(pckDest + ".part", pckDest + ".part.meta");
                                return outPath;
                            }
                            Log("增量补丁输出校验失败，回退下载完整 PCK。", Theme.Accent);
                        }
                        catch (Exception ex)
                        {
                            DebugLog("delta patch apply failed: " + ex);
                            Log("增量补丁应用失败（" + ex.Message + "），回退下载完整 PCK。", Theme.Accent);
                        }
                        // 应用失败：清理可能留下的半成品与补丁文件，随后走完整包。
                        try { if (File.Exists(pckDest)) File.Delete(pckDest); } catch { }
                        CleanupPatchFiles(patchDest);
                    }
                    else
                    {
                        Log("增量补丁下载失败，回退下载完整 PCK。", Theme.Accent);
                        CleanupPatchFiles(patchDest);
                    }
                }
                else
                {
                    Log("没有匹配当前游戏数据的可用增量补丁（或算法不受支持），改为下载完整 PCK。", Theme.Muted);
                }
            }
            else
            {
                DebugLog("no current pck for delta: " + currentPck);
            }

            Log("正在下载游戏数据 PCK（完整包）…", Theme.Muted);
            var full = await EnsureFileAsync("游戏数据 PCK", meta, pckDest);
            if (full == null) return null;
            if (!await FileMatchesAsync(full, meta))
            {
                _lastDownloadError = "下载后的游戏数据 PCK 校验失败。";
                Log(_lastDownloadError, Theme.Err);
                return null;
            }
            return full;
        }

        private static void CleanupPatchFiles(string patchDest)
        {
            if (string.IsNullOrEmpty(patchDest)) return;
            try { if (File.Exists(patchDest)) File.Delete(patchDest); } catch { }
            DeletePart(patchDest + ".part", patchDest + ".part.meta");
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
                DebugLog("download " + label + " url=" + url);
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

        /// <summary>当前已安装 exe 的期望值：_signedExeMeta 优先，install.json 兜底。</summary>
        private FileMeta GetExpectedExeMeta()
        {
            if (_signedExeMeta != null && IsSha256Hex(_signedExeMeta.Sha256) && _signedExeMeta.Size > 0)
                return _signedExeMeta;
            var inst = ReadInstallInfo();
            if (inst != null && IsSha256Hex(inst.ExeSha256) && inst.ExeSize > 0)
                return new FileMeta { Sha256 = inst.ExeSha256.ToLowerInvariant(), Size = inst.ExeSize };
            return null;
        }

        /// <summary>当前已安装 PCK 的期望值：_signedPckMeta 优先，install.json 兜底。</summary>
        private FileMeta GetExpectedPckMeta()
        {
            if (_signedPckMeta != null && IsSha256Hex(_signedPckMeta.Sha256) && _signedPckMeta.Size > 0)
                return _signedPckMeta;
            var inst = ReadInstallInfo();
            if (inst != null && IsSha256Hex(inst.PckSha256) && inst.PckSize > 0)
                return new FileMeta { Sha256 = inst.PckSha256.ToLowerInvariant(), Size = inst.PckSize };
            return null;
        }

        /// <summary>
        /// 启动前本地文件校验：存在性 → 大小 → 完整 SHA-256。
        /// allowCache 仅用于 exe（按 路径+大小+mtime 缓存）；PCK 每次都完整计算。
        /// </summary>
        private async Task<ExeCheckResult> VerifyLocalFileAsync(string path, FileMeta expected, string label,
            string checkingStatus, bool allowCache)
        {
            var result = new ExeCheckResult
            {
                Path = path,
                Expected = expected == null ? "" : (expected.Sha256 ?? ""),
                ExpectedSize = expected == null ? 0 : expected.Size
            };
            if (expected == null || !IsSha256Hex(expected.Sha256) || expected.Size <= 0)
            {
                result.Reason = label + "校验信息不完整。";
                return result;
            }

            FileInfo before;
            try
            {
                before = new FileInfo(path);
                if (!before.Exists)
                {
                    result.Missing = true;
                    result.Reason = "缺少" + label + "。";
                    return result;
                }
            }
            catch (Exception ex)
            {
                result.Reason = "无法读取" + label + "：" + ex.Message;
                return result;
            }

            result.ActualSize = before.Length;
            if (before.Length != expected.Size)
            {
                result.Actual = "未计算（文件大小不符）";
                result.Reason = label + "大小不符。";
                return result;
            }

            var mtime = before.LastWriteTimeUtc.Ticks;
            if (allowCache && _exeCachePath.Equals(path, StringComparison.OrdinalIgnoreCase) &&
                _exeCacheSize == before.Length && _exeCacheMtime == mtime &&
                string.Equals(_exeCacheSha, expected.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                result.Ok = true;
                result.CacheHit = true;
                result.Actual = expected.Sha256;
                return result;
            }

            SetStatus(checkingStatus, Theme.Accent);
            Log("正在校验" + label + "…", Theme.Muted);
            var actual = await Task.Run(() => HashFile(path));
            if (_closing) return result;

            FileInfo after;
            try { after = new FileInfo(path); }
            catch (Exception ex)
            {
                result.Reason = "无法读取" + label + "：" + ex.Message;
                return result;
            }
            if (!after.Exists)
            {
                result.Missing = true;
                result.Reason = "缺少" + label + "。";
                return result;
            }
            result.ActualSize = after.Length;
            if (after.Length != before.Length || after.LastWriteTimeUtc.Ticks != mtime)
            {
                result.Actual = string.IsNullOrEmpty(actual) ? "无法计算" : actual;
                result.Reason = label + "在校验过程中发生变化，请重试。";
                return result;
            }

            result.Actual = string.IsNullOrEmpty(actual) ? "无法计算" : actual;
            if (actual.Length != 64 || !string.Equals(actual, expected.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                result.Reason = label + " SHA-256 不一致。";
                return result;
            }

            if (allowCache)
            {
                _exeCachePath = path;
                _exeCacheSize = after.Length;
                _exeCacheMtime = mtime;
                _exeCacheSha = actual;
            }
            result.Ok = true;
            result.Actual = actual;
            return result;
        }

        private Task<ExeCheckResult> VerifyEngineExeAsync(FileMeta expected)
        {
            return VerifyLocalFileAsync(EngineExePath, expected, "游戏程序",
                "正在校验本地游戏程序…", true);
        }

        private Task<ExeCheckResult> VerifyEnginePckAsync(FileMeta expected)
        {
            // 游戏数据每次启动前都完整计算 SHA-256，不做缓存/仅大小的捷径。
            return VerifyLocalFileAsync(EnginePckPath, expected, "游戏数据",
                "正在校验游戏数据…", false);
        }

        private void ShowExeCheckFailure(ExeCheckResult check)
        {
            var sb = new StringBuilder();
            if (check.Missing)
            {
                sb.AppendLine("engine/ 里没有找到游戏程序：");
                sb.AppendLine(check.Path);
                sb.AppendLine();
                sb.AppendLine("请点“检查更新 / 下载更新”从 TBA-hub 自动获取完整游戏文件。");
                sb.AppendLine("如果更新失败，请使用完整分发包，把游戏程序放回 engine/。");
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
                sb.AppendLine("请点“检查更新 / 下载更新”重新下载并校验三件套；不要单独替换 exe。");
            }
            ShowConfirm(check.Missing ? "缺少游戏程序" : "本地游戏程序校验失败",
                sb.ToString().TrimEnd(), "知道了", null);
        }

        private void ShowPckCheckFailure(ExeCheckResult check)
        {
            var sb = new StringBuilder();
            if (check.Missing)
            {
                sb.AppendLine("engine/ 里没有找到游戏数据：");
                sb.AppendLine(check.Path);
                sb.AppendLine();
                sb.AppendLine("请点“检查更新 / 下载更新”重新下载；也可以放入完整客户端。");
            }
            else
            {
                sb.AppendLine("文件：" + check.Path);
                sb.AppendLine("期望 SHA-256：" + check.Expected);
                sb.AppendLine("实际 SHA-256：" + (string.IsNullOrEmpty(check.Actual) ? "无法计算" : check.Actual));
                sb.AppendLine("大小：期望 " + check.ExpectedSize + " 字节，实际 " + check.ActualSize + " 字节");
                if (!string.IsNullOrEmpty(check.Reason)) sb.AppendLine("校验结果：" + check.Reason);
                sb.AppendLine();
                sb.AppendLine("游戏数据可能没有下载完整，或者已经损坏。请点“检查更新 / 下载更新”重新下载，不要只替换 PCK 或手动拼文件。");
            }
            ShowConfirm(check.Missing ? "缺少游戏数据" : "本地游戏数据校验失败",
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
            SetBusy(true);
            SetStatus("准备中…", Theme.Accent);
            try
            {
                // 1) 游戏程序 exe 校验（当前已安装版本的期望值）。
                var expectedExe = GetExpectedExeMeta();
                if (expectedExe != null)
                {
                    var check = await VerifyEngineExeAsync(expectedExe);
                    if (_closing) return;
                    if (!check.Ok)
                    {
                        DebugLog("exe verify failed missing=" + check.Missing + " expected=" + check.Expected +
                                 " actual=" + check.Actual + " expected_size=" + check.ExpectedSize +
                                 " actual_size=" + check.ActualSize + " path=" + check.Path);
                        Fail(check.Reason);
                        ShowExeCheckFailure(check);
                        return;
                    }
                    DebugLog("exe verify ok cache=" + check.CacheHit + " sha=" + check.Actual +
                             " size=" + check.ActualSize + " path=" + check.Path);
                    if (check.CacheHit) Log("本地游戏程序校验通过（缓存）。", Theme.Muted);
                    else Log("本地游戏程序校验通过：sha256=" + check.Actual, Theme.Muted);
                }
                else
                {
                    Log("未获取签名清单，无法校验本地游戏程序。", Theme.Accent);
                }

                // 2) 游戏数据 PCK 校验：使用当前已安装版本的期望值（不是远端最新版）。
                var expectedPck = GetExpectedPckMeta();
                if (expectedPck == null)
                {
                    var msg = "无法获取游戏数据校验信息，请先点“检查更新 / 下载更新”或重新下载完整客户端。";
                    DebugLog("pck verify failed: no expected metadata path=" + EnginePckPath);
                    Fail(msg);
                    ShowConfirm("缺少游戏数据校验信息", msg, "知道了", null);
                    return;
                }
                var pckCheck = await VerifyEnginePckAsync(expectedPck);
                if (_closing) return;
                if (!pckCheck.Ok)
                {
                    DebugLog("pck verify failed missing=" + pckCheck.Missing + " expected=" + pckCheck.Expected +
                             " actual=" + pckCheck.Actual + " expected_size=" + pckCheck.ExpectedSize +
                             " actual_size=" + pckCheck.ActualSize + " path=" + pckCheck.Path +
                             " reason=" + pckCheck.Reason);
                    Fail(pckCheck.Reason + "请点“检查更新 / 下载更新”重新下载。");
                    ShowPckCheckFailure(pckCheck);
                    return;
                }
                DebugLog("pck verify ok sha=" + pckCheck.Actual + " size=" + pckCheck.ActualSize +
                         " path=" + pckCheck.Path);
                Log("本地游戏数据校验通过：sha256=" + pckCheck.Actual, Theme.Muted);

                SaveSettings();
                if (_plan != null) SaveStateAfterPlay();
                var args = "--verbose --log-file game-start.log";
                if (!string.IsNullOrEmpty(inviteRoom))
                    args += " -- --invite-room=" + inviteRoom + " --server=\"" + inviteServer + "\"";
                PrepareGameLog();
                Log("启动 engine/ 当前版本：" + (CurrentBuild == "" ? "未知" : CurrentBuild), Theme.Muted);
                DebugLog("game start: exe=" + EngineExePath + " args=" + args + " cwd=" + EngineDir);
                var psi = new ProcessStartInfo
                {
                    FileName = EngineExePath,
                    Arguments = args,
                    WorkingDirectory = EngineDir,
                    UseShellExecute = false
                };
                var startedAt = DateTime.Now;
                var proc = Process.Start(psi);
                if (proc == null)
                {
                    Fail("游戏启动失败：无法创建游戏进程。");
                    return;
                }
                // 用 2.5 秒时间窗判断启动，同时记录游戏窗口有没有出现过。
                // 窗口出来过、退出码又是 0，通常是玩家自己把窗口关了（哪怕只开了几秒），
                // 按正常退出处理；始终没见到窗口就退出的，仍按启动失败提示。
                var windowSeen = false;
                var watch = Stopwatch.StartNew();
                while (!_closing)
                {
                    try
                    {
                        if (proc.HasExited) break;
                        if (proc.MainWindowHandle != IntPtr.Zero) windowSeen = true;
                    }
                    catch { break; }
                    if (watch.ElapsedMilliseconds >= 2500) break;
                    await Task.Delay(100);
                }
                if (_closing)
                {
                    try { proc.Dispose(); } catch { }
                    return;
                }
                var exited = true;
                try { exited = proc.HasExited; } catch { }
                if (exited)
                {
                    var code = -1;
                    try { code = proc.ExitCode; } catch { }
                    if (code == 0 && windowSeen)
                    {
                        // 玩家刚打开就自己关掉：按正常退出更新状态，不弹启动失败/快速退出提示。
                        _gameProcess = proc;
                        _gamePid = proc.Id;
                        _gameStartedAt = startedAt;
                        DebugLog("game closed normally within 2.5s: pid=" + proc.Id + " windowSeen=True");
                        FinishGameRun(proc, code, startedAt);
                        return;
                    }
                    // 没见到游戏窗口就退出（无论退出码 0 还是非 0）按启动失败处理。
                    HandleEarlyGameExit(proc, code, startedAt);
                    return;
                }

                // 存活超过 2.5 秒：记为启动成功，挂接后台退出监控。
                _gameProcess = proc;
                _gamePid = proc.Id;
                _gameRunning = true;
                _gameStartedAt = startedAt;
                SetStatus("游戏已启动。", Theme.Ok);
                Log("游戏已启动：pid=" + proc.Id, Theme.Ok);
                DebugLog("游戏已启动：pid=" + proc.Id + "（存活超过 2.5 秒） exe=" + EngineExePath +
                         " args=" + args);
                StartGameExitMonitor(proc, startedAt);
                UpdatePlayEnabled();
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

        private void PrepareGameLog()
        {
            try
            {
                if (File.Exists(GameLogPath)) File.Delete(GameLogPath);
            }
            catch (Exception ex) { DebugLog("clear game-start.log: " + ex.Message); }
        }

        /// <summary>读取 engine/game-start.log 末尾 maxLines 行（最多读最后 64KB，按 UTF-8）。</summary>
        private string ReadGameLogTail(int maxLines)
        {
            try
            {
                if (!File.Exists(GameLogPath)) return "";
                const int maxBytes = 64 * 1024;
                using (var fs = new FileStream(GameLogPath, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete))
                {
                    var length = fs.Length;
                    var start = Math.Max(0, length - maxBytes);
                    fs.Seek(start, SeekOrigin.Begin);
                    var buf = new byte[length - start];
                    var read = 0;
                    while (read < buf.Length)
                    {
                        var n = fs.Read(buf, read, buf.Length - read);
                        if (n <= 0) break;
                        read += n;
                    }
                    var text = Encoding.UTF8.GetString(buf, 0, read).Replace("\r\n", "\n").Replace('\r', '\n');
                    var lines = new List<string>();
                    foreach (var line in text.Split('\n'))
                        if (line.Trim().Length > 0) lines.Add(line.TrimEnd());
                    if (lines.Count > maxLines)
                        lines = lines.GetRange(lines.Count - maxLines, maxLines);
                    return string.Join(Environment.NewLine, lines.ToArray());
                }
            }
            catch (Exception ex)
            {
                DebugLog("read game-start.log: " + ex.Message);
                return "";
            }
        }

        /// <summary>弹窗里用的日志预览：最多 maxLines 行，每行最长 maxChars 个字符。</summary>
        private static string BuildLogPreview(string tail, int maxLines, int maxChars)
        {
            if (string.IsNullOrEmpty(tail)) return "";
            var parts = tail.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            var lines = new List<string>();
            for (var i = parts.Length - 1; i >= 0 && lines.Count < maxLines; i--)
            {
                var line = parts[i].Trim();
                if (line.Length == 0) continue;
                if (line.Length > maxChars) line = line.Substring(0, maxChars) + "…";
                lines.Add(line);
            }
            lines.Reverse();
            return string.Join(Environment.NewLine, lines.ToArray());
        }

        /// <summary>2.5 秒内退出的启动失败处理：不设置 _gamePid、不显示“已启动”。</summary>
        private void HandleEarlyGameExit(Process proc, int exitCode, DateTime startedAt)
        {
            var seconds = Math.Max(0.0, (DateTime.Now - startedAt).TotalSeconds);
            var elapsed = seconds.ToString("0.0");
            var tail = ReadGameLogTail(20);
            DebugLog("game exited early: pid=" + proc.Id + " exit=" + exitCode + " elapsed=" + elapsed +
                     "s log=" + GameLogPath);
            if (string.IsNullOrEmpty(tail))
                DebugLog("game-start.log 为空或不存在：" + GameLogPath);
            else
                DebugLog("game-start.log 尾部：" + Environment.NewLine + tail);
            try { proc.Dispose(); } catch { }
            Fail("游戏启动后立即退出（exit code " + exitCode + "）。请查看 engine\\game-start.log 或联系服主。");
            var sb = new StringBuilder();
            sb.AppendLine("游戏启动后立即退出（exit code " + exitCode + "）。");
            sb.AppendLine("运行时间：" + elapsed + " 秒");
            sb.AppendLine("日志文件：engine\\game-start.log");
            var preview = BuildLogPreview(tail, 4, 100);
            if (!string.IsNullOrEmpty(preview))
            {
                sb.AppendLine();
                sb.AppendLine("日志最后几行：");
                sb.Append(preview);
            }
            sb.AppendLine();
            sb.AppendLine("可以打开上面的日志看看失败原因，或者把日志发给服主。");
            ShowConfirm("游戏启动失败", sb.ToString().TrimEnd(), "知道了", null);
        }

        private void StartGameExitMonitor(Process proc, DateTime startedAt)
        {
            Task.Run(() =>
            {
                try { proc.WaitForExit(); } catch { }
                var code = -1;
                try { code = proc.ExitCode; } catch { }
                try
                {
                    if (!_closing && IsHandleCreated)
                        BeginInvoke(new Action(() => OnGameExited(proc, code, startedAt)));
                }
                catch { }
            });
        }

        private void OnGameExited(Process proc, int exitCode, DateTime startedAt)
        {
            if (_closing) return;
            if (proc != null && !ReferenceEquals(_gameProcess, proc))
            {
                // 已被 KillGame() 主动结束（例如邀请重开）或进程对象已被替换，不是本次运行的自然结束。
                try { proc.Dispose(); } catch { }
                return;
            }
            FinishGameRun(proc, exitCode, startedAt);
        }

        /// <summary>统一处理“启动成功的游戏”退出：清 PID、更新状态/按钮，必要时附加日志。</summary>
        private void FinishGameRun(Process proc, int exitCode, DateTime startedAt)
        {
            if (_closing) return;
            if (proc != null && !ReferenceEquals(_gameProcess, proc)) return;
            var hadOwn = _gamePid > 0 || _gameProcess != null;
            _gameProcess = null;
            _gamePid = 0;
            _gameRunning = false;
            if (!hadOwn) return;
            var seconds = Math.Max(0.0, (DateTime.Now - startedAt).TotalSeconds);
            var elapsed = seconds.ToString("0.0");
            Log("游戏已退出：exit code " + exitCode + "（运行 " + elapsed + " 秒）", Theme.Muted);
            SetStatus("游戏已退出（exit code " + exitCode + "）", Theme.Muted);
            DebugLog("game exited: pid=" + (proc == null ? 0 : proc.Id) + " exit=" + exitCode +
                     " elapsed=" + elapsed + "s");
            try { if (proc != null) proc.Dispose(); } catch { }
            UpdatePlayEnabled();
            if (seconds < 10)
            {
                var tail = ReadGameLogTail(20);
                if (string.IsNullOrEmpty(tail))
                    DebugLog("game-start.log 为空或不存在：" + GameLogPath);
                else
                    DebugLog("game exited shortly after start; game-start.log 尾部：" + Environment.NewLine + tail);
                // 退出码 0 一般是玩家自己正常关闭窗口（开了几秒就关也一样），只更新状态，不弹警告。
                // 非 0 的快速退出才提示，并且弹窗里只放几行截断后的日志预览。
                if (exitCode != 0 && !_busy && !_confirmOpen && !_inviteModalOpen && !_versionOpen && !_newsPopupOpen)
                {
                    var preview = BuildLogPreview(tail, 4, 100);
                    var sb = new StringBuilder();
                    sb.AppendLine("游戏退出得很快（运行 " + elapsed + " 秒，exit code " + exitCode + "）。");
                    if (!string.IsNullOrEmpty(preview))
                    {
                        sb.AppendLine();
                        sb.AppendLine("engine\\game-start.log 最后几行：");
                        sb.Append(preview);
                    }
                    else
                    {
                        sb.AppendLine("没有找到 engine\\game-start.log，或者日志还是空的。");
                    }
                    sb.AppendLine();
                    sb.AppendLine("详细内容在日志里，也可以把日志发给服主。");
                    ShowConfirm("游戏已退出", sb.ToString().TrimEnd(), "知道了", null);
                }
            }
        }

        private bool IsGameRunning()
        {
            if (_gamePid > 0)
            {
                var alive = false;
                try
                {
                    using (var own = Process.GetProcessById(_gamePid))
                    {
                        alive = !own.HasExited &&
                            own.ProcessName.StartsWith("TBA_demo", StringComparison.OrdinalIgnoreCase);
                    }
                }
                catch { }
                if (alive) return true;
                // 自己启动的进程已经不在：统一走退出处理（后台监控稍后到达的退出回调会被去重）。
                var proc = _gameProcess;
                var code = -1;
                if (proc != null)
                {
                    try { if (proc.HasExited) code = proc.ExitCode; } catch { }
                }
                FinishGameRun(proc, code, _gameStartedAt);
            }
            var list = FindGameProcesses();
            var running = list.Count > 0;
            foreach (var p in list) { try { p.Dispose(); } catch { } }
            if (_gameRunning != running)
            {
                _gameRunning = running;
                UpdatePlayEnabled();
            }
            return running;
        }

        // 只按已知的游戏 exe 名精确查询，不再遍历全部进程。
        private List<Process> FindGameProcesses()
        {
            var result = new List<Process>();
            foreach (var name in new[] { GamePrefix + _engineName, "TBA_demo" })
            {
                try { result.AddRange(Process.GetProcessesByName(name)); }
                catch { }
            }
            return result;
        }

        private void KillGame()
        {
            var own = _gameProcess;
            _gameProcess = null;
            _gamePid = 0;
            _gameRunning = false;
            if (own != null)
            {
                try { if (!own.HasExited) own.Kill(); } catch { }
            }
            foreach (var p in FindGameProcesses())
            {
                try { if (!p.HasExited) p.Kill(); } catch { }
                finally { p.Dispose(); }
            }
            UpdatePlayEnabled();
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
            // 每秒刷新一次运行状态：外部启动或外部退出的游戏，也能及时切到“游戏运行中”并恢复按钮。
            IsGameRunning();
            TryShowPendingNews();
            if (_confirmOpen || _newsPopupOpen) return;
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
                var server = _serverUrl;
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
                    // server 根不再作为更新/认证来源；邀请只解析该服务器的房间地址。
                    roomDoc = await GetJsonAsync(publicUrl + "/api/v1/rooms/" + Uri.EscapeDataString(room));
                    if (roomDoc == null || Json.Str(roomDoc, "address").Trim() == "")
                    {
                        Fail("房间不存在或服务器不可达。");
                        return;
                    }
                    _serverUrl = publicUrl;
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
                _state["revoked_builds"] = UpdateLogic.Union(
                    Json.Strings(_state, "revoked_builds"), _plan.Revoked).ToArray();
                _state["revoked_launchers"] = UpdateLogic.Union(
                    Json.Strings(_state, "revoked_launchers"), _plan.RevokedLaunchers).ToArray();
                _state["revoked_engines"] = UpdateLogic.Union(
                    Json.Strings(_state, "revoked_engines"), _plan.RevokedEngines).ToArray();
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
