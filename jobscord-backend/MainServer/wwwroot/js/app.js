// Jobscord 웹 클라이언트 (Puzzle 시안 A 헤더형 UI 적용)
//  - MainServer: Google/GitHub OAuth(쿠키), 내 정보, 사용자/워크스페이스 관리, RtcServer용 JWT 발급
//  - RtcServer: SignalR 실시간 채팅(/hubs/chat) + 이전 메시지 조회(/api/messages)
//  - 미구현 기능(회의, 일정표, 목표, 자료실 일부, 포트폴리오, 연락처, AI 승인 창)은 더미 데이터 없이 미구현 상태로 유지

const state = {
  me: null,               // { id, login, name, avatarUrl }
  github: { connected: false, username: null, avatarUrl: null },
  rtcUrl: "",
  token: null,            // { token, expiresAt }
  connection: null,
  connStatus: "",         // "" | "ok" | "bad"
  connText: "연결 중…",
  users: new Map(),       // id -> UserDto
  workspaces: [],         // WorkspaceDto[]
  members: new Map(),     // wsId -> UserDto[]
  unread: new Map(),      // "ws:<id>" | "dm:<id>" -> count
  repos: null,            // { user, repos }

  // UI 상태
  screen: "loading",      // "loading" | "login" | "app"
  view: "chat",           // "chat" | "dm" | "meet" | "schedule" | "goals" | "files" | "portfolio" | "settings" | "contacts"
  wsId: null,             // 현재 선택된 워크스페이스 ID
  dmUserId: null,         // 현재 선택된 DM 상대 ID
  wsmOpen: false,         // 워크스페이스 드롭다운
  drwOpen: false,         // AI 승인 창 (미구현)
  modal: null,            // null | "ws-create" | "ws-join" | "ws-repo"
  modalError: "",
  libTab: "git",          // "notes" | "git" | "shared"
  ghFilter: "",
  lastMsg: null,          // 메시지 묶음 표시용 { senderId, at }
  lp: "sc",               // 로그인 퍼즐 애니메이션 단계
};

const $ = (sel) => document.querySelector(sel);
const esc = (s) => String(s ?? "").replace(/[&<>"']/g, (c) => ({
  "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;",
}[c]));
const ic = (name, cls = "") => `<svg class="ic ${cls}" aria-hidden="true"><use href="#i-${name}"></use></svg>`;

const timeFmt = new Intl.DateTimeFormat("ko-KR", { hour: "numeric", minute: "2-digit" });
const dayFmt = new Intl.DateTimeFormat("ko-KR", { year: "numeric", month: "long", day: "numeric", weekday: "short" });

// 퍼즐 조각 SVG 생성 (Puzzle UI 디자인 요소)
function piece(e) {
  const K = [
    ["L", [35, 0]], ["C", [35, 0], [40, 0], [38, 5]], ["C", [35, 12], [37, 20], [50, 20]],
    ["C", [63, 20], [65, 12], [62, 5]], ["C", [60, 0], [65, 0], [65, 0]], ["L", [100, 0]],
  ];
  const P = (x, y) => (x + 20).toFixed(1) + "," + (y + 20).toFixed(1);
  const sd = (k, f) => k
    ? K.map((s) => s[0] + s.slice(1).map((q) => f(q[0], q[1] * k)).join(" ")).join(" ")
    : "L" + f(100, 0);
  return "M" + P(0, 0) + " "
    + sd(e[0], (u, v) => P(u, -v)) + " "
    + sd(e[1], (u, v) => P(100 + v, u)) + " "
    + sd(e[2], (u, v) => P(100 - u, 100 + v)) + " "
    + sd(e[3], (u, v) => P(-v, 100 - u)) + " Z";
}
const LOGO_PATH = piece([-1, 1, 1, -1]);
const logo = (size, fill = "#1F5C4A") =>
  `<svg width="${size}" height="${size}" viewBox="0 0 140 140" aria-hidden="true"><path d="${LOGO_PATH}" fill="${fill}"/></svg>`;

const WS_COLORS = ["#1F5C4A", "#3B4F7A", "#B9852B", "#3F7A5A", "#1B2A24", "#68756F"];
function wsColor(id) {
  if (!id) return WS_COLORS[0];
  let hash = 0;
  for (let i = 0; i < id.length; i++) hash = (hash * 31 + id.charCodeAt(i)) | 0;
  return WS_COLORS[Math.abs(hash) % WS_COLORS.length];
}

function displayName(user) {
  return user ? (user.name || user.login) : "알 수 없는 사용자";
}

function avatarHtml(user, cls = "") {
  if (user?.avatarUrl) {
    return `<span class="av ${cls}"><img src="${esc(user.avatarUrl)}" alt="" /></span>`;
  }
  const ch = (displayName(user)[0] || "?").toUpperCase();
  return `<span class="av ${cls}" aria-hidden="true">${esc(ch)}</span>`;
}

function el(tag, props = {}, ...children) {
  const node = document.createElement(tag);
  for (const [k, v] of Object.entries(props)) {
    if (k === "class") node.className = v;
    else if (k === "on") Object.entries(v).forEach(([ev, fn]) => node.addEventListener(ev, fn));
    else if (v !== undefined && v !== null) node.setAttribute(k, v);
  }
  for (const c of children.flat()) {
    if (c !== null && c !== undefined) {
      node.append(c instanceof Node ? c : document.createTextNode(String(c)));
    }
  }
  return node;
}

let toastTimer = null;
function toast(text) {
  const t = $("#toast");
  if (!t) return;
  t.textContent = text;
  t.classList.add("on");
  clearTimeout(toastTimer);
  toastTimer = setTimeout(() => t.classList.remove("on"), 2800);
}

// ───────────────────────── API / RtcServer 유틸 ─────────────────────────

async function api(path, options = {}) {
  const res = await fetch(path, {
    credentials: "same-origin",
    headers: { "Content-Type": "application/json" },
    ...options,
  });
  if (res.status === 401) {
    state.screen = "login";
    render();
    throw new Error("로그인이 필요합니다.");
  }
  if (!res.ok) {
    let message = `요청 실패 (${res.status})`;
    try { message = (await res.json()).message ?? message; } catch { /* 본문 없음 */ }
    throw new Error(message);
  }
  return res.status === 204 ? null : res.json();
}

async function getRtcToken() {
  if (state.token && new Date(state.token.expiresAt).getTime() - Date.now() > 60_000) {
    return state.token.token;
  }
  state.token = await api("/api/me/rtc-token", { method: "POST" });
  return state.token.token;
}

async function rtcApi(path) {
  const res = await fetch(`${state.rtcUrl}${path}`, {
    headers: { Authorization: `Bearer ${await getRtcToken()}` },
  });
  if (!res.ok) throw new Error(`RtcServer 요청 실패 (${res.status})`);
  return res.json();
}

// ───────────────────────── 시작 (Boot) ─────────────────────────

async function boot() {
  try {
    const me = await api("/api/me");
    state.me = me.user;
    state.github = me.gitHub || { connected: false, username: null, avatarUrl: null };
    state.rtcUrl = (me.rtcServerUrl || "").replace(/\/$/, "");
  } catch {
    state.screen = "login";
    render();
    return;
  }

  const params = new URLSearchParams(location.search);
  if (params.get("linked") === "github") {
    toast("GitHub 계정이 연동되었어요.");
    history.replaceState({}, "", location.pathname + location.hash);
  } else if (params.get("error") === "github_already_linked") {
    toast("이미 다른 계정에 연동된 GitHub 계정입니다.");
    history.replaceState({}, "", location.pathname + location.hash);
  }

  await Promise.all([loadUsers(), loadWorkspaces()]);

  if (state.workspaces.length > 0) {
    state.wsId = state.workspaces[0].id;
  }

  state.screen = "app";
  syncViewFromHash();
  render();
  loadActiveViewData();
  connectHub();
}

async function loadUsers() {
  const list = await api("/api/users");
  state.users = new Map(list.map((u) => [u.id, u]));
}

async function loadWorkspaces() {
  state.workspaces = await api("/api/workspaces");
}

function currentWorkspace() {
  return state.workspaces.find((w) => w.id === state.wsId) || null;
}

function otherUsers() {
  return [...state.users.values()].filter((u) => u.id !== state.me?.id);
}

// ───────────────────────── SignalR ─────────────────────────

function setConn(status, text) {
  state.connStatus = status;
  state.connText = text;
  const c = $("#conn-status");
  if (!c) return;
  c.classList.toggle("ok", status === "ok");
  c.classList.toggle("bad", status === "bad");
  const txt = c.querySelector(".conn-text");
  if (txt) txt.textContent = text;
}

async function connectHub() {
  if (!state.rtcUrl || typeof signalR === "undefined") {
    setConn("bad", "실시간 모듈 없음");
    return;
  }
  const connection = new signalR.HubConnectionBuilder()
    .withUrl(`${state.rtcUrl}/hubs/chat`, { accessTokenFactory: getRtcToken })
    .withAutomaticReconnect()
    .build();
  state.connection = connection;

  connection.on("ReceiveWorkspaceMessage", onWorkspaceMessage);
  connection.on("ReceiveDirectMessage", onDirectMessage);

  connection.onreconnecting(() => setConn("", "다시 연결 중…"));
  connection.onreconnected(async () => {
    setConn("ok", "실시간 연결됨");
    await joinAllWorkspaces();
  });
  connection.onclose(() => setConn("bad", "연결 끊김"));

  try {
    await connection.start();
    setConn("ok", "실시간 연결됨");
    await joinAllWorkspaces();
  } catch (err) {
    console.error(err);
    setConn("bad", "RtcServer 연결 실패");
    toast(`RtcServer(${state.rtcUrl})에 연결할 수 없습니다. 서버가 켜져 있는지 확인하세요.`);
  }
}

async function joinAllWorkspaces() {
  await Promise.all(state.workspaces.map((ws) => joinWorkspaceGroup(ws.id)));
}

async function joinWorkspaceGroup(id) {
  if (state.connection?.state !== signalR.HubConnectionState.Connected) return;
  try {
    await state.connection.invoke("JoinWorkspace", id);
  } catch (err) {
    console.error("JoinWorkspace 실패", id, err);
  }
}

async function ensureUser(id) {
  if (!state.users.has(id)) {
    try { await loadUsers(); } catch { /* 알 수 없는 사용자 표시 */ }
  }
}

async function onWorkspaceMessage(msg) {
  if (state.screen === "app" && state.view === "chat" && state.wsId === msg.workspaceId) {
    await ensureUser(msg.senderId);
    appendMessage(msg);
  } else if (msg.senderId !== state.me?.id) {
    bumpUnread(`ws:${msg.workspaceId}`);
  }
}

async function onDirectMessage(msg) {
  const otherId = msg.senderId === state.me?.id ? msg.receiverId : msg.senderId;
  await ensureUser(otherId);

  if (state.screen === "app" && state.view === "dm" && state.dmUserId === otherId) {
    appendMessage(msg);
  } else if (msg.senderId !== state.me?.id) {
    bumpUnread(`dm:${otherId}`);
    if (state.screen === "app" && state.view === "dm") renderDmChips();
  }
}

// ───────────────────────── 안 읽은 메시지 배지 ─────────────────────────

function bumpUnread(key) {
  state.unread.set(key, (state.unread.get(key) || 0) + 1);
  renderSide();
}

function clearUnread(key) {
  if (state.unread.delete(key)) {
    renderSide();
  }
}

function dmUnreadTotal() {
  let total = 0;
  for (const [k, n] of state.unread) if (k.startsWith("dm:")) total += n;
  return total;
}

function wsUnreadTotal() {
  let total = 0;
  for (const [k, n] of state.unread) if (k.startsWith("ws:")) total += n;
  return total;
}

// ───────────────────────── 메시지 표시 / 조회 ─────────────────────────

async function loadHistory(fetcher, expectCheck) {
  const box = $("#msgs");
  if (!box) return;
  box.replaceChildren(el("div", { class: "empty" }, "대화 기록을 불러오는 중…"));
  state.lastMsg = null;

  try {
    const list = await fetcher();
    if (!expectCheck()) return;

    const unknown = list.some((m) => !state.users.has(m.senderId));
    if (unknown) await loadUsers();

    box.replaceChildren();
    if (list.length === 0) {
      box.append(
        el("div", { class: "empty" },
          el("h3", {}, "첫 메시지를 보내 보세요"),
          el("p", {}, "대화를 시작하면 여기에 실시간으로 표시됩니다."))
      );
      return;
    }
    list.forEach(appendMessage);
  } catch (err) {
    if (!expectCheck()) return;
    box.replaceChildren(
      el("div", { class: "empty" },
        el("h3", {}, "메시지를 불러오지 못했습니다"),
        el("p", {}, err.message))
    );
  }
}

function appendMessage(msg) {
  const box = $("#msgs");
  if (!box) return;
  box.querySelector(".empty")?.remove();

  const at = new Date(msg.createdAt);
  const prev = state.lastMsg;

  if (!prev || prev.at.toDateString() !== at.toDateString()) {
    box.append(el("div", { class: "day" }, dayFmt.format(at)));
  }

  const continued = prev && prev.senderId === msg.senderId
    && at - prev.at < 5 * 60_000
    && prev.at.toDateString() === at.toDateString();

  const nearBottom = box.scrollHeight - box.scrollTop - box.clientHeight < 80;
  const user = state.users.get(msg.senderId);
  const isMe = msg.senderId === state.me?.id;

  const avNode = el("span", { class: "av" });
  if (user?.avatarUrl) {
    avNode.append(el("img", { src: user.avatarUrl, alt: "" }));
  } else {
    avNode.textContent = (displayName(user)[0] || "?").toUpperCase();
  }

  const bodyCol = el("div", {});
  if (!continued) {
    const whoBtn = el("button", {
      type: "button",
      class: "who",
      disabled: isMe ? "disabled" : null,
      title: isMe ? "" : "1:1 메시지 보내기",
      on: isMe ? {} : { click: () => openDm(msg.senderId) },
    }, displayName(user) + (isMe ? " (나)" : ""));
    bodyCol.append(whoBtn, el("time", {}, timeFmt.format(at)));
  }
  bodyCol.append(el("p", {}, msg.content));

  box.append(el("div", { class: continued ? "msg cont" : "msg" }, avNode, bodyCol));

  state.lastMsg = { senderId: msg.senderId, at };
  if (nearBottom || isMe) box.scrollTop = box.scrollHeight;
}

// ───────────────────────── 워크스페이스 멤버 & DM ─────────────────────────

async function loadWorkspaceMembers(wsId) {
  try {
    const members = await api(`/api/workspaces/${wsId}/members`);
    state.members.set(wsId, members);
    members.forEach((m) => state.users.set(m.id, m));
    if (state.view === "chat" && state.wsId === wsId) {
      renderMembersBar();
    }
  } catch (err) {
    console.error("멤버 목록 조회 실패", err);
  }
}

function renderMembersBar() {
  const bar = $("#members-bar");
  if (!bar || !state.wsId) return;
  const list = state.members.get(state.wsId);
  if (!list) {
    bar.innerHTML = `<span>멤버 불러오는 중…</span>`;
    return;
  }
  bar.innerHTML = `<span>멤버 ${list.length}명</span>` + list.map((m) => {
    const isMe = m.id === state.me?.id;
    return `<button type="button" class="member-pill" ${isMe ? "disabled" : `data-act="open-dm" data-id="${esc(m.id)}" title="1:1 메시지 보내기"`}>${avatarHtml(m, "s")}<span>${esc(displayName(m))}${isMe ? " (나)" : ""}</span></button>`;
  }).join("");
}

function renderDmChips() {
  const bar = $("#dm-chips");
  if (!bar) return;
  const others = otherUsers();
  bar.innerHTML = others.map((u) => {
    const cnt = state.unread.get(`dm:${u.id}`) || 0;
    return `<button type="button" class="chip" data-act="dm-with" data-id="${esc(u.id)}" aria-pressed="${state.dmUserId === u.id}">${avatarHtml(u, "s")}<span>${esc(displayName(u))}</span>${cnt ? `<span class="badge">${cnt > 99 ? "99+" : cnt}</span>` : ""}</button>`;
  }).join("");
}

function openWorkspace(wsId) {
  if (!state.workspaces.some((w) => w.id === wsId)) return;
  state.wsId = wsId;
  state.wsmOpen = false;
  clearUnread(`ws:${wsId}`);
  if (state.view !== "chat") {
    go("chat");
  } else {
    renderSide();
    renderView();
    loadActiveViewData();
  }
}

function openDm(userId) {
  state.dmUserId = userId;
  clearUnread(`dm:${userId}`);
  if (state.view !== "dm") {
    go("dm");
  } else {
    renderSide();
    renderView();
    loadActiveViewData();
  }
}

// ───────────────────────── GitHub 레포 (기존 Jobscord 기능) ─────────────────────────

async function loadGitHubRepos() {
  const box = $("#gh-repos-box");
  if (!box) return;
  if (!state.github?.connected) {
    box.innerHTML = `<div class="empty"><h3>GitHub 계정이 연결되어 있지 않습니다</h3><p>설정 화면에서 GitHub 계정을 연동하면 내 레포지토리 목록을 볼 수 있습니다.</p><div class="acts"><button class="btn sm" data-go="settings">설정에서 GitHub 연동</button></div></div>`;
    return;
  }

  if (!state.repos) {
    box.innerHTML = `<div class="empty">GitHub에서 레포지토리를 불러오는 중…</div>`;
    try {
      state.repos = await api("/api/github/repos");
    } catch (err) {
      box.innerHTML = `<div class="empty"><h3>불러오기 실패</h3><p>${esc(err.message)}</p></div>`;
      return;
    }
  }
  renderGitHubRepos();
}

function renderGitHubRepos() {
  const box = $("#gh-repos-box");
  if (!box || !state.repos) return;
  const { user, repos } = state.repos;
  const q = state.ghFilter.trim().toLowerCase();
  const filtered = repos.filter((r) => r.full_name.toLowerCase().includes(q));

  const profileHtml = `<div class="row" style="margin-bottom:12px">
    <span class="av">${user.avatar_url ? `<img src="${esc(user.avatar_url)}" alt="" />` : esc((user.login || "G")[0].toUpperCase())}</span>
    <span class="t2">
      <b><a href="${esc(user.html_url)}" target="_blank" rel="noopener" style="color:inherit;text-decoration:none">${esc(user.name || user.login)}</a></b>
      <span>@${esc(user.login)} · 공개 ${user.public_repos}${user.total_private_repos != null ? ` · 비공개 ${user.total_private_repos}` : ""} · 전체 ${repos.length}개</span>
    </span>
  </div>`;

  const cards = filtered.length
    ? `<div class="gh-repos">${filtered.map((r) => `
      <a class="repo-card" href="${esc(r.html_url)}" target="_blank" rel="noopener">
        <div class="repo-name" title="${esc(r.full_name)}">${esc(r.full_name)}</div>
        <div class="repo-desc">${esc(r.description || "설명 없음")}</div>
        <div class="repo-meta">
          <span class="pill">${r.private ? "Private" : "Public"}</span>
          ${r.fork ? `<span class="pill">Fork</span>` : ""}
          ${r.language ? `<span>${esc(r.language)}</span>` : ""}
          <span>★ ${r.stargazers_count}</span>
          <span>${new Date(r.updated_at).toLocaleDateString("ko-KR")} 업데이트</span>
        </div>
      </a>`).join("")}</div>`
    : `<div class="empty">조건에 맞는 레포지토리가 없습니다.</div>`;

  box.innerHTML = profileHtml + cards;
}

// ───────────────────────── 화면 템플릿 ─────────────────────────

let loginTimer = null;
function vLogin() {
  const LP = [
    [0, 0, [0, 1, -1, 0], "채팅", "chat", "#DCEBE4", "#1B2A24", "-52%", "-34%", "-14deg"],
    [0, 1, [0, -1, 1, -1], "회의", "mic", "#1F5C4A", "#fff", "4%", "-58%", "9deg"],
    [0, 2, [0, 0, -1, 1], "문서", "doc", "#F4EAD3", "#1B2A24", "54%", "-24%", "16deg"],
    [1, 0, [1, -1, 0, 0], "일정", "cal", "#B9852B", "#1B2A24", "-56%", "30%", "11deg"],
    [1, 1, [-1, 1, 0, 1], "이슈", "code", "#E1EEE6", "#1B2A24", "-6%", "60%", "-10deg"],
  ];
  const at = (r, c) => `left:${((c * 100 - 20) / 3).toFixed(3)}%;top:${((r * 100 - 20) / 2).toFixed(3)}%`;
  const pcs = LP.map((p, i) =>
    `<div class="pc" style="${at(p[0], p[1])};--x:${p[7]};--y:${p[8]};--r:${p[9]};--d:${i * 160}ms">`
    + `<svg viewBox="0 0 140 140"><path d="${piece(p[2])}" fill="${p[5]}" stroke="#fff" stroke-width="2.5" stroke-linejoin="round"/></svg>`
    + `<span class="lb" style="color:${p[6]}">${ic(p[4])}${p[3]}</span></div>`
  ).join("");
  const lastD = piece([1, 0, 0, -1]);

  return `<div class="land">
    <header class="lhd">
      <a class="brand" href="/">${logo(30)}Puzzle</a>
      <nav class="row"><a class="btn ln" href="/Account/Login">로그인</a></nav>
    </header>
    <section class="hero">
      <div class="copy">
        <h1>흩어진 팀의 일을<br>한 판으로 맞춥니다</h1>
        <p class="lead">워크스페이스 팀 채팅과 1:1 DM을 실시간으로 연결합니다. Google 계정으로 바로 시작하세요.</p>
        <div class="row" style="gap:12px 16px">
          <a class="cta" href="/Account/Login">${ic("login")}Google 계정으로 계속하기</a>
          <span class="mut" style="font-size:14px">처음이면 같은 버튼으로 가입됩니다</span>
        </div>
        <p class="note2">${ic("lock", "s")}<span>비밀번호는 저장하지 않습니다. Google OAuth 인증을 통해 안전하게 로그인합니다.</span></p>
      </div>
      <div class="stage">
        <div class="boardw">
          <div class="board" id="board">
            <div class="tray"></div>
            <svg class="slot" viewBox="0 0 140 140" aria-hidden="true"><path d="${lastD}" fill="#DEE1E5" stroke="#8C929C" stroke-width="1.5" stroke-dasharray="5 5"/></svg>
            <div aria-hidden="true">${pcs}</div>
            <div class="pc last" style="left:60%;top:40%;--x:52%;--y:44%;--r:-12deg;--d:120ms;z-index:2">
              <div class="bob">
                <button class="lastb" data-act="place" aria-label="마지막 조각 맞추기" disabled>
                  <svg viewBox="0 0 140 140" aria-hidden="true" style="position:absolute;inset:0;width:100%;height:100%;overflow:visible;filter:drop-shadow(0 8px 14px rgba(34,40,51,.2))"><path d="${lastD}" fill="#1B2A24" stroke="#fff" stroke-width="2.5" stroke-linejoin="round"/></svg>
                  <span class="lb" aria-hidden="true">${ic("check")}승인</span>
                </button>
              </div>
            </div>
            <div class="glow"></div>
          </div>
        </div>
        <ol class="steps" id="lsteps" aria-label="진행 단계"></ol>
        <p class="lcap" id="lcap" aria-live="polite"></p>
      </div>
    </section>
  </div>`;
}

function setLoginPhase(p) {
  state.lp = p;
  const b = $("#board");
  if (!b) return;
  b.classList.toggle("as", p === "as");
  b.classList.toggle("dn", p === "dn");
  const idx = p === "sc" ? 0 : p === "as" ? 1 : 2;
  const steps = $("#lsteps");
  if (steps) {
    steps.innerHTML = ["흩어진 기록", "AI가 맞춤", "사람이 승인"]
      .map((t, i) => `<li class="${i === idx ? "on" : i < idx ? "ok" : ""}"><span class="n">${i + 1}</span>${t}</li>`)
      .join("");
  }
  const cap = $("#lcap");
  if (cap) {
    cap.textContent = {
      sc: "채팅, 회의, 문서, 일정, 이슈가 서로 다른 곳에 흩어져 있습니다.",
      as: "팀의 대화를 한곳에 모아 협업합니다.",
      dn: "Google 계정으로 로그인하고 워크스페이스에 입장하세요.",
    }[p];
  }
  const lb = document.querySelector(".lastb");
  if (lb) lb.disabled = p !== "as";
}

function shellHtml() {
  return `<div class="app" id="app">
    <aside class="side" id="side" aria-label="워크스페이스 메뉴"></aside>
    <main class="main" id="main">
      <div id="view" style="flex:1;min-height:0;display:flex;flex-direction:column"></div>
    </main>
    <section class="drw" id="drw" role="dialog" aria-labelledby="drw-h" inert>
      <header class="drh">
        <span class="drlogo">${logo(20, "#1F5C4A")}</span>
        <h2 id="drw-h" tabindex="-1">AI 승인</h2>
        <button class="ib s" data-act="drw-x" aria-label="닫기">${ic("x")}</button>
      </header>
      <div class="drb">
        <div class="empty">
          <h3>미구현 기능입니다</h3>
          <p>AI 자동 정리 및 승인 카드 기능은 아직 구현되지 않았습니다.</p>
        </div>
      </div>
    </section>
    <button class="fab" id="fab" data-act="fab" aria-expanded="false" aria-controls="drw" title="AI 승인 (미구현)"></button>
  </div>`;
}

function wsDropdownHtml() {
  if (!state.wsmOpen) return "";
  const items = state.workspaces.map((ws) => {
    const cnt = state.unread.get(`ws:${ws.id}`) || 0;
    return `<button data-act="ws-select" data-id="${esc(ws.id)}"${ws.id === state.wsId ? ' aria-current="true"' : ""}>
      ${logo(20, wsColor(ws.id))}
      <span style="flex:1;overflow:hidden;text-overflow:ellipsis;white-space:nowrap">${esc(ws.name)}</span>
      ${cnt ? `<span class="badge">${cnt > 99 ? "99+" : cnt}</span>` : ""}
    </button>`;
  }).join("");

  const cur = currentWorkspace();
  return `<div class="wsm">
    ${items || `<div class="mut" style="padding:8px 10px;font-size:13px">참여 중인 워크스페이스가 없습니다</div>`}
    <div class="sep"></div>
    ${cur ? `<button data-act="ws-copy-invite">${ic("clip", "s")}<span>초대 코드 복사</span></button>` : ""}
    <button data-act="modal-open" data-modal="ws-create">${ic("plus", "s")}<span>새 워크스페이스 만들기</span></button>
    <button data-act="modal-open" data-modal="ws-join">${ic("users", "s")}<span>초대 코드로 참가</span></button>
  </div>`;
}

function renderSide() {
  const side = $("#side");
  if (!side) return;
  const cur = currentWorkspace();
  const wsBadge = wsUnreadTotal();
  const dmBadge = dmUnreadTotal();

  const nav = [
    ["chat", "팀 대화", wsBadge && state.view !== "chat" ? `<span class="badge">${wsBadge > 99 ? "99+" : wsBadge}</span>` : ""],
    ["dm", "DM", dmBadge ? `<span class="badge">${dmBadge > 99 ? "99+" : dmBadge}</span>` : ""],
    ["meet", "회의", ""],
    ["schedule", "일정표", ""],
    ["goals", "목표", ""],
    ["files", "자료실", ""],
    ["portfolio", "포트폴리오", ""],
  ].map(([v, label, badge]) =>
    `<a href="#${v}"${state.view === v ? ' aria-current="page"' : ""}><span>${label}</span>${badge}</a>`
  ).join("");

  side.innerHTML = `
    <span class="brand">${logo(26, "#1F5C4A")}<span>Puzzle</span></span>
    <div class="wsx">
      <button class="wsb" data-act="wsm" aria-expanded="${state.wsmOpen}">
        ${logo(18, cur ? wsColor(cur.id) : "#68756F")}
        <b>${esc(cur ? cur.name : "워크스페이스 없음")}</b>
        ${ic("chevD", "s")}
      </button>
      ${wsDropdownHtml()}
    </div>
    <nav class="nav" aria-label="주요 메뉴">${nav}</nav>
    <div class="rt">
      <span class="conn ${state.connStatus}" id="conn-status" title="실시간 채팅 연결 상태">
        <span class="dot"></span><span class="conn-text">${esc(state.connText)}</span>
      </span>
      <a class="ib" href="#contacts" title="연락처 (미구현)" aria-label="연락처">${ic("users")}</a>
      <a class="me" href="#settings" title="설정">${avatarHtml(state.me, "s")}<span>${esc(displayName(state.me))}</span></a>
    </div>`;
}

function renderFab() {
  const f = $("#fab");
  if (!f) return;
  f.setAttribute("aria-expanded", String(state.drwOpen));
  f.innerHTML = state.drwOpen ? ic("x") : logo(26, "#1F5C4A");
}

function viewHead(title, sub = "", act = "") {
  return `<header class="vh">
    <div class="tt">
      <h1>${esc(title)}</h1>
      ${sub ? `<p class="s">${esc(sub)}</p>` : ""}
    </div>
    <div class="act">${act}</div>
  </header>`;
}

function unimplementedView(title, desc) {
  return viewHead(title, "미구현") + `
    <div class="body">
      <div class="wrap">
        <div class="empty">
          <h3>${esc(title)} 기능은 아직 구현되지 않았습니다</h3>
          <p>${esc(desc)}</p>
        </div>
      </div>
    </div>`;
}

// ── 뷰: 팀 대화 (실제 SignalR 연동) ──
function vChat() {
  const ws = currentWorkspace();
  if (!ws) {
    return viewHead("팀 대화", "참여 중인 워크스페이스가 없습니다") + `
      <div class="body">
        <div class="wrap">
          <div class="empty">
            <h3>워크스페이스를 만들거나 참가해 보세요</h3>
            <p>새 워크스페이스를 만들거나, 팀원에게 받은 초대 코드(UUID)로 참가할 수 있습니다. 상단 DM 탭에서는 바로 1:1 대화도 가능합니다.</p>
            <div class="acts">
              <button class="btn sm" data-act="modal-open" data-modal="ws-create">${ic("plus", "s")}워크스페이스 만들기</button>
              <button class="btn ln sm" data-act="modal-open" data-modal="ws-join">${ic("users", "s")}초대 코드로 참가</button>
            </div>
          </div>
        </div>
      </div>`;
  }

  const repoAct = ws.repositoryUrl
    ? `<a class="repo-link" href="${esc(ws.repositoryUrl)}" target="_blank" rel="noopener" title="${esc(ws.repositoryUrl)}">${ic("code", "s")}${esc(ws.repositoryUrl.replace(/^https?:\/\//i, ""))}</a>`
    : "";

  const actions = `
    ${repoAct}
    <button class="btn ln sm" data-act="modal-open" data-modal="ws-repo">${ws.repositoryUrl ? "레포 수정" : "레포 연동"}</button>
    <button class="btn ln sm" data-act="ws-copy-invite">${ic("clip", "s")}초대 코드</button>`;

  return viewHead(`# ${ws.name}`, "워크스페이스 실시간 팀 대화", actions) + `
    <div class="cgrid">
      <section class="ccol" aria-label="대화 내용">
        <div class="members-bar" id="members-bar"><span>멤버 불러오는 중…</span></div>
        <div class="msgs" id="msgs"></div>
        <div class="cmp">
          <form class="cbar" id="chat-form">
            <label class="sr" for="chat-input">메시지</label>
            <input class="inp" id="chat-input" type="text" maxlength="2000" placeholder="${esc(`#${ws.name}에 메시지 보내기`)}" autocomplete="off" />
            <button class="send" type="submit" aria-label="보내기">${ic("send")}</button>
          </form>
        </div>
      </section>
    </div>`;
}

// ── 뷰: DM (실제 SignalR 연동) ──
function vDm() {
  const others = otherUsers();
  if (others.length === 0) {
    return viewHead("DM", "1:1 다이렉트 메시지") + `
      <div class="body">
        <div class="wrap">
          <div class="empty">
            <h3>아직 다른 사용자가 없습니다</h3>
            <p>팀원이 Jobscord에 로그인하면 여기에 표시되어 1:1 대화를 나눌 수 있습니다.</p>
          </div>
        </div>
      </div>`;
  }

  if (!state.dmUserId || !others.some((u) => u.id === state.dmUserId)) {
    state.dmUserId = others[0].id;
  }
  const target = state.users.get(state.dmUserId);

  return viewHead(displayName(target), target ? `@${target.login} · 1:1 다이렉트 메시지` : "1:1 다이렉트 메시지") + `
    <div class="cgrid">
      <section class="ccol" aria-label="1:1 대화">
        <div class="dmto" id="dm-chips" role="group" aria-label="대화 상대 고르기"></div>
        <div class="msgs" id="msgs"></div>
        <div class="cmp">
          <form class="cbar" id="dm-form">
            <label class="sr" for="dm-input">메시지</label>
            <input class="inp" id="dm-input" type="text" maxlength="2000" placeholder="${esc(`@${displayName(target)}에게 메시지 보내기`)}" autocomplete="off" />
            <button class="send" type="submit" aria-label="보내기">${ic("send")}</button>
          </form>
        </div>
      </section>
    </div>`;
}

// ── 뷰: 자료실 (GitHub 레포만 기존 Jobscord API 연결, 나머지 미구현) ──
function vFiles() {
  const tabs = [
    ["git", "내 GitHub 레포"],
    ["notes", "회의록·대화 요약 (미구현)"],
    ["shared", "팀 공유 파일 (미구현)"],
  ];

  let body = "";
  if (state.libTab === "git") {
    body = `
      <div class="row" style="margin-bottom:14px">
        <input class="inp" id="gh-filter-input" style="max-width:340px" placeholder="레포지토리 이름으로 찾기" value="${esc(state.ghFilter)}" />
      </div>
      <div id="gh-repos-box"></div>`;
  } else if (state.libTab === "notes") {
    body = `<div class="empty"><h3>회의록·대화 요약 기능은 미구현입니다</h3><p>AI 회의록 생성 및 요약 저장 기능은 아직 구현되지 않았습니다.</p></div>`;
  } else {
    body = `<div class="empty"><h3>팀 공유 파일 기능은 미구현입니다</h3><p>파일 업로드 및 공유 저장소 기능은 아직 구현되지 않았습니다.</p></div>`;
  }

  return viewHead("자료실", currentWorkspace()?.name || "") + `
    <div class="body">
      <div class="wrap">
        <div class="seg" role="group" aria-label="자료실 보기" style="margin-bottom:18px">
          ${tabs.map(([k, l]) => `<button data-act="lib-tab" data-k="${k}" aria-pressed="${state.libTab === k}">${l}</button>`).join("")}
        </div>
        ${body}
      </div>
    </div>`;
}

// ── 뷰: 설정 (실제 계정/GitHub 연동/로그아웃 연결, 언어·LLM은 미구현) ──
function vSettings() {
  const gh = state.github;
  const ws = currentWorkspace();

  return viewHead("설정", "계정 및 연동 설정") + `
    <div class="body">
      <div class="wrap">
        <div class="setg">
          <section class="panel">
            <h2>내 계정 및 연동</h2>
            <p class="sub">현재 로그인된 계정과 외부 서비스 연동 상태입니다.</p>
            <ul style="list-style:none;margin:0;padding:0">
              <li class="acc">
                ${avatarHtml(state.me)}
                <span class="t2">
                  <b>${esc(displayName(state.me))}</b>
                  <span style="color:var(--teT)">${esc(state.me?.login || "")}</span>
                </span>
                <span class="pill ok">로그인됨</span>
              </li>
              <li class="acc">
                <span class="ai" style="--c:var(--teL)">${ic("code")}</span>
                <span class="t2">
                  <b>GitHub</b>
                  <span style="color:${gh?.connected ? "var(--teT)" : "var(--mut)"}">
                    ${gh?.connected ? `@${esc(gh.username || "GitHub")} 계정으로 연동됨` : "연동된 GitHub 계정이 없습니다"}
                  </span>
                </span>
                ${gh?.connected
                  ? `<button class="btn ln sm" data-act="gh-unlink">연동 해제</button>`
                  : `<a class="btn sm" href="/Account/Link/GitHub">GitHub 연동하기</a>`}
              </li>
            </ul>
            ${ws ? `
              <div style="margin-top:16px;padding-top:14px;border-top:1px solid var(--line)">
                <div class="row" style="justify-content:space-between">
                  <span class="t2">
                    <b style="font-size:14px">현재 워크스페이스 연동 레포 (${esc(ws.name)})</b>
                    <span>${ws.repositoryUrl ? esc(ws.repositoryUrl) : "연동된 레포지토리 없음"}</span>
                  </span>
                  <button class="btn ln sm" data-act="modal-open" data-modal="ws-repo">${ws.repositoryUrl ? "수정" : "설정"}</button>
                </div>
              </div>` : ""}
          </section>

          <section class="panel">
            <h2>로그아웃</h2>
            <p class="sub">현재 세션에서 로그아웃하고 로그인 화면으로 돌아갑니다.</p>
            <form method="post" action="/Account/Logout">
              <button class="btn ln" type="submit">${ic("logout", "s")}로그아웃</button>
            </form>
          </section>

          <section class="panel">
            <h2>사용 언어 · AI 모델</h2>
            <p class="sub">다국어 UI/번역 및 워크스페이스 LLM 제공자 설정은 아직 구현되지 않았습니다.</p>
            <span class="pill">미구현</span>
          </section>
        </div>
      </div>
    </div>`;
}

// ── 모달 (워크스페이스 생성 / 초대 코드 참가 / 레포 연동) ──
function renderModal() {
  const layer = $("#layer");
  if (!layer) return;
  if (!state.modal) {
    layer.innerHTML = "";
    return;
  }

  let content = "";
  if (state.modal === "ws-create") {
    content = `
      <h2 id="md-h">새 워크스페이스 만들기</h2>
      <p class="sub">팀이 함께 채팅할 새 워크스페이스를 만듭니다.</p>
      <form id="form-ws-create" class="stack">
        <label class="fld">워크스페이스 이름
          <input class="inp" id="create-name" maxlength="50" placeholder="예: 개발팀" required autocomplete="off" />
        </label>
        <label class="fld">연동 레포지토리 주소 (선택)
          <input class="inp" id="create-repo" type="url" maxlength="500" placeholder="https://github.com/owner/repo" autocomplete="off" />
        </label>
        <p class="err" id="modal-err">${esc(state.modalError)}</p>
        <div class="acts" style="justify-content:flex-end;margin-top:4px">
          <button type="button" class="btn gh sm" data-act="modal-x">취소</button>
          <button type="submit" class="btn sm">${ic("check", "s")}만들기</button>
        </div>
      </form>`;
  } else if (state.modal === "ws-join") {
    content = `
      <h2 id="md-h">초대 코드로 참가</h2>
      <p class="sub">팀원에게 받은 워크스페이스 초대 코드(UUID)를 입력하세요.</p>
      <form id="form-ws-join" class="stack">
        <label class="fld">초대 코드
          <input class="inp" id="join-id" placeholder="xxxxxxxx-xxxx-xxxx-xxxx-xxxxxxxxxxxx" required autocomplete="off" />
        </label>
        <p class="err" id="modal-err">${esc(state.modalError)}</p>
        <div class="acts" style="justify-content:flex-end;margin-top:4px">
          <button type="button" class="btn gh sm" data-act="modal-x">취소</button>
          <button type="submit" class="btn sm">${ic("check", "s")}참가하기</button>
        </div>
      </form>`;
  } else if (state.modal === "ws-repo") {
    const ws = currentWorkspace();
    content = `
      <h2 id="md-h">연동 레포지토리 설정</h2>
      <p class="sub">비워 두고 저장하면 레포지토리 연동이 해제됩니다.</p>
      <form id="form-ws-repo" class="stack">
        <label class="fld">레포지토리 주소
          <input class="inp" id="repo-url-input" type="url" maxlength="500" placeholder="https://github.com/owner/repo" value="${esc(ws?.repositoryUrl || "")}" autocomplete="off" />
        </label>
        <p class="err" id="modal-err">${esc(state.modalError)}</p>
        <div class="acts" style="justify-content:flex-end;margin-top:4px">
          <button type="button" class="btn gh sm" data-act="modal-x">취소</button>
          <button type="submit" class="btn sm">${ic("check", "s")}저장</button>
        </div>
      </form>`;
  }

  layer.innerHTML = `<div class="mwrap" data-act="modal-bg"><div class="modal" role="dialog" aria-modal="true" aria-labelledby="md-h">${content}</div></div>`;
  const firstInput = layer.querySelector("input");
  if (firstInput) firstInput.focus();
}

// ───────────────────────── 렌더링 & 라우팅 ─────────────────────────

const VIEW_RENDERERS = {
  chat: vChat,
  dm: vDm,
  meet: () => unimplementedView("회의", "음성 회의, 실시간 자막, 회의 종료 후 자동 요약 기능은 아직 구현되지 않았습니다."),
  schedule: () => unimplementedView("일정표", "팀·개인 일정 통합 조회 및 Google Calendar 연동 기능은 아직 구현되지 않았습니다."),
  goals: () => unimplementedView("목표 달성 대시보드", "팀 목표 설정, AI 역할 분배 및 Todo 자동 체크 기능은 아직 구현되지 않았습니다."),
  files: vFiles,
  portfolio: () => unimplementedView("포트폴리오", "워크스페이스별 기여 기록 및 개인 포트폴리오 기능은 아직 구현되지 않았습니다."),
  settings: vSettings,
  contacts: () => unimplementedView("연락처", "Gmail 기반 친구 추가 및 연락처 관리 기능은 아직 구현되지 않았습니다. 1:1 대화는 상단 DM 메뉴에서 이용할 수 있습니다."),
};

function renderView() {
  const v = $("#view");
  if (!v) return;
  const renderer = VIEW_RENDERERS[state.view] || vChat;
  v.innerHTML = renderer();
}

function render() {
  const root = $("#root");
  if (!root) return;

  if (state.screen === "loading") {
    root.innerHTML = `<div class="screen-center"><span class="spin lg"></span></div>`;
    return;
  }

  if (state.screen === "login") {
    if (!$("#board")) {
      root.innerHTML = vLogin();
      setLoginPhase("sc");
      clearTimeout(loginTimer);
      loginTimer = setTimeout(() => setLoginPhase("as"), 450);
    }
    renderModal();
    return;
  }

  if (!$("#app")) {
    root.innerHTML = shellHtml();
  }
  const app = $("#app");
  app.classList.toggle("drw-open", state.drwOpen);
  const drw = $("#drw");
  if (drw) drw.inert = !state.drwOpen;

  renderFab();
  renderSide();
  renderView();
  renderModal();
}

async function loadActiveViewData() {
  if (state.screen !== "app") return;

  if (state.view === "chat") {
    const ws = currentWorkspace();
    if (!ws) return;
    clearUnread(`ws:${ws.id}`);
    renderMembersBar();
    loadWorkspaceMembers(ws.id);
    const targetWsId = ws.id;
    await loadHistory(
      () => rtcApi(`/api/messages/workspace/${targetWsId}?limit=50`),
      () => state.view === "chat" && state.wsId === targetWsId
    );
  } else if (state.view === "dm") {
    try { await loadUsers(); } catch { /* 기존 목록 사용 */ }
    if (state.view !== "dm") return;
    const others = otherUsers();
    if (others.length > 0 && (!state.dmUserId || !others.some((u) => u.id === state.dmUserId))) {
      state.dmUserId = others[0].id;
      renderView();
    }
    renderDmChips();
    if (!state.dmUserId) return;
    const targetUserId = state.dmUserId;
    clearUnread(`dm:${targetUserId}`);
    await loadHistory(
      () => rtcApi(`/api/messages/dm/${targetUserId}?limit=50`),
      () => state.view === "dm" && state.dmUserId === targetUserId
    );
  } else if (state.view === "files" && state.libTab === "git") {
    await loadGitHubRepos();
  }
}

function syncViewFromHash() {
  const h = location.hash.slice(1);
  state.view = VIEW_RENDERERS[h] ? h : "chat";
}

function go(viewName) {
  state.wsmOpen = false;
  if (location.hash.slice(1) === viewName) {
    state.view = viewName;
    renderSide();
    renderView();
    loadActiveViewData();
  } else {
    location.hash = viewName;
  }
}

window.addEventListener("hashchange", () => {
  if (state.screen !== "app") return;
  state.wsmOpen = false;
  syncViewFromHash();
  renderSide();
  renderView();
  loadActiveViewData();
});

// ───────────────────────── 이벤트 핸들러 ─────────────────────────

async function afterWorkspaceAdded(ws) {
  if (!state.workspaces.some((w) => w.id === ws.id)) {
    state.workspaces.push(ws);
  }
  state.modal = null;
  state.modalError = "";
  renderModal();
  await joinWorkspaceGroup(ws.id);
  openWorkspace(ws.id);
}

document.addEventListener("click", async (e) => {
  const goBtn = e.target.closest("[data-go]");
  if (goBtn) {
    e.preventDefault();
    go(goBtn.dataset.go);
    return;
  }

  const t = e.target.closest("[data-act]");
  if (!t) {
    if (state.wsmOpen && !e.target.closest(".wsx")) {
      state.wsmOpen = false;
      renderSide();
    }
    return;
  }

  const act = t.dataset.act;
  if (act === "modal-bg" && e.target !== t) return;

  switch (act) {
    case "place":
      if (state.lp === "as") setLoginPhase("dn");
      break;

    case "wsm":
      state.wsmOpen = !state.wsmOpen;
      renderSide();
      break;

    case "ws-select":
      openWorkspace(t.dataset.id);
      break;

    case "ws-copy-invite": {
      const ws = currentWorkspace();
      if (!ws) break;
      state.wsmOpen = false;
      renderSide();
      try {
        await navigator.clipboard.writeText(ws.id);
        toast("초대 코드를 복사했어요. 팀원에게 전달하세요.");
      } catch {
        prompt("초대 코드", ws.id);
      }
      break;
    }

    case "modal-open":
      state.wsmOpen = false;
      state.modal = t.dataset.modal;
      state.modalError = "";
      renderSide();
      renderModal();
      break;

    case "modal-x":
    case "modal-bg":
      state.modal = null;
      state.modalError = "";
      renderModal();
      break;

    case "open-dm":
    case "dm-with":
      openDm(t.dataset.id);
      break;

    case "fab":
      state.drwOpen = !state.drwOpen;
      render();
      break;

    case "drw-x":
      state.drwOpen = false;
      render();
      break;

    case "lib-tab":
      state.libTab = t.dataset.k;
      renderView();
      if (state.libTab === "git") loadGitHubRepos();
      break;

    case "gh-unlink":
      try {
        await api("/api/me/github", { method: "DELETE" });
        state.github = { connected: false, username: null, avatarUrl: null };
        state.repos = null;
        renderView();
        toast("GitHub 연동을 해제했어요.");
      } catch (err) {
        toast(err.message);
      }
      break;
  }
});

document.addEventListener("input", (e) => {
  if (e.target.id === "gh-filter-input") {
    state.ghFilter = e.target.value;
    if (state.repos) renderGitHubRepos();
  }
});

document.addEventListener("submit", async (e) => {
  const f = e.target;
  if (f.method?.toLowerCase() === "post" && f.action?.endsWith("/Account/Logout")) {
    return; // 실제 로그아웃 form POST 허용
  }
  e.preventDefault();

  // 팀 대화 전송
  if (f.id === "chat-form") {
    const input = $("#chat-input");
    const content = input?.value.trim();
    if (!content || !state.wsId) return;
    if (state.connection?.state !== signalR.HubConnectionState.Connected) {
      toast("RtcServer와 연결되어 있지 않아 보낼 수 없어요.");
      return;
    }
    input.value = "";
    try {
      await state.connection.invoke("SendWorkspaceMessage", state.wsId, content);
    } catch (err) {
      input.value = content;
      toast(`전송 실패: ${err.message}`);
    }
    return;
  }

  // DM 전송
  if (f.id === "dm-form") {
    const input = $("#dm-input");
    const content = input?.value.trim();
    if (!content || !state.dmUserId) return;
    if (state.connection?.state !== signalR.HubConnectionState.Connected) {
      toast("RtcServer와 연결되어 있지 않아 보낼 수 없어요.");
      return;
    }
    input.value = "";
    try {
      await state.connection.invoke("SendDirectMessage", state.dmUserId, content);
    } catch (err) {
      input.value = content;
      toast(`전송 실패: ${err.message}`);
    }
    return;
  }

  // 워크스페이스 생성
  if (f.id === "form-ws-create") {
    const name = $("#create-name")?.value.trim();
    const repositoryUrl = $("#create-repo")?.value.trim() || null;
    if (!name) return;
    try {
      const ws = await api("/api/workspaces", {
        method: "POST",
        body: JSON.stringify({ name, repositoryUrl }),
      });
      toast(`‘${ws.name}’ 워크스페이스를 만들었어요.`);
      await afterWorkspaceAdded(ws);
    } catch (err) {
      state.modalError = err.message;
      const errEl = $("#modal-err");
      if (errEl) errEl.textContent = err.message;
    }
    return;
  }

  // 워크스페이스 초대 코드 참가
  if (f.id === "form-ws-join") {
    const id = $("#join-id")?.value.trim();
    if (!/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(id)) {
      const msg = "초대 코드 형식이 올바르지 않아요.";
      state.modalError = msg;
      const errEl = $("#modal-err");
      if (errEl) errEl.textContent = msg;
      return;
    }
    try {
      const ws = await api(`/api/workspaces/${id}/join`, { method: "POST" });
      toast(`‘${ws.name}’ 워크스페이스에 참가했어요.`);
      await afterWorkspaceAdded(ws);
    } catch (err) {
      state.modalError = err.message;
      const errEl = $("#modal-err");
      if (errEl) errEl.textContent = err.message;
    }
    return;
  }

  // 워크스페이스 레포지토리 설정
  if (f.id === "form-ws-repo") {
    const ws = currentWorkspace();
    if (!ws) return;
    const repositoryUrl = $("#repo-url-input")?.value.trim() || null;
    try {
      const updated = await api(`/api/workspaces/${ws.id}/repository`, {
        method: "PUT",
        body: JSON.stringify({ repositoryUrl }),
      });
      const idx = state.workspaces.findIndex((w) => w.id === ws.id);
      if (idx !== -1) state.workspaces[idx] = updated;
      state.modal = null;
      state.modalError = "";
      renderModal();
      renderView();
      if (state.view === "chat") loadActiveViewData();
      toast(updated.repositoryUrl ? "연동 레포지토리를 저장했어요." : "레포지토리 연동을 해제했어요.");
    } catch (err) {
      state.modalError = err.message;
      const errEl = $("#modal-err");
      if (errEl) errEl.textContent = err.message;
    }
  }
});

document.addEventListener("keydown", (e) => {
  if (e.key !== "Escape") return;
  if (state.modal) {
    state.modal = null;
    state.modalError = "";
    renderModal();
    return;
  }
  if (state.drwOpen) {
    state.drwOpen = false;
    render();
    return;
  }
  if (state.wsmOpen) {
    state.wsmOpen = false;
    renderSide();
  }
});

boot();
