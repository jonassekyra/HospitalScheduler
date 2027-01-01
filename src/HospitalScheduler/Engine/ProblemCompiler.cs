// Author: Jonáš Sekyra
// School Project: Hospital Shift Scheduler (SPŠE Ječná)

using HospitalScheduler.Models;

namespace HospitalScheduler.Engine;

public sealed class TeamOption
{
    public int[] DoctorIds { get; init; } = [];
    public int PreferenceScore { get; init; }
}

/// <summary>
/// Compiled numeric representation of the scheduling problem optimized for fast parallel backtracking.
/// </summary>
public sealed class CompiledProblem
{
    public HospitalConfig SourceConfig { get; init; } = null!;
    public int TotalDays { get; init; }
    public int TotalSlots { get; init; } // 2 slots per day: even = Day (0), odd = Night (1)
    public int WeekCount { get; init; }
    public int DoctorCount { get; init; }
    public int MaxShiftsPerDay { get; init; }

    public string[] DoctorNames { get; init; } = [];
    public int[] MinTotalShifts { get; init; } = [];
    public int[] MaxTotalShifts { get; init; } = [];
    public int[] MinShiftsPerWeek { get; init; } = [];
    public int[] MaxShiftsPerWeek { get; init; } = [];
    public int[] MinDayShiftsPerWeek { get; init; } = [];
    public int[] MinNightShiftsPerWeek { get; init; } = [];
    public bool[] NoDayAfterNight { get; init; } = [];
    public bool[] NoConsecutiveNights { get; init; } = [];
    public int[] MaxConsecutiveWorkDays { get; init; } = [];

    // Indices of doctors with minimum shift quotas (accelerates forward pruning)
    public int[] DoctorsWithMinTotal { get; init; } = [];
    public int[] DoctorsWithWeeklyMin { get; init; } = [];
    public bool[] IsFullWeek { get; init; } = [];

    // Precomputed valid team combinations per slot (already filtered by availability, qualifications, and pair rules)
    public TeamOption[][] ValidTeamsPerSlot { get; init; } = [];

    // Upper bounds on remaining feasible shifts after each slot (used to prune dead branches early)
    public int[,] MaxRemainingTotal { get; init; } = new int[0, 0];
    public int[,] MaxRemainingWeekTotal { get; init; } = new int[0, 0];
    public int[,] MaxRemainingWeekDay { get; init; } = new int[0, 0];
    public int[,] MaxRemainingWeekNight { get; init; } = new int[0, 0];
}

public static class ProblemCompiler
{
    public static CompiledProblem Compile(HospitalConfig cfg)
    {
        int totalDays = cfg.TotalDays;
        int totalSlots = totalDays * 2;
        int weekCount = (totalDays + 6) / 7;
        int docCount = cfg.Doctors.Count;

        var nameToId = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var doctorNames = new string[docCount];
        var minTotal = new int[docCount];
        var maxTotal = new int[docCount];
        var minPerWeek = new int[docCount];
        var maxPerWeek = new int[docCount];
        var minDayPerWeek = new int[docCount];
        var minNightPerWeek = new int[docCount];
        var noDayAfterNight = new bool[docCount];
        var noConsecNights = new bool[docCount];
        var maxConsecDays = new int[docCount];
        var docsWithMinTotal = new List<int>();
        var docsWithWeeklyMin = new List<int>();

        for (int i = 0; i < docCount; i++)
        {
            var d = cfg.Doctors[i];
            nameToId[d.Name] = i;
            doctorNames[i] = d.Name;

            minTotal[i] = d.MinTotalShifts;
            maxTotal[i] = d.MaxTotalShifts ?? int.MaxValue;
            minPerWeek[i] = d.MinShiftsPerWeek ?? 0;
            maxPerWeek[i] = d.MaxShiftsPerWeek ?? int.MaxValue;
            minDayPerWeek[i] = d.MinDayShiftsPerWeek ?? 0;
            minNightPerWeek[i] = d.MinNightShiftsPerWeek ?? 0;

            noDayAfterNight[i] = cfg.Global.NoDayAfterNight || d.NoDayAfterNight;
            noConsecNights[i] = cfg.Global.NoConsecutiveNights || d.NoConsecutiveNights;

            int globalMaxDays = cfg.Global.MaxConsecutiveWorkDays ?? int.MaxValue;
            int docMaxDays = d.MaxConsecutiveWorkDays ?? int.MaxValue;
            maxConsecDays[i] = Math.Min(globalMaxDays, docMaxDays);

            if (minTotal[i] > 0) docsWithMinTotal.Add(i);
            if (minPerWeek[i] > 0 || minDayPerWeek[i] > 0 || minNightPerWeek[i] > 0)
                docsWithWeeklyMin.Add(i);
        }

        // Convert pair rules from doctor names to integer IDs
        var compiledPairs = cfg.PairRules.Select(r => (
            r.Type,
            PrimaryId: nameToId[r.PrimaryDoctor],
            TargetIds: r.TargetDoctors.Select(t => nameToId[t]).ToArray(),
            r.OnlyOnWeekdays
        )).ToList();

        // 1. Precompute valid team combinations for every shift slot
        var validTeams = new TeamOption[totalSlots][];
        var canWorkSlot = new bool[docCount, totalSlots];

        for (int slot = 0; slot < totalSlots; slot++)
        {
            int day = (slot / 2) + 1;
            ShiftType shift = (slot % 2 == 0) ? ShiftType.Day : ShiftType.Night;
            bool isWeekend = cfg.IsWeekend(day);
            var req = cfg.GetShiftRequirement(day, shift);

            var availableIds = new List<int>();
            for (int doc = 0; doc < docCount; doc++)
            {
                if (PreflightAnalyzer.IsDoctorAvailable(cfg, cfg.Doctors[doc], day, shift))
                    availableIds.Add(doc);
            }

            var teams = new List<TeamOption>();
            var buffer = new int[req.RequiredDoctors];
            GenerateCombinations(availableIds, 0, 0, req.RequiredDoctors, buffer, combo =>
            {
                if (!MatchesQualifications(cfg, combo, req)) return;
                if (!MatchesPairRules(combo, isWeekend, compiledPairs)) return;

                int prefScore = 0;
                foreach (int id in combo)
                {
                    if (cfg.Doctors[id].PreferredShift == shift)
                        prefScore++;
                    canWorkSlot[id, slot] = true;
                }

                teams.Add(new TeamOption
                {
                    DoctorIds = combo.ToArray(),
                    PreferenceScore = prefScore
                });
            });

            // Sort higher-preference teams first so LIMIT mode discovers higher-quality schedules earlier
            teams.Sort((a, b) => b.PreferenceScore.CompareTo(a.PreferenceScore));
            validTeams[slot] = teams.ToArray();
        }

        // 2. Precompute upper bounds on remaining feasible shifts for pruning
        var maxRemTotal = new int[docCount, totalSlots];
        var maxRemWeekTotal = new int[docCount, totalSlots];
        var maxRemWeekDay = new int[docCount, totalSlots];
        var maxRemWeekNight = new int[docCount, totalSlots];

        for (int doc = 0; doc < docCount; doc++)
        {
            for (int slot = 0; slot < totalSlots; slot++)
            {
                int curDay = slot / 2;
                int curShift = slot % 2;
                int curWeek = curDay / 7;

                int remAll = 0;
                int remWTotal = 0;
                int remWDay = 0;
                int remWNight = 0;

                // If currently on a day shift, the same day's night shift is still ahead
                if (curShift == 0 && canWorkSlot[doc, slot + 1])
                {
                    remAll += 1;
                    remWTotal += 1;
                    remWNight += 1;
                }

                // All subsequent days
                for (int fd = curDay + 1; fd < totalDays; fd++)
                {
                    bool canD = canWorkSlot[doc, fd * 2];
                    bool canN = canWorkSlot[doc, fd * 2 + 1];
                    int dayCap = Math.Min((canD ? 1 : 0) + (canN ? 1 : 0), cfg.Global.MaxShiftsPerDay);

                    remAll += dayCap;
                    if (fd / 7 == curWeek)
                    {
                        remWTotal += dayCap;
                        if (canD) remWDay += 1;
                        if (canN) remWNight += 1;
                    }
                }

                maxRemTotal[doc, slot] = remAll;
                maxRemWeekTotal[doc, slot] = remWTotal;
                maxRemWeekDay[doc, slot] = remWDay;
                maxRemWeekNight[doc, slot] = remWNight;
            }
        }

        var isFullWeek = new bool[weekCount];
        for (int w = 0; w < weekCount; w++)
            isFullWeek[w] = (w + 1) * 7 <= totalDays;

        return new CompiledProblem
        {
            SourceConfig = cfg,
            TotalDays = totalDays,
            TotalSlots = totalSlots,
            WeekCount = weekCount,
            DoctorCount = docCount,
            MaxShiftsPerDay = cfg.Global.MaxShiftsPerDay,
            DoctorNames = doctorNames,
            MinTotalShifts = minTotal,
            MaxTotalShifts = maxTotal,
            MinShiftsPerWeek = minPerWeek,
            MaxShiftsPerWeek = maxPerWeek,
            MinDayShiftsPerWeek = minDayPerWeek,
            MinNightShiftsPerWeek = minNightPerWeek,
            NoDayAfterNight = noDayAfterNight,
            NoConsecutiveNights = noConsecNights,
            MaxConsecutiveWorkDays = maxConsecDays,
            DoctorsWithMinTotal = docsWithMinTotal.ToArray(),
            DoctorsWithWeeklyMin = docsWithWeeklyMin.ToArray(),
            IsFullWeek = isFullWeek,
            ValidTeamsPerSlot = validTeams,
            MaxRemainingTotal = maxRemTotal,
            MaxRemainingWeekTotal = maxRemWeekTotal,
            MaxRemainingWeekDay = maxRemWeekDay,
            MaxRemainingWeekNight = maxRemWeekNight
        };
    }

    private static void GenerateCombinations(
        List<int> items, int startIdx, int depth, int needed, int[] buffer, Action<int[]> onCombo)
    {
        if (depth == needed)
        {
            onCombo(buffer);
            return;
        }

        for (int i = startIdx; i <= items.Count - (needed - depth); i++)
        {
            buffer[depth] = items[i];
            GenerateCombinations(items, i + 1, depth + 1, needed, buffer, onCombo);
        }
    }

    private static bool MatchesQualifications(HospitalConfig cfg, int[] combo, ShiftTemplate req)
    {
        foreach (var (qual, minCount) in req.RequiredQualifications)
        {
            int count = 0;
            foreach (int docId in combo)
            {
                if (cfg.Doctors[docId].Qualifications.Contains(qual, StringComparer.OrdinalIgnoreCase))
                    count++;
            }
            if (count < minCount) return false;
        }
        return true;
    }

    private static bool MatchesPairRules(
        int[] combo,
        bool isWeekend,
        List<(PairRuleType Type, int PrimaryId, int[] TargetIds, bool? OnlyOnWeekdays)> rules)
    {
        foreach (var rule in rules)
        {
            if (rule.OnlyOnWeekdays == true && isWeekend) continue;
            if (rule.OnlyOnWeekdays == false && !isWeekend) continue;

            if (Array.IndexOf(combo, rule.PrimaryId) < 0) continue;

            if (rule.Type == PairRuleType.CannotWorkTogether)
            {
                foreach (int t in rule.TargetIds)
                    if (Array.IndexOf(combo, t) >= 0) return false;
            }
            else if (rule.Type == PairRuleType.MustWorkWithAnyOf)
            {
                bool foundPartner = false;
                foreach (int t in rule.TargetIds)
                {
                    if (Array.IndexOf(combo, t) >= 0)
                    {
                        foundPartner = true;
                        break;
                    }
                }
                if (!foundPartner) return false;
            }
        }
        return true;
    }
}