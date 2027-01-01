// Author: Jonáš Sekyra
// School Project: Hospital Shift Scheduler (SPŠE Ječná)

using System.Collections.Concurrent;
using System.Diagnostics;
using HospitalScheduler.Models;

namespace HospitalScheduler.Engine;

/// <summary>
/// Multi-threaded schedule solver using OS-level Threads, ConcurrentQueue work distribution,
/// ManualResetEventSlim (Pause/Resume), CancellationToken (Stop/Limit/Timeout), and Interlocked counters.
/// </summary>
public sealed class ParallelSolver : IDisposable
{
    private readonly object _lifecycleLock = new();
    private readonly ManualResetEventSlim _pauseEvent = new(true);
    private readonly Stopwatch _stopwatch = new();
    private readonly SolutionStore _solutions = new();

    private CancellationTokenSource? _cts;
    private Thread[] _workers = [];
    private volatile WorkerStatus[] _workerStatuses = [];
    private ConcurrentQueue<WorkUnit> _pendingQueue = new();

    private CompiledProblem? _problem;
    private AuditLogger? _logger;
    private PreflightReport? _lastPreflight;

    private volatile bool _userStopped;
    private EngineState _state = EngineState.Idle;
    private string _runId = "";
    private string _stopReason = "";

    private long _timeoutMs;
    private int _completedTasks;
    private int _totalTasks;
    private int _activeWorkers;
    private volatile long[] _backtrackHeatmap = [];

    public (bool Started, PreflightReport Report, string Message) Start(HospitalConfig config)
    {
        Stop();

        var preflight = PreflightAnalyzer.Analyze(config);
        _lastPreflight = preflight;

        if (!preflight.CanRun)
        {
            lock (_lifecycleLock)
            {
                _problem = null;
                _runId = $"{DateTime.Now:yyyyMMdd_HHmmss}_pid{Environment.ProcessId}";
                _solutions.Reset();
                _completedTasks = 0;
                _totalTasks = 0;
                _backtrackHeatmap = [];
                _workerStatuses = [];
                _stopwatch.Reset();
                _state = EngineState.Failed;
                _stopReason = "Preflight analysis detected unsatisfiable conflicts.";
            }
            return (false, preflight, _stopReason);
        }

        lock (_lifecycleLock)
        {
            _problem = ProblemCompiler.Compile(config);
            _runId = $"{DateTime.Now:yyyyMMdd_HHmmss}_pid{Environment.ProcessId}";
            _logger = new AuditLogger(_runId);
            _logger.Log("MAIN", "START", $"Scenario '{config.Name}', mode={config.Solver.Mode}, workers={config.Solver.WorkerCount}");

            _userStopped = false;
            _solutions.Reset();
            _completedTasks = 0;
            _stopReason = "";
            _backtrackHeatmap = new long[_problem.TotalSlots];
            _stopwatch.Reset();

            var tasks = ScheduleRules.GenerateInitialWorkUnits(_problem);
            _pendingQueue = new ConcurrentQueue<WorkUnit>(tasks);
            _totalTasks = tasks.Count;
            _logger.Log("MAIN", "SPLIT", $"Generated {_totalTasks} independent work units.");

            if (_totalTasks == 0)
            {
                _workerStatuses = [];
                _state = EngineState.Completed;
                _stopReason = "No valid schedule exists.";
                _logger.Log("MAIN", "DONE", _stopReason);
                return (true, preflight, _stopReason);
            }

            LaunchWorkers(config);
            return (true, preflight, "Calculation started.");
        }
    }

    public void Pause()
    {
        lock (_lifecycleLock)
        {
            if (_state != EngineState.Running) return;
            _pauseEvent.Reset();
            _stopwatch.Stop();
            _state = EngineState.Paused;
            _logger?.Log("MAIN", "PAUSE", "Calculation paused by user.");
        }
    }

    public void Resume()
    {
        lock (_lifecycleLock)
        {
            if (_state != EngineState.Paused) return;
            _state = EngineState.Running;
            _stopwatch.Start();
            _pauseEvent.Set();
            _logger?.Log("MAIN", "RESUME", "Calculation resumed by user.");
        }
    }

    public (bool Started, PreflightReport Report, string Message) Restart() =>
        _problem == null
            ? (false, new PreflightReport(), "No active configuration to restart.")
            : Start(_problem.SourceConfig);

    public void Stop()
    {
        lock (_lifecycleLock)
        {
            if (_cts == null) return;

            _userStopped = true;
            if (_state is EngineState.Running or EngineState.Paused)
            {
                _stopReason = "Stopped by user.";
                _state = EngineState.Stopped;
            }

            _logger?.Log("MAIN", "STOP", $"Terminating all worker threads ({_stopReason}).");
            _cts.Cancel();
            _pauseEvent.Set(); // Wake paused workers so they can exit cleanly

            foreach (var t in _workers)
                if (t.IsAlive) t.Join(3000);

            _stopwatch.Stop();
            _cts.Dispose();
            _cts = null;
            _workers = [];
            _logger?.Dispose();
            _logger = null;
        }
    }

    private void LaunchWorkers(HospitalConfig config)
    {
        _timeoutMs = (config.Solver.Mode == SolverMode.Timeout && config.Solver.TimeoutSeconds > 0)
            ? config.Solver.TimeoutSeconds * 1000L
            : 0;

        var cts = new CancellationTokenSource();
        _cts = cts;

        _pauseEvent.Set();
        _state = EngineState.Running;
        _stopwatch.Start();

        int workerCount = Math.Max(1, config.Solver.WorkerCount);
        var threads = new Thread[workerCount];
        var statuses = new WorkerStatus[workerCount];
        _activeWorkers = workerCount;

        for (int i = 0; i < workerCount; i++)
        {
            int id = i + 1;
            var status = new WorkerStatus { WorkerId = id, State = "Starting" };
            statuses[i] = status;

            threads[i] = new Thread(() => RunWorker(id, status, cts.Token))
            {
                Name = $"SolverWorker-{id}",
                IsBackground = true
            };
        }

        // Publish fully initialized arrays before starting threads
        _workerStatuses = statuses;
        _workers = threads;

        foreach (var t in threads)
            t.Start();
    }

    private void RunWorker(int workerId, WorkerStatus status, CancellationToken token)
    {
        try
        {
            WorkerLoop(workerId, status, token);
        }
        catch (OperationCanceledException)
        {
            status.State = "Stopped";
            _logger?.Log($"W{workerId}", "CANCEL", "Worker cleanly terminated via CancellationToken.");
        }
        catch (Exception ex)
        {
            status.State = "Error";
            _logger?.Log($"W{workerId}", "ERROR", ex.Message);
        }
        finally
        {
            status.CurrentTaskId = null;
            status.LastActivity = DateTime.Now;
            if (Interlocked.Decrement(ref _activeWorkers) == 0)
                FinalizeRun();
        }
    }

    private void FinalizeRun()
    {
        if (_userStopped) return;

        _stopwatch.Stop();
        if (string.IsNullOrEmpty(_stopReason))
            _stopReason = "Exhausted all feasible schedules.";

        _state = EngineState.Completed;
        _logger?.Log("MAIN", "DONE", $"{_stopReason} Found {_solutions.TotalCount} solutions in {_stopwatch.Elapsed.TotalSeconds:F2} s.");
    }

    private void WorkerLoop(int workerId, WorkerStatus status, CancellationToken token)
    {
        var p = _problem!;
        string actor = $"W{workerId}";
        _logger?.Log(actor, "START", "Worker thread started.");

        // Thread-local buffers avoid lock contention and false sharing during recursive search
        var assignedTeams = new int[p.TotalSlots];
        var totalShifts = new int[p.DoctorCount];
        var weekTotal = new int[p.DoctorCount, p.WeekCount];
        var weekDay = new int[p.DoctorCount, p.WeekCount];
        var weekNight = new int[p.DoctorCount, p.WeekCount];

        while (!token.IsCancellationRequested)
        {
            WaitIfPaused(actor, status, token);

            if (!_pendingQueue.TryDequeue(out var unit))
            {
                status.State = "Finished";
                _logger?.Log(actor, "FINISH", $"Queue empty. Explored {status.ExploredNodes} nodes, found {status.SolutionsFound} solutions.");
                return;
            }

            status.State = "Running";
            status.CurrentTaskId = unit.TaskId;
            status.LastActivity = DateTime.Now;
            _logger?.Log(actor, "TAKE", $"Picked up task #{unit.TaskId}.");

            Array.Clear(totalShifts);
            Array.Clear(weekTotal);
            Array.Clear(weekDay);
            Array.Clear(weekNight);

            for (int s = 0; s < unit.PrefixTeamIndices.Length; s++)
            {
                int teamIdx = unit.PrefixTeamIndices[s];
                assignedTeams[s] = teamIdx;
                ScheduleRules.ApplyTeamCounters(p, s, p.ValidTeamsPerSlot[s][teamIdx], totalShifts, weekTotal, weekDay, weekNight, +1);
            }

            Backtrack(p, unit.PrefixTeamIndices.Length, assignedTeams, totalShifts, weekTotal, weekDay, weekNight, actor, status, token);

            if (!token.IsCancellationRequested)
                Interlocked.Increment(ref _completedTasks);
        }
    }

    private void WaitIfPaused(string actor, WorkerStatus status, CancellationToken token)
    {
        if (_pauseEvent.IsSet) return;

        status.State = "Paused";
        status.LastActivity = DateTime.Now;
        _logger?.Log(actor, "PAUSED", "Worker waiting for RESUME.");

        _pauseEvent.Wait(token); // Honors CancellationToken so Stop during Pause never deadlocks

        status.State = "Running";
        status.LastActivity = DateTime.Now;
        _logger?.Log(actor, "RESUMED", "Worker resumed execution.");
    }

    private void Backtrack(
        CompiledProblem p, int slot, int[] assignedTeams,
        int[] totalShifts, int[,] weekTotal, int[,] weekDay, int[,] weekNight,
        string actor, WorkerStatus status, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        WaitIfPaused(actor, status, token);

        status.ExploredNodes++;

        if (_timeoutMs > 0 && (status.ExploredNodes & 255) == 0 && _stopwatch.ElapsedMilliseconds >= _timeoutMs)
        {
            _stopReason = $"Time limit reached ({p.SourceConfig.Solver.TimeoutSeconds} s).";
            _cts?.Cancel();
            token.ThrowIfCancellationRequested();
        }

        if (slot == p.TotalSlots)
        {
            if (_solutions.TryAdd(p, assignedTeams, out bool limitReached))
            {
                status.SolutionsFound++;
                if (limitReached)
                {
                    _stopReason = $"Reached target limit of {p.SourceConfig.Solver.LimitCount} valid schedules.";
                    _logger?.Log(actor, "LIMIT", _stopReason);
                    _cts?.Cancel();
                }
            }
            return;
        }

        var teams = p.ValidTeamsPerSlot[slot];
        bool anyValidBranch = false;

        for (int i = 0; i < teams.Length; i++)
        {
            if (token.IsCancellationRequested) return;

            var team = teams[i];
            if (!ScheduleRules.CanAssignTeam(p, slot, team, assignedTeams, totalShifts, weekTotal))
                continue;

            assignedTeams[slot] = i;
            ScheduleRules.ApplyTeamCounters(p, slot, team, totalShifts, weekTotal, weekDay, weekNight, +1);

            if (ScheduleRules.CanStillMeetMinimums(p, slot, totalShifts, weekTotal, weekDay, weekNight))
            {
                anyValidBranch = true;
                Backtrack(p, slot + 1, assignedTeams, totalShifts, weekTotal, weekDay, weekNight, actor, status, token);
            }

            ScheduleRules.ApplyTeamCounters(p, slot, team, totalShifts, weekTotal, weekDay, weekNight, -1);
        }

        if (!anyValidBranch && !token.IsCancellationRequested)
            Interlocked.Increment(ref _backtrackHeatmap[slot]);
    }

    public SolverSnapshot GetSnapshot()
    {
        var workersSnapshot = _workerStatuses;
        var heatmapSnapshot = _backtrackHeatmap;

        return new SolverSnapshot
        {
            RunId = _runId,
            State = _state.ToString(),
            StopReason = _stopReason,
            ElapsedSeconds = Math.Round(_stopwatch.Elapsed.TotalSeconds, 2),
            TotalSolutions = _solutions.TotalCount,
            ExploredNodes = workersSnapshot.Sum(w => w.ExploredNodes),
            CompletedTasks = Volatile.Read(ref _completedTasks),
            TotalTasks = _totalTasks,
            BacktrackHeatmap = heatmapSnapshot.ToArray(),
            Workers = workersSnapshot.Select(w => new WorkerStatus
            {
                WorkerId = w.WorkerId,
                State = w.State,
                CurrentTaskId = w.CurrentTaskId,
                ExploredNodes = w.ExploredNodes,
                SolutionsFound = w.SolutionsFound,
                LastActivity = w.LastActivity
            }).ToList(),
            RecentLogs = _logger?.GetRecentLines() ?? [],
            LogFilePath = _logger?.LogFilePath ?? "",
            Preflight = _lastPreflight,
            StoredSolutionsCount = _solutions.StoredCount
        };
    }

    public List<ReadableSolution> GetReadableSolutions(int maxCount = 50) =>
        _solutions.GetReadable(_problem, maxCount);

    public void Dispose()
    {
        Stop();
        _pauseEvent.Dispose();
    }
}