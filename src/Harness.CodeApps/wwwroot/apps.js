// Code App Harness — sign in with Microsoft, then every code app you can open.
(() => {
  const { el, icon, toast, timeAgo } = window.ui;
  const $ = (id) => document.getElementById(id);

  const state = {
    snap: null,
    query: "",
    env: "all",
    filter: "all",
    focusedOnce: false,
    focusId: null,
  };

  const visible = (id) => !$(id).classList.contains("hidden");

  // ───────────────────────── Rendering ─────────────────────────
  function render() {
    const s = state.snap;
    if (!s) return;
    const devOrSession = visible("home") || visible("session");
    if (!s.user || s.phase === "notConfigured") {
      if (!devOrSession) window.showView("signin");
      renderSignIn();
      return;
    }
    if (!devOrSession) window.showView("apps");
    const hadResumeFocus = document.activeElement?.id === "appResumeBtn";
    renderApps();
    if (hadResumeFocus) $("appResumeBtn")?.focus({ preventScroll: true });
  }

  function renderSignIn() {
    const s = state.snap;
    const box = $("signinBox");
    if (s.phase === "notConfigured") {
      box.replaceChildren(el("div", { class: "panel setup rise" },
        el("div", {},
          el("div", { class: "eyebrow" }, "One-time setup"),
          el("h2", {}, "Connect the harness to Microsoft Entra ID"),
          el("p", { class: "muted" }, "Your administrator registers the harness once. Then everyone signs in with their work account and sees only the code apps shared with them."),
          el("ol", {},
            el("li", {}, el("b", {}, "Register a public client app"), " with Dynamics CRM ", el("span", { class: "mono" }, "user_impersonation"),
              " and Power Platform API ", el("span", { class: "mono" }, "PowerApps.Apps.Read"), "."),
            el("li", {}, el("b", {}, "Paste its client id"), " into ", el("span", { class: "mono" }, "appsettings.json"), " (auth › clientId)."),
            el("li", {}, el("b", {}, "Restart"), " the harness.")),
          el("div", { class: "row" },
            el("button", { class: "btn primary", onclick: () => host.call("docs.appRegistration") }, icon(0xE8A5), "Setup guide"),
            el("button", { class: "btn", onclick: () => host.call("config.open") }, icon(0xE713), "Open appsettings.json"),
            s.localDev ? el("button", { class: "btn ghost", onclick: () => window.showView("home") }, icon(0xE943), "Local development") : null),
          el("p", { class: "faint", style: { marginTop: "18px", fontSize: "12.5px" } },
            "Just looking? Start with ", el("span", { class: "mono" }, "--demo"), " to try it with sample apps.")),
        el("div", { class: "art" }, icon(0xE943))));
      return;
    }
    box.replaceChildren(ui.signInScreen({
      title: s.displayName,
      eyebrow: "Power Apps · Code apps",
      glyph: 0xE943,
      subtitle: "Sign in with your work account to see every code app that has been shared with you, in every environment.",
      what: "the apps",
      remembered: s.remembered,
      busy: s.phase === "signingIn",
      error: s.signInError,
      demo: s.demo,
      onSignIn: signIn,
    }));
    if (s.localDev) {
      box.querySelector(".signin-card").append(el("div", { class: "signin-dev" },
        el("button", { class: "btn ghost sm", onclick: () => window.showView("home") }, icon(0xE943), "Developer? Run a local project instead")));
    }
    if (s.phase !== "signingIn" && visible("signin")) $("signInBtn")?.focus({ preventScroll: true });
  }

  function renderApps() {
    const s = state.snap;
    const user = s.user;
    $("appsGreeting").textContent = ui.greeting(user);
    $("appsEyebrow").replaceChildren(...[document.createTextNode(onlyCodeApps() ? "Power Apps · Code apps" : "Power Apps"),
      s.demo ? el("span", { class: "pill accent demo-ribbon" }, "Demo mode") : null].filter(Boolean));
    const n = s.items.length;
    const envCount = new Set(s.items.map((a) => a.environmentId)).size;
    $("appsSubtitle").textContent = n
      ? `${n} ${onlyCodeApps() ? "code app" : "app"}${n === 1 ? "" : "s"} shared with you across ${envCount} environment${envCount === 1 ? "" : "s"}.`
      : busy() ? "Finding the apps shared with you…" : "Apps that are shared with you show up here.";
    $("toLocalDev").classList.toggle("hidden", !s.localDev);
    $("appsUser").replaceChildren(ui.userChip(user, user.displayName ? user.userName : `${s.cloud} cloud`, [
      { glyph: 0xE72C, text: "Refresh apps", fn: refresh },
      s.demo ? null : { glyph: 0xE748, text: "Switch account", fn: () => signIn(true) },
      s.localDev ? { glyph: 0xE943, text: "Local development", fn: () => window.showView("home") } : null,
      "sep",
      { glyph: 0xF3B1, text: "Sign out", fn: signOut },
    ]));

    renderBanner();
    renderEnvFilter();
    renderChips();
    renderStatus();
    renderResume();
    renderRecent();
    renderGroups();
  }

  function renderBanner() {
    const s = state.snap;
    const box = $("appsBanner");
    box.replaceChildren();
    if (s.phase === "error") {
      box.append(el("div", { class: "notice bad rise" }, icon(0xE783),
        el("div", { style: { flex: 1 } }, el("b", {}, "Couldn't load your apps"), el("span", { class: "selectable" }, s.error || "Unknown error"),
          s.items.length ? el("div", { class: "faint", style: { marginTop: "4px" } }, "Showing the last known list.") : null),
        el("button", { class: "btn sm", onclick: refresh }, icon(0xE72C), "Retry")));
    }
    const problems = (s.problems || []).filter((p) => !p.noAccess);
    if (problems.length && !busy()) {
      box.append(el("details", { class: "notice info rise problems" }, icon(0xE946),
        el("div", { style: { flex: 1 } },
          el("summary", {}, el("b", {}, `${problems.length} environment${problems.length === 1 ? "" : "s"} couldn't be searched`),
            el("span", { class: "faint" }, " · details")),
          el("ul", {}, problems.map((p) => el("li", {}, el("b", {}, p.environment), ": ", el("span", { class: "selectable" }, p.message)))))));
    }
  }

  function renderEnvFilter() {
    const s = state.snap;
    const sel = $("envFilter");
    const counts = new Map();
    s.items.forEach((a) => counts.set(a.environmentId, (counts.get(a.environmentId) || 0) + 1));
    const envs = s.environments.filter((e) => counts.has(e.id)).sort((a, b) => a.name.localeCompare(b.name));
    if (state.env !== "all" && !counts.has(state.env)) state.env = "all";
    sel.replaceChildren(
      el("option", { value: "all" }, `All environments (${envs.length})`),
      ...envs.map((e) => el("option", { value: e.id }, `${e.name} (${counts.get(e.id)})`)));
    sel.value = state.env;
    sel.parentElement.classList.toggle("hidden", envs.length < 2);
  }

  function renderChips() {
    const items = filtered(true);
    const pinned = new Set(state.snap.prefs.pinned || []);
    const recent = state.snap.prefs.recent || {};
    const counts = { all: items.length, pinned: items.filter((a) => pinned.has(a.id)).length, recent: items.filter((a) => recent[a.id]).length };
    const defs = [["all", "All"], ["pinned", "Pinned"], ["recent", "Recent"]];
    $("appChips").replaceChildren(...defs
      .filter(([k]) => k === "all" || counts[k] > 0 || state.filter === k)
      .map(([k, label]) => el("button", { class: `chip${state.filter === k ? " active" : ""}`, onclick: () => { state.filter = k; render(); } },
        label, el("span", { class: "count" }, counts[k]))));
  }

  function renderStatus() {
    const s = state.snap;
    const box = $("appsStatus");
    box.replaceChildren();
    const p = s.progress || { done: 0, total: 0 };
    const text = { signingIn: "Signing in…", discovering: "Finding your environments…" }[s.phase]
      || (s.phase === "loading" ? `Searching ${p.done} of ${p.total} environments…` : null);
    if (text) box.append(el("span", { class: "spinner" }), text);
    else if (s.refreshedAt) box.append(`Updated ${timeAgo(s.refreshedAt)}`);
    $("appsRefresh").disabled = !!text;
  }

  function renderResume() {
    const s = state.snap;
    const box = $("appsResume");
    box.replaceChildren();
    const current = s.currentAppId && s.items.find((a) => a.id === s.currentAppId);
    if (!current || state.query) return;
    box.append(el("div", { class: "resume rise", style: { "--env": current.environmentColor } },
      appTile(current, 46),
      el("div", { style: { flex: 1, minWidth: 0 } },
        el("div", { class: "label" }, "Currently open"),
        el("div", { class: "name" }, current.displayName),
        el("div", { class: "faint", style: { fontSize: "12.5px" } }, current.environmentName)),
      el("button", { class: "btn ghost", onclick: closeCurrent }, "Close"),
      el("button", { class: "btn primary", id: "appResumeBtn", onclick: () => host.call("apps.back") }, icon(0xE72B), "Back to app")));
  }

  function renderRecent() {
    const s = state.snap;
    const box = $("appsRecent");
    box.replaceChildren();
    if (state.query || state.filter !== "all" || state.env !== "all") return;
    const recent = s.prefs.recent || {};
    const list = s.items.filter((a) => recent[a.id] && a.id !== s.currentAppId)
      .sort((a, b) => new Date(recent[b.id]) - new Date(recent[a.id])).slice(0, 6);
    if (list.length < 2) return;
    box.append(el("div", { class: "section-title" }, el("span", {}, "Jump back in"), el("span", { class: "line" })),
      el("div", { class: "recent-row" }, list.map((a) => el("button", {
        class: "recent rise", style: { "--env": a.environmentColor }, title: `${a.displayName} · ${a.environmentName}`,
        onclick: (ev) => open(a, ev.ctrlKey),
      }, appTile(a, 34), el("div", { class: "txt" }, el("b", {}, a.displayName), el("span", {}, `Opened ${timeAgo(recent[a.id])}`))))));
  }

  function renderGroups() {
    const s = state.snap;
    const box = $("appsGroups");
    const items = filtered(false);
    const pinned = new Set(s.prefs.pinned || []);

    if (!s.items.length && busy()) {
      box.replaceChildren(el("div", { class: "section-title" }, el("span", {}, "Loading"), el("span", { class: "line" })),
        el("div", { class: "grid" }, Array.from({ length: 6 }, () => el("div", { class: "skeleton app-skeleton" }))));
      return;
    }
    if (!items.length) {
      const none = !s.items.length;
      box.replaceChildren(el("div", { class: "empty rise", style: { marginTop: "24px" } }, icon(none ? 0xE943 : 0xE721),
        el("h3", {}, none ? `No ${onlyCodeApps() ? "code apps" : "apps"} shared with you yet` : "No matching apps"),
        el("p", {}, none
          ? "When someone shares a code app with you, or you publish one with pa app push, it appears here."
          : "Try a different search, filter or environment."),
        none && s.localDev ? el("button", { class: "btn", style: { marginTop: "14px" }, onclick: () => window.showView("home") }, icon(0xE943), "Run a local project") : null));
      return;
    }

    const groups = new Map();
    const pinnedItems = state.filter === "all" ? items.filter((a) => pinned.has(a.id)) : [];
    if (pinnedItems.length) groups.set("★ Pinned", pinnedItems);
    const byEnv = state.env === "all" && new Set(items.map((a) => a.environmentId)).size > 1;
    for (const a of items) {
      if (pinnedItems.includes(a)) continue;
      const g = byEnv ? a.environmentName : "Apps";
      if (!groups.has(g)) groups.set(g, []);
      groups.get(g).push(a);
    }
    const ordered = [...groups.entries()].sort(([a], [b]) => (a.startsWith("★") ? -1 : b.startsWith("★") ? 1 : a.localeCompare(b)));
    let index = 0;
    box.replaceChildren(...ordered.map(([name, list]) => el("section", {},
      ordered.length === 1 && !name.startsWith("★") ? null
        : el("div", { class: "section-title" },
          name.startsWith("★") ? null : el("span", { class: "env-dot", style: { background: list[0].environmentColor } }),
          el("span", {}, name), el("span", { class: "line" }), el("span", { class: "faint" }, list.length)),
      el("div", { class: "grid" }, list.map((a) => appCard(a, pinned.has(a.id), index++))))));

    if (!state.focusedOnce) {
      state.focusedOnce = true;
      ($("appResumeBtn") || document.querySelector(".app-card"))?.focus({ preventScroll: true });
    } else if (state.focusId && document.activeElement === document.body) {
      document.querySelector(`.app-card[data-id="${CSS.escape(state.focusId)}"]`)?.focus({ preventScroll: true });
    }
  }

  function appTile(a, size) {
    const bg = a.backgroundColor && /^#|^rgb/i.test(a.backgroundColor) ? a.backgroundColor : null;
    const tile = el("div", { class: "app-tile", style: { width: `${size}px`, height: `${size}px`, "--tile": bg || a.environmentColor } },
      el("span", {}, ui.initials(a.displayName)));
    if (a.imageUrl) {
      const img = el("img", { src: a.imageUrl, alt: "", loading: "lazy", referrerpolicy: "no-referrer" });
      img.onerror = () => img.remove();
      tile.append(img);
    }
    return tile;
  }

  function appCard(a, isPinned, index) {
    const s = state.snap;
    return el("div", {
      class: `card interactive app-card rise${a.id === s.currentAppId ? " current" : ""}`,
      style: { "--env": a.environmentColor, animationDelay: `${Math.min(index, 14) * 22}ms` },
      tabindex: 0, "data-id": a.id,
      onclick: (ev) => { if (!ev.target.closest(".quick")) open(a, ev.ctrlKey); },
      onfocus: () => { state.focusId = a.id; },
    },
      el("div", { class: "head" },
        appTile(a, 44),
        el("div", { class: "title" }, el("h3", { title: a.displayName }, a.displayName),
          el("div", { class: "owner" }, a.owner ? `by ${a.owner}` : a.appType || "")),
        el("div", { class: `quick${isPinned ? " has-pin" : ""}` },
          el("button", { title: "Open in new window (Ctrl+Enter)", onclick: () => open(a, true) }, String.fromCharCode(0xE8A7)),
          el("button", { class: isPinned ? "pinned" : "", title: isPinned ? "Unpin" : "Pin to top", onclick: () => pin(a, !isPinned) },
            String.fromCharCode(isPinned ? 0xE735 : 0xE734)))),
      el("p", { class: "desc" }, a.description || "No description."),
      el("div", { class: "foot" },
        el("span", { class: "env-tag", title: a.environmentName }, a.environmentName),
        el("div", { class: "spacer" }),
        a.lastModified ? el("span", { class: "faint", style: { fontSize: "11.5px", whiteSpace: "nowrap" } }, `Updated ${timeAgo(a.lastModified)}`) : null));
  }

  // ───────────────────────── Data ─────────────────────────
  const busy = () => ["signingIn", "discovering", "loading"].includes(state.snap?.phase);
  const onlyCodeApps = () => (state.snap.appTypes || []).length === 1 && state.snap.appTypes[0].toLowerCase() === "codeapp";

  function filtered(ignoreFilter) {
    const s = state.snap;
    const pinned = new Set(s.prefs.pinned || []);
    const recent = s.prefs.recent || {};
    const q = state.query.trim().toLowerCase();
    return s.items
      .filter((a) => state.env === "all" || a.environmentId === state.env)
      .filter((a) => !q || [a.displayName, a.description, a.environmentName, a.owner].some((v) => v && v.toLowerCase().includes(q)))
      .filter((a) => ignoreFilter || state.filter === "all"
        || (state.filter === "pinned" && pinned.has(a.id))
        || (state.filter === "recent" && recent[a.id]))
      .sort((a, b) => state.filter === "recent"
        ? new Date(recent[b.id]) - new Date(recent[a.id])
        : a.displayName.localeCompare(b.displayName) || a.environmentName.localeCompare(b.environmentName));
  }

  // ───────────────────────── Actions ─────────────────────────
  async function open(a, newWindow) {
    try {
      await host.call("apps.open", { id: a.id, newWindow });
      state.snap.prefs.recent = { ...(state.snap.prefs.recent || {}), [a.id]: new Date().toISOString() };
      if (!newWindow) state.snap.currentAppId = a.id;
    } catch (err) { toast(err.message, 4000); }
  }
  async function closeCurrent() { apply(await host.call("apps.close")); }
  async function pin(a, pinned) {
    state.snap.prefs = await host.call("apps.pin", { id: a.id, pinned });
    state.focusId = a.id;
    render();
  }
  async function refresh() {
    try { apply(await host.call("catalog.refresh")); } catch (err) { toast(err.message, 4000); }
  }
  async function signIn(selectAccount) {
    state.focusedOnce = false;
    try { apply(await host.call("auth.signIn", { selectAccount })); } catch (err) { toast(err.message, 4000); }
  }
  async function signOut() {
    try { apply(await host.call("auth.signOut")); toast("Signed out"); } catch (err) { toast(err.message, 4000); }
  }
  function apply(snap) {
    if (!snap) return;
    state.snap = snap;
    render();
  }

  // ───────────────────────── Keyboard ─────────────────────────
  function moveFocus(key) {
    const cards = [...document.querySelectorAll(".app-card")];
    const current = document.activeElement?.closest?.(".app-card");
    if (!cards.length) return;
    if (!current) { cards[0].focus(); return; }
    const i = cards.indexOf(current);
    if (key === "ArrowRight") return cards[Math.min(i + 1, cards.length - 1)].focus();
    if (key === "ArrowLeft") return cards[Math.max(i - 1, 0)].focus();
    const r = current.getBoundingClientRect();
    const cx = r.left + r.width / 2;
    const cand = cards.filter((c) => (key === "ArrowDown" ? c.getBoundingClientRect().top > r.top + 4 : c.getBoundingClientRect().top < r.top - 4));
    if (!cand.length) return;
    const tops = cand.map((c) => c.getBoundingClientRect().top);
    const rowTop = key === "ArrowDown" ? Math.min(...tops) : Math.max(...tops);
    const row = cand.filter((c) => Math.abs(c.getBoundingClientRect().top - rowTop) < 4);
    row.sort((a, b) => Math.abs(a.getBoundingClientRect().left + a.offsetWidth / 2 - cx) - Math.abs(b.getBoundingClientRect().left + b.offsetWidth / 2 - cx));
    row[0].focus();
    row[0].scrollIntoView({ block: "nearest", behavior: "smooth" });
  }

  document.addEventListener("keydown", (ev) => {
    if (!visible("apps")) return;
    const inSearch = ev.target === $("appSearch");
    if (ev.key === "/" && !inSearch) { ev.preventDefault(); $("appSearch").focus(); return; }
    if (ev.ctrlKey && ev.key.toLowerCase() === "r") { ev.preventDefault(); refresh(); return; }
    if (ev.key === "Escape") {
      if (document.querySelector(".scrim")) return;
      document.getElementById("menu")?.remove();
      if (state.query) { $("appSearch").value = ""; state.query = ""; render(); }
      else if (state.snap?.currentAppId) host.call("apps.back");
      return;
    }
    if (inSearch && (ev.key === "ArrowDown" || ev.key === "Enter")) {
      const first = document.querySelector(".app-card");
      if (ev.key === "Enter" && first) { const a = state.snap.items.find((x) => x.id === first.dataset.id); if (a) open(a, ev.ctrlKey); }
      else first?.focus();
      ev.preventDefault();
      return;
    }
    const card = ev.target.closest?.(".app-card");
    if (!card) return;
    if (ev.key.startsWith("Arrow")) { ev.preventDefault(); moveFocus(ev.key); }
    else if (ev.key === "Enter") {
      ev.preventDefault();
      const a = state.snap.items.find((x) => x.id === card.dataset.id);
      if (a) open(a, ev.ctrlKey);
    }
  });

  $("appSearch").addEventListener("input", (ev) => { state.query = ev.target.value; render(); });
  $("envFilter").addEventListener("change", (ev) => { state.env = ev.target.value; render(); });
  $("appsRefresh").onclick = refresh;
  $("toLocalDev").onclick = () => window.showView("home");
  $("backToApps").onclick = () => { window.showView(state.snap?.user ? "apps" : "signin"); render(); };

  host.on("catalog.changed", (snap) => {
    state.snap = snap;
    if (!state._pending) {
      state._pending = true;
      requestAnimationFrame(() => { state._pending = false; render(); });
    }
  });
  host.on("view.apps", ({ currentAppId }) => {
    if (state.snap) state.snap.currentAppId = currentAppId;
    state.focusedOnce = false;
    window.showView(state.snap?.user ? "apps" : "signin");
    render();
  });
  setInterval(() => state.snap?.user && visible("apps") && renderStatus(), 30000);

  // Called by app.js once it knows no local dev session needs the window.
  window.appsBoot = async () => {
    const snap = await host.call("catalog.init");
    $("backToApps").classList.toggle("hidden", false);
    state.snap = snap;
    window.showView(snap.user ? "apps" : "signin");
    render();
  };
  // The dev pages' "Your apps" button is useful only once the catalog is known.
  host.available && host.call("catalog.init").then((snap) => {
    if (!state.snap) state.snap = snap;
    $("backToApps").classList.remove("hidden");
  }).catch(() => {});
})();
