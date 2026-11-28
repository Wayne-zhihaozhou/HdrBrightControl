using System;
using System.Collections.Generic;
using System.Management;
using System.Threading;

namespace HdrBrightControl
{
    /// <summary>Wakes the engine when a tracked program starts or exits. This is the event-driven replacement for the
    /// old 1-second process poll: no timer drives it, only WMI Win32_Process create/delete events.</summary>
    public interface IProcessEventWatcher : IDisposable
    {
        void Start(Action<string, int> onProcessEvent);
    }

    /// <summary>Watches Win32_Process for creation and deletion via a WMI/WQL subscription. Each event carries the new
    /// process Name (and Handle = PID) in NewEvent.Properties, so no polling or re-enumeration is needed to react.</summary>
    internal sealed class ManagementProcessEventWatcher : IProcessEventWatcher
    {
        private const string Win32Process = "Win32_Process";

        private readonly List<ManagementEventWatcher> _watchers = new();
        private Action<string, int>? _handler;

        public void Start(Action<string, int> onProcessEvent)
        {
            if (_watchers.Count > 0) return;
            _handler = onProcessEvent;
            foreach (var isCreation in new[] { true, false })
            {
                string eventClass = isCreation ? "__InstanceCreationEvent" : "__InstanceDeletionEvent";
                // SELECT the instance fields we need so NewEvent.Properties exposes them. Default scope is .\root\cimv2
                // on the local machine, which is all we need.
                string query = "SELECT Name, Handle FROM " + eventClass + " WHERE TargetInstance ISA '" + Win32Process + "'";
                var watcher = new ManagementEventWatcher(new WqlEventQuery(query));
                watcher.EventArrived += OnEventArrived;
                watcher.Start();
                _watchers.Add(watcher);
            }
        }

        private void OnEventArrived(object? sender, EventArrivedEventArgs e)
        {
            var handler = Volatile.Read(ref _handler);
            if (handler is null) return;
            try
            {
                var evt = e.NewEvent as ManagementBaseObject;
                if (evt == null) return;

                string? name = ReadProp(evt, "Name")?.ToString();
                if (string.IsNullOrEmpty(name)) return;

                object? handle = ReadProp(evt, "Handle");
                int pid = 0;
                if (handle is not null && int.TryParse(handle.ToString(), out var parsedPid)) pid = parsedPid;

                handler(name, pid);
            }
            catch
            {
                // A malformed or late event must never tear down the subscription.
            }
        }

        private static object? ReadProp(ManagementBaseObject evt, string key)
        {
            try
            {
                return evt.Properties[key].Value;
            }
            catch
            {
                return null;
            }
        }

        public void Dispose()
        {
            foreach (var w in _watchers)
            {
                w.EventArrived -= OnEventArrived;
                try { w.Stop(); } catch { /* best effort */ }
                w.Dispose();
            }
            _watchers.Clear();
            Volatile.Write(ref _handler, null);
        }
    }
}