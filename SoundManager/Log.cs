using System;
using System.Collections.Concurrent;
using System.IO;
using System.Threading;

namespace SoundManager
{
    internal static class Log
    {
        private const long MaxBytes = 1024 * 1024;
        private const int ConsoleQueueCapacity = 2000;
        private static readonly object Sync = new object();
        private static readonly BlockingCollection<string> ConsoleQueue =
            new BlockingCollection<string>(ConsoleQueueCapacity);
        private static readonly string FilePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SoundManager",
            "soundmanager.log");

        static Log()
        {
            var writer = new Thread(() =>
            {
                foreach (var line in ConsoleQueue.GetConsumingEnumerable())
                {
                    Console.WriteLine(line);
                }
            })
            { IsBackground = true };
            writer.Start();
        }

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
            var stamped = string.Format("{0:yyyy-MM-dd HH:mm:ss.fff} {1}", DateTime.Now, message);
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
                    File.AppendAllText(FilePath, stamped + Environment.NewLine);
                }
            }
            catch
            {
                // A broken log must never take the app down.
            }

            // Console is best-effort: a frozen console host must never block callers
            ConsoleQueue.TryAdd(stamped);
        }
    }
}