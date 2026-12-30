// Puzzle 웹 클라이언트. 화면 기준: docs/UI_SPEC.md, docs/prototype/puzzle-ui.html
//  - MainServer: Google/GitHub 로그인(쿠키), 내 정보, 워크스페이스, 초대, 설정, RtcServer용 JWT
//  - RtcServer: SignalR 실시간 채팅(/hubs/chat), 이전 메시지(/api/messages)
//  - 서버가 아직 없는 기능은 가짜 데이터를 넣지 않고 "준비 중"으로 표시한다.
//  - 화면 문구는 js/lang/ko.js, js/lang/en.js에 두고 t("키")로 꺼내 쓴다(UI_SPEC 5.2).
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
  activities: null,
  view: "workspaces",
  arg: "",
  wsId: null,
  dmId: null,
  wsm: false,
  drw: "",                // "" | ct(팀원과 1:1 메시지) | ai
  aiTab: "wait",          // AI 창의 탭: wait(승인 대기) | ask(AI 물어보기)
  aiWork: "",             // AI가 작업 중인 워크스페이스 id. 서버가 신호를 보내면 setAiWork로 켜고 끈다(FN-019)
  meet: "book",           // 회의 화면: book(예약) | live(회의 중) | after(회의가 끝난 뒤)
  lib: "docs",
  joinReq: null,          // { id, kind: "join" | "link" }
  newLink: "",
  cards: new Map(),       // wsId -> { client, count } | null(카드 API 없음)
  ai: new Map(),          // wsId -> { provider, model, configured } (PM만 받을 수 있음)
  land: "sc",             // 로그인 화면 퍼즐: sc(흩어짐) | as(AI가 맞춤) | dn(사람이 끼움)
};

const $ = (s, r = document) => r.querySelector(s);
const esc = (s) => String(s ?? "").replace(/[&<>"']/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));
const ic = (n, c = "") => `<svg class="ic ${c}" aria-hidden="true"><use href="#i-${n}"></use></svg>`;
const UUID = /[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}/i;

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
const nameOf = (u) => !u ? t("common.unknownUser") : u.name || (u.login && !u.login.includes("@") ? u.login : t("common.noName"));
const av = (u, c = "") => u?.avatarUrl
  ? `<span class="av ${c}"><img src="${esc(u.avatarUrl)}" alt="" referrerpolicy="no-referrer"></span>`
  : `<span class="av ${c}" aria-hidden="true">${esc([...nameOf(u)][0].toUpperCase())}</span>`;

const badge = (n) => n ? `<span class="badge">${n > 99 ? "99+" : n}</span>` : "";
const head = (title, s = "", act = "") => `<header class="vh"><div class="tt"><h1 tabindex="-1">${esc(title)}</h1>${s ? `<p class="s">${esc(s)}</p>` : ""}</div><div class="act">${act}</div></header>`;
const empty = (title, d, b = "") => `<div class="empty"><h3>${esc(title)}</h3><p>${esc(d)}</p>${b ? `<div class="acts">${b}</div>` : ""}</div>`;
// 한 번만 움직이고 끝나는 효과. 기기에서 "동작 줄이기"를 켰으면 움직이지 않는다.
const still = () => matchMedia("(prefers-reduced-motion: reduce)").matches;
const move = (el, frames, opt) => el && !still() ? el.animate(frames, { easing: "cubic-bezier(.16, 1, .3, 1)", ...opt }) : null;
// AI 창이 비었을 때 보이는 그림: 맞출 자리 위에 떠 있는 퍼즐 조각
const idleArt = () => `<div class="idle" aria-hidden="true"><svg viewBox="0 0 140 140"><path class="slot-p" d="${LOGO}"/></svg><svg class="move-p" viewBox="0 0 140 140"><path d="${LOGO}" fill="#1F5C4A"/></svg></div>`;
const loadingHtml = () => `<div class="row mut" role="status"><span class="spin"></span>${esc(t("common.loading"))}</div>`;
// 서버가 아직 없는 화면. 모양만 보여 주고 입력과 버튼은 막아 둔다. 서버가 나오면 off()만 벗기면 된다.
const soonNote = (text) => `<div class="note"><span class="pill co">${esc(t("common.soon"))}</span><span class="t">${esc(text)}</span></div>`;
const off = (html) => `<fieldset class="off" disabled>${html}</fieldset>`;
const field = (id, label, html) => `<label class="fld">${esc(label)}${html}<span class="err" id="${id}-e"></span></label>`;

let toastTimer = 0;
function toast(text) {
  const box = $("#toast");
  box.textContent = text;
  box.classList.add("on");
  clearTimeout(toastTimer);
  toastTimer = setTimeout(() => box.classList.remove("on"), 3200);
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

// 화면에 문구가 있는 서버 오류 코드
const ERROR_CODES = ["SOLE_PM", "SINGLE_PM_REQUIRED", "WORKSPACE_COMPLETED", "WORKSPACE_NOT_COMPLETED", "DIRECT_JOIN_DISABLED", "KEY_CONFLICT",
  "ALREADY_MEMBER",
  "GITHUB_URL", "GITHUB_TOKEN", "GITHUB_ACCESS"];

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
  const text = (ERROR_CODES.includes(body?.error) ? t("err." + body.error) : "")
    || (res.status < 500 && typeof body?.message === "string" ? body.message : "")
    || ([401, 403, 404, 409].includes(res.status) ? t("err." + res.status) : "")
    || t(res.status >= 500 ? "err.serverDown" : "err.generic");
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
    throw new ApiError(0, "", t("err.network"));
  }
  if (res.status < 500) retryKeys.delete(id);
  if (!res.ok) {
    const err = await toError(res);
    if (res.status === 401 && state.screen === "app") sessionExpired();
    throw err;
  }
  // 202처럼 본문 없이 성공하는 응답도 있다.
  const text = res.status === 204 ? "" : await res.text();
  return text ? JSON.parse(text) : null;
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
    throw new ApiError(0, "", t("err.rtcNetwork"));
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
    if (params.get("linked") === "github") toast(t("boot.githubLinked"));
    if (params.get("error") === "github_already_linked") toast(t("boot.githubAlreadyLinked"));
    if (params.get("linked") === "google") toast(t("boot.googleLinked"));
    if (params.get("error") === "google_scope_missing") toast(t("boot.googleScopeMissing"));
    if (params.get("error") === "google_connect_failed") toast(t("boot.googleFailed"));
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
  // 서버 목록에는 완료한 워크스페이스도 status: "completed"로 들어 있다(D-9). 내 역할(my_role)로 재개 버튼을 보인다.
  const role = new Map(mine.map((w) => [w.id, w.my_role]));
  state.workspaces = mine.filter((w) => w.status !== "completed");
  state.archives = done.map((w) => ({ id: w.workspace_id, name: w.name, category: w.category, done: true, pm: role.get(w.workspace_id) === "pm" }));
}

async function loadSettings() {
  try {
    state.settings = await api("/api/me/settings");
  } catch { return; }
  // 서버에 저장된 언어가 이 브라우저의 언어와 다르면 화면 전체를 다시 그린다.
  if (PuzzleI18n.set(state.settings.language)) return rerenderAll();
  renderTop();
  if (state.view === "settings") renderView();
}

const currentWs = () => state.workspaces.find((w) => w.id === state.wsId) || state.archives.find((w) => w.id === state.wsId) || null;
const isPm = () => state.pm.get(state.wsId) === true && !currentWs()?.done;
const others = () => [...state.users.values()].filter((u) => u.id !== state.me?.id);

// 내가 PM인지 알려 주는 API가 따로 없어서 PM만 읽을 수 있는 AI 설정으로 확인한다.
// 받은 AI 설정은 설정 화면의 AI 제공자 항목에 그대로 쓴다(FN-042).
async function checkPm(wsId) {
  try {
    state.ai.set(wsId, await api(`/api/workspaces/${wsId}/ai-config`));
    state.pm.set(wsId, true);
  } catch (err) {
    if (err.status !== 403) throw err;
    state.ai.delete(wsId);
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
  if (["manage", "settings", "meetings"].includes(state.view)) renderView();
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
  retry: () => `<div class="note w">${ic("al", "s")}<span class="t">${esc(t("conn.retry"))}</span></div>`,
  bad: () => `<div class="note w">${ic("al", "s")}<span class="t">${esc(t("conn.bad"))}</span><button class="btn ln sm" data-a="recon">${esc(t("conn.reconnect"))}</button></div>`,
}[state.conn]?.() || "");

async function connectHub() {
  if (!state.rtcUrl || typeof signalR === "undefined") return setConn("bad");
  if (!state.connection) {
    const c = new signalR.HubConnectionBuilder()
      .withUrl(`${state.rtcUrl}/hubs/chat`, { accessTokenFactory: rtcToken })
      .withAutomaticReconnect()
      .build();
    c.on("ReceiveWorkspaceMessage", (m) => onMessage("ws:" + m.workspaceId, m));
    c.on("ReceiveDirectMessage", (m) => onMessage("dm:" + (m.senderId === state.me?.id ? m.receiverId : m.senderId), m));
    c.on("ReceiveAiCardCreated", (ev) => onAiCardCreated(ev));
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
  if (state.wsId) refreshCards(state.wsId);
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
  if (state.drw === "ct" && state.dmId) keys.push("dm:" + state.dmId);
  return keys;
}

function mergeMessages(a, b) {
  const map = new Map([...a, ...b].map((m) => [m.id, m]));
  return [...map.values()].sort((x, y) => x.id - y.id);
}

async function loadThread(key, missed = false) {
  const old = state.threads.get(key);
  const th = old || { list: [], loading: true, error: "", missedAfter: null };
  th.loading = true;
  th.error = "";
  state.threads.set(key, th);
  renderMsgs(key);
  const [kind, id] = [key.slice(0, 2), key.slice(3)];
  const last = th.list.at(-1)?.id;
  try {
    const list = await rtcApi(kind === "ws" ? `/api/messages/workspace/${id}?limit=100` : `/api/messages/dm/${id}?limit=100`);
    if (missed && last !== undefined && list.some((m) => m.id > last && m.senderId !== state.me.id)) th.missedAfter = last;
    th.list = mergeMessages(th.list, list);
    if (th.list.some((m) => !state.users.has(m.senderId))) await loadUsers().catch(() => {});
  } catch (err) {
    th.error = err.message;
  }
  th.loading = false;
  renderMsgs(key, !missed);
}

async function onMessage(key, msg) {
  const th = state.threads.get(key);
  if (th) th.list = mergeMessages(th.list, [msg]);
  if (!state.users.has(msg.senderId)) await loadUsers().catch(() => {});
  const mine = msg.senderId === state.me?.id;
  if (openThreads().includes(key)) {
    renderMsgs(key, mine, msg.id);
    if (!mine) $("#live").textContent = `${nameOf(state.users.get(msg.senderId))}: ${msg.content}`;
  } else if (!mine) {
    state.unread.set(key, (state.unread.get(key) || 0) + 1);
    renderTop();
    if (state.drw === "ct" && !state.dmId) renderDrawer();
  }
}

function renderMsgs(key, toEnd = false, newId = null) { // newId: 방금 온 메시지. 이것만 움직이며 나타난다
  const box = $(key.startsWith("ws:") ? "#msgs" : "#dm-msgs");
  if (!box || box.dataset.key !== key) return;
  const th = state.threads.get(key);
  if (!th) return;
  const nearEnd = box.scrollHeight - box.scrollTop - box.clientHeight < 80;
  const top = box.scrollTop;
  const retry = `<button class="btn ln sm" data-a="reload" data-v="${esc(key)}">${esc(t("common.retry"))}</button>`;

  if (!th.list.length) {
    box.innerHTML = th.loading ? loadingHtml()
      : th.error ? empty(t("chat.loadFail"), th.error, retry)
        : empty(t("chat.empty"), t(currentWs()?.done && key.startsWith("ws:") ? "chat.emptyDone" : "chat.emptyHint"));
    return;
  }
  let prev = null;
  box.innerHTML = (th.error ? `<div class="note w">${ic("al", "s")}<span class="t">${esc(t("chat.newLoadFail"))}</span>${retry}</div>` : "") + th.list.map((m) => {
    const at = new Date(m.createdAt), user = state.users.get(m.senderId), me = m.senderId === state.me.id;
    let out = "";
    if (!prev || prev.at.toDateString() !== at.toDateString()) {
      out += `<div class="day">${PuzzleI18n.day(at)}</div>`;
      prev = null;
    }
    if (prev && prev.m.id === th.missedAfter) {
      out += `<div class="day missed">${esc(t("chat.missed"))}</div>`;
      prev = null;
    }
    const cont = prev && prev.m.senderId === m.senderId && at - prev.at < 5 * 60_000;
    prev = { m, at };
    const canDm = !me && user && key.startsWith("ws:");
    return out + `<div class="msg ${cont ? "cont" : ""} ${m.id === newId ? "fresh" : ""}">${av(user)}<div style="flex:1">${cont ? "" : `<button type="button" class="who" ${canDm ? `data-a="dm" data-v="${esc(m.senderId)}" title="${esc(t("chat.dmTitle"))}"` : "disabled"}>${esc(nameOf(user))}${me ? esc(t("common.meSuffix")) : ""}</button><time>${PuzzleI18n.time(at)}</time>`}<p>${esc(m.content)}</p></div></div>`;
  }).join("");
  box.scrollTop = toEnd || nearEnd ? box.scrollHeight : top;
}

// 진행 중인 워크스페이스를 함께 쓰지 않는 상대에게는 새로 보낼 수 없다(FN-008). 서버도 DM_NOT_ALLOWED로 막는다.
// 팀원 목록을 하나라도 못 읽었으면 단정하지 않고 서버의 판단에 맡긴다.
const hasLeft = (id) => state.workspaces.every((w) => state.members.get(w.id) && !state.members.get(w.id).some((m) => m.id === id));

async function loadMates() {
  await Promise.all(state.workspaces.map(async (w) => {
    try { state.members.set(w.id, await api(`/api/workspaces/${w.id}/members`)); } catch { /* 다음에 열 때 다시 읽는다 */ }
  }));
  if (state.drw === "ct") renderDrawer();
}

async function sendMessage(inputId, method, target) {
  const input = $("#" + inputId), text = input.value.trim();
  if (!text || !target) return;
  if (!connected()) return toast(t("chat.offline"));
  input.value = "";
  try {
    await state.connection.invoke(method, target, text);
  } catch (err) {
    console.error(err);
    const now = $("#" + inputId);
    if (now && !now.value) now.value = text;
    if (!String(err?.message).includes("DM_NOT_ALLOWED")) return toast(t("chat.sendFail"));
    toast(t("ct.left"));
    loadMates();
  }
}

function openDm(id) {
  state.drw = "ct";
  state.dmId = id || null;
  if (id) state.unread.delete("dm:" + id);
  renderTop();
  renderDrawer();
  loadMates();
  if (id) {
    loadThread("dm:" + id);
    $("#dm-input")?.focus();
  }
}

// ───────── 틀: 상단 메뉴, 오른쪽 창 ─────────

const NAV = ["chat", "meetings", "calendar", "goals", "library", "settings"];

const googleOn = () => !!state.settings?.connections.find((c) => c.provider === "google")?.connected;
// 계정은 연결돼 있는데 저장된 권한이 없으면 다시 연결해야 한다.
const githubState = () => !state.github.connected ? "none"
  : state.settings && !state.settings.connections.find((c) => c.provider === "github")?.connected ? "again" : "ok";

function topHtml() {
  const ws = currentWs(), cur = state.view === "manage" ? "settings" : state.view;
  let dm = 0, team = 0;
  for (const [k, n] of state.unread) k.startsWith("dm:") ? dm += n : team += n;
  const acct = (n, s) => `<a class="acct" href="#settings" title="${n}: ${s[1]}"><span class="dot ${s[0]}"></span>${n}<span class="sr">: ${s[1]}</span></a>`;
  const menu = !state.wsm ? "" : `<div class="wsm">
    ${state.workspaces.map((w) => `<button data-a="ws" data-v="${w.id}" ${w.id === state.wsId ? 'aria-current="true"' : ""}>${logo(18, wsColor(w.id))}<span>${esc(w.name)}</span>${badge(state.unread.get("ws:" + w.id))}</button>`).join("")}
    <div class="sep"></div>
    ${isPm() ? `<button data-a="invite">${ic("users", "s")}<span>${esc(t("top.invite"))}</span></button>` : ""}
    ${ws ? `<button data-a="go" data-v="manage">${ic("edit", "s")}<span>${esc(t("top.manage"))}</span></button>` : ""}
    <button data-a="go" data-v="wsnew">${ic("plus", "s")}<span>${esc(t("top.new"))}</span></button>
  </div>`;
  return `<a class="brand" href="#workspaces" aria-label="${esc(t("top.brandLabel"))}">${logo(26)}<span>Puzzle</span></a>
    <div class="wsx"><button class="wsb" data-a="wsm" aria-expanded="${state.wsm}">${logo(18, ws ? wsColor(ws.id) : "#68756F")}<b>${esc(ws?.name || t("top.noWorkspace"))}</b>${ic("chevD", "s")}</button>${menu}</div>
    <nav class="nav" aria-label="${esc(t("nav.label"))}">${NAV.map((k) => `<a href="#${k}" ${cur === k ? 'aria-current="page"' : ""}>${esc(t("nav." + k))}${k === "chat" ? badge(team) : ""}</a>`).join("")}</nav>
    <div class="rt">
      ${acct("Google", googleOn() ? ["g", t("acct.googleOn")] : ["", t("acct.googleOff")])}
      ${acct("GitHub", { ok: ["g", t("common.connected")], again: ["y", t("acct.again")], none: ["", t("acct.none")] }[githubState()])}
      <button class="btn ln sm ctb" data-a="drw" data-v="ct" aria-expanded="${state.drw === "ct"}" aria-label="${esc(dm ? t("top.teamUnread", { n: dm }) : t("top.team"))}">${ic("users", "s")}<span>${esc(t("top.team"))}</span>${badge(dm)}</button>
      <a class="me" href="#settings" aria-label="${esc(t("top.meLabel", { name: nameOf(state.me) }))}">${av(state.me, "s")}<span>${esc(nameOf(state.me))}</span></a>
    </div>`;
}

// ───────── 팀원과 1:1 메시지 (FN-008, UI 설계서 4.2) ─────────
// 친구 추가·연락처 초대·차단은 v1.6.0에서 제외됐다(FN-005~007). 같은 워크스페이스 팀원만 보여 준다.

function teamHtml() {
  const dm = state.users.get(state.dmId), people = others(), left = people.filter((u) => hasLeft(u.id));
  const row = (u) => `<button class="wsrow" data-a="dm" data-v="${u.id}" aria-label="${esc(t(left.includes(u) ? "ct.readWith" : "ct.messageTo", { name: nameOf(u) }))}">${av(u)}<span class="t2"><b>${esc(nameOf(u))}</b></span>${badge(state.unread.get("dm:" + u.id))}${ic("chevR", "s")}</button>`;
  let body;
  if (dm) {
    body = `<div class="dmhd"><button class="btn tx" data-a="dm" data-v="">${ic("l", "s")}${esc(t("ct.back"))}</button><b>${esc(nameOf(dm))}</b></div>
      <div id="dm-conn">${connNote()}</div>
      <div class="msgs" id="dm-msgs" data-key="dm:${dm.id}" tabindex="0" aria-label="${esc(t("ct.dmWith", { name: nameOf(dm) }))}">${loadingHtml()}</div>
      ${hasLeft(dm.id) ? `<div class="note w drf">${ic("lock", "s")}<span class="t">${esc(t("ct.left"))}</span></div>` : `<form class="cbar drf" data-f="dm"><label class="sr" for="dm-input">${esc(t("chat.message"))}</label><input class="inp" id="dm-input" maxlength="2000" placeholder="${esc(t("chat.placeholder"))}" autocomplete="off"><button class="send" aria-label="${esc(t("chat.send"))}">${ic("send")}</button></form>`}`;
  } else {
    body = `<div class="drb">${people.length
      ? `<p class="sub">${esc(t("ct.hint"))}</p>${people.filter((u) => !left.includes(u)).map(row).join("")}${left.length ? `<h3 class="grp">${esc(t("ct.past"))}</h3><p class="sub m0">${esc(t("ct.pastHint"))}</p>${left.map(row).join("")}` : ""}`
      : empty(t("ct.empty"), t("ct.emptyHint"))}</div>`;
  }
  return `<header class="drh"><h2 id="dh" tabindex="-1">${esc(t("top.team"))}</h2><button class="ib s" data-a="drw" data-v="" aria-label="${esc(t("ct.close"))}">${ic("x")}</button></header>${body}`;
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
  if (state.wsId === wsId) { renderFab(); renderDrawer(); }
}

let cardPopTimer = 0;

function hideCardBanner() {
  clearTimeout(cardPopTimer);
  const el = $("#card-pop-wrap .card-pop");
  if (!el) return;
  el.inert = true;
  const out = move(el, { opacity: 0, transform: "scale(.6)" }, { duration: 160, easing: "ease-in", fill: "forwards" });
  if (out) out.onfinish = () => el.remove(); else el.remove();
}

function showCardBanner(ev) {
  const w = $("#card-pop-wrap");
  if (!w) return;
  clearTimeout(cardPopTimer);
  const detail = ev?.title ? `${t("ai.popTitle")} · ${ev.title}` : t("ai.newCard");
  w.innerHTML = `<button type="button" class="card-pop" data-a="openai"><span class="card-pop-dot" aria-hidden="true"></span><span class="card-pop-txt"><b>${esc(t("ai.popTitle"))}</b><span>${esc(ev?.title || t("ai.newCard"))}</span></span><span class="card-pop-go">${esc(t("ai.popOpen"))}</span></button>`;
  const live = $("#live");
  if (live) live.textContent = detail;
  cardPopTimer = setTimeout(hideCardBanner, 7000);
}

// SignalR ReceiveAiCardCreated 또는 재연결·탭 복귀 시 1회 최신 카드 목록을 동기화한다.
async function refreshCards(wsId, { notify = null } = {}) {
  if (!wsId || state.screen !== "app" || currentWs()?.done) return;
  let e = state.cards.get(wsId);
  if (!e) {
    e = { client: cardApi(wsId), count: 0 };
    state.cards.set(wsId, e);
  }
  try {
    const list = await e.client.list();
    const next = PuzzleCards.countWaiting(list);
    e.count = next;
    if (cardPanel?.wsId === wsId) cardPanel.view.sync(list);
    if (state.wsId === wsId) {
      showCount(next);
      renderFab();
      document.title = next ? `(${next}) Puzzle` : "Puzzle";
    }
    if (notify) showCardBanner(notify);
  } catch { /* 백그라운드 동기화 실패는 조용히 무시 */ }
}

function onAiCardCreated(ev) {
  const wsId = ev?.workspace_id || ev?.workspaceId;
  if (!wsId || state.screen !== "app") return;
  if (state.wsId && String(wsId).toLowerCase() === String(state.wsId).toLowerCase()) {
    refreshCards(state.wsId, { notify: ev });
  }
}

document.addEventListener("visibilitychange", () => {
  if (document.visibilityState === "visible" && state.screen === "app" && state.wsId) refreshCards(state.wsId);
});

// AI가 회의록이나 승인 카드를 만드는 동안 보여 준다(FN-019). 로그인 화면의 퍼즐이 맞춰지는 움직임을 작게 되풀이한다.
const workArt = () => `<span class="wk-b" aria-hidden="true">${LAND_PIECES.map((p, i) => `<svg viewBox="0 0 140 140" style="left:${((p[1] * 100 - 20) / 3).toFixed(2)}%;top:${((p[0] * 100 - 20) / 2).toFixed(2)}%;--x:${p[7]};--y:${p[8]};--r:${p[9]};--i:${i}"><path d="${piece(p[2])}" fill="${p[5]}" stroke="#fff" stroke-width="4"/></svg>`).join("")}</span>`;
const workHtml = () => `<div class="wk" role="status">${workArt()}<span class="t2"><b>${esc(t("ai.working"))}</b><span>${esc(t("ai.workingHint"))}</span></span></div>`;
const aiWorking = () => !!state.aiWork && state.aiWork === state.wsId;

function setAiWork(wsId, on) {
  if (on) state.aiWork = wsId; else if (state.aiWork === wsId) state.aiWork = "";
  renderFab();
  const box = $("#ai-work"), now = aiWorking();
  if (!box || now === !!box.dataset.on) return;
  // 아래 카드가 갑자기 튀지 않게 자리를 부드럽게 열고 닫는다.
  const from = box.offsetHeight;
  box.getAnimations().forEach((a) => a.cancel());
  if (now) { box.dataset.on = "1"; box.innerHTML = workHtml(); } else delete box.dataset.on;
  const clear = () => { if (!box.dataset.on) box.innerHTML = ""; };
  const a = move(box, [{ height: from + "px", opacity: now ? 0 : 1, overflow: "hidden" }, { height: (now ? box.offsetHeight : 0) + "px", opacity: now ? 1 : 0, overflow: "hidden" }], { duration: now ? 420 : 280 });
  if (a) a.onfinish = clear; else clear();
  if (!$("#cards")) aiDrawn = aiHtml();
}

// AI 창은 탭 두 개다(UI 설계서 S-07, S-08). 질문을 받는 서버가 생길 때까지 AI 물어보기는 입력을 막아 둔다(FN-022).
function aiHtml() {
  const e = state.cards.get(state.wsId), ask = state.aiTab === "ask";
  const body = e ? '<div id="cards"></div>'
    : currentWs() && !currentWs().done && e === undefined ? loadingHtml()
      : idleArt() + empty(t("ai.soon"), t("ai.soonHint"));
  const tab = (k, text) => `<button role="tab" id="ai-${k}" data-a="aitab" data-v="${k}" aria-selected="${state.aiTab === k}" tabindex="${state.aiTab === k ? 0 : -1}" aria-controls="ai-${k}-p">${text}</button>`;
  return `<header class="drh"><span>${logo(20)}</span><h2 id="dh" tabindex="-1">Puzzle AI</h2><button class="ib s" data-a="drw" data-v="" aria-label="${esc(t("ai.close"))}">${ic("x")}</button></header>
  <div class="tabs" role="tablist" aria-label="Puzzle AI">${tab("wait", esc(t("ai.waiting")) + (e ? ` <span id="card-n">${e.count}</span>` : ""))}${tab("ask", esc(t("ai.ask")))}</div>
  <div class="drb" id="ai-wait-p" role="tabpanel" aria-labelledby="ai-wait" ${ask ? "hidden" : ""}><div id="ai-work"${aiWorking() ? ' data-on="1"' : ""}>${aiWorking() ? workHtml() : ""}</div>${body}</div>
  <div class="askp" id="ai-ask-p" role="tabpanel" aria-labelledby="ai-ask" ${ask ? "" : "hidden"}><div class="drb">${soonNote(t("ai.askHint"))}
    <h3 class="grp">${esc(t("ai.askLabels"))}</h3><dl class="kv">${[["ok", "fixed"], ["wt", "wait"], ["", "talk"]].map(([c, k]) => `<dt><span class="pill ${c}">${esc(t("ai.st." + k))}</span></dt><dd>${esc(t("ai.st." + k + "D"))}</dd>`).join("")}</dl>
    <h3 class="grp">${esc(t("ai.askRules"))}</h3><ul class="plain">${["Me", "Src", "No"].map((k) => `<li>${esc(t("ai.ask" + k))}</li>`).join("")}</ul></div>
    <div class="drf">${off(`<div class="cbar"><label class="sr" for="ask-input">${esc(t("ai.askInput"))}</label><input class="inp" id="ask-input" placeholder="${esc(t("ai.askInput"))}"><button type="button" class="send" aria-label="${esc(t("ai.askSend"))}">${ic("send")}</button></div>`)}</div></div>`;
}

function mountCards() {
  const wsId = state.wsId, e = state.cards.get(wsId), box = $("#cards");
  if (!e || !box) return;
  cardPanel = { wsId, view: PuzzleCards.mount(box, {
    client: e.client, members: memberNames(wsId), toast, art: idleArt(),
    onCount: (n) => {
      e.count = n;
      showCount(n);
      renderFab();
    },
  }) };
}

function showCount(n) {
  const el = $("#card-n");
  if (!el || el.textContent === String(n)) return;
  const up = n > Number(el.textContent);
  el.textContent = n;
  move(el, [{ opacity: 0, transform: `translateY(${up ? 70 : -70}%)` }, {}], { duration: 320 });
}

let fabSeen = {}; // 마지막으로 보여 준 대기 수. 늘었을 때만 버튼을 흔든다.

function renderFab() {
  const fab = $("#fab"), on = state.drw === "ai", n = state.cards.get(state.wsId)?.count || 0, work = aiWorking();
  if (!fab) return;
  fab.classList.toggle("work", work);
  $("#drw").classList.toggle("work", work);
  fab.setAttribute("aria-expanded", String(on));
  fab.setAttribute("aria-label", on ? t("ai.close") : (n ? t("ai.openWaiting", { n }) : t("ai.open")) + (work ? ", " + t("ai.working") : ""));
  // 안의 조각을 새로 그리면 움직임이 끊기므로, 처음 한 번만 만들고 뒤에는 숫자만 바꾼다.
  if (!fab.firstChild) fab.innerHTML = `<span class="fab-p">${logo(32)}</span><span class="fab-w">${workArt()}</span><span class="fab-x">${ic("x")}</span><span class="fab-n"></span>`;
  const more = fabSeen.ws === state.wsId && n > fabSeen.n, slot = $(".fab-n", fab), html = badge(n);
  fabSeen = { ws: state.wsId, n };
  if (slot.innerHTML !== html) slot.innerHTML = html;
  if (!more || on) return;
  move($(".fab-p", fab), [{}, { transform: "rotate(-18deg) scale(1.1)" }, { transform: "rotate(13deg) scale(1.1)" }, { transform: "rotate(-6deg)" }, {}], { duration: 620, easing: "ease-in-out" });
  move(slot.firstChild, [{ transform: "scale(.2)" }, {}], { duration: 420, easing: "cubic-bezier(.18, .9, .24, 1.12)" });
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

let aiDrawn = ""; // AI 창에 마지막으로 그린 내용

function renderDrawer() {
  const d = $("#drw");
  if (!d) return;
  const draft = $("#dm-input")?.value, was = $("#dm-msgs")?.dataset.key, ct = state.drw === "ct";
  // 닫을 때는 자리를 그대로 둔다. 팀원 창과 AI 창을 오갈 때는 이전 자리에서 미끄러지지 않고 새 자리에서 펼친다.
  if (state.drw && d.classList.contains("ct") !== ct) {
    $("#app").classList.remove("drw-open");
    d.style.transition = "none";
    d.classList.toggle("ct", ct);
    d.getBoundingClientRect(); // 접힌 모습을 먼저 확정해야 펼치는 움직임이 보인다
    d.style.transition = "";
  }
  d.inert = !state.drw;
  // 카드를 고치는 중에 화면을 옮겨도 쓰던 내용이 남도록, 같은 워크스페이스면 다시 그리지 않는다.
  // 카드가 없는 AI 창도 내용이 같으면 그대로 둔다. 메뉴를 옮길 때마다 깜빡이지 않는다.
  const html = ct ? teamHtml() : state.drw ? aiHtml() : "";
  const keep = state.drw === "ai" && ($("#cards", d) ? cardPanel?.wsId === state.wsId : html === aiDrawn);
  if (state.drw && !keep) {
    cardPanel?.view.destroy();
    cardPanel = null;
    d.innerHTML = html;
    aiDrawn = ct ? "" : html;
    if (!ct) mountCards();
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
const cancelBtn = () => `<button type="button" class="btn gh" data-a="close">${esc(t("common.cancel"))}</button>`;

// 버튼을 누르는 동안 두 번 눌리지 않게 막고, 실패하면 창이나 알림에 이유를 보여 준다.
async function busy(btn, work) {
  if (btn?.disabled) return;
  if (btn) btn.disabled = true;
  try {
    await work();
  } catch (err) {
    if (!(err instanceof ApiError)) console.error(err);
    const text = err instanceof ApiError ? err.message : t("err.generic");
    const slot = $("#m-err");
    if (slot) slot.textContent = text; else if (state.screen === "app") toast(text);
  } finally {
    if (btn?.isConnected) btn.disabled = false;
  }
}

// ───────── 로그인 전, 초대 화면 ─────────

const loginUrl = (remember = false) => {
  const q = new URLSearchParams({ remember: String(remember) });
  if (["invite", "approve"].includes(state.view)) q.set("returnUrl", "/" + location.hash);
  return `/Account/Login?${q}`;
};
function loginPrompt() {
  openModal(
    t("login.keepTitle"),
    `<p class="sub">${esc(t("login.keepDesc"))}</p>`,
    `<button type="button" class="btn gh" data-a="close">${esc(t("common.cancel"))}</button><a class="btn ln" href="${loginUrl(false)}">${esc(t("login.keepSession"))}</a><a class="btn" href="${loginUrl(true)}">${esc(t("login.keepPersist"))}</a>`
  );
}
// 로그인 전에도 언어를 바꿀 수 있다. 로그인 뒤에는 서버 설정에 저장한다.
const langBtn = () => `<button type="button" class="btn gh sm" data-a="lang" data-v="${PuzzleI18n.other()}" lang="${PuzzleI18n.other()}" aria-label="${esc(t("lang.switchLabel"))}">${esc(t("lang.other"))}</button>`;
const outTop = () => `<header class="obtop"><a class="brand" href="#workspaces">${logo(26)}Puzzle</a><span class="sp"></span>${langBtn()}${state.screen === "app"
  ? `<span class="row">${av(state.me, "s")}${esc(nameOf(state.me))}</span><form method="post" action="/Account/Logout"><button class="btn gh sm">${esc(t("common.logout"))}</button></form>` : ""}</header>`;
const center = (title, d, b) => `<div class="obwrap">${outTop()}<main class="ob"><div class="cen"><section class="panel">${logo(40)}<h1 tabindex="-1">${esc(title)}</h1><p class="sub">${esc(d)}</p>${b}<p class="err" id="p-err" role="alert"></p></section></div></main></div>`;

const LAND = ["sc", "as", "dn"]; // 흩어진 기록 → AI가 맞춤 → 사람이 승인
// 퍼즐 조각: 줄, 칸, 모서리, 이름, 아이콘, 바탕색, 글자색, 흩어졌을 때의 가로·세로·기울기
const LAND_PIECES = [
  [0, 0, [0, 1, -1, 0], "chat", "chat", "#DCEBE4", "#1B2A24", "-52%", "-34%", "-14deg"],
  [0, 1, [0, -1, 1, -1], "meeting", "mic", "#1F5C4A", "#fff", "4%", "-58%", "9deg"],
  [0, 2, [0, 0, -1, 1], "doc", "doc", "#F4EAD3", "#1B2A24", "54%", "-24%", "16deg"],
  [1, 0, [1, -1, 0, 0], "calendar", "cal", "#B9852B", "#1B2A24", "-56%", "22%", "11deg"],
  [1, 1, [-1, 1, 0, 1], "issue", "code", "#E1EEE6", "#1B2A24", "-6%", "24%", "-10deg"],
  [1, 2, [1, 0, 0, -1], "approve", "check", "#1B2A24", "#fff", "52%", "22%", "-12deg"],
];

function vLogin() {
  const pieces = LAND_PIECES.map((p, i) => {
    const last = p[3] === "approve"; // 마지막 조각은 사람이 끼운다
    const face = `<svg viewBox="0 0 140 140"><path d="${piece(p[2])}" fill="${p[5]}" stroke="#fff" stroke-width="2.5" stroke-linejoin="round"/></svg><span class="lb" style="color:${p[6]}">${ic(p[4])}${esc(t("login.piece." + p[3]))}</span>`;
    return `<div class="pc${last ? " last" : ""}" style="left:${((p[1] * 100 - 20) / 3).toFixed(2)}%;top:${((p[0] * 100 - 20) / 2).toFixed(2)}%;--x:${p[7]};--y:${p[8]};--r:${p[9]};--d:${last ? 120 : i * 160}ms">${last ? `<div class="bob" data-a="place">${face}</div>` : face}</div>`;
  }).join("");
  return `<div class="land"><header class="lhd"><span class="brand">${logo(30)}Puzzle</span><span class="sp"></span>${langBtn()}</header><main class="hero"><div class="copy">
    <h1 tabindex="-1">${esc(t("login.title1"))}<br>${esc(t("login.title2"))}</h1>
    <p class="lead">${esc(t("login.lead"))}</p>
    <div class="row" style="gap:12px 16px"><button type="button" class="cta" data-a="login">${ic("login")}${esc(t("common.googleContinue"))}</button><span style="font-size:14px;color:var(--ink2)">${esc(t("login.firstTime"))}</span></div>
    <p class="note2" style="color:var(--ink2)">${ic("lock", "s")}<span>${esc(t("login.scope"))}</span></p></div>
    <div class="stage"><div class="boardw" aria-hidden="true"><div class="board" id="board"><div class="tray"></div><svg class="slot" viewBox="0 0 140 140"><path d="${piece(LAND_PIECES.at(-1)[2])}" fill="#DEE1E5" stroke="#8C929C" stroke-width="1.5" stroke-dasharray="5 5"/></svg>${pieces}<div class="glow"></div></div></div>
    <ol class="steps" id="lsteps" aria-label="${esc(t("login.steps"))}">${LAND.map((k, i) => `<li><span class="n">${i + 1}</span>${esc(t("login.step." + k))}</li>`).join("")}</ol><p class="lcap" id="lcap"></p><button type="button" class="btn ln" id="lbtn"></button></div></main></div>`;
}

let landTimer = 0, landSeen = null;

function landPhase(p) {
  clearTimeout(landTimer);
  landSeen?.disconnect();
  state.land = p;
  const board = $("#board"), btn = $("#lbtn"), now = LAND.indexOf(p);
  if (!board) return;
  board.classList.toggle("as", p === "as");
  board.classList.toggle("dn", p === "dn");
  board.classList.remove("hit");
  document.querySelectorAll("#lsteps li").forEach((li, i) => {
    li.className = i === now ? "on" : i < now ? "ok" : "";
    if (i === now) li.setAttribute("aria-current", "step"); else li.removeAttribute("aria-current");
  });
  $("#lcap").textContent = t("login.cap." + p);
  btn.dataset.a = p === "dn" ? "replay" : "place";
  btn.textContent = t(p === "dn" ? "login.replay" : "login.place");
}

// 로그인 화면을 그린 뒤 부른다. 언어를 바꿔 다시 그려도 맞춘 상태는 그대로 둔다.
function startLanding() {
  landPhase(state.land === "sc" && still() ? "as" : state.land);
  if (state.land !== "sc" || !$("#board")) return;
  // 퍼즐이 눈에 보일 때 맞추기 시작한다. 작은 화면이나 뒤에 열린 탭에서도 처음부터 볼 수 있다.
  landSeen = new IntersectionObserver((list) => {
    if (!list.some((e) => e.isIntersecting)) return;
    landSeen.disconnect();
    landTimer = setTimeout(() => landPhase("as"), 450);
  }, { threshold: .4 });
  landSeen.observe($("#board"));
}

const vLoginFail = () => {
  const again = `<button type="button" class="btn" data-a="login">${esc(t("login.relogin"))}</button>`;
  return state.arg === "expired" ? center(t("login.expiredTitle"), t("login.expiredDesc"), again) : center(t("login.failTitle"), t("login.failDesc"), again);
};

const toWs = () => `<a class="btn ln" href="#workspaces">${esc(t("common.toWorkspaces"))}</a>`;
const googleBtn = () => `<button type="button" class="btn" data-a="login">${ic("login", "s")}${esc(t("common.googleContinue"))}</button>`;
const copyRow = (id, value, label) => `<label class="fld">${esc(label)}<span class="copyrow"><input class="inp" id="${id}" readonly value="${esc(value)}"><button type="button" class="btn ln" data-a="copy" data-v="${id}">${esc(t("common.copyLink"))}</button></span></label>`;

function vInvite() {
  if (!UUID.test(state.arg)) return center(t("invite.badTitle"), t("invite.badDesc"), toWs());
  if (state.screen !== "app") return center(t("invite.title"), t("invite.needLogin"), googleBtn());
  const r = state.joinReq;
  if (!r) return center(t("invite.title"), t("invite.requestDesc"), `<button class="btn" data-a="join">${esc(t("invite.request"))}</button>`);
  if (r.kind === "missing") return center(t("invite.badTitle"), t("invite.badDesc"), toWs());
  if (r.kind === "closed") return center(t("invite.closedTitle"), t("invite.closedDesc"), `<div class="acts"><button class="btn" data-a="newlink">${esc(t("invite.newLink"))}</button>${toWs()}</div>`);
  const url = `${location.origin}/#approve/${r.kind}/${r.id}`;
  const link = copyRow("rq", url, t("invite.approveLink"));
  return r.kind === "join"
    ? center(t("invite.waitTitle"), t("invite.waitDesc"), `${link}<div class="acts"><button class="btn" data-a="joined">${esc(t("invite.checkJoined"))}</button>${toWs()}</div>`)
    : center(t("invite.linkRequestedTitle"), t("invite.linkRequestedDesc"), `${link}<div class="acts">${toWs()}</div>`);
}

function vApprove() {
  const [kind, id] = state.arg.split("/");
  if (!["join", "link"].includes(kind) || !UUID.test(id || "")) return center(t("approve.badTitle"), t("approve.badDesc"), toWs());
  if (state.screen !== "app") return center(t("approve.loginTitle"), t("approve.loginDesc"), googleBtn());
  if (state.newLink) return center(t("approve.newLinkTitle"), t("approve.newLinkDesc"), `${copyRow("nl", state.newLink, t("common.inviteLink"))}<div class="acts">${toWs()}</div>`);
  return kind === "join"
    ? center(t("approve.joinTitle"), t("approve.joinDesc"), `<div class="acts"><button class="btn" data-a="approve">${esc(t("approve.approve"))}</button>${toWs()}</div>`)
    : center(t("approve.linkTitle"), t("approve.linkDesc"), `<div class="acts"><button class="btn" data-a="approve">${esc(t("approve.makeLink"))}</button>${toWs()}</div>`);
}

function vWorkspaces() {
  const row = (w, sub, go) => `<button class="wsrow" data-a="ws" data-v="${w.id}">${logo(38, w.done ? "#68756F" : wsColor(w.id))}<span class="t2"><b>${esc(w.name)}</b>${sub ? `<span>${esc(sub)}</span>` : ""}</span>${badge(state.unread.get("ws:" + w.id))}<span class="go">${esc(go)} ${ic("chevR", "s")}</span></button>`;
  return `<div class="obwrap">${outTop()}<main class="ob"><div class="obin"><h1 tabindex="-1">${esc(t("ws.title"))}</h1><p style="color:var(--ink2)">${esc(t("ws.desc"))}</p><div class="obg">
    <section class="panel"><h2>${esc(t("ws.joined"))}</h2>${state.workspaces.map((w) => row(w, "", t("ws.enter"))).join("") || `<p class="sub">${esc(t("ws.none"))}</p>`}<div class="acts"><a class="btn ln" href="#wsnew">${ic("plus", "s")}${esc(t("ws.create"))}</a></div></section>
    <div class="stack"><section class="panel"><h2>${esc(t("ws.byLink"))}</h2><p class="sub">${esc(t("ws.byLinkDesc"))}</p><form data-f="paste-invite" novalidate>${field("pi", t("common.inviteLink"), `<input class="inp" id="pi" autocomplete="off" placeholder="${esc(location.origin)}/#invite/…">`)}<div class="acts"><button class="btn ln">${esc(t("ws.openLink"))}</button></div></form></section>
    ${state.archives.length ? `<section class="panel"><h2>${esc(t("ws.done"))}</h2><p class="sub">${esc(t("ws.doneDesc"))}</p>${state.archives.map((w) => row(w, w.category, t("ws.view"))).join("")}</section>` : ""}</div>
  </div></div></main></div>`;
}

const vWsNew = () => `<div class="obwrap">${outTop()}<main class="ob"><div class="obin" style="max-width:620px"><h1 tabindex="-1">${esc(t("wsnew.title"))}</h1><p style="color:var(--ink2)">${esc(t("wsnew.desc"))}</p>
  <form class="panel" data-f="ws-create" novalidate><div class="stack">
    ${field("wn", t("wsnew.name"), `<input class="inp" id="wn" maxlength="50" placeholder="${esc(t("wsnew.namePlaceholder"))}" autocomplete="off">`)}
    ${field("wr", t("wsnew.repo"), `<input class="inp" id="wr" type="url" maxlength="500" placeholder="${esc(t("common.repoPlaceholder"))}" autocomplete="off">`)}
  </div><p class="err" id="p-err" role="alert"></p><div class="mact"><a class="btn gh" href="#workspaces">${esc(t("common.cancel"))}</a><button class="btn">${esc(t("wsnew.submit"))}</button></div></form></div></main></div>`;

// ───────── 본문 화면 ─────────

const doneNote = () => currentWs()?.done ? `<div style="padding:12px 28px 0"><div class="note">${ic("lock", "s")}<span class="t">${esc(t("view.doneNote"))}</span>${currentWs().pm ? `<button type="button" class="btn ln sm" data-a="reopen">${esc(t("ws.reopen"))}</button>` : ""}</div></div>` : "";
const soon = (name) => () => doneNote() + head(t("nav." + name)) + `<div class="body">${empty(t("view.soon", { title: t("nav." + name) }), t("soon." + name))}</div>`;

function vChat() {
  const ws = currentWs();
  if (!ws) return head(t("nav.chat")) + `<div class="body">${empty(t("chat.noWorkspace"), t("chat.noWorkspaceHint"), `<a class="btn sm" href="#wsnew">${esc(t("ws.create"))}</a><a class="btn ln sm" href="#workspaces">${esc(t("ws.byLink"))}</a>`)}</div>`;
  const repo = ws.repositoryUrl ? `<a class="repo-link" href="${esc(ws.repositoryUrl)}" target="_blank" rel="noopener">${ic("code", "s")}${esc(ws.repositoryUrl.replace(/^https?:\/\//i, ""))}<span class="sr">${esc(t("common.newTab"))}</span></a>` : "";
  return doneNote() + head(t("nav.chat"), "", repo + `<button class="btn ln" data-a="dm" data-v="">${esc(t("chat.dm"))}</button>`) + `<div class="cgrid"><section class="ccol" aria-label="${esc(t("nav.chat"))}">
    ${ws.done ? "" : `<div id="conn" style="flex:none">${connNote()}</div>`}
    <div class="msgs" id="msgs" data-key="ws:${ws.id}" tabindex="0" aria-label="${esc(t("chat.content"))}">${loadingHtml()}</div>
    ${ws.done ? "" : `<div class="cmp"><form class="cbar" data-f="chat"><button type="button" class="ib clip" data-a="attach" aria-disabled="true" aria-label="${esc(t("chat.file"))}" title="${esc(t("chat.fileSoon"))}">${ic("clip")}</button><label class="sr" for="chat-input">${esc(t("chat.message"))}</label><input class="inp" id="chat-input" maxlength="2000" placeholder="${esc(t("chat.placeholder"))}" autocomplete="off"><button class="send" aria-label="${esc(t("chat.send"))}">${ic("send")}</button></form></div><div class="dropz" aria-hidden="true">${ic("clip")}<b>${esc(t("chat.fileSoon"))}</b><span>${esc(t("chat.fileRule"))}</span></div>`}
  </section></div>`;
}

// ───────── 회의 (FN-012~017, UI 설계서 S-09)와 외부 게스트 (FN-046, S-10) ─────────
// 회의 서버가 아직 없다. 화면 모양만 두고 입력과 버튼은 막아 둔다. 가짜 회의나 자막은 넣지 않는다.

const MEET = ["book", "live", "after"];
const blank = (k) => `<p class="blank">${esc(t(k))}</p>`;
const panel = (k, body) => `<section class="panel"><h2>${esc(t(k))}</h2>${body}</section>`;

// 이번 달 달력. 일정이 생기면 날짜 아래에 점(시간 일정)과 띠(종일)를 그린다.
function monthHtml() {
  const now = new Date(), y = now.getFullYear(), m = now.getMonth(), fmt = (o, d) => new Intl.DateTimeFormat(PuzzleI18n.lang, o).format(d);
  const cells = [...Array(new Date(y, m, 1).getDay()).fill(""), ...Array.from({ length: new Date(y, m + 1, 0).getDate() }, (_, i) => i + 1)];
  while (cells.length % 7) cells.push("");
  const weeks = Array.from({ length: cells.length / 7 }, (_, i) => cells.slice(i * 7, i * 7 + 7));
  return `<table class="mon num"><caption>${esc(fmt({ year: "numeric", month: "long" }, now))}</caption><thead><tr>${weeks[1].map((d) => `<th scope="col">${esc(fmt({ weekday: "short" }, new Date(y, m, d)))}</th>`).join("")}</tr></thead>
    <tbody>${weeks.map((w) => `<tr>${w.map((d) => `<td ${d === now.getDate() ? 'aria-current="date"' : ""}>${d && `<span>${d}</span>`}</td>`).join("")}</tr>`).join("")}</tbody></table>
    <p class="lgd"><span><i class="pt"></i>${esc(t("meet.dot"))}</span><span><i class="bd"></i>${esc(t("meet.band"))}</span></p>`;
}

function meetBook() {
  const people = (state.members.get(state.wsId) || []).filter((m) => m.id !== state.me.id);
  const form = `<div class="fg two">
    <div class="w">${field("mt", t("meet.title"), '<input class="inp" id="mt" maxlength="200">')}</div>
    <div class="w">${field("md", t("meet.date"), '<input class="inp" id="md" type="date">')}</div>
    ${field("ms", t("meet.start"), '<input class="inp" id="ms" type="time">')}${field("me", t("meet.end"), '<input class="inp" id="me" type="time">')}</div>
    <fieldset class="pick"><legend>${esc(t("meet.people"))}</legend><div class="cks">${people.map((m) => `<label class="ck"><input type="checkbox" value="${m.id}">${esc(nameOf(m))}</label>`).join("") || blank("meet.noPeople")}</div></fieldset>
    <div class="acts"><button type="button" class="btn">${esc(t("meet.book"))}</button></div>`;
  const guest = `<p class="sub">${esc(t("guest.linkHint"))}</p>${off(`${field("gx", t("guest.until"), '<input class="inp" id="gx" type="datetime-local">')}<div class="acts"><button type="button" class="btn ln">${esc(t("guest.make"))}</button><button type="button" class="btn gh">${esc(t("guest.cancel"))}</button></div>`)}`;
  return `<div class="setg">${panel("meet.bookTitle", `<p class="sub">${esc(t("meet.bookHint"))}</p>${off(form)}`)}
    <div class="stack">${panel("meet.list", blank("meet.listEmpty"))}${panel("guest.link", guest)}</div></div>`;
}

const meetLive = () => `<section class="panel mbar"><span class="t2"><b>${esc(t("meet.none"))}</b><span>${esc(t("meet.notice"))}</span></span>
    ${off(`<div class="row"><button type="button" class="btn">${ic("mic", "s")}${esc(t("meet.begin"))}</button>${["mute", "leave", "finish"].map((k) => `<button type="button" class="btn ln">${esc(t("meet." + k))}</button>`).join("")}</div>`)}</section>
  <div class="mgrid"><div class="stack">${panel("meet.who", blank("meet.whoEmpty"))}${panel("meet.caption", blank("meet.captionEmpty"))}</div>
    <div class="stack">${panel("meet.cal", `<p class="sub">${esc(t("meet.calHint"))}</p>${monthHtml()}`)}
    ${panel("meet.notes", `<dl class="kv">${["todo", "decision", "summary"].map((k) => `<dt>${esc(t("meet." + k))}</dt><dd class="mut">${esc(t("meet.notesEmpty"))}</dd>`).join("")}</dl>`)}</div></div>`;

const meetAfter = () => panel("meet.afterTitle", `<ol class="flow">${[1, 2, 3, 4, 5].map((n) => `<li><b>${esc(t(`meet.s${n}`))}</b><span>${esc(t(`meet.s${n}D`))}</span></li>`).join("")}</ol>`);

function vMeetings() {
  if (!currentWs()) return vChat();
  return doneNote() + head(t("nav.meetings")) + `<div class="body"><div class="stack">${soonNote(t("soon.meetings"))}
    <div class="seg" role="group" aria-label="${esc(t("meet.view"))}">${MEET.map((k) => `<button data-a="meet" data-v="${k}" aria-pressed="${state.meet === k}">${esc(t("meet.v." + k))}</button>`).join("")}</div>
    ${{ book: meetBook, live: meetLive, after: meetAfter }[state.meet]()}</div></div>`;
}

// 게스트는 로그인하지 않고 들어온다. 링크 주소의 형식은 서버가 정해지면 맞춘다.
const vGuest = () => center(t("guest.title"), t("guest.desc"), `${soonNote(t("guest.soon"))}${off(`<div class="stack">
  ${field("gn", t("guest.name"), '<input class="inp" id="gn" maxlength="50">')}
  ${field("gl", t("guest.lang"), '<select class="inp" id="gl"><option value="ko">한국어</option><option value="en">English</option></select>')}</div>
  <p class="note2">${ic("mic", "s")}<span>${esc(t("meet.notice"))}</span></p><div class="acts"><button type="button" class="btn">${esc(t("guest.enter"))}</button></div>`)}`);

function activitiesHtml(feed) {
  if (!feed || feed.loading) return loadingHtml();
  if (feed.error) return empty(t("lib.loadFail"), feed.error, `<button class="btn ln sm" data-a="activities">${esc(t("common.retry"))}</button>`);
  if (!feed.repository) return empty(t("lib.noRepo"), t("lib.noRepoHint"), `<a class="btn sm" href="#manage">${esc(t("manage.repo"))}</a>`);
  if (!feed.items.length) return empty(t("lib.empty"), t("lib.emptyHint"));
  return `<div class="stack">${feed.items.map((item) => `
    <a class="repo-card" href="${esc(item.url)}" target="_blank" rel="noopener">
      <span class="row gap"><span class="pill">${esc(t("lib." + item.type))}</span><code>${esc(item.ref)}</code>
        <span class="repo-name" title="${esc(item.title)}">${esc(item.title)}</span></span>
      <span class="repo-meta">${esc(item.author || t("lib.unknown"))}
        <span class="pill" style="overflow-wrap:anywhere">${esc(item.branch || t("lib.defaultBranch"))}</span>
        <time datetime="${esc(item.occurredAt)}">${esc(PuzzleI18n.date(new Date(item.occurredAt)))}</time></span>
      <span class="sr">${esc(t("common.newTab"))}</span>
    </a>`).join("")}</div>`;
}

const libDocs = () => `${soonNote(t("lib.docsSoon"))}${off(`<div class="fg find"><div class="w">${field("dq", t("lib.docsSearch"), '<input class="inp" id="dq" type="search">')}</div>${field("df", t("lib.from"), '<input class="inp" id="df" type="date">')}${field("dt", t("lib.to"), '<input class="inp" id="dt" type="date">')}</div>`)}
  ${empty(t("lib.docsEmpty"), t("lib.docsSoonHint"))}`;
const libFiles = () => `${soonNote(t("lib.filesSoon"))}${off(`<button type="button" class="btn">${ic("plus", "s")}${esc(t("lib.upload"))}</button>`)}
  ${empty(t("lib.filesEmpty"), t("lib.filesSoonHint"))}<p class="sub m0">${esc(t("lib.filesRule"))}</p>`;

function vLibrary() {
  if (!currentWs()) return vChat();
  const github = state.lib === "github", feed = state.activities;
  const controls = github ? `<select id="lib-branch" class="inp" style="width:auto;max-width:100%" aria-label="${esc(t("lib.branch"))}">
    <option value="">${esc(t("lib.allBranches"))}</option>
    ${(feed?.branches || []).map((b) => `<option value="${esc(b)}"${feed.branch === b ? " selected" : ""}>${esc(b)}</option>`).join("")}
    </select><button class="btn ln sm" data-a="activities" ${feed?.loading ? "disabled" : ""}>${esc(t("lib.refresh"))}</button>` : "";
  return doneNote() + head(t("nav.library")) + `<div class="body"><div class="row gap" style="gap:12px;flex-wrap:wrap">
    <div class="seg" role="group" aria-label="${esc(t("lib.kind"))}">${["docs", "github", "files"].map((k) => `<button data-a="lib" data-v="${k}" aria-pressed="${state.lib === k}">${esc(t("lib." + k))}</button>`).join("")}</div>
    ${controls}</div>
    <div id="lib" aria-live="polite" style="margin-top:14px">${github ? activitiesHtml(feed) : `<div class="stack">${state.lib === "docs" ? libDocs() : libFiles()}</div>`}</div></div>`;
}

async function loadActivities(branch = "") {
  const ws = currentWs();
  if (!ws) return;
  const feed = { branch, branches: state.activities?.branches || [], loading: true };
  state.activities = feed;
  renderView();
  try {
    const query = branch ? "?branch=" + encodeURIComponent(branch) : "";
    Object.assign(feed, await api(`/api/workspaces/${ws.id}/github/activities${query}`));
  } catch (err) {
    feed.error = err.message;
  }
  feed.loading = false;
  if (state.activities === feed && state.view === "library" && state.lib === "github") renderView();
}

// 워크스페이스 AI 제공자 (FN-042, SET-01). PM만 정한다. 개발 중에는 로컬 AI만 쓰고 외부 AI로 자동으로 바꾸지 않는다.
// 외부 제공자는 배포 전에 API 키로 시험한 뒤 연다(SET-07 보류). 지금 서버도 local_pc2/qwen4만 받는다.
const AI_PROVIDERS = ["local_pc2", "chatgpt", "claude", "gemini", "school"];
const aiName = (p) => AI_PROVIDERS.includes(p) ? t("aiProvider." + p) : p;

function aiRowHtml(ws) {
  const row = (desc, side = "") => `<div class="acc"><span class="t2"><b>${esc(t("set.aiProvider"))}</b><span>${esc(desc)}</span></span>${side}</div>`;
  if (!ws.done && !state.pm.has(ws.id)) return row(t("common.loading"));
  const cfg = state.ai.get(ws.id);
  if (!isPm() || !cfg) return row(t("set.aiPmOnly"));
  return row(`${aiName(cfg.provider)} · ${cfg.model}`,
    `<span class="pill ${cfg.configured ? "ok" : ""}">${esc(t(cfg.configured ? "set.aiSaved" : "set.aiDefault"))}</span><button class="btn ln sm" data-a="aiedit" aria-label="${esc(t("set.aiChangeLabel"))}">${esc(t("set.aiChange"))}</button>`);
}

function aiModal() {
  const opts = AI_PROVIDERS.map((p) => {
    const on = p === "local_pc2";
    return `<label class="ck${on ? "" : " off"}"><input type="radio" name="aip" value="${p}" ${on ? "checked" : "disabled"}><span>${esc(aiName(p))}${on ? " · qwen4" : ` <span class="pill">${esc(t("aiModal.later"))}</span>`}</span></label>`;
  }).join("");
  openModal(t("set.aiProvider"), `<p class="sub">${esc(t("aiModal.desc"))}</p><fieldset class="pick"><legend class="sr">${esc(t("set.aiProvider"))}</legend>${opts}</fieldset>`,
    cancelBtn() + `<button class="btn">${esc(t("common.save"))}</button>`, "ai");
}

function vSettings() {
  const ws = currentWs(), gh = githubState(), lang = state.settings?.language;
  return doneNote() + head(t("nav.settings")) + `<div class="body"><div class="setg">
    <section class="panel"><h2>${esc(t("set.account"))}</h2><div class="acc">${av(state.me)}<span class="t2"><b>${esc(nameOf(state.me))}</b><span>${esc(state.me.login)}</span></span></div>
      <div class="acc"><span class="t2"><b>${esc(t("common.logout"))}</b><span>${esc(t("set.logoutDesc"))}</span></span><form method="post" action="/Account/Logout"><button class="btn ln sm">${esc(t("common.logout"))}</button></form></div>
      <div class="acc"><span class="t2"><b>${esc(t("set.quit"))}</b><span>${esc(t("set.quitDesc"))}</span></span><button class="btn ln sm" style="color:var(--redT)" data-a="quit">${esc(t("set.quitButton"))}</button></div></section>
    <section class="panel"><h2>${esc(t("set.external"))}</h2><p class="sub">${esc(t("set.externalDesc"))}</p>
      <div class="acc"><span class="t2"><b>${esc(t("set.google"))}</b><span>${esc(t(googleOn() ? "set.googleOn" : "set.googleOff"))}</span></span>${googleOn()
        ? `<button class="btn ln sm" data-a="gunlink" aria-label="${esc(t("set.googleUnlinkLabel"))}">${esc(t("set.unlink"))}</button>`
        : `<form method="post" action="/api/me/vault/google/connect"><button class="btn sm" aria-label="${esc(t("set.googleLinkLabel"))}">${esc(t("set.link"))}</button></form>`}</div>
      <div class="acc"><span class="t2"><b>GitHub</b><span>${esc(gh === "none" ? t("set.githubNone") : gh === "again" ? t("set.githubAgain") : t("set.githubOn", { name: state.github.username || "" }))}</span></span>${gh === "ok" ? `<button class="btn ln sm" data-a="unlink" aria-label="${esc(t("set.unlinkLabel"))}">${esc(t("set.unlink"))}</button>` : `<a class="btn sm" href="/Account/Link/GitHub">${esc(t(gh === "again" ? "set.relink" : "set.link"))}</a>`}</div></section>
    <section class="panel"><h2>${esc(t("set.lang"))}</h2><p class="sub">${esc(t("set.langDesc"))}</p>${lang ? `<div class="seg" role="group" aria-label="${esc(t("set.lang"))}">${[["ko", "한국어"], ["en", "English"]].map(([k, label]) => `<button data-a="lang" data-v="${k}" lang="${k}" aria-pressed="${lang === k}">${label}</button>`).join("")}</div>` : `<p class="sub m0">${esc(t("set.loadFail"))} <button class="btn tx" data-a="settings">${esc(t("common.retry"))}</button></p>`}</section>
    ${ws ? `<section class="panel"><h2>${esc(t("set.workspace"))}</h2>${aiRowHtml(ws)}<div class="acc"><span class="t2"><b>${esc(t("set.manage"))}</b><span>${esc(ws.name)}</span></span><a class="btn ln sm" href="#manage">${esc(t("set.manageOpen"))}</a></div></section>` : ""}
  </div></div>`;
}

function vManage() {
  const ws = currentWs();
  if (!ws) return vChat();
  const list = state.members.get(ws.id), pm = isPm(), known = state.pm.has(ws.id);
  const members = list === undefined ? loadingHtml()
    : list === null ? empty(t("manage.membersFail"), t("err.serverDesc"), `<button class="btn ln sm" data-a="wsinfo">${esc(t("common.retry"))}</button>`)
      : list.map((m) => { const me = m.id === state.me.id; return `<div class="li">${av(m)}<span class="t2"><b>${esc(nameOf(m))}${me ? esc(t("common.meSuffix")) : ""}</b></span>${me && pm ? `<span class="pill co">PM</span>` : !me && pm ? `<button class="btn gh sm" data-a="pmgive" data-v="${m.id}" aria-label="${esc(t("manage.pmGiveLabel", { name: nameOf(m) }))}">${esc(t("manage.pmGive"))}</button>` : ""}</div>`; }).join("");
  const repo = `<section class="panel"><h2>${esc(t("manage.repo"))}</h2><form data-f="repo" novalidate>${field("rp", t("manage.repoAddress"), `<input class="inp" id="rp" type="url" maxlength="500" value="${esc(ws.repositoryUrl || "")}" placeholder="${esc(t("common.repoPlaceholder"))}" autocomplete="off">`)}<p class="sub" style="margin:8px 0 0">${esc(t("manage.repoHint"))}</p><div class="acts"><button class="btn ln">${esc(t("common.save"))}</button></div></form></section>`;
  const right = ws.done ? "" : `<div class="stack">${pm ? `<section class="panel"><h2>${esc(t("manage.joinRequests"))}</h2><p class="sub">${esc(t("manage.joinRequestsDesc"))}</p><form data-f="paste-approve" novalidate>${field("pa", t("manage.approveLink"), `<input class="inp" id="pa" autocomplete="off" placeholder="${esc(location.origin)}/#approve/…">`)}<div class="acts"><button class="btn ln">${esc(t("manage.check"))}</button></div></form></section>`
    : known ? `<section class="panel"><h2>${esc(t("manage.perm"))}</h2><p class="sub m0">${esc(t("manage.permDesc"))}</p></section>` : ""}${repo}${pm ? `<section class="panel"><h2>${esc(t("manage.finish"))}</h2><p class="sub">${esc(t("manage.finishDesc"))}</p><button class="btn ln" data-a="finish">${esc(t("manage.finishButton"))}</button></section>` : ""}</div>`;
  return doneNote() + head(t("manage.title"), ws.name, pm ? `<button class="btn" data-a="invite">${ic("users", "s")}${esc(t("top.invite"))}</button>` : "")
    + `<div class="body"><div class="setg"><section class="panel"><h2>${esc(list ? t("manage.membersCount", { n: list.length }) : t("manage.members"))}</h2>${members}</section>${right}</div></div>`;
}

const VIEWS = {
  chat: vChat,
  meetings: vMeetings,
  calendar: soon("calendar"),
  goals: soon("goals"),
  library: vLibrary,
  settings: vSettings,
  manage: vManage,
};
const FULL = { workspaces: vWorkspaces, wsnew: vWsNew, invite: vInvite, approve: vApprove, guest: vGuest };

// ───────── 그리기와 주소 ─────────

function render() {
  const root = $("#root");
  if (state.screen === "loading") root.innerHTML = `<div class="screen-center" role="status"><span class="spin lg"></span><span class="sr">${esc(t("common.loading"))}</span></div>`;
  else if (state.screen === "error") root.innerHTML = center(t("err.serverTitle"), t("err.serverDesc"), `<button class="btn" data-a="boot">${esc(t("common.retry"))}</button>`);
  else if (state.screen === "out") {
    root.innerHTML = state.view === "invite" ? vInvite() : state.view === "approve" ? vApprove() : state.view === "guest" ? vGuest() : state.view === "loginfail" ? vLoginFail() : vLogin();
    startLanding();
  }
  else if (FULL[state.view]) root.innerHTML = FULL[state.view]();
  else {
    if (!$("#app")) root.innerHTML = `<div class="app" id="app"><header class="side" id="top"></header><main class="main"><div id="view" style="flex:1;min-height:0;display:flex;flex-direction:column"></div></main><section class="drw" id="drw" role="dialog" aria-labelledby="dh" inert></section><button class="fab" id="fab" data-a="drw" data-v="ai"></button></div>`;
    renderTop();
    renderView();
    renderDrawer();
  }
}

// 언어를 바꾼 뒤 열려 있는 화면을 새 언어로 다시 그린다. 쓰던 글과 포커스는 renderView가 지킨다.
function rerenderAll() {
  if (state.screen !== "app" || FULL[state.view]) {
    const focus = selectorOf(document.activeElement || document.body);
    render();
    if (focus) $(focus)?.focus();
    return;
  }
  renderTop();
  renderView();
  // AI 창의 카드는 고치던 내용을 지키려고 다시 그리지 않는다. 팀원 창만 새로 그린다.
  if (state.drw === "ct") renderDrawer(); else renderFab();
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
  state.activities = null;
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
  if (state.view === "library" && state.lib === "github") loadActivities();
}

const go = (h) => { if (location.hash === "#" + h) route(); else location.hash = h; };

function enterWs(id) {
  state.wsId = id;
  state.wsm = false;
  if (!currentWs()?.done) try { localStorage.setItem("puzzle.ws", id); } catch { /* 저장소를 쓸 수 없음 */ }
  go(Object.hasOwn(FULL, state.view) || currentWs()?.done ? "chat" : state.view);
}

// ───────── 초대 ─────────

const inviteUrl = (id) => `${location.origin}/#invite/${id}`;

function inviteModal() {
  const inv = state.invites.get(state.wsId);
  openModal(t("top.invite"), `<p class="sub">${esc(t("inviteModal.desc"))}</p>${inv
    ? `${copyRow("il", inviteUrl(inv.id), t("common.inviteLink"))}<p class="sub" style="margin:8px 0 0">${esc(t("inviteModal.until", { date: PuzzleI18n.until(new Date(inv.expires)) }))}</p>`
    : field("iv", t("inviteModal.period"), `<select class="inp" id="iv"><option value="1">${esc(t("inviteModal.h24"))}</option><option value="3" selected>${esc(t("inviteModal.d3"))}</option><option value="7">${esc(t("inviteModal.d7"))}</option></select>`)}`,
  inv ? `<button type="button" class="btn gh" style="color:var(--redT)" data-a="invite-cancel">${esc(t("inviteModal.cancelLink"))}</button><button type="button" class="btn" data-a="close">${esc(t("common.close"))}</button>` : cancelBtn() + `<button class="btn">${esc(t("inviteModal.make"))}</button>`, inv ? "" : "invite");
}

async function requestInvite(link) {
  const id = state.arg.match(UUID)[0];
  try {
    const res = await api(`/api/invites/${id}/${link ? "reissue" : "join"}-requests`, { method: "POST" });
    state.joinReq = { kind: link ? "link" : "join", id: res.request_id };
  } catch (err) {
    if (err.status === 404) state.joinReq = { kind: "missing" };
    else if (err.status === 409 && !link) state.joinReq = { kind: "closed" };
    else if (err.status === 409) throw new ApiError(409, "", t("invite.reissueBlocked"));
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
  if (!mine.length) throw new ApiError(403, "", t("approve.pmOnly"));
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
    return toast(who ? t("approve.doneName", { name: nameOf(who) }) : t("approve.done"));
  }
  throw new ApiError(409, "", t("approve.none"));
}

// ───────── 누르기, 입력, 보내기 ─────────

const ACTIONS = {
  boot,
  go: (v) => go(v),
  login: () => loginPrompt(),
  place() {
    if (state.land === "dn") return;
    const bob = $(".bob"), from = getComputedStyle(bob).transform;
    landPhase("dn");
    move(bob, [{ transform: from }, { transform: "none" }], { duration: 400 }); // 떠 있던 자리에서 튀지 않고 이어서 들어간다
    $("#board").classList.add("hit"); // 테두리는 직접 끼웠을 때만 빛난다
    $("#live").textContent = t("login.cap.dn");
  },
  replay() {
    if (still()) return landPhase("as");
    landPhase("sc");
    landTimer = setTimeout(() => landPhase("as"), 1350);
  },
  openai() { hideCardBanner(); ACTIONS.aitab("wait"); if (state.drw !== "ai") ACTIONS.drw("ai"); },
  close: closeModal,
  recon: () => connectHub(),
  reload: (v) => loadThread(v),
  settings: () => loadSettings(),
  wsinfo: () => loadWsInfo(state.wsId),
  activities: () => loadActivities(state.activities?.branch),
  ws: (v) => enterWs(v),
  wsm() { state.wsm = !state.wsm; renderTop(); },
  drw(v) {
    const was = state.drw;
    state.drw = v === was ? "" : v;
    renderTop();
    renderDrawer();
    if (state.drw) {
      $("#dh").focus();
      if (state.drw === "ct") loadMates();
      if (state.drw === "ai") {
        move($("#drw .drh svg"), [{ transform: "rotate(-120deg) scale(.3)" }, {}], { duration: 560, delay: 120, fill: "backwards", easing: "cubic-bezier(.18, .9, .24, 1.12)" });
        cardPanel?.view.enter();
      }
      openThreads().filter((k) => k.startsWith("dm:")).forEach((k) => { state.unread.delete(k); loadThread(k); });
      renderTop();
    } else (was === "ct" ? $(".ctb") : $("#fab"))?.focus();
  },
  // 고치던 카드가 남도록 창을 다시 그리지 않고 탭만 바꾼다.
  aitab(v) {
    state.aiTab = v;
    for (const k of ["wait", "ask"]) {
      const b = $("#ai-" + k);
      if (!b) return;
      b.setAttribute("aria-selected", String(k === v));
      b.tabIndex = k === v ? 0 : -1;
      $(`#ai-${k}-p`).hidden = k !== v;
    }
    if (!$("#cards")) aiDrawn = aiHtml();
  },
  attach: () => toast(t("chat.fileSoon")),
  meet(v) { state.meet = v; renderView(); $(".body").scrollTop = 0; },
  // D-9: PM이 완료한 워크스페이스를 다시 진행 중으로 돌린다.
  reopen: (v, b) => busy(b, async () => {
    const id = state.wsId;
    await api(`/api/workspaces/${id}/reopen`, { method: "POST" });
    await loadWorkspaces();
    state.pm.delete(id);
    state.members.delete(id);
    enterWs(id);
    toast(t("ws.reopened"));
  }),
  dm: (v) => openDm(v),
  lib(v) {
    state.lib = v;
    if (v === "github") loadActivities(state.activities?.branch);
    else renderView();
  },
  async copy(v) {
    const input = $("#" + v);
    try {
      await navigator.clipboard.writeText(input.value);
      toast(t("common.linkCopied"));
    } catch {
      input.select();
      toast(t("common.linkSelected"));
    }
  },
  join: (v, b) => pageBusy(b, () => requestInvite(false)),
  newlink: (v, b) => pageBusy(b, () => requestInvite(true)),
  approve: (v, b) => pageBusy(b, approveRequest),
  joined: (v, b) => pageBusy(b, async () => {
    const before = new Set(state.workspaces.map((w) => w.id));
    await Promise.all([loadWorkspaces(), loadUsers()]);
    const added = state.workspaces.find((w) => !before.has(w.id));
    if (!added) throw new ApiError(0, "", t("invite.notYet"));
    await joinRoom(added.id);
    enterWs(added.id);
    toast(t("invite.entered", { name: added.name }));
  }),
  invite() { state.wsm = false; renderTop(); inviteModal(); },
  "invite-cancel": (v, b) => busy(b, async () => {
    await api(`/api/workspaces/${state.wsId}/invites/${state.invites.get(state.wsId).id}`, { method: "DELETE" });
    state.invites.delete(state.wsId);
    closeModal();
    toast(t("inviteModal.canceled"));
  }),
  pmgive(v) {
    const name = nameOf(state.users.get(v));
    openModal(t("pm.confirm", { name }), `<p class="sub">${esc(t("pm.desc"))}</p>`, cancelBtn() + `<button class="btn" data-a="pmgive-ok" data-v="${v}">${esc(t("manage.pmGive"))}</button>`);
  },
  "pmgive-ok": (v, b) => busy(b, async () => {
    await api(`/api/workspaces/${state.wsId}/pms`, { method: "PUT", body: { user_ids: [v] } });
    state.pm.set(state.wsId, false);
    state.ai.delete(state.wsId);
    renderTop();
    renderView();
    closeModal();
    toast(t("pm.done", { name: nameOf(state.users.get(v)) }));
  }),
  finish: () => openModal(t("finish.title"), `<p class="sub">${esc(t("finish.desc"))} <b>${esc(t("finish.warn"))}</b></p>${field("fc", t("finish.category"), `<input class="inp" id="fc" maxlength="50" placeholder="${esc(t("finish.categoryPlaceholder"))}" autocomplete="off">`)}`, cancelBtn() + `<button class="btn rd">${esc(t("manage.finish"))}</button>`, "finish"),
  aiedit: () => aiModal(),
  // WBS 4.3 · Google 캘린더·문서 연결 끊기. 서버가 Google에도 권한 취소를 요청한다.
  gunlink: () => openModal(t("gunlink.title"), `<p class="sub">${esc(t("gunlink.desc"))}</p>`, cancelBtn() + `<button class="btn rd" data-a="gunlink-ok">${esc(t("set.unlink"))}</button>`),
  "gunlink-ok": (v, b) => busy(b, async () => {
    await api("/api/me/vault/google", { method: "DELETE" });
    const google = state.settings?.connections.find((c) => c.provider === "google");
    if (google) google.connected = false;
    renderTop();
    renderView();
    closeModal();
    toast(t("gunlink.done"));
  }),
  unlink: () => openModal(t("unlink.title"), `<p class="sub">${esc(t("unlink.desc"))}</p>`, cancelBtn() + `<button class="btn rd" data-a="unlink-ok">${esc(t("set.unlink"))}</button>`),
  "unlink-ok": (v, b) => busy(b, async () => {
    await api("/api/me/github", { method: "DELETE" });
    state.github = { connected: false, username: null };
    state.activities = null;
    renderTop();
    renderView();
    closeModal();
    toast(t("unlink.done"));
  }),
  // 로그인 전에는 이 브라우저에만 저장한다. 로그인 뒤에는 서버에 저장하고, 실패하면 기존 언어를 유지한다(SET-09).
  async lang(v) {
    const app = state.screen === "app";
    if (PuzzleI18n.lang === v && (!app || state.settings?.language === v)) return;
    if (app) {
      try {
        state.settings = await api("/api/me/settings", { method: "PATCH", body: { language: v } });
      } catch (err) { return toast(err.message); }
    }
    PuzzleI18n.set(v);
    rerenderAll();
    // 로그인 전 화면의 언어 버튼은 다시 그리면 값이 바뀌므로 포커스를 직접 돌려준다.
    if (document.activeElement === document.body) $('[data-a="lang"]')?.focus();
  },
  quit: () => openModal(t("quit.title"), `<p class="sub">${esc(t("quit.desc"))}</p>`, cancelBtn() + `<button class="btn rd" data-a="quit-ok">${esc(t("set.quit"))}</button>`),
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
    if (!m) return fail("pi", t("ws.badLink"));
    go("invite/" + m[1]);
  },
  "paste-approve"() {
    const m = $("#pa").value.match(new RegExp(`approve/(join|link)/(${UUID.source})`, "i"));
    if (!m) return fail("pa", t("manage.badApproveLink"));
    go(`approve/${m[1].toLowerCase()}/${m[2]}`);
  },
  "ws-create"(f, btn) {
    const name = $("#wn").value.trim(), repo = $("#wr").value.trim();
    if (!name) return fail("wn", t("wsnew.nameRequired"));
    if (repo && !/^https?:\/\/\S+$/i.test(repo)) return fail("wr", t("common.urlRequired"));
    return pageBusy(btn, async () => {
      const ws = await api("/api/workspaces", { method: "POST", body: { name, repositoryUrl: repo || null } });
      state.workspaces.push(ws);
      await joinRoom(ws.id);
      enterWs(ws.id);
      toast(t("wsnew.created"));
    });
  },
  repo(f, btn) {
    const repo = $("#rp").value.trim();
    if (repo && !/^https?:\/\/\S+$/i.test(repo)) return fail("rp", t("common.urlRequired"));
    return busy(btn, async () => {
      const ws = await api(`/api/workspaces/${state.wsId}/repository`, { method: "PUT", body: { repositoryUrl: repo || null } });
      state.workspaces = state.workspaces.map((w) => w.id === ws.id ? ws : w);
      renderView();
      toast(t(ws.repositoryUrl ? "manage.repoSaved" : "manage.repoCleared"));
    });
  },
  invite: (f, btn) => busy(btn, async () => {
    const wsId = state.wsId, expires = new Date(Date.now() + Number($("#iv").value) * 86_400_000).toISOString();
    const res = await api(`/api/workspaces/${wsId}/invites`, { method: "POST", body: { expires_at: expires } });
    state.invites.set(wsId, { id: res.invite_id, expires: res.expires_at });
    inviteModal();
  }),
  // 개발 중에는 서버가 로컬 AI만 받는다. 다른 제공자는 선택할 수 없게 막아 두었다.
  ai: (f, btn) => busy(btn, async () => {
    const wsId = state.wsId;
    const cfg = await api(`/api/workspaces/${wsId}/ai-config`, { method: "PATCH", body: { provider: "local_pc2", model: "qwen4" } });
    state.ai.set(wsId, cfg);
    closeModal();
    renderView();
    toast(t("aiModal.saved"));
  }),
  finish(f, btn) {
    const category = $("#fc").value.trim();
    if (!category) return fail("fc", t("finish.categoryRequired"));
    return busy(btn, async () => {
      await api(`/api/workspaces/${state.wsId}/archive`, { method: "POST", body: { category } });
      await loadWorkspaces();
      closeModal();
      state.wsId = readLastWs();
      go("workspaces");
      toast(t("finish.done"));
    });
  },
};

document.addEventListener("click", (e) => {
  if (state.wsm && !e.target.closest(".wsx")) {
    state.wsm = false;
    renderTop();
  }
  const el = e.target.closest("[data-a]");
  if (el) ACTIONS[el.dataset.a]?.(el.dataset.v, el);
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
});

document.addEventListener("change", (e) => {
  if (e.target.id === "lib-branch") loadActivities(e.target.value);
});

// 파일을 놓아도 브라우저가 파일을 열며 앱을 떠나지 않게 막는다. 올리는 기능은 서버가 나오면 여기에 잇는다(FN-009, FN-036).
const hasFiles = (e) => [...(e.dataTransfer?.types || [])].includes("Files");
const dropOn = (on) => $(".ccol")?.classList.toggle("drop", on);
document.addEventListener("dragover", (e) => {
  if (!hasFiles(e)) return;
  e.preventDefault();
  e.dataTransfer.dropEffect = "none";
  dropOn(!!e.target.closest?.(".ccol"));
});
document.addEventListener("dragleave", (e) => { if (!e.relatedTarget) dropOn(false); });
document.addEventListener("drop", (e) => {
  if (!hasFiles(e)) return;
  e.preventDefault();
  dropOn(false);
});

document.addEventListener("keydown", (e) => {
  if (["ai-wait", "ai-ask"].includes(e.target.id) && ["ArrowLeft", "ArrowRight"].includes(e.key)) {
    const next = e.target.id === "ai-wait" ? "ask" : "wait";
    ACTIONS.aitab(next);
    return $("#ai-" + next).focus();
  }
  if (e.key !== "Escape" || e.isComposing) return;
  if ($("#layer").innerHTML) closeModal();
  else if (state.wsm) ACTIONS.wsm();
  else if (state.drw) ACTIONS.drw("");
});

window.addEventListener("hashchange", route);
boot();
