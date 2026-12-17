using System;
using System.IO;

namespace SoundManager
{
    internal static class Log
    {
        private const long MaxBytes = 1024 * 1024;
        private static readonly object Sync = new object();
        private static readonly string FilePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SoundManager",
            "soundmanager.log");

        public static void Info(string format, params object[] args)
        {
            Write(string.Format(format, args));
        }

        public static void Error(Exception exception)
        {
            Write(exception.ToString());
        }

        private static void Write(string message)
        {
            Console.WriteLine(message);
            try
            {
                lock (Sync)
                {
                    var directory = Path.GetDirectoryName(FilePath);
                    if (!Directory.Exists(directory))
                    {
                        Directory.CreateDirectory(directory);
                    }
                    if (File.Exists(FilePath) && new FileInfo(FilePath).Length > MaxBytes)
                    {
                        File.Delete(FilePath);
                    }
                    File.AppendAllText(
                        FilePath,
                        string.Format("{0:yyyy-MM-dd HH:mm:ss.fff} {1}{2}", DateTime.Now, message, Environment.NewLine));
                }
            }
            catch
            {
                // A broken log must never take the app down.
            }
        }
    }
}