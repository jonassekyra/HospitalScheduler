// Author: Jonáš Sekyra
// School Project: Hospital Shift Scheduler (SPŠE Ječná)

using System.Text;

namespace HospitalScheduler.Engine;

/// <summary>
/// Provides crash-safe append-only disk logging for worker thread activity (AutoFlush)
/// while keeping a bounded in-memory buffer for live display in the GUI.
/// </summary>
public sealed class AuditLogger : IDisposable
{
    private readonly object _writeLock = new();
    private readonly StreamWriter _writer;
    private readonly Queue<string> _recentLines = new();
    private readonly int _maxRecentLines;
    private bool _disposed;

    public string LogFilePath { get; }

    public AuditLogger(string runId, int maxRecentLines = 150)
    {
        _maxRecentLines = maxRecentLines;
        string logDir = Path.Combine(AppContext.BaseDirectory, "logs");
        Directory.CreateDirectory(logDir);

        LogFilePath = Path.Combine(logDir, $"run_{runId}.log");

        // FileShare.Read allows inspecting the log file externally while the solver is running
        var stream = new FileStream(LogFilePath, FileMode.Append, FileAccess.Write, FileShare.Read);
        _writer = new StreamWriter(stream, Encoding.UTF8) { AutoFlush = true };
    }

    public void Log(string actor, string eventType, string message)
    {
        string line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} | PID:{Environment.ProcessId} | {actor,-10} | {eventType,-10} | {message}";

        lock (_writeLock)
        {
            if (_disposed) return;

            _writer.WriteLine(line);

            _recentLines.Enqueue(line);
            while (_recentLines.Count > _maxRecentLines)
                _recentLines.Dequeue();
        }
    }

    public List<string> GetRecentLines()
    {
        lock (_writeLock)
        {
            return _recentLines.ToList();
        }
    }

    public void Dispose()
    {
        lock (_writeLock)
        {
            if (_disposed) return;
            _disposed = true;
            _writer.Flush();
            _writer.Dispose();
        }
    }
}