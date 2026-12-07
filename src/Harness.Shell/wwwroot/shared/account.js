// Shared account UI: the "Sign in with Microsoft" screen, the user chip and its menu.
(() => {
  const { el, icon, initials } = window.ui;

  const msLogo = () => el("span", { class: "ms-logo" }, el("i"), el("i"), el("i"), el("i"));
  const firstName = (u) => (u?.displayName || u?.userName || "").split(/[\s@.]/)[0];

  /**
   * opts: { title, eyebrow, glyph, subtitle, what, remembered, busy, error, demo, onSignIn(selectAccount) }
   *  - remembered: { userName, displayName } of the last account → "Continue as …"
   *  - what: what the user will see after signing in ("the code apps", "the environments")
   */
  function signInScreen(opts) {
    const r = opts.remembered;
    const busy = !!opts.busy;
    const label = busy ? "Signing in…" : r ? `Continue as ${firstName(r)}` : "Sign in with Microsoft";

    const main = el("button", {
      class: "btn primary signin-btn", id: "signInBtn", disabled: busy,
      onclick: () => opts.onSignIn(false),
    }, busy ? el("span", { class: "spinner", style: { borderColor: "rgba(255,255,255,.35)", borderTopColor: "#fff" } }) : msLogo(), label);

    return el("div", { class: "signin-screen" },
      el("div", { class: "signin-card rise" },
        el("div", { class: "signin-tile" }, String.fromCharCode(opts.glyph || 0xE77B)),
        el("div", { class: "eyebrow" }, opts.eyebrow || "Microsoft sign-in",
          opts.demo ? el("span", { class: "pill accent" }, "Demo mode") : null),
        el("h1", {}, `Sign in to ${opts.title}`),
        el("p", {}, opts.subtitle || "Use your work account."),
        r ? el("div", { class: "account-row" },
          el("span", { class: "avatar" }, initials(r.displayName || r.userName)),
          el("div", { class: "who" }, el("b", {}, r.displayName || r.userName), el("span", {}, r.userName))) : null,
        main,
        opts.demo ? null : el("div", { class: "signin-alt" },
          el("button", { class: "btn ghost sm", disabled: busy, onclick: () => opts.onSignIn(true) },
            r ? "Use a different account" : "Choose an account")),
        opts.error ? el("div", { class: "notice bad" }, icon(0xE783),
          el("div", {}, el("b", {}, "Sign-in didn't complete"), el("span", { class: "selectable" }, opts.error))) : null,
        el("div", { class: "signin-foot" }, icon(0xE72E),
          el("span", {}, `Your organization's sign-in and security policies apply. You'll only see ${opts.what || "what"} your account has access to.`))));
  }

  /** Account chip for page headers. items: [{ glyph, text, fn } | "sep"] */
  function userChip(user, subtitle, items) {
    const chip = el("button", { class: "user-chip", title: "Account" },
      el("span", { class: "avatar" }, initials(user.displayName || user.userName)),
      el("span", { class: "user-text" }, el("b", {}, user.displayName || user.userName),
        el("span", {}, subtitle ?? (user.displayName ? user.userName : ""))),
      icon(0xE70D));
    chip.onclick = (ev) => openMenu(ev, items);
    return chip;
  }

  function openMenu(evt, items) {
    evt.stopPropagation();
    document.getElementById("menu")?.remove();
    const r = evt.currentTarget.getBoundingClientRect();
    const menu = el("div", { class: "menu", id: "menu" },
      items.filter(Boolean).map((it) => it === "sep" ? el("div", { class: "sep" })
        : el("button", { onclick: () => { menu.remove(); it.fn(); } }, icon(it.glyph), it.text)));
    document.body.append(menu);
    menu.style.top = `${r.bottom + 8}px`;
    menu.style.left = `${Math.max(12, Math.min(window.innerWidth - menu.offsetWidth - 12, r.right - menu.offsetWidth))}px`;
    setTimeout(() => document.addEventListener("click", () => menu.remove(), { once: true }), 0);
  }

  function greeting(user) {
    const h = new Date().getHours();
    const g = h < 12 ? "Good morning" : h < 18 ? "Good afternoon" : "Good evening";
    const f = firstName(user);
    return f ? `${g}, ${f.charAt(0).toUpperCase()}${f.slice(1)}` : g;
  }

  Object.assign(window.ui, { signInScreen, userChip, openMenu, greeting });
})();
