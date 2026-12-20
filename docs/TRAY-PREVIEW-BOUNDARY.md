# First-slot WebView preview boundary

This diagnostic asks **whether the replacement dashboard WebView can supply the two original Overview landmarks when the owned Windows screen still shows neither**. It does not repair the dashboard, test an installer, diagnose a physical GPU or select a release.

Only an original push to **Dev** whose HEAD message starts with the literal, case-sensitive prefix `[diagnostics-only] [preview-boundary] ` (trailing space included) qualifies. The separate workflow validates the push event and SHA before allocating **one fresh hosted Windows guest**. No manual dispatch, second attempt, reuse of an old results directory, or substitution of a missing case. The required Release → verify checks for the same commit, including the five native tray gates, run separately; the diagnostic release guard still prohibits publication.

## Two processes, one predetermined order

1. **First-slot reopen.** Build once, then start the no-widget dashboard. No earlier app or preview warms this guest. Use its own passively observed startup Overview, the ordinary 350 ms hard tray boundary, one mapped tray-left-release event (not a physical click), default renderer, and the unchanged 15 s passive screen verdict. An original pass means no first-slot reproduction; it does not exercise the ordinary later route challenge. An eligible red with at least 20 eligible samples, 0/0 in every one and zero recorded maxima, remains red. Only that red permits a post-latch comparison: recheck the owned screen regions; if still 0/0, request at most one bounded preview from the verified replacement WebView and recheck the same screen regions. A partial first result is not a blank; no capture substitutes for the missing evidence.
2. **Startup-only calibration.** After the first process has exited, its entire Windows Job Object is empty and its original report has been normalized and sealed, start a separate process with a new private synthetic profile. On its known-visible startup Overview, the same landmarks and mapping must match in **screen → preview → screen** with no tray event. No extra process fills a missing, timed-out, dirty or unsealed first slot. Both processes use the same local build: the workflow checks the deployed files again before and after calibration. Runtime version, client and view dimensions, view offset, DPI and zoom must agree; missing evidence is not a match.

The native launcher assigns each process, while still suspended, to its own non-breakaway job and closes any remaining descendants after completion or a 115 s deadline. A separate supervisor deadline bounds the launcher. Each report and synthetic profile has an exclusive private directory. Only a fixed-schema result with bounded counts, flags and enumerated outcomes is uploaded; no image, raw report, DOM/console content, paths, process/window identifiers, arbitrary fault text, runtime version or mapped origins. The first observation is not re-read after calibration.

## Interpretation

| Original result and calibrated observation | What it says |
| --- | --- |
| First-slot screen stays 0/0; preview matches both landmarks | The WebView readback returned recognizable Overview while the two screen patches did not. Investigate presentation or independently validate screen readback; not proof of a compositor or GPU defect. |
| Screen remains 0/0; preview also has neither landmark | Both readbacks lack the expected landmarks in their sampled regions. This does not prove that the renderer never drew. |
| Screen matches before the preview, or immediately after a valid capture | A late or probe-correlated transition. Do not attribute causation to the probe; the original passive red stands. |
| Mixed/partial image, missing target/guard, different runtime/geometry/payload, invalid calibration, early app fault, or missing first-slot observation | No calibrated boundary result. Preserve the observed categories and actual app fault flags, not raw fault details. |
| Original passive match | The first-slot blank did not reproduce here. No preview on that attempt, no fix established and no retry. |

A successful workflow job means that it recorded the observation, **not** that the application passed. A changed product would still need its own review, full mandatory gates and release authorization.
