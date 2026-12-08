using System;
using System.Collections.Generic;
using GmTool.Core.Utils;

namespace GmTool.Core.Services
{
    public class LogEntry
    {
        public int id { get; set; }
        public double ts { get; set; }
        public string time { get; set; }
        public string level { get; set; }
        public string source { get; set; }
        public string text { get; set; }
    }

    public static class LogService
    {
        private const int MaxLines = 2000;
        private const int MaxPoll = 400;
        private static readonly object Sync = new object();
        private static readonly List<LogEntry> Lines = new List<LogEntry>();
        private static int _nextId = 1;

        public static LogEntry Append(string text, string level = "info", string source = "")
        {
            string msg = (text ?? string.Empty).Trim();
            if (msg.Length == 0) return null;
            if (msg.Length > 2000) msg = msg.Substring(0, 2000);

            string lvl = (level ?? "info").Trim().ToLowerInvariant();
            if (lvl == "warning") lvl = "warn";
            if (lvl != "info" && lvl != "success" && lvl != "warn" && lvl != "error") lvl = "info";

            DateTime now = DateTime.Now;
            double unixTs = (DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalSeconds;

            lock (Sync)
            {
                var entry = new LogEntry
                {
                    id = _nextId++,
                    ts = unixTs,
                    time = now.ToString("MM-dd HH:mm:ss"),
                    level = lvl,
                    source = (source ?? string.Empty).Trim(),
                    text = msg
                };
                Lines.Add(entry);
                if (Lines.Count > MaxLines)
                {
                    Lines.RemoveRange(0, Lines.Count - MaxLines);
                }
                return entry;
            }
        }

        public static Dictionary<string, object> Poll(int since = 0)
        {
            lock (Sync)
            {
                int start = 0;
                if (Lines.Count > 0)
                {
                    start = Math.Max(0, since - Lines[0].id + 1);
                }
                var selected = new List<LogEntry>();
                int count = Lines.Count - start;
                if (count > 0)
                {
                    int actualStart = count > MaxPoll ? Lines.Count - MaxPoll : start;
                    for (int i = actualStart; i < Lines.Count; i++)
                    {
                        selected.Add(Lines[i]);
                    }
                }
                int next = Lines.Count > 0 ? Lines[Lines.Count - 1].id : since;
                return new Dictionary<string, object>
                {
                    { "lines", selected },
                    { "next", next },
                    { "total", Lines.Count }
                };
            }
        }

        public static Dictionary<string, object> Clear()
        {
            lock (Sync)
            {
                Lines.Clear();
                return new Dictionary<string, object>
                {
                    { "cleared", true },
                    { "next", _nextId - 1 },
                    { "total", 0 }
                };
            }
        }
    }
}
