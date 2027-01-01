// Author: Jonáš Sekyra
// School Project: Hospital Shift Scheduler (SPŠE Ječná)

namespace HospitalScheduler.Engine;

public enum EngineState
{
    Idle,
    Running,
    Paused,
    Completed,
    Stopped,
    Failed
}

public sealed record WorkUnit(int TaskId, int[] PrefixTeamIndices);

public sealed record SolutionRecord(int Score, int[] TeamIndices);

public sealed record ReadableDay(int Day, int DayOfWeek, List<string> DayShift, List<string> NightShift);

public sealed record ReadableSolution(int Score, List<ReadableDay> Days);

public sealed class WorkerStatus
{
    public int WorkerId { get; init; }
    public string State { get; set; } = "Idle";
    public int? CurrentTaskId { get; set; }
    public long ExploredNodes { get; set; }
    public long SolutionsFound { get; set; }
    public DateTime LastActivity { get; set; } = DateTime.Now;
}

public sealed class SolverSnapshot
{
    public string RunId { get; init; } = "";
    public string State { get; init; } = "Idle";
    public string StopReason { get; init; } = "";
    public double ElapsedSeconds { get; init; }
    public long TotalSolutions { get; init; }
    public long ExploredNodes { get; init; }
    public int CompletedTasks { get; init; }
    public int TotalTasks { get; init; }
    public long[] BacktrackHeatmap { get; init; } = [];
    public List<WorkerStatus> Workers { get; init; } = [];
    public List<string> RecentLogs { get; init; } = [];
    public string LogFilePath { get; init; } = "";
    public PreflightReport? Preflight { get; init; }
    public int StoredSolutionsCount { get; init; }
}