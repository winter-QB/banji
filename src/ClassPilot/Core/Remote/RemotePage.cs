namespace ClassPilot.Core.Remote;

/// <summary>v1.8.0 手机遥控网页（内嵌单页，无外部依赖；手机浏览器直接打开）。</summary>
internal static class RemotePage
{
    public const string Html = """
<!doctype html>
<html lang="zh-CN">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1,maximum-scale=1">
<script>
(function(){
  try{
    new Function("async function x(){}");
    new Function("return ({...{a:1},b:2})");
  }catch(e){ location.replace("?legacy=1"); }
})();
</script>
<title>ClassPilot · 手机遥控</title>
<style>
  :root { color-scheme: light; }
  * { box-sizing: border-box; -webkit-tap-highlight-color: transparent; }
  body { margin:0; font-size:17px; font-family:-apple-system,"HarmonyOS Sans SC","Segoe UI",sans-serif; background:#eef3fb; color:#1f2329; }
  header { background:linear-gradient(135deg,#317fff,#6ea8ff); color:#fff; padding:20px 18px 16px; border-radius:0 0 22px 22px; position:sticky; top:0; z-index:2; }
  header h1 { margin:0; font-size:22px; letter-spacing:1px; }
  header p { margin:6px 0 0; font-size:13.5px; opacity:.9; }
  main { padding:14px; padding-bottom:36px; }
  .card { background:#fff; border-radius:16px; padding:16px; margin-bottom:12px; box-shadow:0 6px 18px rgba(35,72,140,.07); }
  .card h2 { margin:0 0 10px; font-size:16.5px; color:#42526b; font-weight:600; }
  .big { font-size:30px; font-weight:700; color:#317fff; letter-spacing:1px; }
  .row { display:flex; align-items:center; justify-content:space-between; gap:10px; }
  .muted { color:#8a94a6; font-size:13.5px; }
  .grid { display:grid; grid-template-columns:1fr 1fr; gap:8px; margin-top:10px; }
  button { border:0; border-radius:12px; padding:13px 10px; font-size:15px; font-weight:600; background:#e8f0ff; color:#2463d4; }
  button:active { transform:scale(.98); }
  button.primary { background:#317fff; color:#fff; }
  button.danger { background:#ffecec; color:#d92d20; }
  button.ghost { background:#f3f5f9; color:#42526b; }
  .list { margin:0; padding:0; list-style:none; }
  .list li { display:flex; align-items:center; justify-content:space-between; gap:8px; padding:10px 0; border-bottom:1px solid #f0f3f8; }
  .list li:last-child { border-bottom:0; }
  .list .name { font-size:15.5px; font-weight:600; }
  .list .time { color:#8a94a6; font-size:13px; margin-top:2px; }
  .list .ops { display:flex; gap:6px; }
  .list .ops button { padding:8px 10px; font-size:13px; }
  .badge { display:inline-block; padding:3px 8px; border-radius:999px; background:#e8f0ff; color:#2463d4; font-size:12px; margin-left:6px; }
  .hidden { display:none !important; }
  .highlight { background:#FFF3D6; box-shadow:inset 0 0 0 1px #F3D48A; border-radius:10px; padding:8px; }
  #pairCard input { width:100%; font-size:27px; letter-spacing:10px; text-align:center; border:1px solid #dbe4f2; border-radius:12px; padding:12px; outline:none; margin:12px 0; }
  #toast { position:fixed; z-index:120; left:50%; bottom:24px; transform:translateX(-50%); background:rgba(30,40,60,.92); color:#fff; font-size:14px; padding:10px 16px; border-radius:999px; opacity:0; transition:opacity .2s; pointer-events:none; max-width:88vw; text-align:center; }
  #toast.show { opacity:1; }
  #decreeOverlay { position:fixed; inset:0; z-index:100; display:flex; align-items:center; justify-content:center; padding:20px; overflow:auto; background:rgba(8,12,22,.62); backdrop-filter:blur(18px); -webkit-backdrop-filter:blur(18px); }
  .decree-box { width:min(680px,100%); text-align:center; color:#fff; }
  .decree-title { color:#FFE08A; font-size:22px; font-weight:800; letter-spacing:8px; margin-bottom:10px; text-shadow:0 2px 12px rgba(0,0,0,.35); }
  .decree-sender { color:#E8EEFF; font-size:14px; margin-bottom:14px; }
  .decree-card { background:rgba(255,255,255,.96); color:#1f2329; border-radius:18px; padding:26px 22px; box-shadow:0 18px 60px rgba(0,0,0,.35); }
  .decree-body { font-size:clamp(24px,6vw,40px); font-weight:800; line-height:1.42; word-break:break-word; white-space:pre-wrap; }
  .decree-attach { margin-top:18px; background:#eef3ff; border-radius:12px; padding:14px; font-size:15px; color:#1f2329; word-break:break-all; }
  .decree-attach button { width:100%; margin-top:10px; background:#317fff; color:#fff; }
  .decree-hint { margin:12px 0 0; font-size:12.5px; color:#d0d9e8; }
  .decree-close { margin-top:14px; background:#fff; color:#1f2329; padding:12px 34px; font-size:17px; }
  .msg-head { color:#8a94a6; font-size:12.5px; margin-bottom:3px; }
  .msg-body { white-space:pre-wrap; word-break:break-word; font-size:15px; }
  .msg-attach { display:flex; flex-wrap:wrap; align-items:center; gap:8px; margin-top:6px; font-size:13.5px; color:#42526b; }
  .msg-attach button { padding:5px 10px; font-size:12.5px; border-radius:8px; background:#317fff; color:#fff; }
  @media (min-width:560px) { main { max-width:520px; margin:0 auto; } }
</style>
</head>
<body>
<header>
  <h1>ClassPilot · 手机遥控</h1>
  <p id="subtitle">校园局域网 · 同 Wi-Fi 才能连接</p>
</header>
<main>
  <section class="card" id="pairCard">
    <h2>输入ClassPilot屏幕上的配对码</h2>
    <p class="muted">在教室电脑的「手机遥控」窗口生成 6 位配对码，10 分钟内有效、一次使用。</p>
    <input id="codeInput" inputmode="numeric" maxlength="6" placeholder="6 位数字" autocomplete="one-time-code">
    <button class="primary" style="width:100%" onclick="pair()">连接 ClassPilot</button>
    <p class="muted" id="pairHint" style="margin:12px 0 0"></p>
  </section>

  <div id="app" class="hidden">
    <section class="card">
      <div class="row">
        <h2 style="margin:0">当前</h2>
        <span class="badge" id="roleBadge"></span>
      </div>
      <div class="big" id="currentTitle">—</div>
      <div class="muted" id="currentTime"></div>
      <div class="muted" id="countdown" style="margin-top:6px"></div>
      <div class="muted" id="nextTitle" style="margin-top:4px"></div>
    </section>

    <section class="card">
      <h2>今日值日 / 值周</h2>
      <div id="dutyInfo" class="muted">暂无值日信息</div>
      <ul class="list" id="dutyList"></ul>
    </section>

    <section class="card">
      <h2>快捷操作</h2>
      <div class="grid">
        <button class="primary" onclick="act('pick')">抽签</button>
        <button onclick="act('timer.stopwatch')">开始正计时</button>
        <button class="ghost" onclick="act('timer.cancel')">取消计时</button>
        <button class="ghost" id="petBtn" onclick="act('pet.toggle')">显示/隐藏宠物</button>
        <button class="ghost" id="tableBtn" onclick="act('table.toggle')">显示/隐藏课表</button>
        <button class="ghost" onclick="startTimer()">开始倒计时</button>
      </div>
      <div class="row" style="margin-top:10px">
        <span class="muted">倒计时时间</span>
        <div style="display:flex;gap:8px;align-items:center">
          <input id="timerMinutes" type="number" min="1" max="120" value="5"
                 style="width:86px;padding:10px;border:1px solid #dbe4f2;border-radius:10px;text-align:center;font-size:16px">
          <span class="muted">分钟</span>
        </div>
      </div>
    </section>

    <section class="card" id="timetableCard">
      <div class="row">
        <h2 style="margin:0">今日课表</h2>
        <button class="ghost" id="clearBtn" onclick="clearOverride()">清除今日调课</button>
      </div>
      <p class="muted">班主任/授权同学可直接改课；普通同学只能查看。</p>
      <ul class="list" id="todayList"></ul>
    </section>

    <section class="card" id="decreeCard">
      <h2>传旨（远程消息）</h2>
      <p class="muted">消息会显示在教室电脑上：气泡是轻提醒，霸屏是全屏（和计时器超时同级）。</p>
      <textarea id="decreeText" maxlength="200" placeholder="输入要传的话…"
                style="width:100%;min-height:90px;margin-top:10px;padding:12px;border:1px solid #dbe4f2;border-radius:12px;font:inherit;resize:vertical;outline:none"></textarea>
      <input id="decreeSignature" maxlength="24" placeholder="署名（必填，可填“无”）"
             style="width:100%;margin-top:10px;padding:11px;border:1px solid #dbe4f2;border-radius:12px;font:inherit;outline:none">
      <div class="row" style="margin-top:10px">
        <span class="muted">收件人</span>
        <select id="decreeRecipient" style="max-width:60%;padding:10px;border:1px solid #dbe4f2;border-radius:10px;font:inherit;background:#fff">
          <option value="全班">全班</option>
        </select>
      </div>
      <div class="row" style="margin-top:10px">
        <label class="muted"><input type="radio" name="decreeMode" value="bubble" checked> 气泡提醒</label>
        <label class="muted"><input type="radio" name="decreeMode" value="banner"> 全屏霸屏</label>
      </div>
      <div class="row" style="margin-top:10px">
        <span class="muted">显示时间</span>
        <div style="display:flex;gap:8px;align-items:center">
          <input id="decreeSeconds" type="number" min="1" max="300" value="10"
                 style="width:84px;padding:10px;border:1px solid #dbe4f2;border-radius:10px;text-align:center;font-size:16px">
          <span class="muted">秒</span>
        </div>
      </div>
      <button class="primary" style="width:100%;margin-top:12px" onclick="sendDecree()">传旨</button>
    </section>

    <section class="card" id="messageCard">
      <h2>传旨 / 与老师对话</h2>
      <p class="muted">你的消息会以全屏传旨提醒老师；老师发来的传旨也会立即全屏提醒你。图片、视频、文件需点击「确认接收」后再选择保存位置。</p>
      <p class="muted" id="historyHint" style="margin-top:4px"></p>
      <ul class="list" id="msgList" style="max-height:300px;overflow:auto;margin-top:10px"></ul>
      <textarea id="msgText" maxlength="4000" placeholder="输入消息…"
                style="width:100%;min-height:70px;margin-top:10px;padding:10px;border:1px solid #dbe4f2;border-radius:10px;font:inherit;resize:vertical;outline:none"></textarea>
      <div class="row" style="margin-top:8px;gap:8px">
        <input id="msgFile" type="file" multiple style="max-width:58%">
        <button class="primary" onclick="sendChatMessage()">发送</button>
      </div>
      <p class="muted" id="msgHint" style="margin-top:6px"></p>
    </section>

    <section class="card hidden" id="permanentCard">
      <div class="row">
        <h2 style="margin:0">永久授权</h2>
        <span class="badge" id="permBadge"></span>
      </div>
      <div id="permInfo" class="muted" style="margin-top:6px"></div>
      <div id="permOwnActions" class="hidden" style="margin-top:10px">
        <button class="danger" onclick="deleteMyKey()">删除我的永久授权码</button>
      </div>
      <ul class="list" id="permList" style="margin-top:8px"></ul>
    </section>

    <section class="card">
      <div class="row">
        <span class="muted">连接正常 · 自动刷新</span>
        <button class="danger" onclick="logout()">断开</button>
      </div>
    </section>
  </div>
</main>
<div id="toast"></div>
<div id="decreeOverlay" class="hidden" role="dialog" aria-modal="true">
  <div class="decree-box">
    <div class="decree-title">传 旨</div>
    <div class="decree-sender" id="decreeSender"></div>
    <div class="decree-card">
      <div class="decree-body" id="decreeBody"></div>
      <div class="decree-attach hidden" id="decreeAttach">
        <div id="decreeAttachName"></div>
        <button id="decreeReceiveBtn" onclick="confirmAlertFile()">确认接收…</button>
        <div id="decreeAttachHint" class="muted" style="margin-top:8px"></div>
      </div>
    </div>
    <p class="decree-hint" id="decreeHint"></p>
    <button class="decree-close" onclick="closeDecreeAlert()">关 闭</button>
  </div>
</div>

<script>
const TOKEN_KEY = "classpilot_remote_token";
const CLIENT_ID_KEY = "classpilot_remote_client_id";
function getClientId() {
  let id = localStorage.getItem(CLIENT_ID_KEY) || "";
  if (!/^[A-Za-z0-9._-]{1,64}$/.test(id)) {
    const rand = (window.crypto && crypto.getRandomValues)
      ? Array.from(crypto.getRandomValues(new Uint8Array(8))).map(b => b.toString(16).padStart(2, "0")).join("")
      : Math.random().toString(36).slice(2, 12);
    id = "web-" + rand;
    localStorage.setItem(CLIENT_ID_KEY, id);
  }
  return id;
}
function detectClientName() {
  const ua = navigator.userAgent || "";
  const browser = /Edg\//.test(ua) ? "Edge" : /Chrome\//.test(ua) ? "Chrome" : /Firefox\//.test(ua) ? "Firefox" : /Safari\//.test(ua) ? "Safari" : "浏览器";
  return "网页端 · " + browser;
}
// 兼容：局域网根路径、/classpilot（无尾斜杠）、/banji/ 三种情况
const API_BASE = (() => {
  const p = location.pathname || "/";
  return p.endsWith("/") ? p : p + "/";
})();
let token = localStorage.getItem(TOKEN_KEY) || "";
let state = null;
let stateAt = 0;
let timer = null;
let uiTimer = null;

function $(id) { return document.getElementById(id); }
function showToast(msg) {
  const el = $("toast"); el.textContent = msg; el.classList.add("show");
  clearTimeout(showToast._t); showToast._t = setTimeout(() => el.classList.remove("show"), 2200);
}
function adjusted(sec) {
  if (sec === null || sec === undefined) return null;
  return Math.max(0, sec - Math.floor((Date.now() - stateAt) / 1000));
}
function countdownText() {
  if (!state) return "";
  const currentEnd = adjusted(state.untilCurrentEnd);
  const nextStart = adjusted(state.untilNextStart);
  const schoolEnd = adjusted(state.untilSchoolEnd);
  let cd = "";
  if (currentEnd !== null) cd = "距下课 " + hhmmss(currentEnd);
  else if (nextStart !== null) cd = "距上课 " + hhmmss(nextStart);
  if (schoolEnd !== null) cd += (cd ? " · " : "") + "距放学 " + hhmmss(schoolEnd);
  return cd;
}
function renderCountdown() {
  if (!state) return;
  const el = $("countdown");
  if (el) el.textContent = countdownText();
}
function hhmmss(sec) {
  if (sec === null || sec === undefined) return "";
  sec = Math.max(0, Math.round(sec));
  const h = Math.floor(sec / 3600), m = Math.floor((sec % 3600) / 60), s = sec % 60;
  return (h > 0 ? h + ":" : "") + String(m).padStart(2, "0") + ":" + String(s).padStart(2, "0");
}

async function api(path, options = {}) {
  const headers = options.headers || {};
  if (token) headers["X-ClassPilot-Token"] = token;
  if (options.body && !headers["Content-Type"]) headers["Content-Type"] = "application/json";
  const target = path.startsWith("/") ? API_BASE + path.slice(1) : API_BASE + path;
  let res;
  try { res = await fetch(target, { ...options, headers }); }
  catch (e) { return { status: 0, data: { ok:false, error:"网络连接失败：" + (e && e.message ? e.message : "请检查网络") } }; }
  // v1.15（R5）：中继 503/504/413/429 已统一为 JSON；这里仍兜底处理非 JSON 响应，显示 HTTP 状态与文本摘要。
  const text = await res.text().catch(() => "");
  let data = null;
  try { data = JSON.parse(text); } catch (e) { data = null; }
  if (!data || typeof data !== "object") {
    const summary = (text || "").replace(/\s+/g, " ").trim().slice(0, 120);
    data = { ok:false, error: "HTTP " + res.status + (summary ? "：" + summary : "（网络响应异常）") };
  }
  if (res.status === 401) { logout(false); showToast("配对已过期，请重新连接"); }
  return { status: res.status, data };
}

async function pair() {
  // v1.15（R8）：配对按钮是用户手势，借机解锁 AudioContext 与 speechSynthesis，后续全屏传旨才能出声。
  unlockDecreeAudio();
  const code = ($("codeInput").value || "").trim();
  if (!/^\d{6}$/.test(code)) { $("pairHint").textContent = "请输入 6 位数字配对码"; return; }
  $("pairHint").textContent = "连接中…";
  let r;
  try {
    r = await fetch(API_BASE + "api/pair", { method:"POST", headers:{"Content-Type":"application/json"},
      body: JSON.stringify({code, clientId:getClientId(), clientName:detectClientName(), clientType:"web"}) });
  } catch (e) {
    $("pairHint").textContent = "网络连接失败：" + (e && e.message ? e.message : "请检查网络");
    return;
  }
  const pairText = await r.text().catch(() => "");
  let data = null;
  try { data = JSON.parse(pairText); } catch (e) { data = null; }
  if (!data || typeof data !== "object") {
    const summary = (pairText || "").replace(/\s+/g, " ").trim().slice(0, 120);
    data = { ok:false, error: "HTTP " + r.status + (summary ? "：" + summary : "（网络响应异常）") };
  }
  if (!data.ok) { $("pairHint").textContent = data.error || "配对失败"; return; }
  token = data.token;
  localStorage.setItem(TOKEN_KEY, token);
  $("pairHint").textContent = "";
  enterApp();
}

function enterApp() {
  $("pairCard").classList.add("hidden");
  $("app").classList.remove("hidden");
  if (timer) clearInterval(timer);
  if (uiTimer) clearInterval(uiTimer);
  chatLastId = 0;
  chatInitialized = false;
  resetDecreeAlerts();
  if ($("msgList")) $("msgList").innerHTML = "";
  timer = setInterval(refresh, 5000);
  uiTimer = setInterval(renderCountdown, 1000);
  if (window.msgTimer) clearInterval(window.msgTimer);
  window.msgTimer = setInterval(refreshMessages, 1500);
  refreshMessages();
  refresh();
}

function logout(show = true) {
  token = ""; localStorage.removeItem(TOKEN_KEY);
  if (timer) { clearInterval(timer); timer = null; }
  if (uiTimer) { clearInterval(uiTimer); uiTimer = null; }
  if (window.msgTimer) { clearInterval(window.msgTimer); window.msgTimer = null; }
  chatInitialized = false;
  resetDecreeAlerts();
  $("app").classList.add("hidden");
  $("pairCard").classList.remove("hidden");
  if (show) showToast("已断开");
}

async function refresh() {
  if (!token) return;
  const { data } = await api("/api/state");
  if (!data || !data.ok) return;
  state = data;
  stateAt = Date.now();
  render();
}

function render() {
  if (!state) return;
  const role = state.roleName || "只读";
  $("roleBadge").textContent = role;
  const cur = state.current;
  $("currentTitle").textContent = cur ? (cur.course || cur.name || "未设置") : state.phase;
  $("currentTime").textContent = cur ? (cur.name + " · " + cur.start + "–" + cur.end) : (state.phase || "");
  $("countdown").textContent = countdownText();
  $("nextTitle").textContent = state.next ? ("下节 " + state.next.start + " " + (state.next.course || state.next.name)) : "";
  $("subtitle").textContent = (state.greeting || ("已连接 · " + role)) + " · " + state.now;
  populateRecipients();
  renderPermanent();
  if (state.timer && state.timer.running) $("subtitle").textContent += " · 计时 " + state.timer.display;

  const list = $("todayList");
  list.innerHTML = "";
  (state.today || []).forEach(course => {
    const li = document.createElement("li");
    const left = document.createElement("div");
    const name = document.createElement("div");
    name.className = "name";
    name.textContent = (course.course || course.name || "未设置") + "  ";
    const time = document.createElement("div");
    time.className = "time";
    time.textContent = course.start + "–" + course.end;
    left.appendChild(name); left.appendChild(time);
    li.appendChild(left);
    if (courseHighlighted(course)) li.classList.add("highlight");
    if (state.canModifyTimetable) {
      const ops = document.createElement("div");
      ops.className = "ops";
      const edit = document.createElement("button");
      edit.textContent = "改课";
      edit.onclick = () => {
        const newCourse = prompt("第" + course.index + "节改成什么课？（留空表示取消这节）", course.course || "");
        if (newCourse === null) return;
        if (newCourse.trim() === "") { act("timetable.set", { periodIndex: course.index, cancel: true }); }
        else { act("timetable.set", { periodIndex: course.index, course: newCourse.trim() }); }
      };
      const cancel = document.createElement("button");
      cancel.className = "danger";
      cancel.textContent = "取消";
      cancel.onclick = () => { if (confirm("取消第" + course.index + "节？")) act("timetable.set", { periodIndex: course.index, cancel: true }); };
      ops.appendChild(edit); ops.appendChild(cancel);
      li.appendChild(ops);
    }
    list.appendChild(li);
  });
  $("clearBtn").classList.toggle("hidden", !state.canModifyTimetable || !state.hasTodayOverride);
  $("timetableCard").classList.toggle("hidden", false);
  $("decreeCard").classList.toggle("hidden", !state.canSendDecree);

  const duty = state.duty;
  const dutyInfo = $("dutyInfo");
  const dutyList = $("dutyList");
  dutyList.innerHTML = "";
  if (duty && (duty.group || (duty.tasks || []).length > 0)) {
    dutyInfo.textContent = (duty.mode === "Daily" ? "今日值日" : "本周值周") + "：" + (duty.group || duty.summary || "未配置") + (duty.paused ? "（暂停）" : "");
    (duty.tasks || []).forEach(t => {
      const li = document.createElement("li");
      const name = document.createElement("div");
      name.className = "name";
      name.textContent = t.name;
      const members = document.createElement("div");
      members.className = "time";
      members.textContent = t.members || "未安排";
      const left = document.createElement("div");
      left.appendChild(name); left.appendChild(members);
      li.appendChild(left);
      dutyList.appendChild(li);
    });
  } else {
    dutyInfo.textContent = "暂无值日信息（未配置或今天没有任务）";
  }
}

async function act(action, payload = {}) {
  if (!token) return;
  unlockDecreeAudio();
  const { data } = await api("/api/action", { method:"POST", body: JSON.stringify({ action, ...payload }) });
  if (!data) return;
  if (!data.ok) { showToast(data.error || "操作失败"); return; }
  if (data.message) showToast(data.message);
  if (data.state) { state = data.state; render(); } else { refresh(); }
}

function startTimer() {
  const m = Math.max(1, Math.min(120, parseInt(($("timerMinutes") || {}).value || "5", 10) || 5));
  act("timer.start", { minutes: m });
}

async function sendDecree() {
  unlockDecreeAudio();
  const text = ($("decreeText").value || "").trim();
  if (!text) { showToast("先输入要传的话"); return; }
  const signature = ($("decreeSignature").value || "").trim();
  if (!signature) { showToast("请填写署名（可填“无”）"); return; }
  const recipient = (($("decreeRecipient") || {}).value || "全班").trim();
  const mode = (document.querySelector("input[name=decreeMode]:checked") || {}).value || "bubble";
  const seconds = Math.max(1, Math.min(300, parseInt(($("decreeSeconds") || {}).value || "10", 10) || 10));
  await act("notice.send", { text, mode, seconds, signature, recipient });
  $("decreeText").value = "";
  $("decreeSignature").value = "";
}

function populateRecipients() {
  const sel = $("decreeRecipient");
  if (!sel) return;
  const current = sel.value || "全班";
  sel.innerHTML = "";
  const all = document.createElement("option");
  all.value = "全班"; all.textContent = "全班"; sel.appendChild(all);
  (state.students || []).forEach(name => {
    const opt = document.createElement("option");
    opt.value = name; opt.textContent = name; sel.appendChild(opt);
  });
  if ([...sel.options].some(o => o.value === current)) sel.value = current;
}

function courseHighlighted(course) {
  if (!state) return false;
  const name = (course.course || "") + " " + (course.name || "");
  if (state.subject && name.includes(state.subject)) return true;
  if (state.isClassTeacher && /班会|班务|德育|班主任/.test(name)) return true;
  return false;
}

async function deleteMyKey() {
  if (!confirm("删除后当前登录会立即失效，且无法恢复。确定删除自己的永久授权码？")) return;
  const r = await api("/api/action", { method:"POST", body: JSON.stringify({ action:"auth.delete-self" }) });
  if (r.data && r.data.ok) { logout(); showToast("已删除永久授权码"); }
  else { showToast((r.data && r.data.error) || "删除失败"); }
}

async function deleteKeyById(id) {
  if (!confirm("确定删除这个永久授权密码？对方会立即失效。")) return;
  await act("auth.delete-key", { id });
}

function renderPermanent() {
  const card = $("permanentCard");
  const visible = state.hasPermanentKey || state.canDeleteOtherKeys;
  card.classList.toggle("hidden", !visible);
  if (!visible) return;
  $("permBadge").textContent = state.isDeveloper ? "开发者" : state.isClassTeacher ? "班主任" : "教师";
  $("permInfo").textContent = state.hasPermanentKey
    ? (state.ownerName + (state.subject ? " · " + state.subject : "") + (state.isClassTeacher ? " · 班主任" : "") + " · 永久有效")
    : "班主任/开发者可管理下面这些永久授权密码";
  $("permOwnActions").classList.toggle("hidden", !(state.hasPermanentKey && !state.isDeveloper));
  const list = $("permList");
  list.innerHTML = "";
  (state.permanentKeys || []).forEach(k => {
    const li = document.createElement("li");
    const left = document.createElement("div");
    const name = document.createElement("div");
    name.className = "name";
    name.textContent = k.ownerName + (k.subject ? " · " + k.subject : "") + (k.isClassTeacher ? " · 班主任" : "");
    const meta = document.createElement("div");
    meta.className = "time";
    meta.textContent = k.isDeveloper ? "开发者固定密码（不可删除）" : ("创建于 " + k.createdAt);
    left.appendChild(name); left.appendChild(meta);
    li.appendChild(left);
    if (!k.isDeveloper && state.canDeleteOtherKeys) {
      const del = document.createElement("button");
      del.className = "danger";
      del.textContent = "删除";
      del.onclick = () => deleteKeyById(k.id);
      li.appendChild(del);
    }
    list.appendChild(li);
  });
}

async function clearOverride() {
  if (!confirm("清除今天所有临时调课？")) return;
  await act("timetable.clear");
}

// 兼容「宠物/课表切换」：先读状态再决定 hide/show
const originalAct = act;
async function toggleAction(kind) {
  if (!state) return;
  if (kind === "pet") await originalAct(state.hidePet ? "pet.show" : "pet.hide");
  if (kind === "table") await originalAct(state.showTable ? "table.hide" : "table.show");
}

// 替换按钮行为
$("petBtn").onclick = () => toggleAction("pet");
$("tableBtn").onclick = () => toggleAction("table");

let chatLastId = 0;
let chatInitialized = false;
let chatHistoryLimit = 500;
const chatAlertQueue = [];
let chatAlertShowing = false;
let chatAlertTimer = null;
let chatAlertCloseTimer = null; // v1.15（R8）：关闭后到下一条之间的唯一调度句柄，防止 200ms 空档内并发重复弹
let chatAlertMsg = null;
let chatSaving = false;
const BASE_TITLE = "ClassPilot · 手机遥控";

function formatBytes(n) {
  if (!n) return "0 B";
  if (n >= 1024 * 1024) return (n / 1024 / 1024).toFixed(1) + " MB";
  if (n >= 1024) return (n / 1024).toFixed(1) + " KB";
  return n + " B";
}

function appendChatMessage(list, m) {
  const li = document.createElement("li");
  li.style.display = "block";
  const head = document.createElement("div");
  head.className = "msg-head";
  const arrow = m.direction === "out"
    ? (m.toAll ? "主端 → 所有人" : "主端 → 我")
    : ("来自 " + (m.sender || "远端"));
  head.textContent = "[" + m.time + "] " + arrow;
  const body = document.createElement("div");
  body.className = "msg-body";
  body.textContent = m.text;
  li.appendChild(head);
  li.appendChild(body);
  if (m.attachmentId) {
    const box = document.createElement("div");
    box.className = "msg-attach";
    const name = document.createElement("span");
    name.textContent = "📎 " + (m.attachmentName || "附件") + "（" + formatBytes(m.attachmentSize) + "）";
    box.appendChild(name);
    if (m.direction === "out") {
      const btn = document.createElement("button");
      btn.textContent = "确认接收";
      btn.onclick = () => { receiveChatFile(m, btn); };
      box.appendChild(btn);
    } else {
      const sent = document.createElement("span");
      sent.className = "muted";
      sent.textContent = "已发送";
      box.appendChild(sent);
    }
    li.appendChild(box);
  }
  list.appendChild(li);
}

async function refreshMessages() {
  if (!token) return;
  const { data } = await api("/api/messages?after=" + chatLastId);
  if (!data || !data.ok) return;
  const list = $("msgList");
  if (!list) return;
  if (data.historyLimit) {
    chatHistoryLimit = data.historyLimit;
    $("historyHint").textContent = "主端保留最近 " + chatHistoryLimit + " 条对话；超出后自动顶掉最早的记录。";
  }
  (data.messages || []).forEach(m => {
    chatLastId = Math.max(chatLastId, m.id);
    appendChatMessage(list, m);
    if (chatInitialized && m.direction === "out") enqueueDecreeAlert(m);
  });
  while (list.children.length > chatHistoryLimit) list.removeChild(list.firstElementChild);
  chatInitialized = true;
  if (data.messages && data.messages.length) list.scrollTop = list.scrollHeight;
}
function bytesToBase64(u8) {
  let s = "";
  for (let i = 0; i < u8.length; i += 0x8000) s += String.fromCharCode.apply(null, u8.subarray(i, i + 0x8000));
  return btoa(s);
}
function base64ToBytes(b64) {
  const bin = atob(b64 || "");
  const out = new Uint8Array(bin.length);
  for (let i = 0; i < bin.length; i++) out[i] = bin.charCodeAt(i);
  return out;
}
async function uploadChatFile(file) {
  const bytes = new Uint8Array(await file.arrayBuffer());
  const begin = await api("/api/files/begin", { method:"POST", body: JSON.stringify({ name:file.name, size:bytes.length }) });
  if (!begin.data || !begin.data.ok) throw new Error("上传开始失败");
  const uploadId = begin.data.uploadId;
  const chunk = 400 * 1024;
  for (let offset = 0; offset < bytes.length; offset += chunk) {
    const part = bytes.subarray(offset, offset + chunk);
    const r = await api("/api/files/chunk", { method:"POST", body: JSON.stringify({ uploadId, data: bytesToBase64(part) }) });
    if (!r.data || !r.data.ok) throw new Error("分块上传失败");
    $("msgHint").textContent = "上传中 " + Math.min(100, Math.round((offset + part.length) * 100 / Math.max(1, bytes.length))) + "%";
  }
  const fin = await api("/api/files/finish", { method:"POST", body: JSON.stringify({ uploadId, text:($("msgText").value || "").trim() }) });
  if (!fin.data || !fin.data.ok) throw new Error("登记附件失败");
}
async function sendChatMessage() {
  if (!token) return;
  unlockDecreeAudio();
  const text = ($("msgText").value || "").trim();
  const files = Array.from(($("msgFile").files || []));
  if (!text && files.length === 0) return;
  $("msgHint").textContent = "发送中…";
  try {
    if (text) {
      const r = await api("/api/messages", { method:"POST", body: JSON.stringify({ text }) });
      if (!r.data || !r.data.ok) throw new Error("发送失败");
      $("msgText").value = "";
    }
    for (const f of files) await uploadChatFile(f);
    $("msgFile").value = "";
    $("msgHint").textContent = "已发送";
    await refreshMessages();
  } catch (e) { $("msgHint").textContent = e.message || "发送失败"; }
}
async function receiveChatFile(m, btn) {
  if (chatSaving) { showToast("已有文件正在接收，请稍候"); return null; }
  let handle = null;
  if (window.showSaveFilePicker) {
    try {
      handle = await window.showSaveFilePicker({ suggestedName: m.attachmentName || "attachment" });
    } catch (e) {
      if (e && e.name === "AbortError") return null;
      showToast("无法打开保存位置选择框：" + (e && e.message ? e.message : "未知错误"));
    }
  }
  chatSaving = true;
  if (btn) { btn.disabled = true; btn.textContent = "接收中…"; }
  $("msgHint").textContent = "正在接收 " + (m.attachmentName || "文件") + "…";
  try {
    let offset = 0; const chunks = []; let total = 0;
    while (true) {
      const { data } = await api("/api/files/get?id=" + encodeURIComponent(m.attachmentId) + "&offset=" + offset + "&count=524288");
      if (!data || !data.ok) throw new Error((data && data.error) || "附件不可用");
      const bytes = base64ToBytes(data.data);
      chunks.push(bytes); offset += bytes.length; total = data.total || total;
      $("msgHint").textContent = "正在接收 " + (m.attachmentName || "文件") + "… " + Math.min(100, Math.round(offset * 100 / Math.max(1, total))) + "%";
      if (data.eof || bytes.length === 0) break;
    }
    const blob = new Blob(chunks, { type: "application/octet-stream" });
    if (handle) {
      const w = await handle.createWritable();
      await w.write(blob); await w.close();
    } else {
      const a = document.createElement("a");
      a.href = URL.createObjectURL(blob); a.download = m.attachmentName || "attachment";
      document.body.appendChild(a); a.click(); a.remove();
      setTimeout(() => URL.revokeObjectURL(a.href), 10000);
    }
    $("msgHint").textContent = handle
      ? "已接收并保存：" + (handle.name || m.attachmentName)
      : "已确认接收，浏览器正在下载（不支持选择保存位置时保存到默认下载目录）";
    return handle ? (handle.name || m.attachmentName || "已保存") : (m.attachmentName || "已下载");
  } catch (e) {
    $("msgHint").textContent = "接收失败：" + (e && e.message ? e.message : "未知错误");
    return null;
  } finally {
    chatSaving = false;
    if (btn) { btn.disabled = false; btn.textContent = "确认接收"; }
  }
}

// v1.15（R8）：共享 AudioContext，并在首次用户手势时 resume / 静默解锁 speechSynthesis。
let decreeAudioCtx = null;
let decreeSpeechUnlocked = false;
function unlockDecreeAudio() {
  try {
    const AC = window.AudioContext || window.webkitAudioContext;
    if (AC) {
      if (!decreeAudioCtx) decreeAudioCtx = new AC();
      if (decreeAudioCtx.state === "suspended" && decreeAudioCtx.resume) {
        const p = decreeAudioCtx.resume();
        if (p && p.catch) p.catch(function () { });
      }
    }
  } catch (e) { }
  try {
    if (window.speechSynthesis) {
      if (!decreeSpeechUnlocked) {
        decreeSpeechUnlocked = true;
        const u = new SpeechSynthesisUtterance(" ");
        u.volume = 0; u.lang = "zh-CN";
        speechSynthesis.speak(u);
      }
      if (speechSynthesis.paused && speechSynthesis.resume) speechSynthesis.resume();
    }
  } catch (e) { }
}

function playDecreeCue(m) {
  try {
    const AC = window.AudioContext || window.webkitAudioContext;
    if (AC) {
      if (!decreeAudioCtx) decreeAudioCtx = new AC();
      const ctx = decreeAudioCtx;
      if (ctx.state === "suspended" && ctx.resume) {
        const p = ctx.resume();
        if (p && p.catch) p.catch(function () { });
      }
      const now = ctx.currentTime;
      [0, 0.35, 0.7].forEach((t, i) => {
        const o = ctx.createOscillator(), g = ctx.createGain();
        o.type = "sine"; o.frequency.value = i === 2 ? 880 : 660;
        g.gain.setValueAtTime(0.0001, now + t);
        g.gain.exponentialRampToValueAtTime(0.25, now + t + 0.03);
        g.gain.exponentialRampToValueAtTime(0.0001, now + t + 0.28);
        o.connect(g); g.connect(ctx.destination); o.start(now + t); o.stop(now + t + 0.32);
      });
    }
  } catch (e) { }
  try {
    if (window.speechSynthesis && m.text) {
      speechSynthesis.cancel();
      const u = new SpeechSynthesisUtterance(m.text);
      u.lang = "zh-CN";
      speechSynthesis.speak(u);
    }
  } catch (e) { }
  try {
    if (document.hidden && "Notification" in window && Notification.permission === "granted") {
      const n = new Notification("ClassPilot 传旨", { body: (m.sender || "老师") + "：" + (m.text || "发来一个文件") });
      n.onclick = () => { window.focus(); n.close(); };
    }
  } catch (e) { }
}

function enqueueDecreeAlert(m) {
  chatAlertQueue.push(m);
  // 只有在既没有正在显示、也没有已排队的关闭调度时才立刻弹出；否则统一交给 closeDecreeAlert 的唯一 setTimeout。
  if (!chatAlertShowing && !chatAlertCloseTimer) showNextDecreeAlert();
}

function showNextDecreeAlert() {
  if (chatAlertShowing) return; // 防重入：已在显示时绝不叠加第二层
  if (chatAlertCloseTimer) { clearTimeout(chatAlertCloseTimer); chatAlertCloseTimer = null; }
  const m = chatAlertQueue.shift();
  if (!m) { chatAlertShowing = false; $("decreeOverlay").classList.add("hidden"); return; }
  chatAlertShowing = true;
  chatAlertMsg = m;
  $("decreeSender").textContent = "来自 " + (m.sender || "老师") + " · " + (m.time || "");
  $("decreeBody").textContent = m.text || "发来一个文件";
  const attach = $("decreeAttach");
  if (m.attachmentId) {
    attach.classList.remove("hidden");
    $("decreeAttachName").textContent = "📎 " + (m.attachmentName || "附件") + "（" + formatBytes(m.attachmentSize) + "）";
    $("decreeReceiveBtn").classList.remove("hidden");
    $("decreeReceiveBtn").disabled = false;
    $("decreeReceiveBtn").textContent = "确认接收…";
    $("decreeAttachHint").textContent = "";
  } else {
    attach.classList.add("hidden");
  }
  $("decreeOverlay").classList.remove("hidden");
  document.title = "【传旨】" + (m.text || "新消息").slice(0, 24);
  let remaining = m.attachmentId ? 20 : 15;
  $("decreeHint").textContent = remaining + " 秒后自动关闭";
  if (chatAlertTimer) clearInterval(chatAlertTimer);
  chatAlertTimer = setInterval(() => {
    remaining--;
    if (remaining <= 0) { closeDecreeAlert(); return; }
    $("decreeHint").textContent = remaining + " 秒后自动关闭";
  }, 1000);
  playDecreeCue(m);
}

function closeDecreeAlert() {
  if (chatAlertTimer) { clearInterval(chatAlertTimer); chatAlertTimer = null; }
  if ($("decreeOverlay")) $("decreeOverlay").classList.add("hidden");
  document.title = BASE_TITLE;
  chatAlertMsg = null;
  chatAlertShowing = false; // 先置 false，再只用一个 timeout 调度下一条
  if (chatAlertQueue.length && !chatAlertCloseTimer) {
    chatAlertCloseTimer = setTimeout(function () { chatAlertCloseTimer = null; showNextDecreeAlert(); }, 200);
  }
}

// 进入应用/退出登录时清空提醒队列并取消尚未触发的调度（避免旧会话的传旨弹到新会话上）。
function resetDecreeAlerts() {
  chatAlertQueue.length = 0;
  if (chatAlertCloseTimer) { clearTimeout(chatAlertCloseTimer); chatAlertCloseTimer = null; }
  closeDecreeAlert();
}

async function confirmAlertFile() {
  if (!chatAlertMsg) return;
  if (chatAlertTimer) { clearInterval(chatAlertTimer); chatAlertTimer = null; }
  const m = chatAlertMsg;
  const btn = $("decreeReceiveBtn");
  btn.disabled = true;
  btn.textContent = "请选择保存位置…";
  $("decreeAttachHint").textContent = "";
  $("decreeHint").textContent = "正在接收附件";
  const saved = await receiveChatFile(m, btn);
  if (chatAlertMsg !== m) return; // 等待保存期间用户已关闭或已切到下一条：不要改写新提醒的提示
  if (!saved) {
    btn.disabled = false;
    btn.textContent = "确认接收…";
    $("decreeHint").textContent = "可稍后在对话记录里再次点击「确认接收」";
    return;
  }
  btn.classList.add("hidden");
  $("decreeAttachHint").textContent = "已接收：" + saved;
  $("decreeHint").textContent = "点「关 闭」继续";
}

// URL 里带 ?pair=123456 时自动配对（扫码直接进）
// v1.15（R8）：任意首次用户手势都尝试解锁音频/朗读（capture 阶段，不影响按钮自身逻辑）。
["click", "touchend", "keydown"].forEach(function (evt) {
  document.addEventListener(evt, unlockDecreeAudio, true);
});
const params = new URLSearchParams(location.search);
const autoPair = params.get("pair");
if (autoPair) { $("codeInput").value = autoPair; pair(); }
else if (token) { enterApp(); }
</script>
</body>
</html>
""";
}
