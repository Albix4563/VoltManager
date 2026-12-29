using System.IO;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace VoltManager.Tests;

public class UiReorganizationContractTests
{
    [Fact]
    public void Reorganized_ui_uses_the_single_rounded_token_scale()
    {
        string css = LocateWebAsset("css", "tokens.css") + "\n" + LocateWebAsset("css", "layout.css");

        string[] expectedTokens =
        {
            "--vm-radius-panel: 6px;",
            "--vm-radius-card: 6px;",
            "--vm-radius-control: 4px;",
            "--vm-radius-pill: 999px;",
            "--vm-space-1: 4px;",
            "--vm-space-2: 8px;",
            "--vm-space-3: 12px;",
            "--vm-space-4: 14px;",
            "--vm-space-5: 18px;",
            "--vm-space-6: 24px;",
            "--vm-section-gap: var(--vm-space-3);",
            "--vm-panel-padding: var(--vm-space-4);",
            "--vm-type-heading: 20px;",
        };

        foreach (string token in expectedTokens)
            Assert.Contains(token, css);

        Assert.DoesNotContain("technical desktop-tool redesign", css);
        Assert.DoesNotContain("--vm-panel-radius: 8px", css);
        Assert.DoesNotContain("--vm-control-radius: 6px", css);
        Assert.DoesNotContain("margin-inline: -4px", css);
    }

    [Fact]
    public void Reorganized_views_use_semantic_shell_classes_and_mark_embedded_legacy_content()
    {
        string html = LocateWebAsset("index.html");

        Assert.Contains("vm-ui-panel vm-section-card", html);
        Assert.Contains("vm-ui-section", html);
        Assert.Contains("vm-ui-group", html);
        Assert.DoesNotContain("glass-panel rounded-xl p-lg vm-section-card", html);

        Assert.Contains("vm-legacy-embedded", html);
        Assert.Contains(".vm-legacy-embedded", LocateWebAsset("css", "layout.css"));
    }

    [Fact]
    public void Reorganized_typography_and_responsive_shell_match_the_design_contract()
    {
        string css = LocateWebAsset("css", "layout.css");

        Assert.Matches(@"\.vm-view-title\s*\{[^}]*font-size:\s*var\(--vm-type-heading\);[^}]*line-height:\s*24px;", css);
        Assert.Matches(@"\.vm-view-subtitle\s*\{[^}]*font-size:\s*var\(--vm-type-ui\);[^}]*line-height:\s*17px;", css);
        Assert.Matches(@"\.vm-reorg-view \.text-title-lg\s*\{[^}]*font-size:\s*var\(--vm-type-subheading\);[^}]*line-height:\s*1\.35;", css);
        Assert.Matches(@"\.vm-section-title\s*\{[^}]*font-size:\s*var\(--vm-type-body\);[^}]*line-height:\s*1\.35;", css);
        Assert.Matches(@"\.vm-detail-heading\s*\{[^}]*font-size:\s*var\(--vm-type-body\);[^}]*line-height:\s*20px;", css);
        Assert.Matches(@"\.vm-reorg-view :is\(\.text-body-md, \.text-label-md\)\s*\{[^}]*font-size:\s*var\(--vm-type-ui\);[^}]*line-height:\s*1\.4;", css);
        Assert.Matches(@"\.vm-empty-state small\s*\{[^}]*font-size:\s*var\(--vm-type-caption\);[^}]*line-height:\s*16px;", css);
        Assert.Matches(@"\.vm-dense-shell\s*\{[^}]*grid-template-columns:\s*minmax\(0, 1fr\);", css);
        Assert.Matches(@"\.vm-subnav\s*\{[^}]*flex-direction:\s*row;[^}]*overflow-x:\s*auto;", css);
        Assert.DoesNotContain("grid-template-columns: 220px minmax(0, 1fr);", css);
        Assert.Contains("@media (max-width: 1120px)", css);
        Assert.Contains("@media (max-width: 720px)", css);
        Assert.Contains("@media (max-width: 700px)", css);
        Assert.Contains("@media (max-width: 560px)", css);
    }

    [Fact]
    public void Reorganized_views_prevent_embedded_legacy_overflow_during_intermediate_resize()
    {
        string css = LocateWebAsset("css", "layout.css") + "\n" + LocateWebAsset("css", "sections", "settings.css");

        Assert.Contains("@media (max-width: 1100px)", css);
        Assert.Contains(".vm-reorg-view .vm-legacy-embedded :is(.flex, .grid) > *", css);
        Assert.Contains(".vm-reorg-view .vm-legacy-embedded .whitespace-nowrap", css);
        Assert.Contains(".vm-settings-row > :first-child", css);
        Assert.Contains(".vm-settings-row > :last-child", css);
    }

    [Fact]
    public void Embedded_legacy_panels_use_flat_parent_cards_without_glow()
    {
        string advancedStyles = LocateWebAsset("js", "sections", "power-plans", "advanced-params.js");
        string reorganizationStyles = LocateWebAsset("css", "layout.css");
        string markup = LocateWebAsset("index.html");

        Assert.DoesNotContain("blur-2xl", markup);
        Assert.DoesNotContain(".adv-panel:before", advancedStyles);
        Assert.DoesNotContain(".vm-ui-panel:has(#adv-panel)", reorganizationStyles);
        Assert.DoesNotContain("radial-gradient(", reorganizationStyles);
        Assert.Matches(@"\.vm-ui-panel\s*\{[^}]*border-radius:\s*var\(--vm-radius-panel\);[^}]*box-shadow:\s*none;", reorganizationStyles);
        Assert.Matches(@"\.vm-reorg-view \.vm-legacy-embedded\.glass-panel\s*\{[^}]*background:\s*transparent !important;[^}]*box-shadow:\s*none !important;", reorganizationStyles);
    }

    [Fact]
    public void Scheduled_footer_pairs_each_immediate_action_with_a_decorative_icon_and_a_localized_label()
    {
        var footer = ReadTemplateElement(LocateWebAsset("index.html"), "footer", "schedule-immediate");
        Assert.Collection(footer.Descendants("button"),
            button => CheckButton(button, "shutdown", "power_settings_new", "shutdownNow"),
            button => CheckButton(button, "restart", "restart_alt", "restartNow"));

        string css = LocateWebAsset("css", "sections", "automations.css");
        Assert.Contains("#schedule-panel .schedule-immediate-button:hover", css);
        Assert.Matches(
            @"#schedule-panel :is\(button,\s*input,\s*select\):focus-visible\s*\{[^}]*outline:\s*2px solid var\(--vm-accent\);[^}]*outline-offset:\s*2px;",
            css);

        static void CheckButton(XElement button, string action, string glyph, string labelKey)
        {
            Assert.Equal("button", (string?)button.Attribute("type"));
            Assert.Equal(action, (string?)button.Attribute("data-power-action"));
            Assert.Contains("schedule-immediate-button", ClassTokens(button));
            var icon = Assert.Single(button.Descendants().Where(e => ClassTokens(e).Contains("material-symbols-outlined")));
            Assert.Equal("true", (string?)icon.Attribute("aria-hidden"));
            Assert.Equal(glyph, icon.Value.Trim());
            var label = Assert.Single(button.Descendants().Where(e => e.Attribute("data-schedule-label") != null));
            Assert.Equal(labelKey, (string?)label.Attribute("data-schedule-label"));
            Assert.DoesNotContain(label.AncestorsAndSelf(), e => e.Attribute("hidden") != null
                || (string?)e.Attribute("aria-hidden") == "true" || ClassTokens(e).Contains("hidden"));
        }
    }

    private static string[] ClassTokens(XElement element) =>
        ((string?)element.Attribute("class") ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    // Both fragments are static markup inside app.js templates, not a document to parse wholesale.
    private static XElement ReadTemplateElement(string source, string tag, string id)
    {
        var match = Regex.Match(source, $"""<{tag}\b(?=[^>]*\sid=["']{id}["'])[^>]*>[\s\S]*?</{tag}>""",
            RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
        Assert.True(match.Success, $"Missing {tag}#{id} template element.");
        return XElement.Parse(match.Value);
    }

    private static string LocateWebAsset(params string[] pathParts)
    {
        string? directory = AppContext.BaseDirectory;
        while (directory != null)
        {
            string candidate = Path.Combine(
                new[] { directory, "src", "VoltManager", "wwwroot" }.Concat(pathParts).ToArray());
            if (File.Exists(candidate))
                return File.ReadAllText(candidate);

            directory = Directory.GetParent(directory)?.FullName;
        }

        throw new FileNotFoundException(
            "Could not locate src/VoltManager/wwwroot/" + string.Join('/', pathParts));
    }
}
