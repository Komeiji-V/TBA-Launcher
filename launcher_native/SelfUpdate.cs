using System;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace TbaLauncher
{
    /// <summary>启动器自更新：写临时文件由 helper 换 exe，父进程先退出。</summary>
    internal static class SelfUpdate
    {
        public const string ApplyArg = "--apply-self-update";
        private const string HelperMutex = @"Local\TBA_Launcher_SelfUpdate_v1";

        public static string UpdateDir(string appDir) { return Path.Combine(appDir, "update"); }

        public static string StagedPath(string appDir, string sha)
        {
            return Path.Combine(UpdateDir(appDir), "TBA_Launcher." + (sha ?? "").ToLowerInvariant() + ".exe");
        }

        public static bool TryStart(string appDir, string target, string staged, string sha, int parentPid, out string error)
        {
            error = "";
            try
            {
                if (!File.Exists(target) || !File.Exists(staged))
                {
                    error = "更新文件不完整，无法安装启动器更新。";
                    return false;
                }
                if (Hash(staged) != (sha ?? "").ToLowerInvariant())
                {
                    error = "启动器更新包校验失败，已停止安装。";
                    return false;
                }
                Mutex existing;
                if (Mutex.TryOpenExisting(HelperMutex, out existing))
                {
                    try { existing.Dispose(); } catch { }
                    error = "已有启动器更新助手在运行，请稍后重试。";
                    return false;
                }
                var updateDir = UpdateDir(appDir);
                Directory.CreateDirectory(updateDir);
                var helper = Path.Combine(updateDir, "TBA_Launcher.helper." + Process.GetCurrentProcess().Id + ".exe");
                File.Copy(Process.GetCurrentProcess().MainModule.FileName, helper, true);
                var psi = new ProcessStartInfo
                {
                    FileName = helper,
                    Arguments = ApplyArg + " \"" + target + "\" \"" + staged + "\" " + (sha ?? "").ToLowerInvariant() + " " + parentPid,
                    WorkingDirectory = appDir,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                Process.Start(psi);
                return true;
            }
            catch (Exception ex)
            {
                error = "启动器更新失败，请检查启动器目录权限。";
                Debug(appDir, "start self-update: " + ex);
                return false;
            }
        }

        public static int RunApply(string[] args)
        {
            string target = args.Length > 1 ? args[1] : "";
            string staged = args.Length > 2 ? args[2] : "";
            string sha = args.Length > 3 ? args[3] : "";
            int parentPid;
            int.TryParse(args.Length > 4 ? args[4] : "0", out parentPid);
            var appDir = Path.GetDirectoryName(target) ?? "";
            bool created;
            using (var mutex = new Mutex(true, HelperMutex, out created))
            {
                if (!created) { Debug(appDir, "helper already running"); return 3; }
                try
                {
                    if (parentPid > 0)
                    {
                        try
                        {
                            using (var parent = Process.GetProcessById(parentPid))
                            {
                                if (!parent.WaitForExit(60000))
                                {
                                    Debug(appDir, "parent still running");
                                    return 4;
                                }
                            }
                        }
                        catch { }
                    }
                    if (!File.Exists(target) || !File.Exists(staged) ||
                        Hash(staged) != (sha ?? "").ToLowerInvariant())
                    {
                        Debug(appDir, "staged verify failed");
                        return 5;
                    }
                    var backup = Path.Combine(Path.GetDirectoryName(staged) ?? appDir, "old." + DateTime.UtcNow.Ticks + ".exe");
                    try
                    {
                        File.Replace(staged, target, backup, true);
                    }
                    catch (Exception ex)
                    {
                        Debug(appDir, "replace: " + ex.Message);
                        return 6;
                    }

                    Process launched = null;
                    try
                    {
                        launched = Process.Start(new ProcessStartInfo
                        {
                            FileName = target,
                            WorkingDirectory = appDir,
                            UseShellExecute = false
                        });
                        if (launched == null)
                        {
                            Debug(appDir, "new launcher did not start");
                            Rollback(target, backup, appDir);
                            return 7;
                        }
                        if (launched.WaitForExit(3000))
                        {
                            if (launched.ExitCode != 0)
                            {
                                Debug(appDir, "new launcher exited " + launched.ExitCode + ", rollback");
                                Rollback(target, backup, appDir);
                                return 8;
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        Debug(appDir, "new launcher start failed: " + ex.Message);
                        Rollback(target, backup, appDir);
                        return 9;
                    }
                    try { if (File.Exists(backup)) File.Delete(backup); } catch { }
                    try { if (File.Exists(staged)) File.Delete(staged); } catch { }
                    Debug(appDir, "self-update ok");
                    return 0;
                }
                catch (Exception ex)
                {
                    Debug(appDir, "helper: " + ex);
                    return 10;
                }
            }
        }

        private static void Rollback(string target, string backup, string appDir)
        {
            try
            {
                if (!File.Exists(backup)) return;
                File.Copy(backup, target, true);
                File.Delete(backup);
                Process.Start(new ProcessStartInfo { FileName = target, WorkingDirectory = appDir, UseShellExecute = false });
                Debug(appDir, "rollback done");
            }
            catch (Exception ex) { Debug(appDir, "rollback failed: " + ex.Message); }
        }

        public static void CleanupHelpers(string appDir)
        {
            try
            {
                var dir = UpdateDir(appDir);
                if (!Directory.Exists(dir)) return;
                foreach (var f in Directory.GetFiles(dir, "TBA_Launcher.helper.*.exe"))
                {
                    try { File.Delete(f); } catch { }
                }
                foreach (var f in Directory.GetFiles(appDir, "old.*.exe"))
                {
                    try { File.Delete(f); } catch { }
                }
            }
            catch { }
        }

        public static void CleanupLeftovers(string appDir)
        {
            try
            {
                var dir = UpdateDir(appDir);
                if (!Directory.Exists(dir)) return;
                foreach (var f in Directory.GetFiles(dir))
                {
                    try { File.Delete(f); } catch { }
                }
                try { Directory.Delete(dir, false); } catch { }
                foreach (var f in Directory.GetFiles(appDir, "old.*.exe"))
                {
                    try { File.Delete(f); } catch { }
                }
            }
            catch { }
        }

        private static string Hash(string path)
        {
            try
            {
                using (var sha = SHA256.Create())
                using (var fs = File.OpenRead(path))
                {
                    var b = sha.ComputeHash(fs);
                    var sb = new StringBuilder();
                    foreach (var x in b) sb.Append(x.ToString("x2"));
                    return sb.ToString();
                }
            }
            catch { return ""; }
        }

        private static void Debug(string appDir, string message)
        {
            try
            {
                if (string.IsNullOrEmpty(appDir)) appDir = AppDomain.CurrentDomain.BaseDirectory;
                File.AppendAllText(Path.Combine(appDir, "launcher-update.log"),
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + message + Environment.NewLine, Encoding.UTF8);
            }
            catch { }
        }
    }
}
