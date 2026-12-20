// Diagnostic runner utility only; compiled in memory by PowerShell, never by VoltManager.
// An isolated non-breakaway job bounds WebView descendants even after the harness root exits.
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

public static class LayoutPairProcess
{
    [StructLayout(LayoutKind.Sequential)] struct BasicLimits {
        public long ProcessTime, JobTime; public uint Flags; public UIntPtr Min, Max;
        public uint ActiveLimit; public UIntPtr Affinity; public uint Priority, Schedule;
    }
    [StructLayout(LayoutKind.Sequential)] struct Limits {
        public BasicLimits Basic; public ulong Reads,Writes,Other,ReadBytes,WriteBytes,OtherBytes;
        public UIntPtr ProcessMemory,JobMemory,PeakProcess,PeakJob;
    }
    [StructLayout(LayoutKind.Sequential)] struct Accounting {
        public long User,Kernel,PeriodUser,PeriodKernel; public uint Faults,Total,Active,Terminated;
    }
    [StructLayout(LayoutKind.Sequential)] struct Startup {
        public uint Size; public IntPtr Reserved,Desktop,Title; public uint X,Y,W,H,CX,CY,Fill,Flags;
        public ushort Show,ReservedSize; public IntPtr ReservedPtr,Input,Output,Error;
    }
    [StructLayout(LayoutKind.Sequential)] struct ProcessInfo {
        public IntPtr Process,Thread; public uint ProcessId,ThreadId;
    }
    [DllImport("kernel32",CharSet=CharSet.Unicode,ExactSpelling=true)] static extern IntPtr CreateJobObjectW(IntPtr a,string n);
    [DllImport("kernel32")] static extern bool SetInformationJobObject(IntPtr j,int c,ref Limits v,uint n);
    [DllImport("kernel32")] static extern bool QueryInformationJobObject(IntPtr j,int c,out Accounting a,uint n,IntPtr r);
    [DllImport("kernel32",CharSet=CharSet.Unicode,ExactSpelling=true)] static extern bool CreateProcessW(string exe,StringBuilder cmd,
        IntPtr pa,IntPtr ta,bool inherit,uint flags,IntPtr env,string cwd,ref Startup si,out ProcessInfo pi);
    [DllImport("kernel32")] static extern bool AssignProcessToJobObject(IntPtr j,IntPtr p);
    [DllImport("kernel32")] static extern uint ResumeThread(IntPtr t);
    [DllImport("kernel32")] static extern uint WaitForSingleObject(IntPtr h,uint ms);
    [DllImport("kernel32")] static extern bool GetExitCodeProcess(IntPtr h,out uint code);
    [DllImport("kernel32")] static extern bool TerminateJobObject(IntPtr j,uint code);
    [DllImport("kernel32")] static extern bool TerminateProcess(IntPtr h,uint code);
    [DllImport("kernel32")] static extern bool CloseHandle(IntPtr h);

    public sealed class Observation {
        public string State="process-error"; public int? ExitCode; public bool Clean=true;
    }
    static bool Empty(IntPtr job) {
        Accounting a;
        return QueryInformationJobObject(job,1,out a,(uint)Marshal.SizeOf(typeof(Accounting)),IntPtr.Zero) && a.Active==0;
    }
    public static Observation Run(string exe,string scenario,string output,string cwd,uint deadlineMs)
    {
        if ((scenario!="diag-layout-control" && scenario!="diag-layout-gated" &&
             scenario!="diag-boundary-reopen" && scenario!="diag-boundary-calibration" &&
             scenario!="diag-restore-modern" && scenario!="diag-restore-legacy") || exe.Contains("\"") || output.Contains("\""))
            throw new ArgumentException("Unexpected case or path.");
        var result=new Observation();
        IntPtr job=CreateJobObjectW(IntPtr.Zero,null);
        var pi=new ProcessInfo(); bool assigned=false;
        try {
            var limits=new Limits(); limits.Basic.Flags=0x2000; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE, no resource limits.
            if (job==IntPtr.Zero || !SetInformationJobObject(job,9,ref limits,(uint)Marshal.SizeOf(typeof(Limits)))) return result;
            var si=new Startup{Size=(uint)Marshal.SizeOf(typeof(Startup))};
            var cmd=new StringBuilder("\""+exe+"\" --mode tray-lifecycle --scenario "+scenario+" --supervised --output \""+output+"\"");
            // A suspended start removes the child-creation race; no console, no inherited handles or harness stdout.
            if (!CreateProcessW(exe,cmd,IntPtr.Zero,IntPtr.Zero,false,0x08000004,IntPtr.Zero,cwd,ref si,out pi)) return result;
            if (!(assigned=AssignProcessToJobObject(job,pi.Process)) || ResumeThread(pi.Thread)==uint.MaxValue) return result;
            uint wait=WaitForSingleObject(pi.Process,deadlineMs);
            uint code;
            if (wait==0 && GetExitCodeProcess(pi.Process,out code)) { result.State="exited"; result.ExitCode=unchecked((int)code); }
            else if (wait==258) result.State="deadline";
            return result;
        } finally {
            if (assigned && !Empty(job)) {
                TerminateJobObject(job,97); // Only this case, and only after its result or timeout.
                var watch=Stopwatch.StartNew();
                while (!Empty(job) && watch.ElapsedMilliseconds<4000) Thread.Sleep(40);
                result.Clean=Empty(job);
            } else if (!assigned && pi.Process!=IntPtr.Zero) {
                // Still suspended: cannot have spawned descendants.
                TerminateProcess(pi.Process,97); result.Clean=WaitForSingleObject(pi.Process,4000)==0;
            }
            if (pi.Thread!=IntPtr.Zero) CloseHandle(pi.Thread);
            if (pi.Process!=IntPtr.Zero) CloseHandle(pi.Process);
            if (job!=IntPtr.Zero) CloseHandle(job);
        }
    }
}
