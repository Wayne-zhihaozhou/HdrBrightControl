using System;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace HdrBrightControl
{
    public static class ProcessPaths
    {
        private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
        private const int PathBufferSize = 1024;

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint desiredAccess, bool inheritHandle, uint processId);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool QueryFullProcessImageName(IntPtr process, uint flags, StringBuilder exeName, ref uint size);

        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr handle);

        public static string? TryGetExePath(int processId)
        {
            if (processId <= 0) return null;

            IntPtr handle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)processId);
            if (handle == IntPtr.Zero) return null;

            try
            {
                var buffer = new StringBuilder(PathBufferSize);
                uint size = (uint)buffer.Capacity;
                return QueryFullProcessImageName(handle, 0, buffer, ref size) ? buffer.ToString(0, (int)size) : null;
            }
            finally
            {
                CloseHandle(handle);
            }
        }
    }

    public static class ProcessNames
    {
        public const string Explorer = "explorer";
        public const string SearchHost = "searchhost";
        public const string Unknown = "unknown";

        public static bool IsShell(string processName) =>
            processName is Explorer or SearchHost;

        public static bool IsRunning(string processName)
        {
            try
            {
                var processes = System.Diagnostics.Process.GetProcessesByName(processName);
                foreach (var process in processes) process.Dispose();
                return processes.Length > 0;
            }
            catch
            {
                return false;
            }
        }
    }

    public static class WindowsVersion
    {
        private const int WINDOWS_11_BUILD = 22000;

        private static string? _cached;

        public static string Describe()
        {
            if (_cached != null) return _cached;
            string result;
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
                string display = (key?.GetValue("DisplayVersion") as string ?? string.Empty).Trim();
                string buildText = (key?.GetValue("CurrentBuild") as string ?? string.Empty).Trim();
                object? ubr = key?.GetValue("UBR");
                int build = int.TryParse(buildText, out int parsed) ? parsed : Environment.OSVersion.Version.Build;
                string name = build >= WINDOWS_11_BUILD ? "Windows 11" : "Windows 10";
                string fullBuild = ubr is int updateBuild ? $"{build}.{updateBuild}" : build.ToString();
                result = display.Length > 0 ? $"{name} {display} (build {fullBuild})" : $"{name} (build {fullBuild})";
            }
            catch
            {
                result = $"Windows (build {Environment.OSVersion.Version.Build})";
            }
            return _cached = result;
        }
    }
}

