// Jobscord 웹 클라이언트
//  - MainServer (이 페이지를 서빙): Google/GitHub 로그인(쿠키), 내 정보, 사용자/워크스페이스 관리, RtcServer용 JWT 발급
//  - RtcServer (RtcServer:BaseUrl): SignalR 실시간 채팅(/hubs/chat) + 이전 메시지 조회(/api/messages)

const state = {
  me: null,               // { id, login, name, avatarUrl }
  github: { connected: false, username: null, avatarUrl: null },
  rtcUrl: "",
  token: null,            // { token, expiresAt }
  connection: null,
  users: new Map(),       // id -> user
  workspaces: [],         // [{ id, name, ownerId, createdAt }]
  view: null,             // { type: "workspace", id } | { type: "dm", id } | { type: "dm-home" } | { type: "github" }
  unread: new Map(),      // "ws:<id>" | "dm:<id>" -> count
  lastMsg: null,          // 메시지 묶음 표시용 { senderId, at }
  repos: null,
};

const $ = (id) => document.getElementById(id);

// ───────────────────────── 공통 유틸 ─────────────────────────

async function api(path, options = {}) {
  const res = await fetch(path, {
    credentials: "same-origin",
    headers: { "Content-Type": "application/json" },
    ...options,
  });
  if (res.status === 401) {
    showScreen("login");
    throw new Error("로그인이 필요합니다.");
  }
  if (!res.ok) {
    let message = `요청 실패 (${res.status})`;
    try { message = (await res.json()).message ?? message; } catch { /* 본문 없음 */ }
    throw new Error(message);
  }
  return res.status === 204 ? null : res.json();
}

// RtcServer용 JWT: 만료 1분 전까지 재사용, 이후 MainServer에서 새로 발급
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

function el(tag, props = {}, ...children) {
  const node = document.createElement(tag);
  for (const [k, v] of Object.entries(props)) {
    if (k === "class") node.className = v;
    else if (k === "on") Object.entries(v).forEach(([ev, fn]) => node.addEventListener(ev, fn));
    else if (v !== undefined && v !== null) node.setAttribute(k, v);
  }
  for (const c of children.flat()) {
    if (c !== null && c !== undefined) node.append(c instanceof Node ? c : document.createTextNode(String(c)));
  }
  return node;
}

function showScreen(name) {
  for (const s of ["loading", "login", "app"]) $(`screen-${s}`).classList.toggle("hidden", s !== name);
}

function showView(name) {
  for (const v of ["chat", "github", "empty"]) $(`view-${v}`).classList.toggle("hidden", v !== name);
}

let toastTimer;
function toast(text) {
  const t = $("toast");
  t.textContent = text;
  t.classList.remove("hidden");
  clearTimeout(toastTimer);
  toastTimer = setTimeout(() => t.classList.add("hidden"), 2500);
}

function displayName(user) {
  return user ? (user.name || user.login) : "알 수 없는 사용자";
}

function avatarOf(user) {
  return user?.avatarUrl || "data:image/svg+xml;utf8," + encodeURIComponent(
    `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 40 40"><rect width="40" height="40" fill="#5b7cfa"/>` +
    `<text x="20" y="26" font-size="18" text-anchor="middle" fill="white" font-family="sans-serif">` +
    `${(user?.login || "?")[0].toUpperCase()}</text></svg>`);
}

function initials(name) {
  return name.trim().split(/\s+/).map((w) => w[0]).join("").slice(0, 2).toUpperCase();
}

const timeFmt = new Intl.DateTimeFormat("ko-KR", { hour: "numeric", minute: "2-digit" });
const dayFmt = new Intl.DateTimeFormat("ko-KR", { year: "numeric", month: "long", day: "numeric", weekday: "short" });

// ───────────────────────── 시작 ─────────────────────────

async function boot() {
  try {
    const me = await api("/api/me");
    state.me = me.user;
    state.github = me.gitHub || { connected: false, username: null, avatarUrl: null };
    state.rtcUrl = me.rtcServerUrl.replace(/\/$/, "");
  } catch {
    showScreen("login");
    return;
  }

  $("me-name").textContent = displayName(state.me);
  $("me-avatar").src = avatarOf(state.me);
  showScreen("app");

  const params = new URLSearchParams(location.search);
  if (params.get("linked") === "github") {
    toast("GitHub 계정이 연동되었어요.");
    history.replaceState({}, "", location.pathname);
  } else if (params.get("error") === "github_already_linked") {
    toast("이미 다른 계정에 연동된 GitHub 계정입니다.");
    history.replaceState({}, "", location.pathname);
  }

  await Promise.all([loadUsers(), loadWorkspaces()]);
  renderRail();
  openDmHome();
  connectHub();
}

async function loadUsers() {
  const list = await api("/api/users");
  state.users = new Map(list.map((u) => [u.id, u]));
}

async function loadWorkspaces() {
  state.workspaces = await api("/api/workspaces");
}

// ───────────────────────── SignalR ─────────────────────────

function setConn(status, text) {
  const c = $("conn-status");
  c.classList.toggle("ok", status === "ok");
  c.classList.toggle("bad", status === "bad");
  c.querySelector(".conn-text").textContent = text;
}

async function connectHub() {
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
    await joinAllWorkspaces(); // 재연결되면 새 ConnectionId라 그룹에 다시 들어가야 함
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

// 내가 속한 모든 워크스페이스 그룹에 들어가 있어야 다른 방의 새 메시지 알림도 받을 수 있음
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

async function onWorkspaceMessage(msg) {
  if (state.view?.type === "workspace" && state.view.id === msg.workspaceId) {
    await ensureUser(msg.senderId);
    appendMessage(msg);
  } else if (msg.senderId !== state.me.id) {
    bumpUnread(`ws:${msg.workspaceId}`);
  }
}

async function onDirectMessage(msg) {
  const otherId = msg.senderId === state.me.id ? msg.receiverId : msg.senderId;
  await ensureUser(otherId);

  if (state.view?.type === "dm" && state.view.id === otherId) {
    appendMessage(msg);
  } else if (msg.senderId !== state.me.id) {
    bumpUnread(`dm:${otherId}`);
    if (state.view?.type === "dm-home" || state.view?.type === "dm") renderDmSidebar();
  }
}

// 처음 보는 사용자의 메시지가 오면 목록을 새로 받아옴
async function ensureUser(id) {
  if (!state.users.has(id)) {
    try { await loadUsers(); } catch { /* 이름 대신 '알 수 없는 사용자' 표시 */ }
  }
}

// ───────────────────────── 안 읽은 메시지 ─────────────────────────

function bumpUnread(key) {
  state.unread.set(key, (state.unread.get(key) || 0) + 1);
  renderBadges();
}

function clearUnread(key) {
  state.unread.delete(key);
  renderBadges();
}

function renderBadges() {
  let dmTotal = 0;
  for (const [k, n] of state.unread) if (k.startsWith("dm:")) dmTotal += n;
  setBadge($("badge-dm"), dmTotal);

  for (const ws of state.workspaces) {
    const badge = document.querySelector(`[data-ws="${ws.id}"] .badge`);
    if (badge) setBadge(badge, state.unread.get(`ws:${ws.id}`) || 0);
  }
}

function setBadge(node, n) {
  node.textContent = n > 99 ? "99+" : String(n);
  node.classList.toggle("hidden", n === 0);
}

// ───────────────────────── 왼쪽 레일 ─────────────────────────

function renderRail() {
  const box = $("rail-workspaces");
  box.replaceChildren(...state.workspaces.map((ws) =>
    el("button", {
      class: "rail-btn", title: ws.name, "data-ws": ws.id,
      on: { click: () => openWorkspace(ws.id) },
    }, initials(ws.name), el("span", { class: "badge hidden" }))
  ));
  renderBadges();
  highlightRail();
}

function highlightRail() {
  const v = state.view;
  $("rail-dm").classList.toggle("active", v?.type === "dm" || v?.type === "dm-home");
  $("rail-github").classList.toggle("active", v?.type === "github");
  document.querySelectorAll("[data-ws]").forEach((b) =>
    b.classList.toggle("active", v?.type === "workspace" && v.id === b.dataset.ws));
}

// ───────────────────────── DM ─────────────────────────

function openDmHome() {
  state.view = { type: "dm-home" };
  highlightRail();
  renderDmSidebar();
  showView("empty");
}

function renderDmSidebar() {
  $("sidebar-title").textContent = "다이렉트 메시지";
  $("btn-invite").classList.add("hidden");

  const others = [...state.users.values()].filter((u) => u.id !== state.me.id);
  const list = $("sidebar-list");

  if (others.length === 0) {
    list.replaceChildren(el("div", { class: "side-empty" },
      "아직 다른 사용자가 없어요. 팀원이 로그인하면 여기에 표시됩니다."));
    return;
  }

  list.replaceChildren(
    el("div", { class: "side-label" }, `사용자 — ${others.length}`),
    ...others.map((u) => {
      const count = state.unread.get(`dm:${u.id}`) || 0;
      return el("button", {
        class: "side-item" + (state.view?.type === "dm" && state.view.id === u.id ? " active" : ""),
        on: { click: () => openDm(u.id) },
      },
        el("img", { class: "avatar sm", src: avatarOf(u), alt: "" }),
        el("span", { class: "name" }, displayName(u)),
        count ? el("span", { class: "count" }, count) : null);
    }));
}

async function openDm(userId) {
  state.view = { type: "dm", id: userId };
  clearUnread(`dm:${userId}`);
  highlightRail();
  renderDmSidebar();

  const user = state.users.get(userId);
  $("chat-icon").textContent = "@";
  $("chat-title").textContent = displayName(user);
  $("chat-sub").textContent = user ? `@${user.login}` : "";
  $("chat-repo-link").classList.add("hidden");
  $("btn-repo-edit").classList.add("hidden");
  $("composer-input").placeholder = `@${displayName(user)}에게 메시지 보내기`;
  showView("chat");

  // RtcServer: 이전 DM 조회 (상대가 보낸 메시지는 자동 읽음 처리)
  await loadHistory(() => rtcApi(`/api/messages/dm/${userId}?limit=50`), userId);
}

// ───────────────────────── 워크스페이스 ─────────────────────────

async function openWorkspace(id) {
  const ws = state.workspaces.find((w) => w.id === id);
  if (!ws) return;

  state.view = { type: "workspace", id };
  clearUnread(`ws:${id}`);
  highlightRail();

  $("sidebar-title").textContent = ws.name;
  $("btn-invite").classList.remove("hidden");
  $("chat-icon").textContent = "#";
  $("chat-title").textContent = ws.name;
  $("chat-sub").textContent = "";
  renderWorkspaceRepo(ws);
  $("composer-input").placeholder = `#${ws.name}에 메시지 보내기`;
  showView("chat");

  renderMembers(id);
  await loadHistory(() => rtcApi(`/api/messages/workspace/${id}?limit=50`), id);
}

function renderWorkspaceRepo(ws) {
  const link = $("chat-repo-link");
  const btn = $("btn-repo-edit");
  btn.classList.remove("hidden");

  if (ws.repositoryUrl) {
    link.href = ws.repositoryUrl;
    link.textContent = ws.repositoryUrl.replace(/^https?:\/\//i, "");
    link.title = ws.repositoryUrl;
    link.classList.remove("hidden");
    btn.textContent = "레포 수정";
  } else {
    link.classList.add("hidden");
    btn.textContent = "레포 연동";
  }
}

async function renderMembers(id) {
  const list = $("sidebar-list");
  list.replaceChildren(el("div", { class: "side-empty" }, "불러오는 중…"));
  try {
    const members = await api(`/api/workspaces/${id}/members`);
    members.forEach((m) => state.users.set(m.id, m));
    if (state.view?.type !== "workspace" || state.view.id !== id) return;

    list.replaceChildren(
      el("div", { class: "side-label" }, `멤버 — ${members.length}`),
      ...members.map((m) => {
        const isMe = m.id === state.me.id;
        return el("button", {
          class: "side-item" + (isMe ? " static" : ""),
          title: isMe ? "" : "1:1 메시지 보내기",
          on: { click: () => { if (!isMe) openDm(m.id); } },
        },
          el("img", { class: "avatar sm", src: avatarOf(m), alt: "" }),
          el("span", { class: "name" }, displayName(m) + (isMe ? " (나)" : "")));
      }));
  } catch (err) {
    list.replaceChildren(el("div", { class: "side-empty" }, err.message));
  }
}

$("btn-invite").addEventListener("click", async () => {
  if (state.view?.type !== "workspace") return;
  try {
    await navigator.clipboard.writeText(state.view.id);
    toast("초대 코드를 복사했어요. 팀원에게 전달하세요.");
  } catch {
    prompt("초대 코드", state.view.id);
  }
});

// ───────────────────────── 메시지 표시 ─────────────────────────

async function loadHistory(fetcher, viewId) {
  const box = $("messages");
  box.replaceChildren(el("div", { class: "messages-empty" }, "불러오는 중…"));
  state.lastMsg = null;

  try {
    const list = await fetcher();
    if (state.view?.id !== viewId) return; // 그새 다른 방으로 이동함

    const unknown = list.some((m) => !state.users.has(m.senderId));
    if (unknown) await loadUsers();

    box.replaceChildren();
    if (list.length === 0) {
      box.append(el("div", { class: "messages-empty" }, "첫 메시지를 보내 대화를 시작해 보세요."));
    }
    list.forEach(appendMessage);
  } catch (err) {
    box.replaceChildren(el("div", { class: "messages-empty" }, err.message));
  }
}

function appendMessage(msg) {
  const box = $("messages");
  box.querySelector(".messages-empty")?.remove();

  const at = new Date(msg.createdAt);
  const prev = state.lastMsg;

  if (!prev || prev.at.toDateString() !== at.toDateString()) {
    box.append(el("div", { class: "day-sep" }, dayFmt.format(at)));
  }

  // 같은 사람이 5분 안에 이어서 보낸 메시지는 이름/아바타 생략
  const continued = prev && prev.senderId === msg.senderId
    && at - prev.at < 5 * 60_000 && prev.at.toDateString() === at.toDateString();

  const nearBottom = box.scrollHeight - box.scrollTop - box.clientHeight < 80;
  const user = state.users.get(msg.senderId);

  box.append(continued
    ? el("div", { class: "msg cont", title: timeFmt.format(at) },
        el("div"), el("div", { class: "msg-body" }, msg.content))
    : el("div", { class: "msg first" },
        el("img", { class: "avatar lg", src: avatarOf(user), alt: "" }),
        el("div", { class: "msg-head" },
          el("span", { class: "msg-author" }, displayName(user)),
          el("span", { class: "msg-time" }, timeFmt.format(at))),
        el("div", { class: "msg-body" }, msg.content)));

  state.lastMsg = { senderId: msg.senderId, at };
  if (nearBottom || msg.senderId === state.me.id) box.scrollTop = box.scrollHeight;
}

$("composer").addEventListener("submit", async (e) => {
  e.preventDefault();
  const input = $("composer-input");
  const content = input.value.trim();
  if (!content || !state.view) return;

  if (state.connection?.state !== signalR.HubConnectionState.Connected) {
    toast("RtcServer와 연결되어 있지 않아 보낼 수 없어요.");
    return;
  }

  input.value = "";
  try {
    if (state.view.type === "workspace") {
      await state.connection.invoke("SendWorkspaceMessage", state.view.id, content);
    } else if (state.view.type === "dm") {
      await state.connection.invoke("SendDirectMessage", state.view.id, content);
    }
  } catch (err) {
    input.value = content;
    toast(`전송 실패: ${err.message}`);
  }
});

// ───────────────────────── GitHub 레포 ─────────────────────────

async function openGitHub() {
  state.view = { type: "github" };
  highlightRail();
  renderDmSidebar();
  showView("github");

  if (!state.repos) {
    $("gh-repos").replaceChildren(el("div", { class: "muted" }, "GitHub에서 불러오는 중…"));
    try {
      state.repos = await api("/api/github/repos");
    } catch (err) {
      $("gh-repos").replaceChildren(el("div", { class: "muted" }, err.message));
      return;
    }
  }

  const { user, repos } = state.repos;
  $("gh-profile").replaceChildren(
    el("img", { src: user.avatar_url || avatarOf(state.me), alt: "" }),
    el("div", {},
      el("a", { href: user.html_url, target: "_blank", rel: "noopener" }, user.name || user.login),
      el("div", { class: "muted small" },
        `@${user.login} · 공개 ${user.public_repos}` +
        (user.total_private_repos != null ? ` · 비공개 ${user.total_private_repos}` : "") +
        ` · 전체 ${repos.length}개`)));
  renderRepos();
}

function renderRepos() {
  const q = $("gh-filter").value.trim().toLowerCase();
  const repos = state.repos.repos.filter((r) => r.full_name.toLowerCase().includes(q));

  $("gh-repos").replaceChildren(...(repos.length ? repos.map((r) =>
    el("a", { class: "repo", href: r.html_url, target: "_blank", rel: "noopener" },
      el("div", { class: "repo-name", title: r.full_name }, r.full_name),
      el("div", { class: "repo-desc" }, r.description || "설명 없음"),
      el("div", { class: "repo-meta" },
        r.private ? el("span", { class: "tag" }, "Private") : el("span", { class: "tag" }, "Public"),
        r.fork ? el("span", { class: "tag" }, "Fork") : null,
        r.language ? el("span", {}, r.language) : null,
        el("span", {}, `★ ${r.stargazers_count}`),
        el("span", {}, `${new Date(r.updated_at).toLocaleDateString("ko-KR")} 업데이트`)))
  ) : [el("div", { class: "muted" }, "레포가 없습니다.")]));
}

$("gh-filter").addEventListener("input", () => state.repos && renderRepos());

// ───────────────────────── 모달: 워크스페이스 생성/참가 ─────────────────────────

function openModal() {
  $("modal-error").textContent = "";
  $("create-name").value = "";
  $("create-repo").value = "";
  $("join-id").value = "";
  $("modal").classList.remove("hidden");
  $("create-name").focus();
}
function closeModal() { $("modal").classList.add("hidden"); }

function openRepoModal() {
  if (state.view?.type !== "workspace") return;
  const ws = state.workspaces.find((w) => w.id === state.view.id);
  if (!ws) return;

  $("modal-repo-error").textContent = "";
  $("repo-url-input").value = ws.repositoryUrl || "";
  $("modal-repo").classList.remove("hidden");
  $("repo-url-input").focus();
}
function closeRepoModal() { $("modal-repo").classList.add("hidden"); }

function openProfileModal() {
  if (!state.me) return;
  $("modal-profile-error").textContent = "";
  $("profile-avatar").src = avatarOf(state.me);
  $("profile-name").textContent = displayName(state.me);
  $("profile-login").textContent = state.me.login || "";
  renderProfileGitHub();
  $("modal-profile").classList.remove("hidden");
}
function closeProfileModal() { $("modal-profile").classList.add("hidden"); }

function renderProfileGitHub() {
  const status = $("profile-gh-status");
  const linkBtn = $("btn-gh-link");
  const unlinkBtn = $("btn-gh-unlink");

  if (state.github?.connected) {
    status.replaceChildren(
      el("span", { class: "status-dot" }),
      state.github.avatarUrl ? el("img", { class: "avatar sm", src: state.github.avatarUrl, alt: "" }) : null,
      el("span", {}, `연동됨 (@${state.github.username || "GitHub"})`));
    linkBtn.classList.add("hidden");
    unlinkBtn.classList.remove("hidden");
  } else {
    status.replaceChildren(el("span", { class: "muted" }, "연동된 GitHub 계정이 없습니다."));
    linkBtn.classList.remove("hidden");
    unlinkBtn.classList.add("hidden");
  }
}

async function afterWorkspaceAdded(ws) {
  if (!state.workspaces.some((w) => w.id === ws.id)) state.workspaces.push(ws);
  renderRail();
  await joinWorkspaceGroup(ws.id);
  closeModal();
  openWorkspace(ws.id);
}

$("form-create").addEventListener("submit", async (e) => {
  e.preventDefault();
  try {
    const repositoryUrl = $("create-repo").value.trim() || null;
    const ws = await api("/api/workspaces", {
      method: "POST",
      body: JSON.stringify({ name: $("create-name").value, repositoryUrl }),
    });
    await afterWorkspaceAdded(ws);
  } catch (err) {
    $("modal-error").textContent = err.message;
  }
});

$("form-repo").addEventListener("submit", async (e) => {
  e.preventDefault();
  if (state.view?.type !== "workspace") return;
  const wsId = state.view.id;
  try {
    const repositoryUrl = $("repo-url-input").value.trim() || null;
    const updated = await api(`/api/workspaces/${wsId}/repository`, {
      method: "PUT",
      body: JSON.stringify({ repositoryUrl }),
    });
    const idx = state.workspaces.findIndex((w) => w.id === wsId);
    if (idx !== -1) state.workspaces[idx] = updated;
    renderWorkspaceRepo(updated);
    closeRepoModal();
    toast(updated.repositoryUrl ? "연동 레포지토리를 저장했어요." : "레포지토리 연동을 해제했어요.");
  } catch (err) {
    $("modal-repo-error").textContent = err.message;
  }
});

$("form-join").addEventListener("submit", async (e) => {
  e.preventDefault();
  const id = $("join-id").value.trim();
  if (!/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(id)) {
    $("modal-error").textContent = "초대 코드 형식이 올바르지 않아요.";
    return;
  }
  try {
    const ws = await api(`/api/workspaces/${id}/join`, { method: "POST" });
    await afterWorkspaceAdded(ws);
  } catch (err) {
    $("modal-error").textContent = err.message;
  }
});

$("btn-gh-unlink").addEventListener("click", async () => {
  $("modal-profile-error").textContent = "";
  try {
    await api("/api/me/github", { method: "DELETE" });
    state.github = { connected: false, username: null, avatarUrl: null };
    state.repos = null;
    renderProfileGitHub();
    toast("GitHub 연동을 해제했어요.");
  } catch (err) {
    $("modal-profile-error").textContent = err.message;
  }
});

$("rail-add").addEventListener("click", openModal);
$("modal-close").addEventListener("click", closeModal);
$("modal").addEventListener("click", (e) => { if (e.target.id === "modal") closeModal(); });
$("btn-repo-edit").addEventListener("click", openRepoModal);
$("modal-repo-close").addEventListener("click", closeRepoModal);
$("modal-repo").addEventListener("click", (e) => { if (e.target.id === "modal-repo") closeRepoModal(); });
$("btn-profile").addEventListener("click", openProfileModal);
$("modal-profile-close").addEventListener("click", closeProfileModal);
$("modal-profile").addEventListener("click", (e) => { if (e.target.id === "modal-profile") closeProfileModal(); });
document.addEventListener("keydown", (e) => {
  if (e.key === "Escape") {
    closeModal();
    closeRepoModal();
    closeProfileModal();
  }
});

$("rail-dm").addEventListener("click", async () => {
  try { await loadUsers(); } catch { /* 기존 목록 사용 */ }
  openDmHome();
});
$("rail-github").addEventListener("click", openGitHub);

boot();
