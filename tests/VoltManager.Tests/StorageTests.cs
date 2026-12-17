using System.IO;
using System.Text.Json;
using VoltManager.Bridge;
using VoltManager.Bridge.Handlers;
using VoltManager.Services;

namespace VoltManager.Tests;

public sealed class StorageTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "VoltManager.Storage." + Guid.NewGuid().ToString("N"));
    public StorageTests() => Directory.CreateDirectory(_root);
    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void Scan_counts_recursive_bytes_and_orders_root_entries()
    {
        File.WriteAllBytes(Path.Combine(_root, "root.bin"), new byte[10]);
        string nested = Path.Combine(_root, "folder", "nested");
        Directory.CreateDirectory(nested);
        File.WriteAllBytes(Path.Combine(nested, "child.bin"), new byte[90]);
        var result = StorageService.ScanDirectory(_root, CancellationToken.None);
        Assert.False(result.Partial);
        Assert.Equal(100, result.ScannedBytes);
        Assert.Equal(100, result.Entries.Sum(entry => entry.Bytes));
        Assert.Equal("folder", result.Entries[0].Name);
        Assert.True(result.Entries[0].IsDirectory);
        Assert.Equal(90, result.Entries[0].Bytes);
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(result, BridgeRpc.JsonOpts));
        Assert.Equal(100, json.RootElement.GetProperty("scannedBytes").GetInt64());
        Assert.Equal("folder", json.RootElement.GetProperty("entries")[0].GetProperty("name").GetString());
    }

    [Fact]
    public void Limits_produce_partial_bounded_results_including_directory_only_trees()
    {
        for (int index = 0; index < 10; index++) Directory.CreateDirectory(Path.Combine(_root, $"dir{index}"));
        var limited = StorageService.ScanDirectory(_root, CancellationToken.None, maxEntries: 3);
        Assert.True(limited.Partial);
        Assert.True(limited.Entries.Count <= 3);
        var rootLimited = StorageService.ScanDirectory(_root, CancellationToken.None, maxRootEntries: 2);
        Assert.True(rootLimited.Partial);
        Assert.Equal(2, rootLimited.Entries.Count);
        Assert.True(rootLimited.SkippedCount > 0);
        var timed = StorageService.ScanDirectory(_root, CancellationToken.None, TimeSpan.Zero);
        Assert.True(timed.Partial);
        Assert.Empty(timed.Entries);
    }

    [Fact]
    public void Root_entry_limit_still_scans_admitted_root_directories()
    {
        for (int index = 0; index < 3; index++)
        {
            string dir = Path.Combine(_root, $"dir{index}");
            Directory.CreateDirectory(dir);
            File.WriteAllBytes(Path.Combine(dir, "data.bin"), new byte[100]);
        }

        var result = StorageService.ScanDirectory(_root, CancellationToken.None, maxRootEntries: 2);
        Assert.True(result.Partial);
        Assert.Equal(2, result.Entries.Count);
        Assert.True(result.SkippedCount > 0);
        Assert.Equal(200, result.ScannedBytes);
        Assert.All(result.Entries, entry =>
        {
            Assert.True(entry.IsDirectory);
            Assert.Equal(100, entry.Bytes);
        });
    }

    [Fact]
    public void File_limit_never_inflates_accounted_bytes()
    {
        for (int index = 0; index < 5; index++) File.WriteAllBytes(Path.Combine(_root, $"{index}.bin"), new byte[10]);
        var result = StorageService.ScanDirectory(_root, CancellationToken.None, maxEntries: 2);
        Assert.True(result.Partial);
        Assert.Equal(20, result.ScannedBytes);
        Assert.Equal(result.ScannedBytes, result.Entries.Sum(entry => entry.Bytes));
    }

    [Fact]
    public void Cancelled_scan_does_not_touch_missing_directory()
    {
        using var source = new CancellationTokenSource();
        source.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => StorageService.ScanDirectory(
            Path.Combine(_root, "missing"), source.Token));
    }

    [Fact]
    public void Missing_directory_is_reported_as_partial()
    {
        var result = StorageService.ScanDirectory(Path.Combine(_root, "missing"), CancellationToken.None);
        Assert.True(result.Partial);
        Assert.Equal(1, result.SkippedCount);
        Assert.Empty(result.Entries);
    }

    [Theory]
    [InlineData("")]
    [InlineData("C:")]
    [InlineData("C:\\Windows")]
    [InlineData("C:\\..")]
    [InlineData("relative")]
    [InlineData("\\\\server\\share")]
    [InlineData("//server/share")]
    [InlineData("1:\\")]
    public void Invalid_roots_are_rejected_without_enumerating_drives(string root)
    {
        var storage = new StorageService(() => throw new InvalidOperationException("Non deve enumerare."));
        Assert.Throws<ArgumentException>(() => storage.ValidateRoot(root));
    }

    [Fact]
    public async Task Handler_dispatches_drive_listing_and_validates_payload()
    {
        var handler = new StorageRpcHandler(new StorageService(() => []));
        var result = await handler.HandleAsync("getStorageDrives", default, CancellationToken.None);
        Assert.Empty(Assert.IsAssignableFrom<IReadOnlyList<StorageDriveInfo>>(result));
        using var payload = JsonDocument.Parse("{}");
        await Assert.ThrowsAsync<ArgumentException>(() => handler.HandleAsync("getStorageAnalysis", payload.RootElement, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => handler.HandleAsync("unknown", default, CancellationToken.None));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"tool\":\"cmd\"}")]
    [InlineData("{\"tool\":\"cleanmgr\"}")]
    public async Task Handler_rejects_missing_or_unsupported_storage_tools(string json)
    {
        var handler = new StorageRpcHandler(new StorageService(() => []));
        using var payload = JsonDocument.Parse(json);
        await Assert.ThrowsAsync<ArgumentException>(() =>
            handler.HandleAsync("openStorageTool", payload.RootElement, CancellationToken.None));
    }

    [Fact]
    public void Junctions_are_not_followed()
    {
        string target = Path.Combine(_root, "target");
        string link = Path.Combine(_root, "link");
        Directory.CreateDirectory(target);
        File.WriteAllBytes(Path.Combine(target, "data.bin"), new byte[50]);
        using (var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe")
        {
            Arguments = $"/c mklink /J \"{link}\" \"{target}\"",
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
        })!)
        {
            Assert.True(process.WaitForExit(5000));
            Assert.Equal(0, process.ExitCode);
        }
        try
        {
            var result = StorageService.ScanDirectory(_root, CancellationToken.None);
            Assert.True(result.Partial);
            Assert.Equal(1, result.SkippedCount);
            Assert.Equal(50, result.ScannedBytes);
            Assert.DoesNotContain(result.Entries, entry => entry.Name == "link");
            var linkedRoot = StorageService.ScanDirectory(link, CancellationToken.None);
            Assert.True(linkedRoot.Partial);
            Assert.Empty(linkedRoot.Entries);
        }
        finally { Directory.Delete(link); }
    }

    [Fact]
    public void Retired_Disk_Cleanup_tool_is_rejected_without_launching_a_process()
    {
        bool launched = false;
        Assert.Throws<ArgumentException>(() => StorageService.OpenTool("cleanmgr", _ => launched = true));
        Assert.False(launched);
    }

    [Fact]
    public void Optimize_Drives_uses_the_absolute_system_path_and_no_arguments()
    {
        StorageService.OpenTool("dfrgui", info =>
        {
            string system = Environment.GetFolderPath(Environment.SpecialFolder.System);
            Assert.Equal(Path.Combine(system, "dfrgui.exe"), info.FileName);
            Assert.Equal(system, info.WorkingDirectory);
            Assert.True(info.UseShellExecute);
            Assert.Empty(info.Arguments);
            return true;
        });
        Assert.Throws<InvalidOperationException>(() => StorageService.OpenTool("dfrgui", _ => false));
    }

    [Theory]
    [InlineData("cmd")]
    [InlineData("defrag")]
    [InlineData("")]
    [InlineData(@"C:\Windows\System32\dfrgui.exe")]
    public void Unknown_tools_cannot_launch(string tool) =>
        Assert.Throws<ArgumentException>(() => StorageService.OpenTool(tool,
            _ => throw new InvalidOperationException("Unexpected launch.")));
}
