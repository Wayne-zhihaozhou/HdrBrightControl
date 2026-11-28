using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace HdrBrightControl
{
    internal sealed class SingleInstance : IDisposable
    {
        private const string MutexName = @"Local\HdrBrightControl.SingleInstance";
        private const string ActivationEventName = @"Local\HdrBrightControl.Activate";
        private const int ActivationSignalIndex = 0;
        private const int AnyProcessId = -1;

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool AllowSetForegroundWindow(int processId);

        private readonly Mutex _mutex;
        private readonly EventWaitHandle _activationSignal;
        private readonly ManualResetEvent _shutdownSignal = new(false);

        private Control? _dispatcher;
        private Action? _showWindow;
        private Thread? _listener;

        private SingleInstance(Mutex mutex, EventWaitHandle activationSignal)
        {
            _mutex = mutex;
            _activationSignal = activationSignal;
        }

        public static SingleInstance? TryStartPrimary()
        {
            var mutex = new Mutex(false, MutexName);
            if (!TryTakeOwnership(mutex))
            {
                mutex.Dispose();
                RequestShowWindowFromRunningCopy();
                return null;
            }

            return new SingleInstance(mutex, new EventWaitHandle(false, EventResetMode.AutoReset, ActivationEventName));
        }

        public void ListenForActivationRequests(Control dispatcher, Action showWindow)
        {
            _dispatcher = dispatcher;
            _showWindow = showWindow;

            _listener = new Thread(Listen) { IsBackground = true, Name = "ActivationListener" };
            _listener.Start();
        }

        private static bool TryTakeOwnership(Mutex mutex)
        {
            try
            {
                return mutex.WaitOne(TimeSpan.Zero);
            }
            catch (AbandonedMutexException)
            {
                return true;
            }
        }

        private static void RequestShowWindowFromRunningCopy()
        {
            AllowSetForegroundWindow(AnyProcessId);

            try
            {
                using var signal = EventWaitHandle.OpenExisting(ActivationEventName);
                signal.Set();
            }
            catch (WaitHandleCannotBeOpenedException)
            {
                return;
            }
        }

        private void Listen()
        {
            var signals = new WaitHandle[] { _activationSignal, _shutdownSignal };

            while (WaitHandle.WaitAny(signals) == ActivationSignalIndex)
                DispatchShowWindow();
        }

        private void DispatchShowWindow()
        {
            Control? dispatcher = _dispatcher;
            Action? showWindow = _showWindow;
            if (dispatcher is null || showWindow is null) return;

            try
            {
                if (dispatcher.IsHandleCreated && !dispatcher.IsDisposed)
                    dispatcher.BeginInvoke(showWindow);
            }
            catch (InvalidOperationException)
            {
                return;
            }
        }

        public void Dispose()
        {
            _shutdownSignal.Set();
            _listener?.Join();

            _activationSignal.Dispose();
            _shutdownSignal.Dispose();
            _mutex.ReleaseMutex();
            _mutex.Dispose();
        }
    }
}

