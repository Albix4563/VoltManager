using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text;

namespace VoltManager.WebView;

/// <summary>
/// Pure RPC reply formatting and dispatch-failure policy used by <see cref="HostBridge"/>.
/// Failures stay non-fatal to the process: the caller receives ok:false + error text.
/// </summary>
public static class BridgeRpc
{
    private const int MaxUiLogChars = 2048;
    private const string TruncatedSuffix = "…[truncated]";
    internal static readonly LogErrorRateLimiter ProcessLogErrorRateLimiter = new();

    public static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public enum ErrorCode
    {
        OperationFailed,
        OperationTimedOut,
        InvalidRequest,
        UnknownRequest,
        UpdateMissingUrl,
        UpdateOfferExpired,
        UpdateBusy,
        MissingUpdateVersion,
        InvalidLanguage,
        InvalidSettings,
        InvalidBackupFile,
        ImportBackupNotSaved,
        InvalidPowerAction,
        InvalidPowerTime,
        InvalidScheduleMode,
    }

    private static readonly object PublicErrorMarker = new();
    internal const string DefaultFailureMessage = "The operation could not be completed. Try again.";

    // Only the handler that knows the error is suitable for the user can opt in.
    // The marker is private, not part of the RPC payload or inferred from exception text.
    internal static T WithPublicError<T>(T exception, ErrorCode code) where T : Exception
    {
        exception.Data[PublicErrorMarker] = code;
        return exception;
    }

    public sealed record DispatchFailure(string? Id, ErrorCode Code, string ErrorMessage, string LogMessage)
    {
        public bool ShouldReply => Id != null;
    }

    public static DispatchFailure OnDispatchException(
        string? id, Exception ex, Func<string, string>? localize = null, string? registeredMethod = null)
    {
        ArgumentNullException.ThrowIfNull(ex);
        var code = ex.Data[PublicErrorMarker] is ErrorCode publicCode && Enum.IsDefined(publicCode)
            ? publicCode
            : ex is TimeoutException ? ErrorCode.OperationTimedOut : ErrorCode.OperationFailed;
        return new DispatchFailure(
            Id: id,
            Code: code,
            ErrorMessage: LocalizeError(code, localize),
            LogMessage: FormatDiagnostic(registeredMethod is null
                ? "Bridge request failed"
                : "Bridge operation failed (" + registeredMethod + ")", ex));
    }

    private static string LocalizeError(ErrorCode code, Func<string, string>? localize)
    {
        if (localize is not null)
        {
            try
            {
                string key = "Error_" + code;
                string message = localize(key);
                if (!string.IsNullOrWhiteSpace(message) && message != key) return message;

                const string genericKey = "Error_" + nameof(ErrorCode.OperationFailed);
                message = localize(genericKey);
                if (!string.IsNullOrWhiteSpace(message) && message != genericKey) return message;
            }
            catch { /* Missing localization must not prevent a failure reply. */ }
        }
        return DefaultFailureMessage;
    }

    // Exception messages, filenames, URLs and arbitrary RPC ids may carry private data.
    // Keep diagnostic structure, not the contents of user requests or exception messages.
    internal static string FormatDiagnostic(string operation, Exception ex)
    {
        var summary = new StringBuilder(operation);
        Exception? current = ex;
        for (int depth = 0; current is not null && depth < 3; depth++, current = current.InnerException)
        {
            summary.Append(depth == 0 ? ": " : " <- ")
                .Append(current.GetType().FullName ?? current.GetType().Name)
                .Append(" (0x").Append(current.HResult.ToString("X8")).Append(')');
            if (current.TargetSite is { } site)
                summary.Append(" at ").Append(site.DeclaringType?.FullName).Append('.').Append(site.Name);
        }
        return SanitizeUiLogText(summary.ToString());
    }

    public static string FormatSuccess(string id, object? result)
        => JsonSerializer.Serialize(new { id, ok = true, result }, JsonOpts);

    public static string FormatFailure(DispatchFailure failure)
        => JsonSerializer.Serialize(new
        {
            id = failure.Id,
            ok = false,
            code = failure.Code,
            error = failure.ErrorMessage,
        }, JsonOpts);

    public static string FormatFailure(string id, Exception ex)
        => FormatFailure(OnDispatchException(id, ex));

    public static string FormatEvent(string name, object data)
        => JsonSerializer.Serialize(new { @event = name, data }, JsonOpts);

    /// <summary>
    /// Safe handling of the JS <c>logError</c> method: never throws into the dispatch
    /// loop. Returns a success payload matching the existing host contract.
    /// </summary>
    public static object HandleLogError(string? message, string? stack, Action<string> log)
        => HandleLogError(message, stack, log, ProcessLogErrorRateLimiter);

    internal static object HandleLogError(
        string? message,
        string? stack,
        Action<string> log,
        LogErrorRateLimiter rateLimiter)
    {
        ArgumentNullException.ThrowIfNull(log);
        ArgumentNullException.ThrowIfNull(rateLimiter);
        try
        {
            string body = message ?? "";
            if (!string.IsNullOrEmpty(stack))
                body += "\n" + stack;

            body = SanitizeUiLogText(body);
            if (rateLimiter.TryAcquire(out bool logRateLimitNotice))
            {
                log("[UI] " + body);
            }
            else if (logRateLimitNotice)
            {
                log("[UI] logError rate limit reached");
            }
        }
        catch
        {
            // Logging must never become a new failure path for the bridge.
        }

        return new { success = true };
    }

    internal static string SanitizeUiLogText(string value)
    {
        var sanitized = new StringBuilder(value.Length);
        foreach (char ch in value)
            sanitized.Append(char.IsControl(ch) ? ' ' : ch);

        if (sanitized.Length <= MaxUiLogChars)
            return sanitized.ToString();

        sanitized.Length = MaxUiLogChars - TruncatedSuffix.Length;
        sanitized.Append(TruncatedSuffix);
        return sanitized.ToString();
    }

    internal sealed class LogErrorRateLimiter
    {
        private const int MaxEntries = 20;
        private static readonly TimeSpan Window = TimeSpan.FromSeconds(10);
        private readonly object _gate = new();
        private readonly Queue<DateTimeOffset> _entries = new();
        private readonly Func<DateTimeOffset> _clock;
        private DateTimeOffset _nextRateLimitNotice = DateTimeOffset.MinValue;

        internal LogErrorRateLimiter(Func<DateTimeOffset>? clock = null)
            => _clock = clock ?? (() => DateTimeOffset.UtcNow);

        internal bool TryAcquire(out bool logRateLimitNotice)
        {
            lock (_gate)
            {
                DateTimeOffset now = _clock();
                DateTimeOffset cutoff = now - Window;
                while (_entries.Count > 0 && _entries.Peek() <= cutoff)
                    _entries.Dequeue();

                if (_entries.Count < MaxEntries)
                {
                    _entries.Enqueue(now);
                    logRateLimitNotice = false;
                    return true;
                }

                logRateLimitNotice = now >= _nextRateLimitNotice;
                if (logRateLimitNotice)
                    _nextRateLimitNotice = now + Window;
                return false;
            }
        }
    }
}
