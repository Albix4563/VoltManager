"""Optional Chromium audit, loopback only. Requires Python Playwright, not by the app."""

import argparse
from contextlib import contextmanager
import functools
from http.server import SimpleHTTPRequestHandler, ThreadingHTTPServer
import json
from pathlib import Path
import re
from threading import Thread

from playwright.sync_api import sync_playwright


ROOT = Path(__file__).resolve().parents[2]
SIZES = ((664, 420), (680, 460), (900, 600), (1440, 900), (1920, 1080))
LANGS = ("it", "en", "es", "zh")
PROBES = ("overview", "monitoring", "power-plans", "automations", "settings", "overlays")
# A None detail means the tab renders its own panel. Otherwise visit every index entry.
ROUTES = {
    "overview": {},
    "monitoring": {"hardware": (), "processes": (), "battery": ()},
    "power-plans": {
        "active": (), "source": ("screen", "battery"), "keep-awake": (),
        "advanced": ("cpu", "devices", "cleanup"),
    },
    "automations": {
        "rules": (), "profiles": (), "gaming": ("detection", "rules"), "scheduled": (),
    },
    "settings": {
        "general": ("window", "interface", "shortcuts"), "appearance": (),
        "maintenance": ("backup", "auto", "diagnostics"), "updates": ("current", "history", "info"),
    },
}
CONTROL = {
    "overview": "[data-vm-go=monitoring]",
    "monitoring/hardware": "#cpu-pct",
    "monitoring/processes": "#processes-status",
    "monitoring/battery": "#battery-data-status",
    "power-plans/active": "#plan-control [data-plan]",
    "power-plans/source/screen": "#power-timeout-plan-select",
    "power-plans/source/battery": "#pref-low-battery-threshold-home",
    "power-plans/keep-awake": "#keep-awake-panel",
    "power-plans/advanced/cpu": "#adv-processorMax-ac",
    "power-plans/advanced/devices": "#adv-pcieLinkState-ac",
    "power-plans/advanced/cleanup": "#btn-clean-extra-plans",
    "automations/rules": "#master-toggle",
    "automations/profiles": "#btn-app-profile-add",
    "automations/gaming/detection": "#toggle-heavy-windows",
    "automations/gaming/rules": "#heavy-rules",
    "automations/scheduled": "#scheduled-power-action",
    "settings/general/window": "#toggle-autostart",
    "settings/general/interface": "#btn-show-welcome",
    "settings/general/shortcuts": "#vm-settings-shortcuts input",
    "settings/appearance": "#font-select",
    "settings/maintenance/backup": "button",
    "settings/maintenance/auto": "#vm-auto-update-preferences",
    "settings/maintenance/diagnostics": "button",
    "settings/updates/current": "#btn-check-updates",
    "settings/updates/history": "#vm-changelog-summary",
    "settings/updates/info": "#vm-settings-info",
}


class LocalHandler(SimpleHTTPRequestHandler):
    def log_message(self, *_):
        pass


@contextmanager
def local_server():
    handler = functools.partial(LocalHandler, directory=ROOT)
    with ThreadingHTTPServer(("127.0.0.1", 0), handler) as server:
        server.daemon_threads = True
        thread = Thread(target=server.serve_forever, daemon=True)
        thread.start()
        try:
            yield f"http://127.0.0.1:{server.server_port}"
        finally:
            server.shutdown()
            thread.join()


def palettes():
    text = (ROOT / "src/Shared/AppThemeColorPalette.cs").read_text(encoding="utf-8")
    result = {
        theme: dict(re.findall(r'(\w+): "(#[A-F0-9]{6})"', block))
        for theme, block in re.findall(r'"(blue|black|white)",(.*?)isLight:', text, re.S)
    }
    assert set(result) == {"blue", "black", "white"} and all(result.values())
    return result


def launch(playwright, executable, scale):
    options = {"args": ["--no-sandbox", f"--force-device-scale-factor={scale}"]}
    if executable:
        options["executable_path"] = executable
    return playwright.chromium.launch(**options)


def page_for(browser, origin, **kwargs):
    page = browser.new_page(reduced_motion="reduce", **kwargs)
    errors = []
    page.on("pageerror", lambda error: errors.append(str(error)))
    # Never fetch from a service or forward any native bridge command.
    page.route("**/*", lambda route: route.continue_() if route.request.url.startswith(origin + "/") else route.abort())
    return page, errors


def probes(playwright, origin, catalog, executable):
    count = 0
    for scale in (1, 1.25, 1.5):
        with launch(playwright, executable, scale) as browser:
            for theme, palette in catalog.items():
                for probe in PROBES:
                    page, errors = page_for(browser, origin, no_viewport=True)
                    try:
                        theme_state = json.dumps({"themeColor": theme, "palette": palette})
                        page.add_init_script(f"window.__voltThemeState={theme_state};")
                        page.goto(f"{origin}/tests/web/{probe}-page-probe.html?theme={theme}")
                        page.wait_for_function(
                            "()=>/^(PASS|FAIL)/.test(document.querySelector('#result').textContent)",
                            timeout=30000,
                        )
                        result = page.locator("#result").text_content()
                        assert result.startswith("PASS") and not errors, (scale, theme, probe, result, errors)
                        count += 1
                    finally:
                        page.close()
    print(f"PASS {count} probe (6 sonde × 3 temi × 3 scale Chromium)", flush=True)


MEASURE = """([route,panel,control]) => {
  const view=document.getElementById('view-'+route), active=document.querySelector(panel);
  const main=document.querySelector('#main-content'), h=view.querySelector('h2.vm-view-title');
  const box=node=>node.getBoundingClientRect();
  const shown=node=>node && node.checkVisibility() && box(node).width>0;
  const target=active?.querySelector(control);
  const nodes=[document.documentElement,main,view,active,...active.querySelectorAll('.vm-row-panel,[role=tab],button,select')];
  const overflow=nodes.filter(node=>shown(node)&&node.clientWidth&&node.scrollWidth>node.clientWidth+1).map(node=>node.id||node.className);
  return {visible:shown(active)&&shown(h)&&h.textContent.trim().length>0,
    control:shown(target), width:box(view).width, y:box(h).top, overflow};
}"""


def activate(page, selector, require_selection):
    locator = page.locator(selector).first
    locator.focus()
    locator.press("Enter")
    if require_selection:
        assert locator.get_attribute("aria-selected") == "true", selector
    assert locator.evaluate("(e)=>document.activeElement===e && e.matches(':focus-visible')"), selector


def matrix(playwright, origin, catalog, executable):
    count = 0
    with launch(playwright, executable, 1) as browser:
        for language in LANGS:
            page, errors = page_for(browser, origin, viewport={"width": 900, "height": 600})
            try:
                page.goto(f"{origin}/src/VoltManager/wwwroot/index.html")
                page.wait_for_function("()=>window.__voltUiReorganizationLoaded && !window.Host.available")
                page.evaluate("""() => {
                  const script=document.createElement('script'); script.type='module';
                  script.src='/tests/web/overlays-page-fixture.mjs'; document.head.append(script);
                }""")
                page.wait_for_function("()=>!!window.overlaysFixture")
                page.evaluate("""async locale=>{
                  await I18n.onHostLanguageChanged({language:locale});
                  await import('/tests/web/settings-shortcut-fixture.mjs');
                  const f=overlaysFixture;
                  const guid='synthetic-guid';
                  Object.assign(f.data,{
                    listPowerPlans:[{guid,name:'Synthetic plan',isActive:true}],
                    getPlanTimeouts:{planGuid:guid,displayTimeoutAc:300,displayTimeoutDc:180,sleepTimeoutAc:600,sleepTimeoutDc:300},
                    getPlanParameters:{planGuid:guid,processorMinAc:5,processorMinDc:10,processorMaxAc:75,processorMaxDc:50,pcieLinkStateAc:1,pcieLinkStateDc:2},
                    getKeepAwakeState:{enabled:true,applied:true,autoDisableOnBattery:true,maxMinutes:60,remainingSeconds:1800},
                  });
                  document.dispatchEvent(new CustomEvent('systeminfoloaded',{detail:{hasBattery:true}}));
                  await document.fonts.ready;
                }""", language)
                assert page.locator("html").get_attribute("lang") == language
                for theme, palette in catalog.items():
                    assert page.evaluate("([key,p])=>VoltTheme.apply(key,p)", [theme, palette]) == theme
                    for width, height in SIZES:
                        page.set_viewport_size({"width": width, "height": height})
                        for route, tabs in ROUTES.items():
                            activate(page, f'#nav-list [data-view="{route}"]', False)
                            for tab, details in (tabs or {None: ()}).items():
                                if tab:
                                    activate(page, f"#vm-tab-{route}-{tab}", True)
                                for detail in details or (None,):
                                    if detail:
                                        activate(page, f"#vm-detail-tab-{tab}-{detail}", True)
                                    path = "/".join(filter(None, (route, tab, detail)))
                                    panel = f"#vm-detail-panel-{tab}-{detail}" if detail else f"#vm-panel-{route}-{tab}" if tab else f"#view-{route}"
                                    if path == "power-plans/advanced/cpu":
                                        page.locator("#adv-plan-select").wait_for(state="attached")
                                        # Explicit host event populates ready-state geometry. The missing-event
                                        # warm-cache failure is documented and reproduced separately.
                                        page.evaluate("()=>overlaysFixture.emit('activePlanChanged',{})")
                                    page.locator(f"{panel} {CONTROL[path]}").first.wait_for(state="visible", timeout=2500)
                                    page.locator("#main-content").evaluate("e=>e.scrollTop=0")
                                    values = page.evaluate(MEASURE, [route, panel, CONTROL[path]])
                                    assert values["visible"] and values["control"] and not values["overflow"], (language, theme, width, path, values)
                                    if width == 1920:
                                        assert values["width"] >= 0.9 * width, (path, values)
                                    assert 74 <= values["y"] <= 82, (path, values)
                                    count += 1
                assert not errors, (language, errors)
                writes = page.evaluate("""()=>overlaysFixture.calls.map(c=>c.method)
                  .filter(name=>/^(set|restore|associate|delete|execute|download|skip|snooze|openExternal|schedule|cancel|save|exit)/.test(name))""")
                assert not writes, (language, writes)
            finally:
                page.close()
    print(f"PASS {count} pannelli (3 temi × 4 lingue × 5 finestre)", flush=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--chromium", help="Path to installed Chromium/Edge; otherwise use Playwright Chromium.")
    parser.add_argument("--mode", choices=("all", "probes", "matrix"), default="all")
    args = parser.parse_args()
    with local_server() as origin, sync_playwright() as playwright:
        catalog = palettes()
        if args.mode in ("all", "probes"):
            probes(playwright, origin, catalog, args.chromium)
        if args.mode in ("all", "matrix"):
            matrix(playwright, origin, catalog, args.chromium)


if __name__ == "__main__":
    main()
