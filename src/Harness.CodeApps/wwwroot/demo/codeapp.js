const q = new URLSearchParams(location.search);
const name = q.get("name") || "Code app";
document.title = name;
document.documentElement.style.setProperty("--env", q.get("color") || "#7c3aed");
document.getElementById("name").textContent = name;
document.getElementById("env").textContent = q.get("env") || "";
document.getElementById("logo").textContent = name.split(" ").map((w) => w[0]).slice(0, 2).join("");
const rows = ["North yard — weekly check", "Loading dock B", "Building 4 — level 2", "Warehouse racking", "Gate house", "Cold store"];
const list = document.getElementById("list");
rows.forEach((r, i) => {
  const d = document.createElement("div"); d.className = "item";
  const dot = document.createElement("span"); dot.className = "dot";
  const t = document.createElement("div"); t.style.flex = "1"; t.textContent = r;
  const p = document.createElement("span"); p.className = "pill " + (i % 3 === 0 ? "warn" : "ok"); p.textContent = i % 3 === 0 ? "Due today" : "On track";
  d.append(dot, t, p); list.append(d);
});
