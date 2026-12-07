// Harness bridge: promise-based calls into C# and an event bus for host → UI pushes.
// Works only inside the harness WebView (window.chrome.webview); in a plain browser the
// calls reject so the page can still be opened for styling.
(() => {
  const webview = window.chrome && window.chrome.webview;
  const pending = new Map();
  const listeners = new Map();
  let seq = 0;

  if (webview) {
    webview.addEventListener("message", (e) => {
      const msg = e.data;
      if (!msg || typeof msg !== "object") return;
      if (msg.id && pending.has(msg.id)) {
        const { resolve, reject } = pending.get(msg.id);
        pending.delete(msg.id);
        msg.ok ? resolve(msg.result) : reject(new Error(msg.error || "Host error"));
      } else if (msg.event) {
        (listeners.get(msg.event) || []).forEach((cb) => {
          try { cb(msg.payload); } catch (err) { console.error(err); }
        });
      }
    });
  }

  window.host = {
    available: !!webview,
    call(method, params) {
      if (!webview) return Promise.reject(new Error("Not running inside the harness."));
      const id = String(++seq);
      return new Promise((resolve, reject) => {
        pending.set(id, { resolve, reject });
        webview.postMessage({ id, method, params: params ?? {} });
      });
    },
    on(event, cb) {
      if (!listeners.has(event)) listeners.set(event, []);
      listeners.get(event).push(cb);
    },
  };

  // Small UI helpers shared by both harnesses.
  window.ui = {
    el(tag, props = {}, ...children) {
      const node = document.createElement(tag);
      for (const [k, v] of Object.entries(props)) {
        if (v == null || v === false) continue;
        if (k === "class") node.className = v;
        else if (k === "style" && typeof v === "object") {
          for (const [sk, sv] of Object.entries(v)) {
            if (sk.startsWith("--")) node.style.setProperty(sk, sv);
            else node.style[sk] = sv;
          }
        }
        else if (k.startsWith("on") && typeof v === "function") node.addEventListener(k.slice(2).toLowerCase(), v);
        else node.setAttribute(k, v === true ? "" : v);
      }
      for (const c of children.flat()) {
        if (c == null || c === false) continue;
        node.append(c instanceof Node ? c : document.createTextNode(String(c)));
      }
      return node;
    },
    icon(code, extra = "") {
      const i = document.createElement("i");
      i.className = "icon " + extra;
      i.textContent = String.fromCharCode(code);
      return i;
    },
    toast(text, ms = 2600) {
      let hostEl = document.querySelector(".toast-host");
      if (!hostEl) { hostEl = document.createElement("div"); hostEl.className = "toast-host"; document.body.append(hostEl); }
      const t = document.createElement("div");
      t.className = "toast";
      t.textContent = text;
      hostEl.append(t);
      setTimeout(() => t.remove(), ms);
    },
    timeAgo(iso) {
      if (!iso) return "never";
      const s = Math.max(0, (Date.now() - new Date(iso).getTime()) / 1000);
      if (s < 45) return "just now";
      if (s < 3600) return `${Math.round(s / 60)} min ago`;
      if (s < 86400) return `${Math.round(s / 3600)} h ago`;
      return `${Math.round(s / 86400)} d ago`;
    },
    initials(name) {
      return (name || "?").split(/[\s@._-]+/).filter(Boolean).slice(0, 2).map((p) => p[0].toUpperCase()).join("");
    },
  };
})();
