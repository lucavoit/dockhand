namespace Dockhand.Core.Remote;

/// <summary>The phone remote: one self-contained page, no external scripts, fonts or images.</summary>
internal static class RemotePage
{
    public const string Html = """
<!DOCTYPE html>
<html lang="en">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1, viewport-fit=cover">
<meta name="theme-color" content="#0b0d12">
<meta name="apple-mobile-web-app-capable" content="yes">
<title>Dockhand</title>
<style>
  :root { --bg:#0b0d12; --card:#151821; --line:#252a36; --text:#eef1f6; --dim:#8c97ab; --amber:#f59e0b; }
  * { box-sizing:border-box; -webkit-tap-highlight-color:transparent; }
  body { margin:0; min-height:100vh; background:var(--bg); color:var(--text);
         font:15px/1.4 system-ui,-apple-system,"Segoe UI",sans-serif; display:flex; flex-direction:column; align-items:center;
         padding:max(16px,env(safe-area-inset-top)) 16px max(20px,env(safe-area-inset-bottom)); user-select:none; }
  header { width:100%; max-width:520px; display:flex; align-items:center; gap:10px; margin-bottom:14px; }
  .mark { width:26px; height:26px; border-radius:50%; border:3px solid var(--amber); position:relative; }
  .mark::after { content:""; position:absolute; width:3px; height:9px; background:var(--amber); top:1px; left:9px; transform:rotate(35deg); border-radius:2px; }
  h1 { font-size:18px; margin:0; font-weight:650; letter-spacing:.2px; }
  #status { margin-left:auto; font-size:12px; color:var(--dim); }
  #status.on::before { content:"● "; color:#34d399; }
  #pages { width:100%; max-width:520px; display:flex; gap:6px; overflow-x:auto; margin-bottom:14px; scrollbar-width:none; }
  #pages button { flex:none; border:1px solid var(--line); background:var(--card); color:var(--dim); border-radius:999px; padding:7px 14px; font:inherit; }
  #pages button.on { color:#111; background:var(--amber); border-color:var(--amber); font-weight:600; }
  #keys { width:100%; max-width:520px; display:grid; gap:12px; }
  .key { aspect-ratio:1; border-radius:18px; background:#000; border:0; padding:0; overflow:hidden; box-shadow:0 4px 18px #0006; transition:transform .08s; }
  .key, .btn, .press { touch-action:none; -webkit-touch-callout:none; -webkit-user-select:none; }
  .key img { width:100%; height:100%; display:block; pointer-events:none; }
  .key.held { transform:scale(.94); }
  .row { width:100%; max-width:520px; display:flex; gap:12px; margin-top:12px; }
  .btn { flex:1; height:54px; border-radius:14px; border:1px solid var(--line); background:var(--card); color:var(--text); font:inherit; font-weight:600; }
  .btn.held, .knob button.held { background:#1d212c; }
  .knob { flex:1; display:flex; align-items:center; justify-content:space-between; background:var(--card); border:1px solid var(--line); border-radius:999px; padding:4px; }
  .knob button { width:44px; height:44px; border-radius:50%; border:0; background:#1d212c; color:var(--text); font-size:18px; }
  .knob button.press { width:auto; flex:1; margin:0 6px; border-radius:999px; font-size:13px; color:var(--dim); }
  /* Like the deck: knob 2 on top, knobs 1 and 3 side by side under it. */
  #knobs { display:grid; grid-template-columns:1fr 1fr; }
  #knobs .knob:nth-child(2) { grid-row:1; grid-column:1 / span 2; }
  .label { width:100%; max-width:520px; font-size:11px; text-transform:uppercase; letter-spacing:1px; color:var(--dim); margin:18px 0 0; }
  #error { display:none; max-width:520px; margin-top:40px; color:var(--dim); text-align:center; }
</style>
</head>
<body>
<header><div class="mark"></div><h1>Dockhand</h1><span id="status">connecting…</span></header>
<div id="pages"></div>
<div id="keys"></div>
<div class="label" id="buttonsLabel">Buttons</div>
<div class="row" id="buttons"></div>
<div class="label" id="knobsLabel">Knobs</div>
<div class="row" id="knobs"></div>
<p id="error"></p>
<script>
const token = location.hash.slice(1);
let version = -1, frames = {}, shape = "";
const $ = id => document.getElementById(id);
async function api(path, body) {
  const r = await fetch(path, { method: body ? "POST" : "GET", headers: { "X-Dockhand-Token": token, "Content-Type": "application/json" }, body: body && JSON.stringify(body) });
  if (r.status === 401) throw new Error("auth");
  return r.json();
}
// One after the other: a release must never overtake its press.
let sending = Promise.resolve();
const input = (control, index, kind, delta) => {
  if (kind !== "up") navigator.vibrate?.(12);
  sending = sending.then(() => api("/api/input", { control, index, kind, delta })).catch(() => {});
  sending.then(poll);
};
// A finger on a key is a finger on the deck: down, held, up. So double and long presses work here too.
function pressable(b, control, index) {
  let held = false;
  const up = () => { if (held) { held = false; b.classList.remove("held"); input(control, index, "up"); } };
  b.onpointerdown = e => {
    if (e.button || held) return;
    held = true; b.classList.add("held"); b.setPointerCapture?.(e.pointerId); input(control, index, "down");
  };
  b.onpointerup = b.onpointercancel = b.onlostpointercapture = up;
  b.oncontextmenu = e => e.preventDefault();
  b.onkeydown = e => { if (!e.repeat && (e.key === "Enter" || e.key === " ")) { e.preventDefault(); input(control, index, "press"); } };
}
function build(s) {
  const cols = s.keys <= 6 ? 3 : 5;
  $("keys").style.gridTemplateColumns = `repeat(${cols}, 1fr)`;
  $("keys").innerHTML = "";
  for (let i = 0; i < s.keys; i++) {
    const b = document.createElement("button"); b.className = "key"; b.id = "k" + i;
    b.innerHTML = "<img alt=''>"; pressable(b, "key", i); $("keys").append(b);
  }
  $("buttons").innerHTML = ""; $("buttonsLabel").style.display = s.buttons ? "" : "none";
  for (let i = 0; i < s.buttons; i++) {
    const b = document.createElement("button"); b.className = "btn"; b.textContent = i + 1;
    pressable(b, "button", i); $("buttons").append(b);
  }
  $("knobs").innerHTML = ""; $("knobsLabel").style.display = s.knobs ? "" : "none";
  for (let i = 0; i < s.knobs; i++) {
    const k = document.createElement("div"); k.className = "knob";
    k.innerHTML = "<button>‹</button><button class='press'>" + (i + 1) + "</button><button>›</button>";
    const [l, p, r] = k.children;
    l.onclick = () => input("knob", i, "turn", -1); pressable(p, "knob", i); r.onclick = () => input("knob", i, "turn", 1);
    $("knobs").append(k);
  }
}
function pages(s) {
  $("pages").innerHTML = "";
  for (const name of s.pages) {
    const b = document.createElement("button"); b.textContent = name; b.className = name === s.page ? "on" : "";
    b.onclick = () => api("/api/page", { name }).then(poll); $("pages").append(b);
  }
}
let busy = false;
async function poll() {
  if (busy) return; busy = true;
  try {
    const s = await api("/api/snapshot?since=" + version);
    $("status").textContent = s.device ? s.device.split(" (")[0] : "on-screen"; $("status").className = "on";
    const nextShape = [s.keys, s.buttons, s.knobs].join();
    if (nextShape !== shape) { shape = nextShape; build(s); }
    pages(s);
    if (s.frames) { frames = s.frames; version = s.version; }
    for (let i = 0; i < s.keys; i++) {
      const img = document.querySelector("#k" + i + " img"), f = frames[i];
      const src = f ? "data:image/png;base64," + f : "";
      if (img && img.dataset.src !== src) { img.dataset.src = src; img.src = src || "data:,"; img.style.visibility = f ? "" : "hidden"; }
    }
  } catch (e) {
    $("status").textContent = e.message === "auth" ? "link incomplete" : "offline"; $("status").className = "";
    if (e.message === "auth") { $("error").style.display = "block"; $("error").textContent = "This link is missing its secret part. Open the link from Dockhand's tray menu or editor again."; }
  } finally { busy = false; }
}
poll(); setInterval(() => { if (!document.hidden) poll(); }, 700);
</script>
</body>
</html>
""";
}
