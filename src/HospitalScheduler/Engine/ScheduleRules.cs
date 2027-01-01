// Author: Jonáš Sekyra
// School Project: Hospital Shift Scheduler (SPŠE Ječná)

namespace HospitalScheduler.Engine;

/// <summary>
/// Pure scheduling constraints, forward pruning, and initial search-tree splitting.
/// Contains no threading logic so rules can be reasoned about and tested independently.
/// </summary>
public static class ScheduleRules
{
    public static List<WorkUnit> GenerateInitialWorkUnits(CompiledProblem p)
    {
        int maxDepth = Math.Max(0, p.TotalSlots - 1);
        int depth = Math.Clamp(p.SourceConfig.Solver.SplitDepth, 0, maxDepth);

        // Prevent combinatorial explosion of initial queue items on large departments
        while (depth > 1)
        {
            long est = 1;
            for (int s = 0; s < depth; s++)
                est = Math.Min(100_000, est * Math.Max(1, p.ValidTeamsPerSlot[s].Length));
            if (est <= 4000) break;
            depth--;
        }

        var result = new List<WorkUnit>();
        if (depth == 0)
        {
            result.Add(new WorkUnit(1, []));
            return result;
        }

        var assigned = new int[depth];
        var totalShifts = new int[p.DoctorCount];
        var weekTotal = new int[p.DoctorCount, p.WeekCount];
        var weekDay = new int[p.DoctorCount, p.WeekCount];
        var weekNight = new int[p.DoctorCount, p.WeekCount];

        void BuildPrefix(int slot)
        {
            if (slot == depth)
            {
                result.Add(new WorkUnit(result.Count + 1, assigned.ToArray()));
                return;
            }

            var teams = p.ValidTeamsPerSlot[slot];
            for (int i = 0; i < teams.Length; i++)
            {
                var team = teams[i];
                if (!CanAssignTeam(p, slot, team, assigned, totalShifts, weekTotal)) continue;

                assigned[slot] = i;
                ApplyTeamCounters(p, slot, team, totalShifts, weekTotal, weekDay, weekNight, +1);

                if (CanStillMeetMinimums(p, slot, totalShifts, weekTotal, weekDay, weekNight))
                    BuildPrefix(slot + 1);

                ApplyTeamCounters(p, slot, team, totalShifts, weekTotal, weekDay, weekNight, -1);
            }
        }

        BuildPrefix(0);
        return result;
    }

    public static bool CanAssignTeam(
        CompiledProblem p,
        int slot,
        TeamOption team,
        int[] assignedTeams,
        int[] totalShifts,
        int[,] weekTotal)
    {
        int day = slot / 2;
        int shift = slot % 2; // 0 = Day, 1 = Night
        int week = day / 7;

        foreach (int doc in team.DoctorIds)
        {
            if (totalShifts[doc] + 1 > p.MaxTotalShifts[doc]) return false;
            if (weekTotal[doc, week] + 1 > p.MaxShiftsPerWeek[doc]) return false;

            // Max 1 shift per day
            if (shift == 1 && p.MaxShiftsPerDay == 1 && SlotHasDoctor(p, assignedTeams, slot - 1, doc))
                return false;

            // Prohibit day shift immediately after the previous night shift
            if (shift == 0 && day > 0 && p.NoDayAfterNight[doc] && SlotHasDoctor(p, assignedTeams, slot - 1, doc))
                return false;

            // Prohibit two consecutive night shifts
            if (shift == 1 && day > 0 && p.NoConsecutiveNights[doc] && SlotHasDoctor(p, assignedTeams, slot - 2, doc))
                return false;

            // Max consecutive working days check
            int maxConsec = p.MaxConsecutiveWorkDays[doc];
            if (maxConsec < int.MaxValue)
            {
                bool alreadyWorkedToday = (shift == 1) && SlotHasDoctor(p, assignedTeams, slot - 1, doc);
                if (!alreadyWorkedToday)
                {
                    int streak = 0;
                    for (int prevDay = day - 1; prevDay >= 0 && streak < maxConsec; prevDay--)
                    {
                        if (SlotHasDoctor(p, assignedTeams, prevDay * 2, doc) ||
                            SlotHasDoctor(p, assignedTeams, prevDay * 2 + 1, doc))
                            streak++;
                        else
                            break;
                    }
                    if (streak >= maxConsec) return false;
                }
            }
        }

        return true;
    }

    public static bool CanStillMeetMinimums(
        CompiledProblem p,
        int slot,
        int[] totalShifts,
        int[,] weekTotal,
        int[,] weekDay,
        int[,] weekNight)
    {
        foreach (int doc in p.DoctorsWithMinTotal)
        {
            if (totalShifts[doc] + p.MaxRemainingTotal[doc, slot] < p.MinTotalShifts[doc])
                return false;
        }

        int week = (slot / 2) / 7;
        if (p.IsFullWeek[week])
        {
            foreach (int doc in p.DoctorsWithWeeklyMin)
            {
                if (weekTotal[doc, week] + p.MaxRemainingWeekTotal[doc, slot] < p.MinShiftsPerWeek[doc])
                    return false;
                if (weekDay[doc, week] + p.MaxRemainingWeekDay[doc, slot] < p.MinDayShiftsPerWeek[doc])
                    return false;
                if (weekNight[doc, week] + p.MaxRemainingWeekNight[doc, slot] < p.MinNightShiftsPerWeek[doc])
                    return false;
            }
        }

        return true;
    }

    public static void ApplyTeamCounters(
        CompiledProblem p,
        int slot,
        TeamOption team,
        int[] totalShifts,
        int[,] weekTotal,
        int[,] weekDay,
        int[,] weekNight,
        int delta)
    {
        int week = (slot / 2) / 7;
        bool isDay = (slot % 2 == 0);

        foreach (int doc in team.DoctorIds)
        {
            totalShifts[doc] += delta;
            weekTotal[doc, week] += delta;
            if (isDay) weekDay[doc, week] += delta;
            else weekNight[doc, week] += delta;
        }
    }

    private static bool SlotHasDoctor(CompiledProblem p, int[] assignedTeams, int slot, int docId)
    {
        var ids = p.ValidTeamsPerSlot[slot][assignedTeams[slot]].DoctorIds;
        return Array.IndexOf(ids, docId) >= 0;
    }
}