using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace HdrBrightControl
{
    public sealed partial class HdrEngine
    {
        /// <summary>
        /// 读取全部输入法控制规则，按进程名排序；附带已记录的程序路径（用于显示图标）。
        /// </summary>
        public List<(string Name, bool Enabled, string? ExePath)> GetImeRules()
        {
            lock (Sync)
            {
                var paths = Config.ProgramPaths ?? new Dictionary<string, string>();
                return (Config.ImeRules ?? new Dictionary<string, bool>())
                    .OrderBy(entry => entry.Key, Cmp)
                    .Select(entry => (entry.Key, entry.Value,
                        paths.TryGetValue(entry.Key, out var path) ? path : null))
                    .ToList();
            }
        }

        /// <summary>
        /// 添加一条输入法规则，新规则默认开启（自动切换中文）。
        /// </summary>
        public bool AddImeRule(string procName, string? exePath = null)
        {
            if (string.IsNullOrWhiteSpace(procName) ||
                procName.Equals(ProcessNames.Explorer, StringComparison.OrdinalIgnoreCase) ||
                IsSelf(procName))
            {
                Log("ERROR", "无效的程序名。");
                return false;
            }

            procName = procName.ToLowerInvariant();

            lock (Sync)
            {
                var rules = Config.ImeRules ?? new Dictionary<string, bool>(Cmp);
                bool alreadyExists = rules.ContainsKey(procName);
                if (!alreadyExists) rules[procName] = true;

                if (!string.IsNullOrEmpty(exePath) && File.Exists(exePath))
                    Config.ProgramPaths[procName] = exePath;

                Config = Config with { ImeRules = rules };
                InvalidateSnapshot();
                Save();

                if (alreadyExists)
                {
                    Log("IME", $"'{procName}' 已在输入法规则中。");
                    return true;
                }
            }

            Log("IME", $"+ '{procName}' 已添加到输入法规则（默认开启自动切换中文）。");
            return true;
        }

        /// <summary>
        /// 设置某程序的规则开关：开 = 自动切换中文输入法，关 = 不自动切换。
        /// </summary>
        public void SetImeRule(string procName, bool enabled)
        {
            if (string.IsNullOrWhiteSpace(procName)) return;
            procName = procName.ToLowerInvariant();

            lock (Sync)
            {
                var rules = Config.ImeRules ?? new Dictionary<string, bool>(Cmp);
                rules[procName] = enabled;
                Config = Config with { ImeRules = rules };
                InvalidateSnapshot();
                Save();
            }

            Log("IME", $"'{procName}' 的输入法规则已设为 {(enabled ? "开（自动切换中文）" : "关（不自动切换）")}。");
        }

        /// <summary>
        /// 移除一条规则；移除后该程序回到兜底行为（默认自动切换中文）。
        /// </summary>
        public void RemoveImeRule(string procName)
        {
            if (string.IsNullOrWhiteSpace(procName)) return;
            procName = procName.ToLowerInvariant();

            lock (Sync)
            {
                var rules = Config.ImeRules ?? new Dictionary<string, bool>(Cmp);
                if (!rules.Remove(procName)) return;
                Config = Config with { ImeRules = rules };
                InvalidateSnapshot();
                Save();
            }

            Log("IME", $"- '{procName}' 已从输入法规则移除（恢复默认自动切换中文）。");
        }

        /// <summary>
        /// 判断前台程序是否应自动切换中文输入法：
        /// 命中规则时按规则开关决定；未添加规则的程序兜底返回 true（默认切换中文）。
        /// </summary>
        public bool ShouldForceChineseIme(string processName)
        {
            if (string.IsNullOrEmpty(processName)) return true;

            lock (Sync)
            {
                var rules = Config.ImeRules;
                if (rules == null) return true;

                foreach (var entry in rules)
                    if (string.Equals(entry.Key, processName, StringComparison.OrdinalIgnoreCase))
                        return entry.Value;

                return true;
            }
        }
    }
}
