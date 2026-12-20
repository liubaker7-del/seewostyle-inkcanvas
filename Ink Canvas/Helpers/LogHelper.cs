using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Ink_Canvas.Helpers
{
    class LogHelper
    {
        public static string LogFile = "Log.txt";
        private const int RetentionDays = 21;
        private static readonly object _logLock = new object();
        private static DateTime _lastPruneDate = DateTime.MinValue;

        public static void NewLog(string str)
        {
            WriteLogToFile(str, LogType.Info);
        }

        public static void NewLog(Exception ex)
        {
            if (ex == null) return;
            WriteLogToFile(ex.ToString(), LogType.Error);
        }

        public static void NewLog(string context, Exception ex)
        {
            if (ex == null) return;
            WriteLogToFile(string.IsNullOrEmpty(context) ? ex.ToString() : $"{context}: {ex}", LogType.Error);
        }

        public static void WriteLogToFile(string str, LogType logType = LogType.Info)
        {
            // 仅保留报错日志以节省空间
            if (logType != LogType.Error) return;

            lock (_logLock)
            {
                try
                {
                    if (!Directory.Exists(App.RootPath))
                    {
                        Directory.CreateDirectory(App.RootPath);
                    }

                    var file = Path.Combine(App.RootPath, LogFile);
                    var today = DateTime.Today;
                    if (_lastPruneDate != today)
                    {
                        _lastPruneDate = today;
                        PruneOldLogs(file);
                    }

                    using (var sw = new StreamWriter(file, true, Encoding.UTF8))
                    {
                        sw.WriteLine(string.Format("{0} [Error] {1}", DateTime.Now.ToString("O"), str));
                    }
                }
                catch { }
            }
        }

        private static void PruneOldLogs(string filePath)
        {
            if (!File.Exists(filePath)) return;

            try
            {
                var cutoff = DateTime.Now.AddDays(-RetentionDays);
                var lines = File.ReadAllLines(filePath, Encoding.UTF8);
                var kept = new List<string>(lines.Length);
                bool keepCurrentEntry = false;
                bool removedAny = false;

                foreach (var line in lines)
                {
                    if (TryExtractTimestamp(line, out DateTime entryTime))
                    {
                        keepCurrentEntry = entryTime >= cutoff;
                        if (keepCurrentEntry) kept.Add(line);
                        else removedAny = true;
                    }
                    else
                    {
                        // 多行异常堆栈跟随上一条日志记录的保留/删除状态
                        if (keepCurrentEntry) kept.Add(line);
                        else removedAny = true;
                    }
                }

                if (removedAny)
                {
                    File.WriteAllLines(filePath, kept, Encoding.UTF8);
                }
            }
            catch { }
        }

        private static bool TryExtractTimestamp(string line, out DateTime timestamp)
        {
            timestamp = DateTime.MinValue;
            if (string.IsNullOrEmpty(line)) return false;

            int sepIdx = line.IndexOf(" [", StringComparison.Ordinal);
            if (sepIdx <= 0) return false;

            string tsPart = line.Substring(0, sepIdx);
            return DateTime.TryParse(tsPart, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.RoundtripKind, out timestamp);
        }

        public enum LogType
        {
            Info,
            Trace,
            Error,
            Event
        }
    }
}
