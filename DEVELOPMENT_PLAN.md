# SleepOS — Complete Overhaul Development Plan

**Branch:** `feat/sleepos-overhaul`  
**Base Commit:** `6abcbdb` (`Prepare SleepOS v1.0.11 release`)  
**Target Platform:** Windows 10/11 (x64), .NET 10 (`net10.0-windows` app, `net10.0` libraries/tests)  
**Architecture:** WPF + MVVM (`CommunityToolkit.Mvvm`), Dependency Injection (`Microsoft.Extensions.DependencyInjection`), Structured Logging (`Microsoft.Extensions.Logging`)

---

## 1. Repository Audit Summary

### Current Solution Layout (`SleepOS.slnx`)
| Project | Target | Current Role | Key Findings |
|---|---|---|---|
| `SleepOS.App` | `net10.0-windows` | WPF UI, DI host, Velopack entry | `MainWindow.xaml` (2,042 lines), `MainWindow.xaml.cs` (988 lines), `MainWindowViewModel.cs` (2,287 lines) — monolithic; `RefreshMetrics()` runs WMI + `powershell.exe` **synchronously on UI thread**; unused `App.xaml` brushes; `AllowsTransparency="True"` disables DWM blur & overlaps taskbar on maximize; missing `BorderBrush` resource on line 887; overlapping Grid row in `ApplicationManagerCard`. |
| `SleepOS.Core` | `net10.0` | Shared DTOs/models (`Class1.cs`) | Compact (122 lines). Needs expanded models for cleaner previews, startup items, driver info, storage overview, rollback/history entries, gaming profiles, notifications, recommendations, and extended process/system metrics. |
| `SleepOS.Monitoring` | `net10.0` | System metrics, hardware & network diagnostics | **Critical bug:** queries non-existent `Win32_PerfFormattedData_Counters_GPUEngine` / `LoadPercentage` on Windows 11 26300 (real class is `Win32_PerfFormattedData_GPUPerformanceCounters_GPUEngine` / `UtilizationPercentage`). `CpuTemperatureC`, `GpuTemperatureC`, `VramUsedGb`, `TotalVramGb` are never populated. Network/CPU poll WMI instead of fast native APIs. `GetProcesses()` only captures top 8 without disk I/O or full list. |
| `SleepOS.System` | `net10.0` | Process, power, startup, temp cleanup, desktop shortcuts | `GetActivePowerProfile()` spawns `powershell.exe` every 5s instead of `powrprof.dll`! `GetRunningServiceProcessIds()` queries WMI on every scan without short TTL cache. No `StartupItemsService` for Windows startup items. Temp cleanup lacks category previews, age filter, Recycle Bin query/empty, and storage overview. No rollback listing API. |
| `SleepOS.Games` | `net10.0` | Game detection (`Class1.cs`) | Always returns a fake `"No active game detected"` item when idle (breaks empty checks). Only 13 hardcoded process names. No installed game discovery (Steam/Epic/GOG/Xbox) or session tracking. |
| `SleepOS.Optimizer` | `net10.0` | Power profile metadata (`Class1.cs`) | Static 2-item list only. Needs a transparent, evidence-based `OptimizationRecommendationEngine` with risk/effect/reversibility metadata. |
| `SleepOS.Overlay` | `net10.0` | Stub `OverlayService` | Unused in DI/UI. Expand safely with in-app telemetry snapshot model (no game injection / anti-cheat safe). |
| `SleepOS.Settings` | `net10.0` | JSON persistence (`Class1.cs`) | Non-atomic `File.WriteAllText`, no corrupt-file backup, no thread lock, no schema version, no persistent operation history/rollback log store. |
| `SleepOS.Updater` | `net10.0` | Velopack GitHub updater | Clean; keep `SchlafendesRelaxo/SleepOS` contract intact and add safe version/release check metadata. |
| `SleepOS.Tests` | `net10.0` | xUnit tests (44 passing) | Covers settings, shortcuts, game matching, hardware formatting, ping summary, policy rules, process safety, temp cleanup, power formatting, startup command. Missing tests for cleaner categories, recommendation engine, rollback/history store, report builder, startup approval parsing, extended game profiles, and ViewModel/monitoring logic. |

### Verified Host Environment
- OS: Microsoft Windows 11 Pro `10.0.26300` (Build 26300), German locale
- .NET SDK: `10.0.403`
- Node.js: `v26.7.0` (for `BrowserDuplicateTabs` JS tests)
- GPU(s): `NVIDIA GeForce RTX 5060 Ti` (supports `nvidia-smi` / NVML), `AMD Radeon(TM) Graphics`, `StarDesk Virtual Display Adapter`
- Power schemes: Balanced (`381b4222-...`), High performance (`8c5e7fda-...`), Power saver (`a1841308-...`)
- `gh` CLI: Not installed locally (push/PR link status will be reported honestly at delivery)
- Baseline: Debug build `0 warnings / 0 errors`; xUnit `44/44 passed` (581 ms)

---

## 2. Target Architecture

### Layered Modular Design
- **`SleepOS.Core`**: Pure DTOs, enums, records, and contracts (no Windows UI dependency).
- **`SleepOS.Monitoring`**: Fast, non-blocking, low-overhead real telemetry (`GetSystemTimes` CPU, `GlobalMemoryStatusEx` RAM/commit/pagefile, `NetworkInterface` byte-rate deltas, `nvml.dll` P/Invoke with WMI GPU Engine fallback, optional safe ACPI/ThermalZone temperature reads, `GetProcessIoCounters` disk I/O), `HardwareInventoryService`, `DriverInventoryService`, `NetworkDiagnosticsService`, `SystemReportBuilder`.
- **`SleepOS.System`**: `powrprof.dll` power scheme enumeration/switching/rollback, fast SCM-based service PID protection (`EnumServicesStatusEx` with WMI fallback, fail-closed), `ProcessManagementService` with cached version info, active rollback registry, individual & global restore, `SystemCleanerService` (multi-category previews, Recycle Bin, storage drives, symlink-safe), `StartupItemsService` (HKCU/HKLM Run + Startup folders + reversible `StartupApproved\Run`), `DesktopShortcutService`, `WindowsStartupService`.
- **`SleepOS.Games`**: Expanded known games catalog + launcher exclusions, read-only Steam/Epic/GOG/Xbox discovery, custom executable profiles with rich per-game settings, `GameSessionTracker` with before/after benchmark capture.
- **`SleepOS.Optimizer`**: `OptimizationProfiles` + `OptimizationRecommendationEngine` (real condition-driven recommendations with `WhatItChanges`, `ExpectedEffect`, `Risks`, `IsReversible`, `RiskLevel`).
- **`SleepOS.Overlay`**: Safe in-app telemetry snapshot service (no DLL injection / hooks).
- **`SleepOS.Settings`**: Thread-safe atomic `JsonAppSettingsStore` (with corrupt-file recovery & schema versioning) + `JsonOperationHistoryStore` (persistent optimization log, cleanup history, rollback snapshots, notifications).
- **`SleepOS.Updater`**: Preserved Velopack updater with non-blocking update check metadata.
- **`SleepOS.App`**:
  - `Themes/` — Centralized `Palette.Dark.xaml`, `Palette.Light.xaml`, `Typography.xaml`, `Controls.xaml`
  - `Controls/` — `MetricCard`, `LiveAreaChart`, `DonutGauge`, `StatusPill`, `ConfirmDialog`
  - `Services/` — `ThemeManager` (DWM rounded corners + Mica/Acrylic backdrop with safe fallback), `IconHelper`, `FileLoggerProvider`, `NotificationService`, `DialogService`
  - `ViewModels/` — `MainWindowViewModel` shell + 12 domain ViewModels (`CommunityToolkit.Mvvm`)
  - `Views/` — 12 focused XAML UserControls (no monolith!)

---

## 3. Non-Negotiable Engineering & Safety Principles

1. **Real data only**: Every metric, chart, temperature, VRAM, disk rate, and driver detail comes from Windows APIs or shows `Unavailable`. Zero fabricated telemetry.
2. **Honest optimization**: No placebo RAM cleaners, no guaranteed FPS claims, no blind undocumented registry tweaks.
3. **Fail-closed safety**: Critical OS processes, Windows services, Windows-folder binaries, and SleepOS itself are always protected. `RealTime` and `High` priorities are blocked.
4. **Reversibility & auditability**: Every system/process/power/startup change records before-state, effect, and risk, logs to operation history, and exposes rollback in the Restore & Rollback Center.
5. **Low idle overhead**: Zero `powershell.exe` spawning; zero UI-thread WMI calls; `PeriodicTimer` / async `Task.Run` background polling; proper cancellation and `IDisposable` cleanup.
6. **Dependency discipline**: Use existing open-source packages (`CommunityToolkit.Mvvm`, `Microsoft.Extensions.DependencyInjection`, `Microsoft.Extensions.Logging`, `System.Management`, `Velopack`) plus clean native Win32 P/Invoke and custom WPF controls. Zero paid APIs.

---

## 4. SubAgent Coordination & File Ownership

| Role | Responsibility | Owned Scope |
|---|---|---|
| Main Coordinator | Architecture, `SleepOS.Core`, integration, git commits, status tracking | `SleepOS.slnx`, `SleepOS.Core/*`, `*.md`, `SleepOS.App` wiring |
| Agent 1 — UI/UX Designer | Audit existing UI, define design tokens, spacing, hierarchy & UX review | Read-only design audit + `UI_REDESIGN.md` input |
| Agent 2 — WPF Developer | Modular XAML themes, reusable controls, views | `SleepOS.App/Themes/*`, `SleepOS.App/Controls/*`, `SleepOS.App/Views/*` (disjoint batches) |
| Agent 3 — Performance Engineer | Real telemetry, NVML/WMI GPU fix, CPU/net/disk deltas, drivers, reports | `SleepOS.Monitoring/*` |
| Agent 4 — Gaming Optimization Engineer | Game detection, store scanners, profiles, session tracker, recommendations | `SleepOS.Games/*`, `SleepOS.Optimizer/*`, `SleepOS.Overlay/*` |
| Agent 5 — Windows Systems Engineer | Power API, SCM process guard, cleaner, startup manager, atomic settings/history | `SleepOS.System/*`, `SleepOS.Settings/*` |
| Agent 6 — QA Engineer | Automated tests, build checks, regression verification, JS tests | `SleepOS.Tests/*` |
| Agent 7 — Security Engineer | Audit privileged APIs, symlink safety, process guards, rollback, updater | Read-only security audit + Phase 9 verification |

---

## 5. Phased Execution & Commit Strategy

1. **Phase 1**: Repository analysis, docs, and `SleepOS.Core` model expansion.
2. **Phase 2**: Design system (`Themes/`), DWM glassmorphism window shell (`WindowChrome`), reusable `Controls/`.
3. **Phase 3**: High-performance telemetry (`SleepOS.Monitoring`) & redesigned `DashboardView`.
4. **Phase 4**: Gaming engine (`SleepOS.Games`, `SleepOS.Optimizer`) & `GamingOptimizerView`.
5. **Phase 5**: Windows power & optimization engine (`SleepOS.System`, `OptimizerView`).
6. **Phase 6**: Full `ProcessManagerView` & `MemorySaverView` with live protection & rollback.
7. **Phase 7**: Safe `SystemCleanerView`, `StartupManagerView`, & `MaintenanceCenterView`.
8. **Phase 8**: `HardwareView` (+ Drivers), `NetworkView`, `HistoryRollbackView`, `SettingsView`, Command Palette, Notification Center, Shortcuts, Report Export.
9. **Phase 9**: Security audit fixes, rollback verification, performance tuning.
10. **Phase 10**: Comprehensive unit/integration tests, Debug & Release builds, XAML checks, release prep, final delivery report.

Each phase ends with `dotnet build` + `dotnet test`, updating `IMPLEMENTATION_STATUS.md`, and a clean git commit on `feat/sleepos-overhaul`.
