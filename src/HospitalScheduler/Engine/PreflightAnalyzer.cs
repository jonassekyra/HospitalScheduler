// Author: Jonáš Sekyra
// School Project: Hospital Shift Scheduler (SPŠE Ječná)

using HospitalScheduler.Models;

namespace HospitalScheduler.Engine;

public class PreflightReport
{
    public List<string> Errors { get; } = new();   // Hard conflicts (0 solutions guaranteed)
    public List<string> Warnings { get; } = new(); // Ethical / operational warnings
    public bool CanRun => Errors.Count == 0;
}

public static class PreflightAnalyzer
{
    public static bool IsDoctorAvailable(HospitalConfig cfg, DoctorConfig doc, int day, ShiftType shift)
    {
        if (doc.OnlyDayShifts && shift == ShiftType.Night) return false;
        if (doc.OnlyNightShifts && shift == ShiftType.Day) return false;

        int dow = cfg.GetDayOfWeek(day);
        if (doc.UnavailableDaysOfWeek.Contains(dow) && !doc.AvailableOverrideDays.Contains(day))
            return false;

        foreach (var w in doc.UnavailableWindows)
        {
            if (day >= w.FromDay && day <= w.ToDay && (w.Shift == null || w.Shift == shift))
                return false;
        }

        return true;
    }

    public static PreflightReport Analyze(HospitalConfig cfg)
    {
        var report = new PreflightReport();

        // 1. Basic input validation
        if (cfg.TotalDays <= 0)
            report.Errors.Add("Total planning days must be at least 1.");
        if (cfg.Doctors.Count == 0)
            report.Errors.Add("At least one doctor must be configured.");
        if (cfg.Solver.WorkerCount <= 0)
            report.Errors.Add("Worker thread count must be at least 1.");

        var duplicateNames = cfg.Doctors
            .GroupBy(d => d.Name.Trim(), StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key);
        foreach (var dup in duplicateNames)
            report.Errors.Add($"Duplicate doctor name detected: '{dup}'.");

        if (report.Errors.Count > 0)
            return report;

        // 2. Ethical and operational warnings
        if (cfg.Global.MaxShiftsPerDay > 1)
            report.Warnings.Add("Ethical warning: More than 1 shift per day is allowed (doctors may work 24 hours straight).");
        if (!cfg.Global.NoDayAfterNight)
            report.Warnings.Add("Operational notice: Working a day shift immediately after a night shift is not globally prohibited (24h continuous duty).");

        // 3. Individual doctor capacity and bounds check
        long totalRequiredSeats = 0;
        long maxPossibleCapacity = 0;

        foreach (var doc in cfg.Doctors)
        {
            if (doc.OnlyDayShifts && doc.OnlyNightShifts)
                report.Errors.Add($"Doctor '{doc.Name}' has both 'OnlyDayShifts' and 'OnlyNightShifts' enabled.");

            if (doc.MaxTotalShifts.HasValue && doc.MinTotalShifts > doc.MaxTotalShifts.Value)
                report.Errors.Add($"Doctor '{doc.Name}': minimum shifts ({doc.MinTotalShifts}) exceeds maximum shifts ({doc.MaxTotalShifts}).");

            int possibleForDoc = 0;
            for (int d = 1; d <= cfg.TotalDays; d++)
            {
                bool canD = IsDoctorAvailable(cfg, doc, d, ShiftType.Day);
                bool canN = IsDoctorAvailable(cfg, doc, d, ShiftType.Night);
                int dayCap = (canD ? 1 : 0) + (canN ? 1 : 0);
                possibleForDoc += Math.Min(dayCap, cfg.Global.MaxShiftsPerDay);
            }

            if (possibleForDoc < doc.MinTotalShifts)
                report.Errors.Add($"Doctor '{doc.Name}' requires at least {doc.MinTotalShifts} shifts, but availability allows at most {possibleForDoc}.");

            int effectiveMax = doc.MaxTotalShifts.HasValue
                ? Math.Min(possibleForDoc, doc.MaxTotalShifts.Value)
                : possibleForDoc;
            maxPossibleCapacity += effectiveMax;
        }

        // 4. Daily staffing and qualification feasibility check (immediately detects scenarios like R5X)
        for (int d = 1; d <= cfg.TotalDays; d++)
        {
            var reqDay = cfg.GetShiftRequirement(d, ShiftType.Day);
            var reqNight = cfg.GetShiftRequirement(d, ShiftType.Night);
            totalRequiredSeats += reqDay.RequiredDoctors + reqNight.RequiredDoctors;

            CheckSingleShift(cfg, d, ShiftType.Day, reqDay, report);
            CheckSingleShift(cfg, d, ShiftType.Night, reqNight, report);

            if (cfg.Global.MaxShiftsPerDay == 1)
            {
                int distinctAvailableToday = cfg.Doctors.Count(doc =>
                    IsDoctorAvailable(cfg, doc, d, ShiftType.Day) ||
                    IsDoctorAvailable(cfg, doc, d, ShiftType.Night));

                int neededToday = reqDay.RequiredDoctors + reqNight.RequiredDoctors;
                if (distinctAvailableToday < neededToday)
                {
                    report.Errors.Add(
                        $"Day {d}: requires {neededToday} distinct doctors ({reqDay.RequiredDoctors} day + {reqNight.RequiredDoctors} night), " +
                        $"but only {distinctAvailableToday} are available.");
                }
            }
        }

        // 5. Overall department capacity check
        if (maxPossibleCapacity < totalRequiredSeats)
        {
            report.Errors.Add(
                $"Insufficient total department capacity: {totalRequiredSeats} shift slots required, " +
                $"but combined doctor capacity is only {maxPossibleCapacity}.");
        }

        // 6. Pair rule reference validation
        var knownNames = cfg.Doctors.Select(d => d.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var rule in cfg.PairRules)
        {
            if (!knownNames.Contains(rule.PrimaryDoctor))
                report.Errors.Add($"Pair rule references unknown doctor '{rule.PrimaryDoctor}'.");
            foreach (var target in rule.TargetDoctors.Where(t => !knownNames.Contains(t)))
                report.Errors.Add($"Pair rule for '{rule.PrimaryDoctor}' references unknown target doctor '{target}'.");
        }

        return report;
    }

    private static void CheckSingleShift(HospitalConfig cfg, int day, ShiftType shift, ShiftTemplate req, PreflightReport report)
    {
        string shiftLabel = shift == ShiftType.Day ? "Day" : "Night";
        var available = cfg.Doctors.Where(doc => IsDoctorAvailable(cfg, doc, day, shift)).ToList();

        if (available.Count < req.RequiredDoctors)
        {
            report.Errors.Add($"Day {day} ({shiftLabel}): requires {req.RequiredDoctors} doctors, only {available.Count} available.");
            return;
        }

        foreach (var (qual, minCount) in req.RequiredQualifications)
        {
            int qualCount = available.Count(doc => doc.Qualifications.Contains(qual, StringComparer.OrdinalIgnoreCase));
            if (qualCount < minCount)
            {
                report.Errors.Add($"Day {day} ({shiftLabel}): requires {minCount}x qualification '{qual}', only {qualCount} available.");
            }
        }
    }
}