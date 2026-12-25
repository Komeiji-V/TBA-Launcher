using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace TbaLauncher
{
    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            var appDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
            if (args.Length > 0 && args[0] == SelfUpdate.ApplyArg)
            {
                Environment.ExitCode = SelfUpdate.RunApply(args);
                return;
            }
            var invite = args.Length > 0 ? (args[0] ?? "").Trim('"') : "";
            if (invite.StartsWith("--uiscale=", StringComparison.OrdinalIgnoreCase)) invite = "";

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.ThreadException += (s, e) => WriteCrash(e.Exception);
            AppDomain.CurrentDomain.UnhandledException += (s, e) => WriteCrash(e.ExceptionObject as Exception);

            bool created;
            using (var mutex = new Mutex(true, @"Local\TBA_Launcher_SingleInstance_v1", out created))
            {
                if (!created)
                {
                    // 已经有一个启动器在运行：把邀请链接 / 置前请求交给它，然后退出。
                    var message = invite.StartsWith("tba://", StringComparison.OrdinalIgnoreCase) ? invite : "SHOW";
                    WritePending(appDir, message);
                    return;
                }

                try
                {
                    SelfUpdate.CleanupLeftovers(appDir);
                    // helper 还在退出时无法删除自身；稍后再清理一次它留下的副本。
                    System.Threading.ThreadPool.QueueUserWorkItem(_ =>
                    {
                        try { System.Threading.Thread.Sleep(6000); SelfUpdate.CleanupHelpers(appDir); }
                        catch { }
                    });
                    Application.Run(new MainForm(invite));
                }
                finally
                {
                    GC.KeepAlive(mutex);
                }
            }
        }

        /// <summary>
        /// 第二实例只把消息写到启动器同目录的 pending 文件；
        /// 不再使用 %TEMP%，避免被安全软件当成“Temp 落地转发”的可疑行为。
        /// </summary>
        private static void WritePending(string appDir, string message)
        {
            var path = Path.Combine(appDir, "invite.pending");
            try
            {
                var tmp = path + ".tmp";
                File.WriteAllText(tmp, message, new UTF8Encoding(false));
                if (File.Exists(path)) File.Delete(path);
                File.Move(tmp, path);
            }
            catch { }
        }

        private static void WriteCrash(Exception ex)
        {
            if (ex == null) return;
            try
            {
                var path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "launcher.log");
                File.AppendAllText(path,
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " CRASH " + ex + Environment.NewLine,
                    Encoding.UTF8);
            }
            catch { }
        }
    }
}
