// Author: Jonáš Sekyra
// School Project: Hospital Shift Scheduler (SPŠE Ječná)

using HospitalScheduler.Models;

namespace HospitalScheduler.Engine;

/// <summary>
/// Thread-safe storage for discovered schedules.
/// Tracks the exact total count while keeping only a bounded set of highest-scored samples in RAM.
/// </summary>
public sealed class SolutionStore
{
    private readonly object _lock = new();
    private readonly List<SolutionRecord> _samples = [];
    private long _totalCount;
    private volatile bool _isFull;
    private volatile int _minStoredScore = int.MinValue;
    public long TotalCount => Interlocked.Read(ref _totalCount);

    public int StoredCount
    {
        get { lock (_lock) return _samples.Count; }
    }

    public void Reset()
    {
        Interlocked.Exchange(ref _totalCount, 0);
        lock (_lock) _samples.Clear();
        _isFull = false;
        _minStoredScore = int.MinValue;
    }

    /// <summary>
    /// Attempts to register a newly found schedule. Returns false if LIMIT N was already exceeded.
    /// </summary>
    public bool TryAdd(CompiledProblem p, int[] assignedTeams, out bool limitReached)
    {
        limitReached = false;
        var cfg = p.SourceConfig.Solver;
        int limit = Math.Max(1, cfg.LimitCount);

        long count = Interlocked.Increment(ref _totalCount);
        if (cfg.Mode == SolverMode.Limit && count > limit)
        {
            Interlocked.Decrement(ref _totalCount);
            return false;
        }

        int score = 0;
        for (int s = 0; s < p.TotalSlots; s++)
            score += p.ValidTeamsPerSlot[s][assignedTeams[s]].PreferenceScore;
        if (cfg.Mode == SolverMode.Limit && count == limit)
            limitReached = true;

        // Fast path: zásobník je plný a nové řešení není lepší -> zámek vůbec nebereme
        if (_isFull && score <= _minStoredScore)
            return true;

        lock (_lock)
        {
            int maxStored = Math.Max(1, cfg.MaxStoredSolutions);
            if (_samples.Count < maxStored)
            {
                _samples.Add(new SolutionRecord(score, assignedTeams.ToArray()));
                if (_samples.Count == maxStored)
                {
                    _minStoredScore = _samples.Min(s => s.Score);
                    _isFull = true;
                }
            }
            else
            {
                int worstIdx = 0;
                for (int i = 1; i < _samples.Count; i++)
                    if (_samples[i].Score < _samples[worstIdx].Score)
                        worstIdx = i;

                if (score > _samples[worstIdx].Score)
                {
                    _samples[worstIdx] = new SolutionRecord(score, assignedTeams.ToArray());
                    _minStoredScore = _samples.Min(s => s.Score);
                }
            }



            return true;
        }
    }


    public List<ReadableSolution> GetReadable(CompiledProblem? p, int maxCount = 50)
    {
        if (p == null) return [];

        List<SolutionRecord> copy;
        lock (_lock)
            copy = _samples.OrderByDescending(s => s.Score).Take(maxCount).ToList();

        return copy.Select(rec =>
        {
            var days = new List<ReadableDay>(p.TotalDays);
            for (int d = 0; d < p.TotalDays; d++)
            {
                var dayTeam = p.ValidTeamsPerSlot[d * 2][rec.TeamIndices[d * 2]].DoctorIds;
                var nightTeam = p.ValidTeamsPerSlot[d * 2 + 1][rec.TeamIndices[d * 2 + 1]].DoctorIds;
                days.Add(new ReadableDay(
                    d + 1,
                    p.SourceConfig.GetDayOfWeek(d + 1),
                    dayTeam.Select(id => p.DoctorNames[id]).ToList(),
                    nightTeam.Select(id => p.DoctorNames[id]).ToList()
                ));
            }
            return new ReadableSolution(rec.Score, days);
        }).ToList();
    }
}