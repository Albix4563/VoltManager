using System;
using System.Collections.Generic;
using System.Linq;

namespace VoltManager.Setup.Engine
{
    public sealed class UninstallResult
    {
        public List<string> Failures { get; } = new List<string>();
        public List<string> Residuals { get; } = new List<string>();
        // Non-blocking notes (kept user data or foreign files, leftovers, removals pending a restart).
        public List<string> Warnings { get; } = new List<string>();
        internal List<string> PendingReboot { get; } = new List<string>();
        public bool HasResiduals => Residuals.Count > 0;
        public bool Success => Failures.Count == 0 && Residuals.Count == 0;
        public string Summary => string.Join("; ", Failures.Concat(Residuals));

        public void Add(string failure)
        {
            if (!string.IsNullOrWhiteSpace(failure))
                Failures.Add(failure);
        }

        public void AddResidual(string residual)
        {
            if (!string.IsNullOrWhiteSpace(residual))
                Residuals.Add(residual);
        }

        public void AddWarning(string warning)
        {
            if (!string.IsNullOrWhiteSpace(warning))
                Warnings.Add(warning);
        }
    }
}
