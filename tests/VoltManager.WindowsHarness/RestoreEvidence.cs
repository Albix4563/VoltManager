namespace VoltManager.WindowsHarness;

internal sealed partial class TrayLifecycleSmoke
{
    // Keep the portable verdict separate from WPF observation and report-only metadata.
    internal sealed partial class RestoreEvidence(string scenario)
    {
        internal RestoreSequence? Sequence { get; set; }
        public string Arm => scenario == "diag-restore-legacy" ? "legacy" : "modern";
        public bool Started => Sequence?.Started == true;
        public string Outcome { get; set; } = "not-started";
        public bool CurrentOverview { get; set; }
        public bool Eligible { get; set; }
        public bool AppClean { get; private set; }

        internal string? Interruption { get; private set; }
        // A mount timeout can itself display an error; its secondary marker is not a new process fault.
        internal void Interrupt(string cause) => Interruption ??= cause;

        internal void Finish(int? exitCode, Exception? dispatcherFault, bool rendererFallback)
        {
            // A failing SDK await can bypass Healthy(). Read the latched callback even on a normal app exit.
            if (dispatcherFault != null || exitCode is not (null or 0) || Interruption == "app-error")
            {
                Outcome = "app-error";
                Eligible = false;
            }
            else if (Interruption != null || rendererFallback)
            {
                Outcome = Started ? Interruption ?? "ineligible" : "not-started";
                Eligible = false;
                if (Interruption == "wrong-route") CurrentOverview = false;
            }
            AppClean = Eligible && exitCode == 0;
        }
    }
}
