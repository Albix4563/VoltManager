using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;

namespace VoltManager.WindowsHarness;

// Physical pixels relative to the OWNED client (never desktop coordinates). Preview is never resized.
internal sealed record BoundaryGeometry(int ClientWidth, int ClientHeight, int ViewX, int ViewY,
    int ViewWidth, int ViewHeight, int DpiX, int DpiY, int ZoomMilli)
{
    internal bool TryMap(DashboardPixelLayout layout, out DashboardPixelRect nav, out DashboardPixelRect title, out int barBand)
    {
        nav = title = default; barBand = 0;
        if (ClientWidth is <= 0 or > 4096 || ClientHeight is <= 0 or > 4096 ||
            ViewWidth <= 0 || ViewHeight <= 0 || ViewX < 0 || ViewY < 0 ||
            (long)ViewX + ViewWidth > ClientWidth || (long)ViewY + ViewHeight > ClientHeight ||
            (long)ViewWidth * ViewHeight > 4_000_000 || DpiX is < 96 or > 384 || DpiY is < 96 or > 384 ||
            ZoomMilli != 1000 || layout != DashboardPixelLayout.For(ClientWidth / (DpiX / 96d))) return false;
        int X(int dip) => (int)Math.Round(dip * (DpiX / 96d));
        int Y(int dip) => (int)Math.Round(dip * (DpiY / 96d));
        DashboardPixelRect Local(DashboardPixelRect r) => new(X(r.X) - ViewX, Y(r.Y) - ViewY,
            X(r.X + r.Width) - X(r.X), Y(r.Y + r.Height) - Y(r.Y));
        bool Inside(DashboardPixelRect r) => r.X >= 0 && r.Y >= 0 && r.X + r.Width <= ViewWidth && r.Y + r.Height <= ViewHeight;
        nav = Local(layout.Nav); title = Local(layout.Title);
        barBand = Y(layout.Nav.Y + layout.Nav.Height) - Y(layout.Nav.Y + layout.Nav.Height - DashboardPixelLayout.BarBandDip);
        return Inside(nav) && Inside(title);
    }
}

internal static class BoundaryRules
{
    internal static bool LatchedZero(string verdict, int samples, int zeros, int? sidebarMax, int? contentMax) =>
        verdict == "eligible-mismatch" && samples >= 20 && zeros == samples && sidebarMax == 0 && contentMax == 0;
    internal static bool SameDocument(ulong? expected, ulong? actual) => expected.HasValue && expected == actual;

    internal static DashboardPixelPattern? ReadOpaque(int[] pixels, int width, int height, int barBand) =>
        Array.Exists(pixels, p => (uint)p >> 24 != 255) ? null : DashboardPixelPattern.Read(pixels, width, height, barBand);

    internal static string Classify(DashboardClientPattern p, DashboardClientPattern reference)
    {
        if (p.Matches(reference)) return "match";
        bool leftZero = p.Sidebar.Count == 0, rightZero = p.Content.Count == 0;
        if (leftZero && rightZero) return "zero";
        return leftZero != rightZero || p.Sidebar.Matches(reference.Sidebar) != p.Content.Matches(reference.Content)
            ? "partial" : "other";
    }

    // Only the pinned SDK produces these bytes. Before handing anything to WIC, admit one finite,
    // non-interlaced, 8-bit RGB(A) PNG of the predicted exact size. Forbid arbitrary metadata/profiles.
    internal static bool ValidPng(ReadOnlySpan<byte> png, int width, int height)
    {
        ReadOnlySpan<byte> signature = [137, 80, 78, 71, 13, 10, 26, 10];
        if (width is <= 0 or > 4096 || height is <= 0 or > 4096 || (long)width * height > 4_000_000 ||
            png.Length is < 45 or > PreviewBuffer.Limit || !png[..8].SequenceEqual(signature) ||
            BinaryPrimitives.ReadUInt32BigEndian(png.Slice(8, 4)) != 13 || !png.Slice(12, 4).SequenceEqual("IHDR"u8) ||
            BinaryPrimitives.ReadUInt32BigEndian(png.Slice(16, 4)) != width ||
            BinaryPrimitives.ReadUInt32BigEndian(png.Slice(20, 4)) != height ||
            png[24] != 8 || png[25] is not (2 or 6) || png[26] != 0 || png[27] != 0 || png[28] != 0) return false;
        bool data = false;
        for (int i = 33; i <= png.Length - 12;)
        {
            uint len = BinaryPrimitives.ReadUInt32BigEndian(png.Slice(i, 4));
            if (len > png.Length - i - 12) return false;
            var type = png.Slice(i + 4, 4);
            i += 12 + (int)len;
            if (type.SequenceEqual("IDAT"u8)) { data |= len > 0; continue; }
            if (type.SequenceEqual("IEND"u8)) return data && len == 0 && i == png.Length;
            if (!(type.SequenceEqual("sRGB"u8) && len == 1 || type.SequenceEqual("gAMA"u8) && len == 4 ||
                  type.SequenceEqual("cHRM"u8) && len == 32 || type.SequenceEqual("pHYs"u8) && len == 9 ||
                  type.SequenceEqual("sBIT"u8) && len == (png[25] == 6 ? 4u : 3u))) return false;
        }
        return false;
    }

    // Native capture has no cancellation token. Root its capped stream until its actual Task completes,
    // even if our observation times out or the WPF dispatcher stops. No second capture or disk fallback.
    private static PreviewBuffer? _nativeWriter;
    internal static async Task<(string State, PreviewBuffer? Image, string NativeCompletion)> AcquireAsync(Func<Stream, Task> capture, TimeSpan deadline)
    {
        var buffer = new PreviewBuffer();
        if (Interlocked.CompareExchange(ref _nativeWriter, buffer, null) != null)
        { buffer.Dispose(); return ("ineligible", null, "not-started"); }
        Task? native = null;
        (string, PreviewBuffer?, string) End(string state, PreviewBuffer? image = null) =>
            (state, image, native == null ? "not-started" : native.IsCompletedSuccessfully ? "completed" :
                native.IsFaulted ? "faulted" : native.IsCanceled ? "cancelled" : "pending-at-deadline");
        bool transfer = false;
        void Release()
        {
            if (!transfer) buffer.Dispose();
            Interlocked.CompareExchange(ref _nativeWriter, null, buffer);
        }
        try
        {
            var clock = Stopwatch.StartNew();
            native = capture(buffer);
            var left = deadline - clock.Elapsed;
            if (left <= TimeSpan.Zero) return End("timeout");
            await native.WaitAsync(left);
            if (clock.Elapsed > deadline) return End("timeout");
            if (buffer.LimitHit) return End("limit");
            transfer = true;
            return End("completed", buffer);
        }
        catch (TimeoutException) when (native?.IsFaulted != true) { return End("timeout"); }
        catch (Exception) { return End(buffer.LimitHit ? "limit" : "fault"); }
        finally
        {
            if (native is { IsCompleted: false })
                _ = native.ContinueWith(t => { _ = t.Exception; Release(); }, CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            else { _ = native?.Exception; Release(); }
        }
    }
}

// Fixed backing array, length initially zero; neither SetLength, Seek nor native writes can grow it.
internal sealed class PreviewBuffer : Stream
{
    internal const int Limit = 8 * 1024 * 1024;
    private readonly byte[] _encoded = new byte[Limit];
    private readonly MemoryStream _data;
    internal bool LimitHit { get; private set; }
    internal ReadOnlySpan<byte> Encoded => _encoded.AsSpan(0, checked((int)Length));
    internal PreviewBuffer() { _data = new(_encoded, true); _data.SetLength(0); }
    private long Bound(long p)
    {
        if (p >= 0 && p <= Limit) return p;
        LimitHit = true; throw new IOException("Outside bounded preview.");
    }
    public override bool CanRead => _data.CanRead;
    public override bool CanWrite => _data.CanWrite;
    public override bool CanSeek => _data.CanSeek;
    public override long Length => _data.Length;
    public override long Position { get => _data.Position; set => _data.Position = Bound(value); }
    public override void Flush() => _data.Flush();
    public override int Read(byte[] buffer, int offset, int count) => _data.Read(buffer, offset, count);
    public override void SetLength(long value) => _data.SetLength(Bound(value));
    public override long Seek(long offset, SeekOrigin origin)
    {
        long start = origin switch { SeekOrigin.Begin => 0, SeekOrigin.Current => Position, SeekOrigin.End => Length, _ => throw new ArgumentOutOfRangeException(nameof(origin)) };
        if (offset > Limit - start || offset < -start) { LimitHit = true; throw new IOException("Outside bounded preview."); }
        return _data.Seek(offset, origin);
    }
    public override void Write(byte[] buffer, int offset, int count) { Bound(Position + count); _data.Write(buffer, offset, count); }
    public override void Write(ReadOnlySpan<byte> buffer) { Bound(Position + buffer.Length); _data.Write(buffer); }
    protected override void Dispose(bool disposing)
    {
        if (disposing) { Array.Clear(_encoded); _data.Dispose(); }
        base.Dispose(disposing);
    }
}
