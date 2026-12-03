using System;
using System.Threading;

namespace HdrBrightControl
{
    public sealed class InputFocusEventArgs : EventArgs
    {
        public string ProcessName { get; init; } = string.Empty;
        public string WindowTitle { get; init; } = string.Empty;
        public string Source { get; init; } = string.Empty;
    }

    /// <summary>
    /// 后台轮询键盘焦点：只在“焦点进入输入框”的边沿触发一次事件，
    /// 焦点持续停留在输入框期间不会重复触发；离开（连续多次未检测到）后才重新武装。
    /// 事件在监控线程上抛出，订阅方需自行切换到 UI 线程。
    /// </summary>
    public sealed class InputFocusMonitor : IDisposable
    {
        private const int PollIntervalMs = 300;
        private const int MissesBeforeRearm = 2;

        private readonly Action<string> _log;
        private readonly Func<bool>? _enabled;
        private readonly object _gate = new();
        private volatile bool _running;
        private Thread? _thread;

        public event EventHandler<InputFocusEventArgs>? InputFocusEntered;

        public InputFocusMonitor(Action<string> log, Func<bool>? enabled = null)
        {
            _log = log;
            _enabled = enabled;
        }

        public void Start()
        {
            lock (_gate)
            {
                _running = true;
                if (_thread != null) return;

                _thread = new Thread(Loop) { IsBackground = true, Name = "InputFocusMonitor" };
                _thread.Start();
            }
        }

        public void Stop() => _running = false;

        public void Dispose() => Stop();

        private void Loop()
        {
            bool armed = true;
            int misses = 0;
            bool? lastEnabled = null;

            while (_running)
            {
                bool enabled = _enabled == null || _enabled();
                if (enabled != lastEnabled)
                {
                    lastEnabled = enabled;
                    _log(enabled ? "开关已开启 – 开始输入框焦点检测。" : "开关已关闭 – 暂停输入框焦点检测。");
                }

                if (enabled)
                {
                    var result = InputFocusDetector.Detect(message => _log(message));

                    if (result.InInputBox)
                    {
                        misses = 0;
                        if (armed)
                        {
                            armed = false;
                            RaiseEntered(result.Source);
                        }
                    }
                    else if (!armed)
                    {
                        // 连续多次未检测到才认为焦点已离开，避免瞬时抖动导致重复触发。
                        if (++misses >= MissesBeforeRearm)
                        {
                            armed = true;
                            _log("焦点已离开输入框 – 等待下一次进入。");
                        }
                    }
                }
                else
                {
                    // 开关关闭：不做检测；重新开启时若焦点已在输入框中可立即触发。
                    armed = true;
                    misses = 0;
                }

                Thread.Sleep(PollIntervalMs);
            }

            lock (_gate)
            {
                _thread = null;
            }
        }

        private void RaiseEntered(string source)
        {
            var (processName, windowTitle, _, _) = WindowDetector.GetActiveWindowInfo();
            _log($"检测到输入框焦点 – 进程 '{processName}'，窗口 '{windowTitle}'（{source}）。");

            try
            {
                InputFocusEntered?.Invoke(this, new InputFocusEventArgs
                {
                    ProcessName = processName,
                    WindowTitle = windowTitle,
                    Source = source
                });
            }
            catch (Exception ex)
            {
                _log("输入焦点通知失败：" + ex.Message);
            }
        }
    }
}
