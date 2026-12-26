# SleepOS — Feature Roadmap

Status legend: `[ ]` Planned · `[~]` In Progress · `[x]` Implemented & Verified · `[!]` Deferred / Out of Scope with reason

## Core Platform & Shell
- [ ] Modular WPF architecture (12 Views, 12 ViewModels, Themes, reusable Controls)
- [ ] Deep obsidian/anthracite glassmorphism theme (`#A020F0` default + Blue/Mint + Light mode)
- [ ] Windows 11 DWM rounded corners, dark titlebar, optional Mica/Acrylic backdrop with Win10 fallback
- [ ] Custom geometric SleepOS window & tray icon + Segoe Fluent Icons / MDL2 fallback
- [ ] Global `Ctrl+K` Command Palette with keyboard navigation (Up/Down/Enter/Esc)
- [ ] Global keyboard shortcuts (`Ctrl+1..9`, `F5`, `Ctrl+,`, `Ctrl+Shift+G`, `Esc`)
- [ ] In-app Notification Center drawer & transient toast notifications
- [ ] In-app custom glass confirmation dialogs (replacing native `MessageBox`)
- [ ] Structured rolling file logging (`Microsoft.Extensions.Logging`)
- [ ] Single-instance activation guard & crash-safe temporary policy rollback on exit

## Dashboard & Real Hardware Monitoring
- [ ] Microsecond Win32 `GetSystemTimes` CPU utilization (no WMI polling overhead)
- [ ] Accurate GPU utilization fix (`Win32_PerfFormattedData_GPUPerformanceCounters_GPUEngine`)
- [ ] Real GPU temp, VRAM used/total, power draw & clock via `nvml.dll` when NVIDIA driver present (graceful fallback)
- [ ] RAM used / total / available / committed / pagefile telemetry
- [ ] Multi-drive storage capacity & disk activity (read/write MB/s & % busy)
- [ ] Low-overhead `NetworkInterface` live download/upload throughput deltas
- [ ] Safe CPU temperature probe when exposed by Windows (honestly `Unavailable` when unsupported)
- [ ] Active process count, system uptime, active power plan, gaming mode status
- [ ] Interactive multi-metric historical charts (`5m` / `15m` / `1h`, hover tooltip)
- [ ] System health overview, quick actions, recent activity, hardware summary

## Gaming Optimizer
- [ ] Remove fake `"No active game detected"` placeholder row
- [ ] Expanded game process recognition + launcher exclusions
- [ ] Read-only installed game scanner (Steam, Epic Games, GOG, Xbox/manual browse)
- [ ] Manual executable picker for custom game profiles
- [ ] Per-game profiles (power plan, EcoQoS background policy, memory priority, optional trim on launch, optional process priority, notes)
- [ ] Automatic game session tracking with start/end duration
- [ ] Automatic before/after system benchmark snapshot comparison per session

## Advanced System Optimizer
- [ ] Direct `powrprof.dll` power scheme enumeration & switching (all installed schemes, zero PowerShell!)
- [ ] Power plan rollback to previous scheme
- [ ] Evidence-based `OptimizationRecommendationEngine` with real measured triggers
- [ ] Every optimization discloses: What changes, Expected effect, Risks, Confirmation requirement, Reversibility
- [ ] Performance mode switching (Balanced, Gaming, Extreme Performance, Battery Saver, Custom)
- [ ] Measured benchmark capture, history persistence, and visual before/after comparison

## Process Manager & Memory Saver
- [ ] Full running process list (all accessible processes; critical/service processes clearly badged `Protected`)
- [ ] Columns: icon, name, PID, CPU%, RAM working set + private MB, Disk I/O rate, priority, window/policy state, path
- [ ] Search, filter chips (`All`, `Apps`, `Background`, `High Memory`, `High CPU`, `Protected`), sort by any key
- [ ] Process detail inspector panel (company, version, threads, handles, start time, protection reason, EcoQoS/memory priority state)
- [ ] Priority management (`Idle`, `BelowNormal`, `Normal`, `AboveNormal` with caution; `High`/`RealTime` blocked)
- [ ] End-task confirmation dialog (strictly blocks protected/system/service/self processes)
- [ ] Fast SCM service PID protection (`EnumServicesStatusEx`, fail-closed) + cached `FileVersionInfo`
- [ ] Dedicated Memory Saver page with real memory composition bar & top consumers
- [ ] Opt-in per-app rules, inactivity delay, aggressiveness scaling, honest diagnostics (zero placebo claims)

## System Cleaner, Startup & Maintenance Center
- [ ] Multi-category safe cleaner: User Temp (configurable age 1/7/14/30d), WER crash dumps, D3D/Thumbnail caches, Browser cache analysis (opt-in), Recycle Bin query & confirmed empty
- [ ] File-level cleanup preview table & largest-files analysis, selective cleanup, symlink/reparse safety
- [ ] Multi-drive storage overview bars
- [ ] Duplicate Desktop shortcuts (preserved, Recycle Bin safe) & Duplicate Browser Tabs extension info (preserved)
- [ ] Full Windows Startup Manager (HKCU/HKLM Run + Startup folders + reversible `StartupApproved\Run` toggle)
- [ ] Curated Windows Maintenance Center launchers (Update, Storage, Power, Task Manager, Device Manager, Defender, Display, Network, System Info, Disk Cleanup)
- [ ] Confirmed File Explorer restart

## Hardware, Network, History, Settings & Updates
- [ ] Hardware inventory cards + display refresh rate + copyable details
- [ ] Searchable signed Drivers view (`Win32_PnPSignedDriver`)
- [ ] Network diagnostics: live throughput chart, adapter cards, ICMP ping/jitter/loss test with cancellation & presets, DNS flush
- [ ] Restore & Rollback Center (active live process modifications + per-item/all restore + power plan restore)
- [ ] Persistent Optimization & Operation History store (`history.json`) with filter/search
- [ ] Searchable Settings with appearance, backdrop, refresh, automation, startup, shortcuts, logs, updates, about
- [ ] Exportable system reports (Markdown, JSON, plain text)
- [ ] Velopack GitHub Release update checker (preserved, non-blocking)
- [ ] Full automated test coverage (xUnit + `BrowserDuplicateTabs` JS tests)

## Intentionally Excluded / Out of Scope
- [!] Blind/undocumented registry tweaks or disabling Windows Defender / security services
- [!] Terminating essential Windows processes or kernel/anti-cheat drivers
- [!] In-game DirectX/DLL overlay injection (unsafe for anti-cheat games)
- [!] Paid APIs, cloud telemetry, or fake/estimated FPS counters
