# Composed dashboard gate

`visual-empty` and `visual-widget` are separate fresh profiles on the disposable GitHub-hosted Windows runner. The app requests its **default renderer arguments**; if it requests SwiftShader recovery, that run is **not verified** (nonzero exit). This does not identify a physical GPU. No user desktop is captured or power settings changed.

Each case establishes the fresh Overview as a first-launch reference, arms a unique in-memory document witness, posts WM_CLOSE to the known WPF HWND and checks the owner and dashboard child are hidden. The healthy mounted control, core, navigation ID and lifetime must survive. Exactly one **TrayLeftMouseUp routed event on the app's tray icon** exercises its mapped handler, not Explorer or a physical click. No new navigation, attachment, cold-open feedback or wait panel is allowed. No dashboard script or renderer query runs between hide and the passive reopened-screen verdict.

1. **Passive first paint:** only screen-DC pixels from the owned, unobstructed sidebar rows and page heading are sampled. Both must match the initial blue selection bar and locally registered foreground pattern. No second Show, resize, forced paint, WebView script, focus or input precedes this verdict.
2. **Live round trip:** after that first verdict, an allowed, hit-tested pointer event selects Monitoring → Hardware on the same core. Screen pixels must separately show the solid selected-row bar moving to the target and a changed page-heading ink pattern at the expected text bounds. Returning to Overview must restore both original landmarks. DOM reads establish expected geometry, never visible paint. Every stage requires at least four matching samples spanning 900 ms. A frozen old Overview, single changed region, flat wait panel or broad checkerboard is not sufficient.

No screenshots or pixel buffers are logged, stored or uploaded. Both small rectangles fit left of the default Usage widget on the reference 1024×720, 100% runner. Actual window z-order, current monitor, active input desktop and client bounds are verified per capture; no occluder is ignored. Missing/covered references are **not verified**; unobstructed mismatches **fail**. Either blocks release. The separate SwiftShader route, duplicate-entry and interruption cases remain required.

The separate SwiftShader warm cases exercise both an immediate mapped reopen on Hardware and one 30-second parked interval. Native monitoring must continue; during the steady interval the dashboard issues no bridge RPCs. The no-widget active-publication count must remain flat. With Usage enabled, it must rise **and** the same live widget must render a new sample. After deliberate entry, the original document must receive current native state and a sample timestamped at or after the open. Explicit tray Exit must retire the hidden dashboard. The independent cold `--minimized` case still verifies zero controls/profile on start, cancellation during a real unmounted attachment, a joined cold open, and the private Scheduler shortcut acknowledged by the retained document. The warm override case explicitly delivers a later Scheduler intent; other mapped-entry cases do not send a second Show. No speed, memory or physical-machine result is implied by these functional checks.

## Historical replacement-only diagnostic comparisons (not resident release gates)

These older controls require a genuinely detached controller; a resident close cannot qualify. A marked diagnostic Dev push still runs the five required product cases.
Except for the separately reserved [layout A/B](../../docs/TRAY-LAYOUT-EXPERIMENT.md) and
[first-slot preview boundary](../../docs/TRAY-PREVIEW-BOUNDARY.md) protocols, it then runs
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

### Post-verdict screen/preview boundary (diagnostic only)

`diag-boundary-reopen` uses the ordinary fresh no-widget startup, actual hard close, 350 ms hidden, one
XAML-mapped tray event and unchanged 15 s passive GDI oracle. No preview, script or forced layout during
that window. Only an eligible mismatch whose eligible samples were all 0/0 can request one PNG, and
only if the immediate owned GDI recheck remains 0/0. A match before capture is a later observation, not
a rewrite of the original red. A natural passive match stops without more input; it is not the stock
visual usability gate. `diag-boundary-calibration` must run later in a separate clean process: startup
GDI reference only, no close, no tray input; both its own GDI rechecks and its own PNG must match.

The check pins the real validation UDF, the same core/owner, the native router's loaded Overview
navigation ID and the exact versioned fixture source. Screen and preview use the same registered ROI
edges, scorer, DPI and physical viewport; no resizes or heuristic alignment. Unusable/transparent
ROI pixels are not scored as blank. The adjacent GDI samples are observations, not proof the API is
passive or a particular GPU/driver component is at fault. PNGs never leave memory. The native call
has a 3 s observation deadline, one fixed 8 MiB seekable sink, a maximum four-million-pixel view and
strict encoded/decoded size checks. The limits bound this harness's inputs, not WebView2's own
internal allocations. A timed-out native writer keeps its sink until actual completion or supervised
process exit; no second attempt and no late result is counted.
