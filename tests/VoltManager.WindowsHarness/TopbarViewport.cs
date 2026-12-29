namespace VoltManager.WindowsHarness;

internal static class TopbarViewport
{
    // At 125% host DPI, CDP's deviceScaleFactor=1 override can report one extra
    // CSS pixel for these just-above-boundary samples. Both widths are on the
    // same side of each boundary; boundary samples themselves must remain exact.
    internal static bool WidthMatches(int requested, int measured, double hostScale) =>
        measured == requested ||
        (hostScale == 1.25 && requested is (961 or 1121 or 1281 or 1441) && measured == requested + 1);
}
