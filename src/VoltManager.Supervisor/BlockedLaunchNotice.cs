using System.Globalization;
using System.Runtime.InteropServices;

namespace VoltManager.Supervisor;

public static class BlockedLaunchNotice
{
    public static string Message(string eventLogFile, CultureInfo culture)
    {
        string advice = culture.TwoLetterISOLanguageName switch
        {
            "it" => "L’avvio è temporaneamente bloccato dopo ripetuti arresti anomali. Riprova più tardi.\n\nRegistro diagnostico:",
            "es" => "El inicio está bloqueado temporalmente debido a varios cierres inesperados. Vuelve a intentarlo más tarde.\n\nRegistro de diagnóstico:",
            "zh" => "由于多次异常退出，启动暂时被阻止。请稍后重试。\n\n诊断日志：",
            _ => "Startup is temporarily blocked after repeated crashes. Try again later.\n\nDiagnostic log:",
        };
        return advice + "\n" + eventLogFile;
    }

    internal static void Show(string eventLogFile)
    {
        const uint OkWithWarning = 0x00000030;
        const uint SetForeground = 0x00010000;
        if (MessageBoxW(IntPtr.Zero, Message(eventLogFile, CultureInfo.CurrentUICulture),
                "VoltManager", OkWithWarning | SetForeground) == 0)
            throw new InvalidOperationException("The startup notice could not be shown.");
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int MessageBoxW(IntPtr window, string text, string caption, uint type);
}
