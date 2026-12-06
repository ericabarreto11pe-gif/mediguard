using System;
using System.Collections.Generic;
using UnityEngine;

namespace MediGuard.Core
{
    public enum LogLevel { Info, Success, Warning, Error }

    /// <summary>A single line of the event log.</summary>
    public readonly struct LogEntry
    {
        public readonly DateTime time;
        /// <summary>Who emitted it: ROBOT, QNX, UNITY, NURSE, PATIENT, FAULT...</summary>
        public readonly string source;
        public readonly LogLevel level;
        public readonly string message;

        public LogEntry(string source, LogLevel level, string message)
        {
            time = DateTime.Now;
            this.source = source;
            this.level = level;
            this.message = message;
        }

        public override string ToString() => $"{time:HH:mm:ss.fff} [{source}] {message}";
    }

    /// <summary>
    /// Central event log (displayed by the robot/QNX panel).
    /// Static so it can be reached from anywhere without a scene reference.
    /// </summary>
    public static class EventLog
    {
        public const int MaxEntries = 300;
        private static readonly List<LogEntry> _entries = new();

        public static IReadOnlyList<LogEntry> Entries => _entries;

        /// <summary>Raised for every new entry (on the main thread).</summary>
        public static event Action<LogEntry> OnLog;

        public static void Log(string source, string message, LogLevel level = LogLevel.Info)
        {
            var e = new LogEntry(source, level, message);
            _entries.Add(e);
            if (_entries.Count > MaxEntries) _entries.RemoveAt(0);

            string line = $"[MediGuard][{source}] {message}";
            if (level == LogLevel.Error) Debug.LogWarning(line); else Debug.Log(line);
            OnLog?.Invoke(e);
        }

        public static void Clear() => _entries.Clear();

        // Statics survive between two Play sessions when domain reload is disabled.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            _entries.Clear();
            OnLog = null;
        }
    }
}
