using System.IO;

namespace VoltManager.Features.Updates;

public sealed class VerifiedUpdateDownload : IDisposable
{
    private readonly IUpdateFileSystem _fileSystem;
    private readonly Action<string> _warningLogger;
    private Stream? _stream;
    private bool _keepFiles;

    internal VerifiedUpdateDownload(
        string path,
        string runDirectory,
        string assetName,
        string expectedSha256,
        Stream stream,
        IUpdateFileSystem fileSystem,
        Action<string> warningLogger)
    {
        Path = path;
        RunDirectory = runDirectory;
        AssetName = assetName;
        ExpectedSha256 = expectedSha256;
        _stream = stream;
        _fileSystem = fileSystem;
        _warningLogger = warningLogger;
    }

    public string Path { get; }
    internal string RunDirectory { get; }
    internal string AssetName { get; }
    internal string ExpectedSha256 { get; }
    // Set only when the corresponding GitHub release explicitly publishes support
    // for the interactive update-session handoff protocol.
    internal bool SupportsInteractiveUpdate { get; set; }

    internal void VerifyOrThrow()
    {
        Stream stream = _stream ?? throw new ObjectDisposedException(nameof(VerifiedUpdateDownload));
        string actual = UpdateDownloadClient.ComputeSha256(stream);
        if (!string.Equals(actual, ExpectedSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Update rifiutato: checksum SHA-256 non corrispondente per {AssetName}.");
    }

    // Callers first verify the bytes held by this same read-only stream.
    internal bool ReadTargetBindingCapability()
        => TargetBoundSetupCapability.IsSupported(_stream ?? throw new ObjectDisposedException(nameof(VerifiedUpdateDownload)));

    internal void MarkLaunched()
    {
        _keepFiles = true;
        Dispose();
    }

    public void Dispose()
    {
        Stream? stream = Interlocked.Exchange(ref _stream, null);
        if (stream is null)
            return;

        stream.Dispose();
        if (_keepFiles)
            return;

        UpdateDownloadClient.CleanOwnDownload(_fileSystem, RunDirectory, Path, _warningLogger);
    }
}
