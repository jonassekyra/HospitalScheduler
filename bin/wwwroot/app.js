// Author: Jonáš Sekyra 
//School Project: Hospital Shift Scheduler(SPŠE Ječná)

const WEEKDAYS = ["", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun"];

let cachedSolutions = [];
let lastStoredCount = -1;
let lastRunId = "";

const DEFAULT_CONFIG = {
    name: "VO1 - Simple Scheduling",
    totalDays: 2,
    startDayOfWeek: 1,
    global: { maxShiftsPerDay: 1, noDayAfterNight: false, noConsecutiveNights: false },
    defaultDayShift: { requiredDoctors: 1, requiredQualifications: {} },
    defaultNightShift: { requiredDoctors: 1, requiredQualifications: {} },
    doctors: [{ name: "Adam" }, { name: "Barbora" }],
    pairRules: [],
    solver: {
        mode: "Unlimited",
        limitCount: 10,
        timeoutSeconds: 30,
        workerCount: Math.max(1, navigator.hardwareConcurrency || 4),
        splitDepth: 2,
        maxStoredSolutions: 200
    }
};

// --- Tab navigation ---

function openTab(tabName) {
    const names = ["setup", "monitor", "results"];
    for (const name of names) {
        document.getElementById("tab-" + name).classList.toggle("active", name === tabName);
        document.getElementById("tabBtn-" + name).classList.toggle("active", name === tabName);
    }
}

// --- Configuration helpers ---

function readConfigFromEditor() {
    try {
        return JSON.parse(document.getElementById("jsonText").value);
    } catch (err) {
        alert("Invalid JSON: " + err.message);
        return null;
    }
}

function writeConfigToEditor(cfg) {
    document.getElementById("jsonText").value = JSON.stringify(cfg, null, 2);

    const solver = cfg.solver || {};
    document.getElementById("sMode").value = solver.mode || "Unlimited";
    document.getElementById("sLimit").value = solver.limitCount ?? 10;
    document.getElementById("sTimeout").value = solver.timeoutSeconds ?? 30;
    document.getElementById("sWorkers").value = solver.workerCount ?? 4;
    updateModeInputs();
}

function updateModeInputs() {
    const mode = document.getElementById("sMode").value;
    document.getElementById("sLimit").disabled = mode !== "Limit";
    document.getElementById("sTimeout").disabled = mode !== "Timeout";
}

function applyQuickSettings() {
    updateModeInputs();
    const cfg = readConfigFromEditor();
    if (!cfg) return;

    cfg.solver = cfg.solver || {};
    cfg.solver.mode = document.getElementById("sMode").value;
    cfg.solver.limitCount = Math.max(1, parseInt(document.getElementById("sLimit").value, 10) || 1);
    cfg.solver.timeoutSeconds = Math.max(1, parseInt(document.getElementById("sTimeout").value, 10) || 1);
    cfg.solver.workerCount = Math.max(1, parseInt(document.getElementById("sWorkers").value, 10) || 1);

    document.getElementById("jsonText").value = JSON.stringify(cfg, null, 2);
}

// --- Backend API calls ---

async function apiPost(url, body) {
    const res = await fetch(url, {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: body ? JSON.stringify(body) : undefined
    });
    return res.json();
}

async function runPreflight() {
    const cfg = readConfigFromEditor();
    if (!cfg) return;
    const report = await apiPost("/api/preflight", cfg);
    renderPreflight(report);
}

async function startSolver() {
    const cfg = readConfigFromEditor();
    if (!cfg) return;

    cachedSolutions = [];
    lastStoredCount = -1;

    const res = await apiPost("/api/start", cfg);
    if (res.report) renderPreflight(res.report);
    if (res.started) openTab("monitor");
}

async function restartSolver() {
    cachedSolutions = [];
    lastStoredCount = -1;
    const res = await apiPost("/api/restart");
    if (res.started) openTab("monitor");
}

async function quitApp() {
    if (!confirm("Terminate all worker threads and shut down?")) return;
    await apiPost("/api/shutdown");
    document.body.innerHTML = "<h2 style='padding:30px'>Application stopped cleanly. You may close this tab.</h2>";
}

// --- Scenario file management ---

async function refreshScenarios() {
    const res = await fetch("/api/scenarios");
    const files = await res.json();

    const select = document.getElementById("scenarioSelect");
    select.innerHTML = `<option value="">-- Select Scenario (${files.length}) --</option>`;
    for (const file of files) {
        select.innerHTML += `<option value="${file}">${file}</option>`;
    }
}

async function loadScenario() {
    const name = document.getElementById("scenarioSelect").value;
    if (!name) return;

    const res = await fetch("/api/scenarios/" + encodeURIComponent(name));
    const cfg = await res.json();
    writeConfigToEditor(cfg);
    runPreflight();
}

async function saveScenario() {
    const cfg = readConfigFromEditor();
    if (!cfg) return;

    const defaultName = (cfg.name || "custom").replace(/[^a-z0-9_-]/gi, "_") + ".json";
    const name = prompt("Save scenario filename:", defaultName);
    if (!name) return;

    await apiPost("/api/scenarios/" + encodeURIComponent(name), cfg);
    await refreshScenarios();
}

// --- Rendering functions ---

function renderPreflight(report) {
    const box = document.getElementById("preflightBox");
    if (!report) {
        box.innerHTML = "";
        return;
    }

    let html = "";
    if (report.errors && report.errors.length > 0) {
        html += "<div class='banner err'><strong>Preflight Errors (Unsatisfiable):</strong><ul>";
        for (const err of report.errors) html += `<li>${err}</li>`;
        html += "</ul></div>";
    }
    if (report.warnings && report.warnings.length > 0) {
        html += "<div class='banner warn'><strong>Ethical / Operational Warnings:</strong><ul>";
        for (const warn of report.warnings) html += `<li>${warn}</li>`;
        html += "</ul></div>";
    }
    box.innerHTML = html;
}

function renderHeatmap(counts) {
    const grid = document.getElementById("heatmapGrid");
    if (!counts || counts.length === 0) {
        grid.innerHTML = "<span class='muted'>Run a calculation to see shift bottlenecks.</span>";
        return;
    }

    const maxVal = Math.max(1, ...counts);
    let html = "";
    for (let slot = 0; slot < counts.length; slot++) {
        const val = counts[slot];
        const day = Math.floor(slot / 2) + 1;
        const shiftName = slot % 2 === 0 ? "Day" : "Night";
        const hue = Math.round(120 * (1 - val / maxVal));
        const bg = val === 0 ? "#f1f5f9" : `hsl(${hue}, 80%, 88%)`;
        html += `<div class="heat-cell" style="background:${bg}"><strong>D${day} ${shiftName}</strong><br/>${val.toLocaleString()}</div>`;
    }
    grid.innerHTML = html;
}

function renderSelectedSolution() {
    const index = parseInt(document.getElementById("solutionSelect").value, 10);
    const sol = cachedSolutions[index];
    if (!sol) return;

    // Count how many shifts each doctor works in this schedule
    const workload = {};
    for (const day of sol.days) {
        for (const doc of day.dayShift) workload[doc] = (workload[doc] || 0) + 1;
        for (const doc of day.nightShift) workload[doc] = (workload[doc] || 0) + 1;
    }

    let summaryHtml = "<span class='muted'>Workload:</span>";
    for (const [doc, count] of Object.entries(workload)) {
        summaryHtml += `<span class="badge">${doc}: ${count}</span>`;
    }
    document.getElementById("scheduleSummary").innerHTML = summaryHtml;

    let rowsHtml = "";
    for (const d of sol.days) {
        rowsHtml += `<tr>
      <td>Day ${d.day}</td>
      <td>${WEEKDAYS[d.dayOfWeek]}</td>
      <td>${d.dayShift.join(", ")}</td>
      <td>${d.nightShift.join(", ")}</td>
    </tr>`;
    }

    document.getElementById("scheduleWrap").innerHTML =
        `<table>
      <thead><tr><th>Day</th><th>Weekday</th><th>Day Shift (07:00–19:00)</th><th>Night Shift (19:00–07:00)</th></tr></thead>
      <tbody>${rowsHtml}</tbody>
    </table>`;
}

function exportCsv() {
    const index = parseInt(document.getElementById("solutionSelect").value, 10);
    const sol = cachedSolutions[index];
    if (!sol) return alert("No schedule selected.");

    const lines = ["Day,Weekday,Day Shift,Night Shift"];
    for (const d of sol.days) {
        lines.push(`${d.day},${WEEKDAYS[d.dayOfWeek]},"${d.dayShift.join("; ")}","${d.nightShift.join("; ")}"`);
    }

    const blob = new Blob([lines.join("\n")], { type: "text/csv" });
    const link = document.createElement("a");
    link.href = URL.createObjectURL(blob);
    link.download = "hospital_schedule.csv";
    link.click();
}

// --- Live status polling (every 400 ms) ---

async function pollStatus() {
    try {
        const res = await fetch("/api/status");
        const s = await res.json();

        const badge = document.getElementById("stateBadge");
        badge.textContent = s.state;
        badge.className = "badge st-" + s.state;

        document.getElementById("stSolutions").textContent = s.totalSolutions.toLocaleString();
        document.getElementById("stNodes").textContent = s.exploredNodes.toLocaleString();
        document.getElementById("stTime").textContent = s.elapsedSeconds.toFixed(2) + " s";
        document.getElementById("stTasks").textContent = `${s.completedTasks} / ${s.totalTasks}`;
        document.getElementById("stReason").textContent = s.stopReason || (s.state === "Running" ? "Running..." : "Waiting for user command.");
        document.getElementById("tabSolCount").textContent = s.storedSolutionsCount;

        document.getElementById("btnPause").disabled = s.state !== "Running";
        document.getElementById("btnResume").disabled = s.state !== "Paused";

        
        renderHeatmap(s.backtrackHeatmap);

        // Update worker threads table
        const workersBody = document.getElementById("workersBody");
        if (s.workers.length === 0) {
            workersBody.innerHTML = "<tr><td colspan='5' class='muted'>No active workers.</td></tr>";
        } else {
            let rows = "";
            for (const w of s.workers) {
                rows += `<tr>
          <td>Worker #${w.workerId}</td>
          <td><span class="badge st-${w.state}">${w.state}</span></td>
          <td>${w.currentTaskId ?? "-"}</td>
          <td>${w.exploredNodes.toLocaleString()}</td>
          <td>${w.solutionsFound.toLocaleString()}</td>
        </tr>`;
            }
            workersBody.innerHTML = rows;
        }

        // Update audit log
        document.getElementById("logPath").textContent = s.logFilePath || "";
        if (s.recentLogs && s.recentLogs.length > 0) {
            const logBox = document.getElementById("logBox");
            logBox.textContent = s.recentLogs.join("\n");
            logBox.scrollTop = logBox.scrollHeight;
        }

        // Fetch full schedules only when the count or run ID changes
        if (s.storedSolutionsCount !== lastStoredCount || s.runId !== lastRunId) {
            lastStoredCount = s.storedSolutionsCount;
            lastRunId = s.runId;

            if (s.storedSolutionsCount > 0) {
                const solRes = await fetch("/api/solutions?max=50");
                cachedSolutions = await solRes.json();

                const select = document.getElementById("solutionSelect");
                select.innerHTML = "";
                for (let i = 0; i < cachedSolutions.length; i++) {
                    select.innerHTML += `<option value="${i}">Schedule #${i + 1} (Pref. Score: ${cachedSolutions[i].score})</option>`;
                }
                renderSelectedSolution();
            } else {
                document.getElementById("solutionSelect").innerHTML = "";
                document.getElementById("scheduleSummary").innerHTML = "";
                document.getElementById("scheduleWrap").innerHTML = "<span class='muted'>No schedules available.</span>";
            }
        }
    } catch {
        // Ignore fetch errors while the server is shutting down
    }
}

// --- Quick JSON builder helpers for live scenario editing ---

function mutateConfigJson(mutator) {
    const el = document.getElementById("jsonText");
    let cfg;
    try {
        cfg = JSON.parse(el.value);
    } catch (err) {
        alert("Invalid JSON syntax — fix it before inserting:\n" + err.message);
        return false;
    }

    mutator(cfg);
    el.value = JSON.stringify(cfg, null, 2);
    el.focus();
    el.scrollTop = el.scrollHeight;
    return true;
}

function formatJsonEditor() {
    mutateConfigJson(() => { });
}

function addDoctorSnippet() {
    const name = prompt("Doctor name:", "NewDoctor");
    if (name === null) return;

    mutateConfigJson(cfg => {
        cfg.doctors = cfg.doctors || [];
        cfg.doctors.push({
            name: name.trim() || `Doctor${cfg.doctors.length + 1}`,
            qualifications: [],
            minTotalShifts: 0,
            maxTotalShifts: null,
            minShiftsPerWeek: null,
            maxShiftsPerWeek: null,
            minDayShiftsPerWeek: null,
            minNightShiftsPerWeek: null,
            noDayAfterNight: false,
            noConsecutiveNights: false,
            maxConsecutiveWorkDays: null,
            onlyDayShifts: false,
            onlyNightShifts: false,
            unavailableDaysOfWeek: [],
            availableOverrideDays: [],
            unavailableWindows: [],
            preferredShift: null
        });
    });
}

function addUnavailableWindowSnippet() {
    const docName = prompt("Doctor name for absence/vacation (leave empty for first doctor):", "");
    if (docName === null) return;

    const fromDay = parseInt(prompt("From day (1..TotalDays):", "1"), 10);
    if (Number.isNaN(fromDay)) return;

    const toDay = parseInt(prompt("To day (1..TotalDays):", String(fromDay)), 10);
    if (Number.isNaN(toDay)) return;

    mutateConfigJson(cfg => {
        cfg.doctors = cfg.doctors || [];
        const doc = docName.trim()
            ? cfg.doctors.find(d => d.name.toLowerCase() === docName.trim().toLowerCase())
            : cfg.doctors[0];

        if (!doc) {
            alert(`Doctor '${docName}' not found in current configuration.`);
            return;
        }
        doc.unavailableWindows = doc.unavailableWindows || [];
        doc.unavailableWindows.push({ fromDay, toDay, shift: null });
    });
}

function addPairRuleSnippet() {
    mutateConfigJson(cfg => {
        cfg.pairRules = cfg.pairRules || [];
        const names = (cfg.doctors || []).map(d => d.name);
        cfg.pairRules.push({
            type: "CannotWorkTogether",
            primaryDoctor: names[0] || "DoctorA",
            targetDoctors: [names[1] || "DoctorB"],
            onlyOnWeekdays: null
        });
    });
}

function addShiftOverrideSnippet() {
    mutateConfigJson(cfg => {
        cfg.shiftOverrides = cfg.shiftOverrides || [];
        cfg.shiftOverrides.push({
            day: 1,
            shift: "Day",
            requirement: {
                requiredDoctors: 2,
                requiredQualifications: {}
            }
        });
    });
}

// Initial startup
writeConfigToEditor(DEFAULT_CONFIG);
refreshScenarios();
setInterval(pollStatus, 400);