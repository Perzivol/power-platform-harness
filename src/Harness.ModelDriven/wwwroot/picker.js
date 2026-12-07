// Model-Driven Harness — environment picker
(() => {
  const { el, icon, toast, timeAgo } = window.ui;
  const $ = (id) => document.getElementById(id);

  const STATUS = {
    ready: { cls: "ok", text: "Ready" },
    checking: { cls: "", text: "Checking…", spin: true },
    appMissing: { cls: "warn", text: "App not installed" },
    noAccess: { cls: "bad", text: "No access" },
    signInRequired: { cls: "info", text: "Sign-in required" },
    error: { cls: "bad", text: "Couldn't check" },
    unknown: { cls: "", text: "Not checked" },
  };
  const UNAVAILABLE = new Set(["appMissing", "noAccess"]);

  const state = {
    snap: null,
    query: "",
    filter: "all",
    focusId: null,
    focusedOnce: false,
  };

  // ───────────────────────── Rendering ─────────────────────────
  function render() {
    const s = state.snap;
    if (!s) return;
    // Re-rendering replaces nodes; remember what had keyboard focus so it survives.
    const resumeHadFocus = document.activeElement?.id === "resumeBtn";
    renderInner(s);
    if (resumeHadFocus) document.getElementById("resumeBtn")?.focus({ preventScroll: true });
  }

  function renderInner(s) {
    document.documentElement.style.setProperty("--accent", s.app.accent || "#2563eb");

    // Signed out: the Microsoft sign-in screen is the whole page.
    const signedIn = !!s.user;
    $("header").classList.toggle("hidden", !signedIn || s.phase === "notConfigured");
    if (!signedIn || s.phase === "notConfigured") {
      $("banner").replaceChildren();
      $("pickerArea").classList.add("hidden");
      $("setup").classList.remove("hidden");
      renderSetup();
      return;
    }

    // Header
    const user = s.user;
    $("greeting").textContent = ui.greeting(user);
    $("eyebrow").replaceChildren(...[
      document.createTextNode(s.currentId ? "Switch environment" : "Choose environment"),
      s.demo ? el("span", { class: "pill accent demo-ribbon" }, "Demo mode") : null,
    ].filter(Boolean));
    const count = visibleItems(true).length;
    $("subtitle").textContent = count
      ? `Open ${s.app.displayName} in one of your ${count} environment${count === 1 ? "" : "s"}.`
      : `Open ${s.app.displayName} in any environment you have access to.`;
    $("userSlot").replaceChildren(ui.userChip(user, user.displayName ? user.userName : `${s.cloud} cloud`, [
      { glyph: 0xE72C, text: "Refresh environments", fn: () => refresh() },
      s.demo ? null : { glyph: 0xE748, text: "Switch account", fn: () => signIn(true) },
      "sep",
      { glyph: 0xF3B1, text: "Sign out", fn: signOut },
    ]));
    renderBanner();

    $("pickerArea").classList.remove("hidden");
    $("setup").classList.add("hidden");

    renderFilters();
    renderStatus();
    renderResume();
    renderGroups();
  }

  function renderBanner() {
    const s = state.snap;
    const box = $("banner");
    box.replaceChildren();
    if (s.phase === "error") {
      box.append(el("div", { class: "notice bad rise" }, icon(0xE783),
        el("div", { style: { flex: 1 } }, el("b", {}, "Couldn't load your environments"),
          el("span", { class: "selectable" }, s.error || "Unknown error"),
          s.items.length ? el("div", { class: "faint", style: { marginTop: "4px" } }, "Showing the last known list.") : null),
        el("button", { class: "btn sm", onclick: () => refresh() }, icon(0xE72C), "Retry")));
    }
  }

  function renderSetup() {
    const s = state.snap;
    const box = $("setup");
    box.replaceChildren();
    if (s.phase === "notConfigured") {
      box.append(el("div", { class: "panel setup rise" },
        el("div", {},
          el("div", { class: "eyebrow" }, "One-time setup"),
          el("h2", {}, "Connect the harness to Microsoft Entra ID"),
          el("p", { class: "muted" }, "Your administrator registers the harness once. Then everyone signs in with their Windows work account and sees only the environments they can access."),
          el("ol", {},
            el("li", {}, el("b", {}, "Register a public client app"), " with the Dynamics CRM ", el("span", { class: "mono" }, "user_impersonation"), " permission."),
            el("li", {}, el("b", {}, "Paste its client id"), " into ", el("span", { class: "mono" }, "appsettings.json"), " (auth › clientId) and set the app's unique name."),
            el("li", {}, el("b", {}, "Restart"), " the harness.")),
          el("div", { class: "row" },
            el("button", { class: "btn primary", onclick: () => host.call("docs.appRegistration") }, icon(0xE8A5), "Setup guide"),
            el("button", { class: "btn", onclick: () => host.call("config.open") }, icon(0xE713), "Open appsettings.json")),
          el("p", { class: "faint", style: { marginTop: "18px", fontSize: "12.5px" } },
            "Just looking? Start with ", el("span", { class: "mono" }, "--demo"), " to try it with sample environments.")),
        el("div", { class: "art" }, icon(0xE72E))));
    } else {
      box.append(ui.signInScreen({
        title: s.app.displayName,
        eyebrow: "Model-driven app",
        glyph: 0xE80A,
        subtitle: "Sign in with your work account to see the environments where you can open the app.",
        what: "the environments",
        remembered: s.remembered,
        busy: s.phase === "signingIn",
        error: s.signInError,
        demo: s.demo,
        onSignIn: signIn,
      }));
      if (s.phase !== "signingIn") document.getElementById("signInBtn")?.focus({ preventScroll: true });
    }
  }

  function renderFilters() {
    const items = visibleItems(true);
    const pinned = new Set(state.snap.prefs.pinned || []);
    const counts = {
      all: items.length,
      pinned: items.filter((e) => pinned.has(e.id)).length,
      ready: items.filter((e) => e.status === "ready").length,
      attention: items.filter((e) => UNAVAILABLE.has(e.status) || e.status === "error" || e.status === "signInRequired").length,
    };
    const defs = [["all", "All"], ["pinned", "Pinned"], ["ready", "Ready"], ["attention", "Unavailable"]];
    const box = $("filters");
    box.replaceChildren(...defs
      .filter(([k]) => k === "all" || counts[k] > 0 || state.filter === k)
      .map(([k, label]) => el("button", {
        class: `chip${state.filter === k ? " active" : ""}`,
        onclick: () => { state.filter = k; render(); },
      }, label, el("span", { class: "count" }, counts[k]))));
  }

  function renderStatus() {
    const s = state.snap;
    const box = $("statusText");
    box.replaceChildren();
    const checking = s.items.filter((e) => e.checking).length;
    const busy = { signingIn: "Signing in…", discovering: "Finding your environments…" }[s.phase]
      || (s.phase === "checking" && checking ? `Checking ${s.items.length - checking} of ${s.items.length}…` : null);
    if (busy) box.append(el("span", { class: "spinner" }), busy);
    else if (s.refreshedAt) box.append(`Updated ${timeAgo(s.refreshedAt)}`);
    $("refresh").disabled = !!busy;
  }

  function renderResume() {
    const s = state.snap;
    const box = $("resume");
    box.replaceChildren();
    if (state.query || state.filter !== "all") return;
    const current = s.currentId && s.items.find((e) => e.id === s.currentId);
    const last = current || (s.prefs.lastEnvironmentId && s.items.find((e) => e.id === s.prefs.lastEnvironmentId));
    if (!last) return;
    const label = current ? "Currently open" : "Continue where you left off";
    box.append(el("div", { class: "resume rise", style: { "--env": last.color } },
      el("div", { class: "swatch" }, String.fromCharCode(0xE80A)),
      el("div", { style: { flex: 1, minWidth: 0 } },
        el("div", { class: "label" }, label),
        el("div", { class: "name" }, last.friendlyName, last.label ? el("span", { class: "tag", style: { marginLeft: "10px", fontSize: "12px", color: last.color } }, last.label) : null),
        el("div", { class: "faint mono", style: { fontSize: "12px" } }, hostOf(last.url))),
      statusPill(last),
      current
        ? el("button", { class: "btn primary", id: "resumeBtn", onclick: () => host.call("env.back") }, icon(0xE72B), "Back to app")
        : el("button", { class: "btn primary", id: "resumeBtn", onclick: () => open(last, false) }, "Open", icon(0xE72A))));
  }

  function renderGroups() {
    const s = state.snap;
    const box = $("groups");
    const pinned = new Set(s.prefs.pinned || []);
    const items = visibleItems(false);

    if (!s.items.length && (s.phase === "signingIn" || s.phase === "discovering" || s.phase === "idle")) {
      box.replaceChildren(el("div", { class: "section-title" }, el("span", {}, "Loading"), el("span", { class: "line" })),
        el("div", { class: "grid" }, Array.from({ length: 8 }, () => el("div", { class: "skeleton skeleton-card" }))));
      return;
    }
    if (!items.length) {
      box.replaceChildren(el("div", { class: "empty rise", style: { marginTop: "24px" } }, icon(0xE721),
        el("h3", {}, s.items.length ? "No matching environments" : "No environments found"),
        el("p", {}, s.items.length ? "Try a different search or filter." : "Your account doesn't have access to any environment with this app. Ask your administrator for access.")));
      return;
    }

    const groups = new Map();
    const pinnedItems = items.filter((e) => pinned.has(e.id));
    if (pinnedItems.length && state.filter !== "pinned") groups.set("★ Pinned", pinnedItems);
    // Only group by region/group when groups are meaningful (≥3 environments on average);
    // otherwise many one-card rows waste space and a flat, alphabetical grid scans faster.
    const distinctGroups = new Set(items.map((e) => e.group || "Other")).size;
    const useGroups = distinctGroups > 1 && items.length / distinctGroups >= 3;
    for (const e of items) {
      if (pinnedItems.includes(e) && state.filter !== "pinned") continue;
      const g = state.filter === "pinned" ? "Pinned" : useGroups ? e.group || "Other" : "All environments";
      if (!groups.has(g)) groups.set(g, []);
      groups.get(g).push(e);
    }
    const ordered = [...groups.entries()].sort(([a], [b]) => (a.startsWith("★") ? -1 : b.startsWith("★") ? 1 : a.localeCompare(b)));
    const singleGroup = ordered.length === 1;

    let index = 0;
    box.replaceChildren(...ordered.map(([name, list]) => el("section", {},
      singleGroup && !name.startsWith("★") ? null
        : el("div", { class: "section-title" }, el("span", {}, name), el("span", { class: "line" }), el("span", { class: "faint" }, list.length)),
      el("div", { class: "grid" }, list.map((e) => envCard(e, pinned.has(e.id), index++))))));

    if (!state.focusedOnce) {
      state.focusedOnce = true;
      const target = document.getElementById("resumeBtn") || document.querySelector(".env:not(.unavailable)");
      target?.focus({ preventScroll: true });
    } else if (state.focusId && document.activeElement === document.body) {
      document.querySelector(`.env[data-id="${CSS.escape(state.focusId)}"]`)?.focus({ preventScroll: true });
    }
  }

  function envCard(e, isPinned, index) {
    const s = state.snap;
    const unavailable = UNAVAILABLE.has(e.status);
    return el("div", {
      class: `card interactive env rise${unavailable ? " unavailable" : ""}${e.id === s.prefs.lastEnvironmentId ? " last" : ""}${e.id === s.currentId ? " current" : ""}`,
      style: { "--env": e.color, animationDelay: `${Math.min(index, 14) * 22}ms` },
      tabindex: 0,
      "data-id": e.id,
      title: e.statusDetail || "",
      onclick: (ev) => { if (!ev.target.closest(".quick")) open(e, ev.ctrlKey); },
      onfocus: () => { state.focusId = e.id; },
    },
      el("div", { class: "head" },
        el("h3", { title: e.friendlyName }, e.friendlyName),
        el("div", { class: `quick${isPinned ? " has-pin" : ""}` },
          el("button", { title: "Open in new window (Ctrl+Enter)", onclick: () => open(e, true) }, String.fromCharCode(0xE8A7)),
          el("button", { class: isPinned ? "pinned" : "", title: isPinned ? "Unpin" : "Pin to top", onclick: () => pin(e, !isPinned) },
            String.fromCharCode(isPinned ? 0xE735 : 0xE734)))),
      el("div", { class: "host" }, hostOf(e.url)),
      el("div", { class: "foot" },
        statusPill(e),
        e.label ? el("span", { class: "tag" }, e.label) : null,
        e.isUserSysAdmin ? el("span", { class: "pill", title: "You are a System Administrator here" }, "Admin") : null,
        el("div", { class: "spacer" }),
        e.region ? el("span", { class: "faint", style: { fontSize: "11.5px" } }, e.region) : null));
  }

  function statusPill(e) {
    const key = e.checking && e.status === "checking" ? "checking" : e.status;
    const st = STATUS[key] || STATUS.unknown;
    return el("span", { class: `pill ${st.cls}` },
      st.spin ? el("span", { class: "spinner", style: { width: "10px", height: "10px", borderWidth: "1.5px" } }) : el("span", { class: "dot" }),
      st.text,
      e.checking && key !== "checking" ? el("span", { class: "spinner", style: { width: "9px", height: "9px", borderWidth: "1.5px", marginLeft: "2px" } }) : null);
  }

  // ───────────────────────── Data helpers ─────────────────────────
  function visibleItems(ignoreFilter) {
    const s = state.snap;
    const pinned = new Set(s.prefs.pinned || []);
    const q = state.query.trim().toLowerCase();
    return s.items
      .filter((e) => !(s.hideUnavailable && UNAVAILABLE.has(e.status)))
      .filter((e) => !q || [e.friendlyName, e.label, e.uniqueName, e.urlName, e.url, e.group, e.region]
        .some((v) => v && v.toLowerCase().includes(q)))
      .filter((e) => ignoreFilter || state.filter === "all"
        || (state.filter === "pinned" && pinned.has(e.id))
        || (state.filter === "ready" && e.status === "ready")
        || (state.filter === "attention" && (UNAVAILABLE.has(e.status) || e.status === "error" || e.status === "signInRequired")))
      .sort((a, b) => (UNAVAILABLE.has(a.status) - UNAVAILABLE.has(b.status)) || a.friendlyName.localeCompare(b.friendlyName));
  }

  const hostOf = (url) => { try { return new URL(url).host; } catch { return url; } };

  // ───────────────────────── Actions ─────────────────────────
  async function open(e, newWindow) {
    if (UNAVAILABLE.has(e.status)) {
      const ok = await confirmSheet(
        e.status === "appMissing" ? "App not installed here" : "You may not have access",
        `${e.statusDetail || ""} Open ${e.friendlyName} anyway?`, "Open anyway");
      if (!ok) return;
    }
    try { await host.call("env.open", { id: e.id, newWindow }); }
    catch (err) { toast(err.message, 4000); }
  }

  async function pin(e, pinned) {
    state.snap.prefs = await host.call("env.pin", { id: e.id, pinned });
    state.focusId = e.id;
    render();
  }

  async function refresh() {
    try { apply(await host.call("picker.refresh")); }
    catch (err) { toast(err.message, 4000); }
  }

  async function signOut() {
    try { state.focusedOnce = false; apply(await host.call("auth.signOut")); toast("Signed out"); }
    catch (err) { toast(err.message, 4000); }
  }

  async function signIn(selectAccount) {
    state.focusedOnce = false;
    try { apply(await host.call("auth.signIn", { selectAccount })); }
    catch (err) { toast(err.message, 4000); }
  }

  function confirmSheet(title, text, okText) {
    return new Promise((resolve) => {
      const done = (v) => { scrim.remove(); resolve(v); };
      const scrim = el("div", { class: "scrim", onclick: (ev) => { if (ev.target === scrim) done(false); } },
        el("div", { class: "sheet", role: "dialog" },
          el("h2", {}, title), el("p", { class: "muted" }, text),
          el("div", { class: "actions" },
            el("button", { class: "btn ghost", onclick: () => done(false) }, "Cancel"),
            el("button", { class: "btn primary", id: "sheetOk", onclick: () => done(true) }, okText))));
      document.body.append(scrim);
      $("sheetOk").focus();
    });
  }

  function apply(snap) {
    if (!snap) return;
    state.snap = snap;
    render();
  }

  // ───────────────────────── Keyboard ─────────────────────────
  function moveFocus(key) {
    const cards = [...document.querySelectorAll(".env")];
    const current = document.activeElement?.closest?.(".env");
    if (!cards.length) return;
    if (!current) { cards[0].focus(); return; }
    const i = cards.indexOf(current);
    if (key === "ArrowRight") return cards[Math.min(i + 1, cards.length - 1)].focus();
    if (key === "ArrowLeft") return cards[Math.max(i - 1, 0)].focus();
    const r = current.getBoundingClientRect();
    const cx = r.left + r.width / 2;
    const candidates = cards.filter((c) => {
      const cr = c.getBoundingClientRect();
      return key === "ArrowDown" ? cr.top > r.top + 4 : cr.top < r.top - 4;
    });
    if (!candidates.length) return;
    const rowTop = key === "ArrowDown"
      ? Math.min(...candidates.map((c) => c.getBoundingClientRect().top))
      : Math.max(...candidates.map((c) => c.getBoundingClientRect().top));
    const row = candidates.filter((c) => Math.abs(c.getBoundingClientRect().top - rowTop) < 4);
    row.sort((a, b) => Math.abs(a.getBoundingClientRect().left + a.offsetWidth / 2 - cx) - Math.abs(b.getBoundingClientRect().left + b.offsetWidth / 2 - cx));
    row[0].focus();
    row[0].scrollIntoView({ block: "nearest", behavior: "smooth" });
  }

  document.addEventListener("keydown", (ev) => {
    const inSearch = ev.target === $("search");
    if (ev.key === "/" && !inSearch) { ev.preventDefault(); $("search").focus(); return; }
    if (ev.key === "Escape") {
      if (document.querySelector(".scrim")) return;
      document.getElementById("menu")?.remove();
      if (state.query) { $("search").value = ""; state.query = ""; render(); }
      else if (state.snap?.currentId) host.call("env.back");
      return;
    }
    if (ev.ctrlKey && ev.key.toLowerCase() === "r") { ev.preventDefault(); if (state.snap?.user) refresh(); return; }
    if (inSearch && (ev.key === "ArrowDown" || ev.key === "Enter")) {
      const first = document.querySelector(".env:not(.unavailable)") || document.querySelector(".env");
      if (ev.key === "Enter" && first) { const e = state.snap.items.find((x) => x.id === first.dataset.id); if (e) open(e, ev.ctrlKey); }
      else first?.focus();
      ev.preventDefault();
      return;
    }
    const card = ev.target.closest?.(".env");
    if (!card) return;
    if (ev.key.startsWith("Arrow")) { ev.preventDefault(); moveFocus(ev.key); }
    else if (ev.key === "Enter") {
      ev.preventDefault();
      const e = state.snap.items.find((x) => x.id === card.dataset.id);
      if (e) open(e, ev.ctrlKey);
    }
  });

  $("search").addEventListener("input", (ev) => { state.query = ev.target.value; render(); });
  $("refresh").onclick = () => refresh();

  // ───────────────────────── Host events ─────────────────────────
  host.on("catalog.changed", apply);
  host.on("env.updated", (env) => {
    if (!state.snap) return;
    const i = state.snap.items.findIndex((e) => e.id === env.id);
    if (i >= 0) state.snap.items[i] = env;
    if (!state._pending) {
      state._pending = true;
      requestAnimationFrame(() => { state._pending = false; render(); });
    }
  });
  host.on("picker.shown", ({ currentId }) => {
    if (state.snap) state.snap.currentId = currentId;
    state.focusedOnce = false;
    render();
  });

  setInterval(() => state.snap && renderStatus(), 30000);

  (async () => {
    if (!host.available) return;
    apply(await host.call("picker.init"));
  })().catch((e) => toast(e.message, 5000));
})();
