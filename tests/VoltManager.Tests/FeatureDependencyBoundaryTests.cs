using System.IO;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace VoltManager.Tests;

public sealed partial class FeatureDependencyBoundaryTests
{
    private static readonly HashSet<string> AppNamespaceExceptions = new(StringComparer.Ordinal)
    {
        "App.xaml.cs",
        "Host/App.AdaptiveResources.cs",
        "Host/App.Reliability.cs",
        "Host/App.UninstallLifecycle.cs",
        "Host/AppLifecycleHost.cs",
        "Host/CompositionRoot.cs",
    };

    [GeneratedRegex(@"//[^\r\n]*|/\*[\s\S]*?\*/|@""(?:""""|[^""])*""|""(?:\\.|[^""\\])*""|'(?:\\.|[^'\\])*'")]
    private static partial Regex CommentsAndStrings();

    [GeneratedRegex(@"^\s*namespace\s+([A-Za-z0-9_.]+)\s*[;{]", RegexOptions.Multiline)]
    private static partial Regex NamespaceDeclaration();

    [Fact]
    public void Gaming_feature_does_not_reference_Power_namespace()
    {
        string root = FindRepoRoot();
        string gamingDir = Path.Combine(root, "src", "VoltManager", "Features", "Gaming");
        var violations = new List<string>();

        foreach (string file in Directory.EnumerateFiles(gamingDir, "*.cs", SearchOption.AllDirectories))
        {
            string code = StripCommentsAndStrings(File.ReadAllText(file));
            if (code.Contains("VoltManager.Features.Power", StringComparison.Ordinal))
                violations.Add(Path.GetRelativePath(root, file).Replace('\\', '/'));
        }

        Assert.True(violations.Count == 0,
            "Features/Gaming must not use or mention VoltManager.Features.Power:" + Environment.NewLine +
            string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void Source_namespaces_match_their_folders_except_App_partials()
    {
        string root = FindRepoRoot();
        string vmDir = Path.Combine(root, "src", "VoltManager");
        var violations = new List<string>();

        foreach (string file in Directory.EnumerateFiles(vmDir, "*.cs", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(vmDir, file).Replace('\\', '/');
            if (rel.StartsWith("bin/", StringComparison.OrdinalIgnoreCase) ||
                rel.StartsWith("obj/", StringComparison.OrdinalIgnoreCase) ||
                rel == "Properties/AssemblyInfo.cs")
                continue;

            Match match = NamespaceDeclaration().Match(File.ReadAllText(file));
            if (!match.Success)
            {
                violations.Add($"{rel}: missing namespace declaration");
                continue;
            }

            string actual = match.Groups[1].Value;
            string expected = AppNamespaceExceptions.Contains(rel)
                ? "VoltManager"
                : "VoltManager." + Path.GetDirectoryName(rel)!.Replace('\\', '/').Replace('/', '.');

            if (!string.Equals(actual, expected, StringComparison.Ordinal))
                violations.Add($"{rel}: expected {expected}, found {actual}");
        }

        Assert.True(violations.Count == 0,
            "Namespaces must match folders:" + Environment.NewLine +
            string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void No_App_or_MainWindow_partial_remains_under_Features()
    {
        string root = FindRepoRoot();
        string featuresDir = Path.Combine(root, "src", "VoltManager", "Features");
        var matches = new List<string>();

        foreach (string file in Directory.EnumerateFiles(featuresDir, "*.cs", SearchOption.AllDirectories))
        {
            string code = StripCommentsAndStrings(File.ReadAllText(file));
            if (Regex.IsMatch(code, @"\bpartial\s+class\s+(?:MainWindow|App)\b"))
                matches.Add(Path.GetRelativePath(root, file).Replace('\\', '/'));
        }

        Assert.True(matches.Count == 0,
            "No partial class MainWindow or App may remain under Features/:" + Environment.NewLine +
            string.Join(Environment.NewLine, matches));
    }

    private static string StripCommentsAndStrings(string source)
        => CommentsAndStrings().Replace(source, " ");

    private static string FindRepoRoot([CallerFilePath] string sourceFile = "")
    {
        foreach (string start in new[]
        {
            Path.GetDirectoryName(sourceFile) ?? string.Empty,
            Directory.GetCurrentDirectory(),
            AppContext.BaseDirectory,
        })
        {
            if (string.IsNullOrWhiteSpace(start)) continue;
            string? directory = start;
            while (directory != null)
            {
                if (Directory.Exists(Path.Combine(directory, "src")) && File.Exists(Path.Combine(directory, "VoltManager.sln")))
                    return directory;
                directory = Directory.GetParent(directory)?.FullName;
            }
        }

        throw new DirectoryNotFoundException("Could not locate repository root.");
    }
}
