# SleepOS — Complete UI Redesign Specification

## 1. Visual Identity & Brand Direction

SleepOS moves from a flat dark-purple prototype to a **precision commercial Windows performance cockpit** inspired by modern pro utilities: restrained, crisp, legible, high-contrast, and calm under load.

### Color System — Dark Mode (Default)
| Token | Hex | Purpose |
|---|---|---|
| `BgVoidBrush` | `#07070B` | Deep obsidian window backdrop |
| `BgCanvasBrush` | `#0B0B11` | Main content canvas (translucent over Mica/Acrylic when enabled) |
| `BgSidebarBrush` | `#09090F` | Navigation rail |
| `BgTopBarBrush` | `#0A0A10` | Integrated title bar |
| `SurfaceAnthraciteBrush` | `#12121A` | Primary card surface (anthracite) |
| `SurfaceElevatedBrush` | `#181823` | Hover cards, popups, dialogs, command palette |
| `SurfaceSubtleBrush` | `#0F0F16` | Inset list wells, chart frames, inputs |
| `BorderSubtleBrush` | `#232332` | Hairline 1px card/divider border |
| `BorderStrongBrush` | `#343248` | Interactive control border, focus outline |
| `AccentPrimaryBrush` | `#A020F0` | Signature neon purple accent (used purposefully, never smeared) |
| `AccentSoftBrush` | `#B85BFF` | Secondary highlight, hover border, icons |
| `AccentMutedBrush` | `#241432` | Selected nav pill, subtle badge fill |
| `AccentBorderBrush` | `#5E288A` | Selected pill border, active tab indicator |
| `TextPrimaryBrush` | `#F4F4F8` | Primary headings & values |
| `TextSecondaryBrush` | `#A8A7BD` | Body labels & subtitles |
| `TextTertiaryBrush` | `#6F6E85` | Micro-captions, column headers, hints |
| `SuccessBrush` | `#22C55E` | Nominal, enabled, verified, restored |
| `WarningBrush` | `#F59E0B` | Under load, review, caution, medium risk |
| `DangerBrush` | `#F43F5E` | Errors, high risk, destructive confirmation |
| `InfoBrush` | `#38BDF8` | Network/download, informational notes |

### Alternate Accents & Light Mode
- Accents: **Neon Purple (`#A020F0`, default)**, **Electric Blue (`#3B82F6`)**, **Emerald Mint (`#10B981`)**.
- Light Mode preserved with clean neutral surfaces (`#F6F7FB` canvas, `#FFFFFF` cards, `#E2E5EE` borders, accessible dark text `#14151F`, adjusted accent contrast).

---

## 2. Glassmorphism & Window Chrome

- **Replace** `AllowsTransparency="True"` (which blocks DWM blur, disables hardware-accelerated composition, hurts resize FPS, and maximizes over the taskbar) with **`WindowChrome`** (`CaptionHeight="52"`, `ResizeBorderThickness="6"`, `GlassFrameThickness="-1"`).
- **Windows 11 DWM Integration** (`dwmapi.dll`):
  - `DWMWA_USE_IMMERSIVE_DARK_MODE` synced with Dark/Light mode
  - `DWMWA_WINDOW_CORNER_PREFERENCE` = `DWMWCP_ROUND`
  - `DWMWA_SYSTEMBACKDROP_TYPE` = `DWMSBT_MAINWINDOW` (Mica) or `DWMSBT_TRANSIENTWINDOW` (Acrylic) when glass backdrop is enabled (graceful no-op on Windows 10)
  - Subtle layered semi-transparent card fills + hairline top specular border (`#1AFFFFFF` -> `#04FFFFFF`) for true glass depth without heavy `DropShadowEffect` blur passes that tank GPU/idle rendering!
- **Avoid**: Heavy multi-layer glow shadows, oversized rounded corners on compact rows, rainbow gradients, or cluttered borders.

---

## 3. Typography & Iconography

- Font stack: `Segoe UI Variable Display, Segoe UI Variable Text, Segoe UI` (clean fallback on Windows 10).
- Scale:
  - Page Title: `26px` Bold (letter-spacing `-0.4` look via crisp hierarchy)
  - Section Heading: `16px` SemiBold
  - Card Kicker / Overline: `10px` Bold, Uppercase, `Muted`
  - KPI Primary Value: `28px` Bold (tabular feel, consistent baseline)
  - Body / Descriptions: `12.5px` Regular
  - Meta / Table sub-lines: `11px` Regular
  - Micro badges: `9.5px` Bold
- Icons: Auto-detect `Segoe Fluent Icons` (Windows 11) vs `Segoe MDL2 Assets` (Windows 10) so zero missing glyph boxes ever appear.
- Brand Icon: Custom crisp geometric SleepOS vector emblem (crescent moon + performance pulse arc) rendered in purple gradient — also exported as `BitmapSource`/`Icon` for the system tray & window icon!

---

## 4. Layout System & Navigation Architecture

### Shell Anatomy
- **Top Bar (`52px`)**: Brand mark + active page breadcrumb, live status pill (Power Plan / Gaming Mode), Notification Bell with unread counter dot, `Ctrl+K` Command Palette button, crisp Minimize / Maximize / Close buttons (no bulky oversized borders).
- **Collapsible Sidebar (`236px` expanded / `68px` rail)**:
  - **Monitor**: Dashboard, Hardware & Drivers, Network
  - **Optimize**: Gaming Optimizer, System Optimizer, Memory Saver
  - **System**: Process Manager, System Cleaner, Startup Manager, Maintenance
  - **Manage**: History & Rollback, Settings
  - Footer: Compact live health card (status dot, CPU% / RAM% mini bars, version).
- **Responsive Content Grid**: Scrollable `ScrollViewer` with slim auto-hiding themed scrollbar (replacing hidden un-navigable scrollbars!), max comfortable rhythm (`24px`–`28px` page margin, `12px`–`16px` card gutters, `18px`–`20px` card padding, `12px`–`16px` corner radius).

### Reusable Components (`SleepOS.App/Controls/`)
1. `MetricCard` — Icon badge, title, real value, sub-label, optional `DonutGauge` or bar, live sparkline polyline + min/max tooltip.
2. `LiveAreaChart` — Custom GPU-friendly vector area chart supporting multi-series (CPU, RAM, GPU, Disk, Net), Y-axis labels, time axis, filled subtle purple gradient, hover crosshair & value tooltip.
3. `DonutGauge` — Smooth circular arc ring (`0`–`100%`) with rounded stroke caps and center percentage.
4. `StatusPill` — Tinted pill badge (`Nominal`, `Protected`, `Active`, `Reversible`, `Caution`, `Unavailable`).
5. `ConfirmDialog` — In-app glass modal dialog replacing Win32 `MessageBox`, displaying structured change list, risk badge, irreversibility note, and Confirm/Cancel actions.

---

## 5. Page-by-Page Redesign Inventory

All 12 pages are completely redesigned as modular `UserControl` views:
1. **DashboardView** — System cockpit hero + 6 live KPI cards + interactive multi-metric historical chart + storage & power overview + recommendations teaser + top processes + active games + quick actions + recent activity.
2. **GamingOptimizerView** — Gaming mode hero switch, active detected games, installed game library scanner (Steam/Epic/GOG/Xbox), manual exe picker, rich per-game profile cards, session benchmark history.
3. **OptimizerView** — Performance mode selector, Windows power scheme cards (all installed plans, rollback button), recommendation cards with Change/Effect/Risk/Confirm/Reversible chips, benchmark capture & delta comparison.
4. **ProcessManagerView** — Search bar, filter chips, sort selector, rich virtualized data list with icons, PID, CPU%, RAM (working set & private), Disk I/O, priority, EcoQoS/Memory priority badges, Protected badge, slide-in detail inspector panel, safe bulk/single actions.
5. **MemorySaverView** — Real memory breakdown bar (Used / Available / Committed / Pagefile), aggressiveness selector, opt-in application rule cards, active SleepOS policy list, honest diagnostics panel.
6. **SystemCleanerView** — Storage drive capacity cards, category scan cards with checkboxes & age selector (Temp, Crash Dumps, Shader/Thumb Cache, Browser Cache analysis, Recycle Bin, Duplicate Shortcuts, Browser Tabs extension info), file preview table + largest files, selective cleanup with modal confirmation.
7. **StartupManagerView** — SleepOS sign-in configuration + full Windows startup entries table (HKCU/HKLM/Startup folder) with reversible enable/disable toggle & impact/source tags.
8. **HardwareView** — Tabbed Hardware Inventory (categorized component cards with copyable specs) + Signed Drivers table (searchable by name/class/provider).
9. **NetworkView** — Live upload/download area chart, adapter cards with copyable IP/DNS, ping/jitter/packet-loss tester with target presets, probe bar visualizer, session test history, DNS flush.
10. **MaintenanceCenterView** — Official Windows maintenance launchers (Update, Storage, Power, Task Manager, Device Manager, Defender, Display, Network, System Info, Disk Cleanup), Explorer restart with confirmation, health diagnostic snapshot, Export System Report (Markdown/JSON/Text).
11. **HistoryRollbackView** — Active SleepOS modifications panel (per-item & Restore All), power plan restore, persistent chronological optimization & cleanup log (searchable & filterable), benchmark history chart & table.
12. **SettingsView** — Searchable categorized settings: Appearance (Color mode, Accent, Glass backdrop, Motion), Monitoring (Refresh interval, Auto-refresh), Automation (Memory Saver, Gaming Mode, High CPU analysis), Startup, Updates, Keyboard Shortcuts, Logs & Diagnostics, About.

---

## 6. Motion & Rendering Performance Rules

- Animations respect `PageAnimationsEnabled` toggle instantaneously.
- Keep transitions short and purposeful (`150ms`–`220ms` cubic ease-out fade + subtle `6px` slide; hover border/fill `120ms`).
- No infinite CPU-burning `DropShadowEffect` animations; replace rotating hero orbit `DoubleAnimation` with subtle optional lightweight transform only when visible and enabled.
- Virtualized `ListView` (`VirtualizingPanel.IsVirtualizing="True"`, `VirtualizationMode="Recycling"`) for large process, driver, and cleanup file lists.
- Freeze `SolidColorBrush` / `BitmapSource` instances where static.
