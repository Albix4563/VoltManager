# Does waiting for natural WPF layout change the first tray-reopen frame?

This diagnostic is not an update or a release gate. Only a push to Dev whose HEAD subject begins
with the literal, case-sensitive prefix `[diagnostics-only] [layout-ab] ` (including the trailing
space) requests it. **Tray layout A/B (diagnostics only)** is its own workflow; it cannot change the
outcome of the reusable CI called by **Release → verify**. That check runs the same five required
native gates for the same SHA. The existing diagnostic release guard blocks tags and release assets
even if all jobs pass.

Ordinary Dev pushes allocate no experiment runner. GitHub may show a skipped workflow entry; its
case-insensitive initial filter can also send a near-case marker to a short Linux check, but only
the literal prefix starts the six pairs or their report. No Preview, main, PR, manual or rerun
measures the experiment. Use the existing single-marker Dev mode for the earlier browser-exit and
WPF-window probes; the reserved layout marker does not also run those probes.

## Preregistered design

Six fresh hosted Windows guests run one pair each. Slots 1–3 run ordinary then gated; 4–6 run gated
then ordinary. Only workflow attempt 1 is measured. Each arm gets one fresh process and synthetic
profile, no widget, the ordinary 350 ms hard tray boundary and **one** mapped tray-left-release event.
There is no physical Explorer click. Both arms use the same local build, default renderer, fixed
desktop oracle and read-only pre-Ensure probes. Only the gated reopen may defer Ensure until the
current visible WPF surface has naturally acquired valid positive layout. First launch does not wait.
A gate that times out, is retired, or is never reached is not a successful intervention. The old
browser's PID, a delay, a DOM ready signal, or a request to paint cannot stand in for composed pixels.

Each guest builds from the immutable pushed SHA, once, to avoid transferring runnable artifacts.
Across all six guests, deployed code, dependencies, configuration and assets must have the same digest
and the hosted OS image version must match for a positive comparison. Only one desktop operation runs at a time; each arm is started suspended
in its own Windows Job Object, then released. A 115 s deadline bounds it; any surviving descendants
are stopped after its original result or timeout. If cleanup cannot be verified, the next arm is
reported not run. No case is retried or replaced. Build, runner, desktop or transport failure leaves
its original row unavailable rather than removing it from the denominator.

The pair runner must finish before the normalizer may read its observations; a completed run can
record red arms. A refused run or refused normalization uploads nothing, even when a file is already
present. The rollup accepts only pair artifacts from this workflow run and first attempt; missing
slots remain in the table.

## How to read the outcome

* A **pass** needs one actual startup and reopen Ensure, an eligible fresh profile, the ordered
  same-owner single entry and all four original stable, registered pixel checks (startup Overview,
  reopened Overview, live Hardware, returned Overview). A gated pass must have been ready at its
  actual Ensure. A gated pass that was already ready is not evidence that waiting changed anything.
* **Blank** means the stock 15 s passive reopened Overview check ended in an eligible mismatch,
  with at least 20 eligible samples. Both monitored landmark counts were zero in every eligible
  sample, and both recorded maxima were zero. It does **not** mean every screen pixel was black or
  coverage between those samples is known. A partial landmark mismatch is reported separately.
* **Supports this mitigation, not a release:** six eligible matched pairs, all six gated arms valid
  and passing, at least five independent pairs with an unready/blank control and a passing gated
  arm actually observed waiting from unready to ready, with supporting pairs in both orders.
  A valid reproduced blank immediately after a ready pre-Ensure snapshot on either arm instead
  shows readiness alone is not sufficient. Other outcomes are inconclusive under this protocol.
  A few red baselines, one green run, or six green controls cannot establish a fix. A subsequent
  candidate still needs independent full release CI and separate release authorization.

The first run's job summary lists every original arm and links its publicly available CI run/job IDs.
Only allowlisted flags, bounded layout/timing/count readings, normalized verdicts and CI provenance
leave a pair guest. No screen captures, arbitrary exception text, process or window identifiers,
profile paths or raw harness reports are uploaded. An experimental job succeeding means it recorded
the observations, **not** that the application passed. Look at **Release → verify** for the required
CI result on that SHA; the A/B summary does not import it, wait for it, or override it.
