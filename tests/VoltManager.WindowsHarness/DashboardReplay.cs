using System.Diagnostics;
using System.Globalization;
using System.Windows.Automation;

namespace VoltManager.WindowsHarness;

// Operates only the benchmark window's accessibility tree, with the isolated profile in English.
// No debugging port, global keyboard input, or access to other windows is required.
internal static class DashboardReplay
{
    internal static void OpenMemory(IntPtr window)
    {
        Wait(() =>
        {
            var links = AutomationElement.FromHandle(window).FindAll(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Hyperlink));
            var link = links.Cast<AutomationElement>().FirstOrDefault(e =>
                !e.Current.IsOffscreen && e.Current.Name.Contains("Monitoring", StringComparison.OrdinalIgnoreCase));
            if (link is null) return false;
            ((InvokePattern)link.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
            return true;
        }, "Monitoring link");
        SelectTab(window, "hardware");
    }

    internal static void SelectTab(IntPtr window, string name)
    {
        var id = new PropertyCondition(AutomationElement.AutomationIdProperty, "vm-tab-monitoring-" + name);
        Wait(() =>
        {
            var tab = AutomationElement.FromHandle(window).FindFirst(TreeScope.Descendants, id);
            if (tab is null || tab.Current.IsOffscreen) return false;
            if (tab.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var selection))
            {
                var item = (SelectionItemPattern)selection;
                if (!item.Current.IsSelected) item.Select();
            }
            else ((InvokePattern)tab.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
            return true;
        }, name + " tab");
        Wait(() =>
        {
            var tab = AutomationElement.FromHandle(window).FindFirst(TreeScope.Descendants, id);
            if (tab is null) return false;
            if (tab.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var selection))
                return ((SelectionItemPattern)selection).Current.IsSelected;
            var panel = AutomationElement.FromHandle(window).FindFirst(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.AutomationIdProperty, "vm-panel-monitoring-" + name));
            return panel is not null && !panel.Current.IsOffscreen;
        }, name + " selected");
    }

    internal static string[] ReadMemory(IntPtr window)
    {
        string[] values = [];
        Wait(() =>
        {
            var panel = AutomationElement.FromHandle(window).FindFirst(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.AutomationIdProperty, "vm-panel-monitoring-hardware"));
            if (panel is null) return false;
            var text = panel.FindAll(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text));
            values = text.Cast<AutomationElement>().Select(el => el.Current.Name).Where(name =>
                name.EndsWith("%", StringComparison.Ordinal) &&
                double.TryParse(name.AsSpan(0, name.Length - 1), NumberStyles.AllowDecimalPoint,
                    CultureInfo.InvariantCulture, out _)).ToArray();
            // The four rendered percentages are CPU, GPU, RAM and Disk. Placeholders ("--%") don't pass.
            return values.Length >= 4;
        }, "four rendered hardware metric values");
        return values;
    }

    private static void Wait(Func<bool> ready, string condition)
    {
        var timeout = Stopwatch.StartNew();
        do
        {
            try { if (ready()) return; }
            catch (ElementNotAvailableException) { }
            Thread.Sleep(100);
        } while (timeout.Elapsed < TimeSpan.FromSeconds(10));
        throw new TimeoutException("Dashboard replay could not verify " + condition);
    }
}
