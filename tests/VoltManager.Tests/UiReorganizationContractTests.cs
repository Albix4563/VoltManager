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
            "--vm-radius-panel: 16px;",
            "--vm-radius-card: 12px;",
            "--vm-radius-control: 10px;",
            "--vm-radius-pill: 999px;",
            "--vm-space-1: 4px;",
            "--vm-space-2: 8px;",
            "--vm-space-3: 12px;",
            "--vm-space-4: 16px;",
            "--vm-space-5: 24px;",
            "--vm-space-6: 32px;",
            "--vm-section-gap: 24px;",
            "--vm-panel-padding: 24px;",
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

        Assert.Contains("font-size: 28px;", css);
        Assert.Contains("line-height: 34px;", css);
        Assert.Contains("font-size: 15px;", css);
        Assert.Contains("line-height: 22px;", css);
        Assert.Contains("font-size: 17px;", css);
        Assert.Contains("line-height: 24px;", css);
        Assert.Contains("font-size: 14px;", css);
        Assert.Contains("line-height: 20px;", css);
        Assert.Contains("font-size: 12px;", css);
        Assert.Contains("line-height: 16px;", css);
        Assert.Contains("grid-template-columns: minmax(0, 1fr);", css);
        Assert.Contains("flex-direction: row;", css);
        Assert.Contains("overflow-x: auto;", css);
        Assert.DoesNotContain("grid-template-columns: 220px minmax(0, 1fr);", css);
        Assert.Contains("@media (max-width: 780px)", css);
        Assert.Contains("@media (max-width: 700px)", css);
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
    public void Embedded_legacy_panels_render_accent_glow_on_the_rounded_parent_card()
    {
        string advancedStyles = LocateWebAsset("js", "sections", "power-plans", "advanced-params.js");
        string memoryStyles = LocateWebAsset("js", "sections", "system-tools", "memory.js");
        string appStyles = LocateWebAsset("css", "sections", "widgets-catalog.css");
        string themeStyles = LocateWebAsset("css", "theme.css");
        string reorganizationStyles = LocateWebAsset("css", "layout.css");
        string markup = LocateWebAsset("index.html");

        Assert.DoesNotContain("blur-2xl", markup);
        Assert.DoesNotContain(".adv-panel:before", advancedStyles);
        Assert.DoesNotContain(".ram-panel:before", memoryStyles);
        Assert.DoesNotContain(".widgets-category-card:before", appStyles);
        Assert.DoesNotContain(".widgets-category-card::before", themeStyles);
        Assert.Contains(".vm-ui-panel:has(#adv-panel, #ram-panel, #widgets-card)", reorganizationStyles);
        Assert.Contains("radial-gradient(360px circle at 0 0, rgb(var(--vm-accent-rgb) / .10), transparent 70%)", reorganizationStyles);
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
        Assert.Contains("#schedule-panel :is(button,input,select):focus-visible", css);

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

    [Fact]
    public void Startup_refresh_remains_an_icon_only_button_with_a_localized_hover_and_focus_tooltip()
    {
        string app = LocateWebAsset("js", "sections", "system-tools", "startup.js");
        string html = LocateWebAsset("index.html");
        string polish = LocateWebAsset("css", "components.css");

        var refresh = ReadTemplateElement(html, "button", "btn-refresh-startup-apps");
        foreach (var token in new[] { "system-icon-action", "system-icon-action--neutral", "system-icon-action--edge", "system-startup-refresh" })
            Assert.Contains(token, ClassTokens(refresh));
        Assert.Equal("button", (string?)refresh.Attribute("type"));
        var icon = Assert.Single(refresh.Elements());
        Assert.Contains("material-symbols-outlined", ClassTokens(icon));
        Assert.Equal("true", (string?)icon.Attribute("aria-hidden"));
        Assert.Equal("refresh", icon.Value.Trim());
        Assert.Equal("refresh", refresh.Value.Trim());
        Assert.Contains("'.system-startup-refresh'", app);
        Assert.Contains("t('refresh')", app);
        Assert.Contains("setAttribute('data-tooltip', label)", app);
        Assert.Contains("setAttribute('aria-label', label)", app);
        Assert.Contains(".system-icon-action::after", polish);
        Assert.Contains(".system-icon-action:hover::after", polish);
        Assert.Contains(".system-icon-action:focus-visible::after", polish);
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
