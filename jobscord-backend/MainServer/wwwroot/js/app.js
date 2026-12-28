// Puzzle 웹 클라이언트. 화면 기준: docs/UI_SPEC.md, docs/prototype/puzzle-ui.html
//  - MainServer: Google/GitHub 로그인(쿠키), 내 정보, 워크스페이스, 초대, 설정, RtcServer용 JWT
//  - RtcServer: SignalR 실시간 채팅(/hubs/chat), 이전 메시지(/api/messages)
//  - 서버가 아직 없는 기능은 가짜 데이터를 넣지 않고 "준비 중"으로 표시한다.
"use strict";

const state = {
  screen: "loading",      // loading | out(로그인 전) | error | app
  me: null,               // { id, login, name, avatarUrl }
  github: { connected: false, username: null },
  settings: null,         // { language, llm, connections: [{ provider, connected }] }
  rtcUrl: "",
  token: null,
  connection: null,
  conn: "wait",           // wait | ok | retry | bad
  users: new Map(),       // id -> UserDto
  workspaces: [],
  archives: [],           // 완료한 워크스페이스 (보기 전용)
  members: new Map(),     // wsId -> UserDto[]
  pm: new Map(),          // wsId -> 내가 PM인지
  invites: new Map(),     // wsId -> 이 화면에서 만든 마지막 초대 링크
  unread: new Map(),      // "ws:<id>" | "dm:<id>" -> 개수
  threads: new Map(),     // "ws:<id>" | "dm:<id>" -> { list, loading, error, missedAfter }
  repos: null,
  view: "workspaces",
  arg: "",
  wsId: null,
  dmId: null,
  wsm: false,
  drw: "",                // "" | ct(연락처) | ai
  ctTab: "list",          // list | dm
  lib: "repos",
  repoFilter: "",
  joinReq: null,          // { id, kind: "join" | "link" }
  newLink: "",
  cards: new Map(),       // wsId -> { client, count } | null(카드 API 없음)
};

const $ = (s, r = document) => r.querySelector(s);
const esc = (s) => String(s ?? "").replace(/[&<>"']/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));
const ic = (n, c = "") => `<svg class="ic ${c}" aria-hidden="true"><use href="#i-${n}"></use></svg>`;
const UUID = /[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}/i;
const timeFmt = new Intl.DateTimeFormat("ko-KR", { hour: "numeric", minute: "2-digit" });
const dayFmt = new Intl.DateTimeFormat("ko-KR", { year: "numeric", month: "long", day: "numeric", weekday: "long" });
const untilFmt = new Intl.DateTimeFormat("ko-KR", { month: "long", day: "numeric", hour: "numeric", minute: "2-digit" });

// ───────── 퍼즐 조각과 공통 부품 ─────────

function piece(e) {
  const K = [
    ["L", [35, 0]], ["C", [35, 0], [40, 0], [38, 5]], ["C", [35, 12], [37, 20], [50, 20]],
    ["C", [63, 20], [65, 12], [62, 5]], ["C", [60, 0], [65, 0], [65, 0]], ["L", [100, 0]],
  ];
  const P = (x, y) => (x + 20).toFixed(1) + "," + (y + 20).toFixed(1);
  const sd = (k, f) => k ? K.map((s) => s[0] + s.slice(1).map((q) => f(q[0], q[1] * k)).join(" ")).join(" ") : "L" + f(100, 0);
  return "M" + P(0, 0) + " " + sd(e[0], (u, v) => P(u, -v)) + " " + sd(e[1], (u, v) => P(100 + v, u)) + " "
    + sd(e[2], (u, v) => P(100 - u, 100 + v)) + " " + sd(e[3], (u, v) => P(-v, 100 - u)) + " Z";
}
const LOGO = piece([-1, 1, 1, -1]);
const logo = (size, fill = "#1F5C4A") => `<svg width="${size}" height="${size}" viewBox="0 0 140 140" aria-hidden="true"><path d="${LOGO}" fill="${fill}"/></svg>`;

const WS_COLORS = ["#1F5C4A", "#3B4F7A", "#B9852B", "#3F7A5A", "#1B2A24", "#68756F"];
function wsColor(id) {
  let hash = 0;
  for (const c of id || "") hash = (hash * 31 + c.charCodeAt(0)) | 0;
  return WS_COLORS[Math.abs(hash) % WS_COLORS.length];
}

// 다른 사람의 이메일은 화면에 보이지 않는다. login이 이메일이면 이름 대신 쓰지 않는다.
const nameOf = (u) => !u ? "알 수 없는 사용자" : u.name || (u.login && !u.login.includes("@") ? u.login : "이름 없음");
const av = (u, c = "") => u?.avatarUrl
  ? `<span class="av ${c}"><img src="${esc(u.avatarUrl)}" alt="" referrerpolicy="no-referrer"></span>`
  : `<span class="av ${c}" aria-hidden="true">${esc([...nameOf(u)][0].toUpperCase())}</span>`;

const badge = (n) => n ? `<span class="badge">${n > 99 ? "99+" : n}</span>` : "";
const head = (t, s = "", act = "") => `<header class="vh"><div class="tt"><h1 tabindex="-1">${esc(t)}</h1>${s ? `<p class="s">${esc(s)}</p>` : ""}</div><div class="act">${act}</div></header>`;
const empty = (t, d, b = "") => `<div class="empty"><h3>${esc(t)}</h3><p>${esc(d)}</p>${b ? `<div class="acts">${b}</div>` : ""}</div>`;
const loading = `<div class="row mut" role="status"><span class="spin"></span>불러오는 중…</div>`;
const field = (id, label, html) => `<label class="fld">${label}${html}<span class="err" id="${id}-e"></span></label>`;

let toastTimer = 0;
function toast(text) {
  const t = $("#toast");
  t.textContent = text;
  t.classList.add("on");
  clearTimeout(toastTimer);
  toastTimer = setTimeout(() => t.classList.remove("on"), 3200);
}

function fail(id, text) {
  const input = $("#" + id), err = $("#" + id + "-e");
  if (err) err.textContent = text;
  if (input) {
    input.setAttribute("aria-invalid", "true");
    input.setAttribute("aria-describedby", id + "-e");
    input.focus();
  }
}

// ───────── 서버 요청 ─────────

const ERROR_TEXT = {
  SOLE_PM: "PM을 맡은 워크스페이스가 있습니다. PM을 넘긴 뒤 탈퇴해 주세요.",
  PM_REQUIRED: "PM은 한 명 이상 있어야 합니다.",
  PM_MAJORITY_VIOLATION: "PM을 바꾸지 못했습니다. 지금은 멤버가 3명 이상이어야 넘길 수 있습니다.",
  DIRECT_JOIN_DISABLED: "초대 링크로 참여해 주세요.",
  KEY_CONFLICT: "요청을 처리하지 못했습니다. 다시 시도해 주세요.",
};
const SERVER_DOWN = "서버에 문제가 생겼습니다. 잠시 뒤 다시 시도해 주세요.";

class ApiError extends Error {
  constructor(status, code, message) {
    super(message);
    this.status = status;
    this.code = code;
  }
}

async function toError(res) {
  let body = null;
  try { body = await res.json(); } catch { /* 본문 없음 */ }
  const text = ERROR_TEXT[body?.error]
    || (res.status < 500 && typeof body?.message === "string" ? body.message : "")
    || { 401: "다시 로그인해 주세요.", 403: "권한이 없습니다.", 404: "찾을 수 없습니다.", 409: "다른 팀원이 먼저 바꿨습니다. 새로고침한 뒤 다시 시도해 주세요." }[res.status]
    || (res.status >= 500 ? SERVER_DOWN : "요청을 처리하지 못했습니다. 다시 시도해 주세요.");
  return new ApiError(res.status, body?.error || "", text);
}

function newKey() {
  if (crypto.randomUUID) return crypto.randomUUID();
  return [...crypto.getRandomValues(new Uint8Array(16))].map((b) => b.toString(16).padStart(2, "0")).join("");
}

// 결과를 모르는 채 끊긴 요청은 같은 번호로 다시 보낸다. 그래야 두 번 처리되지 않는다.
const retryKeys = new Map();

async function api(path, { method = "GET", body } = {}) {
  const headers = {};
  const payload = body === undefined ? undefined : JSON.stringify(body);
  if (payload !== undefined) headers["Content-Type"] = "application/json";
  const id = `${method} ${path} ${payload ?? ""}`;
  if (method !== "GET") {
    if (!retryKeys.has(id)) retryKeys.set(id, newKey());
    headers["Idempotency-Key"] = retryKeys.get(id);
  }
  let res;
  try {
    res = await fetch(path, { method, headers, body: payload, credentials: "same-origin" });
  } catch {
    throw new ApiError(0, "", "서버에 연결하지 못했습니다. 잠시 뒤 다시 시도해 주세요.");
  }
  if (res.status < 500) retryKeys.delete(id);
  if (!res.ok) {
    const err = await toError(res);
    if (res.status === 401 && state.screen === "app") sessionExpired();
    throw err;
  }
  return res.status === 204 ? null : res.json();
}

async function rtcToken() {
  if (state.token && new Date(state.token.expiresAt).getTime() - Date.now() > 60_000) return state.token.token;
  state.token = await api("/api/me/rtc-token", { method: "POST" });
  return state.token.token;
}

async function rtcApi(path) {
  const token = await rtcToken();
  let res;
  try {
    res = await fetch(state.rtcUrl + path, { headers: { Authorization: `Bearer ${token}` } });
  } catch {
    throw new ApiError(0, "", "채팅 서버에 연결하지 못했습니다. 잠시 뒤 다시 시도해 주세요.");
  }
  if (!res.ok) throw await toError(res);
  return res.json();
}

// ───────── 시작 ─────────

async function boot() {
  state.screen = "loading";
  render();
  try {
    const me = await api("/api/me");
    state.me = me.user;
    state.github = me.gitHub || { connected: false, username: null };
    state.rtcUrl = (me.rtcServerUrl || "").replace(/\/$/, "");
    await Promise.all([loadUsers(), loadWorkspaces()]);
  } catch (err) {
    // 401일 때만 로그인 화면으로 보낸다. 서버 오류는 이유와 [다시 시도]를 보여 준다.
    state.screen = err.status === 401 ? "out" : "error";
    readHash();
    return render();
  }
  state.wsId = readLastWs();
  state.screen = "app";
  loadSettings();
  route();

  const params = new URLSearchParams(location.search);
  if (params.has("linked") || params.has("error")) {
    if (params.get("linked") === "github") toast("GitHub 계정을 연결했습니다.");
    if (params.get("error") === "github_already_linked") toast("이미 다른 계정에 연결된 GitHub 계정입니다.");
    history.replaceState(null, "", location.pathname + location.hash);
  }
  connectHub();
}

function sessionExpired() {
  state.connection?.stop();
  state.connection = null;
  closeModal();
  state.screen = "out";
  state.view = "loginfail";
  state.arg = "expired";
  render();
}

function readLastWs() {
  let last = null;
  try { last = localStorage.getItem("puzzle.ws"); } catch { /* 저장소를 쓸 수 없음 */ }
  return state.workspaces.some((w) => w.id === last) ? last : state.workspaces[0]?.id ?? null;
}

async function loadUsers() {
  for (const u of await api("/api/users")) state.users.set(u.id, u);
}

async function loadWorkspaces() {
  const [mine, done] = await Promise.all([api("/api/workspaces"), api("/api/me/archives")]);
  state.workspaces = mine;
  state.archives = done.map((w) => ({ id: w.workspace_id, name: w.name, category: w.category, done: true }));
}

async function loadSettings() {
  try {
    state.settings = await api("/api/me/settings");
    document.documentElement.lang = state.settings.language;
  } catch { return; }
  renderTop();
  if (state.view === "settings") renderView();
}

const currentWs = () => state.workspaces.find((w) => w.id === state.wsId) || state.archives.find((w) => w.id === state.wsId) || null;
const isPm = () => state.pm.get(state.wsId) === true && !currentWs()?.done;
const others = () => [...state.users.values()].filter((u) => u.id !== state.me?.id);

// 내가 PM인지 알려 주는 API가 따로 없어서 PM만 읽을 수 있는 AI 설정으로 확인한다.
async function checkPm(wsId) {
  try {
    await api(`/api/workspaces/${wsId}/ai-config`);
    state.pm.set(wsId, true);
  } catch (err) {
    if (err.status !== 403) throw err;
    state.pm.set(wsId, false);
  }
  return state.pm.get(wsId);
}

async function loadWsInfo(wsId) {
  const ws = currentWs();
  if (!ws) return;
  const [members] = await Promise.allSettled([
    api(`/api/workspaces/${wsId}/members`),
    ws.done ? Promise.resolve(state.pm.set(wsId, false)) : checkPm(wsId),
  ]);
  if (members.status === "fulfilled") {
    state.members.set(wsId, members.value);
    members.value.forEach((m) => state.users.set(m.id, m));
  } else if (!state.members.has(wsId)) {
    state.members.set(wsId, null); // 불러오기 실패
  }
  if (state.wsId !== wsId || state.screen !== "app") return;
  loadCards(wsId);
  renderTop();
  if (state.view === "manage" || state.view === "settings") renderView();
  if (state.view === "chat") renderMsgs("ws:" + wsId);
}

// ───────── 실시간 연결 ─────────

const connected = () => typeof signalR !== "undefined" && state.connection?.state === signalR.HubConnectionState.Connected;

function setConn(s) {
  state.conn = s;
  const note = $("#conn");
  if (note) note.innerHTML = connNote();
  const dm = $("#dm-conn");
  if (dm) dm.innerHTML = connNote();
}

const connNote = () => ({
  retry: `<div class="note w">${ic("al", "s")}<span class="t">연결이 끊겼습니다. 다시 연결하고 있습니다. 지금은 메시지를 보낼 수 없습니다.</span></div>`,
  bad: `<div class="note w">${ic("al", "s")}<span class="t">채팅 서버에 연결하지 못했습니다. 지금은 메시지를 보낼 수 없습니다.</span><button class="btn ln sm" data-a="recon">다시 연결</button></div>`,
}[state.conn] || "");

async function connectHub() {
  if (!state.rtcUrl || typeof signalR === "undefined") return setConn("bad");
  if (!state.connection) {
    const c = new signalR.HubConnectionBuilder()
      .withUrl(`${state.rtcUrl}/hubs/chat`, { accessTokenFactory: rtcToken })
      .withAutomaticReconnect()
      .build();
    c.on("ReceiveWorkspaceMessage", (m) => onMessage("ws:" + m.workspaceId, m));
    c.on("ReceiveDirectMessage", (m) => onMessage("dm:" + (m.senderId === state.me?.id ? m.receiverId : m.senderId), m));
    c.onreconnecting(() => setConn("retry"));
    c.onreconnected(() => onConnected(true));
    c.onclose(() => { if (state.connection === c) setConn("bad"); });
    state.connection = c;
  }
  const again = state.conn === "bad";
  setConn("wait");
  try {
    await state.connection.start();
    await onConnected(again);
  } catch (err) {
    console.error(err);
    if (state.screen === "app") setConn("bad");
  }
}

async function onConnected(again) {
  setConn("ok");
  await Promise.all(state.workspaces.map((w) => joinRoom(w.id)));
  if (!again) return;
  // 끊긴 동안 놓친 메시지를 불러온다. 지금 보고 있지 않은 대화는 다음에 열 때 새로 읽는다.
  const open = openThreads();
  for (const key of [...state.threads.keys()]) if (!open.includes(key)) state.threads.delete(key);
  await Promise.all(open.map((key) => loadThread(key, true)));
}

async function joinRoom(id) {
  if (!connected()) return;
  try { await state.connection.invoke("JoinWorkspace", id); } catch (err) { console.error("채팅방 입장 실패", err); }
}

// ───────── 대화 ─────────

function openThreads() {
  const keys = [];
  if (state.screen !== "app") return keys;
  if (state.view === "chat" && state.wsId) keys.push("ws:" + state.wsId);
  if (state.drw === "ct" && state.ctTab === "dm" && state.dmId) keys.push("dm:" + state.dmId);
  return keys;
}

function mergeMessages(a, b) {
  const map = new Map([...a, ...b].map((m) => [m.id, m]));
  return [...map.values()].sort((x, y) => x.id - y.id);
}

async function loadThread(key, missed = false) {
  const old = state.threads.get(key);
  const t = old || { list: [], loading: true, error: "", missedAfter: null };
  t.loading = true;
  t.error = "";
  state.threads.set(key, t);
  renderMsgs(key);
  const [kind, id] = [key.slice(0, 2), key.slice(3)];
  const last = t.list.at(-1)?.id;
  try {
    const list = await rtcApi(kind === "ws" ? `/api/messages/workspace/${id}?limit=100` : `/api/messages/dm/${id}?limit=100`);
    if (missed && last !== undefined && list.some((m) => m.id > last && m.senderId !== state.me.id)) t.missedAfter = last;
    t.list = mergeMessages(t.list, list);
    if (t.list.some((m) => !state.users.has(m.senderId))) await loadUsers().catch(() => {});
  } catch (err) {
    t.error = err.message;
  }
  t.loading = false;
  renderMsgs(key, !missed);
}

async function onMessage(key, msg) {
  const t = state.threads.get(key);
  if (t) t.list = mergeMessages(t.list, [msg]);
  if (!state.users.has(msg.senderId)) await loadUsers().catch(() => {});
  const mine = msg.senderId === state.me?.id;
  if (openThreads().includes(key)) {
    renderMsgs(key, mine);
    if (!mine) $("#live").textContent = `${nameOf(state.users.get(msg.senderId))}: ${msg.content}`;
  } else if (!mine) {
    state.unread.set(key, (state.unread.get(key) || 0) + 1);
    renderTop();
    if (state.drw === "ct" && !(state.ctTab === "dm" && state.dmId)) renderDrawer();
  }
}

function renderMsgs(key, toEnd = false) {
  const box = $(key.startsWith("ws:") ? "#msgs" : "#dm-msgs");
  if (!box || box.dataset.key !== key) return;
  const t = state.threads.get(key);
  if (!t) return;
  const nearEnd = box.scrollHeight - box.scrollTop - box.clientHeight < 80;
  const top = box.scrollTop;
  const retry = `<button class="btn ln sm" data-a="reload" data-v="${esc(key)}">다시 시도</button>`;

  if (!t.list.length) {
    box.innerHTML = t.loading ? loading
      : t.error ? empty("대화를 불러오지 못했습니다.", t.error, retry)
        : empty("아직 대화가 없습니다.", currentWs()?.done && key.startsWith("ws:") ? "남아 있는 대화 기록이 없습니다." : "첫 메시지를 보내 보세요.");
    return;
  }
  let prev = null;
  box.innerHTML = (t.error ? `<div class="note w">${ic("al", "s")}<span class="t">새 메시지를 불러오지 못했습니다.</span>${retry}</div>` : "") + t.list.map((m) => {
    const at = new Date(m.createdAt), user = state.users.get(m.senderId), me = m.senderId === state.me.id;
    let out = "";
    if (!prev || prev.at.toDateString() !== at.toDateString()) {
      out += `<div class="day">${dayFmt.format(at)}</div>`;
      prev = null;
    }
    if (prev && prev.m.id === t.missedAfter) {
      out += `<div class="day missed">연결이 끊긴 동안 온 메시지</div>`;
      prev = null;
    }
    const cont = prev && prev.m.senderId === m.senderId && at - prev.at < 5 * 60_000;
    prev = { m, at };
    const canDm = !me && user && key.startsWith("ws:");
    return out + `<div class="msg ${cont ? "cont" : ""}">${av(user)}<div style="flex:1">${cont ? "" : `<button type="button" class="who" ${canDm ? `data-a="dm" data-v="${esc(m.senderId)}" title="1:1 메시지 보내기"` : "disabled"}>${esc(nameOf(user))}${me ? " (나)" : ""}</button><time>${timeFmt.format(at)}</time>`}<p>${esc(m.content)}</p></div></div>`;
  }).join("");
  box.scrollTop = toEnd || nearEnd ? box.scrollHeight : top;
}

async function sendMessage(inputId, method, target) {
  const input = $("#" + inputId), text = input.value.trim();
  if (!text || !target) return;
  if (!connected()) return toast("연결이 끊겨 보낼 수 없습니다. 다시 연결된 뒤 보내 주세요.");
  input.value = "";
  try {
    await state.connection.invoke(method, target, text);
  } catch (err) {
    console.error(err);
    const now = $("#" + inputId);
    if (now && !now.value) now.value = text;
    toast("메시지를 보내지 못했습니다. 다시 보내 주세요.");
  }
}

function openDm(id) {
  state.drw = "ct";
  state.ctTab = "dm";
  state.dmId = id || null;
  if (id) state.unread.delete("dm:" + id);
  renderTop();
  renderDrawer();
  if (id) {
    loadThread("dm:" + id);
    $("#dm-input")?.focus();
  }
}

// ───────── 틀: 상단 메뉴, 오른쪽 창 ─────────

const NAV = [
  ["chat", "팀 대화", "Chat"], ["meetings", "회의", "Meetings"], ["calendar", "일정표", "Calendar"],
  ["goals", "목표", "Goals"], ["library", "자료실", "Library"], ["portfolio", "포트폴리오", "Portfolio"],
  ["settings", "설정", "Settings"],
];

const googleOn = () => !!state.settings?.connections.find((c) => c.provider === "google")?.connected;
// 계정은 연결돼 있는데 저장된 권한이 없으면 다시 연결해야 한다.
const githubState = () => !state.github.connected ? "none"
  : state.settings && !state.settings.connections.find((c) => c.provider === "github")?.connected ? "again" : "ok";

function topHtml() {
  const ws = currentWs(), cur = state.view === "manage" ? "settings" : state.view, en = state.settings?.language === "en";
  let dm = 0, team = 0;
  for (const [k, n] of state.unread) k.startsWith("dm:") ? dm += n : team += n;
  const acct = (n, s) => `<a class="acct" href="#settings" title="${n}: ${s[1]}"><span class="dot ${s[0]}"></span>${n}<span class="sr">: ${s[1]}</span></a>`;
  const menu = !state.wsm ? "" : `<div class="wsm">
    ${state.workspaces.map((w) => `<button data-a="ws" data-v="${w.id}" ${w.id === state.wsId ? 'aria-current="true"' : ""}>${logo(18, wsColor(w.id))}<span>${esc(w.name)}</span>${badge(state.unread.get("ws:" + w.id))}</button>`).join("")}
    <div class="sep"></div>
    ${isPm() ? `<button data-a="invite">${ic("users", "s")}<span>팀원 초대</span></button>` : ""}
    ${ws ? `<button data-a="go" data-v="manage">${ic("edit", "s")}<span>워크스페이스 관리</span></button>` : ""}
    <button data-a="go" data-v="wsnew">${ic("plus", "s")}<span>새로 만들기</span></button>
  </div>`;
  return `<a class="brand" href="#workspaces" aria-label="Puzzle, 워크스페이스 선택으로">${logo(26)}<span>Puzzle</span></a>
    <div class="wsx"><button class="wsb" data-a="wsm" aria-expanded="${state.wsm}">${logo(18, ws ? wsColor(ws.id) : "#68756F")}<b>${esc(ws?.name || "워크스페이스 없음")}</b>${ic("chevD", "s")}</button>${menu}</div>
    <nav class="nav" aria-label="기본 메뉴">${NAV.map(([k, ko, e]) => `<a href="#${k}" ${cur === k ? 'aria-current="page"' : ""}>${en ? e : ko}${k === "chat" ? badge(team) : ""}</a>`).join("")}</nav>
    <div class="rt">
      ${acct("Google", googleOn() ? ["g", "캘린더 연결됨"] : ["", "캘린더 연결은 준비 중"])}
      ${acct("GitHub", { ok: ["g", "연결됨"], again: ["y", "다시 연결 필요"], none: ["", "연결 안 됨"] }[githubState()])}
      <button class="btn ln sm ctb" data-a="drw" data-v="ct" aria-expanded="${state.drw === "ct"}" aria-label="연락처${dm ? `, 새 메시지 ${dm}개` : ""}">${ic("users", "s")}<span>연락처</span>${badge(dm)}</button>
      <a class="me" href="#settings" aria-label="내 정보, ${esc(nameOf(state.me))}">${av(state.me, "s")}<span>${esc(nameOf(state.me))}</span></a>
    </div>`;
}

function contactsHtml() {
  const list = others(), dm = state.ctTab === "dm" && state.users.get(state.dmId);
  let dmN = 0;
  for (const [k, n] of state.unread) if (k.startsWith("dm:")) dmN += n;
  const none = `<div class="drb">${empty("아직 연락할 사람이 없습니다.", "같은 워크스페이스에 들어온 팀원이 여기에 표시됩니다.")}</div>`;
  const body = dm ? `<div class="dmhd"><button class="btn tx" data-a="dm" data-v="">${ic("l", "s")}대화 목록</button><b>${esc(nameOf(dm))}</b></div>
      <div id="dm-conn">${connNote()}</div>
      <div class="msgs" id="dm-msgs" data-key="dm:${dm.id}" tabindex="0" aria-label="${esc(nameOf(dm))}와 나눈 대화">${loading}</div>
      <form class="cbar drf" data-f="dm"><label class="sr" for="dm-input">메시지</label><input class="inp" id="dm-input" maxlength="2000" placeholder="메시지 입력…" autocomplete="off"><button class="send" aria-label="메시지 보내기">${ic("send")}</button></form>`
    : !list.length ? none
      : state.ctTab === "dm" ? `<div class="drb">${list.map((u) => `<button class="wsrow" data-a="dm" data-v="${u.id}">${av(u)}<span class="t2"><b>${esc(nameOf(u))}</b></span>${badge(state.unread.get("dm:" + u.id))}</button>`).join("")}</div>`
        : `<div class="drb">${list.map((u) => `<div class="li">${av(u)}<span class="t2"><b>${esc(nameOf(u))}</b><span>같은 워크스페이스</span></span><button class="btn ln sm" data-a="dm" data-v="${u.id}" aria-label="${esc(nameOf(u))}에게 메시지 보내기">메시지</button></div>`).join("")}</div>`;
  return `<header class="drh"><h2 id="dh" tabindex="-1">연락처</h2><button class="ib s" data-a="drw" data-v="" aria-label="연락처 닫기">${ic("x")}</button></header>
    <div class="tabs" role="tablist">${[["list", "연락처", 0], ["dm", "1:1 메시지", dmN]].map(([k, t, n]) => `<button role="tab" data-a="cttab" data-v="${k}" aria-selected="${state.ctTab === k}">${t} ${badge(n)}</button>`).join("")}</div>${body}`;
}

// ───────── AI 승인 카드 ─────────

let cardPanel = null; // { wsId, view }

const memberNames = (wsId) => (state.members.get(wsId) || []).map((m) => ({ id: m.id, name: nameOf(m) }));

function cardApi(wsId) {
  const at = (id) => `/api/workspaces/${wsId}/ai-cards${id ? "/" + id : ""}`;
  const post = (id, act, body) => api(`${at(id)}/${act}`, { method: "POST", body });
  return {
    list: () => api(at()),
    get: async (id) => { const r = await api(at(id)); return r.card ? { ...r.card, form: r.form, execution_status: r.execution_status } : r; },
    save: (id, v, form) => api(at(id), { method: "PATCH", body: { expected_version: v, form } }),
    approve: (id, v) => post(id, "approve", { expected_version: v }),
    reject: (id, v) => post(id, "reject", { expected_version: v }),
    correct: (id, v) => post(id, "correct", { expected_version: v }),
    retry: (id, v, eventId) => post(id, "retry", { expected_version: v, event_id: eventId }),
  };
}

// 카드 API가 없으면(404) "준비 중"으로 둔다.
async function loadCards(wsId) {
  if (currentWs()?.done || state.cards.has(wsId)) return;
  const client = cardApi(wsId);
  let entry = { client, count: 0 };
  try {
    entry.count = PuzzleCards.countWaiting(await client.list());
  } catch (err) {
    if (err.status === 401) return;
    if (err.status === 404) entry = null;
  }
  if (state.cards.has(wsId)) return;
  state.cards.set(wsId, entry);
  if (state.wsId === wsId) renderDrawer();
}

function aiHtml() {
  const e = state.cards.get(state.wsId);
  const body = e ? '<div id="cards"></div>'
    : currentWs() && !currentWs().done && e === undefined ? loading
      : empty("AI 기능은 준비 중입니다.", "대화에서 일정과 할 일을 찾아 승인 카드로 정리하는 기능을 만들고 있습니다.");
  return `<header class="drh"><span>${logo(20)}</span><h2 id="dh" tabindex="-1">Puzzle AI</h2><button class="ib s" data-a="drw" data-v="" aria-label="AI 창 닫기">${ic("x")}</button></header>
  ${e ? `<h3 class="cardh">승인 대기 <span id="card-n">${e.count}</span></h3>` : ""}<div class="drb">${body}</div>`;
}

function mountCards() {
  const wsId = state.wsId, e = state.cards.get(wsId), box = $("#cards");
  if (!e || !box) return;
  cardPanel = { wsId, view: PuzzleCards.mount(box, {
    client: e.client, members: memberNames(wsId), toast,
    onCount: (n) => {
      e.count = n;
      if ($("#card-n")) $("#card-n").textContent = n;
      renderFab();
    },
  }) };
}

function renderFab() {
  const fab = $("#fab"), on = state.drw === "ai", n = state.cards.get(state.wsId)?.count || 0;
  if (!fab) return;
  fab.setAttribute("aria-expanded", String(on));
  fab.setAttribute("aria-label", on ? "AI 창 닫기" : `AI 창 열기${n ? `, 승인 대기 ${n}개` : ""}`);
  fab.innerHTML = on ? ic("x") : logo(26) + badge(n);
}

function renderTop() {
  const el = $("#top");
  if (!el) return;
  const focus = el.contains(document.activeElement) ? selectorOf(document.activeElement) : "";
  const left = $(".nav", el)?.scrollLeft || 0;
  el.innerHTML = topHtml();
  $(".nav", el).scrollLeft = left;
  if (focus) $(focus, el)?.focus();
}

function renderDrawer() {
  const d = $("#drw");
  if (!d) return;
  const draft = $("#dm-input")?.value, was = $("#dm-msgs")?.dataset.key;
  d.className = "drw" + (state.drw === "ct" ? " ct" : "");
  d.inert = !state.drw;
  // 카드를 고치는 중에 화면을 옮겨도 쓰던 내용이 남도록, 같은 워크스페이스면 다시 그리지 않는다.
  const keepCards = state.drw === "ai" && cardPanel?.wsId === state.wsId && $("#cards", d);
  if (state.drw && !keepCards) {
    cardPanel?.view.destroy();
    cardPanel = null;
    d.innerHTML = state.drw === "ct" ? contactsHtml() : aiHtml();
    if (state.drw === "ai") mountCards();
  }
  $("#app").classList.toggle("drw-open", !!state.drw);
  const key = $("#dm-msgs")?.dataset.key;
  if (key) {
    if (draft && key === was) $("#dm-input").value = draft;
    renderMsgs(key, true);
  }
  renderFab();
}

const selectorOf = (e) => e.id ? "#" + CSS.escape(e.id)
  : e.dataset?.a ? `[data-a="${e.dataset.a}"]${e.dataset.v != null ? `[data-v="${CSS.escape(e.dataset.v)}"]` : ""}`
    : e.getAttribute?.("href") ? `a[href="${CSS.escape(e.getAttribute("href"))}"]` : "";

// ───────── 창(모달) ─────────

let modalBack = null;
let modalBackSel = "";

function openModal(title, body, acts, form = "") {
  if (!$("#layer").innerHTML) {
    modalBack = document.activeElement;
    modalBackSel = modalBack && modalBack !== document.body ? selectorOf(modalBack) : "";
  }
  const tag = form ? "form" : "div";
  $("#layer").innerHTML = `<div class="mwrap"><${tag} class="modal" role="dialog" aria-modal="true" aria-labelledby="mh" ${form ? `data-f="${form}" novalidate` : ""}><h2 id="mh" tabindex="-1">${esc(title)}</h2>${body}<p class="err" id="m-err" role="alert"></p><div class="mact">${acts}</div></${tag}></div>`;
  $("#root").inert = true;
  ($("#layer input:not([readonly]), #layer select") || $("#mh")).focus();
}

function closeModal() {
  if (!$("#layer").innerHTML) return;
  $("#layer").innerHTML = "";
  $("#root").inert = false;
  (modalBack?.isConnected ? modalBack : (modalBackSel && $(modalBackSel)) || $("h1"))?.focus();
}
const CANCEL = `<button type="button" class="btn gh" data-a="close">취소</button>`;

// 버튼을 누르는 동안 두 번 눌리지 않게 막고, 실패하면 창이나 알림에 이유를 보여 준다.
async function busy(btn, work) {
  if (btn?.disabled) return;
  if (btn) btn.disabled = true;
  try {
    await work();
  } catch (err) {
    if (!(err instanceof ApiError)) console.error(err);
    const text = err instanceof ApiError ? err.message : "요청을 처리하지 못했습니다. 다시 시도해 주세요.";
    const slot = $("#m-err");
    if (slot) slot.textContent = text; else if (state.screen === "app") toast(text);
  } finally {
    if (btn?.isConnected) btn.disabled = false;
  }
}

// ───────── 로그인 전, 초대 화면 ─────────

const loginUrl = () => "/Account/Login" + (["invite", "approve"].includes(state.view) ? `?returnUrl=${encodeURIComponent("/" + location.hash)}` : "");
const outTop = () => `<header class="obtop"><a class="brand" href="#workspaces">${logo(26)}Puzzle</a><span class="sp"></span>${state.screen === "app"
  ? `<span class="row">${av(state.me, "s")}${esc(nameOf(state.me))}</span><form method="post" action="/Account/Logout"><button class="btn gh sm">로그아웃</button></form>` : ""}</header>`;
const center = (t, d, b) => `<div class="obwrap">${outTop()}<main class="ob"><div class="cen"><section class="panel">${logo(40)}<h1 tabindex="-1">${esc(t)}</h1><p class="sub">${esc(d)}</p>${b}<p class="err" id="p-err" role="alert"></p></section></div></main></div>`;

function vLogin() {
  const T = [
    [0, 0, [0, 1, -1, 0], "채팅", "chat", "#DCEBE4", "#1B2A24"], [0, 1, [0, -1, 1, -1], "회의", "mic", "#1F5C4A", "#fff"],
    [0, 2, [0, 0, -1, 1], "문서", "doc", "#F4EAD3", "#1B2A24"], [1, 0, [1, -1, 0, 0], "일정", "cal", "#B9852B", "#1B2A24"],
    [1, 1, [-1, 1, 0, 1], "이슈", "code", "#E1EEE6", "#1B2A24"], [1, 2, [1, 0, 0, -1], "승인", "check", "#1B2A24", "#fff"],
  ];
  return `<div class="land"><header class="lhd"><span class="brand">${logo(30)}Puzzle</span></header><main class="hero"><div class="copy">
    <h1 tabindex="-1">흩어진 팀의 일을<br>한 판으로 맞춥니다</h1>
    <p class="lead">팀 대화와 자료를 한곳에 모읍니다. 워크스페이스를 만들고 팀원과 바로 이야기를 시작하세요.</p>
    <div class="row" style="gap:12px 16px"><a class="cta" href="${loginUrl()}">${ic("login")}Google 계정으로 계속하기</a><span style="font-size:14px;color:var(--ink2)">처음이면 같은 버튼으로 가입됩니다</span></div>
    <p class="note2" style="color:var(--ink2)">${ic("lock", "s")}<span>로그인할 때는 이름, 이메일, 프로필 사진만 받습니다.</span></p></div>
    <div class="stage" aria-hidden="true"><div class="boardw"><div class="board dn"><div class="tray"></div>${T.map((p) => `<div class="pc" style="left:${((p[1] * 100 - 20) / 3).toFixed(2)}%;top:${((p[0] * 100 - 20) / 2).toFixed(2)}%;--d:0s"><svg viewBox="0 0 140 140"><path d="${piece(p[2])}" fill="${p[5]}" stroke="#fff" stroke-width="2.5" stroke-linejoin="round"/></svg><span class="lb" style="color:${p[6]}">${ic(p[4])}${p[3]}</span></div>`).join("")}</div></div></div></main></div>`;
}

const vLoginFail = () => state.arg === "expired"
  ? center("다시 로그인해 주세요", "로그인 시간이 끝났습니다. 다시 로그인하면 이어서 쓸 수 있습니다.", `<a class="btn" href="/Account/Login">다시 로그인</a>`)
  : center("로그인하지 못했습니다", "Google 로그인이 취소되었거나 연결이 끊겼습니다. 다시 시도해 주세요.", `<a class="btn" href="/Account/Login">다시 로그인</a>`);

const TO_WS = `<a class="btn ln" href="#workspaces">워크스페이스 선택으로</a>`;
const copyRow = (id, value, label) => `<label class="fld">${label}<span class="copyrow"><input class="inp" id="${id}" readonly value="${esc(value)}"><button type="button" class="btn ln" data-a="copy" data-v="${id}">링크 복사</button></span></label>`;

function vInvite() {
  if (!UUID.test(state.arg)) return center("잘못된 초대 링크입니다", "링크를 다시 확인하거나 PM에게 새 링크를 받아 주세요.", TO_WS);
  if (state.screen !== "app") return center("워크스페이스에 초대받았습니다", "워크스페이스의 참여를 위해서는 로그인이 필요합니다.", `<a class="btn" href="${loginUrl()}">${ic("login", "s")}Google 계정으로 계속하기</a>`);
  const r = state.joinReq;
  if (!r) return center("워크스페이스에 초대받았습니다", "가입을 요청하면 PM이 확인합니다. 승인된 뒤에 대화와 자료를 볼 수 있습니다.", `<button class="btn" data-a="join">가입 요청</button>`);
  if (r.kind === "missing") return center("잘못된 초대 링크입니다", "링크를 다시 확인하거나 PM에게 새 링크를 받아 주세요.", TO_WS);
  if (r.kind === "closed") return center("이 초대 링크는 쓸 수 없습니다", "링크가 만료되었거나 취소되었습니다. 이미 참여 중인 워크스페이스일 수도 있습니다. 만료된 링크라면 PM에게 새 링크를 요청할 수 있습니다.", `<div class="acts"><button class="btn" data-a="newlink">새 링크 요청</button>${TO_WS}</div>`);
  const url = `${location.origin}/#approve/${r.kind}/${r.id}`;
  const link = copyRow("rq", url, "PM에게 보낼 승인 링크");
  return r.kind === "join"
    ? center("PM의 승인을 기다리고 있습니다", "아래 링크를 PM에게 보내 주세요. PM이 링크를 열어 승인하면 들어갈 수 있습니다.", `${link}<div class="acts"><button class="btn" data-a="joined">승인됐는지 확인</button>${TO_WS}</div>`)
    : center("새 링크를 요청했습니다", "아래 링크를 PM에게 보내 주세요. PM이 승인하면 24시간 동안 쓸 수 있는 새 초대 링크가 만들어집니다.", `${link}<div class="acts">${TO_WS}</div>`);
}

function vApprove() {
  const [kind, id] = state.arg.split("/");
  if (!["join", "link"].includes(kind) || !UUID.test(id || "")) return center("잘못된 승인 링크입니다", "보낸 사람에게 링크를 다시 받아 주세요.", TO_WS);
  if (state.screen !== "app") return center("로그인이 필요합니다", "PM 계정으로 로그인하면 요청을 승인할 수 있습니다.", `<a class="btn" href="${loginUrl()}">${ic("login", "s")}Google 계정으로 계속하기</a>`);
  if (state.newLink) return center("새 초대 링크를 만들었습니다", "24시간 동안 쓸 수 있습니다. 요청한 사람에게 보내 주세요.", `${copyRow("nl", state.newLink, "초대 링크")}<div class="acts">${TO_WS}</div>`);
  return kind === "join"
    ? center("가입 요청을 승인할까요?", "승인하면 요청한 사람이 바로 워크스페이스에 들어옵니다. 요청한 사람의 이름은 승인한 뒤에 표시되므로, 이 링크를 직접 보낸 사람이 누구인지 먼저 확인해 주세요.", `<div class="acts"><button class="btn" data-a="approve">승인</button>${TO_WS}</div>`)
    : center("새 초대 링크를 만들까요?", "만료된 링크를 받은 사람이 새 링크를 요청했습니다. 승인하면 24시간 동안 쓸 수 있는 링크가 만들어집니다.", `<div class="acts"><button class="btn" data-a="approve">새 링크 만들기</button>${TO_WS}</div>`);
}

function vWorkspaces() {
  const row = (w, sub, go) => `<button class="wsrow" data-a="ws" data-v="${w.id}">${logo(38, w.done ? "#68756F" : wsColor(w.id))}<span class="t2"><b>${esc(w.name)}</b>${sub ? `<span>${esc(sub)}</span>` : ""}</span>${badge(state.unread.get("ws:" + w.id))}<span class="go">${go} ${ic("chevR", "s")}</span></button>`;
  return `<div class="obwrap">${outTop()}<main class="ob"><div class="obin"><h1 tabindex="-1">워크스페이스 선택</h1><p style="color:var(--ink2)">들어갈 팀을 고르거나 새로 만드세요.</p><div class="obg">
    <section class="panel"><h2>참여 중</h2>${state.workspaces.map((w) => row(w, "", "들어가기")).join("") || `<p class="sub">아직 참여한 워크스페이스가 없습니다.</p>`}<div class="acts"><a class="btn ln" href="#wsnew">${ic("plus", "s")}새 워크스페이스 만들기</a></div></section>
    <div class="stack"><section class="panel"><h2>초대 링크로 참여</h2><p class="sub">받은 링크를 브라우저에서 열거나 여기에 붙여 넣으세요.</p><form data-f="paste-invite" novalidate>${field("pi", "초대 링크", `<input class="inp" id="pi" autocomplete="off" placeholder="${esc(location.origin)}/#invite/…">`)}<div class="acts"><button class="btn ln">링크 열기</button></div></form></section>
    ${state.archives.length ? `<section class="panel"><h2>완료한 워크스페이스</h2><p class="sub">대화를 볼 수만 있습니다.</p>${state.archives.map((w) => row(w, w.category, "보기")).join("")}</section>` : ""}</div>
  </div></div></main></div>`;
}

const vWsNew = () => `<div class="obwrap">${outTop()}<main class="ob"><div class="obin" style="max-width:620px"><h1 tabindex="-1">새 워크스페이스</h1><p style="color:var(--ink2)">만든 사람이 PM이 됩니다. 팀원은 만든 뒤에 초대합니다.</p>
  <form class="panel" data-f="ws-create" novalidate><div class="stack">
    ${field("wn", "워크스페이스 이름", `<input class="inp" id="wn" maxlength="50" placeholder="예: 캡스톤 프로젝트" autocomplete="off">`)}
    ${field("wr", "GitHub 저장소 주소 (선택)", `<input class="inp" id="wr" type="url" maxlength="500" placeholder="https://github.com/팀/저장소" autocomplete="off">`)}
  </div><p class="err" id="p-err" role="alert"></p><div class="mact"><a class="btn gh" href="#workspaces">취소</a><button class="btn">워크스페이스 만들기</button></div></form></div></main></div>`;

// ───────── 본문 화면 ─────────

const doneNote = () => currentWs()?.done ? `<div style="padding:12px 28px 0"><div class="note">${ic("lock", "s")}<span class="t">완료된 워크스페이스입니다. 보기만 할 수 있습니다.</span></div></div>` : "";
const soon = (title, desc) => () => doneNote() + head(title) + `<div class="body">${empty(`${title} 기능은 준비 중입니다.`, desc)}</div>`;

function vChat() {
  const ws = currentWs();
  if (!ws) return head("팀 대화") + `<div class="body">${empty("참여 중인 워크스페이스가 없습니다.", "새로 만들거나 받은 초대 링크로 참여해 주세요.", `<a class="btn sm" href="#wsnew">새 워크스페이스 만들기</a><a class="btn ln sm" href="#workspaces">초대 링크로 참여</a>`)}</div>`;
  const repo = ws.repositoryUrl ? `<a class="repo-link" href="${esc(ws.repositoryUrl)}" target="_blank" rel="noopener">${ic("code", "s")}${esc(ws.repositoryUrl.replace(/^https?:\/\//i, ""))}<span class="sr"> (새 탭)</span></a>` : "";
  return doneNote() + head("팀 대화", "", repo + `<button class="btn ln" data-a="dm" data-v="">1:1 메시지</button>`) + `<div class="cgrid"><section class="ccol" aria-label="팀 대화">
    ${ws.done ? "" : `<div id="conn" style="flex:none">${connNote()}</div>`}
    <div class="msgs" id="msgs" data-key="ws:${ws.id}" tabindex="0" aria-label="대화 내용">${loading}</div>
    ${ws.done ? "" : `<div class="cmp"><form class="cbar" data-f="chat"><label class="sr" for="chat-input">메시지</label><input class="inp" id="chat-input" maxlength="2000" placeholder="메시지 입력…" autocomplete="off"><button class="send" aria-label="메시지 보내기">${ic("send")}</button></form></div>`}
  </section></div>`;
}

function reposHtml() {
  if (githubState() !== "ok") return empty(githubState() === "again" ? "GitHub를 다시 연결해 주세요." : "GitHub가 연결되지 않았습니다.", "연결하면 내 저장소를 여기에서 볼 수 있습니다.", `<a class="btn sm" href="#settings">설정에서 연결</a>`);
  const r = state.repos;
  if (!r) return loading;
  if (r.error) return empty("저장소를 불러오지 못했습니다.", r.error, `<button class="btn ln sm" data-a="repos">다시 시도</button>`);
  const q = state.repoFilter.trim().toLowerCase(), list = r.repos.filter((x) => x.full_name.toLowerCase().includes(q));
  if (!list.length) return q ? empty("검색 결과가 없습니다.", "다른 이름으로 찾아보세요.") : empty("저장소가 없습니다.", "GitHub에 저장소를 만들면 여기에 표시됩니다.");
  return `<div class="gh-repos" style="margin-top:0">${list.map((x) => `<a class="repo-card" href="${esc(x.html_url)}" target="_blank" rel="noopener"><span class="repo-name" title="${esc(x.full_name)}">${esc(x.full_name)}</span><span class="repo-desc">${esc(x.description || "설명 없음")}</span><span class="repo-meta"><span class="pill">${x.private ? "비공개" : "공개"}</span>${x.language ? `<span>${esc(x.language)}</span>` : ""}<span>${new Date(x.updated_at).toLocaleDateString("ko-KR")} 수정</span></span></a>`).join("")}</div>`;
}

const vLibrary = () => doneNote() + head("자료실") + `<div class="body"><div class="row gap" style="gap:12px">
  <div class="seg" role="group" aria-label="자료 종류">${[["docs", "회의록·요약"], ["repos", "내 저장소"], ["files", "공유 파일"]].map(([k, t]) => `<button data-a="lib" data-v="${k}" aria-pressed="${state.lib === k}">${t}</button>`).join("")}</div>
  ${state.lib === "repos" && githubState() === "ok" ? `<label style="flex:1 1 200px;max-width:340px"><span class="sr">저장소 검색</span><input class="inp" id="repo-q" type="search" value="${esc(state.repoFilter)}" placeholder="저장소 이름 검색"></label>` : ""}</div>
  <div id="lib">${state.lib === "repos" ? reposHtml() : state.lib === "docs" ? empty("회의록과 요약은 준비 중입니다.", "승인한 회의록과 대화 요약을 이곳에 모을 예정입니다.") : empty("공유 파일은 준비 중입니다.", "팀 파일을 올리고 내려받는 기능을 만들고 있습니다.")}</div></div>`;

async function loadRepos() {
  if (githubState() !== "ok") return;
  if (!state.repos || state.repos.error) {
    state.repos = null;
    if ($("#lib")) $("#lib").innerHTML = reposHtml();
    try { state.repos = await api("/api/github/repos"); } catch (err) { state.repos = { error: err.message }; }
  }
  if (state.view === "library" && state.lib === "repos") $("#lib").innerHTML = reposHtml();
}

function vSettings() {
  const ws = currentWs(), gh = githubState(), lang = state.settings?.language;
  return doneNote() + head(lang === "en" ? "Settings" : "설정") + `<div class="body"><div class="setg">
    <section class="panel"><h2>내 계정</h2><div class="acc">${av(state.me)}<span class="t2"><b>${esc(nameOf(state.me))}</b><span>${esc(state.me.login)}</span></span></div>
      <div class="acc"><span class="t2"><b>로그아웃</b><span>이 기기에서 나갑니다</span></span><form method="post" action="/Account/Logout"><button class="btn ln sm">로그아웃</button></form></div>
      <div class="acc"><span class="t2"><b>회원 탈퇴</b><span>개인 연결과 프로필이 삭제됩니다</span></span><button class="btn ln sm" style="color:var(--redT)" data-a="quit">탈퇴하기</button></div></section>
    <section class="panel"><h2>외부 계정</h2><p class="sub">내 계정 권한은 여기에서만 연결하고 끊습니다.</p>
      <div class="acc"><span class="t2"><b>Google 캘린더와 문서</b><span>${googleOn() ? "연결됨" : "로그인과는 별개입니다. 연결 기능을 준비하고 있습니다"}</span></span>${googleOn() ? `<span class="pill ok">연결됨</span>` : `<span class="pill">준비 중</span>`}</div>
      <div class="acc"><span class="t2"><b>GitHub</b><span>${gh === "none" ? "내 저장소를 볼 수 있습니다" : gh === "again" ? "권한이 없어 다시 연결해야 합니다" : `${esc(state.github.username || "")} 연결됨`}</span></span>${gh === "ok" ? `<button class="btn ln sm" data-a="unlink" aria-label="GitHub 연결 끊기">연결 끊기</button>` : `<a class="btn sm" href="/Account/Link/GitHub">${gh === "again" ? "다시 연결" : "연결하기"}</a>`}</div></section>
    <section class="panel"><h2>언어</h2><p class="sub">지금은 메뉴 이름만 바뀝니다. 나머지 번역은 준비 중입니다.</p>${lang ? `<div class="seg" role="group" aria-label="언어">${[["ko", "한국어"], ["en", "English"]].map(([k, t]) => `<button data-a="lang" data-v="${k}" aria-pressed="${lang === k}">${t}</button>`).join("")}</div>` : `<p class="sub m0">설정을 불러오지 못했습니다. <button class="btn tx" data-a="settings">다시 시도</button></p>`}</section>
    ${ws ? `<section class="panel"><h2>워크스페이스</h2><div class="acc"><span class="t2"><b>AI 모델</b><span>Qwen4 (로컬 AI)</span></span></div><div class="acc"><span class="t2"><b>멤버와 프로젝트 관리</b><span>${esc(ws.name)}</span></span><a class="btn ln sm" href="#manage">관리 열기</a></div></section>` : ""}
  </div></div>`;
}

function vManage() {
  const ws = currentWs();
  if (!ws) return vChat();
  const list = state.members.get(ws.id), pm = isPm(), known = state.pm.has(ws.id);
  const members = list === undefined ? loading
    : list === null ? empty("멤버를 불러오지 못했습니다.", "잠시 뒤 다시 시도해 주세요.", `<button class="btn ln sm" data-a="wsinfo">다시 시도</button>`)
      : list.map((m) => { const me = m.id === state.me.id; return `<div class="li">${av(m)}<span class="t2"><b>${esc(nameOf(m))}${me ? " (나)" : ""}</b></span>${me && pm ? `<span class="pill co">PM</span>` : !me && pm ? `<button class="btn gh sm" data-a="pmgive" data-v="${m.id}" aria-label="${esc(nameOf(m))}에게 PM 넘기기">PM 넘기기</button>` : ""}</div>`; }).join("");
  const repo = `<section class="panel"><h2>GitHub 저장소</h2><form data-f="repo" novalidate>${field("rp", "저장소 주소", `<input class="inp" id="rp" type="url" maxlength="500" value="${esc(ws.repositoryUrl || "")}" placeholder="https://github.com/팀/저장소" autocomplete="off">`)}<p class="sub" style="margin:8px 0 0">비워 두고 저장하면 연결이 해제됩니다.</p><div class="acts"><button class="btn ln">저장</button></div></form></section>`;
  const right = ws.done ? "" : `<div class="stack">${pm ? `<section class="panel"><h2>가입 요청</h2><p class="sub">초대받은 사람이 보낸 승인 링크를 붙여 넣으세요. 요청 목록은 준비 중입니다.</p><form data-f="paste-approve" novalidate>${field("pa", "승인 링크", `<input class="inp" id="pa" autocomplete="off" placeholder="${esc(location.origin)}/#approve/…">`)}<div class="acts"><button class="btn ln">요청 확인</button></div></form></section>`
    : known ? `<section class="panel"><h2>관리 권한</h2><p class="sub m0">초대, 가입 승인, 프로젝트 완료는 PM만 할 수 있습니다.</p></section>` : ""}${repo}${pm ? `<section class="panel"><h2>프로젝트 완료</h2><p class="sub">완료하면 모두 보기만 할 수 있습니다. 다시 여는 기능은 아직 없습니다.</p><button class="btn ln" data-a="finish">프로젝트 완료하기</button></section>` : ""}</div>`;
  return doneNote() + head("워크스페이스 관리", ws.name, pm ? `<button class="btn" data-a="invite">${ic("users", "s")}팀원 초대</button>` : "")
    + `<div class="body"><div class="setg"><section class="panel"><h2>멤버${list ? ` ${list.length}명` : ""}</h2>${members}</section>${right}</div></div>`;
}

const VIEWS = {
  chat: vChat,
  meetings: soon("회의", "음성 회의와 자막, 회의록 정리 기능을 만들고 있습니다."),
  calendar: soon("일정표", "팀과 개인 일정을 함께 보고 Google Calendar와 동기화하는 기능을 만들고 있습니다."),
  goals: soon("목표", "팀 목표를 세우고 할 일을 나누는 기능을 만들고 있습니다."),
  library: vLibrary,
  portfolio: soon("포트폴리오", "프로젝트에서 한 일을 모아 보여 주는 기능을 만들고 있습니다."),
  settings: vSettings,
  manage: vManage,
};
const FULL = { workspaces: vWorkspaces, wsnew: vWsNew, invite: vInvite, approve: vApprove };

// ───────── 그리기와 주소 ─────────

function render() {
  const root = $("#root");
  if (state.screen === "loading") root.innerHTML = `<div class="screen-center" role="status"><span class="spin lg"></span><span class="sr">불러오는 중…</span></div>`;
  else if (state.screen === "error") root.innerHTML = center("서버에 문제가 생겼습니다", "잠시 뒤 다시 시도해 주세요.", `<button class="btn" data-a="boot">다시 시도</button>`);
  else if (state.screen === "out") root.innerHTML = state.view === "invite" ? vInvite() : state.view === "approve" ? vApprove() : state.view === "loginfail" ? vLoginFail() : vLogin();
  else if (FULL[state.view]) root.innerHTML = FULL[state.view]();
  else {
    if (!$("#app")) root.innerHTML = `<div class="app" id="app"><header class="side" id="top"></header><main class="main"><div id="view" style="flex:1;min-height:0;display:flex;flex-direction:column"></div></main><section class="drw" id="drw" role="dialog" aria-labelledby="dh" inert></section><button class="fab" id="fab" data-a="drw" data-v="ai"></button></div>`;
    renderTop();
    renderView();
    renderDrawer();
  }
}

function renderView() {
  const v = $("#view");
  if (!v) return;
  // 쓰던 글이 화면을 다시 그릴 때 사라지지 않게 한다.
  const keep = [...v.querySelectorAll("input[id]")].filter((i) => i.value !== i.defaultValue).map((i) => [i.id, i.value]);
  const same = v.dataset.for === state.view + state.wsId, focus = v.contains(document.activeElement) ? selectorOf(document.activeElement) : "";
  const scroll = $(".body", v)?.scrollTop || 0;
  v.innerHTML = VIEWS[state.view]();
  v.dataset.for = state.view + state.wsId;
  $("#app").classList.toggle("vchat", state.view === "chat" && !!currentWs() && !currentWs().done);
  if (same) {
    keep.forEach(([id, value]) => { const i = $("#" + id, v); if (i) i.value = value; });
    if ($(".body", v)) $(".body", v).scrollTop = scroll;
    if (focus) $(focus, v)?.focus();
  }
  const key = $("#msgs")?.dataset.key;
  if (key) renderMsgs(key, true);
}

function readHash() {
  let raw = location.hash.slice(1);
  try { raw = decodeURIComponent(raw); } catch { /* 잘못된 주소는 그대로 쓴다 */ }
  const [name, ...rest] = raw.split("/");
  state.view = name;
  state.arg = rest.join("/");
}

function route() {
  const before = state.view + "/" + state.arg;
  readHash();
  if (state.screen === "loading") return;
  if (state.screen === "app") {
    if (!Object.hasOwn(VIEWS, state.view) && !Object.hasOwn(FULL, state.view)) state.view = "workspaces";
    state.wsm = false;
    if (before !== state.view + "/" + state.arg) {
      state.joinReq = null;
      state.newLink = "";
    }
  }
  render();
  $("h1")?.focus({ preventScroll: true });
  if (state.screen !== "app") return;
  if (VIEWS[state.view] && state.wsId && !state.members.get(state.wsId)) loadWsInfo(state.wsId);
  else if (state.view === "manage" && state.wsId) loadWsInfo(state.wsId);
  if (state.view === "chat" && state.wsId) {
    state.unread.delete("ws:" + state.wsId);
    renderTop();
    loadThread("ws:" + state.wsId);
  }
  if (state.view === "library" && state.lib === "repos") loadRepos();
}

const go = (h) => { if (location.hash === "#" + h) route(); else location.hash = h; };

function enterWs(id) {
  state.wsId = id;
  state.wsm = false;
  if (!currentWs()?.done) try { localStorage.setItem("puzzle.ws", id); } catch { /* 저장소를 쓸 수 없음 */ }
  go(["workspaces", "wsnew", "invite", "approve"].includes(state.view) || currentWs()?.done ? "chat" : state.view);
}

// ───────── 초대 ─────────

const inviteUrl = (id) => `${location.origin}/#invite/${id}`;

function inviteModal() {
  const inv = state.invites.get(state.wsId);
  openModal("팀원 초대", `<p class="sub">링크를 받은 사람이 가입을 요청하면 PM이 승인합니다.</p>${inv
    ? `${copyRow("il", inviteUrl(inv.id), "초대 링크")}<p class="sub" style="margin:8px 0 0">${esc(untilFmt.format(new Date(inv.expires)))}까지 쓸 수 있습니다.</p>`
    : field("iv", "링크 사용 기간", `<select class="inp" id="iv"><option value="1">24시간</option><option value="3" selected>3일</option><option value="7">7일</option></select>`)}`,
  inv ? `<button type="button" class="btn gh" style="color:var(--redT)" data-a="invite-cancel">링크 취소</button><button type="button" class="btn" data-a="close">닫기</button>` : CANCEL + `<button class="btn">링크 만들기</button>`, inv ? "" : "invite");
}

async function requestInvite(link) {
  const id = state.arg.match(UUID)[0];
  try {
    const res = await api(`/api/invites/${id}/${link ? "reissue" : "join"}-requests`, { method: "POST" });
    state.joinReq = { kind: link ? "link" : "join", id: res.request_id };
  } catch (err) {
    if (err.status === 404) state.joinReq = { kind: "missing" };
    else if (err.status === 409 && !link) state.joinReq = { kind: "closed" };
    else if (err.status === 409) throw new ApiError(409, "", "새 링크를 요청할 수 없습니다. PM이 취소한 링크이거나 이미 참여 중인 워크스페이스입니다.");
    else throw err;
  }
  render();
  $("h1")?.focus();
}

// 승인 링크에는 워크스페이스가 적혀 있지 않다. 내가 PM인 곳 중 요청이 있는 곳에서만 승인된다.
async function approveRequest() {
  const [kind, id] = state.arg.split("/");
  const mine = [];
  for (const w of state.workspaces) if (await checkPm(w.id)) mine.push(w);
  if (!mine.length) throw new ApiError(403, "", "PM만 승인할 수 있습니다.");
  for (const w of mine) {
    let res;
    try {
      res = await api(`/api/workspaces/${w.id}/${kind === "join" ? "join" : "reissue"}-requests/${id}/approve`, { method: "POST" });
    } catch (err) {
      if (err.status === 409) continue;
      throw err;
    }
    if (kind === "link") {
      state.newLink = inviteUrl(res.invite_id);
      render();
      return $("h1")?.focus();
    }
    const list = await api(`/api/workspaces/${w.id}/members`).catch(() => null);
    if (list) {
      state.members.set(w.id, list);
      list.forEach((m) => state.users.set(m.id, m));
    }
    const who = state.users.get(res.user_id);
    state.wsId = w.id;
    go("manage");
    return toast(who ? `${nameOf(who)} 님의 가입을 승인했습니다.` : "가입을 승인했습니다.");
  }
  throw new ApiError(409, "", "승인할 요청이 없습니다. 이미 승인했거나 초대 링크가 만료되었을 수 있습니다.");
}

// ───────── 누르기, 입력, 보내기 ─────────

const ACTIONS = {
  boot,
  go: (v) => go(v),
  close: closeModal,
  recon: () => connectHub(),
  reload: (v) => loadThread(v),
  settings: () => loadSettings(),
  wsinfo: () => loadWsInfo(state.wsId),
  repos: () => loadRepos(),
  ws: (v) => enterWs(v),
  wsm() { state.wsm = !state.wsm; renderTop(); },
  drw(v) {
    const was = state.drw;
    state.drw = v === was ? "" : v;
    renderTop();
    renderDrawer();
    if (state.drw) {
      $("#dh").focus();
      openThreads().filter((k) => k.startsWith("dm:")).forEach((k) => { state.unread.delete(k); loadThread(k); });
      renderTop();
    } else (was === "ct" ? $(".ctb") : $("#fab"))?.focus();
  },
  cttab(v) { state.ctTab = v; state.dmId = null; renderDrawer(); $(`[data-a=cttab][data-v=${v}]`)?.focus(); },
  dm: (v) => openDm(v),
  lib(v) { state.lib = v; renderView(); if (v === "repos") loadRepos(); },
  async copy(v) {
    const input = $("#" + v);
    try {
      await navigator.clipboard.writeText(input.value);
      toast("링크를 복사했습니다.");
    } catch {
      input.select();
      toast("링크를 선택했습니다. 직접 복사해 주세요.");
    }
  },
  join: (v, b) => pageBusy(b, () => requestInvite(false)),
  newlink: (v, b) => pageBusy(b, () => requestInvite(true)),
  approve: (v, b) => pageBusy(b, approveRequest),
  joined: (v, b) => pageBusy(b, async () => {
    const before = new Set(state.workspaces.map((w) => w.id));
    await Promise.all([loadWorkspaces(), loadUsers()]);
    const added = state.workspaces.find((w) => !before.has(w.id));
    if (!added) throw new ApiError(0, "", "아직 승인되지 않았습니다. 승인된 뒤 다시 눌러 주세요.");
    await joinRoom(added.id);
    enterWs(added.id);
    toast(`‘${added.name}’에 들어왔습니다.`);
  }),
  invite() { state.wsm = false; renderTop(); inviteModal(); },
  "invite-cancel": (v, b) => busy(b, async () => {
    await api(`/api/workspaces/${state.wsId}/invites/${state.invites.get(state.wsId).id}`, { method: "DELETE" });
    state.invites.delete(state.wsId);
    closeModal();
    toast("초대 링크를 취소했습니다.");
  }),
  pmgive(v) {
    const name = nameOf(state.users.get(v));
    openModal(`${name} 님에게 PM을 넘길까요?`, `<p class="sub">PM은 한 명입니다. 넘기면 나는 일반 멤버가 되고 초대와 승인 관리를 할 수 없습니다.</p>`, CANCEL + `<button class="btn" data-a="pmgive-ok" data-v="${v}">PM 넘기기</button>`);
  },
  "pmgive-ok": (v, b) => busy(b, async () => {
    await api(`/api/workspaces/${state.wsId}/pms`, { method: "PUT", body: { user_ids: [v] } });
    state.pm.set(state.wsId, false);
    renderTop();
    renderView();
    closeModal();
    toast(`${nameOf(state.users.get(v))} 님이 PM이 되었습니다.`);
  }),
  finish: () => openModal("프로젝트를 완료할까요?", `<p class="sub">모든 멤버가 보기만 할 수 있게 됩니다. <b>다시 여는 기능이 아직 없어 지금은 되돌릴 수 없습니다.</b></p>${field("fc", "분류", `<input class="inp" id="fc" maxlength="50" placeholder="예: 수업 프로젝트" autocomplete="off">`)}`, CANCEL + `<button class="btn rd">프로젝트 완료</button>`, "finish"),
  unlink: () => openModal("GitHub 연결을 끊을까요?", `<p class="sub">내 저장소 목록을 볼 수 없게 됩니다. 언제든 다시 연결할 수 있습니다.</p>`, CANCEL + `<button class="btn rd" data-a="unlink-ok">연결 끊기</button>`),
  "unlink-ok": (v, b) => busy(b, async () => {
    await api("/api/me/github", { method: "DELETE" });
    state.github = { connected: false, username: null };
    state.repos = null;
    renderTop();
    renderView();
    closeModal();
    toast("GitHub 연결을 끊었습니다.");
  }),
  async lang(v) {
    if (state.settings.language === v) return;
    try {
      state.settings = await api("/api/me/settings", { method: "PATCH", body: { language: v } });
      document.documentElement.lang = v;
      renderTop();
      renderView();
    } catch (err) { toast(err.message); }
  },
  quit: () => openModal("정말 탈퇴할까요?", `<p class="sub">개인 연결과 프로필이 삭제되고 되돌릴 수 없습니다. 팀 대화와 기록은 남습니다.</p>`, CANCEL + `<button class="btn rd" data-a="quit-ok">회원 탈퇴</button>`),
  "quit-ok": (v, b) => busy(b, async () => {
    await api("/api/me", { method: "DELETE" });
    location.href = "/";
  }),
};

// 모달이 없는 전체 화면에서는 버튼 아래에 이유를 보여 준다.
const pageBusy = (btn, work) => busy(btn, async () => {
  const slot = $("#p-err");
  if (slot) slot.textContent = "";
  try { await work(); } catch (err) {
    if (!(err instanceof ApiError) || !$("#p-err")) throw err;
    $("#p-err").textContent = err.message;
  }
});

const FORMS = {
  chat: () => sendMessage("chat-input", "SendWorkspaceMessage", state.wsId),
  dm: () => sendMessage("dm-input", "SendDirectMessage", state.dmId),
  "paste-invite"() {
    const m = $("#pi").value.match(new RegExp(`invites?/(${UUID.source})`, "i"));
    if (!m) return fail("pi", "초대 링크를 다시 확인해 주세요.");
    go("invite/" + m[1]);
  },
  "paste-approve"() {
    const m = $("#pa").value.match(new RegExp(`approve/(join|link)/(${UUID.source})`, "i"));
    if (!m) return fail("pa", "승인 링크를 다시 확인해 주세요.");
    go(`approve/${m[1].toLowerCase()}/${m[2]}`);
  },
  "ws-create"(f, btn) {
    const name = $("#wn").value.trim(), repo = $("#wr").value.trim();
    if (!name) return fail("wn", "이름을 입력해 주세요.");
    if (repo && !/^https?:\/\/\S+$/i.test(repo)) return fail("wr", "https://로 시작하는 주소를 입력해 주세요.");
    return pageBusy(btn, async () => {
      const ws = await api("/api/workspaces", { method: "POST", body: { name, repositoryUrl: repo || null } });
      state.workspaces.push(ws);
      await joinRoom(ws.id);
      enterWs(ws.id);
      toast("워크스페이스를 만들었습니다.");
    });
  },
  repo(f, btn) {
    const repo = $("#rp").value.trim();
    if (repo && !/^https?:\/\/\S+$/i.test(repo)) return fail("rp", "https://로 시작하는 주소를 입력해 주세요.");
    return busy(btn, async () => {
      const ws = await api(`/api/workspaces/${state.wsId}/repository`, { method: "PUT", body: { repositoryUrl: repo || null } });
      state.workspaces = state.workspaces.map((w) => w.id === ws.id ? ws : w);
      renderView();
      toast(ws.repositoryUrl ? "저장소 주소를 저장했습니다." : "저장소 연결을 해제했습니다.");
    });
  },
  invite: (f, btn) => busy(btn, async () => {
    const wsId = state.wsId, expires = new Date(Date.now() + Number($("#iv").value) * 86_400_000).toISOString();
    const res = await api(`/api/workspaces/${wsId}/invites`, { method: "POST", body: { expires_at: expires } });
    state.invites.set(wsId, { id: res.invite_id, expires: res.expires_at });
    inviteModal();
  }),
  finish(f, btn) {
    const category = $("#fc").value.trim();
    if (!category) return fail("fc", "분류를 입력해 주세요.");
    return busy(btn, async () => {
      await api(`/api/workspaces/${state.wsId}/archive`, { method: "POST", body: { category } });
      await loadWorkspaces();
      closeModal();
      state.wsId = readLastWs();
      go("workspaces");
      toast("프로젝트를 완료했습니다.");
    });
  },
};

document.addEventListener("click", (e) => {
  if (state.wsm && !e.target.closest(".wsx")) {
    state.wsm = false;
    renderTop();
  }
  const t = e.target.closest("[data-a]");
  if (t) ACTIONS[t.dataset.a]?.(t.dataset.v, t);
});

document.addEventListener("submit", (e) => {
  const name = e.target.dataset.f;
  if (!name) return; // 로그아웃은 서버로 바로 보낸다
  e.preventDefault();
  FORMS[name](e.target, e.submitter || $("button:not([type=button])", e.target));
});

document.addEventListener("input", (e) => {
  if (e.target.getAttribute("aria-invalid")) {
    e.target.removeAttribute("aria-invalid");
    const err = $("#" + e.target.id + "-e");
    if (err) err.textContent = "";
  }
  if (e.target.id === "repo-q") {
    state.repoFilter = e.target.value;
    $("#lib").innerHTML = reposHtml();
  }
});

document.addEventListener("keydown", (e) => {
  if (e.key !== "Escape" || e.isComposing) return;
  if ($("#layer").innerHTML) closeModal();
  else if (state.wsm) ACTIONS.wsm();
  else if (state.drw) ACTIONS.drw("");
});

window.addEventListener("hashchange", route);
boot();
