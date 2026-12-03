using System.Collections.Generic;

namespace HdrBrightControl
{
    public sealed record AppConfig
    {
        public List<string> HdrGamesAndApps { get; init; } = new();

        public List<string> SdrGamesAndApps { get; init; } = new();

        public Dictionary<string, string> ProgramPaths { get; init; } = new();

        public Dictionary<string, int> PerGameBrightness { get; init; } = new();

        public Dictionary<string, bool> GameHdrModes { get; init; } = new();

        public Dictionary<string, long> LastLaunchedAt { get; init; } = new();

        public bool EnableHdrOnProcessStart { get; init; } = true;

        public int ProcessScanIntervalMs { get; init; } = 100;

        public int SdrFallbackDelaySeconds { get; init; } = 3;

        public int DesktopBrightness { get; init; } = (int)BrightnessRange.Default;

        public bool EnableForegroundFullscreen { get; init; } = false;

        public bool ForceChineseImeOnInput { get; init; } = false;

        /// <summary>
        /// 按程序的输入法控制规则：键为进程名（不含 .exe），值表示焦点进入输入框时是否自动切换中文输入法。
        /// 未添加规则的程序默认自动切换（兜底）。
        /// </summary>
        public Dictionary<string, bool> ImeRules { get; init; } = new();

        public bool EnableIdleBlackScreen { get; init; } = false;

        public int IdleBlackScreenSeconds { get; init; } = 60;

        public BrightnessConfig? Brightness { get; init; }
    }

    public sealed record BrightnessConfig
    {
        public const string DefaultTvIp = "192.168.1.4";

        public string TvIp { get; init; } = DefaultTvIp;

        public bool Enabled { get; set; } = true;
    }
}

