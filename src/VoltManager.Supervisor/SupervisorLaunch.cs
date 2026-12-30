namespace VoltManager.Supervisor;

/// <summary>Holds the supervisor lease only while running supervision, never while a user reads a notice.</summary>
public static class SupervisorLaunch
{
    public static int Run(Func<IDisposable?> acquireSupervisor, Func<IDisposable?> acquireNotice,
        Func<Action, int> supervise, Action showNotice, bool interactive, ISupervisorEventSink events)
    {
        IDisposable? notice = null;
        try
        {
            int result;
            using (var supervisor = acquireSupervisor())
            {
                if (supervisor == null)
                {
                    events.Write("duplicate_supervisor_rejected");
                    return SupervisorExitCodes.Success;
                }

                // Reserve the notification while launches are still serialized. A new
                // supervisor is free to start after this scope, even with the dialog open.
                result = supervise(() =>
                {
                    if (interactive) notice ??= acquireNotice();
                });
            }

            if (notice != null)
            {
                try { showNotice(); }
                catch (Exception ex) { events.Write("blocked_notice_failed", new { exceptionType = ex.GetType().Name }); }
            }

            return result;
        }
        finally
        {
            try { notice?.Dispose(); }
            catch (Exception ex) { events.Write("blocked_notice_failed", new { exceptionType = ex.GetType().Name }); }
        }
    }
}
