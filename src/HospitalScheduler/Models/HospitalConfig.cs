// Author: Jonáš Sekyra
// School Project: Hospital Shift Scheduler (SPŠE Ječná)

using System.Text.Json.Serialization;

namespace HospitalScheduler.Models;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ShiftType
{
    Day = 0,
    Night = 1
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SolverMode
{
    Unlimited, // Find all valid schedules
    Limit,     // Stop after finding N valid schedules
    Timeout    // Stop after X seconds
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum PairRuleType
{
    CannotWorkTogether, // Doctors cannot be assigned to the same shift (e.g., Barbora + Cyril, or Eva + Filip on weekdays)
    MustWorkWithAnyOf   // Primary doctor may work only if at least one target doctor is on the same shift
}

/// <summary>
/// Root configuration for the hospital, rules, and solver settings (serialized as JSON).
/// </summary>
public class HospitalConfig
{
    public string Name { get; set; } = "New Scenario";
    public int TotalDays { get; set; } = 7;

    /// <summary>
    /// Day of the week for Day 1 (1 = Monday ... 7 = Sunday).
    /// </summary>
    public int StartDayOfWeek { get; set; } = 1;

    public GlobalRules Global { get; set; } = new();
    public ShiftTemplate DefaultDayShift { get; set; } = new() { RequiredDoctors = 1 };
    public ShiftTemplate DefaultNightShift { get; set; } = new() { RequiredDoctors = 1 };

    /// <summary>
    /// Optional staffing overrides for weekends (if null, default templates are used).
    /// </summary>
    public ShiftTemplate? WeekendDayShift { get; set; }
    public ShiftTemplate? WeekendNightShift { get; set; }

    /// <summary>
    /// Specific overrides for an individual day (1..TotalDays) and shift.
    /// </summary>
    public List<ShiftOverride> ShiftOverrides { get; set; } = new();

    public List<DoctorConfig> Doctors { get; set; } = new();
    public List<PairRule> PairRules { get; set; } = new();
    public SolverSettings Solver { get; set; } = new();

    /// <summary>
    /// Returns the day of the week (1 = Mon .. 7 = Sun) for a given 1-based schedule day.
    /// </summary>
    public int GetDayOfWeek(int day) => ((StartDayOfWeek - 1 + (day - 1)) % 7) + 1;

    public bool IsWeekend(int day)
    {
        int dow = GetDayOfWeek(day);
        return dow == 6 || dow == 7;
    }

    public ShiftTemplate GetShiftRequirement(int day, ShiftType shift)
    {
        var specific = ShiftOverrides.FirstOrDefault(o => o.Day == day && o.Shift == shift);
        if (specific != null)
            return specific.Requirement;

        if (IsWeekend(day))
        {
            if (shift == ShiftType.Day && WeekendDayShift != null) return WeekendDayShift;
            if (shift == ShiftType.Night && WeekendNightShift != null) return WeekendNightShift;
        }

        return shift == ShiftType.Day ? DefaultDayShift : DefaultNightShift;
    }
}

public class GlobalRules
{
    public int MaxShiftsPerDay { get; set; } = 1;
    public bool NoDayAfterNight { get; set; } = false;
    public bool NoConsecutiveNights { get; set; } = false;
    public int? MaxConsecutiveWorkDays { get; set; } = null;
}

public class ShiftTemplate
{
    public int RequiredDoctors { get; set; } = 1;

    /// <summary>
    /// Example: { "Surgery": 1 } means at least 1 doctor on the shift must hold this qualification.
    /// </summary>
    public Dictionary<string, int> RequiredQualifications { get; set; } = new();
}

public class ShiftOverride
{
    public int Day { get; set; }
    public ShiftType Shift { get; set; }
    public ShiftTemplate Requirement { get; set; } = new();
}

public class DoctorConfig
{
    public string Name { get; set; } = "";
    public List<string> Qualifications { get; set; } = new();

    // Total period limits
    public int MinTotalShifts { get; set; } = 0;
    public int? MaxTotalShifts { get; set; } = null;

    // Weekly limits (every 7-day block, e.g., Hana in scenario O4V)
    public int? MinShiftsPerWeek { get; set; } = null;
    public int? MaxShiftsPerWeek { get; set; } = null;
    public int? MinDayShiftsPerWeek { get; set; } = null;
    public int? MinNightShiftsPerWeek { get; set; } = null;

    // Individual rest constraints (tighten global rules)
    public bool NoDayAfterNight { get; set; } = false;
    public bool NoConsecutiveNights { get; set; } = false;
    public int? MaxConsecutiveWorkDays { get; set; } = null;

    // Availability restrictions
    public bool OnlyDayShifts { get; set; } = false;
    public bool OnlyNightShifts { get; set; } = false;

    /// <summary>
    /// Days of the week (1 = Mon .. 7 = Sun) when the doctor is generally unavailable.
    /// </summary>
    public List<int> UnavailableDaysOfWeek { get; set; } = new();

    /// <summary>
    /// Specific days (1..TotalDays) that override UnavailableDaysOfWeek (e.g., last Monday of the month).
    /// </summary>
    public List<int> AvailableOverrideDays { get; set; } = new();

    /// <summary>
    /// Specific date ranges or shifts when the doctor is unavailable (vacation, conference, etc.).
    /// </summary>
    public List<UnavailableWindow> UnavailableWindows { get; set; } = new();

    /// <summary>
    /// Soft preference (non-binding, used only to score schedule quality).
    /// </summary>
    public ShiftType? PreferredShift { get; set; } = null;
}

public class UnavailableWindow
{
    public int FromDay { get; set; }
    public int ToDay { get; set; }

    /// <summary>
    /// If null, the doctor is unavailable for the entire day (both day and night).
    /// </summary>
    public ShiftType? Shift { get; set; } = null;
}

public class PairRule
{
    public PairRuleType Type { get; set; }
    public string PrimaryDoctor { get; set; } = "";
    public List<string> TargetDoctors { get; set; } = new();

    /// <summary>
    /// Scope: null = always, true = weekdays only, false = weekends only.
    /// (e.g., "Eva and Filip may work together only on weekends" => CannotWorkTogether, OnlyOnWeekdays = true).
    /// </summary>
    public bool? OnlyOnWeekdays { get; set; } = null;
}

public class SolverSettings
{
    public SolverMode Mode { get; set; } = SolverMode.Limit;
    public int LimitCount { get; set; } = 10;
    public int TimeoutSeconds { get; set; } = 30;
    public int WorkerCount { get; set; } = Math.Max(1, Environment.ProcessorCount);

    /// <summary>
    /// Number of initial shift slots expanded by the main thread into independent work units.
    /// </summary>
    public int SplitDepth { get; set; } = 2;

    /// <summary>
    /// Maximum number of full schedules kept in RAM (prevents OutOfMemoryException when billions of solutions exist).
    /// </summary>
    public int MaxStoredSolutions { get; set; } = 200;
}