using System;
using System.Collections.Generic;
using System.Drawing;

namespace TbaLauncher
{
    internal sealed class FileMeta
    {
        public readonly List<string> Urls = new List<string>();
        public string Sha256 = "";
        public long Size;
    }

    internal sealed class LauncherPlan
    {
        public bool Signed;
        public string Server = "";
        public string Build = "";
        public string Engine = "";
        public string SecurityMin = "";
        public long BuildSeq;
        public readonly List<string> Revoked = new List<string>();
        public readonly List<string> RevokedLaunchers = new List<string>();
        public readonly List<string> RevokedEngines = new List<string>();
        public FileMeta Pck;
        public FileMeta Exe;
        public FileMeta Launcher;
        public long PublishedAt;
        // 三通道组件元数据：启动器版本/序号、游戏 exe id/序号、PCK 增量补丁列表。
        public readonly List<PatchMeta> Patches = new List<PatchMeta>();
        public string LauncherVersion = "";
        public long LauncherSeq;
        public string EngineId = "";
        public long EngineSeq;
        public bool NeedsGameUpdate;
        public bool NeedsLauncherUpdate;
        public bool NeedsEngineUpdate;
        public bool NeedsPckUpdate;
    }

    internal sealed class EngineInstallInfo
    {
        public string Build = "";
        public string Engine = "";
        public long BuildSeq;
        public string ExeSha256 = "";
        public string PckSha256 = "";
        public long ExeSize;
        public long PckSize;
        // 三通道新增：当前游戏 exe 的独立版本 ID / 序号（旧安装为空/0）。
        public string EngineId = "";
        public long EngineSeq;
    }

    internal sealed class LogEntry
    {
        public DateTime At;
        public string Text;
        public Color Color;
    }

    internal sealed class VersionEntry
    {
        public string Path;
        public string Build;
        public long Size;
        public DateTime Modified;
        public bool IsCurrent;
    }
}
