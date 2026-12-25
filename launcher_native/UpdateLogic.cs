using System;
using System.Collections.Generic;

namespace TbaLauncher
{
    internal sealed class ReleaseGuardInput
    {
        public HubRelease Release;
        public HubPolicyInfo Policy;
        public long LocalBuildHighWater;
        public long LocalLauncherSeq;
        public long LocalEngineSeq;
        public string LocalSecurityMin = "";
        public readonly List<string> StateRevokedBuilds = new List<string>();
        public readonly List<string> StateRevokedLaunchers = new List<string>();
        public readonly List<string> StateRevokedEngines = new List<string>();
        public EngineInstallInfo Installed;
    }

    internal sealed class ReleaseGuardResult
    {
        public bool Ok = true;
        public string Error = "";
        public string SecurityMin = "";
        public long BuildSeqHighWater;
        public long LauncherSeqHighWater;
        public long EngineSeqHighWater;
        public List<string> RevokedBuilds = new List<string>();
        public List<string> RevokedLaunchers = new List<string>();
        public List<string> RevokedEngines = new List<string>();
    }

    /// <summary>
    /// 三通道更新的纯逻辑（不依赖 WinForms / 文件系统，便于独立测试）：
    /// 安全策略与防降级判定、增量补丁选择、组件级更新判定、高水位与撤销列表合并。
    /// </summary>
    internal static class UpdateLogic
    {
        /// <summary>
        /// 校验 PCK 安全策略，并覆盖启动器/游戏 exe 的撤销与序号防降级。
        /// 返回错误时启动器应拒绝更新且不推进任何高水位。
        /// </summary>
        public static ReleaseGuardResult EvaluateRelease(ReleaseGuardInput input)
        {
            var result = new ReleaseGuardResult();
            var rel = input == null ? null : input.Release;
            var policy = input == null ? null : input.Policy;
            if (rel == null || policy == null)
            {
                result.Ok = false;
                result.Error = "更新信息不完整，已停止更新。";
                return result;
            }

            // PCK（build_seq / security_min / revoked_builds）安全策略规则。
            var localBuildSeq = input.LocalBuildHighWater;
            if (rel.BuildSeq < localBuildSeq || policy.BuildSeq < localBuildSeq)
            {
                result.Ok = false;
                result.Error = "更新中心的版本序号发生回退，已拒绝降级。";
                return result;
            }
            var installed = input.Installed;
            if (installed != null && installed.BuildSeq > rel.BuildSeq)
            {
                result.Ok = false;
                result.Error = "本地版本比更新中心新，已拒绝降级。";
                return result;
            }
            if (rel.BuildSeq < policy.BuildSeq)
            {
                result.Ok = false;
                result.Error = "更新中心的版本比安全策略旧，请稍后重试。";
                return result;
            }

            result.RevokedBuilds = Union(input.StateRevokedBuilds, policy.Revoked);
            result.RevokedLaunchers = Union(input.StateRevokedLaunchers, policy.RevokedLaunchers);
            result.RevokedEngines = Union(input.StateRevokedEngines, policy.RevokedEngines);

            if (rel.Revoked || result.RevokedBuilds.Contains(rel.Build))
            {
                result.Ok = false;
                result.Error = "这个版本已被更新中心停用，请稍后重试。";
                return result;
            }
            if (rel.LauncherVersion != "" && result.RevokedLaunchers.Contains(rel.LauncherVersion))
            {
                result.Ok = false;
                result.Error = "这个启动器版本已被更新中心停用，请稍后重试。";
                return result;
            }
            if (rel.EngineId != "" && result.RevokedEngines.Contains(rel.EngineId))
            {
                result.Ok = false;
                result.Error = "这个游戏程序版本已被更新中心停用，请稍后重试。";
                return result;
            }

            // 分组件防降级：launcher 无记录（seq=0）时不参与高水位比较，其余按高水位拒绝回退。
            if (rel.LauncherSeq > 0 && rel.LauncherSeq < input.LocalLauncherSeq)
            {
                result.Ok = false;
                result.Error = "更新中心的启动器版本序号发生回退，已拒绝降级。";
                return result;
            }
            if (rel.EngineSeq > 0 && rel.EngineSeq < input.LocalEngineSeq)
            {
                result.Ok = false;
                result.Error = "更新中心的游戏程序版本序号发生回退，已拒绝降级。";
                return result;
            }
            if (installed != null && rel.EngineSeq > 0 && installed.EngineSeq > rel.EngineSeq)
            {
                result.Ok = false;
                result.Error = "本地游戏程序比更新中心新，已拒绝降级。";
                return result;
            }

            var floor = MaxBuild(new[] { input.LocalSecurityMin, rel.SecurityMin, policy.SecurityMin });
            if (floor != "" && string.CompareOrdinal(rel.Build, floor) < 0)
            {
                result.Ok = false;
                result.Error = "这个版本低于安全最低版本（security_min），已拒绝。";
                return result;
            }

            result.SecurityMin = floor;
            result.BuildSeqHighWater = Math.Max(localBuildSeq, Math.Max(rel.BuildSeq, policy.BuildSeq));
            result.LauncherSeqHighWater = NextHighWater(input.LocalLauncherSeq, rel.LauncherSeq);
            result.EngineSeqHighWater = NextHighWater(input.LocalEngineSeq, rel.EngineSeq);
            return result;
        }

        /// <summary>
        /// 为当前有效 PCK 选择一条可应用的增量补丁：必须同时匹配 from_size/from_sha256，
        /// 且算法受 DeltaPatch 支持（tba-delta-v1）；不支持（如 zstd-patch-v1）或匹配不到返回 null。
        /// </summary>
        public static PatchMeta SelectPatch(IEnumerable<PatchMeta> patches, long currentSize, string currentSha)
        {
            if (patches == null || currentSize <= 0 || string.IsNullOrEmpty(currentSha)) return null;
            foreach (var patch in patches)
            {
                if (patch == null || patch.File == null) continue;
                if (patch.FromSize != currentSize) continue;
                if (!string.Equals(patch.FromSha256, currentSha, StringComparison.OrdinalIgnoreCase)) continue;
                if (!DeltaPatch.CanApply(patch.Algorithm)) continue;
                return patch;
            }
            return null;
        }

        /// <summary>仅游戏程序 exe 是否需要更新（不比较 PCK）。</summary>
        public static bool NeedsEngineUpdate(LauncherPlan plan, EngineInstallInfo installed,
            bool localExists, long localSize, string localSha)
        {
            if (plan == null || plan.Exe == null) return false;
            // 没有安装记录，或 PCK build 的 engine 变了（exe 文件名/配套都变）→ 需要更新。
            if (installed == null || installed.Engine != plan.Engine) return true;
            if (!localExists) return true;
            if (plan.Exe.Size > 0 && localSize != plan.Exe.Size) return true;
            if (string.IsNullOrEmpty(localSha) ||
                !string.Equals(localSha, plan.Exe.Sha256, StringComparison.OrdinalIgnoreCase)) return true;
            // installed.EngineId 与清单不同也视为需要更新；旧安装没有 EngineId 时以 exe 哈希为准。
            if (plan.EngineId != "" && installed.EngineId != "" &&
                !string.Equals(plan.EngineId, installed.EngineId, StringComparison.Ordinal)) return true;
            return false;
        }

        /// <summary>仅游戏数据 PCK 是否需要更新（不比较 exe）。</summary>
        public static bool NeedsPckUpdate(LauncherPlan plan, EngineInstallInfo installed,
            bool localExists, long localSize, string localSha)
        {
            if (plan == null || plan.Pck == null) return false;
            if (installed == null || installed.Build != plan.Build) return true;
            if (!localExists) return true;
            if (plan.Pck.Size > 0 && localSize != plan.Pck.Size) return true;
            if (string.IsNullOrEmpty(localSha) ||
                !string.Equals(localSha, plan.Pck.Sha256, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        /// <summary>高水位只增不减：取旧值与本次抓取值的较大者。</summary>
        public static long NextHighWater(long oldSeq, long fetchedSeq)
        {
            return Math.Max(oldSeq, fetchedSeq);
        }

        /// <summary>合并两组字符串（去空、去重、保持首次出现顺序），用于撤销列表并集。</summary>
        public static List<string> Union(IEnumerable<string> first, IEnumerable<string> second)
        {
            var result = new List<string>();
            AddUnique(result, first);
            AddUnique(result, second);
            return result;
        }

        /// <summary>取字典序最大的 build（security_min 下限），空值忽略。</summary>
        public static string MaxBuild(IEnumerable<string> values)
        {
            var result = "";
            if (values == null) return result;
            foreach (var value in values)
            {
                var s = (value ?? "").Trim();
                if (s != "" && (result == "" || string.CompareOrdinal(s, result) > 0)) result = s;
            }
            return result;
        }

        private static void AddUnique(List<string> result, IEnumerable<string> values)
        {
            if (values == null) return;
            foreach (var value in values)
            {
                var s = (value ?? "").Trim();
                if (s != "" && !result.Contains(s)) result.Add(s);
            }
        }
    }
}
