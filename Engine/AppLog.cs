using System;
using System.IO;

namespace HdrBrightControl
{
    public sealed partial class HdrEngine : IAppLog
    {
        private const long MaxLogBytes = 2_000_000;
        private const int LogRotationCheckEvery = 200;

        private static readonly object FileLogLock = new();
        private static int _fileLogWrites;

        private void InitializeLogFile()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
                if (File.Exists(LogPath) && new FileInfo(LogPath).Length > MaxLogBytes)
                    File.Move(LogPath, Path.ChangeExtension(LogPath, ".old.txt"), overwrite: true);
            }
            catch { }
        }

        public void Log(string tag, string message)
        {
            string line = $"[{DateTime.Now:HH:mm:ss}] {tag,-6} {message}";
            WriteFileLog(line);
        }

        public void WriteLine(string line)
        {
            WriteFileLog(line);
        }

        public static void WriteFileLog(string line)
        {
            try
            {
                lock (FileLogLock)
                {
                    if (++_fileLogWrites % LogRotationCheckEvery == 0 && File.Exists(LogPath) &&
                        new FileInfo(LogPath).Length > MaxLogBytes)
                        File.Move(LogPath, Path.ChangeExtension(LogPath, ".old.txt"), overwrite: true);
                    File.AppendAllText(LogPath, $"{DateTime.Now:yyyy-MM-dd} {line}{Environment.NewLine}");
                }
            }
            catch { }
        }
    }
}
