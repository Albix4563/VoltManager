using System.Collections;
using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;
using VoltManager.Host;

namespace VoltManager.Tests;

[Collection("RuntimeServiceValidationEnvironment")]
public sealed class LoggerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vm-logger-test-" + Guid.NewGuid().ToString("N"));
    private readonly string _logPath;
    private readonly string? _suiteLogPath;

    public LoggerTests()
    {
        Directory.CreateDirectory(_root);
        _logPath = Path.Combine(_root, "voltmanager.log");
        _suiteLogPath = SwapLoggerSink(_logPath);
    }

    public void Dispose()
    {
        SwapLoggerSink(_suiteLogPath);
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void Burst_over_queue_bound_reports_how_many_lines_were_dropped()
    {
        // Holding FileLock keeps the 250 ms timer and other threads from draining the queue mid-burst.
        object fileLock = typeof(Logger).GetField("FileLock", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
        lock (fileLock)
        {
            for (int i = 0; i < 1025; i++)
                Logger.Info($"burst-line-{i}");
        }

        Logger.Flush();

        string content = File.ReadAllText(_logPath);
        Assert.Contains("burst-line-1024", content);
        Assert.DoesNotContain("burst-line-0\r", content);
        Assert.DoesNotContain("burst-line-0\n", content);
        Assert.True(ParseDroppedCount(content) >= 1, $"Expected dropped count >= 1, got log:\n{content}");
    }

    [Fact]
    public void Error_line_is_preserved_when_log_file_is_temporarily_locked()
    {
        using (var _ = new FileStream(_logPath, FileMode.Create, FileAccess.ReadWrite, FileShare.Read))
        {
            Logger.Info("before-error");
            Logger.Error("critical-failure");
        }

        Logger.Flush();

        string content = File.Exists(_logPath) ? File.ReadAllText(_logPath) : "";
        Assert.Contains("before-error", content);
        Assert.Contains("critical-failure", content);
    }

    [Fact]
    public void Error_line_is_not_dropped_before_info_lines_during_burst_while_locked()
    {
        using (var _ = new FileStream(_logPath, FileMode.Create, FileAccess.ReadWrite, FileShare.Read))
        {
            Logger.Error("must-survive-error");
            for (int i = 0; i < 1200; i++)
                Logger.Info($"noise-{i}");
        }

        Logger.Flush();

        string content = File.ReadAllText(_logPath);
        Assert.Contains("must-survive-error", content);
        Assert.Contains("noise-1199", content);
        Assert.True(ParseDroppedCount(content) >= 1, $"Expected dropped count >= 1, got log:\n{content}");
    }

    [Fact]
    public void Pending_buffer_stays_bounded_when_file_stays_locked()
    {
        using (var _ = new FileStream(_logPath, FileMode.Create, FileAccess.ReadWrite, FileShare.Read))
        {
            for (int i = 0; i < 1500; i++)
                Logger.Info($"locked-{i}");
            Logger.Flush();
        }

        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Static;
        var pending = (ICollection)typeof(Logger).GetField("Pending", flags)!.GetValue(null)!;
        Assert.True(pending.Count <= 1024);

        Logger.Flush();
        string content = File.ReadAllText(_logPath);
        int dropped = ParseDroppedCount(content);
        Assert.True(dropped >= 476, $"Expected dropped count >= 476, got {dropped}");
        Assert.Contains("locked-1499", content);
    }

    private static int ParseDroppedCount(string content)
    {
        var matches = Regex.Matches(content, @"\[WARN\] Dropped (\d+) log line\(s\)");
        int total = 0;
        foreach (Match match in matches)
            total += int.Parse(match.Groups[1].Value);
        return total;
    }

    private static string? SwapLoggerSink(string? path)
    {
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Static;
        object fileLockObj = typeof(Logger).GetField("FileLock", flags)!.GetValue(null)!;
        object lockObj = typeof(Logger).GetField("Lock", flags)!.GetValue(null)!;
        lock (fileLockObj)
        {
            lock (lockObj)
            {
                // Both locks are reentrant. No other log writer can enqueue between flush and swap.
                Logger.Flush();
                string? previous = Logger.LogFilePath;
                var timer = (Timer)typeof(Logger).GetField("FlushTimer", flags)!.GetValue(null)!;
                timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
                var pending = typeof(Logger).GetField("Pending", flags)!.GetValue(null)!;
                pending.GetType().GetMethod("Clear")!.Invoke(pending, null);
                typeof(Logger).GetField("_droppedLines", flags)?.SetValue(null, 0L);
                typeof(Logger).GetField("_path", flags)!.SetValue(null, path);
                return previous;
            }
        }
    }
}
