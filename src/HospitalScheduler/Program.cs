// Author: Jonáš Sekyra
// School Project: Hospital Shift Scheduler (SPŠE Ječná)

using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using HospitalScheduler.Engine;
using HospitalScheduler.Models;

var builder = WebApplication.CreateBuilder(args);

// Pick a free port automatically so multiple app instances can run side-by-side
int port = ParsePortArg(args) ?? GetFreePort();
string url = $"http://127.0.0.1:{port}";
builder.WebHost.UseUrls(url);

builder.Services.AddSingleton<ParallelSolver>();

var app = builder.Build();
var jsonOpts = new JsonSerializerOptions
{
    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true,
    WriteIndented = true
};

string scenariosDir = ResolveScenariosDirectory();

// Serve wwwroot/index.html
app.UseDefaultFiles();
app.UseStaticFiles();

// Ensure worker threads are cleanly terminated if the host exits (Ctrl+C or OS shutdown)
app.Lifetime.ApplicationStopping.Register(() =>
{
    app.Services.GetRequiredService<ParallelSolver>().Stop();
});

// --- Solver control endpoints ---

app.MapGet("/api/status", (ParallelSolver solver) => Results.Ok(solver.GetSnapshot()));

app.MapGet("/api/solutions", (int? max, ParallelSolver solver) =>
    Results.Ok(solver.GetReadableSolutions(Math.Clamp(max ?? 50, 1, 200))));

app.MapPost("/api/preflight", (HospitalConfig cfg) =>
    Results.Ok(PreflightAnalyzer.Analyze(cfg)));

app.MapPost("/api/start", (HospitalConfig cfg, ParallelSolver solver) =>
{
    var (started, report, message) = solver.Start(cfg);
    return Results.Ok(new { started, report, message });
});

app.MapPost("/api/pause", (ParallelSolver solver) =>
{
    solver.Pause();
    return Results.Ok(new { ok = true });
});

app.MapPost("/api/resume", (ParallelSolver solver) =>
{
    solver.Resume();
    return Results.Ok(new { ok = true });
});

app.MapPost("/api/restart", (ParallelSolver solver) =>
{
    var (started, report, message) = solver.Restart();
    return Results.Ok(new { started, report, message });
});

app.MapPost("/api/stop", (ParallelSolver solver) =>
{
    solver.Stop();
    return Results.Ok(new { ok = true });
});

app.MapPost("/api/shutdown", (ParallelSolver solver, IHostApplicationLifetime lifetime) =>
{
    // Terminate all workers immediately, then stop the web host after sending the HTTP response
    solver.Stop();
    _ = Task.Run(async () =>
    {
        await Task.Delay(150);
        lifetime.StopApplication();
    });
    return Results.Ok(new { ok = true, message = "Application shutting down." });
});

// --- Scenario file management ---

app.MapGet("/api/scenarios", () =>
{
    var files = Directory.GetFiles(scenariosDir, "*.json")
        .Select(Path.GetFileName)
        .OrderBy(n => n)
        .ToList();
    return Results.Ok(files);
});

app.MapGet("/api/scenarios/{name}", (string name) =>
{
    string safeName = Path.GetFileName(name);
    string path = Path.Combine(scenariosDir, safeName);
    if (!File.Exists(path)) return Results.NotFound(new { error = "Scenario not found." });

    string content = File.ReadAllText(path);
    return Results.Content(content, "application/json");
});

app.MapPost("/api/scenarios/{name}", (string name, HospitalConfig cfg) =>
{
    string safeName = Path.GetFileName(name);
    if (!safeName.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
        safeName += ".json";

    string path = Path.Combine(scenariosDir, safeName);
    File.WriteAllText(path, JsonSerializer.Serialize(cfg, jsonOpts));
    return Results.Ok(new { saved = safeName });
});

// Open browser automatically once the server starts listening
if (!args.Contains("--no-browser", StringComparer.OrdinalIgnoreCase))
{
    app.Lifetime.ApplicationStarted.Register(() =>
    {
        Console.WriteLine($"Hospital Shift Scheduler running at {url} (PID {Environment.ProcessId})");
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch { /* Ignore if running in headless environment */ }
    });
}

app.Run();

// --- Helper functions ---

static int? ParsePortArg(string[] args)
{
    var arg = args.FirstOrDefault(a => a.StartsWith("--port=", StringComparison.OrdinalIgnoreCase));
    return arg != null && int.TryParse(arg["--port=".Length..], out int p) && p > 0 ? p : null;
}

static int GetFreePort()
{
    using var listener = new TcpListener(IPAddress.Loopback, 0);
    listener.Start();
    return ((IPEndPoint)listener.LocalEndpoint).Port;
}

static string ResolveScenariosDirectory()
{
    // Search upward so both Visual Studio (src/HospitalScheduler) and published /bin find the repo's /scenarios folder
    var dir = new DirectoryInfo(AppContext.BaseDirectory);
    for (int i = 0; i < 6 && dir != null; i++)
    {
        string candidate = Path.Combine(dir.FullName, "scenarios");
        if (Directory.Exists(candidate)) return candidate;
        dir = dir.Parent;
    }

    string fallback = Path.Combine(AppContext.BaseDirectory, "scenarios");
    Directory.CreateDirectory(fallback);
    return fallback;
}