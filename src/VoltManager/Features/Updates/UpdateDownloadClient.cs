using System.IO;
using System.Net.Http;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using VoltManager.Host;
using VoltManager.Updates;

namespace VoltManager.Features.Updates;

internal interface IUpdateFileSystem
{
    string UpdatesBasePath { get; }
    bool DirectoryExists(string path);
    void CreateDirectory(string path);
    void ApplyProtectedDirectoryAcl(string path);
    Stream CreateInstallerFile(string path);
    bool HasProtectedDownloadPath(string runDirectory, string? installer);
    void DeleteInstallerFile(string path);
    void DeleteEmptyDirectory(string path);

    // The loader opens the image without FILE_SHARE_WRITE: the handle held until launch
    // must be read-only, otherwise CreateProcess fails with a sharing violation.
    Stream ReopenInstallerForLaunch(string path, Stream written) => written;

    // Junctions/symlinks could redirect the ACL, installer write, or cleanup.
    bool IsReparsePoint(string path) => false;
}

internal sealed class SystemUpdateFileSystem : IUpdateFileSystem
{
    public string UpdatesBasePath => VoltManagerArtifacts.UpdatesDirectory;

    public bool DirectoryExists(string path) => Directory.Exists(path);
    public void CreateDirectory(string path) => Directory.CreateDirectory(path);
    public bool HasProtectedDownloadPath(string runDirectory, string? installer)
        => VoltManagerArtifacts.HasProtectedDownloadPath(runDirectory, installer);
    public void DeleteInstallerFile(string path) => File.Delete(path);
    public void DeleteEmptyDirectory(string path) => Directory.Delete(path, recursive: false);
    public bool IsReparsePoint(string path)
        => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

    public Stream CreateInstallerFile(string path)
        => new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read, 81920, FileOptions.Asynchronous);

    public Stream ReopenInstallerForLaunch(string path, Stream written)
    {
        try { written.Flush(); }
        finally { written.Dispose(); }
        return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.SequentialScan);
    }

    public void ApplyProtectedDirectoryAcl(string path)
    {
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        var inheritance = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        security.AddAccessRule(new FileSystemAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            FileSystemRights.FullControl,
            inheritance,
            PropagationFlags.None,
            AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            FileSystemRights.FullControl,
            inheritance,
            PropagationFlags.None,
            AccessControlType.Allow));
        // The owner keeps implicit WRITE_DAC: a directory owned by any other account (including the
        // interactive user, who could rewrite the DACL from a medium-integrity process) goes to Administrators.
        var directory = new DirectoryInfo(path);
        var owner = directory.GetAccessControl(AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
        if (!IsTrustedOwner(owner))
            security.SetOwner(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null));
        directory.SetAccessControl(security);
    }

    internal static bool IsTrustedOwner(SecurityIdentifier? owner)
        => owner is not null &&
           (owner.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid) ||
            owner.IsWellKnown(WellKnownSidType.LocalSystemSid));
}

internal sealed class UpdateDownloadClient
{
    private const int MaxChecksumBytes = 64 * 1024;

    private readonly HttpClient _http;
    private readonly IUpdateFileSystem _fileSystem;
    private readonly TimeSpan _inactivityTimeout;
    private readonly Action<string> _errorLogger;
    private readonly Action<string> _warningLogger;

    internal UpdateDownloadClient(
        HttpClient http,
        IUpdateFileSystem fileSystem,
        TimeSpan inactivityTimeout,
        Action<string>? errorLogger = null,
        Action<string>? warningLogger = null)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
        _inactivityTimeout = inactivityTimeout;
        _errorLogger = errorLogger ?? Logger.Error;
        _warningLogger = warningLogger ?? Logger.Warn;
    }

    internal async Task<VerifiedUpdateDownload> DownloadAsync(
        string url,
        string assetName,
        string? checksumUrl,
        Action<double>? progress,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(checksumUrl))
            throw Reject($"Update rifiutato: asset SHA256SUMS mancante per {assetName}.");

        // Each download owns only its new run: age is not proof of ownership.
        string basePath = _fileSystem.UpdatesBasePath;
        EnsureSecureDirectory(basePath, newRun: false);

        string runDirectory = Path.Combine(basePath, Guid.NewGuid().ToString("N"));
        EnsureSecureDirectory(runDirectory, newRun: true);
        string randomSuffix = Guid.NewGuid().ToString("N")[..8];
        string destination = Path.Combine(runDirectory, $"VoltManagerSetup-{randomSuffix}.exe");

        Stream? target = null;
        string? ownedInstaller = null;
        try
        {
            target = _fileSystem.CreateInstallerFile(destination);
            ownedInstaller = destination; // CreateNew succeeded; never infer ownership from a name.
            await DownloadInstallerAsync(url, target, progress, cancellationToken).ConfigureAwait(false);

            string checksumDocument = await DownloadChecksumDocumentAsync(checksumUrl, cancellationToken).ConfigureAwait(false);
            IReadOnlyDictionary<string, string> checksums;
            try
            {
                checksums = Sha256SumsParser.Parse(checksumDocument);
            }
            catch (FormatException ex)
            {
                throw Reject("Update rifiutato: file SHA256SUMS non valido.", ex);
            }

            if (!checksums.TryGetValue(assetName, out string? expectedHash))
                throw Reject($"Update rifiutato: checksum SHA-256 mancante per {assetName}.");

            Stream written = target;
            target = null;
            target = _fileSystem.ReopenInstallerForLaunch(destination, written);
            string actualHash = ComputeSha256(target);
            if (!string.Equals(actualHash, expectedHash, StringComparison.OrdinalIgnoreCase))
                throw Reject($"Update rifiutato: checksum SHA-256 non corrispondente per {assetName}.");

            var verified = new VerifiedUpdateDownload(
                destination,
                runDirectory,
                assetName,
                expectedHash,
                target,
                _fileSystem,
                _warningLogger);
            target = null;
            return verified;
        }
        catch
        {
            try
            {
                if (target is not null)
                    await target.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _warningLogger($"Chiusura del download non riuscita: {ex.Message}");
            }
            finally { CleanOwnDownload(_fileSystem, runDirectory, ownedInstaller, _warningLogger); }
            throw;
        }
    }

    private async Task DownloadInstallerAsync(
        string url,
        Stream target,
        Action<double>? progress,
        CancellationToken cancellationToken)
    {
        using HttpResponseMessage response = await _http.GetAsync(
            url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        long total = response.Content.Headers.ContentLength ?? -1;

        await using Stream source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        var buffer = new byte[81920];
        long received = 0;

        while (true)
        {
            int read = await ReadChunkAsync(source, buffer, cancellationToken).ConfigureAwait(false);
            if (read == 0)
                break;
            await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            received += read;
            if (total > 0)
                progress?.Invoke(Math.Min(99.9, Math.Round(received * 100.0 / total, 1)));
        }

        if (total > 0 && received != total)
            throw new EndOfStreamException($"Download incompleto: ricevuti {received} byte su {total}.");

        await target.FlushAsync(cancellationToken).ConfigureAwait(false);
        progress?.Invoke(100);
    }

    private async Task<string> DownloadChecksumDocumentAsync(string url, CancellationToken cancellationToken)
    {
        using HttpResponseMessage response = await _http.GetAsync(
            url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is > MaxChecksumBytes)
            throw Reject("Update rifiutato: file SHA256SUMS troppo grande.");

        await using Stream source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var target = new MemoryStream();
        var buffer = new byte[4096];
        while (true)
        {
            int read = await ReadChunkAsync(source, buffer, cancellationToken).ConfigureAwait(false);
            if (read == 0)
                break;
            if (target.Length + read > MaxChecksumBytes)
                throw Reject("Update rifiutato: file SHA256SUMS troppo grande.");
            await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
        }

        return Encoding.UTF8.GetString(target.ToArray());
    }

    private void EnsureSecureDirectory(string path, bool newRun)
    {
        bool created = false;
        try
        {
            ThrowIfLinkedDirectory(_fileSystem, path);
            if (_fileSystem.DirectoryExists(path))
            {
                if (newRun) throw new IOException("La directory del nuovo download esiste già.");
            }
            else
            {
                _fileSystem.CreateDirectory(path);
                created = true;
            }
            ThrowIfLinkedDirectory(_fileSystem, path);
            _fileSystem.ApplyProtectedDirectoryAcl(path);
        }
        catch (Exception ex)
        {
            // No file was created yet. Never prune the shared root, and if
            // protections could not be established retain even an empty run.
            if (created && newRun) CleanOwnDownload(_fileSystem, path, null, _warningLogger);
            throw new InvalidOperationException("Impossibile proteggere la directory aggiornamenti.", ex);
        }
    }

    private static void ThrowIfLinkedDirectory(IUpdateFileSystem fs, string path)
    {
        for (string? current = path; !string.IsNullOrEmpty(current); current = Path.GetDirectoryName(current))
            if (fs.DirectoryExists(current) && fs.IsReparsePoint(current))
                throw new InvalidDataException("La directory aggiornamenti contiene un reparse point.");
    }

    internal static void CleanOwnDownload(IUpdateFileSystem fs, string run, string? installer, Action<string> warn)
    {
        const string unverified = "Pulizia download non eseguita: percorso o protezioni non verificati.";
        try
        {
            if (!VoltManagerArtifacts.IsDownloadRun(run, fs.UpdatesBasePath) ||
                (installer != null && (!VoltManagerArtifacts.IsDownloadImage(installer, fs.UpdatesBasePath) ||
                    !string.Equals(Path.GetDirectoryName(installer), run, StringComparison.OrdinalIgnoreCase))))
            {
                warn(unverified);
                return;
            }
            if (!fs.DirectoryExists(run)) return;
            ThrowIfLinkedDirectory(fs, run);
            if (installer != null)
            {
                try
                {
                    if (fs.IsReparsePoint(installer)) { warn(unverified); return; }
                }
                catch (FileNotFoundException) { installer = null; } // Already gone; consider only the empty run.
            }
            if (!fs.HasProtectedDownloadPath(run, installer))
            {
                warn(unverified);
                return;
            }
            if (installer != null) fs.DeleteInstallerFile(installer);
            fs.DeleteEmptyDirectory(run); // Atomic emptiness check; other entries are not ours.
        }
        catch (Exception)
        {
            warn("Pulizia download incompleta: impossibile rimuovere tutti gli elementi di questa sessione.");
        }
    }

    private InvalidDataException Reject(string message, Exception? inner = null)
    {
        _errorLogger(message);
        return inner is null ? new InvalidDataException(message) : new InvalidDataException(message, inner);
    }

    internal static string ComputeSha256(Stream stream)
    {
        if (!stream.CanSeek)
            throw new InvalidOperationException("Lo stream dell'installer deve supportare Seek.");
        stream.Position = 0;
        string hash = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        stream.Position = 0;
        return hash;
    }

    private async Task<int> ReadChunkAsync(Stream source, Memory<byte> buffer, CancellationToken cancellationToken)
    {
        using var inactivity = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        inactivity.CancelAfter(_inactivityTimeout);
        try
        {
            return await source.ReadAsync(buffer, inactivity.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested && inactivity.IsCancellationRequested)
        {
            throw new TimeoutException("Download aggiornamento bloccato: nessun dato ricevuto entro il timeout.", ex);
        }
    }
}
