using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Web.WebView2.Core;
using VoltManager.Shell;

namespace VoltManager.Tests;

public sealed class DashboardOpenFailureTests
{
    [Fact]
    public void Classified_missing_runtime_requires_the_sdk_specific_failure()
    {
        Assert.Equal(DashboardOpenFailure.MissingWebView2Runtime,
            MainWindow.ClassifyDashboardOpenFailure(new WebView2RuntimeNotFoundException("synthetic diagnostics")));

        foreach (var other in new Exception?[]
        {
            null,
            new COMException("WebView2RuntimeNotFoundException", unchecked((int)0x80070002)),
            new FileNotFoundException("Microsoft Edge WebView2 Runtime is missing"),
            new InvalidOperationException("initialization failed", new WebView2RuntimeNotFoundException()),
            new IOException("synthetic profile unavailable"),
            new TimeoutException("synthetic delayed mount"),
        })
        {
            Assert.Equal(DashboardOpenFailure.Generic, MainWindow.ClassifyDashboardOpenFailure(other));
        }
    }
}
