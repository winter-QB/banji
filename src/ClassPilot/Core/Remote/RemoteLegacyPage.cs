namespace ClassPilot.Core.Remote;

/// <summary>
/// v1.9.3 手机遥控旧浏览器兼容页（ES5 + XMLHttpRequest + flex 布局）。
/// 面向 Android 7.x / Chrome 5x WebView、旧版微信等不支持 async/await、对象展开、CSS Grid/gap 的环境。
/// 地址：当前页面加 ?legacy=1；现代浏览器打开 ?compat=1 可查看 UA/特性诊断。
/// </summary>
internal static class RemoteLegacyPage
{
    public const string Html = """
<!doctype html>
<html lang="zh-CN">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1,maximum-scale=1">
<title>ClassPilot · 兼容模式</title>
<style>
  * { box-sizing:border-box; -webkit-tap-highlight-color:transparent; }
  body { margin:0; font-size:17px; font-family:-apple-system,"HarmonyOS Sans SC","Segoe UI",sans-serif; background:#eef3fb; color:#1f2329; }
  header { background:#3d7df0; color:#fff; padding:16px 16px 13px; }
  header h1 { margin:0; font-size:21px; letter-spacing:1px; }
  header p { margin:5px 0 0; font-size:13.5px; opacity:.9; }
  main { padding:12px; padding-bottom:30px; }
  .card { background:#fff; border-radius:14px; padding:14px; margin-bottom:10px; }
  .card h2 { margin:0 0 9px; font-size:16.5px; color:#42526b; font-weight:600; }
  .big { font-size:29px; font-weight:700; color:#317fff; }
  .muted { color:#8a94a6; font-size:13.5px; }
  .row { display:-webkit-box; display:-webkit-flex; display:flex; -webkit-box-align:center; -webkit-align-items:center; align-items:center; -webkit-box-pack:justify; -webkit-justify-content:space-between; justify-content:space-between; }
  .row > * { margin-right:8px; }
  .row > *:last-child { margin-right:0; }
  .grid { display:-webkit-flex; display:flex; -webkit-flex-wrap:wrap; flex-wrap:wrap; margin:-4px; }
  .grid button { width:calc(50% - 8px); margin:4px; }
  button { border:0; border-radius:11px; padding:12px 9px; font-size:15px; font-weight:600; background:#e8f0ff; color:#2463d4; }
  button:active { background:#dbe8ff; }
  button.primary { background:#317fff; color:#fff; }
  button.danger { background:#ffecec; color:#d92d20; }
  button.ghost { background:#f3f5f9; color:#42526b; }
  button.small { padding:8px 10px; font-size:13px; }
  .list { margin:0; padding:0; list-style:none; }
  .list li { display:-webkit-flex; display:flex; -webkit-box-align:center; -webkit-align-items:center; align-items:center; -webkit-box-pack:justify; -webkit-justify-content:space-between; justify-content:space-between; padding:9px 0; border-bottom:1px solid #f0f3f8; }
  .list li:last-child { border-bottom:0; }
  .list .name { font-size:15.5px; font-weight:600; }
  .list .time { color:#8a94a6; font-size:13px; margin-top:2px; }
  .list .ops { display:-webkit-flex; display:flex; }
  .list .ops button { margin-left:6px; }
  .badge { display:inline-block; padding:2px 8px; border-radius:99px; background:#e8f0ff; color:#2463d4; font-size:12px; }
  .highlight { background:#FFF3D6; border-radius:9px; padding:7px; }
  .hidden { display:none !important; }
  #codeInput { width:100%; font-size:26px; letter-spacing:9px; text-align:center; border:1px solid #dbe4f2; border-radius:11px; padding:11px; margin:10px 0; }
  #timerMinutes, #decreeSeconds { width:80px; padding:9px; border:1px solid #dbe4f2; border-radius:9px; text-align:center; font-size:16px; }
  #decreeText { width:100%; min-height:80px; padding:10px; border:1px solid #dbe4f2; border-radius:10px; font:inherit; }
  #decreeSignature { width:100%; margin-top:8px; padding:10px; border:1px solid #dbe4f2; border-radius:10px; font:inherit; }
  select { max-width:58%; padding:9px; border:1px solid #dbe4f2; border-radius:9px; font:inherit; background:#fff; }
  #toast { position:fixed; left:50%; bottom:20px; margin-left:-40%; width:80%; background:#1e283a; color:#fff; font-size:14px; padding:10px; border-radius:99px; opacity:0; text-align:center; pointer-events:none; }
  #toast.show { opacity:1; }
  .compatNote { margin-top:12px; color:#8a94a6; font-size:11px; text-align:center; }
</style>
</head>
<body>
<header>
  <h1>ClassPilot · 兼容模式</h1>
  <p id="subtitle">适用于 Android 7 / 旧版浏览器</p>
</header>
<main>
  <section class="card" id="pairCard">
    <h2>输入 ClassPilot 屏幕上的配对码</h2>
    <p class="muted">在教室电脑的「手机遥控」窗口生成 6 位配对码，10 分钟内有效、一次使用。</p>
    <input id="codeInput" maxlength="6" placeholder="6 位数字">
    <button class="primary" style="width:100%" onclick="pair()">连接 ClassPilot</button>
    <p class="muted" id="pairHint" style="margin:10px 0 0"></p>
  </section>

  <div id="app" class="hidden">
    <section class="card">
      <div class="row">
        <h2 style="margin:0">当前</h2>
        <span class="badge" id="roleBadge"></span>
      </div>
      <div class="big" id="currentTitle">—</div>
      <div class="muted" id="currentTime"></div>
      <div class="muted" id="countdown" style="margin-top:5px"></div>
      <div class="muted" id="nextTitle" style="margin-top:4px"></div>
    </section>

    <section class="card">
      <h2>今日值日 / 值周</h2>
      <div id="dutyInfo" class="muted">加载中…</div>
      <ul class="list" id="dutyList"></ul>
    </section>

    <section class="card">
      <h2>快捷操作</h2>
      <div class="grid">
        <button class="primary" onclick="act('pick')">抽签</button>
        <button onclick="act('timer.stopwatch')">开始正计时</button>
        <button class="ghost" onclick="act('timer.cancel')">取消计时</button>
        <button class="ghost" onclick="togglePet()">显示/隐藏宠物</button>
        <button class="ghost" onclick="toggleTable()">显示/隐藏课表</button>
        <button class="ghost" onclick="startTimer()">开始倒计时</button>
      </div>
      <div class="row" style="margin-top:9px">
        <span class="muted">倒计时</span>
        <span><input id="timerMinutes" type="number" min="1" max="120" value="5"> <span class="muted">分钟</span></span>
      </div>
    </section>

    <section class="card">
      <div class="row">
        <h2 style="margin:0">今日课表</h2>
        <button class="ghost small" id="clearBtn" onclick="clearOverride()">清除今日调课</button>
      </div>
      <p class="muted">班主任/授权同学可以改课，普通同学只能查看。</p>
      <ul class="list" id="todayList"></ul>
    </section>

    <section class="card" id="decreeCard">
      <h2>传旨（远程消息）</h2>
      <p class="muted">气泡是轻提醒，霸屏是全屏；署名和收件人必填。</p>
      <textarea id="decreeText" maxlength="200" placeholder="输入要传的话…"></textarea>
      <input id="decreeSignature" maxlength="24" placeholder="署名（必填，可填“无”）">
      <div class="row" style="margin-top:8px">
        <span class="muted">收件人</span>
        <select id="decreeRecipient"><option value="全班">全班</option></select>
      </div>
      <div class="row" style="margin-top:8px">
        <label class="muted"><input type="radio" name="decreeMode" value="bubble" checked> 气泡提醒</label>
        <label class="muted"><input type="radio" name="decreeMode" value="banner"> 全屏霸屏</label>
      </div>
      <div class="row" style="margin-top:8px">
        <span class="muted">显示时间</span>
        <span><input id="decreeSeconds" type="number" min="1" max="300" value="10"> <span class="muted">秒</span></span>
      </div>
      <button class="primary" style="width:100%;margin-top:10px" onclick="sendDecree()">传旨</button>
    </section>

    <section class="card hidden" id="permanentCard">
      <div class="row">
        <h2 style="margin:0">永久授权</h2>
        <span class="badge" id="permBadge"></span>
      </div>
      <div id="permInfo" class="muted" style="margin-top:5px"></div>
      <div id="permOwnActions" class="hidden" style="margin-top:8px">
        <button class="danger" onclick="deleteMyKey()">删除我的永久授权码</button>
      </div>
      <ul class="list" id="permList" style="margin-top:7px"></ul>
    </section>

    <section class="card">
      <div class="row">
        <span class="muted">连接正常 · 自动刷新</span>
        <button class="danger" onclick="logout()">断开</button>
      </div>
    </section>
    <div class="compatNote">兼容模式 · Android 7 / 旧 WebView</div>
  </div>
</main>
<div id="toast"></div>

<script>
var TOKEN_KEY = "classpilot_remote_token";
var token = "";
try { token = localStorage.getItem(TOKEN_KEY) || ""; } catch (e) { token = ""; }
var state = null;
var stateAt = 0;
var timer = null;
var uiTimer = null;

function $(id) { return document.getElementById(id); }
function showToast(msg) {
  var el = $("toast"); el.textContent = msg; el.className = "show";
  clearTimeout(showToast.t);
  showToast.t = setTimeout(function () { el.className = ""; }, 2200);
}
function pad2(n) { return n < 10 ? "0" + n : "" + n; }
function adjusted(sec) {
  if (sec === null || sec === undefined) return null;
  return Math.max(0, sec - Math.floor((new Date().getTime() - stateAt) / 1000));
}
function countdownText() {
  if (!state) return "";
  var currentEnd = adjusted(state.untilCurrentEnd);
  var nextStart = adjusted(state.untilNextStart);
  var schoolEnd = adjusted(state.untilSchoolEnd);
  var cd = "";
  if (currentEnd !== null) cd = "距下课 " + hhmmss(currentEnd);
  else if (nextStart !== null) cd = "距上课 " + hhmmss(nextStart);
  if (schoolEnd !== null) cd += (cd ? " · " : "") + "距放学 " + hhmmss(schoolEnd);
  return cd;
}
function renderCountdown() {
  if (!state) return;
  var el = $("countdown");
  if (el) el.textContent = countdownText();
}
function hhmmss(sec) {
  if (sec === null || sec === undefined) return "";
  sec = Math.max(0, Math.round(sec));
  var h = Math.floor(sec / 3600), m = Math.floor((sec % 3600) / 60), s = sec % 60;
  return (h > 0 ? h + ":" : "") + pad2(m) + ":" + pad2(s);
}
function apiBase() {
  var p = location.pathname || "/";
  if (p.charAt(p.length - 1) !== "/") p += "/";
  return p;
}
function request(method, path, body, done) {
  var xhr = new XMLHttpRequest();
  xhr.open(method, apiBase() + path, true);
  if (token) xhr.setRequestHeader("X-ClassPilot-Token", token);
  if (body) xhr.setRequestHeader("Content-Type", "application/json");
  xhr.onreadystatechange = function () {
    if (xhr.readyState !== 4) return;
    var data = null;
    try { data = JSON.parse(xhr.responseText); } catch (e) { data = null; }
    // v1.15（R5）：中继错误已统一为 JSON；非 JSON 响应（如代理错误页/纯文本）也给出 HTTP 状态与文本摘要。
    if (!data || typeof data !== "object") {
      var summary = (xhr.responseText || "").replace(/\s+/g, " ").slice(0, 120);
      data = { ok: false, error: "HTTP " + xhr.status + (summary ? "：" + summary : "（网络响应异常）") };
    }
    if (xhr.status === 401 && token) { logout(false); showToast("配对已过期，请重新连接"); }
    done(xhr.status, data);
  };
  xhr.send(body ? JSON.stringify(body) : null);
}
function pair() {
  var code = ($("codeInput").value || "").replace(/\s/g, "");
  if (!/^\d{6}$/.test(code)) { $("pairHint").textContent = "请输入 6 位数字配对码"; return; }
  $("pairHint").textContent = "连接中…";
  request("POST", "api/pair", { code: code }, function (status, data) {
    if (!data || !data.ok) { $("pairHint").textContent = (data && data.error) || "配对失败"; return; }
    token = data.token;
    try { localStorage.setItem(TOKEN_KEY, token); } catch (e) { }
    $("pairHint").textContent = "";
    enterApp();
  });
}
function enterApp() {
  $("pairCard").className = "card hidden";
  $("app").className = "";
  if (timer) clearInterval(timer);
  if (uiTimer) clearInterval(uiTimer);
  timer = setInterval(refresh, 5000);
  uiTimer = setInterval(renderCountdown, 1000);
  refresh();
}
function logout(show) {
  token = "";
  try { localStorage.removeItem(TOKEN_KEY); } catch (e) { }
  if (timer) { clearInterval(timer); timer = null; }
  if (uiTimer) { clearInterval(uiTimer); uiTimer = null; }
  $("app").className = "hidden";
  $("pairCard").className = "card";
  if (show !== false) showToast("已断开");
}
function refresh() {
  if (!token) return;
  request("GET", "api/state", null, function (status, data) {
    if (!data || !data.ok) return;
    state = data;
    stateAt = new Date().getTime();
    render();
  });
}
function el(tag, cls, text) {
  var e = document.createElement(tag);
  if (cls) e.className = cls;
  if (text !== undefined && text !== null) e.textContent = text;
  return e;
}
function render() {
  if (!state) return;
  var role = state.roleName || "只读";
  $("roleBadge").textContent = role;
  var cur = state.current;
  $("currentTitle").textContent = cur ? (cur.course || cur.name || "未设置") : (state.phase || "");
  $("currentTime").textContent = cur ? (cur.name + " · " + cur.start + "–" + cur.end) : (state.phase || "");
  $("countdown").textContent = countdownText();
  $("nextTitle").textContent = state.next ? ("下节 " + state.next.start + " " + (state.next.course || state.next.name)) : "";
  $("subtitle").textContent = (state.greeting || ("已连接 · " + role)) + " · " + state.now;
  if (state.timer && state.timer.running) $("subtitle").textContent += " · 计时 " + state.timer.display;
  populateRecipients();
  renderPermanent();
  renderToday();
  renderDuty();
  $("clearBtn").className = "ghost small" + (state.canModifyTimetable && state.hasTodayOverride ? "" : " hidden");
  $("decreeCard").className = "card" + (state.canSendDecree ? "" : " hidden");
}
function renderToday() {
  var list = $("todayList");
  list.innerHTML = "";
  var items = state.today || [];
  for (var i = 0; i < items.length; i++) {
    (function (course) {
      var li = document.createElement("li");
      var left = document.createElement("div");
      left.appendChild(el("div", "name", (course.course || course.name || "未设置") + "  "));
      left.appendChild(el("div", "time", course.start + "–" + course.end));
      li.appendChild(left);
      if (courseHighlighted(course)) li.className = "highlight";
      if (state.canModifyTimetable) {
        var ops = document.createElement("div");
        ops.className = "ops";
        var edit = document.createElement("button");
        edit.className = "small";
        edit.textContent = "改课";
        edit.onclick = function () {
          var v = prompt("第" + course.index + "节改成什么课？（留空表示取消这节）", course.course || "");
          if (v === null) return;
          if (v.replace(/\s/g, "") === "") act("timetable.set", { periodIndex: course.index, cancel: true });
          else act("timetable.set", { periodIndex: course.index, course: v });
        };
        var cancel = document.createElement("button");
        cancel.className = "danger small";
        cancel.textContent = "取消";
        cancel.onclick = function () {
          if (confirm("取消第" + course.index + "节？")) act("timetable.set", { periodIndex: course.index, cancel: true });
        };
        ops.appendChild(edit); ops.appendChild(cancel);
        li.appendChild(ops);
      }
      list.appendChild(li);
    })(items[i]);
  }
}
function renderDuty() {
  var info = $("dutyInfo"), list = $("dutyList");
  list.innerHTML = "";
  var duty = state.duty;
  if (duty && (duty.group || (duty.tasks && duty.tasks.length > 0))) {
    info.textContent = (duty.mode === "Daily" ? "今日值日" : "本周值周") + "：" + (duty.group || duty.summary || "未配置") + (duty.paused ? "（暂停）" : "");
    var tasks = duty.tasks || [];
    for (var i = 0; i < tasks.length; i++) {
      var li = document.createElement("li");
      var left = document.createElement("div");
      left.appendChild(el("div", "name", tasks[i].name));
      left.appendChild(el("div", "time", tasks[i].members || "未安排"));
      li.appendChild(left);
      list.appendChild(li);
    }
  } else {
    info.textContent = "暂无值日信息（未配置或今天没有任务）";
  }
}
function courseHighlighted(course) {
  if (!state) return false;
  var name = (course.course || "") + " " + (course.name || "");
  if (state.subject && name.indexOf(state.subject) >= 0) return true;
  if (state.isClassTeacher && /班会|班务|德育|班主任/.test(name)) return true;
  return false;
}
function populateRecipients() {
  var sel = $("decreeRecipient");
  if (!sel) return;
  var current = sel.value || "全班";
  sel.innerHTML = "";
  var all = document.createElement("option"); all.value = "全班"; all.textContent = "全班"; sel.appendChild(all);
  var names = state.students || [];
  for (var i = 0; i < names.length; i++) {
    var opt = document.createElement("option"); opt.value = names[i]; opt.textContent = names[i]; sel.appendChild(opt);
  }
  for (var j = 0; j < sel.options.length; j++) {
    if (sel.options[j].value === current) { sel.selectedIndex = j; break; }
  }
}
function act(action, payload) {
  if (!token) return;
  var body = { action: action };
  if (payload) for (var k in payload) if (payload.hasOwnProperty(k)) body[k] = payload[k];
  request("POST", "api/action", body, function (status, data) {
    if (!data) return;
    if (!data.ok) { showToast(data.error || "操作失败"); return; }
    if (data.message) showToast(data.message);
    if (data.state) { state = data.state; render(); } else refresh();
  });
}
function startTimer() {
  var m = parseInt(($("timerMinutes").value || "5"), 10);
  if (!m || m < 1) m = 5;
  if (m > 120) m = 120;
  act("timer.start", { minutes: m });
}
function clearOverride() {
  if (confirm("清除今天的所有调课？")) act("timetable.clear");
}
function sendDecree() {
  var text = ($("decreeText").value || "").replace(/^\s+|\s+$/g, "");
  if (!text) { showToast("先输入要传的话"); return; }
  var sig = ($("decreeSignature").value || "").replace(/^\s+|\s+$/g, "");
  if (!sig) { showToast("请填写署名（可填“无”）"); return; }
  var recipient = $("decreeRecipient").value || "全班";
  var modes = document.getElementsByName("decreeMode");
  var mode = "bubble";
  for (var i = 0; i < modes.length; i++) if (modes[i].checked) mode = modes[i].value;
  var sec = parseInt(($("decreeSeconds").value || "10"), 10);
  if (!sec || sec < 1) sec = 10;
  if (sec > 300) sec = 300;
  act("notice.send", { text: text, mode: mode, seconds: sec, signature: sig, recipient: recipient });
  $("decreeText").value = "";
  $("decreeSignature").value = "";
}
function deleteMyKey() {
  if (!confirm("删除后当前登录会立即失效，且无法恢复。确定？")) return;
  request("POST", "api/action", { action: "auth.delete-self" }, function (status, data) {
    if (data && data.ok) { logout(); showToast("已删除永久授权码"); }
    else showToast((data && data.error) || "删除失败");
  });
}
function togglePet() { act(state && state.hidePet ? "pet.show" : "pet.hide"); }
function toggleTable() { act(state && state.showTable ? "table.hide" : "table.show"); }
function deleteKeyById(id) {
  if (!confirm("确定删除这个永久授权密码？")) return;
  act("auth.delete-key", { id: id });
}
function renderPermanent() {
  var card = $("permanentCard");
  var visible = state.hasPermanentKey || state.canDeleteOtherKeys;
  card.className = "card" + (visible ? "" : " hidden");
  if (!visible) return;
  $("permBadge").textContent = state.isDeveloper ? "开发者" : state.isClassTeacher ? "班主任" : "教师";
  $("permInfo").textContent = state.hasPermanentKey
    ? (state.ownerName + (state.subject ? " · " + state.subject : "") + (state.isClassTeacher ? " · 班主任" : "") + " · 永久有效")
    : "班主任/开发者可管理永久授权密码";
  $("permOwnActions").className = (state.hasPermanentKey && !state.isDeveloper) ? "" : "hidden";
  var list = $("permList");
  list.innerHTML = "";
  var keys = state.permanentKeys || [];
  for (var i = 0; i < keys.length; i++) {
    (function (k) {
      var li = document.createElement("li");
      var left = document.createElement("div");
      left.appendChild(el("div", "name", k.ownerName + (k.subject ? " · " + k.subject : "") + (k.isClassTeacher ? " · 班主任" : "")));
      left.appendChild(el("div", "time", k.isDeveloper ? "开发者固定密码（不可删除）" : ("创建于 " + k.createdAt)));
      li.appendChild(left);
      if (!k.isDeveloper && state.canDeleteOtherKeys) {
        var del = document.createElement("button");
        del.className = "danger small"; del.textContent = "删除";
        del.onclick = function () { deleteKeyById(k.id); };
        li.appendChild(del);
      }
      list.appendChild(li);
    })(keys[i]);
  }
}
(function () {
  if (token) enterApp();
})();
</script>
</body>
</html>
""";

    public const string CompatHtml = """
<!doctype html>
<html lang="zh-CN">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1">
<title>ClassPilot · 兼容诊断</title>
<style>
  body{margin:0;padding:18px;background:#eef3fb;color:#1f2329;font:14px -apple-system,"Segoe UI",sans-serif}
  .card{background:#fff;border-radius:14px;padding:16px;margin-bottom:12px;overflow-wrap:break-word}
  h1{font-size:18px;margin:0 0 10px}
  code{background:#f3f5f9;padding:2px 5px;border-radius:5px;font-size:12px}
  .ok{color:#0a7a35}.bad{color:#c62828}
  p{margin:7px 0;line-height:1.5;font-size:13px}
</style>
</head>
<body>
<div class="card">
  <h1>ClassPilot 兼容诊断</h1>
  <p>当前地址：<code id="url"></code></p>
  <p>User-Agent：<br><code id="ua"></code></p>
</div>
<div class="card">
  <h1>特性检测</h1>
  <p id="features"></p>
</div>
<div class="card">
  <p>如果“async/await”或“对象展开”显示红叉，请使用兼容模式：在地址后加 <code>?legacy=1</code>；如果页面本身打不开，请检查设备网络/HTTPS 证书/时间。</p>
</div>
<script>
function ok(v){return v?'<span class="ok">✓ 支持</span>':'<span class="bad">✗ 不支持</span>';}
document.getElementById("url").textContent=location.href;
document.getElementById("ua").textContent=navigator.userAgent;
var asyncOk=false,spreadOk=false,fetchOk=!!window.fetch,promiseOk=!!window.Promise;
try{new Function("async function x(){}");asyncOk=true;}catch(e){}
try{new Function("return ({...{a:1},b:2})");spreadOk=true;}catch(e){}
var gapOk=false;
try{gapOk=CSS.supports('gap','1px');}catch(e){gapOk=false;}
document.getElementById("features").innerHTML=
 'async/await：'+ok(asyncOk)+'<br>'+
 '对象展开 {...}：'+ok(spreadOk)+'<br>'+
 'fetch：'+ok(fetchOk)+'<br>'+
 'Promise：'+ok(promiseOk)+'<br>'+
 'CSS flex gap：'+ok(gapOk);
</script>
</body>
</html>
""";
}
