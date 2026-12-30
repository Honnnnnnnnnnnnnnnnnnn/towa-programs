#!/usr/bin/env python3
"""Playwright E2E + security + logic verification suite for PoE2 Craft Advisor v2.0.0.

Usage:
  1. Start the local bridge server:
     dotnet run --project poe2-craft-advisor/tests/Tests.csproj -p:UseAppHost=false -- --serve-ui 18766
  2. Run this script (in another terminal):
     python3 poe2-craft-advisor/tests/e2e_v2_test.py \
       --base-url http://127.0.0.1:18766 \
       --out-dir ./e2e-screenshots

Environment variable fallbacks: E2E_BASE_URL, E2E_OUT_DIR.
"""

import argparse
import json
import os
import sys
import time
import urllib.request
import urllib.error
from playwright.sync_api import sync_playwright

BASE_URL = os.environ.get("E2E_BASE_URL", "http://127.0.0.1:18766").rstrip("/")
OUT_DIR = os.environ.get("E2E_OUT_DIR", "./e2e-screenshots")


def _load_expected_version():
    manifest_path = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "version.json")
    try:
        with open(manifest_path, "r", encoding="utf-8") as f:
            ver = str(json.load(f).get("version", "")).strip()
            if ver:
                return ver
    except Exception:
        pass
    return "2.0.1"


EXPECTED_VERSION = _load_expected_version()

RESULTS = []
CONSOLE_ERRORS = []
PAGE_ERRORS = []
REQUEST_FAILED = []


def check(name, cond, detail=""):
    status = "PASS" if cond else "FAIL"
    RESULTS.append((status, name, detail))
    print(f"{status}: {name}" + (f" — {detail}" if detail else ""))


def wait_for_server(timeout=25.0):
    deadline = time.time() + timeout
    while time.time() < deadline:
        try:
            with urllib.request.urlopen(BASE_URL + "/", timeout=2) as resp:
                if resp.status == 200:
                    return True
        except Exception:
            time.sleep(0.3)
    return False


def post_bridge(payload):
    data = json.dumps(payload).encode("utf-8")
    req = urllib.request.Request(
        BASE_URL + "/api/bridge",
        data=data,
        headers={"Content-Type": "application/json"},
        method="POST",
    )
    with urllib.request.urlopen(req, timeout=15) as resp:
        return resp.status, json.loads(resp.read().decode("utf-8"))


def get_raw(path):
    try:
        with urllib.request.urlopen(BASE_URL + path, timeout=5) as resp:
            return resp.status, resp.read(), dict(resp.headers)
    except urllib.error.HTTPError as e:
        return e.code, e.read(), dict(e.headers)


def box_inside_viewport(box, vw, vh):
    if not box:
        return False
    return (
        box["x"] >= -0.5
        and box["y"] >= -0.5
        and box["x"] + box["width"] <= vw + 0.5
        and box["y"] + box["height"] <= vh + 0.5
    )


def boxes_overlap(a, b):
    if not a or not b:
        return False
    return not (
        a["x"] + a["width"] <= b["x"] + 0.5
        or a["x"] >= b["x"] + b["width"] - 0.5
        or a["y"] + a["height"] <= b["y"] + 0.5
        or a["y"] >= b["y"] + b["height"] - 0.5
    )


def check_all_4_tabs_visible(page, label):
    bar_box = page.locator(".tabs-bar").bounding_box()
    tab_ids = ["tab-btn-roadmap", "tab-btn-trade", "tab-btn-simulation", "tab-btn-report"]
    issues = []
    vw = page.viewport_size["width"]
    vh = page.viewport_size["height"]
    for tid in tab_ids:
        loc = page.locator(f"#{tid}")
        tb = loc.bounding_box()
        if not tb or tb["width"] < 30 or tb["height"] < 15:
            issues.append(f"{tid}: tiny/hidden {tb}")
            continue
        if not box_inside_viewport(tb, vw, vh):
            issues.append(f"{tid}: outside viewport {tb}")
        if bar_box and tb["x"] + tb["width"] > bar_box["x"] + bar_box["width"] + 1:
            issues.append(f"{tid}: clipped right {tb} vs bar {bar_box}")
        # Verify element at tab center is actually the tab (or its child), not covered by #tab-meta
        cx = tb["x"] + tb["width"] / 2
        cy = tb["y"] + tb["height"] / 2
        hit_ok = page.evaluate("""([x, y, id]) => {
            const el = document.elementFromPoint(x, y);
            const btn = document.getElementById(id);
            return Boolean(el && btn && (el === btn || btn.contains(el)));
        }""", [cx, cy, tid])
        if not hit_ok:
            issues.append(f"{tid}: center ({cx:.1f},{cy:.1f}) covered/not clickable")
    check(f"High #1 [{label}]: All 4 tabs visible & clickable inside .tabs-bar", len(issues) == 0, "; ".join(issues))


def main():
    global BASE_URL, OUT_DIR
    parser = argparse.ArgumentParser(description="PoE2 Craft Advisor v2.0.0 Playwright E2E suite")
    parser.add_argument("--base-url", default=BASE_URL, help="Bridge server URL (default: %(default)s)")
    parser.add_argument("--out-dir", default=OUT_DIR, help="Screenshot output directory (default: %(default)s)")
    args = parser.parse_args()
    BASE_URL = args.base_url.rstrip("/")
    OUT_DIR = args.out_dir
    os.makedirs(OUT_DIR, exist_ok=True)

    if not wait_for_server():
        print(f"FATAL: bridge server at {BASE_URL} did not start in time")
        sys.exit(2)

    print("=== HTTP / Static / Security Probes (Read-only on item state) ===")
    st, body, hdrs = get_raw("/")
    check("HTTP GET / returns 200 with nosniff", st == 200 and hdrs.get("X-Content-Type-Options") == "nosniff", f"status={st}")
    check("CSP meta tag present in index.html", b"Content-Security-Policy" in body and b"default-src 'self'" in body)
    check("Inline SVG favicon present in index.html (Low #16)", b'rel="icon"' in body and b"data:image/svg+xml" in body)
    st_bad_icon, _, _ = get_raw("/icons/..%2findex.html.png")
    check("Icon traversal rejected (400/404)", st_bad_icon in (400, 404), f"status={st_bad_icon}")
    st_bad_icon2, _, _ = get_raw("/icons/INVALID_ID.png")
    check("Icon regex rejects uppercase/underscore (400)", st_bad_icon2 == 400, f"status={st_bad_icon2}")
    st_miss_icon, _, _ = get_raw("/icons/does-not-exist.png")
    check("Unknown icon returns 404", st_miss_icon == 404, f"status={st_miss_icon}")
    st_get_api, _, _ = get_raw("/api/bridge")
    check("GET /api/bridge returns 405", st_get_api == 405, f"status={st_get_api}")

    # Monotonic stateVersion check (Medium #8)
    _, r1 = post_bridge({"type": "init"})
    _, r2 = post_bridge({"type": "setMode", "mode": "CostFirst"})
    _, r3 = post_bridge({"type": "setMode", "mode": "MaxChance"})
    v1 = next(m["state"]["meta"]["stateVersion"] for m in r1["messages"] if m["type"] == "state")
    v2 = next(m["state"]["meta"]["stateVersion"] for m in r2["messages"] if m["type"] == "state")
    v3 = next(m["state"]["meta"]["stateVersion"] for m in r3["messages"] if m["type"] == "state")
    check("Medium #8: meta.stateVersion strictly monotonic", v1 < v2 < v3, f"v={v1} -> {v2} -> {v3}")

    # All 56 icons valid PNG + 47 unique price keys
    init_state = next(m["state"] for m in r3["messages"] if m["type"] == "state")
    mats = init_state["materials"]
    icon_ids = [k for k, v in mats.items() if v["hasIcon"]]
    bad_pngs = []
    for iid in icon_ids:
        ist, ibody, _ = get_raw(f"/icons/{iid}.png")
        if ist != 200 or len(ibody) < 100 or ibody[:4] != b"\x89PNG":
            bad_pngs.append((iid, ist, len(ibody)))
    check("All 56 MaterialCatalog PNG icons served & valid", len(icon_ids) == 56 and len(bad_pngs) == 0, f"count={len(icon_ids)}, bad={bad_pngs}")
    check("omen-homogenising present with hasIcon=false", "omen-homogenising" in mats and mats["omen-homogenising"]["hasIcon"] is False)
    all_keys = [it["key"] for g in init_state["prices"]["groups"] for it in g["items"]]
    check("Price groups have 47 unique keys", len(all_keys) == 47 and len(set(all_keys)) == 47, f"len={len(all_keys)}")

    # === Playwright E2E (starts on pristine empty item state!) ===
    print("\n=== Playwright E2E ===")
    sword_tc = """物品類別: 雙手劍
稀有度: 稀有
破曉 巨劍
Reaver Sword
--------
物理傷害: 120-200
每秒攻擊次數: 1.35
--------
需求: 等級 65, 110 力量, 60 敏捷
--------
物品等級: 82
--------
{ 固有 Modifier }
+22 力量
--------
{ 前綴 Modifier (階級: 4) }
+218 命中值
{ 後綴 Modifier (階級: 3) }
+30% 火焰抗性
{ 褻瀆 後綴 Modifier (階級: 2) }
+25 力量"""

    with sync_playwright() as p:
        exe = "/usr/bin/google-chrome" if os.path.exists("/usr/bin/google-chrome") else None
        browser = p.chromium.launch(executable_path=exe, headless=True)
        context = browser.new_context(viewport={"width": 1600, "height": 960})
        page = context.new_page()

        page.on("console", lambda msg: CONSOLE_ERRORS.append(msg.text) if msg.type == "error" else None)
        page.on("pageerror", lambda err: PAGE_ERRORS.append(str(err)))
        page.on("requestfailed", lambda req: REQUEST_FAILED.append(f"{req.url}: {req.failure}"))

        # 1. Welcome empty state (Low #15)
        page.goto(BASE_URL + "/", wait_until="networkidle")
        page.wait_for_selector(".welcome-card", timeout=5000)
        check("Low #15: Initial unconfigured state displays .welcome-card", page.locator(".welcome-card").is_visible())
        check(f"E2E 1: Version tag shows v{EXPECTED_VERSION}", EXPECTED_VERSION in page.locator("#ver-tag").inner_text())
        check_all_4_tabs_visible(page, "welcome 1600x960")
        page.screenshot(path=os.path.join(OUT_DIR, "v2_e2e_welcome.png"))

        # 2. Paste TC 2H Sword
        page.click("#btn-paste-modal")
        page.wait_for_selector("#modal-paste-text")
        page.fill("#modal-paste-text", sword_tc)
        page.click("#m-btn-text-parse")
        page.wait_for_selector(".poe-item.rarity-rare")
        page.wait_for_timeout(200)
        item_text = page.locator("#item-card-content").inner_text()
        check("E2E 2: Parsed TC sword rarity/name/ilvl", "破曉 巨劍" in item_text and "82" in item_text and "稀有" in item_text)
        check("E2E 2: Implicit mod shown & '唔計 6 詞'", "[固有]" in item_text and "唔計 6 詞" in item_text)
        check("E2E 2: Desecrated mod badge shown", page.locator(".mod-slot.desecrated").count() == 1)
        check("E2E 2: Open slots = 2P + 1S", page.locator('.mod-slot.empty[data-add-side="Prefix"]').count() == 2 and page.locator('.mod-slot.empty[data-add-side="Suffix"]').count() == 1)

        # 3. Search & select % 物理傷害 (Any Tier -> T2+)
        page.fill("#affix-search", "物理傷害")
        page.wait_for_timeout(150)
        phys_row = page.locator('.t-row[data-toggle-target="fam:LocalPhysicalDamagePercent"]')
        phys_row.click()
        page.wait_for_selector('.sel-chip select[data-target-tier="fam:LocalPhysicalDamagePercent"]')
        any_tier_rec_prob = page.locator(".r-card.active .r-prob").first.inner_text()
        any_tier_rec_name = page.locator(".r-card.active .r-name").first.inner_text()
        check("Low #17: exalt-homogenising route card shows omen-homogenising SVG badge",
              page.locator('.r-card[data-select-route="exalt-homogenising"] [data-material-id="omen-homogenising"] svg').count() == 1)

        page.select_option('.sel-chip select[data-target-tier="fam:LocalPhysicalDamagePercent"]', "2")
        page.wait_for_timeout(250)
        t2_rec_prob = page.locator(".r-card.active .r-prob").first.inner_text()
        t2_rec_name = page.locator(".r-card.active .r-name").first.inner_text()
        check("E2E 3: T2+ changes MaxChance prob/recommendation", t2_rec_prob != any_tier_rec_prob,
              f"any=({any_tier_rec_name} {any_tier_rec_prob.replace(chr(10),' ')}) -> t2=({t2_rec_name} {t2_rec_prob.replace(chr(10),' ')})")

        # Low #9: No duplicate ⚠ ⚠ or ✓ ✓ in banner
        banner_txt = page.locator("#banners-stack").inner_text()
        check("Low #9: ilvl > 64 banner has NO duplicate '⚠ ⚠'", "ilvl 82 > 64" in banner_txt and "⚠ ⚠" not in banner_txt and "⚠⚠" not in banner_txt, banner_txt[:90])

        # Low #13: Step route select has NO isReferenceOnly options (vaal / fracturing)
        step_opt_vals = page.locator("select[data-step-route-select] option").evaluate_all("els => els.map(e => e.value)")
        check("Low #13: Step route dropdown excludes reference-only routes (vaal/fracturing)",
              "vaal" not in step_opt_vals and "fracturing" not in step_opt_vals,
              f"opts={step_opt_vals}")

        # Low #12: Check prob-input width fits 3.57 cleanly without clipping
        prob_inp_info = page.evaluate("""() => {
            const el = document.querySelector('.prob-input');
            if (!el) return null;
            const cs = getComputedStyle(el);
            return { w: el.getBoundingClientRect().width, sw: el.scrollWidth, cw: el.clientWidth, val: el.value, fontSize: cs.fontSize };
        }""")
        check("Low #12: .prob-input fits value cleanly without horizontal clip",
              prob_inp_info is not None and prob_inp_info["sw"] <= prob_inp_info["cw"] + 2 and prob_inp_info["w"] >= 54,
              str(prob_inp_info))

        # 4. Fill real prices in price drawer
        page.click("#btn-drawer")
        page.wait_for_selector("#price-drawer:not([hidden])")
        price_fills = {
            "exalted": "0.05",
            "exalted-greater": "2",
            "exalted-perfect": "80",
            "omen-sinistral": "1.3",
            "omen-dextral": "0.73",
            "chaos": "1",
            "omen-sinistral-erasure": "15",
            "annulment": "7.6",
            "divine": "20",
            "forgemark-crimson-iron": "0.1",
            "forgemark-sanguine-iron": "10",
            "forgemark-sovereign-iron": "120",
            "forgemark-raw-bloodstone": "8",
            "bone-jawbone": "3",
            "bone-ancient-jawbone": "60",
            "bone-cranium": "4",
            "omen-necromancy": "5",
            "omen-echoes": "25",
            "essence": "2",
            "essence-perfect": "50",
        }
        for k, v in price_fills.items():
            inp = page.locator(f'input.pd-input[data-price-key="{k}"]')
            inp.fill(v)
            inp.blur()
        page.wait_for_timeout(450)

        fg_group = page.locator('details.pd-group[data-group-id="forgemarks"]')
        fg_group.scroll_into_view_if_needed()
        # Scroll drawer body to bottom so Raw Bloodstone row is fully visible
        page.evaluate("document.getElementById('pd-body').scrollTop = document.getElementById('pd-body').scrollHeight")
        page.wait_for_timeout(200)
        broken_drawer_imgs = page.evaluate("""() => {
            const imgs = [...document.querySelectorAll('#price-drawer img')];
            return imgs.filter(i => !i.complete || i.naturalWidth === 0).map(i => i.src);
        }""")
        check("E2E 9: All price drawer PNG icons loaded cleanly", len(broken_drawer_imgs) == 0, f"broken={broken_drawer_imgs}")
        page.evaluate("document.querySelectorAll('.toast').forEach(t => t.remove())")
        page.screenshot(path=os.path.join(OUT_DIR, "v2_e2e_prices_drawer.png"))

        page.click("#btn-drawer-close")
        page.wait_for_timeout(250)

        # Low #14: KPI sub-label says 未填 Divine 匯率 (not 未查/未填材料價) when total > 0 and divineInChaos empty
        kpi_sub = page.locator(".kpi-strip .kpi-card").nth(1).locator(".kpi-sub").inner_text()
        check("Low #14: KPI sub-label says '未填 Divine 匯率' when total > 0", "未填 Divine 匯率" in kpi_sub, f"sub='{kpi_sub}'")

        # MaxChance red alert check + Low #12 button text not clipped
        active_alert = page.locator(".r-card.active.expensive-alert")
        max_rec_name = page.locator(".r-card.active .r-name").first.inner_text()
        alert_btn_info = page.evaluate("""() => {
            const btn = document.querySelector('.r-card.active.expensive-alert [data-switch-alt-route]');
            if (!btn) return null;
            const parent = btn.closest('.r-note');
            const br = btn.getBoundingClientRect();
            const pr = parent ? parent.getBoundingClientRect() : null;
            return { text: btn.innerText, btnW: br.width, btnSW: btn.scrollWidth, btnCW: btn.clientWidth, fitsParent: pr ? br.right <= pr.right + 1 : true };
        }""")
        check("E2E 4: MaxChance keeps highest-chance route with red cost alert",
              active_alert.count() == 1 and alert_btn_info is not None,
              f"rec={max_rec_name}")
        check("Low #12: Red alert switch button does not clip text",
              alert_btn_info is not None and alert_btn_info["btnSW"] <= alert_btn_info["btnCW"] + 2 and alert_btn_info["fitsParent"],
              str(alert_btn_info))

        # High #1: All 4 tabs visible at 1600x960 on sword roadmap
        check_all_4_tabs_visible(page, "sword 1600x960")
        page.evaluate("document.querySelectorAll('.toast').forEach(t => t.remove())")
        page.screenshot(path=os.path.join(OUT_DIR, "v2_e2e_main.png"))

        # CostFirst switch
        page.click("#btn-mode-cost")
        page.wait_for_timeout(250)
        cf_rec_name = page.locator(".r-card.active .r-name").first.inner_text()
        check("E2E 4: CostFirst switches away from expensive route", cf_rec_name != max_rec_name, f"{max_rec_name} -> {cf_rec_name}")
        page.click("#btn-mode-max")
        page.wait_for_timeout(200)

        # 5. Select candidate route
        before_total = page.locator(".kpi-strip .kpi-card").nth(1).locator(".kpi-value").inner_text()
        before_step0 = page.locator(".step-card .step-name").first.inner_text()
        page.locator('.r-card:not(.active)').first.click()
        page.wait_for_timeout(250)
        after_total = page.locator(".kpi-strip .kpi-card").nth(1).locator(".kpi-value").inner_text()
        after_step0 = page.locator(".step-card .step-name").first.inner_text()
        check("E2E 5: Clicking candidate route updates flowchart & cost", after_step0 != before_step0 or after_total != before_total, f"{before_total} -> {after_total}")

        # 6. Expand failure branch
        page.locator(".step-card .fail-toggle").first.click()
        page.wait_for_selector(".fail-drawer")
        broken_fail_imgs = page.evaluate("""() => [...document.querySelectorAll('.fail-drawer img')].filter(i => !i.complete || i.naturalWidth === 0).map(i => i.src)""")
        check("E2E 6: Failure branch expands with valid icons", page.locator(".fail-drawer .fail-opt").count() >= 2 and len(broken_fail_imgs) == 0)

        # 7. Hover Forgemark tooltip + omen-homogenising tooltip
        fm_icon = page.locator('[data-material-id="forgemark-sanguine-iron"]').first
        fm_icon.scroll_into_view_if_needed()
        fm_icon.hover()
        page.wait_for_selector("#material-tooltip:not([hidden])")
        tt_box = page.locator("#material-tooltip").bounding_box()
        icon_box = fm_icon.bounding_box()
        check("E2E 7: Forgemark tooltip inside viewport & non-overlapping",
              box_inside_viewport(tt_box, 1600, 960) and not boxes_overlap(tt_box, icon_box))
        page.mouse.move(10, 10)
        page.wait_for_timeout(120)

        # 8. Add T5 weak-tier mod -> Quick menu position (High #2!) -> Edit tier labels (Low #11!) -> T2 -> Fracture -> Refuse remove -> Undo & Reset (High #3!)
        page.locator('.mod-slot.empty[data-add-side="Prefix"]').first.click()
        page.wait_for_selector("#m-add-text")
        page.fill("#m-add-text", "增加 90% 物理傷害")
        page.select_option("#m-add-tier", "5")
        page.click("#m-btn-add-submit")
        page.wait_for_timeout(250)
        prob_after_t5 = page.locator('input[data-target-prob="fam:LocalPhysicalDamagePercent"]').input_value()
        check("High #3: After addMod T5, target probPct immediately updates to 0", float(prob_after_t5) == 0.0, f"prob={prob_after_t5}")
        check("E2E 8a: T5 %phys against T2+ marks △ 未達標", "△" in page.locator("#item-card-content").inner_text() and "未達標" in page.locator("#selected-chips").inner_text())

        # High #2: Quick menu anchored next to T5 mod (NOT top-left corner (8,0)!)
        weak_mod_btn = page.locator(".mod-slot.miss-tier").first
        weak_box = weak_mod_btn.bounding_box()
        weak_mod_btn.click()
        page.wait_for_selector("#mod-quick-menu:not([hidden])")
        qm_box = page.locator("#mod-quick-menu").bounding_box()
        check("High #2: Quick menu anchored near T5 mod (top > 100, does not cover topbar/header)",
              qm_box is not None and qm_box["y"] > 100 and box_inside_viewport(qm_box, 1600, 960) and not boxes_overlap(qm_box, weak_box),
              f"qm={qm_box}, mod={weak_box}")
        page.evaluate("document.querySelectorAll('.toast').forEach(t => t.remove())")
        page.screenshot(path=os.path.join(OUT_DIR, "v2_e2e_quickmenu.png"))

        # Low #11: Edit modal tier dropdown uses exact T1/T2/T3 (no '+')
        page.click('[data-qm-action="edit"]')
        page.wait_for_selector("#m-edit-text")
        tier_opt_labels = page.locator("#m-edit-tier option").all_inner_texts()
        check("Low #11: Edit modal tier dropdown uses exact 'T2' (not 'T2+')",
              not any("+" in lbl for lbl in tier_opt_labels) and "T2" in tier_opt_labels,
              f"labels={tier_opt_labels[:5]}")
        page.fill("#m-edit-text", "增加 160% 物理傷害")
        page.select_option("#m-edit-tier", "2")
        page.click("#m-btn-edit-save")
        page.wait_for_timeout(250)
        check("E2E 8b: Editing T5->T2 upgrades target to ✓ 達標", "✓ 達標" in page.locator("#item-card-content").inner_text())

        # Toggle fractured -> refuse remove -> undo -> reset
        page.locator(".mod-slot.hit").first.click()
        page.wait_for_selector("#mod-quick-menu:not([hidden])")
        page.click('[data-qm-action="toggleFractured"]')
        page.wait_for_timeout(200)
        check("E2E 8c: Toggle fractured locks mod", page.locator(".mod-slot.fractured").count() == 1)

        page.locator(".mod-slot.fractured").first.click()
        page.wait_for_selector("#mod-quick-menu:not([hidden])")
        page.click('[data-qm-action="remove"]')
        page.wait_for_timeout(250)
        check("E2E 8d: Removing fractured mod rejected", page.locator(".mod-slot.fractured").count() == 1 and "破裂" in page.locator("#toast-stack").inner_text())

        # Undo un-fractures; Undo edit (back to T5); Undo addMod (back to clean sword!)
        page.click("#btn-undo")
        page.wait_for_timeout(150)
        check("E2E 8e: Undo removes fractured lock", page.locator(".mod-slot.fractured").count() == 0)
        page.click("#btn-undo")  # back to T5
        page.wait_for_timeout(150)
        page.click("#btn-undo")  # back to initial sword without T5
        page.wait_for_timeout(200)
        prob_after_undo = float(page.locator('input[data-target-prob="fam:LocalPhysicalDamagePercent"]').input_value())
        check("High #3: After Undo back to clean sword, probPct restores (> 3%, not 0%)", prob_after_undo > 3.0, f"prob={prob_after_undo}")

        # Add T5 again then Reset!
        page.locator('.mod-slot.empty[data-add-side="Prefix"]').first.click()
        page.wait_for_selector("#m-add-text")
        page.fill("#m-add-text", "增加 90% 物理傷害")
        page.select_option("#m-add-tier", "5")
        page.click("#m-btn-add-submit")
        page.wait_for_timeout(200)
        page.click("#btn-reset")
        page.wait_for_timeout(250)
        prob_after_reset = float(page.locator('input[data-target-prob="fam:LocalPhysicalDamagePercent"]').input_value())
        check("High #3: After Reset, target probPct restores (> 3%, not 0%)", prob_after_reset > 3.0, f"prob={prob_after_reset}")
        check("E2E 8f: Reset restores 2P+1S open slots",
              page.locator('.mod-slot.empty[data-add-side="Prefix"]').count() == 2
              and page.locator('.mod-slot.empty[data-add-side="Suffix"]').count() == 1)

        # 9. Tabs: Trade, Simulation (update active route material exalted-perfect 80 -> 160!), Report
        page.click("#tab-btn-trade")
        page.wait_for_selector("#tab-panel-trade:not([hidden])")
        check("E2E 9: Trade tab renders cleanly", "成品市場" in page.locator("#tab-panel-trade").inner_text())

        page.click("#tab-btn-simulation")
        page.wait_for_selector("#tab-panel-simulation:not([hidden])")
        page.click("#btn-run-sim")
        page.wait_for_selector(".sim-kpis")
        sim_txt1 = page.locator(".sim-kpis").inner_text()
        check("E2E 9: Simulation computes median/mean/p90", "中位數" in sim_txt1 and "平均值" in sim_txt1 and "p90" in sim_txt1, sim_txt1.replace("\n", " | ")[:100])
        check_all_4_tabs_visible(page, "simulation 1600x960")
        page.evaluate("document.querySelectorAll('.toast').forEach(t => t.remove())")
        page.screenshot(path=os.path.join(OUT_DIR, "v2_e2e_simulation.png"))

        # Mutate active route material exalted-perfect 80 -> 160 and re-run simulation!
        page.click("#btn-drawer")
        page.wait_for_selector("#price-drawer:not([hidden])")
        perf_inp = page.locator('input.pd-input[data-price-key="exalted-perfect"]')
        perf_inp.fill("160")
        perf_inp.blur()
        page.wait_for_timeout(300)
        page.click("#btn-drawer-close")
        page.wait_for_timeout(200)
        page.click("#btn-run-sim")
        page.wait_for_selector(".sim-kpis")
        sim_txt2 = page.locator(".sim-kpis").inner_text()
        check("E2E 9: Changing exalted-perfect (80->160) & re-running simulation updates median/mean/p90",
              sim_txt2 != sim_txt1 and "1129" in sim_txt2,
              f"new={sim_txt2.replace(chr(10),' | ')[:100]}")

        page.click("#tab-btn-report")
        page.wait_for_selector("#report-pre")
        check(f"E2E 9: Text report tab populated with v{EXPECTED_VERSION}", f"v{EXPECTED_VERSION}" in page.locator("#report-pre").inner_text())

        # Medium #5: Target 0 Done (Prefix) + Target 1 Remaining (Suffix) -> '填呢步結果' pre-fills Suffix!
        page.click("#tab-btn-roadmap")
        page.click("#btn-paste-modal")
        page.wait_for_selector("#modal-paste-text")
        page.fill("#modal-paste-text", """物品類別: 雙手劍
稀有度: 稀有
破敵之劍
Reaver Sword
--------
物品等級: 82
--------
{ 前綴 Modifier (階級: 2) }
增加 160% 物理傷害
{ 後綴 Modifier (階級: 3) }
+25 力量""")
        page.click("#m-btn-text-parse")
        page.wait_for_timeout(200)
        page.fill("#affix-search", "")
        page.locator('.t-row[data-toggle-target="fam:LocalPhysicalDamagePercent"]').click()
        page.wait_for_timeout(150)
        page.locator('.t-row[data-toggle-target="fam:IncreaseSocketedGemLevel"]').click()
        page.wait_for_timeout(250)
        page.locator('.step-card [data-fill-step="0"]').click()
        page.wait_for_selector("#m-add-side")
        prefilled_side = page.locator("#m-add-side").input_value()
        check("Medium #5: '填呢步結果' on remaining Suffix step pre-fills Suffix (not done Prefix target 0)",
              prefilled_side == "Suffix", f"actual='{prefilled_side}'")
        page.click("#m-btn-cancel")

        # 10. Rare Ruby Jewel at 1280x720 (fam:AreaOfEffect -> Raw Bloodstone, no Hide, 2+2, 4 tabs, toast cap <= 3!)
        page.set_viewport_size({"width": 1280, "height": 720})
        jewel_tc = """物品類別: 珠寶
稀有度: 稀有
赤紅 寶石
Ruby Jewel
--------
物品等級: 82
--------
{ 前綴 Modifier (階級: 1) }
增加 10% 護甲值
{ 後綴 Modifier (階級: 1) }
+12% 火焰抗性"""
        page.click("#btn-paste-modal")
        page.wait_for_selector("#modal-paste-text")
        page.fill("#modal-paste-text", jewel_tc)
        page.click("#m-btn-text-parse")
        page.wait_for_timeout(250)
        page.fill("#affix-search", "")
        page.locator('.t-row[data-toggle-target="fam:AreaOfEffect"]').click()
        page.wait_for_timeout(300)
        page.evaluate("document.getElementById('tab-panel-roadmap').scrollTop = 0")
        page.wait_for_timeout(150)
        j_banner_txt = page.locator("#banners-stack").inner_text()
        j_routes_txt = page.locator(".routes-grid").inner_text()
        toast_count = page.locator("#toast-stack .toast").count()
        check("E2E 10: Jewel 2+2 caps (1P+1S open)",
              page.locator('.mod-slot.empty[data-add-side="Prefix"]').count() == 1
              and page.locator('.mod-slot.empty[data-add-side="Suffix"]').count() == 1)
        check("Low #9: Jewel banner has NO duplicate '✓ ✓'", "Raw Bloodstone" in j_banner_txt and "✓ ✓" not in j_banner_txt and "✓✓" not in j_banner_txt, j_banner_txt[:90])
        check("E2E 10: Jewel fam:AreaOfEffect shows Raw Bloodstone route (no Hide)",
              "Raw Bloodstone" in j_routes_txt and "Scarlet Hide" not in j_routes_txt and "Incurable Hide" not in j_routes_txt)
        check("0010-f1: Jewel ilvl 82 excludes Greater/Perfect Exalted routes",
              "Greater 崇高石" not in j_routes_txt and "Perfect 崇高石" not in j_routes_txt)
        check("Low #19: Toast stack capped at <= 3", toast_count <= 3, f"toast_count={toast_count}")
        check_all_4_tabs_visible(page, "jewel 1280x720")
        page.screenshot(path=os.path.join(OUT_DIR, "v2_e2e_jewel_1280.png"))

        # 11. XSS Injection Test
        xss_item = """物品類別: 雙手劍
稀有度: 稀有
<img src=x onerror="window.__xss=1">
"><script>window.__xss=2</script>
--------
物品等級: 82
--------
{ 前綴 Modifier (階級: 1) }
<img src=x onerror="window.__xss=3"> 增加 150% 物理傷害
{ 後綴 Modifier (階級: 1) }
"><script>window.__xss=4</script> +25 力量"""
        page.click("#btn-paste-modal")
        page.fill("#modal-paste-text", xss_item)
        page.click("#m-btn-text-parse")
        page.wait_for_timeout(300)
        xss_val = page.evaluate("window.__xss")
        card_html = page.locator("#item-card-content").inner_html()
        card_txt = page.locator("#item-card-content").inner_text()
        check("E2E 11: XSS payloads do NOT execute", xss_val is None, f"window.__xss={xss_val}")
        check("E2E 11: XSS rendered as literal text, zero injected <img>/<script>",
              "<img src=x onerror=" in card_txt and "<img" not in card_html.lower() and "<script" not in card_html.lower())

        # 12. Responsive overflow + 4 tabs visible at 1280x720, 1600x960, 1920x1080
        page.click("#btn-paste-modal")
        page.fill("#modal-paste-text", sword_tc)
        page.click("#m-btn-text-parse")
        page.wait_for_timeout(200)
        page.fill("#affix-search", "物理傷害")
        page.locator('.t-row[data-toggle-target="fam:LocalPhysicalDamagePercent"]').click()
        page.wait_for_timeout(200)
        for vw, vh in [(1280, 720), (1600, 960), (1920, 1080)]:
            page.set_viewport_size({"width": vw, "height": vh})
            page.wait_for_timeout(200)
            ok_ov = page.evaluate("""() => ({
                docOk: document.documentElement.scrollWidth <= document.documentElement.clientWidth,
                appOk: document.getElementById('app').scrollWidth <= document.getElementById('app').clientWidth,
                topbarOk: document.querySelector('.topbar').scrollWidth <= document.querySelector('.topbar').clientWidth + 1
            })""")
            check(f"E2E 12: Responsive {vw}x{vh} no horizontal overflow", ok_ov["docOk"] and ok_ov["appOk"] and ok_ov["topbarOk"], str(ok_ov))
            check_all_4_tabs_visible(page, f"sword {vw}x{vh}")

        check("Low #16: Zero console.error (no /favicon.ico 404!)", len(CONSOLE_ERRORS) == 0, str(CONSOLE_ERRORS))
        check("Zero pageerror", len(PAGE_ERRORS) == 0, str(PAGE_ERRORS))
        check("Zero requestfailed", len(REQUEST_FAILED) == 0, str(REQUEST_FAILED))

        browser.close()

    # === Post-E2E Security & Backend Logic Probes ===
    print("\n=== Security & Logic Probes (Post-E2E) ===")
    for bad_url in [
        "javascript:alert(1)",
        "file:///etc/passwd",
        "http://www.pathofexile.com/trade2",
        "http://github.com/",
        "https://www.pathofexile.com.evil.com/",
        "https://github.com@evil.com/",
        "https://evil.com/@github.com/",
        "https://user:pass@github.com/",
        "https://github.com:8443/",
        "https://www.pathofexile.com%2f@evil.com/",
    ]:
        _, ur = post_bridge({"type": "openUrl", "url": bad_url})
        toast = next((m for m in ur["messages"] if m["type"] == "toast"), {})
        check(f"Medium #7 openUrl blocks {bad_url}", toast.get("warn") is True and "阻擋" in toast.get("text", ""), str(toast))

    # Medium #4: Magic ilvl 82 PhysicalDamage T2+
    magic_sword = """物品類別: 雙手劍
稀有度: 魔法
銳利之 巨劍
巨劍
--------
物品等級: 82
--------
{ 前綴 Modifier (階級: 3) }
+150 命中值
{ 後綴 Modifier (階級: 2) }
+25 力量"""
    post_bridge({"type": "parseItem", "text": magic_sword})
    post_bridge({"type": "setPrice", "key": "exalted", "value": 0.05})
    post_bridge({"type": "setPrice", "key": "omen-sinistral", "value": 1.3})
    post_bridge({"type": "setPrice", "key": "essence", "value": 1})
    post_bridge({"type": "setPrice", "key": "regal", "value": 0.05})
    post_bridge({"type": "toggleTarget", "id": "fam:PhysicalDamage", "checked": True})
    _, m_t2_res = post_bridge({"type": "setTargetTier", "id": "fam:PhysicalDamage", "minTier": 2})
    m_t2_st = next(m["state"] for m in m_t2_res["messages"] if m["type"] == "state")
    m_t2_ar = m_t2_st["activeRoutes"]
    m_t2_ess = next((r for r in m_t2_ar["routes"] if r["id"] == "essence-greater"), None) if m_t2_ar else None
    check("Medium #4: Magic T2+ summary matches routes (not '冇可推薦路線') & includes essence-greater ref",
          m_t2_ar is not None
          and "冇可推薦路線" not in m_t2_ar["summary"]
          and m_t2_ess is not None
          and m_t2_ess["isReferenceOnly"] is True
          and m_t2_ess["successPct"] is None,
          f"summary={m_t2_ar['summary'][:80] if m_t2_ar else None}, ess={m_t2_ess is not None}")

    # Low #10: Ring ilvl 75 FireResistance T1 expectedCostChaos == null
    rare_ring = """物品類別: 戒指
稀有度: 稀有
測試 戒指
紅玉戒指
--------
物品等級: 75
--------
{ 前綴 Modifier (階級: 3) }
+60 最大生命
{ 後綴 Modifier (階級: 3) }
+25 力量"""
    post_bridge({"type": "parseItem", "text": rare_ring})
    post_bridge({"type": "toggleTarget", "id": "fam:FireResistance", "checked": True})
    _, ring_t1_res = post_bridge({"type": "setTargetTier", "id": "fam:FireResistance", "minTier": 1})
    ring_st = next(m["state"] for m in ring_t1_res["messages"] if m["type"] == "state")
    ring_step0 = ring_st["plan"]["steps"][0]
    check("Low #10: Ring ilvl 75 T1 unreachable step expectedCostChaos is null",
          ring_step0["expectedCostChaos"] is None,
          f"expectedCostChaos={ring_step0['expectedCostChaos']}, probPct={ring_step0['probPct']}")

    # Summary
    passed = sum(1 for s, _, _ in RESULTS if s == "PASS")
    failed = sum(1 for s, _, _ in RESULTS if s == "FAIL")
    print(f"\n=== E2E SUMMARY: {passed} passed, {failed} failed ===")
    if failed > 0:
        print("Failed items:")
        for s, n, d in RESULTS:
            if s == "FAIL":
                print(f"  - {n}: {d}")
    sys.exit(1 if failed > 0 else 0)


if __name__ == "__main__":
    main()
