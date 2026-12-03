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

