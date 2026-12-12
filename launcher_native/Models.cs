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
        public FileMeta Pck;
        public FileMeta Exe;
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
