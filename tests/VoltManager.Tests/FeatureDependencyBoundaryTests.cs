using System.IO;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace VoltManager.Tests;

public sealed partial class FeatureDependencyBoundaryTests
{
    [GeneratedRegex(@"//[^\r\n]*|/\*[\s\S]*?\*/|@""(?:""""|[^""])*""|""(?:\\.|[^""\\])*""|'(?:\\.|[^'\\])*'")]
    private static partial Regex CommentsAndStrings();

    [GeneratedRegex(@"\b(?:class|struct|record(?:\s+(?:struct|class))?|interface|enum)\s+([A-Za-z_][A-Za-z0-9_]*)")]
    private static partial Regex TypeDeclaration();

    [Fact]
    public void Gaming_feature_does_not_reference_types_declared_under_Power_feature()
    {
        string root = FindRepoRoot();
        string powerDir = Path.Combine(root, "src", "VoltManager", "Features", "Power");
        string gamingDir = Path.Combine(root, "src", "VoltManager", "Features", "Gaming");

        var powerTypes = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (string file in Directory.EnumerateFiles(powerDir, "*.cs", SearchOption.AllDirectories))
        {
            string code = StripCommentsAndStrings(File.ReadAllText(file));
            string rel = Path.GetRelativePath(root, file).Replace('\\', '/');
            foreach (Match match in TypeDeclaration().Matches(code))
            {
                string typeName = match.Groups[1].Value;
                if (!powerTypes.TryGetValue(typeName, out var files))
                    powerTypes[typeName] = files = [];
                files.Add(rel);
            }
        }

        Assert.NotEmpty(powerTypes);

        var violations = new List<string>();
        foreach (string file in Directory.EnumerateFiles(gamingDir, "*.cs", SearchOption.AllDirectories))
        {
            string code = StripCommentsAndStrings(File.ReadAllText(file));
            string rel = Path.GetRelativePath(root, file).Replace('\\', '/');
            foreach (var (typeName, declaringFiles) in powerTypes)
            {
                if (Regex.IsMatch(code, @"\b" + Regex.Escape(typeName) + @"\b"))
                    violations.Add($"{rel} -> {typeName} ({string.Join(", ", declaringFiles)})");
            }
        }

        Assert.True(violations.Count == 0,
            "Features/Gaming must not reference Features/Power types:" + Environment.NewLine +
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
