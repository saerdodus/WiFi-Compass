"use strict";
// Escape user notes and radio-provided strings at the HTML boundary. Only
// trusted markup from application helpers may be inserted directly.
const $ = (s) => document.getElementById(s),
  esc = (s) =>
    String(s == null ? "" : s).replace(
      /[&<>"']/g,
      (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" })[c],
    );
let data = {};
try {
  data = JSON.parse(Device.load()) || {};
} catch (e) {}
let p = { ...defaults, ...data.settings },
  marks = data.marks || {},
  historyRows = data.rows || [],
  band = p.remember ? p.band : "",
  fav = p.remember && p.fav;
// state is the latest observed network, target is a user intention, queue is a
// persisted comparison and job is the in-flight measurement. Never treat a
// suggestion or a requested target as evidence that Android switched APs.
let state = {},
  page = "near",
  queue = data.queue || null,
  job = null,
  dialogAP = null,
  target = data.target || null,
  display = [],
  noticeTimer = 0,
  scanNote = "",
  noticeAt = 0,
  readyOnce = false;
const t = (z, e, j) => (p.lang === "ja" ? j : p.lang === "en" ? e : z);
const labels = {
  near: () => t("附近", "Nearby", "周辺"),
  compare: () => t("对比", "Compare", "比較"),
  history: () => t("记录", "History", "履歴"),
  settings: () => t("设置", "Settings", "設定"),
};
const icons = {
  logo: '<path d="M3 9Q12 1 21 9M6.5 13Q12 8 17.5 13"/><circle cx="12" cy="17.5" r="2.2" fill="#65e9ca" stroke="none"/>',
  near: '<path d="M2 8Q12 0 22 8M5 12Q12 6 19 12M8.5 15.5Q12 12 15.5 15.5"/><circle cx="12" cy="19" r="1"/>',
  settings:
    '<path d="M3 6h4m4 0h10M3 12h11m4 0h3M3 18h4m4 0h10"/><circle cx="9" cy="6" r="2"/><circle cx="16" cy="12" r="2"/><circle cx="9" cy="18" r="2"/>',
  history: '<path d="M3.5 10a8.6 8.6 0 1 1 1.4 7M3 5v5h5M12 7v5l3 2"/>',
  compare: '<path d="M4 20V9h4v11zM10 20V4h4v16zM16 20V12h4v8z"/>',
  copy: '<rect x="8" y="7" width="12" height="14" rx="2"/><path d="M15 4V3H5Q3 3 3 5V15H5"/>',
  share: '<path d="M12 15V3M7.5 7.5 12 3l4.5 4.5M4 13v6q0 2 2 2h12q2 0 2-2v-6"/>',
  refresh: '<path d="M4 10a8 8 0 0 1 14-3l2 3m0-6v6h-6m6 4a8 8 0 0 1-14 3l-2-3m0 6v-6h6"/>',
  star: '<path d="m12 2 3 6.5 7 1-5 5 1.25 7-6.25-3.4-6.25 3.4 1.25-7-5-5 7-1Z"/>',
  close: '<path d="M5 5l14 14M19 5 5 19"/>',
  pulse: '<path d="M2 12h5l3-8 4 16 3-8h5"/>',
  right: '<path d="m9 5 7 7-7 7"/>',
  help: '<circle cx="12" cy="12" r="9"/><path d="M9.5 9a2.6 2.6 0 1 1 4.2 2l-1.7 1.6v1M12 17h.01"/>',
  check: '<path d="m4 13 5 5L20 6"/>',
};
const icon = (k, n = 20, fill = false) =>
  `<svg aria-hidden="true" width="${n}" height="${n}" viewBox="0 0 24 24" fill="${fill ? "currentColor" : "none"}" stroke="currentColor" stroke-width="1.85" stroke-linecap="round" stroke-linejoin="round">${icons[k] || ""}</svg>`;
const btn = (key, txt, cl = "", label = "") =>
  `<button type="button" class="${cl}" data-do="${key}" ${label ? 'aria-label="' + esc(label) + '"' : ""}>${txt}</button>`;
const ib = (key, i, title) => btn(key, icon(i, 21), "icon", title);
const mark = (a) => marks[idOf(a)] || {},
  isFav = (a) => !!mark(a).fav,
  cur = () => state.current;
const short = (a) => a.id.slice(-8),
  fmt = (v) => (v == null ? "—" : Math.round(v)),
  tm = (v) =>
    new Date(v).toLocaleTimeString(
      p.lang === "zh" ? "zh-CN" : p.lang === "ja" ? "ja-JP" : "en-GB",
      { hour12: false, hour: "2-digit", minute: "2-digit" },
    );
const stamp = (v) => `${new Date(v).getMonth() + 1}/${new Date(v).getDate()}  ${tm(v)}`;
const loss = (r) => (r && r.sent ? Math.round((1000 * r.failed) / r.sent) / 10 + "%" : "—");
const names = {
  peak: () => t("峰值超限", "Peak over limit", "最大値超過"),
  p95: () => t("P95 超限", "P95 over limit", "P95 超過"),
  failure: () => t("失败率达限", "Failure limit reached", "失敗率超過"),
};
const reason = (r) =>
  r.excluded.map((k) => names[k]()).join(" · ") +
  (r.early ? " · " + t("提前结束", "Ended early", "早期終了") : "");
// Persist resumable progress and completed results only. A partially sampled
// job is deliberately ephemeral if the Activity is recreated.
function save() {
  p.band = p.remember ? band : "";
  p.fav = !!(p.remember && fav);
  Device.save(JSON.stringify({ settings: p, marks, rows: historyRows, target, queue }));
}
function msg(s) {
  $("message").textContent = s;
  clearTimeout(noticeTimer);
  noticeTimer = setTimeout(() => ($("message").textContent = ""), 4200);
}
function header() {
  Device.language(p.lang);
  document.documentElement.lang = p.lang === "zh" ? "zh-CN" : p.lang;
  $("top").innerHTML =
    `<header><div class="row brand"><span class="mark">${icon("logo", 25)}</span><h1>${t("Wi-Fi 选点助手", "Wi-Fi Compass", "Wi-Fi コンパス")}</h1></div><div class="row">${ib("share", "share", t("导出与复制", "Export and copy", "出力とコピー"))}${ib("help", "help", t("使用说明", "Help", "使い方"))}</div></header>`;
  $("nav").innerHTML =
    '<div class="tabs">' +
    Object.keys(labels)
      .map((k) => btn("page-" + k, icon(k, 21) + labels[k](), page === k ? "active" : ""))
      .join("") +
    "</div>";
}
function show(title, content) {
  $("sheet").innerHTML =
    `<div class="between"><h2>${title}</h2>${ib("close", "close", t("关闭", "Close", "閉じる"))}</div>` +
    content;
  $("shade").hidden = false;
  document.body.style.overflow = "hidden";
  $("sheet").scrollTop = 0;
}
function closeSheet() {
  $("shade").hidden = true;
  $("sheet").innerHTML = "";
  document.body.style.overflow = "";
}
function go(k) {
  if (job && k !== page) {
    msg(
      t(
        "测量期间请停留在当前页。",
        "Stay on this page while testing.",
        "測定中はこの画面のままお待ちください。",
      ),
    );
    return;
  }
  closeSheet();
  page = k;
  header();
  render();
  window.scrollTo(0, 0);
}
window.backAction = () => {
  if (!$("shade").hidden) {
    closeSheet();
    return true;
  }
  if (job) {
    msg(t("请先停止测量。", "Stop the test first.", "先に測定を停止してください。"));
    return true;
  }
  if (page !== "near") {
    go("near");
    return true;
  }
  return false;
};
function sparks(points) {
  if (!points.length) return "";
  let max = Math.max(40, ...points.map((x) => x.tcp));
  let draw = "",
    prev = null;
  points.forEach((a, i) => {
    let x = 3 + (i * 294) / Math.max(1, points.length - 1),
      y = a.tcp < 0 ? 4 : 55 - (50 * a.tcp) / max;
    if (a.tcp < 0) {
      draw += `<path d="M${x} 5V55" stroke="#dd6656" stroke-width="1.6" stroke-dasharray="3 3"/>`;
      prev = null;
      return;
    }
    if (prev)
      draw += `<path d="M${prev.x} 56V${prev.y}L${x} ${y}V56Z" fill="#e8f0ff"/><path d="M${prev.x} ${prev.y}L${x} ${y}" vector-effect="non-scaling-stroke" stroke="#2d65e1" stroke-width="1.8"/>`;
    if (a.tcp >= 250 || i === points.length - 1 || points.length <= 24)
      draw += `<circle cx="${x}" cy="${y}" r="${a.tcp >= 250 ? 2.6 : 1.85}" fill="${a.tcp >= 250 ? "#ee8831" : "#265ad6"}"/>`;
    prev = { x, y };
  });
  return `<svg class="spark" viewBox="0 0 300 60" preserveAspectRatio="none"><path d="M0 5H300M0 30H300M0 55H300" stroke="#e2ebfa" stroke-dasharray="3 3"/>${draw}</svg>`;
}
function metric(title, v, unit = "", cl = "") {
  return `<div><small>${title}</small><b class="${cl}">${v}${unit && v !== "—" ? `<em> ${unit}</em>` : ""}</b></div>`;
}
const rowStats = (r) =>
  `<div class="metrics">${metric(t("中位数", "Median", "中央値"), fmt(r && r.tcp.median), "ms")}${metric("P95", fmt(r && r.tcp.p95), "ms", r && r.tcp.p95 >= 150 ? "warning" : "")}${metric(t("失败率", "Failures", "失敗率"), loss(r && r.tcp), "", r && r.tcp.failed ? "warning" : "")}${metric("DNS", fmt(r && r.dns.median), "ms")}</div>`;
function resultInfo(r) {
  return (
    `<div class="between muted wrap"><span>${stamp(r.time)} · ${r.points.length} ${t("次", "samples", "回")}</span><span>${t("峰值", "Peak", "最大")} ${fmt(r.tcp.peak)}${r.tcp.peak == null ? "" : " ms"} · ${t("失败", "Failed", "失敗")} ${r.tcp.failed}/${r.tcp.sent}</span></div>` +
    (r.excluded.length ? `<div class="small warning state">${reason(r)}</div>` : "")
  );
}
function hero(c) {
  return `<section class="card hero"><div class="between"><div class="row mini"><span class="dot"></span>${t("当前连接", "Connected", "接続中")}</div>${btn("wifi", t("系统 Wi-Fi", "Wi-Fi settings", "Wi-Fi 設定") + icon("right", 14))}</div><h2>${esc(c.ssid)}</h2><div class="row mono">${esc(c.id)}${isFav(c) ? " ★" : ""}${mark(c).alias ? " · " + esc(mark(c).alias) : ""}</div><div class="metrics">${metric(t("频段", "Band", "帯域"), c.band, "GHz")}${metric(t("信道", "Channel", "チャネル"), c.ch || "—")}${metric(t("信号", "Signal", "信号"), c.rssi, "dBm")}${metric(t("链路", "Link", "リンク"), c.speed > 0 ? c.speed : "—", "Mbps")}</div></section>`;
}
// A channel change invalidates the displayed trace even on the same BSSID.
const latest = (a) => historyRows.find((x) => sameAP(a, x.ap) && x.ap.freq === a.freq);
function measureCard(c) {
  let r = job ? { ...assess(job.points, job.p), points: job.points } : latest(c);
  return `<section class="card measure"><div class="between testhead"><h2>${t("连接质量", "Link quality", "接続品質")}</h2>${job ? `<small>${r.points.length} / ${job.p.n}</small>` : btn("page-settings", `${p.n} ${t("次", "samples", "回")}  ▾`, "soft")}</div>${rowStats(r)}${r && r.points.length ? sparks(r.points) : '<div class="subtitle state">' + t("用当前 Wi-Fi 测试，不会主动换网。", "Test using your current Wi-Fi connection.", "現在の Wi-Fi のまま測定します。") + "</div>"}${job ? `<div class="progress"><i style="width:${(r.points.length * 100) / job.p.n}%"></i></div><div class="state muted">${esc(job.ap.id)} · ${t("请保持前台", "Keep this screen open", "画面を開いたままお待ちください")}</div>` : r ? resultInfo(r) : ""}<div class="actions">${job ? btn("stop", t("停止测量", "Stop test", "測定を停止"), "danger") : btn("test", icon("pulse") + t("测当前延迟", "Test current AP", "現在の AP を測定"), "primary")}</div></section>`;
}
function gate() {
  let title, info, act, cap;
  if (!readyOnce)
    return `<section class="card empty">${t("正在读取 Wi-Fi…", "Reading Wi-Fi…", "Wi-Fi を取得中…")}</section>`;
  if (!state.fine) {
    title = t("查看附近的接入点", "See nearby access points", "周辺の AP を表示");
    info = t(
      "Android 读取 Wi-Fi 名称和 BSSID 需要精确位置权限，并要求开启系统定位。请选择“使用应用时允许”和“精确”。本应用不读取 GPS 坐标，也不在后台追踪位置。",
      "Allow precise location while using the app, then enable system location. Android requires this to read Wi-Fi names and BSSIDs. We do not read GPS coordinates or track your location.",
      "Wi-Fi 名と BSSID の取得には「アプリの使用中のみ許可」と「正確な位置情報」、端末の位置情報設定が必要です。GPS 座標の取得や追跡は行いません。",
    );
    act = "ask";
    cap = t("授权并读取", "Grant access", "権限を許可");
  } else if (!state.enabled) {
    title = t("请打开 Wi-Fi", "Turn on Wi-Fi", "Wi-Fi をオンにしてください");
    info = t(
      "先从系统设置连接校园网或家庭 Wi-Fi。",
      "Connect to campus or home Wi-Fi first.",
      "先に学内または自宅の Wi-Fi に接続してください。",
    );
    act = "wifi";
    cap = t("打开 Wi-Fi 设置", "Open Wi-Fi settings", "Wi-Fi 設定を開く");
  } else if (!state.location) {
    title = t("请开启系统定位", "Enable location services", "位置情報をオンにする");
    info = t(
      "开启后回到应用，才能核对实际 BSSID。",
      "Return here after enabling location to verify the BSSID.",
      "有効にしてからアプリに戻ると BSSID を確認できます。",
    );
    act = "location";
    cap = t("打开定位设置", "Location settings", "位置情報の設定");
  } else {
    title = t("尚未读取到有效连接", "No active Wi-Fi detected", "有効な Wi-Fi 接続がありません");
    info = t(
      "请连上 Wi-Fi、完成认证后回来。若已连接，请检查精确位置和附近设备权限。",
      "Connect and authenticate in system settings, then return. Check precise location and nearby device permissions.",
      "Wi-Fi の認証後に戻ってください。正確な位置情報と付近のデバイスの権限をご確認ください。",
    );
    act = state.near ? "wifi" : "ask";
    cap = state.near
      ? t("系统 Wi-Fi", "Wi-Fi settings", "Wi-Fi 設定")
      : t("申请权限", "Grant access", "権限を許可");
  }
  return `<section class="card stack"><span class="mark">${icon("logo", 26)}</span><h2>${title}</h2><p class="small muted">${info}</p><div class="actions">${btn(act, cap, "primary")}${btn("permissions", t("应用权限", "App permissions", "アプリの権限"))}</div>${btn("read", icon("refresh", 16) + t("重新读取", "Read again", "再読み込み"), "text")}</section>`;
}
function sig(a) {
  let n = a.rssi >= -60 ? 4 : a.rssi >= -68 ? 3 : a.rssi >= -76 ? 2 : 1;
  let color = n >= 3 ? "#19a68b" : n === 2 ? "#e2931f" : "#ca5941";
  return (
    '<span class="signal">' +
    [1, 2, 3, 4]
      .map((k) => `<i style="height:${k * 3 + 1}px;background:${k <= n ? color : "#d9e2ef"}"></i>`)
      .join("") +
    "</span>" +
    a.rssi +
    " dBm"
  );
}
function filtered() {
  return (state.aps || [])
    .filter((a) => (!band || a.band === band) && (!fav || isFav(a)))
    .sort(
      (a, b) =>
        Number(sameAP(cur(), b)) - Number(sameAP(cur(), a)) ||
        Number(isFav(b)) - Number(isFav(a)) ||
        b.rssi - a.rssi,
    );
}
function filters() {
  return (
    '<div class="filters">' +
    ["", "2.4", "5", "6"]
      .filter(
        (b) => b !== "6" || band === "6" || (state.aps && state.aps.some((a) => a.band === "6")),
      )
      .map((b) =>
        btn("band-" + b, b ? b + " GHz" : t("全部", "All", "すべて"), band === b ? "selected" : ""),
      )
      .join("") +
    btn(
      "fav",
      icon("star", 17, fav),
      "star " + (fav ? "on selected" : ""),
      t("仅收藏", "Favorites only", "お気に入りのみ"),
    ) +
    "</div>"
  );
}
function apRow(a, i) {
  let here = sameAP(cur(), a),
    r = latest(a),
    alias = mark(a).alias;
  return `<div class="ap ${here ? "here" : ""}"><div class="row mainline">${btn("star-" + i, icon("star", 19, isFav(a)), "icon star " + (isFav(a) ? "on" : ""), t("收藏", "Favorite", "お気に入り"))}<div class="grow"><div class="row wrap tiny"><b>${esc(alias || a.ssid)}</b>${here ? `<span class="pill current">${t("当前", "Active", "接続中")}</span>` : ""}</div><span class="mono">${esc(a.id)}</span></div>${btn("ap-" + i, t("详情", "Details", "詳細") + icon("right", 13), "go " + (here ? "soft" : ""))}</div><div class="meta"><span>${a.band} GHz · CH ${a.ch}</span><span>${sig(a)}</span><span>${r ? `P95 <b class="${r.excluded.length ? "warning" : "blue"}">${fmt(r.tcp.p95)} ms${r.excluded.length ? " !" : ""}</b>` : t("未测试", "Untested", "未測定")}</span>${a.age > 120 ? '<span class="warning">' + t("旧缓存", "Stale", "古い情報") + "</span>" : ""}</div></div>`;
}
function targetBox() {
  let box = "";
  if (queue)
    box += `<div class="box between"><span>${queue.index < queue.list.length ? t("有未完成的对比", "Comparison in progress", "比較の途中です") : t("本轮对比已结束", "Comparison finished", "比較が完了しました")} · ${queue.index}/${queue.list.length}</span>${btn("page-compare", t("查看", "View", "確認"), "text small")}</div>`;
  if (target) {
    let ok = sameAP(target, cur());
    box += `<div class="box ${ok ? "ok" : "amber"}"><b>${ok ? t("已核对目标 AP", "Target AP verified", "対象 AP を確認済み") : t("实际连接与目标不同", "Target not connected", "指定先と接続先が異なります")}</b><div class="mono">${esc(target.ssid)} · ${esc(target.id)}</div><div class="row wrap">${btn("untarget", t("取消目标", "Clear target", "目標を解除"), "text small")}${ok ? "" : btn("wifi", t("系统 Wi-Fi", "Wi-Fi settings", "Wi-Fi 設定"), "text small")}</div></div>`;
  }
  if (state.suggestion)
    box += `<div class="box"><strong>${t("Android 已收到建议", "Suggestion submitted", "提案を送信済み")}</strong><br>${esc(state.suggestion)}<br>${btn("removeAsk", t("移除系统建议", "Remove suggestion", "提案を削除"), "text small")}</div>`;
  return box ? `<div class="spaced">${box}</div>` : "";
}
function nearby() {
  const c = cur();
  display = filtered();
  if (!c) return gate() + targetBox() + campus();
  return `<div class="wide">${hero(c)}${measureCard(c)}</div>${targetBox()}<div class="split"><h2>${t("接入点", "Access points", "アクセスポイント")} <span class="badge">${display.length}</span></h2>${btn("scan", icon("refresh", 16) + t("重新扫描", "Rescan", "再スキャン"))}</div>${filters()}<div class="listing">${display.map(apRow).join("") || '<div class="empty">' + t("没有符合筛选条件的 AP。", "No APs match these filters.", "該当する AP はありません。") + "</div>"}</div><div class="statusline">${showScanNote()}</div>${mind(c.ssid) ? campus() : ""}`;
}
function showScanNote() {
  return scanNote && Date.now() - noticeAt < 45000
    ? scanNote
    : t(
        "只显示同名 Wi-Fi 和相关 MIND 网络。系统可能返回缓存。",
        "Shows this Wi-Fi and related MIND networks. Android may return cached results.",
        "同じ Wi-Fi と関連する MIND のみ表示します。キャッシュの場合があります。",
      );
}
function campus() {
  return `<div class="box campus"><div class="between"><b>${t("明治大学 · 分频段连接", "Meiji · Band-specific Wi-Fi", "明治大学 · 周波数帯別 Wi-Fi")}</b>${btn("wifi", t("系统设置", "Settings", "設定"), "text small")}</div><div class="mono">2.4 GHz　 MIND-wireless-ap-bg<br>5 GHz　　 MIND-wireless-ap-n</div><div class="state">${t("需要学校提供的共享密钥和网页认证。请在系统里连接，回到这里核对。", "Requires the school’s shared key and web login. Connect in system settings and return here.", "学内の共有キーと Web 認証が必要です。システム設定で接続し、ここに戻ってください。")}</div></div>`;
}
function details(a) {
  if (!a) return;
  dialogAP = a;
  let ok = sameAP(cur(), a),
    canSuggest = ["WPA2", "WPA3"].includes(a.security) && a.age <= 120 && a.ssid !== "0000_MIND_1x";
  show(
    t("接入点详情", "Access point", "AP の詳細"),
    `<div class="box"><b>${esc(a.ssid)}</b><div class="mono">${esc(a.id)}</div>${a.band} GHz · CH ${a.ch} · ${a.rssi} dBm · ${esc(a.security)}<br>${ok ? t("已核对实际连接", "Verified connection", "接続確認済み") : t("扫描缓存", "Scan age", "スキャンから") + " " + a.age + " s"}</div><div class="gap"></div><input id="alias" maxlength="32" placeholder="${t("教室、楼层或座位备注", "Room, floor or seat", "教室・階・座席のメモ")}" value="${esc(mark(a).alias)}"><div class="actions">${btn("note", t("保存备注", "Save note", "メモを保存"), "soft")}${btn("mac", t("复制地址", "Copy BSSID", "BSSID をコピー"))}</div>` +
      (ok
        ? `<div class="actions">${btn("test", t("测当前连接", "Test current AP", "現在の AP を測定"), "primary")}</div>`
        : `<p>${canSuggest ? t("可让 Android 优先考虑这个 BSSID。需要该 Wi-Fi 的共享密钥，系统决定是否切换，可能短暂断网。", "Ask Android to consider this BSSID using the network’s shared key. Android decides whether to switch. Wi-Fi may disconnect.", "Wi-Fi の共有キーを使ってこの BSSID を提案できます。切り替えは Android が決め、一時切断される場合があります。") : t("系统负责认证和选点。设为目标后去系统 Wi-Fi 连接，回来会自动核对实际 BSSID。无法强制锁定。", "Android handles authentication and AP selection. Mark this target, connect in Wi-Fi settings and return for verification. Pinning is unavailable.", "認証と AP 選択は OS が行います。目標を設定し、Wi-Fi 設定で接続後に戻ると BSSID を確認できます。固定はできません。")}</p><div class="actions">${btn("target", t("设为核对目标", "Track target", "目標に設定"), "soft")}${btn("targetWifi", t("去系统连接", "Wi-Fi settings", "Wi-Fi 設定"), "primary")}</div>${canSuggest ? `<div class="actions">${btn("suggest", t("向 Android 建议此 BSSID", "Suggest BSSID to Android", "Android に BSSID を提案"))}</div>` : ""}`),
  );
}
// Keep the current AP in slot zero. Planned candidates are suggestions until
// the user confirms the list and the native bridge verifies each connection.
function compare() {
  const c = cur();
  if (!c && !queue) return gate();
  const title = `<div class="titleline"><h2>${t("接入点对比", "AP comparison", "AP の比較")}</h2><p class="muted state">${t("分步实测 · 每次核对当前 BSSID，不会自动断网。", "Guided tests verify each BSSID. No automatic disconnections.", "BSSID を確認しながら順番に測定します。自動で切断しません。")}</p></div>`;
  if (!queue) {
    display = filtered();
    const planned = plan(c, display, p, isFav);
    const pool = [c, ...display.filter((a) => !sameAP(a, c))];
    display = pool;
    return (
      title +
      `<div class="card"><div class="between"><h3>${t("本轮候选", "Candidates", "今回の候補")}</h3>${btn("page-settings", p.aps + " AP × " + p.n + " " + t("次", "tests", "回"), "soft small")}</div><div class="subtitle state">${t("已按频段、信道、信号和收藏预选。可手动勾选最多 20 台。", "Preselected by band, channel, signal and favorites. Choose up to 20.", "周波数帯・チャネル・信号・お気に入りで候補を選定。手動で最大 20 台まで選べます。")}</div>${filters()}<div>${pool.map((a, i) => `<label class="row qrow"><input class="pick" type="checkbox" value="${i}" ${planned.some((b) => sameAP(a, b)) ? "checked" : ""} ${i ? "" : "disabled"}><div class="grow"><b class="small">${esc(mark(a).alias || a.ssid)}</b><br><span class="mono">${esc(a.id)}</span></div><div class="small">${a.band} GHz · CH ${a.ch}<br><small>${i ? a.rssi + " dBm" : t("当前基准", "Baseline", "基準")}</small></div></label>`).join("")}</div></div><div class="stickyActions"><div class="actions">${btn("newQueue", t("开始分步对比", "Begin comparison", "比較を開始"), "primary")}${btn("scan", t("重新扫描", "Rescan", "再スキャン"))}</div></div>`
    );
  }
  const q = queue,
    entry = q.list[q.index],
    done = q.index >= q.list.length,
    match = entry && sameAP(entry, c),
    best = winner(q.results, q.p.margin);
  let lead = "";
  if (done) {
    let tested = q.results.filter((x) => x).length;
    lead = `<div class="box ${best && tested >= 2 ? "ok" : "amber"}"><b>${tested < 2 ? t("完成的测试不足两台", "Fewer than two APs tested", "測定済みの AP が 2 台未満です") : best ? t("本轮优选", "Best in this round", "今回の最適 AP") : t("没有 AP 达标", "No qualifying AP", "該当なし")}</b>${best && tested >= 2 ? `<div>${esc(best.ap.ssid)} · ${best.ap.band} GHz · CH ${best.ap.ch}</div><div class="mono">${esc(best.ap.id)}</div>${btn("winner", t("查看优选 AP", "Best AP details", "詳細を表示"), "text")}` : ""}<div>${t("实际连接", "Connected", "実際の接続")}　${esc((c && c.id) || "—")}</div></div>`;
  } else if (job) lead = measureCard(job.ap);
  else
    lead = `<div class="card"><div class="between"><h3>${t("下一台", "Next AP", "次の AP")}　${q.index + 1} / ${q.list.length}</h3><span class="pill ${match ? "current" : "badge fail"}">${match ? t("已连到目标", "Verified", "接続確認済み") : t("等待连接", "Waiting", "接続待ち")}</span></div><div class="spaced"><b>${esc(entry.ssid)} · ${entry.band} GHz · CH ${entry.ch}</b><div class="mono">${esc(entry.id)}</div></div><div class="box spaced">${t("实际连接", "Actual AP", "実際の AP")}　${esc((c && c.ssid) || "—")}<div class="mono">${esc((c && c.id) || "—")}</div></div><div class="actions">${match ? btn("stepTest", t("测这一台", "Test this AP", "この AP を測定"), "primary") : btn("wifi", t("去系统连接", "Wi-Fi settings", "Wi-Fi 設定"), "primary") + btn("stepDetails", t("目标详情", "Target details", "目標の詳細"))}${q.index ? btn("skip", t("跳过", "Skip", "スキップ")) : ""}</div>${!match && c && q.index && scoped(q.list[0].ssid, c) && !q.results.some((x) => x && sameAP(x.ap, c)) ? btn("actual", t("改测现在连上的 AP", "Test actual AP instead", "現在の AP に変更して測定"), "text full small") : ""}</div>`;
  return (
    title +
    lead +
    `<div class="card queue"><h3>${t("本轮进度", "Progress", "進行状況")} · ${q.results.filter((x) => x).length}/${q.list.length}</h3>${q.list
      .map((a, i) => {
        let r = q.results[i];
        return `<div class="row qrow ${i === q.index ? "now" : ""}"><span class="num">${i + 1}</span><div class="grow"><b class="small">${esc(a.ssid)}</b><br><span class="mono">${esc(a.id)}</span>${r && r.excluded.length ? `<div class="small warning">${reason(r)}</div>` : ""}</div><div class="small">${r ? `P95 ${fmt(r.tcp.p95)} ms<br>${loss(r.tcp)}` : i < q.index ? t("已跳过", "Skipped", "スキップ") : a.band + " GHz"}</div></div>`;
      })
      .join(
        "",
      )}</div>${job ? "" : `<div class="actions">${btn("endQueue", done ? t("完成", "Done", "完了") : t("结束本轮", "End round", "今回の比較を終了"))}${done ? btn("share", t("导出结果", "Export", "結果を出力"), "primary") : ""}</div>`}`
  );
}
function settings() {
  const input = (key, txt, desc, lo, hi) =>
    `<label><span>${txt}<small>${desc}</small></span><input type="number" id="s-${key}" min="${lo}" max="${hi}" required step="1" value="${p[key]}"></label>`;
  const check = (key, txt, detail) =>
    `<label><span>${txt}<small>${detail}</small></span><input type="checkbox" id="s-${key}" ${p[key] ? "checked" : ""}></label>`;
  return `<div class="titleline"><h2>${labels.settings()}</h2><p class="muted state">${t("偏好仅保存在这台设备上。", "Preferences stay on this device.", "設定はこの端末にのみ保存されます。")}</p></div><div class="settingsgrid stack form"><div class="card"><h3>${t("测试方案", "Test plan", "測定プラン")}</h3><label>${t("界面语言", "Language", "表示言語")}<select id="s-lang">${[
    ["zh", "简体中文"],
    ["en", "English"],
    ["ja", "日本語"],
  ]
    .map((a) => `<option value="${a[0]}" ${a[0] === p.lang ? "selected" : ""}>${a[1]}</option>`)
    .join("")}</select></label><div class="presets">${[
    [5, 10, t("快速初筛", "Quick", "簡易")],
    [3, 20, t("日常对比", "Everyday", "標準")],
    [3, 60, t("长时排查", "Extended", "長時間")],
  ]
    .map((x) => btn("preset-" + x[0] + "-" + x[1], x[2] + `<b>${x[0]} × ${x[1]}</b>`, "soft"))
    .join("")}</div>
 ${input("aps", t("预选台数", "APs to preselect", "候補台数"), t("2–20 台，含当前 AP", "2–20, including the current AP", "現在の AP を含め 2～20 台"), 2, 20)}${input("n", t("每台采样次数", "Samples per AP", "測定回数"), t("3–180 次，每次约一秒", "3–180, about one per second", "3～180 回、約 1 秒間隔"), 3, 180)}${input("wait", t("候选测量前等待", "Settle time", "測定前の待ち時間"), "0–15000 ms", 0, 15000)}<div class="box blue spaced" id="estimate"></div></div>
 <div class="card"><h3>${t("剔除阈值", "Exclusion rules", "除外条件")}</h3>${input("min", t("预选最低信号", "Minimum signal", "最低信号強度"), "−100 … −30 dBm", -100, -30)}${input("fail", t("公网失败率", "TCP failures", "TCP 失敗率"), t("1–100%，达到即剔除", "1–100%, excluded at or above", "1～100%、この値以上で除外"), 1, 100)}${input("p95", t("P95 上限", "P95 limit", "P95 上限"), t("0 关闭，最高 1500 ms", "0 disables, max 1500 ms", "0 で無効、最大 1500 ms"), 0, 1500)}${input("peak", t("单次峰值上限", "Peak limit", "最大値の上限"), t("0 关闭，最高 1500 ms", "0 disables, max 1500 ms", "0 で無効、最大 1500 ms"), 0, 1500)}${check("early", t("提前结束不合格候选", "End ineligible tests early", "不合格の候補を早期終了"), t("失败或峰值确定超限时结束，保留已测样本。", "Stop a candidate only when a peak or failures rule it out. Keep all samples.", "失敗回数または最大値で除外確定後に終了。測定値は保持します。"))}</div>
 <div class="card"><h3>${t("对比与显示", "Comparison & display", "比較と表示")}</h3>${input("margin", t("优先保留当前 AP 的点差", "Keep baseline within", "元の AP を優先する点差"), t("0–500 分，仅影响推荐。", "0–500 points, recommendations only.", "0～500 点、推奨のみに適用。"), 0, 500)}${check("remember", t("记住筛选条件", "Remember filters", "絞り込みを記憶"), t("下次打开沿用上次的频段和收藏筛选。", "Remember band and favorites on restart.", "周波数帯とお気に入りを記憶。"))}<div class="inlineHints spaced">${t("阈值仅影响评分，尖峰和失败均保留。安卓的对比需要你确认切换，测完会显示推荐，不会擅自重连。", "Rules affect ranking. Spikes and failures remain in history. Android comparisons use guided switching and never reconnect automatically.", "基準は順位に反映されます。急上昇や失敗も記録します。Android では手動で切り替え、終了後は推奨だけを表示します。")}</div></div></div><div class="stickyActions"><div class="actions">${btn("reset", t("恢复默认", "Defaults", "初期値"))}${btn("save", t("保存设置", "Save settings", "設定を保存"), "primary")}</div></div>`;
}
function estimate() {
  if (!$("estimate")) return;
  const read = (k) => Number($("s-" + k).value),
    a = read("aps"),
    s = Math.round(a * read("n") + ((a - 1) * read("wait")) / 1000);
  $("estimate").textContent = document.querySelector(".form input:invalid")
    ? "—"
    : t(
        `预计 ${s} 秒，另加人工切换和认证时间。`,
        `About ${s} sec, plus switching and login.`,
        `目安は ${s} 秒です。切り替えと認証の時間は別です。`,
      );
}
function historyPage() {
  const h = historyRows.filter((r) => !cur() || scoped(cur().ssid, r.ap));
  return `<div class="titleline"><h2>${t("测试记录", "Test history", "測定履歴")} <span class="badge">${h.length}</span></h2><p class="muted state">${cur() ? t("当前 Wi-Fi 和相关 MIND 网络", "Current Wi-Fi and related MIND networks", "現在の Wi-Fi と関連する MIND") : t("本机全部记录", "All local tests", "この端末の全履歴")}</p></div><div class="historygrid">${h.map((r) => `<section class="card history"><div class="between wrap"><h3>${esc(mark(r.ap).alias || r.ap.ssid)}</h3><span class="badge">${r.ap.band} GHz · CH ${r.ap.ch}</span></div><div class="mono muted state">${esc(r.ap.id)}</div>${rowStats(r)}${sparks(r.points)}${resultInfo(r)}</section>`).join("") || '<div class="card empty">' + t("还没有测试记录。", "No measurements yet.", "測定履歴はありません。") + "</div>"}</div>${h.length ? `<div class="actions">${btn("share", t("导出与复制", "Export or copy", "出力とコピー"))}${btn("clearAsk", t("清除所示记录", "Clear shown tests", "表示中の履歴を削除"), "danger")}</div>` : ""}`;
}
// Leave the draft form intact across unsolicited Android state updates.
function render() {
  if (page === "settings" && $("s-lang")) return;
  $("app").innerHTML =
    page === "settings"
      ? settings()
      : page === "compare"
        ? compare()
        : page === "history"
          ? historyPage()
          : nearby();
  if (page === "settings") estimate();
}
// Freeze settings at the start of a comparison. Early exit is restricted to
// challengers so the baseline always gets a full measurement.
function start(step) {
  let a = cur();
  if (!a || job) return;
  if (step && !sameAP(queue.list[queue.index], a)) {
    msg(t("连接已变化，请核对。", "Connection changed. Check again.", "接続が変わりました。"));
    return;
  }
  let opt = { ...(step ? queue.p : p) },
    candidate = !!(step && queue.index > 0);
  job = { points: [], ap: { ...a }, p: opt, step };
  closeSheet();
  render();
  window.scrollTo(0, 0);
  Device.runTest(
    JSON.stringify({
      ...a,
      n: opt.n,
      wait: candidate ? opt.wait : 0,
      early: candidate && opt.early,
      fail: opt.fail,
      peak: opt.peak,
    }),
  );
}
// Only completed and conclusively excluded runs advance the queue. A roam,
// cancellation or permission error leaves the current slot available for retry.
function finish(code) {
  if (!job) return;
  let last = job;
  job = null;
  if (["done", "early"].includes(code) && last.points.length) {
    let r = {
      time: Date.now(),
      ap: last.ap,
      points: last.points,
      ...assess(last.points, last.p),
      rules: last.p,
      early: code === "early",
    };
    historyRows.unshift(r);
    historyRows.length = Math.min(100, historyRows.length);
    if (last.step && queue) {
      queue.results[queue.index] = r;
      queue.list[queue.index] = r.ap;
      queue.index++;
    }
    save();
    msg(
      t("测量已保存", "Measurement saved", "測定を保存しました") +
        (r.excluded.length ? " · " + reason(r) : ""),
    );
  } else
    msg(
      {
        moved: t(
          "AP 或信道变了，这次数据未计入。",
          "AP or channel changed. Test discarded.",
          "AP またはチャネル変更のため記録しませんでした。",
        ),
        network: t(
          "未找到可明确使用的 Wi-Fi 网络，请检查连接和认证。",
          "No usable Wi-Fi route. Check Wi-Fi and sign-in.",
          "利用可能な Wi-Fi を確認できません。認証をご確認ください。",
        ),
        stop: t(
          "已停止，未完成的数据未计入。",
          "Stopped. Incomplete data discarded.",
          "中止しました。未完了のデータは保存しません。",
        ),
      }[code] ||
        t(
          "测量失败，请检查权限和 Wi-Fi。",
          "Test failed. Check permissions and Wi-Fi.",
          "測定に失敗しました。権限と Wi-Fi を確認してください。",
        ),
    );
  render();
}
function notice(k) {
  return (
    {
      fresh: t("已更新扫描结果。", "Scan results updated.", "スキャンを更新しました。"),
      scanning: t(
        "已请求扫描，等待 Android 更新。",
        "Scan requested. Waiting for Android.",
        "スキャン結果を待っています。",
      ),
      cached: t(
        "系统未刷新，显示缓存。请稍后再扫。",
        "Using cached results. Try again later.",
        "キャッシュを表示中です。しばらくしてから再試行してください。",
      ),
      blocked: t(
        "系统限制了本次操作，请检查权限。",
        "Action restricted. Check permissions.",
        "操作が制限されています。権限をご確認ください。",
      ),
      removeFirst: t(
        "请先移除上次提交的建议。",
        "Remove your previous suggestion first.",
        "先に前の接続提案を削除してください。",
      ),
      submitted: t(
        "已提交建议。请查看系统通知并核对实际 BSSID。",
        "Suggestion sent. Check notifications and the actual BSSID.",
        "提案を送信しました。通知と実際の BSSID を確認してください。",
      ),
      declined: t(
        "系统未接受建议，请检查 Wi-Fi 控制权限。",
        "Android declined the request. Check Wi-Fi control access.",
        "Android が拒否しました。Wi-Fi 制御の権限を確認してください。",
      ),
      badKey: t(
        "建议未提交，请核对密钥格式与安全类型。",
        "Check the key format and network type.",
        "共有キーの形式とセキュリティを確認してください。",
      ),
      unavailable: t(
        "目标已过期或不支持建议，请重新扫描。",
        "Target expired or unsupported. Rescan.",
        "情報が古いか提案非対応です。再スキャンしてください。",
      ),
      removed: t(
        "已移除本应用提交的建议。",
        "Suggestion removed.",
        "このアプリの提案を削除しました。",
      ),
      exported: t("报告已保存。", "Report saved.", "保存しました。"),
      exportFail: t(
        "保存失败，请换个位置。",
        "Could not save. Try a different folder.",
        "別の保存先を選んでください。",
      ),
      copied: t("已复制。", "Copied.", "コピーしました。"),
    }[k] || ""
  );
}
// Single entry point for native events. Avoid replacing the visible checklist
// during a passive refresh while the user is choosing candidates.
window.receive = (kind, v) => {
  if (kind === "point" && job) {
    job.points.push(v);
    render();
    return;
  }
  if (kind === "end") {
    finish(v.reason);
    return;
  }
  if (kind === "notice") {
    msg(notice(v.code) + (v.detail != null ? " · " + v.detail : ""));
    return;
  }
  if (kind !== "state") return;
  const old = cur();
  state = v;
  readyOnce = true;
  if (v.event && notice(v.event)) {
    scanNote = notice(v.event);
    noticeAt = Date.now();
    msg(scanNote);
  }
  if (job) return;
  if (
    page === "compare" &&
    !queue &&
    $("app").querySelector(".pick") &&
    sameAP(old, cur()) &&
    !v.event
  )
    return;
  if (page === "settings" || (page === "history" && sameAP(old, cur()))) return;
  if (page === "near" && old && cur() && !sameAP(old, cur()) && !p.remember) {
    band = "";
    fav = false;
  }
  render();
};
// Scope exports to the current network or the saved comparison. Report fields
// can contain identifying information, including BSSIDs and user labels.
function report() {
  let ssid = (cur() && cur().ssid) || (queue && queue.list[0].ssid);
  const include = queue && scoped(ssid, queue.list[0]);
  let rows = historyRows.filter((r) => scoped(ssid, r.ap)).slice(0, 50);
  return {
    schema: "wifi-compass/android/1",
    generated: new Date().toISOString(),
    network: cur() || null,
    accessPoints: (state.aps || []).map((a) => ({ ...a, ...mark(a) })),
    measurements: rows,
    settings: p,
    comparison: include
      ? {
          list: queue.list,
          results: queue.results.map((r) => (r && r.time) || null),
          suggested:
            queue.results.filter(Boolean).length >= 2
              ? (winner(queue.results, queue.p.margin) || {}).ap || null
              : null,
        }
      : null,
    probe: {
      tcp: "1.1.1.1:443",
      dns: "adapter IPv4 DNS, example.com",
      units: "ms",
      timeoutMs: 1500,
      failureValue: -1,
      notes: "Wi-Fi TCP and DNS measurements. Not Parsec telemetry.",
    },
  };
}
function share() {
  if (!cur() && !queue) {
    msg(
      t(
        "请先连接 Wi-Fi，再导出该网络的记录。",
        "Connect to Wi-Fi before exporting its history.",
        "Wi-Fi に接続してから履歴を出力してください。",
      ),
    );
    return;
  }
  show(
    t("诊断与协作", "Diagnostics", "診断と共有"),
    `<p>${t("包含当前网络名、BSSID、备注和最近 50 次关联测试。仅保存到你选择的位置，分享前请检查。", "Includes network names, BSSIDs, notes and up to 50 recent related tests. Review before sharing.", "ネットワーク名、BSSID、メモ、直近 50 件の関連測定を含みます。共有前に確認してください。")}</p><div class="actions">${btn("copy", t("复制摘要", "Copy summary", "要約をコピー"))}${btn("export", t("导出 JSON", "Export JSON", "JSON 出力"), "primary")}</div>`,
  );
}
function help() {
  show(
    t("换教室时怎么用", "Classroom guide", "教室での使い方"),
    `<p>${t("① 在系统 Wi-Fi 里登录校园网。授予精确位置和附近设备权限，开启定位。扫描受 Android 限频，旧结果会标记。", "1. Sign in through Wi-Fi settings. Grant precise location and nearby device permissions. Enable location. Android may throttle scans.", "① Wi-Fi 設定で学内認証を済ませ、正確な位置情報と付近のデバイスを許可します。Android はスキャン頻度を制限します。")}</p><p>${t("② 先测当前 AP，再到「对比」选候选。系统连接后回来核对，连不上可以跳过。切换可能中断 Parsec。应用退到后台会停止测量。", "2. Test the current AP and select others in Compare. Switch in settings, return and verify. Skip unreachable APs. Switching may interrupt Parsec. Leaving the app stops a test.", "② 現在の AP を測定して比較する候補を選びます。設定で切り替えて戻り、接続先を確認します。接続できない場合はスキップできます。切り替えると Parsec が中断する場合があります。バックグラウンドでは測定を停止します。")}</p><p>${t("③ 先看失败率、P95 和峰值。每秒并行测试一次公网 TCP 和网卡 DNS，超时约 1.5 秒。P95 只统计成功响应。这里的值不能直接当成 Parsec 延迟。", "3. Check failures, P95 and peaks. TCP and Wi-Fi DNS run in parallel about once a second, with a 1.5 s timeout. P95 uses successful replies. These values differ from Parsec latency.", "③ 失敗率、P95、最大値を確認します。約 1 秒に 1 回 TCP と DNS を並列測定し、約 1.5 秒でタイムアウトします。P95 は成功時のみ集計し、Parsec の遅延とは異なります。")}</p><div class="box">1.1.1.1:443 · TCP<br>example.com · DNS<br>Wi-Fi Compass 1.1.0 · Android</div>${campus()}`,
  );
}
function confirmBox(title, detail, yes, key) {
  show(
    title,
    `<p>${detail}</p><div class="actions">${btn("close", t("取消", "Cancel", "キャンセル"))}${btn(key, yes, "primary")}</div>`,
  );
}
function toggle(a) {
  const m = mark(a);
  marks[idOf(a)] = { ...m, fav: !m.fav };
  save();
  render();
}
function action(k) {
  let [a, b, d] = k.split("-");
  if (a === "close") {
    closeSheet();
    return;
  }
  if (job) {
    if (k === "stop") {
      Device.stop();
      msg(t("正在停止…", "Stopping…", "停止中…"));
    } else
      msg(
        t(
          "请等待测量完成或先停止。",
          "Wait for the test or stop it first.",
          "測定完了を待つか先に停止してください。",
        ),
      );
    return;
  }
  if (a === "page") {
    if (b !== page) go(b);
    return;
  }
  if (a === "band" || a === "fav") {
    if (a === "band") band = b;
    else fav = !fav;
    save();
    render();
    return;
  }
  if (a === "star") {
    toggle(display[Number(b)]);
    return;
  }
  if (a === "ap") {
    details(display[Number(b)]);
    return;
  }
  if (a === "preset") {
    $("s-aps").value = b;
    $("s-n").value = d;
    estimate();
    return;
  }
  switch (k) {
    case "help":
      help();
      break;
    case "wifi":
    case "ask":
    case "permissions":
    case "scan":
    case "location":
    case "read":
      closeSheet();
      Device.action(k);
      break;
    case "test":
      if (page !== "near") go("near");
      start(false);
      break;
    case "mac":
      Device.copy(dialogAP.id);
      break;
    case "note":
      marks[idOf(dialogAP)] = { ...mark(dialogAP), alias: $("alias").value.trim().slice(0, 32) };
      save();
      closeSheet();
      render();
      break;
    case "target":
    case "targetWifi":
    case "suggest":
      target = { ...dialogAP };
      save();
      closeSheet();
      if (page !== "compare") go("near");
      else render();
      if (k === "targetWifi") Device.action("wifi");
      if (k === "suggest") Device.target(target.ssid, target.id);
      break;
    case "untarget":
      target = null;
      save();
      render();
      break;
    case "removeAsk":
      confirmBox(
        t("移除连接建议？", "Remove suggestion?", "提案を削除しますか？"),
        t(
          "Android 可能断开由该建议建立的连接。已保存的系统 Wi-Fi 不会被删除。",
          "Android may disconnect a network joined via this suggestion. Saved Wi-Fi profiles stay intact.",
          "この提案で接続した Wi-Fi が切断される場合があります。保存済みの設定は残ります。",
        ),
        t("移除", "Remove", "削除"),
        "remove",
      );
      break;
    case "remove":
      closeSheet();
      Device.action("remove");
      break;
    case "newQueue": {
      const list = Array.from(document.querySelectorAll(".pick:checked")).map(
        (x) => display[Number(x.value)],
      );
      if (list.length < 2 || list.length > 20) {
        msg(
          t(
            "请选择 2–20 台，含当前 AP。",
            "Choose 2–20 APs including the current one.",
            "現在の AP を含めて 2～20 台選択してください。",
          ),
        );
        return;
      }
      queue = { list, index: 0, results: [], p: { ...p } };
      save();
      start(true);
      break;
    }
    case "stepTest":
      start(true);
      break;
    case "stepDetails":
      details(queue.list[queue.index]);
      break;
    // If Android picked a later candidate, swap the pending slots before measuring
    // so the result belongs to the observed AP and the original target is retained.
    case "actual": {
      if (!cur() || !scoped(queue.list[0].ssid, cur())) return;
      let j = queue.list.findIndex((x, i) => i > queue.index && sameAP(x, cur()));
      if (j > queue.index) queue.list[j] = queue.list[queue.index];
      queue.list[queue.index] = { ...cur() };
      save();
      start(true);
      break;
    }
    case "skip":
      queue.results[queue.index++] = null;
      save();
      render();
      window.scrollTo(0, 0);
      break;
    case "winner": {
      const r = winner(queue.results, queue.p.margin);
      if (r) details(r.ap);
      break;
    }
    case "endQueue":
      queue = null;
      save();
      go("near");
      break;
    case "save": {
      let next = { ...p };
      for (const input of document.querySelectorAll(".form input,.form select")) {
        let key = input.id.slice(2);
        if (!input.checkValidity()) {
          input.reportValidity();
          input.focus();
          return;
        }
        next[key] =
          input.type === "checkbox"
            ? input.checked
            : input.type === "number"
              ? Number(input.value)
              : input.value;
      }
      p = next;
      if (!p.remember) {
        band = "";
        fav = false;
      }
      save();
      go("near");
      msg(t("设置已保存。", "Settings saved.", "設定を保存しました。"));
      break;
    }
    case "reset":
      confirmBox(
        t("恢复默认设置？", "Restore defaults?", "初期設定に戻しますか？"),
        t(
          "恢复简体中文和默认测试方案，记录和收藏保留。",
          "Restore Chinese and the default plan. Keep favorites and tests.",
          "簡体字中国語と既定の設定に戻します。履歴とお気に入りは残ります。",
        ),
        t("恢复默认", "Restore", "戻す"),
        "resetNow",
      );
      break;
    case "resetNow":
      p = { ...defaults };
      band = "";
      fav = false;
      save();
      go("near");
      break;
    case "clearAsk":
      confirmBox(
        t("删除所示记录？", "Delete shown tests?", "表示中の履歴を削除しますか？"),
        t(
          "相关对比进度也会清除。操作不可撤销，收藏与备注保留。",
          "This clears related comparison progress too. Favorites and notes stay. This cannot be undone.",
          "関連する比較の進行状況も削除します。元に戻せません。お気に入りとメモは残ります。",
        ),
        t("确认删除", "Delete", "削除"),
        "clear",
      );
      break;
    case "clear":
      historyRows = historyRows.filter((r) => cur() && !scoped(cur().ssid, r.ap));
      if (queue && (!cur() || scoped(cur().ssid, queue.list[0]))) queue = null;
      save();
      closeSheet();
      render();
      break;
    case "share":
      share();
      break;
    case "copy": {
      let r = report();
      Device.copy(
        [
          "Wi-Fi Compass · Android",
          r.generated,
          ...(cur() ? [cur().ssid + " · " + cur().id] : []),
          ...r.measurements
            .slice(0, 16)
            .map(
              (x) =>
                `${x.ap.ssid} ${x.ap.id} ${x.ap.band}GHz CH${x.ap.ch} P95 ${fmt(x.tcp.p95)}ms MAX ${fmt(x.tcp.peak)}ms FAIL ${x.tcp.failed}/${x.tcp.sent} ${reason(x)}`,
            ),
        ].join("\n"),
      );
      closeSheet();
      break;
    }
    case "export":
      Device.exportData(JSON.stringify(report(), null, 2));
      closeSheet();
      break;
  }
}
document.addEventListener("click", (e) => {
  if (e.target === $("shade")) {
    closeSheet();
    return;
  }
  const b = e.target.closest("[data-do]");
  if (b) action(b.dataset.do);
});
document.addEventListener("input", (e) => {
  if (page === "settings") estimate();
});
header();
render();
