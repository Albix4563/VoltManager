using Microsoft.Web.WebView2.Wpf;
using VoltManager.Localization;
using VoltManager.Performance;
using VoltManager.Features.Gaming;
using VoltManager.Features.Monitoring;
using VoltManager.Features.Power;
using VoltManager.Features.Settings;
using VoltManager.Features.SystemTools;
using VoltManager.Features.Updates;
using VoltManager.WebView;

namespace VoltManager.Features.Widgets;

internal sealed record WidgetRuntimeContext(
    HardwareInfoService Hardware,
    PowerPlanService Power,
    SettingsService Settings,
    UpdateService Updates,
    StartupService AutoStart,
    MonitorService Monitor,
    ThemeService Theme,
    LocalizationService Loc,
    PowerAwakeService Awake,
    ProtectedFullscreenCoverageService FullscreenCoverage,
    PowerRequestCoordinator PowerRequests,
    Func<ResourcePressureState> ResourcePressureState,
    Action<bool> RefreshSamplingDemand,
    Func<WebView2, Task> PrepareWebViewCacheAsync,
    Func<WebView2, bool, string?, HostBridge> CreateBridge);
