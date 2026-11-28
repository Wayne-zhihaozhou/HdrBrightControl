using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace HdrBrightControl
{
    public sealed class EngineStatus
    {
        public bool HdrOn { get; init; }
        public bool Paused { get; init; }
        public string? BrightnessOwner { get; init; }
    }

    public sealed class GameRow
    {
        public string Key { get; init; } = string.Empty;
        public string Name { get; init; } = string.Empty;
        public string Subtitle { get; init; } = string.Empty;
        public List<string> Processes { get; init; } = new();
        public string? ExePath { get; init; }

        public bool Tracked { get; init; }

        public int Brightness { get; init; } = 50;
    }

    public sealed partial class HdrEngine : IAppLog
    {
        public static readonly string ConfigPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "HdrBrightControl", "config.json");

        public static readonly string LogPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HdrBrightControl", "log.txt");

        private const int ProcessScanPeriodMs = 1000;
        private const int SwitchSpacingMs = 1500;
        private const int FailuresBeforeCooldown = 3;
        private const int FailureCooldownMs = 30000;
        private const int DisplayEventGraceMs = 5000;
        private const int ExternalChangeGraceMs = 8000;
        private const int ExternalHoldCheckMs = 2000;
        private const int BrightnessSettleAfterHdrMs = 2500;
        private const int BrightnessVerifyAfterHdrMs = 6000;
        private const int BrightnessRetryDelayMs = 2000;
        private const int BrightnessMaxAttempts = 5;
        private const long NeverHappenedMs = long.MinValue / 2;
        private const int FallbackWaitMs = 5000;

        public static readonly string SelfProcessName = ResolveSelfProcessName();

        private static string ResolveSelfProcessName()
        {
            string? exe = Environment.ProcessPath;
            string name = string.IsNullOrEmpty(exe) ? "HdrBrightControl" : Path.GetFileNameWithoutExtension(exe);
            return name.ToLowerInvariant();
        }

        private static readonly StringComparer Cmp = StringComparer.OrdinalIgnoreCase;

        public AppConfig Config { get; private set; }

        public object Sync { get; } = new();

        public volatile bool Paused;

        public EngineStatus Status { get; private set; } = new();

        public event EventHandler? StatusChanged;

        private Thread? _thread;
        private volatile bool _stop;
        private readonly AutoResetEvent _wake = new(false);

        private sealed class Snapshot
        {
            public readonly ProgramMatcher Programs;
            public readonly bool EnableOnProcessStart;
            public readonly bool BrightnessEnabled;
            public readonly int FallbackSeconds;
            public readonly int TickMs;
            public readonly int DesktopBrightness;
            public readonly Dictionary<string, int> Brightness;

            public Snapshot(AppConfig c)
            {
                Programs = new ProgramMatcher(BuildListedPrograms(c));
                EnableOnProcessStart = c.EnableHdrOnProcessStart;
                BrightnessEnabled = c.Brightness?.Enabled ?? true;
                FallbackSeconds = Math.Max(0, c.SdrFallbackDelaySeconds);
                TickMs = Math.Clamp(c.ProcessScanIntervalMs, 50, 1000);
                DesktopBrightness = Math.Clamp(c.DesktopBrightness, (int)BrightnessRange.Min, (int)BrightnessRange.Max);
                Brightness = BuildBrightness(c);
            }

            private static List<ListedProgram> BuildListedPrograms(AppConfig c)
            {
                var paths = c.ProgramPaths ?? new Dictionary<string, string>(Cmp);
                var hdr = new List<string>(c.HdrGamesAndApps ?? new List<string>());
                hdr.RemoveAll(process => !IsHdrEnabledFor(c.GameHdrModes, process));

                var programs = new List<ListedProgram>(hdr.Count);
                foreach (string process in hdr)
                    programs.Add(Listed(process, isHdr: true, paths));

                foreach (string process in c.SdrGamesAndApps ?? new List<string>())
                    if (!programs.Exists(entry => string.Equals(entry.Entry, process, StringComparison.OrdinalIgnoreCase)))
                        programs.Add(Listed(process, isHdr: false, paths));

                return programs;
            }

            private static ListedProgram Listed(string process, bool isHdr, Dictionary<string, string> paths) => new()
            {
                Entry = process,
                IsHdr = isHdr,
                ExePath = paths.TryGetValue(process, out var path) ? path : null
            };

            private static Dictionary<string, int> BuildBrightness(AppConfig c)
            {
                var brightness = new Dictionary<string, int>(Cmp);

                foreach (var entry in c.PerGameBrightness ?? new Dictionary<string, int>())
                    if (!brightness.ContainsKey(entry.Key))
                        brightness[entry.Key] = Math.Clamp(entry.Value, (int)BrightnessRange.Min, (int)BrightnessRange.Max);

                return brightness;
            }

            public int BrightnessFor(ListedProgram? program) =>
                program != null && Brightness.TryGetValue(program.Entry, out int value) ? value : DesktopBrightness;
        }

        private static bool IsHdrEnabledFor(Dictionary<string, bool>? modes, string process) =>
            modes == null || !modes.TryGetValue(process, out bool enabled) || enabled;

        private volatile Snapshot? _snapshot;
        private Snapshot? _lastSnapshot;

        private bool _hdrAny;

        private bool _lastHdrOn;
        private bool _lastPaused;
        private bool _statusEmitted;
        private bool _verifyOn;
        private int _forceHdrQuery = 1;
        private bool _firstHdrQueryDone;
        private bool _apiLogged;
        private bool _noHdrLogged;

        private string? _runningGame;
        private string? _runningSdrApp;
        private ListedProgram? _contentProgram;
        private string _contentProcess = string.Empty;
        private int _contentProcessId;
        private readonly HashSet<string> _identityLogged = new(Cmp);

        private BrightnessState _brightness = new();

        private long _hdrChangedMs = NeverHappenedMs;
        private long _nextProcessScanMs;
        private string? _activeHdrGameProcess;

        private HdrState _hdr = new();
        private bool _externalEnded;
        private string _externalEndedWhat = string.Empty;

        private string _foregroundProcess = string.Empty;
        private bool _foregroundFullscreen;
        private string? _externalHoldProcess;
        private long _nextExternalCheckMs;

        private DecisionState _decision = new();

        private readonly IHdrSwitch _hdrSwitch;
        private readonly IClock _clock;
        private readonly IConfigStore _configStore;

        public HdrEngine()
        {
            _clock = new SystemClock();
            _hdrSwitch = new WindowsHdrSwitch();
            _configStore = new DiskConfigStore();
            InitializeLogFile();
            Config = _configStore.Load(ConfigPath, this, ConfigPath + ".bak");
            Save();
        }

        public void Start()
        {
            if (_thread is not null) return;
            _stop = false;
            _nextProcessScanMs = 0;
            _thread = new Thread(Run) { Name = "HdrEngine", IsBackground = true };
            _thread.Start();
        }

        public void ApplyBrightnessControlSettings()
        {
            var brightness = Read(config => config.Brightness);
            if (brightness == null || !brightness.Enabled)
            {
                TvCli.Shutdown();
                return;
            }

            TvCli.Configure(brightness.TvIp);
        }

        public void Stop()
        {
            _stop = true;
            _wake.Set();
            _thread?.Join(1000);
            _thread = null;
        }

        public void InvalidateHdrState(bool resumed = false)
        {
            if (resumed) Interlocked.Exchange(ref _hdr.DisplayEventMs, _clock.NowMs);
            Interlocked.Exchange(ref _forceHdrQuery, 1);
            _wake.Set();
        }

        public void NotifyForegroundChanged() => _wake.Set();

        private void Run()
        {
            while (!_stop)
            {
                try
                {
                    var snapshot = GetSnapshot();
                    Tick(snapshot);
                }
                catch (Exception ex)
                {
                    Log("ERROR", $"引擎错误：{ex.Message}");
                }

                long now = _clock.NowMs;
                _wake.WaitOne(NextWakeTimeoutMs(now));
            }
        }

        private int NextWakeTimeoutMs(long now)
        {
            long due = long.MaxValue;
            if (_nextProcessScanMs > 0 && _nextProcessScanMs < due) due = _nextProcessScanMs;
            if (_nextExternalCheckMs > 0 && _nextExternalCheckMs < due) due = _nextExternalCheckMs;
            if (_decision.SdrFallbackAtMs > 0 && _decision.SdrFallbackAtMs < due) due = _decision.SdrFallbackAtMs;
            if (_brightness.NextAttemptMs > 0 && _brightness.NextAttemptMs < due) due = _brightness.NextAttemptMs;
            if (_brightness.VerifyAtMs > 0 && _brightness.VerifyAtMs < due) due = _brightness.VerifyAtMs;

            if (due == long.MaxValue) return FallbackWaitMs;
            int remaining = (int)(due - now);
            if (remaining <= 0) return 0;
            return Math.Min(FallbackWaitMs, remaining);
        }

        private Snapshot GetSnapshot()
        {
            var snapshot = _snapshot;
            if (snapshot != null) return snapshot;
            lock (Sync)
            {
                snapshot = _snapshot ??= new Snapshot(Config);
                return snapshot;
            }
        }

        private void InvalidateSnapshot()
        {
            _snapshot = null;
            _wake.Set();
        }

        private void Tick(Snapshot snapshot)
        {
            long now = _clock.NowMs;

            if (!ReferenceEquals(snapshot, _lastSnapshot))
            {
                _lastSnapshot = snapshot;
                _nextProcessScanMs = 0;
            }

            var (procName, _, isFullscreen, procId) = WindowDetector.GetActiveWindowInfo();
            _foregroundProcess = procName;
            _foregroundFullscreen = isFullscreen;

            UpdateForegroundProgram(snapshot, procName, procId);

            RefreshHdrState(now);

            if (now >= _nextProcessScanMs)
            {
                ScanRunningPrograms(snapshot);
                _nextProcessScanMs = now + ProcessScanPeriodMs;
            }

            if (!Paused)
                Decide(snapshot, now);

            UpdateAppBrightness(snapshot);

            Status = new EngineStatus
            {
                HdrOn = _hdrAny,
                Paused = Paused,
                BrightnessOwner = _brightness.Owner
            };
            if (!_statusEmitted || Status.HdrOn != _lastHdrOn || Status.Paused != _lastPaused)
            {
                _lastHdrOn = Status.HdrOn;
                _lastPaused = Status.Paused;
                _statusEmitted = true;
                StatusChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        private void UpdateForegroundProgram(Snapshot snapshot, string processName, int processId)
        {
            if (!string.IsNullOrEmpty(processName) && !IsSelf(processName))
            {
                _contentProcess = processName;
                _contentProcessId = processId;
            }

            var match = snapshot.Programs.MatchProcess(_contentProcess, _contentProcessId);
            _contentProgram = match.Program;

            if (match.Kind is ProgramMatchKind.ExePath or ProgramMatchKind.Product)
                LogIdentityMatch(_contentProcess, match);
        }

        private static bool IsSelf(string processName) =>
            processName.Equals(SelfProcessName, StringComparison.OrdinalIgnoreCase);

        private void LogIdentityMatch(string processName, ProgramMatch match)
        {
            string entry = match.Program?.Entry ?? string.Empty;
            string key = string.Concat(processName, "|", entry);
            lock (_identityLogged)
                if (!_identityLogged.Add(key)) return;

            string how = match.Kind == ProgramMatchKind.ExePath ? "同一个 exe" : "同目录、同产品名";
            Log("LIST", $"'{processName}' 被识别为列表中的 '{entry}'（{how}）– 按该条目处理。");
        }

        private void RefreshHdrState(long now)
        {
            if (Interlocked.Exchange(ref _forceHdrQuery, 0) != 1)
                return;

            bool queried;
            bool supported;
            bool any;
            try
            {
                queried = _hdrSwitch.TryQuery(out supported, out any);
            }
            catch (Exception ex)
            {
                Log("ERROR", $"查询 HDR 状态异常：{ex.Message}");
                Interlocked.Exchange(ref _forceHdrQuery, 1);
                return;
            }

            if (queried)
            {
                if (!_apiLogged && _hdrSwitch.ApiDescription != "未知")
                {
                    _apiLogged = true;
                    string apiName = _hdrSwitch.ApiDescription switch
                    {
                        "modern HDR API (Windows 11 24H2 或更新版本)" => "modern HDR API (Windows 11 24H2 或更新版本)",
                        "classic 高级颜色 API" => "classic 高级颜色 API",
                        _ => _hdrSwitch.ApiDescription
                    };
                    Log("INFO", $"显示控制：{apiName} – {WindowsVersion.Describe()}。");
                }

                if (!supported)
                {
                    if (!_noHdrLogged)
                    {
                        _noHdrLogged = true;
                        Log("INFO", "未检测到支持 HDR 的显示器。");
                    }
                }
                else if (!_firstHdrQueryDone && any)
                    Log("HDR", "HDR 已开启 – 保持现状（本程序只切回自己开启的 HDR）。");

                bool towardOwn = _hdr.ExpectAny.HasValue && any == _hdr.ExpectAny.Value;
                if (towardOwn) _hdr.SwitchConfirmed = true;

                if (_firstHdrQueryDone && any != _hdrAny && !towardOwn &&
                    (_hdr.SwitchConfirmed || now - _decision.LastAttemptMs > ExternalChangeGraceMs))
                    HandleExternalChange(any, now);

                if (!any) _externalHoldProcess = null;

                _firstHdrQueryDone = true;
                if (_hdrAny != any) _hdrChangedMs = now;
                _hdrAny = any;

                if (_verifyOn)
                {
                    _verifyOn = false;
                    if (!any)
                    {
                        Log("ERROR", "HDR 已切换开启，但显示器未报告 HDR 处于活动状态。");
                        RegisterFailure(now);
                    }
                    else
                    {
                        _decision.ConsecutiveFailures = 0;
                    }
                }
            }
        }

        private void HandleExternalChange(bool any, long now)
        {
            string front = string.IsNullOrEmpty(_foregroundProcess) ? ProcessNames.Unknown : _foregroundProcess;
            Log("INFO", $"Windows HDR 在未经本程序的情况下变为 {(any ? "开启" : "关闭")} – 由游戏、Win+Alt+B 或 Windows 设置触发（前台窗口：{front}）。");

            _hdr.OnByApp = false;
            _hdr.ExpectAny = any;
            _hdr.SwitchConfirmed = true;

            if (any && _foregroundFullscreen && !IsSelf(front) &&
                front is not (ProcessNames.Unknown or ProcessNames.Explorer))
            {
                _externalHoldProcess = front;
                _externalEnded = false;
                Log("HDR", $"'{front}' 自行开启了 HDR – 其运行期间保持 HDR 开启。");
                return;
            }

            if (Paused) return;

            bool displayEvent = now - Interlocked.Read(ref _hdr.DisplayEventMs) < DisplayEventGraceMs;
            if (!any && displayEvent) return;

            _hdr.HandOffDemand = _hdr.LastDemand;
            if (any)
                Log("HDR", "HDR 由您或其他程序开启 – 保持开启。本程序只切回自己开启的 HDR。");
            else if (_hdr.LastDemand != "none")
                Log("HDR", $"HDR 由您或其他程序关闭 – 在 {DescribeDemand(_hdr.LastDemand)} 结束前（或下一个游戏 / 视频启动前）不再开启。");
        }

        private void Decide(Snapshot snapshot, long now)
        {
            bool shouldEnableHdr = EvaluateHdrRequirement(_contentProgram, out string reason);
            bool canAttempt = now - _decision.LastAttemptMs >= SwitchSpacingMs && now >= _decision.CooldownUntilMs;

            if (TryForceSdr(shouldEnableHdr, canAttempt)) return;

            if (_externalHoldProcess != null)
            {
                if (now >= _nextExternalCheckMs)
                {
                    _nextExternalCheckMs = now + ExternalHoldCheckMs;
                    if (!ProcessNames.IsRunning(_externalHoldProcess))
                    {
                        Log("HDR", $"'{_externalHoldProcess}' 已关闭 – 切回其自行开启的 HDR。");
                        _externalEndedWhat = _externalHoldProcess;
                        _externalEnded = true;
                        _externalHoldProcess = null;
                    }
                }
                if (_externalHoldProcess != null && !shouldEnableHdr)
                {
                    shouldEnableHdr = true;
                    reason = $"'{_externalHoldProcess}' switched HDR on itself";
                }
            }

            if (!shouldEnableHdr && snapshot.EnableOnProcessStart && _runningGame != null)
            {
                shouldEnableHdr = true;
                reason = $"HDR 游戏已启动 / 正在运行（{_runningGame}）";
            }

            if (_runningGame != null)
                _activeHdrGameProcess = _runningGame;

            string demand;
            if (!shouldEnableHdr) demand = "none";
            else if (_runningGame != null) demand = "game:" + _runningGame;
            else if (_contentProgram is { IsHdr: true } hdrInFront) demand = "game:" + hdrInFront.Entry;
            else if (_externalHoldProcess != null) demand = "ext:" + _externalHoldProcess;
            else demand = "focus:" + _contentProcess;

            if (HandedOff(demand))
            {
                _decision.SdrFallbackAtMs = -1;
                _externalEnded = false;
                if (_runningGame == null) _activeHdrGameProcess = null;
                return;
            }

            bool owns = _hdr.OnByApp;

            if (shouldEnableHdr)
            {
                _decision.SdrFallbackAtMs = -1;
                _externalEnded = false;
                if (!_hdrAny && canAttempt)
                {
                    string? game = _runningGame ?? (_contentProgram is { IsHdr: true } inFront ? inFront.Entry : null);
                    TurnHdrOn(reason);
                }
                return;
            }

            if (!_hdrAny)
            {
                _activeHdrGameProcess = null;
                _decision.SdrFallbackAtMs = -1;
                _externalEnded = false;
                return;
            }

            if (_activeHdrGameProcess != null && _runningGame == null)
            {
                if (now >= _decision.CooldownUntilMs)
                {
                    string closedGame = _activeHdrGameProcess;
                    _activeHdrGameProcess = null;
                    _decision.SdrFallbackAtMs = -1;
                    if (owns) UndoOwnHdr($"HDR game closed ({closedGame})");
                    else Log("HDR", $"'{closedGame}' 已关闭 – HDR 保持开启（不是本程序开启的）。");
                }
                return;
            }

            if (_externalEnded)
            {
                if (canAttempt)
                {
                    _externalEnded = false;
                    _decision.SdrFallbackAtMs = -1;
                    TurnHdrOff($"'{_externalEndedWhat}' 已关闭（它曾自行开启 HDR）");
                }
                return;
            }

            if (!owns)
            {
                _decision.SdrFallbackAtMs = -1;
                return;
            }

            if (_decision.SdrFallbackAtMs < 0)
            {
                _decision.SdrFallbackAtMs = now + snapshot.FallbackSeconds * 1000L;
            }
            else if (now >= _decision.SdrFallbackAtMs && canAttempt)
            {
                _decision.SdrFallbackAtMs = -1;
                UndoOwnHdr("无 HDR 内容处于活动状态（桌面模式）");
            }
        }

        private bool TryForceSdr(bool hdrAppInFront, bool canAttempt)
        {
            if (hdrAppInFront || _runningGame != null) return false;

            string? sdrApp = _runningSdrApp;
            if (sdrApp == null && _contentProgram is { IsHdr: false } sdrInFront) sdrApp = sdrInFront.Entry;
            if (sdrApp == null) return false;

            _activeHdrGameProcess = null;
            _decision.SdrFallbackAtMs = -1;
            _externalEnded = false;

            if (_hdrAny && canAttempt)
                TurnHdrOff($"'{sdrApp}' 在 SDR 列表中 – HDR 保持关闭");

            return true;
        }

        private void UpdateAppBrightness(Snapshot snapshot)
        {
            if (!snapshot.BrightnessEnabled)
            {
                _brightness.Owner = null;
                _brightness.Started = false;
                _brightness.Pending = false;
                _brightness.HdrKnown = false;
                _brightness.VerifyAtMs = 0;
                return;
            }

            long now = _clock.NowMs;
            var owner = ResolveBrightnessOwner(snapshot);
            string? app = owner?.Entry;
            int brightness = snapshot.BrightnessFor(owner);

            bool firstCheck = !_brightness.Started;
            _brightness.Started = true;

            bool targetChanged = firstCheck || brightness != _brightness.Value ||
                                 !string.Equals(app, _brightness.Owner, StringComparison.OrdinalIgnoreCase);

            if (targetChanged)
            {
                _brightness.Owner = app;
                _brightness.Value = brightness;

                if (firstCheck && app == null) return;

                ScheduleBrightnessWrite(now);
            }

            if (_brightness.HdrKnown && _brightness.AppliedOnHdr != _hdrAny)
            {
                ScheduleBrightnessWrite(now);
                ScheduleBrightnessVerify(now);
            }

            if (_brightness.Applying || _brightness.Verifying) return;

            if (_brightness.Pending && now >= _brightness.NextAttemptMs &&
                now - _hdrChangedMs >= BrightnessSettleAfterHdrMs)
            {
                _brightness.Pending = false;
                _brightness.Applying = true;
                _brightness.AppliedOnHdr = _hdrAny;
                _brightness.HdrKnown = true;
                ScheduleBrightnessVerify(now);
                StartBrightnessWrite(brightness, app);
                return;
            }

            if (_brightness.VerifyAtMs > 0 && now >= _brightness.VerifyAtMs && !_brightness.Pending &&
                _brightness.HdrKnown && _brightness.AppliedOnHdr == _hdrAny)
            {
                _brightness.VerifyAtMs = 0;
                _brightness.Verifying = true;
                _ = Task.Run(() => VerifyBrightnessAsync(brightness, app));
            }
        }

        private void ScheduleBrightnessVerify(long now)
        {
            if (now - _hdrChangedMs >= BrightnessVerifyAfterHdrMs) return;
            _brightness.VerifyAtMs = Math.Max(_brightness.VerifyAtMs, _hdrChangedMs + BrightnessVerifyAfterHdrMs);
        }

        private void ScheduleBrightnessWrite(long now)
        {
            _brightness.Pending = true;
            _brightness.Attempts = 0;
            _brightness.NextAttemptMs = now;
            _brightness.HdrKnown = false;
        }

        private void StartBrightnessWrite(int brightness, string? app)
        {
            Log("BRIGHT", $"{(app == null ? "桌面" : $"'{app}'")} – 亮度 {brightness}");
            _ = Task.Run(() => WriteBrightnessAsync(brightness, app));
        }

        private async Task WriteBrightnessAsync(int brightness, string? app)
        {
            TvResult result = await RunTvCommandAsync(() => TvCli.SetBrightnessAsync(brightness)).ConfigureAwait(false);
            _brightness.Applying = false;
            if (!IsSameTarget(brightness, app)) return;

            if (result.Success)
            {
                _brightness.Attempts = 0;
                return;
            }

            _brightness.Attempts++;
            if (_brightness.Attempts >= BrightnessMaxAttempts)
            {
                Log("ERROR", $"亮度 {brightness} 连续 {BrightnessMaxAttempts} 次未被电视接受（{result.Detail}）– 本轮不再重试，下次切换时再设置。");
                return;
            }

            _brightness.Pending = true;
            _brightness.NextAttemptMs = _clock.NowMs + (long)BrightnessRetryDelayMs * _brightness.Attempts;
            Log("ERROR", $"设置亮度 {brightness} 失败：{result.Detail} – {BrightnessRetryDelayMs * _brightness.Attempts / 1000} 秒后重试" +
                         $"（{_brightness.Attempts}/{BrightnessMaxAttempts}）。");
        }

        private async Task VerifyBrightnessAsync(int brightness, string? app)
        {
            TvResult result = await RunTvCommandAsync(() => TvCli.ReadCurrentBrightnessAsync()).ConfigureAwait(false);
            _brightness.Verifying = false;
            if (!result.Success || result.Brightness == brightness) return;
            if (!IsSameTarget(brightness, app)) return;

            Log("BRIGHT", $"电视在新图像模式下用了自己的亮度 {result.Brightness}（期望 {brightness}）– 重新写入。");
            ScheduleBrightnessWrite(_clock.NowMs);
        }

        private static async Task<TvResult> RunTvCommandAsync(Func<Task<TvResult>> command)
        {
            try
            {
                return await command().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                return new TvResult(false, ex.Message);
            }
        }

        private bool IsSameTarget(int brightness, string? app) =>
            brightness == _brightness.Value &&
            string.Equals(app, _brightness.Owner, StringComparison.OrdinalIgnoreCase);

        private ListedProgram? ResolveBrightnessOwner(Snapshot snapshot)
        {
            if (_runningGame == null) return _contentProgram;

            return snapshot.Programs.Match(_runningGame) ?? new ListedProgram { Entry = _runningGame, IsHdr = true };
        }

        private bool HandedOff(string demand)
        {
            _hdr.LastDemand = demand;
            if (_hdr.HandOffDemand == null) return false;
            if (string.Equals(demand, _hdr.HandOffDemand, StringComparison.OrdinalIgnoreCase)) return true;
            _hdr.HandOffDemand = null;
            Log("HDR", $"自动切换重新接管（{(demand == "none" ? "您的列表中已无活动项目" : DescribeDemand(demand))}）。");
            return false;
        }

        private static string DescribeDemand(string demand)
        {
            int colon = demand.IndexOf(':');
            string kind = colon >= 0 ? demand[..colon] : demand;
            string what = colon >= 0 && colon + 1 < demand.Length
                ? demand[(colon + 1)..]
                : string.Empty;
            return kind switch
            {
                "game" or "ext" or "focus" => $"'{what}'",
                "follow" => $"由 '{what}' 启动的游戏",
                _ => "此项目"
            };
        }

        private void UndoOwnHdr(string reason) => TurnHdrOff(reason);

        private void TurnHdrOn(string reason)
        {
            long now = _clock.NowMs;
            _decision.LastAttemptMs = now;
            Log("HDR", $"开启 HDR – {reason}");

            HdrSwitchResult result;
            try
            {
                result = _hdrSwitch.Set(true);
            }
            catch (Exception ex)
            {
                Log("ERROR", $"开启 HDR 时发生异常：{ex.Message}");
                result = HdrSwitchResult.Failure("开启 HDR 时发生异常：" + ex.Message);
            }
            if (result.Ok)
            {
                _hdr.OnByApp = true;
                _hdrAny = true;
                _hdrChangedMs = now;
                _verifyOn = true;
                _hdr.ExpectAny = true;
                _hdr.SwitchConfirmed = false;
            }
            else
            {
                Log("ERROR", result.Error);
            }
            AfterSwitch(result.Ok, now);
        }

        private void TurnHdrOff(string reason)
        {
            long now = _clock.NowMs;
            _decision.LastAttemptMs = now;
            Log("SDR", $"切换到 SDR – {reason}");

            HdrSwitchResult result;
            try
            {
                result = _hdrSwitch.Set(false);
            }
            catch (Exception ex)
            {
                Log("ERROR", $"切换到 SDR 时发生异常：{ex.Message}");
                result = HdrSwitchResult.Failure("切换到 SDR 时发生异常：" + ex.Message);
            }
            if (result.Ok)
            {
                _hdr.OnByApp = false;
                _hdr.ExpectAny = false;
                _hdr.SwitchConfirmed = false;
                _hdrAny = false;
                _hdrChangedMs = now;
                _verifyOn = false;
            }
            else
            {
                Log("ERROR", result.Error);
            }
            AfterSwitch(result.Ok, now);
        }

        private void AfterSwitch(bool ok, long now)
        {
            if (ok)
            {
                if (!_verifyOn) _decision.ConsecutiveFailures = 0;
                return;
            }

            RegisterFailure(now);
        }

        private void RegisterFailure(long now)
        {
            if (++_decision.ConsecutiveFailures >= FailuresBeforeCooldown)
            {
                _decision.ConsecutiveFailures = 0;
                _decision.CooldownUntilMs = now + FailureCooldownMs;
                Log("ERROR", $"HDR 切换连续失败 {FailuresBeforeCooldown} 次 – 暂停自动尝试 {FailureCooldownMs / 1000} 秒。");
            }
        }

        private static bool EvaluateHdrRequirement(ListedProgram? front, out string reason)
        {
            reason = string.Empty;
            if (front is not { IsHdr: true }) return false;

            reason = $"HDR 游戏 / 应用在前台（{front.Entry}）";
            return true;
        }

        #region State Classes

        private sealed class BrightnessState
        {
            public string? Owner;
            public int Value;
            public bool Started;
            public bool Pending;
            public bool Applying;
            public bool Verifying;
            public bool HdrKnown;
            public bool AppliedOnHdr;
            public int Attempts;
            public long NextAttemptMs;
            public long VerifyAtMs;
        }

        private sealed class HdrState
        {
            public bool OnByApp;
            public string? HandOffDemand;
            public string LastDemand = string.Empty;
            public bool? ExpectAny;
            public bool SwitchConfirmed;
            public long DisplayEventMs;
        }

        private sealed class DecisionState
        {
            public long SdrFallbackAtMs = -1;
            public long LastAttemptMs = NeverHappenedMs;
            public long CooldownUntilMs;
            public int ConsecutiveFailures;
        }

        #endregion
    }
}

