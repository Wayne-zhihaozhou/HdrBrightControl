using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace HdrBrightControl
{
    internal sealed class FrameLoop : IDisposable
    {
        private const int CompositionOffDelayMs = 4;

        [DllImport("dwmapi.dll")]
        private static extern int DwmFlush();

        private readonly Control _owner;
        private readonly Action _frame;
        private readonly object _gate = new();
        private volatile bool _running;
        private Thread? _thread;

        public FrameLoop(Control owner, Action frame)
        {
            _owner = owner;
            _frame = frame;
        }

        public bool IsRunning => _running;

        public void Start()
        {
            lock (_gate)
            {
                _running = true;
                if (_thread != null) return;

                _thread = new Thread(Loop) { IsBackground = true, Name = "FrameLoop" };
                _thread.Start();
            }
        }

        public void Stop() => _running = false;

        private void Loop()
        {
            while (true)
            {
                lock (_gate)
                {
                    if (!_running)
                    {
                        _thread = null;
                        return;
                    }
                }

                if (DwmFlush() != 0) Thread.Sleep(CompositionOffDelayMs);

                try
                {
                    if (_owner.IsDisposed || !_owner.IsHandleCreated)
                    {
                        _running = false;
                        continue;
                    }
                    _owner.Invoke(_frame);
                }
                catch
                {
                    _running = false;
                }
            }
        }

        public void Dispose() => _running = false;
    }
}

