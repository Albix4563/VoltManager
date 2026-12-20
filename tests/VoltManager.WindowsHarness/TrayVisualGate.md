# Composed dashboard gate

`visual-empty` and `visual-widget` are separate fresh profiles on the disposable GitHub-hosted Windows runner. The app requests its **default renderer arguments**; if it requests SwiftShader recovery, that run is **not verified** (nonzero exit). This does not identify a physical GPU. No user desktop is captured or power settings changed.

Each case establishes the fresh Overview as a first-launch reference, posts WM_CLOSE to the known WPF HWND and verifies the dashboard controller detached. Exactly one **TrayLeftMouseUp routed event on the app's tray icon** exercises its mapped handler, not Explorer or a physical click. The gate latches exactly one ordered hidden request, visible-owner replacement attachment, then readiness from that same control’s live core for Overview. Out-of-order or duplicate checkpoints fail.

1. **Passive first paint:** only screen-DC pixels from the owned, unobstructed sidebar rows and page heading are sampled. Both must match the initial blue selection bar and locally registered foreground pattern. No second Show, resize, forced paint, WebView script, focus or input precedes this verdict.
2. **Live round trip:** after that first verdict, an allowed, hit-tested pointer event selects Monitoring → Hardware on the same core. Screen pixels must separately show the solid selected-row bar moving to the target and a changed page-heading ink pattern at the expected text bounds. Returning to Overview must restore both original landmarks. DOM reads establish expected geometry, never visible paint. Every stage requires at least four matching samples spanning 900 ms. A frozen old Overview, single changed region, flat wait panel or broad checkerboard is not sufficient.

No screenshots or pixel buffers are logged, stored or uploaded. Both small rectangles fit left of the default Usage widget on the reference 1024×720, 100% runner. Actual window z-order, current monitor, active input desktop and client bounds are verified per capture; no occluder is ignored. Missing/covered references are **not verified**; unobstructed mismatches **fail**. Either blocks release. The separate SwiftShader route, duplicate-entry and interruption cases remain required.

## Diagnostic comparisons (not release gates)

A Dev push whose HEAD subject begins with `[diagnostics-only] ` runs the five unmodified required cases.
Except for the separately reserved [layout A/B protocol](../../docs/TRAY-LAYOUT-EXPERIMENT.md), it then runs
two independent fresh-process comparisons even if those gates failed. The release job is skipped
whether verify is green or red. The comparisons use the same isolated hosted desktop, default renderer,
passive Overview gate and subsequent live Hardware/Overview round trip; neither is a retry.

* **diag-exit-empty**: no widget or second WPF window. Subscribe to the initial core's own environment
  before the close. After the ordinary 350 ms hard boundary, allow up to 10 seconds for a **normal exit
  of that same browser** before the single tray entry. Missing, foreign, failed or out-of-order events
  are ineligible, not evidence that the first process stayed alive. Close-to-click and exit-to-click
  give actual dwell. A pass here also changes dwell; it does not identify a browser bug.
* **diag-wpf-empty**: no widget, second WebView or exit wait. A plain 18-DIP WPF window on the same
  dispatcher, unowned and nonactivating, remains mapped through the ordinary close/reopen interval.
  It is away from both measured rectangles; native hide/activation, lost mapping, coverage or off-screen
  placement invalidates the comparison. A pass here alone implicates a visible WPF surface, not a
  specific compositor, GPU or driver defect.

The report records initial/replacement browser identity as a relationship only, exact exit event order
when subscribed, WPF source and hosted-child geometry, and eligible per-region cell ranges and 0/0 counts.
Child bounds are relative to the main client and describe the WPF host, not Chromium's internal compositor.
There is no exact first-launch vs. reopened pre-Ensure probe. An optional read-only document-state observation
**after a latched eligible mismatch** cannot change that verdict. The process deadline is independent per case.
The temporary synthetic profiles are outside uploads; no screenshots, screen buffers, identifiers or raw handles
from these comparisons are persisted as evidence.
