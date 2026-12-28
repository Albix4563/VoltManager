using System.IO;
using System.Windows;
using System.Windows.Shell;
using VoltManager.Localization;

namespace VoltManager.Services;

internal static class JumpListService
{
    internal static void Rebuild(Application app, LocalizationService loc)
    {
        try
        {
            // Tasks point at the non-elevated helper so clicking them never
            // shows UAC; absent in dev builds, so the jump list is best-effort.
            string helper = Path.Combine(AppContext.BaseDirectory, "VoltManagerPlanSwitch.exe");
            if (!File.Exists(helper)) return;

            var jumpList = new JumpList { ShowRecentCategory = false, ShowFrequentCategory = false };
            AddPlanTask(jumpList, helper, loc, loc.T("JumpList_PlanSaver"), RemoteCommandProtocol.PowerSaverKey,
                loc.T("JumpList_PlanSaverDesc"));
            AddPlanTask(jumpList, helper, loc, loc.T("JumpList_PlanBalanced"), RemoteCommandProtocol.BalancedKey,
                loc.T("JumpList_PlanBalancedDesc"));
            AddPlanTask(jumpList, helper, loc, loc.T("JumpList_PlanPerformance"), RemoteCommandProtocol.PerformanceKey,
                loc.T("JumpList_PlanPerformanceDesc"));
            AddPlanTask(jumpList, helper, loc, loc.T("JumpList_Automatic"), RemoteCommandProtocol.AutoKey,
                loc.T("JumpList_AutomaticDesc"));
            AddCommandTask(jumpList, helper, loc.T("JumpList_KeepAwakeOn"), RemoteCommandProtocol.KeepAwakeOnKey,
                loc.T("JumpList_KeepAwakeOnDesc"), loc.T("JumpList_CategorySystem"));
            AddCommandTask(jumpList, helper, loc.T("JumpList_KeepAwakeOff"), RemoteCommandProtocol.KeepAwakeOffKey,
                loc.T("JumpList_KeepAwakeOffDesc"), loc.T("JumpList_CategorySystem"));
            AddCommandTask(jumpList, helper, loc.T("JumpList_Shutdown30"), RemoteCommandProtocol.Shutdown30Key,
                loc.T("JumpList_Shutdown30Desc"), loc.T("JumpList_CategorySchedule"));
            AddCommandTask(jumpList, helper, loc.T("JumpList_Shutdown60"), RemoteCommandProtocol.Shutdown60Key,
                loc.T("JumpList_Shutdown60Desc"), loc.T("JumpList_CategorySchedule"));
            AddCommandTask(jumpList, helper, loc.T("JumpList_Sleep30"), RemoteCommandProtocol.Sleep30Key,
                loc.T("JumpList_Sleep30Desc"), loc.T("JumpList_CategorySchedule"));
            AddCommandTask(jumpList, helper, loc.T("JumpList_Sleep60"), RemoteCommandProtocol.Sleep60Key,
                loc.T("JumpList_Sleep60Desc"), loc.T("JumpList_CategorySchedule"));
            AddCommandTask(jumpList, helper, loc.T("JumpList_OpenScheduler"), RemoteCommandProtocol.OpenSchedulerKey,
                loc.T("JumpList_OpenSchedulerDesc"), loc.T("JumpList_CategorySchedule"));
            JumpList.SetJumpList(app, jumpList);
        }
        catch
        {
            // A broken jump list must not block startup.
        }
    }

    private static void AddPlanTask(JumpList jumpList, string helper, LocalizationService loc, string title, string key, string description)
        => AddJumpTask(jumpList, helper, title, RemoteCommandProtocol.PlanArgName + " " + key, description, loc.T("JumpList_CategoryPlan"));

    private static void AddCommandTask(JumpList jumpList, string helper, string title, string key, string description, string category)
        => AddJumpTask(jumpList, helper, title, RemoteCommandProtocol.CommandArgName + " " + key, description, category);

    private static void AddJumpTask(JumpList jumpList, string helper, string title, string arguments, string description, string category)
    {
        jumpList.JumpItems.Add(new JumpTask
        {
            CustomCategory = category,
            Title = title,
            Description = description,
            ApplicationPath = helper,
            Arguments = arguments,
            WorkingDirectory = AppContext.BaseDirectory,
            IconResourcePath = helper,
            IconResourceIndex = 0,
        });
    }
}
