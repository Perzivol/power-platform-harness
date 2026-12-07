// Code App Harness UI
(() => {
  const { el, icon, toast, timeAgo } = window.ui;
  const $ = (id) => document.getElementById(id);

  const STEPS = [
    { key: "dependencies", name: "Dependencies", glyph: 0xE7B8 },
    { key: "devServer", name: "Dev server", glyph: 0xE968 },
    { key: "host", name: "Power Apps host", glyph: 0xE753 },
    { key: "opening", name: "Open app window", glyph: 0xE8A7 },
  ];
  const FRAMEWORK_GLYPH = { React: 0xE943, Vue: 0xE943, Angular: 0xE943, Svelte: 0xE943 };

  const state = {
    projects: [],
    tools: [],
    session: { status: "idle", steps: {} },
    log: [],
    filter: "all",
    lastFolder: null,
  };

  // ───────────────────────── Views ─────────────────────────
  function showView(name) {
    document.querySelectorAll("main.page").forEach((p) => p.classList.toggle("hidden", p.id !== name));
    if (name === "session") renderSession();
  }
  window.showView = showView;

  // ───────────────────────── Home ─────────────────────────
  function renderTools() {
    const box = $("tools");
    box.replaceChildren();
    for (const t of state.tools) {
      const optional = t.name === "pa" || t.name === "pac";
      const cls = t.found ? "ok" : optional ? "" : "bad";
      const label = { node: "Node.js", npm: "npm", pa: "Power Apps CLI", pac: "PAC CLI" }[t.name] || t.name;
      box.append(el("span", { class: `pill ${cls}`, title: t.path || "Not found on PATH" },
        el("span", { class: "dot" }), `${label}${t.found && t.version ? " " + t.version.replace(/^v/, "v") : t.found ? "" : " · missing"}`));
    }
    const notices = $("notices");
    notices.replaceChildren();
    const node = state.tools.find((t) => t.name === "node");
    const pa = state.tools.find((t) => t.name === "pa");
    const pac = state.tools.find((t) => t.name === "pac");
    if (node && !node.found) {
      notices.append(notice("bad", 0xE783, "Node.js is not installed",
        "Install the LTS version from nodejs.org, then restart the harness.", "https://nodejs.org"));
    } else if (pa && !pa.found && !(pac && pac.found)) {
      notices.append(notice("info", 0xE946, "Power Apps CLI not found (optional)",
        "Projects that use the Power Apps Vite plugin run without it. For other projects install it: npm install --global @microsoft/power-apps-cli"));
    }
  }

  function notice(kind, glyph, title, text, link) {
    return el("div", { class: `notice ${kind}` }, icon(glyph),
      el("div", {}, el("b", {}, title), el("span", { class: "selectable" }, text),
        link ? el("div", { style: { marginTop: "8px" } },
          el("button", { class: "btn sm", onclick: () => host.call("shell.openExternal", { url: link }) }, "Open download page")) : null));
  }

  function renderProjects() {
    const grid = $("projects");
    grid.replaceChildren();
    $("projectCount").textContent = state.projects.length ? `${state.projects.length}` : "";
    if (!state.projects.length) {
      grid.append(el("div", { class: "empty", style: { gridColumn: "1 / -1" } },
        icon(0xE838), el("h3", {}, "No projects yet"),
        el("p", {}, "Open the folder of a Power Apps code app (the one with package.json and power.config.json)."),
        el("button", { class: "btn primary", onclick: addProject }, icon(0xE838), "Open project folder")));
      return;
    }
    state.projects.forEach((entry, i) => grid.append(projectCard(entry, i)));
  }

  function projectCard(entry, index) {
    const p = entry.project;
    const missing = !p.exists;
    const pills = [];
    if (p.environmentId) pills.push(el("span", { class: "pill accent", title: p.environmentId }, icon(0xE753), "Env " + p.environmentId.slice(0, 8)));
    else if (!missing) pills.push(el("span", { class: "pill warn", title: "Run `pa app init` in this folder" }, "Not initialized"));
    if (p.framework) pills.push(el("span", { class: "pill" }, p.framework));
    if (p.hasVitePlugin) pills.push(el("span", { class: "pill ok", title: "Local Play URL comes from the Vite plugin" }, "Vite plugin"));
    else if (!missing && p.hasPackageJson) pills.push(el("span", { class: "pill", title: "Uses `pa app run` to host" }, "CLI host"));
    if (p.connectionCount) pills.push(el("span", { class: "pill info" }, `${p.connectionCount} data source${p.connectionCount > 1 ? "s" : ""}`));
    if (missing) pills.push(el("span", { class: "pill bad" }, "Folder not found"));

    const card = el("div", {
      class: `card interactive project rise${missing ? " missing" : ""}`,
      style: { animationDelay: `${Math.min(index, 10) * 30}ms` },
      tabindex: 0,
      onclick: (e) => { if (!e.target.closest("button")) launch(entry.folder); },
      onkeydown: (e) => { if (e.key === "Enter") launch(entry.folder); },
    },
      el("div", { class: "top" },
        el("div", { class: "tile" }, String.fromCharCode(FRAMEWORK_GLYPH[p.framework] || 0xE943)),
        el("div", { class: "title-wrap" },
          el("h3", { title: p.name }, p.name),
          el("div", { class: "path", title: entry.folder }, entry.folder)),
        el("button", { class: "btn ghost sm icon-only menu-btn", title: "More", onclick: (e) => openMenu(e, entry) }, icon(0xE712))),
      el("div", { class: "meta" }, pills),
      el("div", { class: "foot" },
        el("span", { class: "faint", style: { fontSize: "12px" } }, "Opened " + timeAgo(entry.lastOpened)),
        el("div", { class: "spacer" }),
        el("button", { class: "btn primary sm", disabled: missing, onclick: () => launch(entry.folder) }, icon(0xE768), "Launch")));
    return card;
  }

  function openMenu(evt, entry) {
    evt.stopPropagation();
    closeMenu();
    const r = evt.currentTarget.getBoundingClientRect();
    const item = (glyph, text, fn, cls = "") => el("button", { class: cls, onclick: () => { closeMenu(); fn(); } }, icon(glyph), text);
    const menu = el("div", { class: "menu", id: "menu" },
      item(0xE713, "Launch settings…", () => openSettings(entry)),
      item(0xE838, "Show in Explorer", () => host.call("projects.reveal", { folder: entry.folder })),
      item(0xE943, "Open in VS Code", () => host.call("projects.openInEditor", { folder: entry.folder }).catch((e) => toast(e.message))),
      entry.project.environmentId && entry.project.appId
        ? item(0xE774, "Open published app in browser", () =>
          host.call("shell.openExternal", { url: publishedUrl(entry.project) }))
        : null,
      item(0xE74D, "Remove from list", async () => {
        state.projects = await host.call("projects.remove", { folder: entry.folder });
        renderProjects();
      }, "danger"));
    document.body.append(menu);
    const left = Math.min(r.right - 200, window.innerWidth - 220);
    menu.style.left = `${Math.max(12, left)}px`;
    menu.style.top = `${Math.min(r.bottom + 6, window.innerHeight - menu.offsetHeight - 12)}px`;
    setTimeout(() => document.addEventListener("click", closeMenu, { once: true }), 0);
  }
  function closeMenu() { document.getElementById("menu")?.remove(); }

  function publishedUrl(p) {
    const bases = { preprod: "https://apps.preprod.powerapps.com", test: "https://apps.test.powerapps.com", preview: "https://apps.preview.powerapps.com", usgov: "https://apps.gov.powerapps.us", gccmoderate: "https://apps.gov.powerapps.us", usgovhigh: "https://apps.high.powerapps.us", gcchigh: "https://apps.high.powerapps.us", usgovdod: "https://play.apps.appsplatform.us", dod: "https://play.apps.appsplatform.us", china: "https://apps.powerapps.cn", mooncake: "https://apps.powerapps.cn" };
    const base = bases[(p.region || "prod").toLowerCase()] || "https://apps.powerapps.com";
    return `${base}/play/e/${p.environmentId}/a/${p.appId}`;
  }

  function openSettings(entry) {
    const frag = $("settingsTpl").content.cloneNode(true);
    const scrim = frag.querySelector(".scrim");
    const s = entry.settings || {};
    scrim.querySelector(".settings-folder").textContent = entry.folder;
    scrim.querySelector("[name=autoInstall]").checked = s.autoInstall !== false;
    scrim.querySelector("[name=hideNavBar]").checked = s.hideNavBar !== false;
    scrim.querySelector("[name=devCommand]").value = s.devCommand || "";
    scrim.querySelector("[name=port]").value = s.port || "";
    const close = () => scrim.remove();
    scrim.addEventListener("click", (e) => { if (e.target === scrim) close(); });
    scrim.querySelector("[data-act=cancel]").onclick = close;
    scrim.querySelector("[data-act=save]").onclick = async () => {
      const settings = {
        autoInstall: scrim.querySelector("[name=autoInstall]").checked,
        hideNavBar: scrim.querySelector("[name=hideNavBar]").checked,
        devCommand: scrim.querySelector("[name=devCommand]").value.trim() || null,
        port: parseInt(scrim.querySelector("[name=port]").value, 10) || null,
      };
      try {
        const updated = await host.call("projects.saveSettings", { folder: entry.folder, settings });
        state.projects = state.projects.map((p) => (p.folder === entry.folder ? updated : p));
        renderProjects();
        toast("Settings saved");
        close();
      } catch (e) { toast(e.message); }
    };
    document.body.append(scrim);
    scrim.querySelector("[name=devCommand]").focus();
  }

  async function addProject() {
    try {
      const entry = await host.call("projects.add");
      if (!entry) return;
      state.projects = await host.call("projects.list");
      renderProjects();
      toast(`Added ${entry.project.name}`);
    } catch (e) { toast(e.message, 4500); }
  }

  // ───────────────────────── Session ─────────────────────────
  async function launch(folder) {
    state.lastFolder = folder;
    state.log = [];
    state.session = { status: "starting", steps: {}, project: state.projects.find((p) => p.folder === folder)?.project };
    renderConsole();
    showView("session");
    try {
      state.session = await host.call("session.start", { folder });
      renderSession();
    } catch (e) {
      state.session = { ...state.session, status: "failed", error: e.message };
      renderSession();
    }
  }

  function renderSession() {
    const s = state.session || {};
    const p = s.project || {};
    $("sessionName").textContent = p.name || "Code app";
    $("sessionFolder").textContent = p.folder || state.lastFolder || "";

    const pill = $("sessionPill");
    const map = {
      idle: ["", "Stopped"], starting: ["warn", "Starting…"], running: ["ok", "Running"], failed: ["bad", "Failed"],
    };
    const [cls, text] = map[s.status] || map.idle;
    pill.className = `pill ${cls}`;
    pill.replaceChildren(el("span", { class: "dot" }), text);

    const list = $("steps");
    list.replaceChildren();
    for (const step of STEPS) {
      const info = (s.steps || {})[step.key] || {};
      const st = info.state || "pending";
      const stateIcon = st === "running" ? el("span", { class: "spinner" })
        : st === "done" ? String.fromCharCode(0xE73E)
          : st === "failed" ? String.fromCharCode(0xE711)
            : st === "skipped" ? String.fromCharCode(0xE738)
              : String.fromCharCode(step.glyph);
      list.append(el("li", { class: st },
        el("span", { class: "state" }, stateIcon),
        el("div", {}, el("div", { class: "name" }, step.name),
          el("div", { class: "detail", title: info.detail || "" }, info.detail || (st === "pending" ? "Waiting" : "")))));
    }

    const err = $("sessionError");
    err.classList.toggle("hidden", s.status !== "failed");
    $("sessionErrorText").textContent = s.error || "";
    $("openApp").disabled = s.status !== "running";
    $("copyPlay").disabled = !s.playUrl;
    $("relaunch").classList.toggle("hidden", s.status !== "failed" && s.status !== "idle");
    $("stopSession").classList.toggle("hidden", s.status === "idle");
    const local = $("localUrl");
    local.textContent = s.localUrl || "—";
    local.dataset.url = s.localUrl || "";
  }

  function appendLog(line) {
    state.log.push(line);
    if (state.log.length > 4000) state.log.splice(0, state.log.length - 4000);
    const c = $("console");
    if (matchesFilter(line)) c.append(logNode(line));
    while (c.childElementCount > 4000) c.firstElementChild.remove();
    $("errCount").textContent = state.log.filter((l) => l.kind === "err").length;
    if ($("follow").checked) c.scrollTop = c.scrollHeight;
  }

  function matchesFilter(l) {
    return state.filter === "all" || (state.filter === "err" && l.kind === "err") || (state.filter === "sys" && l.source === "harness");
  }

  function logNode(l) {
    const cls = l.kind === "err" ? "err" : l.kind === "ok" ? "ok" : l.source === "harness" ? "sys" : "";
    return el("div", { class: `ln ${cls}` }, el("span", { class: "src" }, l.source.padEnd(7)), l.text);
  }

  function renderConsole() {
    const c = $("console");
    c.replaceChildren(...state.log.filter(matchesFilter).map(logNode));
    $("errCount").textContent = state.log.filter((l) => l.kind === "err").length;
    c.scrollTop = c.scrollHeight;
  }

  // ───────────────────────── Wiring ─────────────────────────
  $("addProject").onclick = addProject;
  $("backHome").onclick = async () => {
    showView("home");
    state.projects = await host.call("projects.list").catch(() => state.projects);
    renderProjects();
  };
  $("openApp").onclick = () => host.call("session.showApp").catch((e) => toast(e.message));
  $("stopSession").onclick = async () => {
    state.session = await host.call("session.stop");
    renderSession();
    toast("Stopped");
  };
  $("relaunch").onclick = () => state.lastFolder && launch(state.lastFolder);
  $("copyPlay").onclick = async () => {
    if (!state.session.playUrl) return;
    await host.call("shell.copy", { text: state.session.playUrl });
    toast("Local Play URL copied");
  };
  $("localUrl").onclick = (e) => {
    e.preventDefault();
    if (e.currentTarget.dataset.url) host.call("shell.openExternal", { url: e.currentTarget.dataset.url });
  };
  $("clearLog").onclick = async () => { state.log = []; await host.call("session.clearLog"); renderConsole(); };
  document.querySelectorAll("[data-filter]").forEach((chip) => {
    chip.onclick = () => {
      document.querySelectorAll("[data-filter]").forEach((c) => c.classList.toggle("active", c === chip));
      state.filter = chip.dataset.filter;
      renderConsole();
    };
  });
  document.addEventListener("keydown", (e) => {
    if (e.key === "Escape") { closeMenu(); document.querySelector(".scrim")?.remove(); }
    if (e.ctrlKey && e.key.toLowerCase() === "o") { e.preventDefault(); addProject(); }
  });

  host.on("session.log", appendLog);
  host.on("session.step", ({ step, state: st, detail }) => {
    state.session.steps = { ...(state.session.steps || {}), [step]: { state: st, detail } };
    renderSession();
  });
  host.on("session.state", (s) => {
    state.session = s;
    renderSession();
    if (s.status === "idle" && !$("session").classList.contains("hidden")) showView("home");
  });
  host.on("session.health", ({ ok }) => {
    if (state.session) state.session.healthy = ok;
  });
  host.on("view.session", async () => {
    state.session = await host.call("session.snapshot");
    state.log = await host.call("session.log");
    renderConsole();
    showView("session");
  });

  // ───────────────────────── Boot ─────────────────────────
  (async () => {
    if (!host.available) { renderProjects(); showView("home"); return; }
    const init = await host.call("app.init");
    state.tools = init.tools;
    state.projects = init.projects;
    state.session = init.session;
    renderTools();
    renderProjects();
    if (init.session && init.session.status !== "idle") {
      state.log = await host.call("session.log");
      renderConsole();
      showView("session");
    } else if (init.autoLaunch) {
      launch(init.autoLaunch);
    } else {
      window.appsBoot?.();
    }
  })().catch((e) => toast(e.message, 5000));
})();
