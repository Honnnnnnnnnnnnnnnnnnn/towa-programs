/* PoE2 做裝顧問 v2.0.1 — 離線 Vanilla JS 前端 (嚴格遵循 bridge_contract.md) */
(() => {
  "use strict";

  const ICON_ID_RE = /^[a-z0-9-]+$/;
  const ALLOWED_URL_HOSTS = new Set([
    "www.pathofexile.com",
    "pathofexile.com",
    "github.com",
    "developer.microsoft.com"
  ]);

  const isWebView2 = Boolean(
    window.chrome &&
    window.chrome.webview &&
    typeof window.chrome.webview.postMessage === "function"
  );

  // ======================== APPLICATION STATE ========================
  let appState = null;
  let hasInitialized = false;
  let reqSeq = 0;
  let lastAppliedReqSeq = 0;
  let latestStateVersion = null;
  let hoveredMaterialEl = null;
  let priceTimers = new Map();
  let lastSentPrices = new Map();

  const ui = {
    activeTab: "roadmap",
    affixSearch: "",
    affixFilter: "all", // all | selected | Prefix | Suffix
    expandedFailSteps: new Set(),
    lossesExpanded: false,
    drawerOpen: false,
    drawerCollapsedGroups: new Set(),
    manualOpen: false,
    pendingClip: null,
    quickMenuModIndex: null,
    activeModal: null, // "paste" | "settings" | "addMod" | "editMod" | "replaceMod" | "update" | null
    modalPayload: null
  };

  // ======================== DOM SHORTCUTS ========================
  const $ = (id) => document.getElementById(id);

  // ======================== SECURITY & FORMATTING HELPERS ========================
  function escapeHtml(val) {
    if (val === null || val === undefined) return "";
    return String(val)
      .replace(/&/g, "&amp;")
      .replace(/</g, "&lt;")
      .replace(/>/g, "&gt;")
      .replace(/"/g, "&quot;")
      .replace(/'/g, "&#39;");
  }

  function isSafeIconId(id) {
    return typeof id === "string" && id.length > 0 && ICON_ID_RE.test(id);
  }

  function isAllowedExternalUrl(rawUrl) {
    if (typeof rawUrl !== "string" || !rawUrl.trim()) return false;
    try {
      const u = new URL(rawUrl);
      if (u.protocol !== "https:") return false;
      if (u.username || u.password) return false;
      if (u.port && u.port !== "443") return false;
      return ALLOWED_URL_HOSTS.has(u.hostname.toLowerCase());
    } catch {
      return false;
    }
  }

  function fmtNum(n, digits = 1) {
    if (n === null || n === undefined || !Number.isFinite(Number(n))) return "—";
    const v = Number(n);
    if (Math.abs(v) >= 100) return v.toFixed(0);
    if (Math.abs(v) >= 10) return v.toFixed(Math.min(digits, 1));
    if (Math.abs(v) >= 1) return v.toFixed(digits === 0 ? 0 : Math.min(digits, 2));
    if (v === 0) return "0";
    return v.toFixed(Math.min(3, Math.max(2, digits))).replace(/\.?0+$/, "");
  }

  function fmtChaos(n) {
    if (n === null || n === undefined || !Number.isFinite(Number(n))) return "未計";
    return `${fmtNum(n, 2)}c`;
  }

  function fmtDivEq(chaosVal) {
    const rate = appState?.prices?.divineInChaos;
    if (chaosVal === null || chaosVal === undefined || !Number.isFinite(Number(chaosVal))) return "";
    if (!rate || !Number.isFinite(Number(rate)) || Number(rate) <= 0) return "";
    const d = Number(chaosVal) / Number(rate);
    return `${fmtNum(d, 2)} div`;
  }

  function fmtPct(n, digits = 1) {
    if (n === null || n === undefined || !Number.isFinite(Number(n))) return "未計";
    const v = Number(n);
    if (v > 0 && v < 0.1) return `${v.toFixed(2)}%`;
    return `${v.toFixed(digits)}%`;
  }

  function fmtTime(isoOrText) {
    if (!isoOrText || typeof isoOrText !== "string") return "";
    const trimmed = isoOrText.trim();
    if (/^\d{1,2}:\d{2}/.test(trimmed)) return trimmed.slice(0, 5);
    const d = new Date(trimmed);
    if (Number.isNaN(d.getTime())) return trimmed;
    const hh = String(d.getHours()).padStart(2, "0");
    const mm = String(d.getMinutes()).padStart(2, "0");
    return `${hh}:${mm}`;
  }

  function rarityToClass(rarity) {
    switch (String(rarity || "").toLowerCase()) {
      case "magic": return "rarity-magic";
      case "rare": return "rarity-rare";
      case "unique": return "rarity-unique";
      default: return "rarity-normal";
    }
  }

  function rarityToTw(rarity) {
    switch (String(rarity || "").toLowerCase()) {
      case "normal": return "白裝";
      case "magic": return "魔法";
      case "rare": return "稀有";
      case "unique": return "傳奇";
      default: return String(rarity || "未知");
    }
  }

  function getBadgePalette(id, category) {
    const key = String(id || "").toLowerCase();
    const cat = String(category || "");
    if (key.startsWith("forgemark-") || cat.includes("Forgemark") || cat.includes("重鑄")) {
      return { bg: "#2b1312", stroke: "#c8a24a", fill: "#c4453d", accent: "#f0c96f", glyph: "FM" };
    }
    if (key.startsWith("bone-") || key === "desecrated" || cat.includes("骸骨") || cat.includes("褻瀆")) {
      return { bg: "#102119", stroke: "#5cd68d", fill: "#2b7a50", accent: "#a8f0c3", glyph: "骨" };
    }
    if (key === "omen-homogenising") {
      return { bg: "#211626", stroke: "#a879c9", fill: "#4a2f5e", accent: "#e8b84b", glyph: "×" };
    }
    if (key.startsWith("omen-") || cat.includes("Omen") || cat.includes("兆象")) {
      return { bg: "#1d1426", stroke: "#a985dc", fill: "#5a3d85", accent: "#dcc4ff", glyph: "兆" };
    }
    if (key.startsWith("essence") || cat.includes("Essence") || cat.includes("精髓")) {
      return { bg: "#112224", stroke: "#8ec5c9", fill: "#316d72", accent: "#c7f0f3", glyph: "精" };
    }
    if (key === "fracturing" || cat.includes("鎖詞")) {
      return { bg: "#261c0f", stroke: "#e3be62", fill: "#8a6620", accent: "#ffe49e", glyph: "鎖" };
    }
    return { bg: "#1c1610", stroke: "#b89545", fill: "#6b5322", accent: "#f0d384", glyph: "幣" };
  }

  function createSvgBadgeMarkup(id, label = "", category = "") {
    const p = getBadgePalette(id, category);
    const shortGlyph = escapeHtml(p.glyph);
    const safeTitle = escapeHtml(label || id || "材料");
    const safeId = String(id || "").toLowerCase();
    let shape = "";
    if (safeId.startsWith("forgemark-")) {
      shape = `<polygon points="10,28 18,12 30,12 36,24 26,33" fill="${p.fill}" stroke="${p.accent}" stroke-width="1.8"/><path d="M18 22 L25 16 L30 23 L22 27 Z" fill="${p.accent}" opacity="0.5"/>`;
    } else if (safeId.startsWith("omen-")) {
      shape = `<path d="M24 7 L39 24 L24 41 L9 24 Z" fill="${p.fill}" stroke="${p.stroke}" stroke-width="1.8"/><circle cx="24" cy="24" r="6" fill="none" stroke="${p.accent}" stroke-width="1.6"/>`;
    } else if (safeId.startsWith("bone-") || safeId === "desecrated") {
      shape = `<rect x="13" y="13" width="22" height="22" rx="4" transform="rotate(45 24 24)" fill="${p.fill}" stroke="${p.stroke}" stroke-width="1.8"/><circle cx="24" cy="22" r="3.5" fill="${p.accent}" opacity="0.85"/>`;
    } else if (safeId.startsWith("essence")) {
      shape = `<polygon points="24,6 37,16 33,36 24,42 15,36 11,16" fill="${p.fill}" stroke="${p.stroke}" stroke-width="1.8"/>`;
    } else {
      shape = `<circle cx="24" cy="24" r="15" fill="${p.fill}" stroke="${p.stroke}" stroke-width="1.8"/><circle cx="24" cy="24" r="9" fill="none" stroke="${p.accent}" stroke-width="1.2" opacity="0.7"/>`;
    }
    return `<svg viewBox="0 0 48 48" xmlns="http://www.w3.org/2000/svg" role="img" aria-label="${safeTitle}">
      <rect x="2" y="2" width="44" height="44" rx="7" fill="${p.bg}" stroke="${p.stroke}" stroke-width="1.6"/>
      ${shape}
      <text x="24" y="42" text-anchor="middle" font-size="9.5" font-weight="700" fill="${p.accent}" font-family="sans-serif">${shortGlyph}</text>
    </svg>`;
  }

  function renderMaterialIcon(id, sizeClass = "sz-md", showHint = false) {
    const safeId = isSafeIconId(id) ? id : "";
    const mat = safeId ? appState?.materials?.[safeId] : null;
    const label = mat?.label || safeId || "材料";
    const category = mat?.category || "";
    const shouldTryPng = Boolean(safeId) && safeId !== "omen-homogenising" && mat?.hasIcon !== false;

    const inner = shouldTryPng
      ? `<img src="/icons/${escapeHtml(safeId)}.png" alt="${escapeHtml(label)}" data-icon-fallback="${escapeHtml(safeId)}" data-icon-cat="${escapeHtml(category)}" loading="lazy" />`
      : createSvgBadgeMarkup(safeId || id, label, category);

    const hintHtml = showHint ? `<span class="hover-hint" aria-hidden="true">?</span>` : "";
    const dataAttr = safeId
      ? ` data-material-id="${escapeHtml(safeId)}" tabindex="0"`
      : "";
    return `<span class="mat-icon-wrap ${sizeClass}"${dataAttr}>${inner}${hintHtml}</span>`;
  }

  function swapBrokenImageToSvg(imgEl) {
    if (!imgEl || !imgEl.parentNode) return;
    const id = imgEl.getAttribute("data-icon-fallback") || "";
    const cat = imgEl.getAttribute("data-icon-cat") || "";
    const label = imgEl.getAttribute("alt") || id;
    const holder = document.createElement("span");
    holder.style.display = "contents";
    holder.innerHTML = createSvgBadgeMarkup(id, label, cat);
    const svg = holder.firstElementChild;
    if (svg) imgEl.replaceWith(svg);
  }

  // ======================== DUAL-MODE TRANSPORT LAYER ========================
  async function send(msg) {
    if (!msg || typeof msg !== "object" || !msg.type) return;
    reqSeq += 1;
    const payload = { ...msg, reqId: `r-${reqSeq}` };

    if (isWebView2) {
      try {
        window.chrome.webview.postMessage(payload);
      } catch (err) {
        showToast(`傳送指令失敗：${err?.message || err}`, true);
      }
      return;
    }

    // Playwright / --serve-ui HTTP bridge mode
    try {
      const res = await fetch("/api/bridge", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify(payload)
      });
      if (!res.ok) {
        const errText = await res.text().catch(() => "");
        showToast(`Bridge 請求失敗 (${res.status})${errText ? `：${errText}` : ""}`, true);
        return;
      }
      const data = await res.json();
      if (data && Array.isArray(data.messages)) {
        handleMessages(data.messages);
      }
    } catch (err) {
      showToast(`無法連線本地測試伺服器：${err?.message || err}`, true);
    }
  }

  function parseReqSeq(reqId) {
    if (typeof reqId !== "string") return null;
    const m = /^r-(\d+)$/.exec(reqId);
    return m ? Number(m[1]) : null;
  }

  function handleMessages(messages) {
    if (!Array.isArray(messages)) return;
    for (const msg of messages) {
      if (!msg || typeof msg !== "object") continue;
      if (msg.type === "state" && msg.state) {
        const ver = msg.state.meta?.stateVersion;
        if (typeof ver === "number" && Number.isFinite(ver)) {
          if (latestStateVersion !== null && ver < latestStateVersion) continue;
          latestStateVersion = ver;
        } else {
          const seq = parseReqSeq(msg.reqId);
          if (seq !== null) {
            if (seq < lastAppliedReqSeq) continue;
            lastAppliedReqSeq = seq;
          }
        }
        appState = msg.state;
        renderAll();
      } else if (msg.type === "toast") {
        showToast(String(msg.text || ""), Boolean(msg.warn));
      } else if (msg.type === "clipboardItemDetected") {
        ui.pendingClip = {
          previewName: String(msg.previewName || "未命名裝備"),
          previewRarity: String(msg.previewRarity || ""),
          previewIlvl: msg.previewIlvl !== undefined && msg.previewIlvl !== null ? Number(msg.previewIlvl) : null,
          rawText: String(msg.rawText || "")
        };
        renderClipboardStrip();
      } else if (msg.type === "hostRepaint") {
        triggerHostRepaint();
      }
    }
  }

  function triggerHostRepaint() {
    hideMaterialTooltip();
    closeQuickMenu();
    document.documentElement.style.backgroundColor = "#0a0909";
    window.requestAnimationFrame(() => {
      document.documentElement.style.backgroundColor = "";
    });
  }

  function initBridge() {
    if (hasInitialized) return;
    hasInitialized = true;

    const sbTransport = $("sb-transport");
    if (sbTransport) {
      sbTransport.textContent = isWebView2 ? "WebView2 本機連線" : "HTTP Bridge 測試模式";
    }

    if (isWebView2) {
      window.chrome.webview.addEventListener("message", (ev) => {
        if (ev && ev.data) {
          handleMessages([ev.data]);
        }
      });
    }

    bindStaticEvents();
    send({ type: "init" });
  }

  // ======================== TOAST NOTIFICATIONS ========================
  function showToast(text, warn = false) {
    const stack = $("toast-stack");
    if (!stack || !text) return;

    while (stack.children.length >= 3) {
      stack.firstElementChild.remove();
    }

    const el = document.createElement("div");
    el.className = warn ? "toast warn" : "toast";
    el.setAttribute("role", warn ? "alert" : "status");
    el.textContent = text;
    el.title = "點擊關閉";
    el.addEventListener("click", () => el.remove());
    stack.appendChild(el);

    const ttl = warn ? 4200 : 2800;
    window.setTimeout(() => {
      if (!el.isConnected) return;
      el.classList.add("fade-out");
      window.setTimeout(() => el.remove(), 260);
    }, ttl);
  }

  // ======================== MASTER RENDER ========================
  function renderAll() {
    if (!appState) return;
    renderTopbar();
    renderClipboardStrip();
    renderStatusBar();
    renderItemCard();
    renderTargetPicker();
    renderTabsMeta();
    renderBanners();
    renderRightPanels();
    renderPricesDrawer();
    if (ui.activeModal === "update") {
      renderUpdateModalBody();
    }
    if (hoveredMaterialEl && hoveredMaterialEl.isConnected) {
      showMaterialTooltip(hoveredMaterialEl);
    } else {
      hideMaterialTooltip();
    }
  }

  // ======================== TOPBAR ========================
  function renderTopbar() {
    const meta = appState.meta || {};
    $("ver-tag").textContent = meta.version ? `v${meta.version}` : "v2.0.1";
    $("lbl-league").textContent = meta.league || "未設定聯盟";

    const baseType = (meta.baseType || "").trim();
    const baseEl = $("lbl-base");
    const baseSep = $("lbl-base-sep");
    if (baseType) {
      baseEl.textContent = baseType;
      baseEl.hidden = false;
      baseSep.hidden = false;
    } else {
      baseEl.textContent = "";
      baseEl.hidden = true;
      baseSep.hidden = true;
    }

    const mode = meta.mode || "MaxChance";
    $("btn-mode-max").classList.toggle("active", mode === "MaxChance");
    $("btn-mode-cost").classList.toggle("active", mode === "CostFirst");

    const priceTime = fmtTime(appState.prices?.fetchedAt);
    $("lbl-price-time").textContent = priceTime || "";

    const totalSlots = (appState.prices?.groups || []).reduce(
      (sum, g) => sum + (Array.isArray(g.items) ? g.items.length : 0),
      0
    );
    $("lbl-price-count").textContent = String(totalSlots || 0);

    const tradeLoading = Boolean(appState.trade?.loading);
    $("trade-spinner").hidden = !tradeLoading;
    $("btn-check-finished").disabled = tradeLoading;

    const clipOn = Boolean(meta.clipboardWatch);
    $("btn-clip-watch").setAttribute("aria-pressed", clipOn ? "true" : "false");
    $("btn-clip-watch").classList.toggle("btn-active-outline", clipOn);
    $("dot-clip-watch").classList.toggle("on", clipOn);

    const upd = meta.update || {};
    const hasUpdate = upd.status === "available" || upd.status === "downloading" || upd.status === "staged";
    $("btn-update").classList.toggle("btn-update-ready", hasUpdate);
    $("update-dot").hidden = !hasUpdate;
    if (upd.status === "staged") {
      $("lbl-update").textContent = "重啟更新";
    } else if (upd.status === "available" && upd.latestVersion) {
      $("lbl-update").textContent = `新版 v${upd.latestVersion}`;
    } else if (upd.status === "downloading") {
      $("lbl-update").textContent = "下載中…";
    } else if (upd.status === "checking") {
      $("lbl-update").textContent = "檢查中…";
    } else {
      $("lbl-update").textContent = "更新";
    }
  }

  function renderClipboardStrip() {
    const strip = $("clip-strip");
    if (!ui.pendingClip || !ui.pendingClip.rawText) {
      strip.hidden = true;
      return;
    }
    const c = ui.pendingClip;
    $("clip-item-name").textContent = c.previewName || "未命名裝備";
    const metaParts = [];
    if (c.previewRarity) metaParts.push(rarityToTw(c.previewRarity));
    if (c.previewIlvl !== null) metaParts.push(`ilvl ${c.previewIlvl}`);
    $("clip-item-meta").textContent = metaParts.join(" · ");

    const hasItem = Boolean(appState?.item?.hasItem);
    const syncBtn = $("btn-clip-sync");
    const parseBtn = $("btn-clip-parse");
    syncBtn.classList.toggle("ghost", !hasItem);
    parseBtn.classList.toggle("ghost", hasItem);

    strip.hidden = false;
  }

  function renderStatusBar() {
    const meta = appState.meta || {};
    const el = $("sb-status");
    const text = meta.statusText || (meta.ready ? "就緒" : "初始化中…");
    el.textContent = `● ${text}`;
    el.classList.toggle("warn", Boolean(meta.statusWarn));
  }

  // ======================== LEFT: ITEM CARD ========================
  function findTargetForMod(mod) {
    if (!mod || !Array.isArray(appState?.targets)) return null;
    if (mod.matchedTargetName) {
      return appState.targets.find((t) => t.name === mod.matchedTargetName) || null;
    }
    return null;
  }

  function renderItemCard() {
    const item = appState.item || {};
    const section = $("item-card-section");
    section.className = `poe-item ${rarityToClass(item.rarity)}`;

    const displayName = item.name || (item.hasItem ? item.base : "手動規劃模式");
    const displayBase = item.hasItem
      ? [item.base, item.itemClass && item.itemClass !== item.base ? item.itemClass : ""].filter(Boolean).join(" · ")
      : [item.itemClass || "未貼上裝備", item.classKey ? `(${item.classKey})` : ""].filter(Boolean).join(" ");

    const reqParts = [];
    if (item.reqStr > 0) reqParts.push(`力量 ${item.reqStr}`);
    if (item.reqDex > 0) reqParts.push(`敏捷 ${item.reqDex}`);
    if (item.reqInt > 0) reqParts.push(`智慧 ${item.reqInt}`);

    const maxP = Math.max(0, Number(item.maxPrefix ?? 3));
    const maxS = Math.max(0, Number(item.maxSuffix ?? 3));
    const openP = Math.max(0, Number(item.openPrefix ?? 0));
    const openS = Math.max(0, Number(item.openSuffix ?? 0));
    const mods = Array.isArray(item.mods) ? item.mods : [];
    const prefixMods = mods.filter((m) => m.side === "Prefix");
    const suffixMods = mods.filter((m) => m.side === "Suffix");

    const htmlParts = [];
    htmlParts.push(`<div class="item-header">
      <div class="item-name">${escapeHtml(displayName || "未命名裝備")}</div>
      <div class="item-base">${escapeHtml(displayBase || "—")}</div>
      ${item.corrupted ? `<div class="item-corrupted">已汙染 CORRUPTED</div>` : ""}
    </div>`);

    htmlParts.push(`<div class="item-body">`);

    // Meta row
    htmlParts.push(`<div class="item-meta-row tabular">
      <span class="rarity-lbl">${escapeHtml(item.rarityTw || rarityToTw(item.rarity))} ${escapeHtml(item.rarity || "")}</span>
      <span class="sep">·</span>
      <span>ilvl <strong>${item.itemLevel !== null && item.itemLevel !== undefined ? escapeHtml(item.itemLevel) : "—"}</strong></span>
      <span class="sep">·</span>
      <span>前綴 <strong>${escapeHtml(item.prefixCount ?? prefixMods.length)}/${escapeHtml(maxP)}</strong></span>
      <span class="sep">·</span>
      <span>後綴 <strong>${escapeHtml(item.suffixCount ?? suffixMods.length)}/${escapeHtml(maxS)}</strong></span>
    </div>`);

    if (reqParts.length > 0) {
      htmlParts.push(`<div class="item-meta-row tabular">需求：<strong>${escapeHtml(reqParts.join(" / "))}</strong></div>`);
    }

    // Implicits
    const implicits = Array.isArray(item.implicitMods) ? item.implicitMods : [];
    if (implicits.length > 0) {
      htmlParts.push(`<div class="poe-divider"><span class="poe-divider-diamond"></span></div>`);
      for (const imp of implicits) {
        htmlParts.push(`<div class="mod-special-line implicit">
          <span>[固有] ${escapeHtml(imp)}</span>
          <span class="tag">唔計 6 詞</span>
        </div>`);
      }
    }

    // Runes / Enchants
    const runes = Array.isArray(item.runeMods) ? item.runeMods : [];
    const enchants = Array.isArray(item.enchantMods) ? item.enchantMods : [];
    if (runes.length > 0 || enchants.length > 0) {
      for (const r of runes) {
        htmlParts.push(`<div class="mod-special-line rune">
          <span>[符文] ${escapeHtml(r)}</span>
          <span class="tag">Rune</span>
        </div>`);
      }
      for (const en of enchants) {
        htmlParts.push(`<div class="mod-special-line enchant">
          <span>[附魔] ${escapeHtml(en)}</span>
          <span class="tag">Enchant</span>
        </div>`);
      }
    }

    // Prefixes
    htmlParts.push(`<div class="poe-divider"><span class="poe-divider-label">前綴 PREFIXES · <b>${escapeHtml(prefixMods.length)}/${escapeHtml(maxP)}</b></span></div>`);
    htmlParts.push(`<div class="slots-group">${renderModSideSlots("Prefix", prefixMods, openP)}</div>`);

    // Suffixes
    htmlParts.push(`<div class="poe-divider"><span class="poe-divider-label">後綴 SUFFIXES · <b>${escapeHtml(suffixMods.length)}/${escapeHtml(maxS)}</b></span></div>`);
    htmlParts.push(`<div class="slots-group">${renderModSideSlots("Suffix", suffixMods, openS)}</div>`);

    // Special legend
    htmlParts.push(`<div class="mod-legend">
      <div class="legend-items">
        <span class="legend-dot"><i style="background:var(--fractured)"></i>破裂金字</span>
        <span class="legend-dot"><i style="background:var(--desecrated)"></i>褻瀆綠字</span>
        <span class="legend-dot"><i style="background:var(--essence)"></i>精髓青標</span>
      </div>
      <span>點詞綴開選單</span>
    </div>`);

    htmlParts.push(`</div>`);

    $("item-card-content").innerHTML = htmlParts.join("");
    $("btn-undo").disabled = !appState.canUndo;

    // Sync manual panel fields if collapsed or not currently focused
    const manualEl = $("manual-panel");
    const activeInManual = manualEl.contains(document.activeElement);
    if (!activeInManual) {
      const rVal = ["Normal", "Magic", "Rare"].includes(item.rarity) ? item.rarity : "Rare";
      $("man-rarity").value = rVal;
      $("man-ilvl").value = item.itemLevel !== null && item.itemLevel !== undefined ? String(item.itemLevel) : "";
      $("man-classkey").value = item.classKey || "";
      $("man-open-p").value = String(openP);
      $("man-open-s").value = String(openS);
      $("man-total").value = String(item.totalMods ?? mods.length);
    }
  }

  function renderModSideSlots(side, sideMods, openCount) {
    const out = [];
    const sideCode = side === "Prefix" ? "P" : "S";
    const sideClass = side === "Prefix" ? "p" : "s";
    const sideLabel = side === "Prefix" ? "前綴" : "後綴";

    for (const m of sideMods) {
      const classes = ["mod-slot"];
      if (m.isFractured) classes.push("fractured");
      else if (m.isDesecrated) classes.push("desecrated");
      else if (m.matchStatus === "hit") classes.push("hit");
      else if (m.matchStatus === "partialTier") classes.push("miss-tier");
      if (m.isEssence) classes.push("essence");
      if (ui.quickMenuModIndex === m.index) classes.push("menu-open");

      const badges = [];
      const tierTxt = m.tier !== null && m.tier !== undefined ? ` · T${m.tier}` : "";
      if (m.isFractured) {
        badges.push(`<span class="mod-badge frac" title="破裂鎖定">🔒 破裂${escapeHtml(tierTxt)}</span>`);
      } else if (m.isDesecrated) {
        badges.push(`<span class="mod-badge desec" title="褻瀆詞綴">褻瀆${escapeHtml(tierTxt)}</span>`);
      } else {
        badges.push(`<span class="mod-badge ${sideClass}">${sideCode}${escapeHtml(tierTxt)}</span>`);
      }
      if (m.isEssence) {
        badges.push(`<span class="mod-badge ess">精髓</span>`);
      }

      let statusHtml = "";
      if (m.matchStatus === "hit") {
        statusHtml = `<span class="mod-status ok">✓ 達標</span>`;
      } else if (m.matchStatus === "partialTier") {
        const tgt = findTargetForMod(m);
        const reqLbl = tgt?.tierLabel || (tgt?.minTier ? `T${tgt.minTier}+` : "目標");
        const curLbl = m.tier !== null && m.tier !== undefined ? `T${m.tier}` : "未知";
        statusHtml = `<span class="mod-status warn">△ ${escapeHtml(curLbl)} &lt; ${escapeHtml(reqLbl)}</span>`;
      }

      const fullTitle = [m.display || m.text, m.family ? `詞族：${m.family}` : "", m.matchedTargetName ? `對應目標：${m.matchedTargetName}` : ""].filter(Boolean).join("｜");

      out.push(`<button type="button" class="${classes.join(" ")}" data-mod-index="${escapeHtml(m.index)}" title="${escapeHtml(fullTitle)}">
        <span class="mod-left">
          <span class="mod-badges">${badges.join("")}</span>
          <span class="mod-text">${escapeHtml(m.text || m.display || "")}</span>
        </span>
        ${statusHtml}
      </button>`);
    }

    for (let i = 0; i < openCount; i++) {
      out.push(`<button type="button" class="mod-slot empty" data-add-side="${side}">
        <span class="plus-sq">+</span>
        <span>點擊新增${sideLabel}詞綴</span>
      </button>`);
    }

    if (sideMods.length === 0 && openCount === 0) {
      out.push(`<div class="manual-hint" style="padding:2px 4px;">此側目前無空位或未設定。</div>`);
    }

    return out.join("");
  }

  // ======================== QUICK ACTION MENU ON EXISTING MOD ========================
  function openQuickMenu(modIndex, anchorEl) {
    const item = appState?.item;
    const mod = (item?.mods || []).find((m) => m.index === modIndex);
    if (!mod) return;

    ui.quickMenuModIndex = modIndex;
    renderItemCard();

    const menu = $("mod-quick-menu");
    const tierPart = mod.tier !== null && mod.tier !== undefined ? ` T${mod.tier}` : "";
    const sideShort = mod.side === "Prefix" ? "P" : "S";
    const fracLabel = mod.isFractured ? "◇ 解除破裂鎖定（Fractured）" : "◆ 標記破裂鎖定（Fractured）";
    const fracDesc = mod.isFractured ? "恢復可重鑄狀態" : "鎖定後不可重鑄";
    const hasOtherFractured = Boolean(item.hasFractured && !mod.isFractured);

    menu.innerHTML = `
      <div class="qm-head">
        <strong title="${escapeHtml(mod.text)}">[${sideShort}${escapeHtml(tierPart)}] ${escapeHtml(mod.text)}</strong>
        <span>ESC</span>
      </div>
      <button type="button" class="qm-item" role="menuitem" data-qm-action="edit" data-mod-index="${escapeHtml(mod.index)}">
        <span>✎ 改數值與 Tier</span>
        <span class="desc">原地更新</span>
      </button>
      <button type="button" class="qm-item" role="menuitem" data-qm-action="replace" data-mod-index="${escapeHtml(mod.index)}">
        <span>↻ 標記重鑄替換（Forgemark）</span>
        <span class="desc">${hasOtherFractured ? "已鎖詞僅可手動" : "選新詞與 Tier"}</span>
      </button>
      <button type="button" class="qm-item amber" role="menuitem" data-qm-action="toggleFractured" data-mod-index="${escapeHtml(mod.index)}">
        <span>${fracLabel}</span>
        <span class="desc">${fracDesc}</span>
      </button>
      <button type="button" class="qm-item danger" role="menuitem" data-qm-action="remove" data-mod-index="${escapeHtml(mod.index)}">
        <span>✕ 標記無效石移除（Annul）</span>
        <span class="desc">釋放${mod.side === "Prefix" ? "前綴" : "後綴"}空位</span>
      </button>
    `;
    menu.hidden = false;
    const freshAnchor = document.querySelector(`[data-mod-index="${CSS.escape(String(modIndex))}"]`) || anchorEl;
    positionFloatingPanel(menu, freshAnchor);
  }

  function closeQuickMenu() {
    if (ui.quickMenuModIndex === null && $("mod-quick-menu").hidden) return;
    ui.quickMenuModIndex = null;
    $("mod-quick-menu").hidden = true;
    document.querySelectorAll(".mod-slot.menu-open").forEach((el) => el.classList.remove("menu-open"));
  }

  function positionFloatingPanel(panel, anchorEl) {
    const rect = anchorEl.getBoundingClientRect();
    const pRect = panel.getBoundingClientRect();
    const vw = window.innerWidth;
    const vh = window.innerHeight;
    const pad = 12;

    let left = rect.right + 8;
    let top = rect.top;

    if (left + pRect.width > vw - pad) {
      left = Math.min(vw - pRect.width - pad, Math.max(pad, rect.left));
      top = rect.bottom + 6;
    }
    if (top + pRect.height > vh - pad) {
      top = Math.max(pad, rect.top - pRect.height - 6);
    }
    if (top + pRect.height > vh - pad) {
      top = Math.max(pad, vh - pRect.height - pad);
    }
    panel.style.left = `${Math.round(left)}px`;
    panel.style.top = `${Math.round(top)}px`;
  }

  // ======================== LEFT: TARGET AFFIX & TIER PICKER ========================
  function buildTierOptionsHtml(affix, currentMinTier, includeAuto = false) {
    const opts = [];
    if (includeAuto) {
      opts.push(`<option value="">自動判斷 Tier</option>`);
    } else {
      opts.push(`<option value=""${currentMinTier === null || currentMinTier === undefined ? " selected" : ""}>任何 Tier</option>`);
    }

    const tiers = Array.isArray(affix?.tiers) ? [...affix.tiers].sort((a, b) => a.tier - b.tier) : [];
    if (tiers.length > 0) {
      for (const t of tiers) {
        const val = String(t.tier);
        const sel = currentMinTier !== null && currentMinTier !== undefined && Number(currentMinTier) === Number(t.tier);
        const lblBase = includeAuto ? `T${t.tier}` : (t.tier === 1 ? "T1" : `T${t.tier}+`);
        const unreach = t.reachable === false;
        const suffix = unreach ? ` (需 ilvl ${t.ilvl})` : "";
        const dis = unreach && !sel && !includeAuto ? " disabled" : "";
        opts.push(`<option value="${escapeHtml(val)}"${sel ? " selected" : ""}${dis}>${escapeHtml(lblBase + suffix)}</option>`);
      }
    } else {
      for (let i = 1; i <= 8; i++) {
        const lbl = includeAuto ? `T${i}` : (i === 1 ? "T1" : `T${i}+`);
        const sel = currentMinTier !== null && currentMinTier !== undefined && Number(currentMinTier) === i;
        opts.push(`<option value="${i}"${sel ? " selected" : ""}>${lbl}</option>`);
      }
    }
    return opts.join("");
  }

  function renderTargetPicker() {
    const targets = Array.isArray(appState.targets) ? appState.targets : [];
    const avail = Array.isArray(appState.availableAffixes) ? appState.availableAffixes : [];
    const targetById = new Map(targets.map((t) => [t.id, t]));
    const availById = new Map(avail.map((a) => [a.id, a]));

    const doneCount = targets.filter((t) => t.done).length;
    $("lbl-target-summary").textContent = `已選 ${targets.length} · 達標 ${doneCount}/${targets.length}`;

    const isPool = Boolean(appState.item?.classKey && appState.item?.itemLevel !== null && appState.item?.itemLevel !== undefined);
    $("lbl-pool-mode").textContent = isPool ? "poe2db 詞綴池" : "通用後備表";

    // Filter counts
    $("flt-all").textContent = `全部 ${avail.length}`;
    $("flt-selected").textContent = `已選 ${targets.length}`;
    $("flt-prefix").textContent = `前綴 ${avail.filter((a) => a.side === "Prefix").length}`;
    $("flt-suffix").textContent = `後綴 ${avail.filter((a) => a.side === "Suffix").length}`;
    document.querySelectorAll(".filter-chip").forEach((el) => {
      el.classList.toggle("on", el.dataset.filter === ui.affixFilter);
    });

    // Selected targets chips strip
    const chipsBox = $("selected-chips");
    if (targets.length === 0) {
      chipsBox.hidden = true;
      chipsBox.innerHTML = "";
    } else if (!chipsBox.contains(document.activeElement)) {
      chipsBox.hidden = false;
      chipsBox.innerHTML = targets.map((t) => {
        const affix = availById.get(t.id);
        const cls = t.done ? "sel-chip done" : (t.partialMatchTier !== null && t.partialMatchTier !== undefined ? "sel-chip partial" : "sel-chip");
        const sideCls = t.side === "Prefix" ? "p" : "s";
        const sideTxt = t.side === "Prefix" ? "前" : "後";

        let statusHtml = `<span class="t-stat run">○ 未達成</span>`;
        if (t.done) {
          statusHtml = `<span class="t-stat ok">✓ 達標</span>`;
        } else if (t.partialMatchTier !== null && t.partialMatchTier !== undefined) {
          statusHtml = `<span class="t-stat warn">△ 未達標 (T${escapeHtml(t.partialMatchTier)} &lt; ${escapeHtml(t.tierLabel || "目標")})</span>`;
        }

        const rawProb = Number.isFinite(Number(t.probPct)) ? Number(t.probPct) : null;
        const probVal = rawProb === null ? "" : String(Number(rawProb.toFixed(rawProb >= 1 ? 2 : 4)));
        return `<div class="${cls}">
          <div class="sel-chip-top">
            <span class="t-side ${sideCls}">${sideTxt}</span>
            <span class="sel-chip-name" title="${escapeHtml(t.name)}">${escapeHtml(t.name)}</span>
            ${statusHtml}
            <button type="button" class="sel-chip-rm" data-remove-target="${escapeHtml(t.id)}" title="移除目標">×</button>
          </div>
          <div class="sel-chip-controls">
            <select class="tier-sel" data-target-tier="${escapeHtml(t.id)}" aria-label="${escapeHtml(t.name)} 最低 Tier">
              ${buildTierOptionsHtml(affix, t.minTier, false)}
            </select>
            <label class="prob-edit" title="${escapeHtml(rawProb === null ? "手動覆寫估計機率 %" : `手動覆寫估計機率 %（精確值：${rawProb}%）`)}">
              <span>機率</span>
              <input type="number" step="0.01" min="0.01" max="100" class="prob-input tabular" data-target-prob="${escapeHtml(t.id)}" value="${escapeHtml(probVal)}" />
              <span>%</span>
            </label>
          </div>
          ${t.note ? `<div class="sel-chip-note">${escapeHtml(t.note)}</div>` : ""}
        </div>`;
      }).join("");
    }

    // Filtered available affixes list
    const q = ui.affixSearch.trim().toLowerCase();
    const filtered = avail.filter((a) => {
      const isSel = targetById.has(a.id);
      if (ui.affixFilter === "selected" && !isSel) return false;
      if (ui.affixFilter === "Prefix" && a.side !== "Prefix") return false;
      if (ui.affixFilter === "Suffix" && a.side !== "Suffix") return false;
      if (q) {
        const hay = `${a.name || ""} ${a.displayText || ""} ${a.family || ""} ${a.note || ""}`.toLowerCase();
        if (!hay.includes(q)) return false;
      }
      return true;
    });

    const listEl = $("target-list");
    if (filtered.length === 0) {
      listEl.innerHTML = `<div class="t-empty">搵唔到符合篩選條件嘅詞綴</div>`;
      return;
    }

    listEl.innerHTML = filtered.map((a) => {
      const selTarget = targetById.get(a.id);
      const isSel = Boolean(selTarget);
      const sideCls = a.side === "Prefix" ? "p" : "s";
      const sideTxt = a.side === "Prefix" ? "前" : "後";

      const metaTags = [];
      if (a.bestTier !== null && a.bestTier !== undefined) {
        const ilvlTxt = a.bestTierIlvl !== null && a.bestTierIlvl !== undefined ? ` (ilvl ${a.bestTierIlvl}+)` : "";
        metaTags.push(`<span>最佳 T${escapeHtml(a.bestTier)}${escapeHtml(ilvlTxt)}</span>`);
      }
      if (a.probPct !== null && a.probPct !== undefined) {
        metaTags.push(`<span>${escapeHtml(fmtPct(a.probPct, 1))}</span>`);
      } else {
        metaTags.push(`<span>機率 —</span>`);
      }
      if (a.isEstimated) {
        metaTags.push(`<span class="mini-tag est">估計</span>`);
      }
      if (a.alreadyOnItem) {
        metaTags.push(`<span class="mini-tag owned">已有</span>`);
      }

      const tiers = Array.isArray(a.tiers) ? a.tiers : [];
      const blockedHigh = tiers.find((t) => t.reachable === false);
      if (blockedHigh && a.bestTier !== null && blockedHigh.tier < a.bestTier) {
        metaTags.push(`<span class="mini-tag unreach">T${escapeHtml(blockedHigh.tier)} 需 ilvl ${escapeHtml(blockedHigh.ilvl)}</span>`);
      }

      const tierSelectHtml = isSel
        ? `<select class="tier-sel" data-target-tier="${escapeHtml(a.id)}" aria-label="${escapeHtml(a.name)} Tier">${buildTierOptionsHtml(a, selTarget.minTier, false)}</select>`
        : `<select class="tier-sel muted" disabled title="先勾選再設定 Tier"><option>任何 Tier</option></select>`;

      return `<div class="t-row${isSel ? " selected" : ""}" data-toggle-target="${escapeHtml(a.id)}" data-checked="${isSel ? "true" : "false"}" role="checkbox" aria-checked="${isSel ? "true" : "false"}" tabindex="0">
        <span class="t-chk${isSel ? " on" : ""}">${isSel ? "✓" : ""}</span>
        <div class="t-name">
          <div class="t-title-line">
            <span class="t-title-text" title="${escapeHtml(a.displayText || a.name)}">${escapeHtml(a.displayText || a.name)}</span>
          </div>
          <div class="t-meta-line">${metaTags.join("")}</div>
        </div>
        <span class="t-side ${sideCls}">${sideTxt}</span>
        ${tierSelectHtml}
      </div>`;
    }).join("");
  }

  // ======================== RIGHT: TABS & BANNERS ========================
  function renderTabsMeta() {
    document.querySelectorAll(".tab[data-tab]").forEach((btn) => {
      const active = btn.dataset.tab === ui.activeTab;
      btn.classList.toggle("active", active);
      btn.setAttribute("aria-selected", active ? "true" : "false");
    });

    ["roadmap", "trade", "simulation", "report"].forEach((tabId) => {
      $(`tab-panel-${tabId}`).hidden = ui.activeTab !== tabId;
    });

    const tradePill = $("tab-pill-trade");
    const cheapest = appState.trade?.cheapestChaos;
    if (cheapest !== null && cheapest !== undefined && Number.isFinite(Number(cheapest))) {
      tradePill.textContent = fmtChaos(cheapest);
      tradePill.hidden = false;
    } else if (appState.trade?.total > 0) {
      tradePill.textContent = `${appState.trade.total} 件`;
      tradePill.hidden = false;
    } else {
      tradePill.hidden = true;
    }

    const simPill = $("tab-pill-sim");
    if (appState.simulation) {
      simPill.textContent = fmtChaos(appState.simulation.median);
      simPill.hidden = false;
    } else {
      simPill.hidden = true;
    }

    const tabMeta = $("tab-meta");
    const fullNote = appState.plan?.overallSuccessNote || "";
    const overallPct = appState.plan?.overallSuccessPct;
    tabMeta.title = fullNote;
    if (overallPct !== null && overallPct !== undefined && Number.isFinite(Number(overallPct))) {
      tabMeta.textContent = `一次過 ${fmtPct(overallPct, 2)}`;
    } else {
      tabMeta.textContent = fullNote;
    }
  }

  function renderBanners() {
    const stack = $("banners-stack");
    const parts = [];

    const banner = appState.meta?.banner;
    if (banner && banner.text) {
      const kind = ["error", "success", "warning", "info"].includes(banner.kind) ? banner.kind : "info";
      parts.push(`<div class="banner-bar ${kind}">
        <span class="banner-text">${escapeHtml(banner.text)}</span>
      </div>`);
    }

    const ilvlW = appState.ilvlWarning;
    if (ilvlW && ilvlW.text) {
      const lvl = ilvlW.level === "warn" ? "warning" : (ilvlW.level === "ok" ? "ok" : "info");
      const hasLosses = Array.isArray(ilvlW.losses) && ilvlW.losses.length > 0;
      const trimmedText = String(ilvlW.text).trim();
      const hasLeadingSym = /^[⚠✓ℹ]/.test(trimmedText);
      const prefix = hasLeadingSym ? "" : (ilvlW.level === "warn" ? "⚠ " : (ilvlW.level === "ok" ? "✓ " : "ℹ "));
      parts.push(`<div class="banner-bar ${lvl}">
        <span class="banner-text">${prefix}${escapeHtml(trimmedText)}</span>
        ${hasLosses ? `<button type="button" class="banner-link" id="btn-toggle-losses">${ui.lossesExpanded ? "收合失去高 Tier ▴" : `失去高 Tier 詳情 (${ilvlW.losses.length}) ▾`}</button>` : ""}
      </div>`);

      if (hasLosses && ui.lossesExpanded) {
        const rows = ilvlW.losses.map((l) => `<tr>
          <td>${escapeHtml(l.displayText || l.family)}</td>
          <td>${l.side === "Prefix" ? "前綴" : "後綴"}</td>
          <td class="tabular">T${escapeHtml(l.bestAtItemTier)} <span style="color:var(--muted)">(ilvl ${escapeHtml(l.bestAtItemIlvl)})</span></td>
          <td class="tabular">${l.bestAt64Tier !== null ? `T${escapeHtml(l.bestAt64Tier)} <span style="color:var(--muted)">(ilvl ${escapeHtml(l.bestAt64Ilvl)})</span>` : "無"}</td>
        </tr>`).join("");
        parts.push(`<div class="losses-panel">
          <table class="losses-table">
            <thead>
              <tr><th>詞綴</th><th>側別</th><th>目前 ilvl 最佳</th><th>ilvl 64 最佳</th></tr>
            </thead>
            <tbody>${rows}</tbody>
          </table>
        </div>`);
      }
    }

    stack.innerHTML = parts.join("");
  }

  function renderRightPanels() {
    if (ui.activeTab === "roadmap") renderRoadmapTab();
    else if (ui.activeTab === "trade") renderTradeTab();
    else if (ui.activeTab === "simulation") renderSimulationTab();
    else if (ui.activeTab === "report") renderReportTab();
  }

  // ======================== TAB 1: ROADMAP ========================
  function resolveTargetForStep(step) {
    const targets = appState?.targets;
    if (!step || !Array.isArray(targets)) return null;
    if (step.targetId) {
      const byId = targets.find((t) => t.id === step.targetId);
      if (byId) return byId;
    }
    if (step.targetIndex !== null && step.targetIndex !== undefined) {
      return targets[step.targetIndex] || null;
    }
    return null;
  }

  function resolveStepIndexForActiveRoutes(routeId = null) {
    const steps = appState.plan?.steps || [];
    const ar = appState.activeRoutes;
    if (ar?.targetId) {
      const byStepTarget = steps.find((s) => {
        if (s.targetId && s.targetId === ar.targetId) return true;
        return resolveTargetForStep(s)?.id === ar.targetId;
      });
      if (byStepTarget) return byStepTarget.index;
    }
    if (routeId) {
      const byRoute = steps.find(
        (s) => Array.isArray(s.routeOptions) && s.routeOptions.some((ro) => !ro.isReferenceOnly && ro.id === routeId)
      );
      if (byRoute) return byRoute.index;
    }
    const firstNonOpt = steps.find((s) => !s.optional);
    return firstNonOpt ? firstNonOpt.index : (steps[0]?.index ?? 0);
  }

  function renderRoadmapTab() {
    const container = $("tab-panel-roadmap");
    const item = appState.item || {};
    const targets = appState.targets || [];
    const plan = appState.plan || { steps: [], warnings: [] };
    const steps = Array.isArray(plan.steps) ? plan.steps : [];
    const trade = appState.trade || {};

    const parts = [];
    const logEntries = Array.isArray(appState.log) ? appState.log : [];
    const showWelcome = !item.hasItem && (item.mods || []).length === 0 && targets.length === 0 && logEntries.length === 0;

    if (showWelcome) {
      const welcomeHtml = `
        <div class="welcome-card${steps.length === 0 ? " solo" : ""}">
          <svg class="welcome-crest" viewBox="0 0 48 48" fill="none" aria-hidden="true">
            <path d="M24 3 L43 24 L24 45 L5 24 Z" stroke="#e3be62" stroke-width="2" fill="#1b150c" />
            <path d="M24 11 L35 24 L24 37 L13 24 Z" stroke="#9e7d34" stroke-width="1.2" fill="#2b2010" />
            <circle cx="24" cy="24" r="4" fill="#e3be62" />
          </svg>
          <h2 class="welcome-title">準備好評估下一件裝備</h2>
          <p class="welcome-sub">呢個版本採用完全離線 PoE2 做裝計算引擎與 56 項實機圖示。貼上遊戲進階複製文字，即時計算最佳做裝路線、Tier 達標率、材料市價同停手線。</p>
          <div class="welcome-steps">
            <div class="w-step">
              <div class="w-step-no">STEP 1</div>
              <div class="w-step-title">複製裝備文字</div>
              <div class="w-step-desc">喺 PoE2 指住裝備按 <kbd>Ctrl</kbd>+<kbd>Alt</kbd>+<kbd>C</kbd> 複製完整詞綴與 Tier。</div>
            </div>
            <div class="w-step">
              <div class="w-step-no">STEP 2</div>
              <div class="w-step-title">貼上或開啟自動偵測</div>
              <div class="w-step-desc">撳「貼上裝備」解析，或者開住「剪貼簿偵測」喺頂部一鍵同步。</div>
            </div>
            <div class="w-step">
              <div class="w-step-no">STEP 3</div>
              <div class="w-step-title">選目標與 Tier 比較路線</div>
              <div class="w-step-desc">喺左欄勾選目標詞綴，主區會列出各路線成功率、預期成本同成品對比價。</div>
            </div>
          </div>
          <div class="welcome-actions">
            <button type="button" class="btn btn-primary" data-welcome-action="paste">貼上裝備文字</button>
            <button type="button" class="btn" data-welcome-action="manual">使用左下方手動微調開始</button>
            <button type="button" class="btn" data-welcome-action="prices">自動查最新材料價</button>
          </div>
        </div>
      `;
      if (steps.length === 0) {
        container.innerHTML = welcomeHtml;
        return;
      }
      parts.push(welcomeHtml);
    }

    // 1. KPI Summary Strip
    const totalExp = plan.totalExpectedChaos;
    const cheapest = trade.cheapestChaos;
    const hasFinished = cheapest !== null && cheapest !== undefined && Number.isFinite(Number(cheapest)) && Number(cheapest) > 0;
    const hasTotal = totalExp !== null && totalExp !== undefined && Number.isFinite(Number(totalExp)) && Number(totalExp) > 0;
    const diffChaos = hasFinished && hasTotal ? Number(totalExp) - Number(cheapest) : null;
    const shouldStopGlobal = diffChaos !== null && diffChaos > 0;
    const stopCardClass = diffChaos === null ? "" : (shouldStopGlobal ? " stop" : " go");
    const stopCardVal = diffChaos === null ? "○ 待查成品價" : (shouldStopGlobal ? "■ 超成品價" : "✓ 有水位");
    const stopCardSub = diffChaos === null
      ? "撳「查成品對比」確認停手線"
      : (shouldStopGlobal ? `貴過成品 ${fmtChaos(diffChaos)}` : `平過成品 ${fmtChaos(Math.abs(diffChaos))}`);

    const remainingCount = steps.filter((s) => !s.optional).length;
    const totalDiv = fmtDivEq(totalExp);
    const finishedTime = fmtTime(trade.fetchedAt);

    parts.push(`<div class="kpi-strip tabular">
      <div class="kpi-card">
        <span class="kpi-label">剩餘核心步數</span>
        <span class="kpi-value">${remainingCount}</span>
        <span class="kpi-sub">共 ${steps.length} 步（含可選）</span>
      </div>
      <div class="kpi-card">
        <span class="kpi-label">預期剩餘成本（下限）</span>
        <span class="kpi-value">${escapeHtml(hasTotal ? fmtChaos(totalExp) : "未計")}</span>
        <span class="kpi-sub">${escapeHtml(totalDiv || (hasTotal ? "未填 Divine 匯率" : "未查/未填材料價"))}</span>
      </div>
      <div class="kpi-card">
        <span class="kpi-label">一次過聯合成功率</span>
        <span class="kpi-value">${escapeHtml(fmtPct(plan.overallSuccessPct, 2))}</span>
        <span class="kpi-sub">各目標步各試一次</span>
      </div>
      <div class="kpi-card">
        <span class="kpi-label">成品市場最平價</span>
        <span class="kpi-value">${escapeHtml(hasFinished ? fmtChaos(cheapest) : "未查價")}</span>
        <span class="kpi-sub">${escapeHtml(finishedTime ? `查於 ${finishedTime}` : (trade.hasMissingFilters ? "注意漏篩警告" : "official instant buyout"))}</span>
      </div>
      <div class="kpi-card${stopCardClass}">
        <span class="kpi-label">整體停手燈號</span>
        <span class="kpi-value" style="font-size:15px;">${stopCardVal}</span>
        <span class="kpi-sub">${escapeHtml(stopCardSub)}</span>
      </div>
    </div>`);

    // 2. Active Candidate Route Comparison Cards
    const ar = appState.activeRoutes;
    if (ar && Array.isArray(ar.routes) && ar.routes.length > 0) {
      const mainRoutes = ar.routes.filter((r) => !r.isReferenceOnly);
      const refRoutes = ar.routes.filter((r) => r.isReferenceOnly);
      const mode = appState.meta?.mode || "MaxChance";

      const cardsHtml = mainRoutes.map((r) => {
        const classes = ["r-card"];
        if (r.isRecommended) classes.push("active");
        const showMaxChanceAlert = mode === "MaxChance" && r.isRecommended && r.tooExpensive;
        if (showMaxChanceAlert) classes.push("expensive-alert");

        const badges = [];
        if (r.isMaxChance) badges.push(`<span class="r-badge gold">★ 最高成功率</span>`);
        if (r.isBestValue) badges.push(`<span class="r-badge green">最抵</span>`);
        if (r.isRestart) badges.push(`<span class="r-badge red">⟲ 毀裝重做</span>`);
        if (r.tooExpensive) badges.push(`<span class="r-badge red">⚠ 太貴</span>`);
        if (badges.length === 0) badges.push(`<span class="r-badge slate">候選路線</span>`);

        const icons = (Array.isArray(r.iconIds) ? r.iconIds : [])
          .map((id) => renderMaterialIcon(id, "sz-md"))
          .join("");

        const probHtml = r.successPct !== null && r.successPct !== undefined
          ? `<div class="r-prob tabular">${escapeHtml(fmtPct(r.successPct, 1))}<small>成功</small></div>`
          : `<div class="r-prob unknown">未計<small>機率</small></div>`;

        const costLines = [
          `一次：<strong>${escapeHtml(fmtChaos(r.attemptCostChaos))}</strong>`,
          `預期：<strong>${escapeHtml(fmtChaos(r.expectedCostChaos))}</strong>`
        ];
        if (r.costPerPercent !== null && r.costPerPercent !== undefined) {
          costLines.push(`每 1%：${escapeHtml(fmtChaos(r.costPerPercent))}`);
        }

        let alertHtml = "";
        if (showMaxChanceAlert) {
          const altId = ar.bestValueAltId;
          const altRoute = altId ? ar.routes.find((x) => x.id === altId) : null;
          alertHtml = `<div class="r-note danger">
            <span>⚠ 成本警告：首選路線高於成品參考價或過貴</span>
            ${altId ? `<button type="button" class="mini-btn accent btn-switch-alt" data-switch-alt-route="${escapeHtml(altId)}">切換最抵${altRoute ? `（${escapeHtml(altRoute.name)}）` : ""}</button>` : ""}
          </div>`;
        } else if (r.costNote) {
          alertHtml = `<div class="r-note neutral">${escapeHtml(r.costNote)}</div>`;
        }

        return `<article class="${classes.join(" ")}" data-select-route="${escapeHtml(r.id)}" role="button" tabindex="0" aria-pressed="${r.isRecommended ? "true" : "false"}">
          <div class="r-tags">
            <span class="r-badge-group">${badges.join("")}</span>
            ${r.isRecommended ? `<span class="r-selected-lbl">● 主線採用中</span>` : `<span class="r-switch-lbl">點擊切換</span>`}
          </div>
          <div class="r-main">
            <div class="r-icons">${icons}</div>
            <div class="r-titles">
              <div class="r-name">${escapeHtml(r.name)}</div>
              <div class="r-sub">${escapeHtml(r.risk || r.detail || "")}</div>
            </div>
          </div>
          ${r.detail && r.risk ? `<div class="r-sub" style="line-height:1.3;">${escapeHtml(r.detail)}</div>` : ""}
          <div class="r-stats tabular">
            ${probHtml}
            <div class="r-cost">${costLines.join("<br />")}</div>
          </div>
          ${alertHtml}
        </article>`;
      }).join("");

      parts.push(`<section>
        <div class="sec-head">
          <div class="sec-title">當前步候選路線比較　<b>${escapeHtml(ar.targetName || "")} ${escapeHtml(ar.targetTierLabel || "")}</b></div>
          <div class="sec-hint">${escapeHtml(ar.summary || "點擊任何路線卡即時切換主線重算")}</div>
        </div>
        <div class="routes-grid">${cardsHtml}</div>
        ${refRoutes.length > 0 ? `
          <div class="ref-routes-wrap">
            <div class="ref-routes-title">固定階數保底／保護參考（唔保證達目標 Tier）</div>
            ${refRoutes.map((rr) => {
              const rIcons = (Array.isArray(rr.iconIds) ? rr.iconIds : []).map((id) => renderMaterialIcon(id, "sz-sm")).join("");
              return `<div class="ref-route-row">
                <div class="ref-route-left">
                  <span class="r-icons" style="gap:3px;">${rIcons}</span>
                  <div>
                    <strong style="color:var(--text);">${escapeHtml(rr.name)}</strong>
                    ${rr.detail ? `<span style="color:var(--muted);"> — ${escapeHtml(rr.detail)}</span>` : ""}
                  </div>
                </div>
                <span class="tabular" style="color:var(--text-soft);white-space:nowrap;">一次 ${escapeHtml(fmtChaos(rr.attemptCostChaos))}${rr.costNote ? ` · ${escapeHtml(rr.costNote)}` : ""}</span>
              </div>`;
            }).join("")}
          </div>
        ` : ""}
      </section>`);
    }

    // 3. Clean Horizontal Interactive Flowchart
    const doneTargets = targets.filter((t) => t.done);
    const warnings = Array.isArray(plan.warnings) ? plan.warnings : [];

    const flowNodes = [];
    for (const dt of doneTargets) {
      flowNodes.push(`<div class="step-done">
        <span class="step-done-k">✓ 已達標</span>
        <span class="step-done-t">${escapeHtml(dt.name)}</span>
        <span class="step-done-v">${escapeHtml(dt.doneByText || dt.tierLabel || "")}</span>
      </div>`);
      if (steps.length > 0) {
        flowNodes.push(`<div class="flow-arrow done" aria-hidden="true">→</div>`);
      }
    }

    steps.forEach((s, idx) => {
      const cp = s.checkpoint || {};
      const cpSum = String(cp.summary || "").trim();
      const stopCls = cp.shouldStop ? "stop" : (cp.hasFinishedPrice ? "ok" : "neutral");
      const stopTxt = cp.shouldStop
        ? (/^■/.test(cpSum) ? cpSum : `■ 停手：${cpSum || "超成品價"}`)
        : (cp.hasFinishedPrice
          ? (/^✓/.test(cpSum) ? cpSum : `✓ 可繼續：${cpSum || "有水位"}`)
          : "○ 未查成品價");

      const matIds = Array.isArray(s.materialIds) && s.materialIds.length > 0
        ? s.materialIds
        : (s.materialId ? [s.materialId] : []);
      const iconsHtml = matIds.map((id) => renderMaterialIcon(id, "sz-lg", true)).join("");

      const hasProb = s.probPct !== null && s.probPct !== undefined && Number.isFinite(Number(s.probPct));
      const pOk = hasProb ? Math.max(0, Math.min(100, Number(s.probPct))) : 0;
      const pFail = s.failProbPct !== null && s.failProbPct !== undefined && Number.isFinite(Number(s.failProbPct))
        ? Math.max(0, Math.min(100, Number(s.failProbPct)))
        : (hasProb ? Math.max(0, 100 - pOk) : 0);

      const failOpts = Array.isArray(s.failOptions) ? s.failOptions : [];
      const hasFailContent = failOpts.length > 0 || Boolean(s.failBranch);
      const isExpanded = ui.expandedFailSteps.has(s.index);

      const isFirstActive = idx === 0 && !s.optional;
      const cardCls = ["step-card"];
      if (isFirstActive) cardCls.push("is-active");
      if (s.optional) cardCls.push("is-optional");

      const routeOpts = (Array.isArray(s.routeOptions) ? s.routeOptions : []).filter((ro) => !ro.isReferenceOnly);
      const routeSwitchHtml = routeOpts.length > 1 ? `
        <div class="step-route-switch">
          <span>路線：</span>
          <select data-step-route-select="${escapeHtml(s.index)}" aria-label="第 ${idx + 1} 步路線選擇">
            <option value="">預設推薦</option>
            ${routeOpts.map((ro) => `<option value="${escapeHtml(ro.id)}"${s.selectedRouteId === ro.id ? " selected" : ""}>${escapeHtml(ro.name)}${ro.successPct != null ? ` (${fmtPct(ro.successPct, 0)})` : ""}${ro.expectedCostChaos != null ? ` · ${fmtChaos(ro.expectedCostChaos)}` : ""}</option>`).join("")}
          </select>
        </div>` : "";

      let failDrawerHtml = "";
      if (isExpanded && hasFailContent) {
        const optRows = failOpts.map((fo) => {
          const fiIds = Array.isArray(fo.materialIds) ? fo.materialIds : [];
          const visual = fiIds.length > 0
            ? `<div class="fail-opt-icons">${fiIds.map((id) => renderMaterialIcon(id, "sz-sm")).join("")}</div>`
            : `<span class="glyph-box kind-${escapeHtml(fo.kind || "")}">${escapeHtml(fo.symbol || fo.glyph || "!")}</span>`;
          return `<div class="fail-opt">
            ${visual}
            <div class="fail-opt-body">
              <div class="fail-opt-title">${escapeHtml(fo.title)}<span class="fail-opt-kind">${escapeHtml(fo.kindLabel || "")}</span></div>
              ${fo.detail ? `<div class="fail-opt-desc">${escapeHtml(fo.detail)}</div>` : ""}
            </div>
            ${fo.costChaos !== null && fo.costChaos !== undefined ? `<span class="fail-opt-cost tabular">${escapeHtml(fmtChaos(fo.costChaos))}</span>` : ""}
          </div>`;
        }).join("");
        failDrawerHtml = `<div class="fail-drawer">
          <div class="fail-drawer-title"><span>失敗處理分支</span><span>${failOpts.length} 招</span></div>
          ${optRows || `<div class="fail-raw">${escapeHtml(s.failBranch)}</div>`}
        </div>`;
      }

      flowNodes.push(`<div class="step-col">
        <div class="${cardCls.join(" ")}">
          <div class="step-stop ${stopCls}">
            <span>${escapeHtml(stopTxt)}</span>
          </div>
          <div class="step-inner">
            <div class="step-head">
              ${iconsHtml ? `<div class="step-icon-pair">${iconsHtml}</div>` : ""}
              <div class="step-titles">
                <div class="step-kicker">第 ${idx + 1} 步${s.optional ? " · 可選" : ""}${s.selectedRouteName ? ` · ${escapeHtml(s.selectedRouteName)}` : ""}</div>
                <div class="step-name">${escapeHtml(s.title)}</div>
                ${s.detail ? `<div class="step-goal">${escapeHtml(s.detail)}</div>` : ""}
              </div>
            </div>

            <div class="prob-block tabular">
              <div class="prob-labels">
                ${hasProb
                  ? `<span class="ok">✓ 成功 ${escapeHtml(fmtPct(pOk, 1))}</span><span class="fail">✗ 失敗 ${escapeHtml(fmtPct(pFail, 1))}</span>`
                  : `<span class="unk">機率未計</span><span class="unk">${escapeHtml(s.probShort || "")}</span>`}
              </div>
              <div class="prob-bar${hasProb ? "" : " unknown"}">
                ${hasProb ? `<div class="fill-ok" style="width:${pOk.toFixed(1)}%"></div><div class="fill-fail"></div>` : ""}
              </div>
            </div>

            <div class="step-cost-row tabular">
              <span>平均 <strong>${escapeHtml(fmtNum(s.expectedAttempts, 1))}</strong> 次</span>
              <span>·</span>
              <span>一次 <strong>${escapeHtml(fmtChaos(s.attemptCostChaos))}</strong></span>
              <span>·</span>
              <span>預期 <strong>${escapeHtml(fmtChaos(s.expectedCostChaos))}</strong></span>
              ${s.cumulativeSuccessPct !== null && s.cumulativeSuccessPct !== undefined ? `<span>· 累計 ${escapeHtml(fmtPct(s.cumulativeSuccessPct, 1))}</span>` : ""}
            </div>

            ${s.costWarning ? `<div class="step-warn-box">⚠ ${escapeHtml(s.costWarning)}</div>` : ""}
            ${routeSwitchHtml}

            <div class="step-footer">
              ${hasFailContent
                ? `<button type="button" class="fail-toggle${isExpanded ? " expanded" : ""}" data-toggle-fail="${escapeHtml(s.index)}">
                    ${isExpanded ? `✗ 失敗分支 (收合) ▴` : `✗ 失敗${hasProb ? ` ${escapeHtml(fmtPct(pFail, 1))}` : ""} 點救？${failOpts.length ? `(${failOpts.length} 招)` : ""} ▾`}
                  </button>`
                : `<span></span>`}
              <button type="button" class="mini-btn accent" data-fill-step="${escapeHtml(s.index)}">填呢步結果</button>
            </div>
          </div>
        </div>
        ${failDrawerHtml}
      </div>`);

      flowNodes.push(`<div class="flow-arrow" aria-hidden="true">→</div>`);
    });

    // End Summary Node
    const verdictTxt = diffChaos === null ? "待查成品價" : (shouldStopGlobal ? "直接買成品更抵" : "自己做有水位");
    const verdictCls = diffChaos === null ? "" : (shouldStopGlobal ? "danger" : "ok");
    flowNodes.push(`<div class="summary-node tabular">
      <div class="sum-kicker">完成目標一次過聯合機率</div>
      <div class="sum-big">${escapeHtml(fmtPct(plan.overallSuccessPct, 2))}</div>
      <div class="sum-sub">${escapeHtml(plan.overallSuccessNote || "每個目標步各試一次全部達標嘅機率；唔等於重試成功率。")}</div>
      <div class="sum-div"></div>
      <div class="sum-kv"><span>剩餘預期下限</span><strong class="${shouldStopGlobal ? "danger" : ""}">${escapeHtml(hasTotal ? fmtChaos(totalExp) : "未計")}</strong></div>
      <div class="sum-kv"><span>市場成品最平</span><strong>${escapeHtml(hasFinished ? fmtChaos(cheapest) : "未查價")}</strong></div>
      <div class="sum-kv"><span>建議決策</span><strong class="${verdictCls}">${escapeHtml(verdictTxt)}</strong></div>
    </div>`);

    parts.push(`<section class="flow-section">
      <div class="sec-head" style="margin-bottom:2px;">
        <div class="sec-title">互動主線做裝流程圖</div>
        <div class="sec-hint">懸停任何材料圖示睇完整機制同即時市價；失敗分支預設收合</div>
      </div>
      ${warnings.length > 0 ? `<div class="flow-warnings">${warnings.map((w) => `<div class="flow-warn-item">⚠ ${escapeHtml(w)}</div>`).join("")}</div>` : ""}
      <div class="flow-track">${flowNodes.join("")}</div>
      <div class="flow-footnote">
        <span>${escapeHtml(plan.costDisclaimer || "* 下限估計：未計滿位救援（無效／混沌／重做底材）、Gold fee 及買賣差價。")}</span>
        <span>點擊「填呢步結果」直接記錄裝備實作進度</span>
      </div>
    </section>`);

    // 4. Crafting log strip (if any)
    const log = Array.isArray(appState.log) ? appState.log : [];
    if (log.length > 0) {
      parts.push(`<details class="log-box">
        <summary>實作記錄 Log（${log.length} 筆）</summary>
        <div class="log-list">
          ${log.map((entry) => `<div class="log-row${entry.hitTarget ? " hit" : ""}">
            <span class="log-no">#${escapeHtml(entry.stepNo)}</span>
            <span class="log-act">${escapeHtml(entry.action)}</span>
            <span class="log-res">${escapeHtml(entry.resultText)}</span>
            ${entry.note ? `<span class="log-note">${escapeHtml(entry.note)}</span>` : ""}
          </div>`).join("")}
        </div>
      </details>`);
    }

    container.innerHTML = parts.join("");
  }

  // ======================== TAB 2: TRADE ========================
  function renderTradeTab() {
    const container = $("tab-panel-trade");
    const t = appState.trade || {};
    const included = Array.isArray(t.includedFilters) ? t.includedFilters : [];
    const missing = Array.isArray(t.missingFilters) ? t.missingFilters : [];
    const listings = Array.isArray(t.listings) ? t.listings : [];
    const canOpenSearch = isAllowedExternalUrl(t.searchUrl);

    const parts = [];
    parts.push(`<div class="card-panel">
      <div class="trade-toolbar">
        <div class="trade-meta-group tabular">
          <strong style="color:var(--gold-bright);font-family:var(--serif);font-size:15px;">成品市場 instant buyout 對比</strong>
          ${t.fetchedAt ? `<span>查於 ${escapeHtml(fmtTime(t.fetchedAt))}</span>` : ""}
          ${t.total > 0 ? `<span>共 <strong>${escapeHtml(t.total)}</strong> 件上架</span>` : ""}
          ${t.cheapestChaos !== null && t.cheapestChaos !== undefined ? `<span>最平 <strong style="color:var(--rare);">${escapeHtml(fmtChaos(t.cheapestChaos))}</strong></span>` : ""}
        </div>
        <div style="display:flex;gap:7px;flex-wrap:wrap;">
          <button type="button" class="btn btn-primary btn-sm" id="btn-trade-refresh"${t.loading ? " disabled" : ""}>${t.loading ? "查詢中…" : "查成品對比"}</button>
          <button type="button" class="btn btn-sm" data-open-url="${canOpenSearch ? escapeHtml(t.searchUrl) : ""}"${canOpenSearch ? "" : " disabled"}>在瀏覽器開啟搜尋 ↗</button>
        </div>
      </div>

      ${t.error ? `<div class="banner-bar error"><span class="banner-text">⚠ ${escapeHtml(t.error)}</span></div>` : ""}
      ${t.verdict ? `<div class="banner-bar info"><span class="banner-text">${escapeHtml(t.verdict)}</span></div>` : ""}

      <div>
        <div class="kpi-label" style="margin-bottom:5px;">實際送出篩選詞（${included.length}）</div>
        <div class="chip-list">
          ${included.length > 0
            ? included.map((f) => `<span class="filter-pill">${escapeHtml(f)}</span>`).join("")
            : `<span style="color:var(--muted);font-size:11.5px;">尚未查價或未送出詞綴篩選</span>`}
        </div>
      </div>

      ${(t.hasMissingFilters || missing.length > 0) ? `
        <div class="missing-warn-box">
          <div class="missing-warn-title">⚠ 部分未篩選（漏篩警告）— 成品價可能低估真實價格</div>
          <div class="chip-list">
            ${missing.map((m) => `<span class="filter-pill miss">${escapeHtml(m)}</span>`).join("")}
          </div>
        </div>` : ""}
    </div>`);

    if (listings.length === 0) {
      parts.push(`<div class="card-panel"><div class="tab-empty">
        <div class="tab-empty-title">${t.loading ? "正在向官方 Trade API 查詢 instant buyout…" : "暫無成品上架清單"}</div>
        <div>設定好底材與目標詞綴後，按「查成品對比」即時抓取最新 securable 報價。</div>
      </div></div>`);
    } else {
      const rows = listings.map((l) => `<tr>
        <td class="item-cell">${escapeHtml(l.name || "—")}</td>
        <td class="num tabular">${escapeHtml(fmtNum(l.amount, 2))} ${escapeHtml(l.currency || "")}</td>
        <td class="num tabular"><strong>${escapeHtml(fmtChaos(l.chaos))}</strong></td>
        <td class="seller">${escapeHtml(l.account || "—")}${l.charName ? ` <span style="color:var(--muted);">(${escapeHtml(l.charName)})</span>` : ""}</td>
        <td class="num">
          <button type="button" class="mini-btn" data-copy-text="${escapeHtml(l.whisper || "")}"${l.whisper ? "" : " disabled"}>複製 Whisper</button>
        </td>
      </tr>`).join("");

      parts.push(`<div class="card-panel" style="padding:0;overflow:hidden;">
        <div class="table-wrap" style="border:none;border-radius:0;">
          <table class="data-table">
            <thead>
              <tr>
                <th>裝備名稱</th>
                <th class="num">原價</th>
                <th class="num">換算 Chaos</th>
                <th>賣家</th>
                <th class="num">操作</th>
              </tr>
            </thead>
            <tbody>${rows}</tbody>
          </table>
        </div>
      </div>`);
    }

    container.innerHTML = parts.join("");
  }

  // ======================== TAB 3: SIMULATION ========================
  function renderSimulationTab() {
    const container = $("tab-panel-simulation");
    const sim = appState.simulation;

    const header = `<div class="card-panel">
      <div class="trade-toolbar">
        <div class="trade-meta-group">
          <strong style="color:var(--gold-bright);font-family:var(--serif);font-size:15px;">蒙地卡羅成本模擬（Monte Carlo）</strong>
          ${sim?.ranAt ? `<span class="tabular">執行於 ${escapeHtml(fmtTime(sim.ranAt))}</span>` : ""}
        </div>
        <button type="button" class="btn btn-primary btn-sm" id="btn-run-sim">重跑模擬（20,000 次）</button>
      </div>
      ${!sim ? `<div class="tab-empty">
        <div class="tab-empty-title">尚未執行成本模擬</div>
        <div>按「重跑模擬（20,000 次）」觀察中位數、平均值同最壞 10%（p90）成本分佈。</div>
      </div>` : ""}
    </div>`;

    if (!sim) {
      container.innerHTML = header;
      return;
    }

    const totalExp = appState.plan?.totalExpectedChaos;
    const finished = appState.trade?.cheapestChaos;
    const bars = [
      { label: "中位數 Median", val: Number(sim.median) || 0, color: "#68c97a" },
      { label: "平均值 Mean", val: Number(sim.mean) || 0, color: "#e3be62" },
      { label: "90% 分位 p90", val: Number(sim.p90) || 0, color: "#e86a5e" }
    ];
    if (totalExp !== null && totalExp !== undefined && Number(totalExp) > 0) {
      bars.push({ label: "目前預期下限", val: Number(totalExp), color: "#8ec5c9" });
    }
    if (finished !== null && finished !== undefined && Number(finished) > 0) {
      bars.push({ label: "市場成品最平", val: Number(finished), color: "#9e917d" });
    }

    const maxVal = Math.max(1, ...bars.map((b) => b.val));
    const barRowH = 34;
    const svgH = 26 + bars.length * barRowH;
    const svgRows = bars.map((b, i) => {
      const y = 16 + i * barRowH;
      const w = Math.max(4, Math.round((b.val / maxVal) * 380));
      return `<g>
        <text x="8" y="${y + 16}" fill="#d2c7b5" font-size="12" font-family="sans-serif">${escapeHtml(b.label)}</text>
        <rect x="136" y="${y + 3}" width="380" height="18" rx="3" fill="#1f1a15" stroke="#2b241c"/>
        <rect x="136" y="${y + 3}" width="${w}" height="18" rx="3" fill="${b.color}" opacity="0.88"/>
        <text x="526" y="${y + 16}" fill="#f2ece1" font-size="12" font-weight="700" font-family="monospace">${escapeHtml(fmtChaos(b.val))}</text>
      </g>`;
    }).join("");

    container.innerHTML = `${header}
      <div class="sim-kpis tabular">
        <div class="sim-kpi">
          <span class="sim-kpi-lbl">中位數 Median（50% 人會超過）</span>
          <span class="sim-kpi-val">${escapeHtml(fmtChaos(sim.median))}</span>
          <span class="sim-kpi-sub">${escapeHtml(fmtDivEq(sim.median) || "Chaos 等值")}</span>
        </div>
        <div class="sim-kpi highlight">
          <span class="sim-kpi-lbl">平均值 Mean</span>
          <span class="sim-kpi-val">${escapeHtml(fmtChaos(sim.mean))}</span>
          <span class="sim-kpi-sub">${escapeHtml(fmtDivEq(sim.mean) || "Chaos 等值")}</span>
        </div>
        <div class="sim-kpi">
          <span class="sim-kpi-lbl">90% 分位 p90（黑仔上界）</span>
          <span class="sim-kpi-val" style="color:var(--danger);">${escapeHtml(fmtChaos(sim.p90))}</span>
          <span class="sim-kpi-sub">${escapeHtml(fmtDivEq(sim.p90) || "Chaos 等值")}</span>
        </div>
      </div>

      <div class="sim-chart-wrap">
        <div class="kpi-label" style="margin-bottom:8px;">成本分佈與參考基準對照（Chaos 等值）</div>
        <svg class="sim-svg" viewBox="0 0 640 ${svgH}" xmlns="http://www.w3.org/2000/svg" role="img" aria-label="模擬成本對照條圖">
          ${svgRows}
        </svg>
      </div>

      <div class="disclaimer-box">
        <strong>下限免責聲明：</strong>${escapeHtml(sim.disclaimer || "本模擬僅為理論下限，未計滿位救援（無效／混沌／重做底材）、買賣差價及 Gold fee。")}
        ${sim.note ? `<div style="margin-top:4px;color:var(--muted);">${escapeHtml(sim.note)}</div>` : ""}
      </div>
    `;
  }

  // ======================== TAB 4: TEXT REPORT ========================
  function renderReportTab() {
    const container = $("tab-panel-report");
    container.innerHTML = `<div class="card-panel" style="flex:1;min-height:0;">
      <div class="trade-toolbar">
        <strong style="color:var(--gold-bright);font-family:var(--serif);font-size:15px;">完整文字詳報</strong>
        <button type="button" class="btn btn-sm" id="btn-copy-report">複製全文</button>
      </div>
      <pre class="report-pre" id="report-pre"></pre>
    </div>`;
    $("report-pre").textContent = appState.textReport || "（暫無文字詳報）";
  }

  // ======================== RIGHT SLIDE-OUT PRICES DRAWER ========================
  function openDrawer() {
    ui.drawerOpen = true;
    $("drawer-backdrop").hidden = false;
    $("price-drawer").hidden = false;
    $("btn-drawer").setAttribute("aria-expanded", "true");
    $("btn-drawer").classList.add("btn-active-outline");
    renderPricesDrawer();
  }

  function closeDrawer() {
    ui.drawerOpen = false;
    $("drawer-backdrop").hidden = true;
    $("price-drawer").hidden = true;
    $("btn-drawer").setAttribute("aria-expanded", "false");
    $("btn-drawer").classList.remove("btn-active-outline");
  }

  function renderPricesDrawer() {
    if (!ui.drawerOpen) return;
    const p = appState.prices || {};
    const groups = Array.isArray(p.groups) ? p.groups : [];
    const totalCount = groups.reduce((s, g) => s + (Array.isArray(g.items) ? g.items.length : 0), 0);

    $("pd-title").textContent = `材料價格設定（${totalCount} 格 · chaos 等值）`;
    const timeStr = fmtTime(p.fetchedAt);
    $("pd-sub").textContent = `${timeStr ? `查於 ${timeStr} · ` : ""}${p.sourceNote || "可手動覆寫各格單價"}`;

    const divRate = p.divineInChaos !== null && p.divineInChaos !== undefined ? fmtNum(p.divineInChaos, 2) : "—";
    const exRate = p.exaltedInChaos !== null && p.exaltedInChaos !== undefined ? fmtNum(p.exaltedInChaos, 4) : "—";
    $("pd-rates").innerHTML = `
      <span>匯率參考：<strong>1 Divine = ${escapeHtml(divRate)} c</strong></span>
      <span><strong>1 Exalted = ${escapeHtml(exRate)} c</strong></span>
    `;

    // Skip clobbering active typing input
    const bodyEl = $("pd-body");
    const focused = document.activeElement;
    if (focused && focused.classList.contains("pd-input") && bodyEl.contains(focused)) {
      const focusedKey = focused.dataset.priceKey;
      for (const g of groups) {
        for (const it of g.items || []) {
          lastSentPrices.set(it.key, it.value);
          if (it.key === focusedKey) continue;
          const inp = bodyEl.querySelector(`input[data-price-key="${CSS.escape(it.key)}"]`);
          if (inp) inp.value = it.value !== null && it.value !== undefined ? String(it.value) : "";
        }
      }
      return;
    }

    bodyEl.innerHTML = groups.map((g) => {
      const items = Array.isArray(g.items) ? g.items : [];
      const isOpen = !ui.drawerCollapsedGroups.has(g.id);
      const rows = items.map((it) => {
        lastSentPrices.set(it.key, it.value);
        const isHomo = it.key === "omen-homogenising" || it.materialId === "omen-homogenising";
        const iconHtml = it.materialId ? renderMaterialIcon(it.materialId, "sz-sm") : `<span class="mat-icon-wrap sz-sm" aria-hidden="true">${createSvgBadgeMarkup("currency", it.label)}</span>`;
        const valStr = it.value !== null && it.value !== undefined ? String(it.value) : "";
        const subText = isHomo ? "1.0.0c 後 poe.ninja 無報價" : (it.nameEn || it.key);

        return `<div class="pd-item${isHomo ? " no-quote" : ""}">
          ${iconHtml}
          <div class="pd-item-info">
            <div class="pd-item-name" title="${escapeHtml(it.label)}">${escapeHtml(it.label)}</div>
            <div class="pd-item-sub" title="${escapeHtml(subText)}">${escapeHtml(subText)}</div>
          </div>
          <input type="number" step="any" min="0" class="pd-input tabular" data-price-key="${escapeHtml(it.key)}" value="${escapeHtml(valStr)}" placeholder="未填" aria-label="${escapeHtml(it.label)} chaos 價格"${it.isAutoOnly ? " disabled" : ""} />
        </div>`;
      }).join("");

      return `<details class="pd-group" data-group-id="${escapeHtml(g.id)}"${isOpen ? " open" : ""}>
        <summary>${escapeHtml(g.label)} <span>${items.length} 格</span></summary>
        <div class="pd-grid">${rows}</div>
      </details>`;
    }).join("");
  }

  function commitPriceInput(inputEl, immediate = false) {
    const key = inputEl.dataset.priceKey;
    if (!key) return;
    if (priceTimers.has(key)) {
      window.clearTimeout(priceTimers.get(key));
      priceTimers.delete(key);
    }
    const execute = () => {
      const raw = inputEl.value.trim();
      const num = raw === "" ? 0 : Number(raw);
      const cleanVal = Number.isFinite(num) && num >= 0 ? num : 0;
      const prev = lastSentPrices.get(key);
      const prevNum = prev === null || prev === undefined ? 0 : Number(prev);
      if (raw !== "" && Math.abs(cleanVal - prevNum) < 1e-9) return;
      if (raw === "" && prevNum === 0) return;
      lastSentPrices.set(key, cleanVal > 0 ? cleanVal : null);
      send({ type: "setPrice", key, value: cleanVal });
    };

    if (immediate) execute();
    else priceTimers.set(key, window.setTimeout(execute, 420));
  }

  // ======================== SINGLETON MATERIAL HOVER POPOVER ========================
  function showMaterialTooltip(targetEl) {
    const id = targetEl?.getAttribute("data-material-id");
    if (!id || !isSafeIconId(id)) return;
    const mat = appState?.materials?.[id] || null;
    const isHomo = id === "omen-homogenising";

    const tt = $("material-tooltip");
    const label = mat?.label || (isHomo ? "均質提升之兆" : id);
    const nameEn = mat?.nameEn || (isHomo ? "Omen of Homogenising Exaltation" : "");
    const category = mat?.category || (isHomo ? "兆象 Omen" : "");
    const tags = Array.isArray(mat?.tags) ? mat.tags : [];
    const related = Array.isArray(mat?.related) ? mat.related : [];

    const shouldTryPng = !isHomo && mat?.hasIcon !== false;
    const iconHtml = shouldTryPng
      ? `<img src="/icons/${escapeHtml(id)}.png" alt="${escapeHtml(label)}" data-icon-fallback="${escapeHtml(id)}" data-icon-cat="${escapeHtml(category)}" />`
      : createSvgBadgeMarkup(id, label, category);

    let priceValueHtml = `<strong class="muted">未查價／未填</strong>`;
    if (isHomo) {
      const manualPrice = mat?.priceChaos !== null && mat?.priceChaos !== undefined ? `（手填 ${fmtChaos(mat.priceChaos)}）` : "";
      priceValueHtml = `<strong class="warn">1.0.0c 後 poe.ninja 無報價${escapeHtml(manualPrice)}</strong>`;
    } else if (mat?.priceChaos !== null && mat?.priceChaos !== undefined && Number(mat.priceChaos) > 0) {
      const divStr = mat.priceDiv !== null && mat.priceDiv !== undefined ? ` (${fmtNum(mat.priceDiv, 2)} div)` : "";
      priceValueHtml = `<strong class="tabular">${escapeHtml(fmtChaos(mat.priceChaos))}<span style="color:var(--muted);font-weight:400;font-size:10.5px;">${escapeHtml(divStr)}</span></strong>`;
    } else if (mat && !mat.priceKey) {
      priceValueHtml = `<strong class="muted">未追蹤獨立報價，需自行查市場</strong>`;
    }

    const mechText = mat?.mechanics || (isHomo ? "此材料已於 1.0.0c 後移除，poe.ninja 無報價及圖示，僅保留手動填價欄位。" : "暫無此材料詳細機制資料。");
    const relHtml = related.length > 0
      ? `<div class="hc-related"><span>相關：</span>${related.map((rid) => `<span class="hc-rel-chip">${escapeHtml(appState?.materials?.[rid]?.label || rid)}</span>`).join("")}</div>`
      : "";

    tt.innerHTML = `
      <div class="hc-head">
        <div class="hc-icon">${iconHtml}</div>
        <div class="hc-titles">
          <div class="hc-title">${escapeHtml(label)}</div>
          ${nameEn ? `<div class="hc-en">${escapeHtml(nameEn)}</div>` : ""}
        </div>
        ${category ? `<span class="hc-cat">${escapeHtml(category)}</span>` : ""}
      </div>
      <div class="hc-body">
        <div class="hc-price-row">
          <span class="lbl">即時市價參考</span>
          ${priceValueHtml}
        </div>
        ${tags.length > 0 ? `<div class="hc-tags">${tags.map((tg) => `<span class="hc-tag">${escapeHtml(tg)}</span>`).join("")}</div>` : ""}
        <div class="hc-mech">${escapeHtml(mechText)}</div>
        ${mat?.tip ? `<div class="hc-tip">💡 ${escapeHtml(mat.tip)}</div>` : ""}
        ${relHtml}
      </div>
    `;

    tt.hidden = false;
    positionMaterialTooltip(tt, targetEl);
  }

  function positionMaterialTooltip(tt, anchorEl) {
    const tRect = anchorEl.getBoundingClientRect();
    const ttRect = tt.getBoundingClientRect();
    const vw = window.innerWidth;
    const vh = window.innerHeight;
    const margin = 12;
    const gap = 10;

    const candidates = [
      // Below
      { name: "bottom", left: tRect.left + tRect.width / 2 - ttRect.width / 2, top: tRect.bottom + gap },
      // Right
      { name: "right", left: tRect.right + gap, top: tRect.top + tRect.height / 2 - ttRect.height / 2 },
      // Top
      { name: "top", left: tRect.left + tRect.width / 2 - ttRect.width / 2, top: tRect.top - ttRect.height - gap },
      // Left
      { name: "left", left: tRect.left - ttRect.width - gap, top: tRect.top + tRect.height / 2 - ttRect.height / 2 }
    ];

    const clamp = (val, min, max) => Math.max(min, Math.min(max, val));
    const overlaps = (a, b) => !(a.right <= b.left || a.left >= b.right || a.bottom <= b.top || a.top >= b.bottom);

    for (const c of candidates) {
      const left = clamp(c.left, margin, Math.max(margin, vw - ttRect.width - margin));
      const top = clamp(c.top, margin, Math.max(margin, vh - ttRect.height - margin));
      const box = { left, top, right: left + ttRect.width, bottom: top + ttRect.height };
      if (!overlaps(box, tRect)) {
        tt.style.left = `${Math.round(left)}px`;
        tt.style.top = `${Math.round(top)}px`;
        tt.setAttribute("data-placement", c.name);
        return;
      }
    }

    // Fallback: pick whichever side has most vertical/horizontal room and clamp tightly
    const spaceBelow = vh - tRect.bottom;
    const spaceAbove = tRect.top;
    const top = spaceBelow >= spaceAbove
      ? clamp(tRect.bottom + gap, margin, Math.max(margin, vh - ttRect.height - margin))
      : clamp(tRect.top - ttRect.height - gap, margin, Math.max(margin, vh - ttRect.height - margin));
    const left = clamp(tRect.left, margin, Math.max(margin, vw - ttRect.width - margin));
    tt.style.left = `${Math.round(left)}px`;
    tt.style.top = `${Math.round(top)}px`;
    tt.setAttribute("data-placement", "clamped");
  }

  function hideMaterialTooltip() {
    hoveredMaterialEl = null;
    $("material-tooltip").hidden = true;
  }

  // ======================== MODALS ========================
  function openModal(type, title, bodyHtml, footHtml, payload = null) {
    closeQuickMenu();
    hideMaterialTooltip();
    ui.activeModal = type;
    ui.modalPayload = payload;
    $("modal-title").textContent = title;
    $("modal-body").innerHTML = bodyHtml;
    $("modal-foot").innerHTML = footHtml;
    $("modal-backdrop").hidden = false;

    const firstFocus = $("modal-body").querySelector("textarea, input, select");
    if (firstFocus) window.setTimeout(() => firstFocus.focus(), 20);
  }

  function closeModal() {
    ui.activeModal = null;
    ui.modalPayload = null;
    $("modal-backdrop").hidden = true;
    $("modal-body").innerHTML = "";
    $("modal-foot").innerHTML = "";
  }

  function openPasteModal(defaultSync = false) {
    openModal(
      "paste",
      defaultSync ? "同步實作後裝備（Ctrl+Alt+C）" : "貼上裝備文字",
      `
        <div class="modal-note">
          喺 PoE2 指住裝備按 <kbd>Ctrl</kbd>+<kbd>Alt</kbd>+<kbd>C</kbd> 複製進階詞綴文字，然後貼入下面。支援「解析為新裝」或「同步實作進度」（需含前後綴資訊）。
        </div>
        <textarea class="modal-textarea" id="modal-paste-text" placeholder="貼上 PoE2 裝備文字…"></textarea>
      `,
      `
        <button type="button" class="btn btn-sm" id="m-btn-clip-parse">讀剪貼簿解析</button>
        <button type="button" class="btn btn-sm" id="m-btn-clip-sync">讀剪貼簿同步</button>
        <button type="button" class="btn btn-sm${defaultSync ? " btn-primary" : ""}" id="m-btn-text-sync">同步此裝進度</button>
        <button type="button" class="btn btn-sm${defaultSync ? "" : " btn-primary"}" id="m-btn-text-parse">解析為新裝</button>
      `
    );

    $("m-btn-clip-parse").addEventListener("click", () => { send({ type: "pasteFromClipboard" }); closeModal(); });
    $("m-btn-clip-sync").addEventListener("click", () => { send({ type: "syncFromClipboard" }); closeModal(); });
    $("m-btn-text-parse").addEventListener("click", () => {
      const text = $("modal-paste-text").value;
      send({ type: "parseItem", text });
      closeModal();
    });
    $("m-btn-text-sync").addEventListener("click", () => {
      const text = $("modal-paste-text").value;
      send({ type: "syncItem", text });
      closeModal();
    });
  }

  function openSettingsModal() {
    const meta = appState?.meta || {};
    openModal(
      "settings",
      "聯盟與底材設定",
      `
        <label class="field">
          <span>聯盟名稱 League（查價與成品對比用）</span>
          <input type="text" id="m-league" value="${escapeHtml(meta.league || "")}" placeholder="Conquerors of Wraeclast" />
        </label>
        <label class="field">
          <span>成品搜尋英文底材名 Base Type（例：Reaver Sword）</span>
          <input type="text" id="m-basetype" value="${escapeHtml(meta.baseType || "")}" placeholder="自動由裝備推斷或手動填寫" />
        </label>
        <div class="modal-note">修改聯盟或底材唔會自動打 API，按「自動查價」或「查成品對比」時生效。</div>
      `,
      `
        <button type="button" class="btn btn-sm" id="m-btn-cancel">取消</button>
        <button type="button" class="btn btn-primary btn-sm" id="m-btn-save">儲存設定</button>
      `
    );
    $("m-btn-cancel").addEventListener("click", closeModal);
    $("m-btn-save").addEventListener("click", () => {
      const league = $("m-league").value.trim();
      const baseType = $("m-basetype").value.trim();
      if (league !== (meta.league || "")) send({ type: "setLeague", league });
      if (baseType !== (meta.baseType || "")) send({ type: "setBaseType", baseType });
      closeModal();
    });
  }

  function openAddModModal(side = "Prefix", presetFamily = "") {
    const cleanSide = side === "Suffix" ? "Suffix" : "Prefix";
    const sideAffixes = (appState?.availableAffixes || []).filter((a) => a.side === cleanSide);

    const makeOptionList = (s) => {
      const arr = (appState?.availableAffixes || []).filter((a) => a.side === s);
      return `<option value="">（唔用下拉 / 自行打字或填數值）</option>` + arr.map((a) => {
        const selected = presetFamily && a.family === presetFamily ? " selected" : "";
        const meta = a.bestTier != null ? ` [最佳 T${a.bestTier}]` : "";
        return `<option value="${escapeHtml(a.id)}" data-family="${escapeHtml(a.family || "")}" data-side="${escapeHtml(a.side)}" data-text="${escapeHtml(a.displayText || a.name)}"${selected}>${escapeHtml((a.displayText || a.name) + meta)}</option>`;
      }).join("");
    };

    openModal(
      "addMod",
      "新增剛出嘅詞綴",
      `
        <div class="modal-row">
          <label class="field">
            <span>側別</span>
            <select id="m-add-side">
              <option value="Prefix"${cleanSide === "Prefix" ? " selected" : ""}>前綴 Prefix</option>
              <option value="Suffix"${cleanSide === "Suffix" ? " selected" : ""}>後綴 Suffix</option>
            </select>
          </label>
          <label class="field">
            <span>Tier（選填）</span>
            <select id="m-add-tier">${buildTierOptionsHtml(sideAffixes.find((a) => a.family === presetFamily), null, true)}</select>
          </label>
        </div>
        <label class="field">
          <span>(b) 下拉選該邊可出詞族</span>
          <select id="m-add-option">${makeOptionList(cleanSide)}</select>
        </label>
        <label class="field">
          <span>(a) 繁中詞綴文字 或 (c) 純數值</span>
          <input type="text" id="m-add-text" placeholder="例：增加 150% 物理傷害，或直接輸入 150" />
        </label>
        <div class="checkbox-row">
          <label><input type="checkbox" id="m-add-desec" /> 褻瀆詞 (Desecrated)</label>
          <label><input type="checkbox" id="m-add-ess" /> 精髓詞 (Essence)</label>
        </div>
        <div class="modal-note">支援三種輸入：(a) 直接貼繁中詞、(b) 下拉揀詞族、(c) 揀完詞族只填數值。成功會自動推進稀有度同扣空位，可按「復原」還原。</div>
      `,
      `
        <button type="button" class="btn btn-sm" id="m-btn-cancel">取消</button>
        <button type="button" class="btn btn-primary btn-sm" id="m-btn-add-submit">加入裝備</button>
      `
    );

    const sideSel = $("m-add-side");
    const optSel = $("m-add-option");
    const tierSel = $("m-add-tier");

    sideSel.addEventListener("change", () => {
      optSel.innerHTML = makeOptionList(sideSel.value);
      tierSel.innerHTML = buildTierOptionsHtml(null, null, true);
    });
    optSel.addEventListener("change", () => {
      const a = (appState?.availableAffixes || []).find((x) => x.id === optSel.value);
      tierSel.innerHTML = buildTierOptionsHtml(a || null, null, true);
    });

    $("m-btn-cancel").addEventListener("click", closeModal);
    $("m-btn-add-submit").addEventListener("click", () => {
      const selectedOpt = optSel.options[optSel.selectedIndex];
      const optionFamily = selectedOpt?.dataset?.family || "";
      const optionText = selectedOpt?.dataset?.text || "";
      const optionSide = selectedOpt?.dataset?.side || "";
      const text = $("m-add-text").value.trim();
      const rawTier = tierSel.value;
      const tier = rawTier ? Number(rawTier) : null;

      send({
        type: "addMod",
        side: sideSel.value,
        text: text || optionText,
        tier,
        family: optionFamily || undefined,
        optionText: optSel.value ? optionText : undefined,
        optionSide: optSel.value ? optionSide : undefined,
        optionFamily: optSel.value ? optionFamily : undefined,
        isDesecrated: $("m-add-desec").checked,
        isEssence: $("m-add-ess").checked
      });
      closeModal();
    });
  }

  function openEditModModal(mod) {
    const affix = (appState?.availableAffixes || []).find((a) => a.family && a.family === mod.family);
    openModal(
      "editMod",
      `編輯詞綴：[${mod.side === "Prefix" ? "P" : "S"}]`,
      `
        <label class="field">
          <span>詞綴文字</span>
          <input type="text" id="m-edit-text" value="${escapeHtml(mod.text || "")}" />
        </label>
        <div class="modal-row">
          <label class="field">
            <span>Tier</span>
            <select id="m-edit-tier">${buildTierOptionsHtml(affix || null, mod.tier, true)}</select>
          </label>
          <label class="field">
            <span>詞族 Family（進階選填）</span>
            <input type="text" id="m-edit-family" value="${escapeHtml(mod.family || "")}" placeholder="例 LocalPhysicalDamagePercent" />
          </label>
        </div>
      `,
      `
        <button type="button" class="btn btn-sm" id="m-btn-cancel">取消</button>
        <button type="button" class="btn btn-primary btn-sm" id="m-btn-edit-save">儲存變更</button>
      `
    );
    $("m-btn-cancel").addEventListener("click", closeModal);
    $("m-btn-edit-save").addEventListener("click", () => {
      const text = $("m-edit-text").value.trim();
      if (!text) {
        showToast("詞綴文字唔可以空白", true);
        return;
      }
      const rawTier = $("m-edit-tier").value;
      send({
        type: "updateMod",
        index: mod.index,
        text,
        tier: rawTier ? Number(rawTier) : null,
        family: $("m-edit-family").value.trim() || undefined
      });
      closeModal();
    });
  }

  function openReplaceModModal(mod) {
    const sideAffixes = (appState?.availableAffixes || []).filter((a) => a.side === mod.side);
    const otherFracLocked = Boolean(appState?.item?.hasFractured && !mod.isFractured);
    const optHtml = `<option value="">（自行輸入新詞文字）</option>` + sideAffixes.map((a) =>
      `<option value="${escapeHtml(a.id)}" data-family="${escapeHtml(a.family || "")}" data-text="${escapeHtml(a.displayText || a.name)}">${escapeHtml(a.displayText || a.name)}</option>`
    ).join("");

    openModal(
      "replaceMod",
      `重鑄／替換詞綴（${mod.side === "Prefix" ? "前綴" : "後綴"}）`,
      `
        ${otherFracLocked ? `<div class="modal-note warn">⚠ 裝備已有其他破裂鎖定詞綴，遊戲內唔可以用 Forgemark 再重鑄；仍可用作混沌石手動替換記錄。</div>` : ""}
        <div class="modal-note">原詞綴：<strong>${escapeHtml(mod.text)}</strong></div>
        <label class="field">
          <span>從該側詞族選擇新詞（選填）</span>
          <select id="m-rep-option">${optHtml}</select>
        </label>
        <label class="field">
          <span>新詞綴文字（必填）</span>
          <input type="text" id="m-rep-text" placeholder="輸入替換後嘅詞綴文字…" />
        </label>
        <div class="modal-row">
          <label class="field">
            <span>新詞 Tier</span>
            <select id="m-rep-tier">${buildTierOptionsHtml(null, null, true)}</select>
          </label>
          <label class="field">
            <span>操作標籤</span>
            <input type="text" id="m-rep-action" value="${otherFracLocked ? "混沌石替換詞綴" : "Forgemark 重鑄替換"}" />
          </label>
        </div>
        <div class="checkbox-row">
          <label><input type="checkbox" id="m-rep-frac"${!otherFracLocked ? " checked" : ""} /> 同時標記為破裂鎖定（Fractured）</label>
        </div>
      `,
      `
        <button type="button" class="btn btn-sm" id="m-btn-cancel">取消</button>
        <button type="button" class="btn btn-primary btn-sm" id="m-btn-rep-save">原子替換</button>
      `
    );

    const optSel = $("m-rep-option");
    const txtInp = $("m-rep-text");
    const tierSel = $("m-rep-tier");
    optSel.addEventListener("change", () => {
      const a = sideAffixes.find((x) => x.id === optSel.value);
      if (a && !txtInp.value.trim()) txtInp.value = a.displayText || a.name;
      tierSel.innerHTML = buildTierOptionsHtml(a || null, null, true);
    });

    $("m-btn-cancel").addEventListener("click", closeModal);
    $("m-btn-rep-save").addEventListener("click", () => {
      const text = txtInp.value.trim();
      if (!text) {
        showToast("請輸入新詞綴文字", true);
        return;
      }
      const selectedOpt = optSel.options[optSel.selectedIndex];
      const rawTier = tierSel.value;
      send({
        type: "replaceMod",
        index: mod.index,
        text,
        tier: rawTier ? Number(rawTier) : null,
        family: selectedOpt?.dataset?.family || undefined,
        markFractured: $("m-rep-frac").checked,
        action: $("m-rep-action").value.trim() || undefined
      });
      closeModal();
    });
  }

  function openUpdateModal() {
    openModal("update", "檢查與安裝更新", "", "");
    renderUpdateModalBody();
  }

  function renderUpdateModalBody() {
    const upd = appState?.meta?.update || {};
    const curVer = appState?.meta?.version || "2.0.1";
    const statusMap = {
      idle: "待檢查",
      checking: "正在檢查 GitHub Release…",
      available: `發現新版本 v${upd.latestVersion || "?"}`,
      downloading: "正在下載更新並核對 SHA256…",
      staged: "下載及 SHA256 核對完成，可重啟套用",
      error: "檢查／下載更新時發生錯誤"
    };
    const bodyHtml = `
      <div class="modal-note">
        目前版本：<strong>v${escapeHtml(curVer)}</strong><br />
        狀態：<strong>${escapeHtml(statusMap[upd.status] || upd.status || "未知")}</strong>
        ${upd.message ? `<div style="margin-top:4px;color:var(--text-soft);">${escapeHtml(upd.message)}</div>` : ""}
      </div>
      ${upd.notes ? `<div class="field"><span>更新說明</span><pre class="report-pre" style="max-height:160px;min-height:80px;">${escapeHtml(upd.notes)}</pre></div>` : ""}
    `;
    const footHtml = `
      <button type="button" class="btn btn-sm" id="m-upd-check"${upd.status === "checking" || upd.status === "downloading" ? " disabled" : ""}>檢查更新</button>
      ${upd.status === "available" || upd.status === "error" ? `<button type="button" class="btn btn-primary btn-sm" id="m-upd-dl">下載並核對 SHA256</button>` : ""}
      ${upd.staged ? `<button type="button" class="btn btn-primary btn-sm" id="m-upd-apply">立即重啟並套用更新</button>` : ""}
      <button type="button" class="btn btn-sm" id="m-upd-close">關閉</button>
    `;
    $("modal-body").innerHTML = bodyHtml;
    $("modal-foot").innerHTML = footHtml;

    $("m-upd-check")?.addEventListener("click", () => send({ type: "checkUpdate" }));
    $("m-upd-dl")?.addEventListener("click", () => send({ type: "downloadUpdate" }));
    $("m-upd-apply")?.addEventListener("click", () => send({ type: "applyUpdate" }));
    $("m-upd-close")?.addEventListener("click", closeModal);
  }

  // ======================== EVENT BINDING ========================
  function bindStaticEvents() {
    // Global image error fallback (CSP-safe replacement for inline onerror)
    document.addEventListener("error", (e) => {
      const target = e.target;
      if (target && target.tagName === "IMG" && target.hasAttribute("data-icon-fallback")) {
        swapBrokenImageToSvg(target);
      }
    }, true);

    // Top bar actions
    $("btn-settings").addEventListener("click", openSettingsModal);
    $("btn-mode-max").addEventListener("click", () => send({ type: "setMode", mode: "MaxChance" }));
    $("btn-mode-cost").addEventListener("click", () => send({ type: "setMode", mode: "CostFirst" }));
    $("btn-paste-modal").addEventListener("click", () => openPasteModal(false));
    $("btn-sync-modal").addEventListener("click", () => openPasteModal(true));
    $("btn-fetch-prices").addEventListener("click", () => send({ type: "fetchPrices" }));
    $("btn-check-finished").addEventListener("click", () => send({ type: "checkFinished" }));
    $("btn-drawer").addEventListener("click", () => (ui.drawerOpen ? closeDrawer() : openDrawer()));
    $("btn-drawer-close").addEventListener("click", closeDrawer);
    $("drawer-backdrop").addEventListener("click", closeDrawer);
    $("btn-drawer-fetch").addEventListener("click", () => send({ type: "fetchPrices" }));
    $("btn-clip-watch").addEventListener("click", () => {
      send({ type: "toggleClipboardWatch", enabled: !Boolean(appState?.meta?.clipboardWatch) });
    });
    $("btn-update").addEventListener("click", openUpdateModal);

    // Clipboard strip
    $("btn-clip-sync").addEventListener("click", () => {
      if (!ui.pendingClip?.rawText) return;
      send({ type: "syncItem", text: ui.pendingClip.rawText });
      ui.pendingClip = null;
      renderClipboardStrip();
    });
    $("btn-clip-parse").addEventListener("click", () => {
      if (!ui.pendingClip?.rawText) return;
      send({ type: "parseItem", text: ui.pendingClip.rawText });
      ui.pendingClip = null;
      renderClipboardStrip();
    });
    $("btn-clip-dismiss").addEventListener("click", () => {
      ui.pendingClip = null;
      renderClipboardStrip();
      send({ type: "dismissClipboardPrompt" });
    });

    // Item actions & manual panel
    $("btn-undo").addEventListener("click", () => send({ type: "undo" }));
    $("btn-reset").addEventListener("click", () => send({ type: "reset" }));
    $("btn-manual-toggle").addEventListener("click", () => {
      ui.manualOpen = !ui.manualOpen;
      $("manual-panel").hidden = !ui.manualOpen;
      $("btn-manual-toggle").setAttribute("aria-expanded", ui.manualOpen ? "true" : "false");
      $("btn-manual-toggle").textContent = ui.manualOpen ? "⚙ 手動微調 ▴" : "⚙ 手動微調 ▾";
    });
    $("btn-manual-apply").addEventListener("click", () => {
      const ilvlRaw = $("man-ilvl").value.trim();
      const ilvlNum = ilvlRaw ? Number(ilvlRaw) : null;
      send({
        type: "setManualState",
        rarity: $("man-rarity").value,
        openPrefix: Number($("man-open-p").value) || 0,
        openSuffix: Number($("man-open-s").value) || 0,
        totalMods: Number($("man-total").value) || 0,
        itemLevel: ilvlNum && Number.isFinite(ilvlNum) && ilvlNum > 0 ? Math.round(ilvlNum) : null,
        classKey: $("man-classkey").value.trim() || null
      });
    });

    // Delegated item card clicks (existing mod quick menu & empty + slot)
    $("item-card-content").addEventListener("click", (e) => {
      const modBtn = e.target.closest("[data-mod-index]");
      if (modBtn) {
        e.stopPropagation();
        const idx = Number(modBtn.dataset.modIndex);
        if (ui.quickMenuModIndex === idx && !$("mod-quick-menu").hidden) {
          closeQuickMenu();
        } else {
          openQuickMenu(idx, modBtn);
        }
        return;
      }
      const addBtn = e.target.closest("[data-add-side]");
      if (addBtn) {
        openAddModModal(addBtn.dataset.addSide);
      }
    });

    // Quick menu actions
    $("mod-quick-menu").addEventListener("click", (e) => {
      const btn = e.target.closest("[data-qm-action]");
      if (!btn) return;
      const action = btn.dataset.qmAction;
      const idx = Number(btn.dataset.modIndex);
      const mod = (appState?.item?.mods || []).find((m) => m.index === idx);
      closeQuickMenu();
      if (!mod) return;

      if (action === "edit") openEditModModal(mod);
      else if (action === "replace") openReplaceModModal(mod);
      else if (action === "toggleFractured") send({ type: "toggleFractured", index: mod.index });
      else if (action === "remove") send({ type: "removeMod", index: mod.index, action: "移除詞綴（無效石／手動修正）" });
    });

    // Affix search & filter chips
    $("affix-search").addEventListener("input", (e) => {
      ui.affixSearch = e.target.value;
      if (appState) renderTargetPicker();
    });
    document.querySelector(".filter-bar").addEventListener("click", (e) => {
      const btn = e.target.closest(".filter-chip[data-filter]");
      if (!btn) return;
      ui.affixFilter = btn.dataset.filter;
      if (appState) renderTargetPicker();
    });

    // Selected targets chips strip events
    $("selected-chips").addEventListener("click", (e) => {
      const rm = e.target.closest("[data-remove-target]");
      if (rm) {
        send({ type: "toggleTarget", id: rm.dataset.removeTarget, checked: false });
      }
    });
    $("selected-chips").addEventListener("change", (e) => {
      const tierSel = e.target.closest("select[data-target-tier]");
      if (tierSel) {
        const raw = tierSel.value;
        send({ type: "setTargetTier", id: tierSel.dataset.targetTier, minTier: raw ? Number(raw) : null });
        return;
      }
      const probInp = e.target.closest("input[data-target-prob]");
      if (probInp) {
        const n = Number(probInp.value);
        if (Number.isFinite(n) && n > 0) send({ type: "setTargetProb", id: probInp.dataset.targetProb, probPct: n });
      }
    });
    $("selected-chips").addEventListener("keydown", (e) => {
      if (e.key === "Enter" && e.target.matches("input[data-target-prob]")) {
        e.target.blur();
      }
    });

    // Available affix list events
    $("target-list").addEventListener("change", (e) => {
      const tierSel = e.target.closest("select[data-target-tier]");
      if (tierSel) {
        e.stopPropagation();
        const raw = tierSel.value;
        send({ type: "setTargetTier", id: tierSel.dataset.targetTier, minTier: raw ? Number(raw) : null });
      }
    });
    $("target-list").addEventListener("click", (e) => {
      if (e.target.closest("select")) return;
      const row = e.target.closest("[data-toggle-target]");
      if (!row) return;
      const isChecked = row.dataset.checked === "true";
      send({ type: "toggleTarget", id: row.dataset.toggleTarget, checked: !isChecked });
    });
    $("target-list").addEventListener("keydown", (e) => {
      if (e.target.closest("select")) return;
      if (e.key === "Enter" || e.key === " ") {
        const row = e.target.closest("[data-toggle-target]");
        if (!row) return;
        e.preventDefault();
        send({ type: "toggleTarget", id: row.dataset.toggleTarget, checked: row.dataset.checked !== "true" });
      }
    });

    // Tabs switching
    document.querySelector(".tabs").addEventListener("click", (e) => {
      const btn = e.target.closest(".tab[data-tab]");
      if (!btn) return;
      ui.activeTab = btn.dataset.tab;
      if (appState) {
        renderTabsMeta();
        renderRightPanels();
      }
    });

    // Banners stack (toggle ilvl losses)
    $("banners-stack").addEventListener("click", (e) => {
      if (e.target.closest("#btn-toggle-losses")) {
        ui.lossesExpanded = !ui.lossesExpanded;
        renderBanners();
      }
    });

    // Right column delegated actions
    document.querySelector(".right-col").addEventListener("click", (e) => {
      const welcome = e.target.closest("[data-welcome-action]");
      if (welcome) {
        const act = welcome.dataset.welcomeAction;
        if (act === "paste") openPasteModal(false);
        else if (act === "prices") send({ type: "fetchPrices" });
        else if (act === "manual") {
          ui.manualOpen = true;
          $("manual-panel").hidden = false;
          $("btn-manual-toggle").setAttribute("aria-expanded", "true");
          $("btn-manual-toggle").textContent = "⚙ 手動微調 ▴";
          $("man-ilvl").focus();
        }
        return;
      }

      const altBtn = e.target.closest("[data-switch-alt-route]");
      if (altBtn) {
        e.stopPropagation();
        const routeId = altBtn.dataset.switchAltRoute;
        send({ type: "selectRoute", stepIndex: resolveStepIndexForActiveRoutes(routeId), routeId });
        return;
      }

      const routeCard = e.target.closest("[data-select-route]");
      if (routeCard) {
        const routeId = routeCard.dataset.selectRoute;
        send({ type: "selectRoute", stepIndex: resolveStepIndexForActiveRoutes(routeId), routeId });
        return;
      }

      const failBtn = e.target.closest("[data-toggle-fail]");
      if (failBtn) {
        const stepIdx = Number(failBtn.dataset.toggleFail);
        if (ui.expandedFailSteps.has(stepIdx)) ui.expandedFailSteps.delete(stepIdx);
        else ui.expandedFailSteps.add(stepIdx);
        renderRoadmapTab();
        return;
      }

      const fillBtn = e.target.closest("[data-fill-step]");
      if (fillBtn) {
        const stepIdx = Number(fillBtn.dataset.fillStep);
        const step = (appState?.plan?.steps || []).find((s) => s.index === stepIdx);
        const tgt = resolveTargetForStep(step);
        openAddModModal(tgt?.side || "Prefix", tgt?.family || "");
        return;
      }

      if (e.target.closest("#btn-trade-refresh")) {
        send({ type: "checkFinished" });
        return;
      }

      const openUrlBtn = e.target.closest("[data-open-url]");
      if (openUrlBtn && !openUrlBtn.disabled) {
        const url = openUrlBtn.dataset.openUrl;
        if (isAllowedExternalUrl(url)) {
          send({ type: "openUrl", url });
        } else {
          showToast("已阻擋非白名單連結", true);
        }
        return;
      }

      const copyBtn = e.target.closest("[data-copy-text]");
      if (copyBtn && !copyBtn.disabled) {
        send({ type: "copyText", text: copyBtn.dataset.copyText || "" });
        return;
      }

      if (e.target.closest("#btn-run-sim")) {
        send({ type: "runSimulation" });
        return;
      }

      if (e.target.closest("#btn-copy-report")) {
        send({ type: "copyText", text: appState?.textReport || "" });
      }
    });

    document.querySelector(".right-col").addEventListener("change", (e) => {
      const sel = e.target.closest("select[data-step-route-select]");
      if (sel) {
        const stepIndex = Number(sel.dataset.stepRouteSelect);
        send({ type: "selectRoute", stepIndex, routeId: sel.value || null });
      }
    });

    document.querySelector(".right-col").addEventListener("keydown", (e) => {
      if (e.key === "Enter" || e.key === " ") {
        const routeCard = e.target.closest("[data-select-route]");
        if (routeCard && !e.target.closest("button")) {
          e.preventDefault();
          const routeId = routeCard.dataset.selectRoute;
          send({ type: "selectRoute", stepIndex: resolveStepIndexForActiveRoutes(routeId), routeId });
        }
      }
    });

    // Prices drawer events
    $("pd-body").addEventListener("input", (e) => {
      const inp = e.target.closest("input.pd-input");
      if (inp) commitPriceInput(inp, false);
    });
    $("pd-body").addEventListener("blur", (e) => {
      const inp = e.target.closest("input.pd-input");
      if (inp) commitPriceInput(inp, true);
    }, true);
    $("pd-body").addEventListener("keydown", (e) => {
      if (e.key === "Enter" && e.target.matches("input.pd-input")) {
        e.target.blur();
      }
    });
    $("pd-body").addEventListener("toggle", (e) => {
      const det = e.target;
      if (det && det.matches("details[data-group-id]")) {
        const gid = det.dataset.groupId;
        if (det.open) ui.drawerCollapsedGroups.delete(gid);
        else ui.drawerCollapsedGroups.add(gid);
      }
    }, true);

    // Modal close events
    $("btn-modal-close").addEventListener("click", closeModal);
    $("modal-backdrop").addEventListener("click", (e) => {
      if (e.target === $("modal-backdrop")) closeModal();
    });

    // Close quick menu when clicking outside
    document.addEventListener("click", (e) => {
      if (ui.quickMenuModIndex === null) return;
      if (e.target.closest("#mod-quick-menu") || e.target.closest("[data-mod-index]")) return;
      closeQuickMenu();
    });

    // Singleton Material Hover Popover delegation
    document.addEventListener("mouseover", (e) => {
      const trigger = e.target.closest("[data-material-id]");
      if (!trigger) return;
      if (trigger === hoveredMaterialEl) return;
      hoveredMaterialEl = trigger;
      showMaterialTooltip(trigger);
    });
    document.addEventListener("mouseout", (e) => {
      if (!hoveredMaterialEl) return;
      const related = e.relatedTarget;
      if (related && hoveredMaterialEl.contains(related)) return;
      const nextTrigger = related ? related.closest?.("[data-material-id]") : null;
      if (nextTrigger && nextTrigger === hoveredMaterialEl) return;
      hideMaterialTooltip();
    });
    document.addEventListener("focusin", (e) => {
      const trigger = e.target.closest("[data-material-id]");
      if (!trigger) return;
      hoveredMaterialEl = trigger;
      showMaterialTooltip(trigger);
    });
    document.addEventListener("focusout", (e) => {
      if (!hoveredMaterialEl) return;
      const related = e.relatedTarget;
      if (related && hoveredMaterialEl.contains(related)) return;
      hideMaterialTooltip();
    });

    // Hide tooltip / reposition menu on scroll & resize
    window.addEventListener("scroll", () => {
      hideMaterialTooltip();
      if (ui.quickMenuModIndex !== null) closeQuickMenu();
    }, true);
    window.addEventListener("resize", () => {
      hideMaterialTooltip();
      if (ui.quickMenuModIndex !== null) closeQuickMenu();
    });

    // Global Escape key priority handler
    document.addEventListener("keydown", (e) => {
      if (e.key !== "Escape") return;
      if (!$("material-tooltip").hidden) {
        hideMaterialTooltip();
      } else if (!$("mod-quick-menu").hidden) {
        closeQuickMenu();
      } else if (!$("modal-backdrop").hidden) {
        closeModal();
      } else if (ui.drawerOpen) {
        closeDrawer();
      }
    });
  }

  // Boot safely once
  if (document.readyState === "loading") {
    document.addEventListener("DOMContentLoaded", initBridge, { once: true });
  } else {
    initBridge();
  }
})();
