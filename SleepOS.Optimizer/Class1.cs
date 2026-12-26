using SleepOS.Core;

namespace SleepOS.Optimizer;

public static class OptimizationProfiles
{
    public static IReadOnlyList<OptimizationProfile> GetProfiles() =>
    [
        new OptimizationProfile
        {
            Name = "Balanced",
            PlanName = "Windows Balanced",
            SchemeGuid = "381b4222-f694-41f0-9685-ff5bb260df2e",
            Description = "Windows balances responsiveness and power use for everyday use.",
            ExpectedImpact = "A sensible default, especially on laptops. It does not promise a specific FPS increase.",
            ChangeSummary = "Switches only the active Windows power plan to Balanced. No other tweaks are applied.",
            Risks = "None. Built-in Windows default.",
            IsReversible = true,
            IsBuiltIn = true
        },
        new OptimizationProfile
        {
            Name = "High performance",
            PlanName = "Windows High performance",
            SchemeGuid = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c",
            Description = "Selects Windows' built-in High performance power plan.",
            ExpectedImpact = "May reduce CPU frequency ramp-up latency under burst loads; depends on your hardware and cooling.",
            ChangeSummary = "Switches only the active Windows power plan to High performance. No other tweaks are applied.",
            Risks = "Higher idle power draw, fan noise, and battery drain on laptops.",
            IsReversible = true,
            IsBuiltIn = true
        },
        new OptimizationProfile
        {
            Name = "Power saver",
            PlanName = "Windows Power saver",
            SchemeGuid = "a1841308-3541-4fab-bc81-f71556f20b4a",
            Description = "Selects Windows' built-in Power saver power plan.",
            ExpectedImpact = "Lowers peak boost clocks and background power draw to extend battery life and reduce heat.",
            ChangeSummary = "Switches only the active Windows power plan to Power saver.",
            Risks = "May lower peak CPU responsiveness in heavy workloads or games.",
            IsReversible = true,
            IsBuiltIn = true
        }
    ];

    public static IReadOnlyList<OptimizationProfile> FromPowerSchemes(IEnumerable<PowerSchemeInfo> schemes)
    {
        var builtIns = GetProfiles().ToDictionary(p => p.SchemeGuid ?? string.Empty, StringComparer.OrdinalIgnoreCase);
        var result = new List<OptimizationProfile>();

        foreach (var scheme in schemes)
        {
            var guidStr = scheme.SchemeGuid.ToString("D");
            if (builtIns.TryGetValue(guidStr, out var known))
            {
                result.Add(known);
            }
            else
            {
                result.Add(new OptimizationProfile
                {
                    Name = scheme.Name,
                    PlanName = $"Windows Plan ({scheme.Name})",
                    SchemeGuid = guidStr,
                    Description = string.IsNullOrWhiteSpace(scheme.Description)
                        ? "Custom or OEM-installed Windows power scheme."
                        : scheme.Description,
                    ExpectedImpact = "Behavior depends on the scheme's Windows power settings. No FPS guarantee is implied.",
                    ChangeSummary = $"Switches the active Windows power scheme to '{scheme.Name}' ({guidStr}).",
                    Risks = "Power/thermal behavior varies by OEM/custom plan configuration.",
                    IsReversible = true,
                    IsBuiltIn = false
                });
            }
        }

        return result.Count > 0 ? result : GetProfiles();
    }
}

public sealed record SystemHealthContext(
    double? CpuUsagePercent,
    double? RamUsagePercent,
    double? SystemDriveFreePercent,
    long TempCleanupBytes,
    long RecycleBinBytes,
    int StartupEnabledCount,
    int HiddenBackgroundAppCount,
    string ActivePowerPlan,
    int ActiveGameCount,
    bool AutomaticMemorySaverEnabled,
    int ManagedAppRuleCount);

public static class OptimizationRecommendationEngine
{
    public static IReadOnlyList<OptimizationRecommendation> Analyze(SystemHealthContext context)
    {
        var items = new List<OptimizationRecommendation>();

        if (context.RamUsagePercent is >= 80 && !context.AutomaticMemorySaverEnabled)
        {
            items.Add(new OptimizationRecommendation(
                Id: "enable-memory-saver",
                Category: "Memory",
                Title: "Enable Automatic Memory Saver for idle apps",
                Reason: $"System RAM usage is {context.RamUsagePercent:F0}% and automatic Memory Saver is currently off.",
                WhatItChanges: "Enables SleepOS's opt-in Memory Saver policy so Windows prefers reclaiming pages from idle opted-in apps under pressure.",
                ExpectedEffect: "Helps Windows prioritize foreground apps when RAM is tight. It is not a hard memory cap and does not terminate apps.",
                Risks: "Opted-in background apps may briefly page data back in when you switch back to them.",
                RiskLevel: OptimizationRiskLevel.Low,
                RequiresConfirmation: false,
                IsReversible: true,
                ActionId: "toggle_memory_saver",
                ActionLabel: "Enable Memory Saver"));
        }

        if (context.ActiveGameCount > 0 &&
            string.Equals(context.ActivePowerPlan, "Power saver", StringComparison.OrdinalIgnoreCase))
        {
            items.Add(new OptimizationRecommendation(
                Id: "switch-away-power-saver",
                Category: "Gaming",
                Title: "Switch off Power saver while a game is running",
                Reason: "A game is currently active while Windows is using the Power saver power plan.",
                WhatItChanges: "Switches the Windows active power plan from Power saver to Balanced (or High performance).",
                ExpectedEffect: "Removes Power saver CPU clock caps so Windows can boost normally during gameplay.",
                Risks: "Increases power consumption and heat compared to Power saver.",
                RiskLevel: OptimizationRiskLevel.Low,
                RequiresConfirmation: true,
                IsReversible: true,
                ActionId: "set_balanced_power",
                ActionLabel: "Switch to Balanced"));
        }

        if (context.TempCleanupBytes >= 250L * 1024 * 1024)
        {
            var mb = context.TempCleanupBytes / (1024d * 1024d);
            items.Add(new OptimizationRecommendation(
                Id: "clean-temp-files",
                Category: "Storage",
                Title: "Review old temporary files",
                Reason: $"SleepOS found {mb:F0} MB of old temporary files eligible for safe review.",
                WhatItChanges: "Opens System Cleaner so you can preview and selectively delete expired temp files.",
                ExpectedEffect: "Reclaims disk space without touching personal documents or application configs.",
                Risks: "Deleted temporary files cannot be recovered once permanently removed.",
                RiskLevel: OptimizationRiskLevel.Low,
                RequiresConfirmation: true,
                IsReversible: false,
                ActionId: "open_cleaner",
                ActionLabel: "Review Cleaner"));
        }

        if (context.RecycleBinBytes >= 1024L * 1024 * 1024)
        {
            var gb = context.RecycleBinBytes / (1024d * 1024d * 1024d);
            items.Add(new OptimizationRecommendation(
                Id: "empty-recycle-bin",
                Category: "Storage",
                Title: "Recycle Bin holds over 1 GB",
                Reason: $"The Windows Recycle Bin currently contains {gb:F2} GB of deleted items.",
                WhatItChanges: "Opens System Cleaner so you can review and confirm emptying the Recycle Bin.",
                ExpectedEffect: "Frees local drive capacity immediately.",
                Risks: "Emptying the Recycle Bin is permanent and cannot be undone.",
                RiskLevel: OptimizationRiskLevel.Medium,
                RequiresConfirmation: true,
                IsReversible: false,
                ActionId: "open_cleaner",
                ActionLabel: "Review Recycle Bin"));
        }

        if (context.StartupEnabledCount >= 10)
        {
            items.Add(new OptimizationRecommendation(
                Id: "review-startup-items",
                Category: "Startup",
                Title: "Review high number of Windows startup apps",
                Reason: $"{context.StartupEnabledCount} startup entries are currently enabled at sign-in.",
                WhatItChanges: "Opens Startup Manager so you can disable non-essential current-user startup apps reversibly.",
                ExpectedEffect: "Can reduce sign-in contention and idle background resource usage.",
                Risks: "Disabling a helper app stops it from launching automatically at sign-in until re-enabled.",
                RiskLevel: OptimizationRiskLevel.Low,
                RequiresConfirmation: false,
                IsReversible: true,
                ActionId: "open_startup",
                ActionLabel: "Open Startup Manager"));
        }

        if (context.SystemDriveFreePercent is < 12)
        {
            items.Add(new OptimizationRecommendation(
                Id: "low-system-drive-space",
                Category: "Storage",
                Title: "Low free space on system drive",
                Reason: $"System drive has only {context.SystemDriveFreePercent:F1}% free space remaining.",
                WhatItChanges: "Opens System Cleaner & Storage overview to help identify safe files to clear.",
                ExpectedEffect: "Prevents Windows update, shader cache, and pagefile allocation bottlenecks.",
                Risks: "Always review file previews before deleting any files.",
                RiskLevel: OptimizationRiskLevel.Medium,
                RequiresConfirmation: true,
                IsReversible: false,
                ActionId: "open_cleaner",
                ActionLabel: "Inspect Storage"));
        }

        if (context.HiddenBackgroundAppCount >= 12)
        {
            items.Add(new OptimizationRecommendation(
                Id: "review-background-apps",
                Category: "Processes",
                Title: "Review hidden background applications",
                Reason: $"{context.HiddenBackgroundAppCount} non-Windows background processes have no visible window.",
                WhatItChanges: "Opens Process Manager filtered to background apps for manual inspection.",
                ExpectedEffect: "Lets you spot unused launchers or updaters and apply reversible EcoQoS or BelowNormal priority.",
                Risks: "Some background processes support active apps; review the executable path before stopping.",
                RiskLevel: OptimizationRiskLevel.Low,
                RequiresConfirmation: true,
                IsReversible: true,
                ActionId: "open_processes",
                ActionLabel: "Inspect Processes"));
        }

        return items;
    }
}
