// Author: Jonáš Sekyra
// School Project: Hospital Shift Scheduler (SPŠE Ječná)

using System.Text.Json;
using System.Text.Json.Serialization;
using HospitalScheduler.Engine;
using HospitalScheduler.Models;
using Xunit;

namespace HospitalScheduler.Tests;

public class SolverTests
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private static HospitalConfig LoadScenario(string fileName)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "scenarios")))
            dir = dir.Parent;

        Assert.NotNull(dir);
        string path = Path.Combine(dir!.FullName, "scenarios", fileName);
        string json = File.ReadAllText(path);
        return JsonSerializer.Deserialize<HospitalConfig>(json, JsonOpts)!;
    }

    private static HospitalConfig ParseConfig(string json) =>
        JsonSerializer.Deserialize<HospitalConfig>(json, JsonOpts)!;

    private static SolverSnapshot WaitUntilDone(ParallelSolver solver, int timeoutMs = 30_000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            var snap = solver.GetSnapshot();
            if (snap.State is "Completed" or "Failed" or "Stopped")
                return snap;
            Thread.Sleep(25);
        }
        throw new TimeoutException("Solver did not finish within the expected time.");
    }

    [Fact]
    public void VO1_Simple_FindsExactly4ValidSchedules()
    {
        var cfg = LoadScenario("VO1_simple.json");
        using var solver = new ParallelSolver();

        var (started, report, _) = solver.Start(cfg);
        Assert.True(started);
        Assert.True(report.CanRun);

        var snap = WaitUntilDone(solver);
        Assert.Equal("Completed", snap.State);
        Assert.Equal(4, snap.TotalSolutions);

        var solutions = solver.GetReadableSolutions(10);
        Assert.Equal(4, solutions.Count);

        foreach (var sol in solutions)
        {
            Assert.Equal(2, sol.Days.Count);
            foreach (var d in sol.Days)
            {
                Assert.Single(d.DayShift);
                Assert.Single(d.NightShift);
                Assert.NotEqual(d.DayShift[0], d.NightShift[0]);
            }
        }
    }

    [Fact]
    public void VT2_Determinism_1WorkerVs8Workers_ExactSameCountAndValidRules()
    {
        var cfg1 = LoadScenario("VT2_availability.json");
        cfg1.Solver.WorkerCount = 1;
        cfg1.Solver.SplitDepth = 4;

        var cfg8 = LoadScenario("VT2_availability.json");
        cfg8.Solver.WorkerCount = 8;
        cfg8.Solver.SplitDepth = 4;

        using var solver1 = new ParallelSolver();
        solver1.Start(cfg1);
        var snap1 = WaitUntilDone(solver1);

        using var solver8 = new ParallelSolver();
        solver8.Start(cfg8);
        var snap8 = WaitUntilDone(solver8);

        Assert.Equal("Completed", snap1.State);
        Assert.Equal("Completed", snap8.State);
        Assert.Equal(4_066_278, snap1.TotalSolutions);
        Assert.Equal(snap1.TotalSolutions, snap8.TotalSolutions);

        // Validate domain rules on sampled schedules
        foreach (var sol in solver8.GetReadableSolutions(20))
        {
            var counts = new Dictionary<string, int>();
            string? prevNight = null;

            foreach (var d in sol.Days)
            {
                string dayDoc = Assert.Single(d.DayShift);
                string nightDoc = Assert.Single(d.NightShift);

                Assert.NotEqual(dayDoc, nightDoc); // max 1 shift per day
                if (prevNight != null)
                    Assert.NotEqual(prevNight, dayDoc); // no day after night

                if (d.DayOfWeek is 1 or 3)
                {
                    Assert.NotEqual("Adam", dayDoc);
                    Assert.NotEqual("Adam", nightDoc);
                }
                if (d.DayOfWeek is 6 or 7)
                {
                    Assert.NotEqual("Barbora", dayDoc);
                    Assert.NotEqual("Barbora", nightDoc);
                }
                Assert.NotEqual("Cyril", dayDoc); // Cyril only night shifts

                counts[dayDoc] = counts.GetValueOrDefault(dayDoc) + 1;
                counts[nightDoc] = counts.GetValueOrDefault(nightDoc) + 1;
                prevNight = nightDoc;
            }

            Assert.True(counts.GetValueOrDefault("David") >= 2);
            Assert.True(counts.GetValueOrDefault("Eva") <= 3);
        }
    }

    [Fact]
    public void VU3_QualificationsAndPairRules_RespectsExactLimit10()
    {
        var cfg = LoadScenario("VU3_qualifications.json");
        var surgeons = new HashSet<string> { "Adam", "Barbora", "Cyril", "Gabriela" };

        using var solver = new ParallelSolver();
        var (started, _, _) = solver.Start(cfg);
        Assert.True(started);

        var snap = WaitUntilDone(solver);
        Assert.Equal("Completed", snap.State);
        Assert.Equal(10, snap.TotalSolutions);

        var solutions = solver.GetReadableSolutions(20);
        Assert.Equal(10, solutions.Count);

        foreach (var sol in solutions)
        {
            bool prevNightGabriela = false;
            foreach (var d in sol.Days)
            {
                Assert.Equal(2, d.DayShift.Count);
                Assert.Equal(2, d.NightShift.Count);
                Assert.Empty(d.DayShift.Intersect(d.NightShift));

                foreach (var team in new[] { d.DayShift, d.NightShift })
                {
                    Assert.Contains(team, doc => surgeons.Contains(doc));
                    Assert.False(team.Contains("Barbora") && team.Contains("Cyril"));
                    if (team.Contains("David"))
                        Assert.True(team.Contains("Adam") || team.Contains("Gabriela"));
                }

                Assert.DoesNotContain("Hana", d.NightShift);
                if (d.DayOfWeek is 2 or 4)
                    Assert.DoesNotContain("Eva", d.DayShift.Concat(d.NightShift));
                if (d.DayOfWeek is 6 or 7)
                    Assert.DoesNotContain("Filip", d.DayShift.Concat(d.NightShift));

                bool nowNightGabriela = d.NightShift.Contains("Gabriela");
                Assert.False(prevNightGabriela && nowNightGabriela);
                prevNightGabriela = nowNightGabriela;
            }
        }
    }

    [Fact]
    public void O4V_MonthlyChanges_ProducesValid28DaySchedule()
    {
        var cfg = LoadScenario("O4V_monthly_changes.json");
        using var solver = new ParallelSolver();

        var (started, _, _) = solver.Start(cfg);
        Assert.True(started);

        var snap = WaitUntilDone(solver);
        Assert.Equal("Completed", snap.State);
        Assert.Equal(1, snap.TotalSolutions);

        var sol = Assert.Single(solver.GetReadableSolutions(5));
        Assert.Equal(28, sol.Days.Count);

        int davidTotal = 0;
        int gabrielaStreak = 0;
        var hanaDayPerWeek = new int[4];

        foreach (var d in sol.Days)
        {
            bool isWeekend = d.DayOfWeek is 6 or 7;
            Assert.Equal(isWeekend ? 2 : 3, d.DayShift.Count);
            Assert.Equal(2, d.NightShift.Count);
            Assert.Empty(d.DayShift.Intersect(d.NightShift));

            var allToday = d.DayShift.Concat(d.NightShift).ToHashSet();

            if (d.Day is >= 8 and <= 14)
                Assert.DoesNotContain("Adam", allToday);
            if (d.DayOfWeek == 1 && d.Day != 22)
                Assert.DoesNotContain("Barbora", allToday);
            if (d.Day is >= 1 and <= 14)
                Assert.DoesNotContain("Cyril", d.NightShift);
            if (!isWeekend)
            {
                Assert.False(d.DayShift.Contains("Eva") && d.DayShift.Contains("Filip"));
                Assert.False(d.NightShift.Contains("Eva") && d.NightShift.Contains("Filip"));
            }

            if (allToday.Contains("David")) davidTotal++;
            gabrielaStreak = allToday.Contains("Gabriela") ? gabrielaStreak + 1 : 0;
            Assert.True(gabrielaStreak <= 3);

            if (d.DayShift.Contains("Hana"))
                hanaDayPerWeek[(d.Day - 1) / 7]++;
        }

        Assert.True(davidTotal <= 8);
        Assert.All(hanaDayPerWeek, weekDays => Assert.True(weekDays >= 1));
    }

    [Fact]
    public void R5X_StaffShortage_DetectedByPreflightWithoutStartingWorkers()
    {
        var cfg = LoadScenario("R5X_shortage.json");
        using var solver = new ParallelSolver();

        var (started, report, _) = solver.Start(cfg);
        Assert.False(started);
        Assert.False(report.CanRun);
        Assert.NotEmpty(report.Errors);

        var snap = solver.GetSnapshot();
        Assert.Equal("Failed", snap.State);
        Assert.Equal(0, snap.TotalSolutions);
        Assert.Equal(0, snap.ExploredNodes);
    }

    [Fact]
    public void Preflight_DetectsDuplicateDoctorNames()
    {
        var cfg = ParseConfig("""
        {
          "name": "Duplicate",
          "totalDays": 2,
          "startDayOfWeek": 1,
          "global": { "maxShiftsPerDay": 1 },
          "defaultDayShift": { "requiredDoctors": 1 },
          "defaultNightShift": { "requiredDoctors": 1 },
          "doctors": [{ "name": "Adam" }, { "name": "adam" }]
        }
        """);

        var report = PreflightAnalyzer.Analyze(cfg);
        Assert.False(report.CanRun);
        Assert.Contains(report.Errors, e => e.Contains("Duplicate doctor name"));
    }

    [Fact]
    public void Preflight_DetectsInvalidDoctorRules()
    {
        var cfg = ParseConfig("""
        {
          "name": "Invalid",
          "totalDays": 3,
          "startDayOfWeek": 1,
          "global": { "maxShiftsPerDay": 1 },
          "defaultDayShift": { "requiredDoctors": 1 },
          "defaultNightShift": { "requiredDoctors": 1 },
          "doctors": [
            { "name": "Adam", "onlyDayShifts": true, "onlyNightShifts": true },
            { "name": "Barbora", "minTotalShifts": 5, "maxTotalShifts": 2 }
          ],
          "pairRules": [
            { "type": "CannotWorkTogether", "primaryDoctor": "Adam", "targetDoctors": ["Ghost"] }
          ]
        }
        """);

        var report = PreflightAnalyzer.Analyze(cfg);
        Assert.False(report.CanRun);
        Assert.True(report.Errors.Count >= 3);
    }

    [Fact]
    public void Lifecycle_TimeoutRespectsPauseAndResumesCleanly()
    {
        var cfg = LoadScenario("VU3_qualifications.json");
        cfg.Solver.Mode = SolverMode.Timeout;
        cfg.Solver.TimeoutSeconds = 2;
        cfg.Solver.WorkerCount = 4;

        using var solver = new ParallelSolver();
        solver.Start(cfg);

        Thread.Sleep(500);
        solver.Pause();
        Thread.Sleep(2500); // Longer than the 2s timeout while paused

        var pausedSnap = solver.GetSnapshot();
        Assert.Equal("Paused", pausedSnap.State);

        solver.Resume();
        var doneSnap = WaitUntilDone(solver, 10_000);

        Assert.Equal("Completed", doneSnap.State);
        Assert.Contains("Time limit", doneSnap.StopReason);
        Assert.True(doneSnap.TotalSolutions > 0);
    }

    [Fact]
    public void Lifecycle_StopDuringPause_ExitsWithoutDeadlock()
    {
        var cfg = LoadScenario("VU3_qualifications.json");
        cfg.Solver.Mode = SolverMode.Unlimited;
        cfg.Solver.WorkerCount = 4;

        using var solver = new ParallelSolver();
        solver.Start(cfg);

        Thread.Sleep(200);
        solver.Pause();
        Thread.Sleep(200);
        Assert.Equal("Paused", solver.GetSnapshot().State);

        solver.Stop();
        Assert.Equal("Stopped", solver.GetSnapshot().State);
    }
}