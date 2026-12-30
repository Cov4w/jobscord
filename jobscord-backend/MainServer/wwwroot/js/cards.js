// AI 승인 카드 목록 (docs/UI_SPEC.md 6.2.1, API_SPEC.md v1.5.3 "카드 표시 정보")
// 서버와 직접 통신하지 않는다. app.js가 아래 client를 만들어 넘긴다.
//   client.list() → 카드[]                         client.get(id) → 카드
//   client.save(id, version, form) → 카드          client.approve(id, version) → { card, event_id }
//   client.reject(id, version) → 카드              client.correct(id, version) → 카드
//   client.retry(id, version, eventId) → { card, event_id }
// 실패하면 { status, code, message }를 가진 오류를 던진다.
"use strict";

const PuzzleCards = (() => {
  const esc = (s) => String(s ?? "").replace(/[&<>"']/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));
  const ic = (n) => `<svg class="ic s" aria-hidden="true"><use href="#i-${n}"></use></svg>`;

  const KIND = {
    event_create: ["새 일정", "cal"], event_update: ["일정 변경", "cal"], event_cancel: ["일정 취소", "cal"],
    meeting_reservation: ["회의 예약", "mic"], todo: ["할 일", "check"], decision: ["결정", "checkc"],
    minutes: ["회의록", "doc"], resource: ["공유 자료", "folder"], github_issue: ["GitHub 이슈", "code"],
  };
  const CLOSED = ["executed", "rejected", "expired"];
  const EVENT = ["event_create", "event_update", "meeting_reservation"];
  const FIELD = {
    title: "제목", content: "결정 내용", reason: "이유", start: "시작", end: "종료", all_day: "종일", scope: "구분",
    assignee_id: "담당자", due: "마감일", completed: "완료 여부", body: "본문", repository: "저장소", destination: "저장 위치",
  };
  const FORM = {
    event_create: ["title", "all_day", "start", "end", "scope"], event_update: ["title", "all_day", "start", "end", "scope"],
    meeting_reservation: ["title", "all_day", "start", "end", "scope"], event_cancel: [],
    todo: ["title", "assignee_id", "due", "completed"], decision: ["content", "reason"],
    minutes: ["title", "body", "destination"], resource: ["title", "body", "destination"], github_issue: ["repository", "title", "body"],
  };
  const CHOICES = {
    scope: [["team", "팀 일정"], ["personal", "개인 일정"]],
    destination: [["internal", "자료실"]],
  };
  const SERVICE = { internal: "Puzzle", google_calendar: "Google Calendar", github: "GitHub" };

  // ── 날짜 (비표준 문자열에도 RangeError 없이 안전하게 폴백) ──
  const pad = (n) => String(n).padStart(2, "0");
  const isDate = (v) => /^\d{4}-\d{2}-\d{2}$/.test(v || "");
  const toDate = (v) => {
    if (!v || typeof v !== "string") return null;
    const d = isDate(v) ? new Date(v + "T00:00:00") : new Date(v);
    return Number.isNaN(d.getTime()) ? null : d;
  };
  const validDate = (v) => toDate(v) !== null;
  const dayOf = (v) => { const d = toDate(v); return d ? `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}` : ""; };
  const timeOf = (v) => { const d = toDate(v); return d ? `${pad(d.getHours())}:${pad(d.getMinutes())}` : ""; };
  const dayFmt = new Intl.DateTimeFormat("ko-KR", { month: "long", day: "numeric", weekday: "short" });
  const day = (v) => { const d = toDate(v); return d ? dayFmt.format(d) : String(v || ""); };
  function when(f) {
    if (!f.start) return "날짜와 시간 미정";
    if (!validDate(f.start)) return String(f.start);
    if (f.all_day) return day(f.start) + (validDate(f.end) && dayOf(f.end) !== dayOf(f.start) ? ` ~ ${day(f.end)}` : "") + " 종일";
    const end = !validDate(f.end) ? " (종료 시간 미정)" : dayOf(f.end) === dayOf(f.start) ? `~${timeOf(f.end)}` : ` ~ ${day(f.end)} ${timeOf(f.end)}`;
    return `${day(f.start)} ${timeOf(f.start)}${end}`;
  }

  const failed = (c) => c.status === "approved" && c.execution_status === "failed";
  // 외부 서비스에서 실행됐는지 알 수 없는 카드. 중복 실행을 막으려고 서버가 다시 시도를 받지 않는다.
  const unknown = (c) => c.status === "approved" && c.execution_status === "unknown_result";
  const waiting = (c) => c.status === "pending" || failed(c);
  const titleOf = (c) => c.view.form?.title || c.view.form?.content || c.view.title;
  // 연결이 끊긴 외부 서비스. 캘린더는 나중에 동기화할 수 있어 승인을 막지 않는다.
  const unlinked = (c) => c.view.targets.find((t) => t.connected === false && t.service !== "google_calendar");

  function blockReason(c) {
    const f = c.view.form || {}, t = unlinked(c);
    if (t) return `${SERVICE[t.service] || t.service} 계정을 연결하면 승인할 수 있습니다.`;
    if ((c.view.similar_events || []).length > 1 && f.target_event_id === undefined) return "바꿀 일정을 고르면 승인할 수 있습니다.";
    if (c.view.kind === "todo" && (!f.assignee_id || f.assignee_id === "UNASSIGNED")) return "담당자를 고르면 승인할 수 있습니다.";
    if (EVENT.includes(c.view.kind) && (!validDate(f.start) || !validDate(f.end))) return "시작과 종료를 올바른 날짜·시간으로 입력하면 승인할 수 있습니다.";
    if (c.view.kind === "github_issue" && !f.repository) return "저장소를 입력하면 승인할 수 있습니다.";
    return "";
  }

  function validate(kind, f) {
    for (const k of ["title", "content"]) if (FORM[kind].includes(k) && !String(f[k] || "").trim()) return [k, `${FIELD[k]}을 입력해 주세요.`];
    if (EVENT.includes(kind) && f.start && f.end) {
      const a = toDate(f.start), b = toDate(f.end);
      if (!a || !b) return ["start", "올바른 날짜와 시간을 입력해 주세요."];
      if (f.all_day ? b < a : b <= a) return ["end", f.all_day ? "종료일은 시작일보다 빠를 수 없습니다." : "종료는 시작보다 늦어야 합니다."];
    }
    return null;
  }

  // ── 움직임 ── 카드가 들어오고, 나가고, 자리를 옮기는 것을 보여 준다. "동작 줄이기"를 켰으면 바로 바뀐다.
  const OUT = "cubic-bezier(.16, 1, .3, 1)";
  const still = () => matchMedia("(prefers-reduced-motion: reduce)").matches;
  const parts = (root) => [...root.querySelectorAll(".ac:not(.gone), .grp")];
  const partId = (e) => e.dataset.id || "g:" + e.dataset.g;

  function enter(els) {
    if (still()) return;
    els.forEach((e, i) => e.animate([{ opacity: 0, transform: "translateY(18px)" }, {}], { duration: 420, delay: 90 + Math.min(i, 6) * 60, easing: OUT, fill: "backwards" }));
  }

  // 다시 그리기 전의 자리와 모습을 기억한다.
  function remember(root) {
    const from = root.getBoundingClientRect();
    return new Map(parts(root).map((e) => {
      const r = e.getBoundingClientRect();
      return [partId(e), { el: e, top: r.top - from.top, left: r.left - from.left, width: r.width, height: r.height, pill: e.querySelector(".hd .pill:last-child")?.textContent }];
    }));
  }

  function settle(root, old) {
    if (still() || !root.offsetWidth) return;
    const from = root.getBoundingClientRect().top, now = parts(root), fresh = [];
    const boxes = now.map((e) => e.getBoundingClientRect()), ids = new Set(now.map(partId));
    // 처리해서 사라진 카드. 먼저 내보낸 뒤 아래 카드가 올라와야 글자가 겹쳐 보이지 않는다.
    const leaving = [...old].filter(([id, was]) => was.el.dataset.id && !ids.has(id)).map(([, was]) => was), delay = leaving.length ? 160 : 0;
    now.forEach((e, i) => {
      const was = old.get(partId(e)), box = boxes[i];
      if (!was) return fresh.push(e);
      const dy = was.top - (box.top - from), grown = box.height - was.height;
      if (Math.abs(dy) > 1) e.animate([{ transform: `translateY(${dy}px)` }, {}], { duration: 340, delay, easing: OUT, fill: "backwards" });
      if (grown > 8) e.animate([{ clipPath: `inset(0 0 ${grown}px round 12px)` }, { clipPath: "inset(0 0 0 round 12px)" }], { duration: 340, easing: OUT });
      const pill = e.querySelector(".hd .pill:last-child");
      if (pill && was.pill !== pill.textContent) {
        pill.animate([{ opacity: 0, transform: "scale(.6)" }, {}], { duration: 320, easing: OUT });
        if (pill.classList.contains("ok")) e.animate([{ background: "var(--teL)", borderColor: "var(--te)" }, {}], { duration: 1100, easing: "ease-out" });
      }
    });
    enter(fresh);
    for (const was of leaving) {
      const g = was.el;
      g.classList.add("gone");
      g.inert = true;
      g.setAttribute("aria-hidden", "true");
      g.removeAttribute("data-id");
      g.querySelectorAll("[id]").forEach((x) => x.removeAttribute("id"));
      g.style.cssText = `position:absolute;margin:0;top:${was.top}px;left:${was.left}px;width:${was.width}px;height:${was.height}px;overflow:hidden;pointer-events:none`;
      root.append(g);
      g.animate({ opacity: 0, transform: "translateX(36px)" }, { duration: 180, easing: "ease-in", fill: "forwards" }).onfinish = () => g.remove();
    }
  }

  function mount(root, { client, members = [], onCount = () => {}, toast = () => {}, art = "" }) {
    let cards = [], phase = "loading", gone = false;
    const ui = new Map(); // card_id → { draft, busy, confirm, error, conflict }
    const uiOf = (id) => { if (!ui.has(id)) ui.set(id, {}); return ui.get(id); };
    const find = (id) => cards.find((c) => c.card_id === id);
    const nameOf = (id) => members.find((m) => m.id === id)?.name || "미확정";

    const show = (k, v, f) => v === undefined || v === null || v === "" ? "없음"
      : k === "assignee_id" ? nameOf(v)
        : k === "all_day" || k === "completed" ? (v ? "예" : "아니요")
          : CHOICES[k] ? CHOICES[k].find((x) => x[0] === v)?.[1] || v
            : k === "start" || k === "end" ? day(v) + (isDate(v) || f?.all_day ? "" : ` ${timeOf(v)}`)
              : k === "due" ? day(v) : String(v);

    // ── 그리기 ──
    function pill(c) {
      const [cls, text] = (failed(c) ? ["no", "실행 실패"] : unknown(c) ? ["wt", "외부 결과 확인 필요"] : {
        draft: ["", "초안"], reconciling: ["", "정리 중"], pending: ["wt", "승인 대기"], awaiting_consent: ["wt", "동의 대기"],
        approved: ["co", "승인됨 · 실행 중"], executed: ["ok", "실행 완료"], rejected: ["", "반려됨"],
      }[c.status]) || ["", c.status || "대기"];
      const spin = c.status === "approved" && !failed(c) && !unknown(c) ? `<span class="spin" style="width:11px;height:11px"></span>` : "";
      return `<span class="pill ${cls}">${spin}${text}</span>`;
    }

    function input(c, k, f) {
      const id = `cd-${c.card_id}-${k}`, a = `id="${id}" data-field="${k}"`, v = f[k];
      let html;
      if (k === "all_day" || k === "completed") return `<label class="ck w"><input type="checkbox" ${a} ${v ? "checked" : ""}>${k === "completed" ? "이미 끝난 일" : FIELD[k]}</label>`;
      if (k === "assignee_id") html = `<select class="inp" ${a}><option value="UNASSIGNED">미확정</option>${members.map((m) => `<option value="${esc(m.id)}" ${m.id === v ? "selected" : ""}>${esc(m.name)}</option>`).join("")}</select>`;
      else if (CHOICES[k]) html = `<select class="inp" ${a}>${CHOICES[k].map(([x, t]) => `<option value="${x}" ${x === v ? "selected" : ""}>${t}</option>`).join("")}</select>`;
      else if (k === "body" || k === "reason") html = `<textarea class="inp" ${a} maxlength="5000">${esc(v)}</textarea>`;
      else if (k === "due" || (f.all_day && (k === "start" || k === "end"))) html = `<input class="inp" type="date" ${a} value="${validDate(v) ? dayOf(v) : ""}">`;
      else if (k === "start" || k === "end") html = `<input class="inp" type="datetime-local" ${a} value="${validDate(v) ? `${dayOf(v)}T${timeOf(v)}` : ""}">`;
      else html = `<input class="inp" ${a} maxlength="200" value="${esc(v)}" autocomplete="off">`;
      return `<label class="fld ${["scope", "due", "assignee_id", "destination"].includes(k) ? "" : "w"}">${FIELD[k]}${html}<span class="err" id="${id}-e"></span></label>`;
    }

    function conflictHtml(c, u) {
      const now = c.view.form || {}, mine = u.conflict;
      const keys = FORM[c.view.kind].filter((k) => String(now[k] ?? "") !== String(mine[k] ?? ""));
      const col = (t, f) => `<div><h4>${t}</h4>${keys.map((k) => `<p><span>${FIELD[k]}</span> ${esc(show(k, f[k], f))}</p>`).join("") || "<p>같은 내용입니다.</p>"}</div>`;
      const open = c.status === "pending";
      return `<div class="note w" style="margin-top:10px"><span class="t">${open ? "다른 팀원이 먼저 수정했습니다. 두 내용을 비교해 주세요." : "다른 팀원이 먼저 처리했습니다. 내 수정은 저장되지 않았습니다."}</span></div>
        <div class="cmpv">${col("최신 내용", now)}${col("내 수정", mine)}</div>
        <div class="acts">${open ? `<button type="button" class="btn sm" data-c="mine">내 수정 이어서 쓰기</button>` : ""}<button type="button" class="btn ln sm" data-c="latest">${open ? "최신 내용 쓰기" : "확인"}</button></div>`;
    }

    function bodyHtml(c) {
      const v = c.view, f = v.form || {}, k = v.kind;
      let h = "";
      if (v.changes?.length && k !== "event_cancel") h += v.changes.map((x) => `<p class="diff"><span class="k">${FIELD[x.field] || esc(x.field)}</span><del><span class="sr">변경 전 </span>${esc(show(x.field, x.before, f))}</del>${ic("chevR")}<ins><span class="sr">변경 후 </span>${esc(show(x.field, x.after, f))}</ins></p>`).join("");
      if (EVENT.includes(k)) h += `<p class="wh">${esc(when(f))} · ${esc(show("scope", f.scope || "team"))}</p>`;
      if (k === "event_cancel" && f.start) h += `<p class="wh"><del>${esc(when(f))}</del></p>`;
      if (k === "todo") h += `<p class="wh">마감 ${f.due ? esc(day(f.due)) : "미정"}${f.completed ? " · 이미 끝난 일" : ""}</p>`;
      if (k === "decision" && f.reason) h += `<p class="wh">이유: ${esc(f.reason)}</p>`;
      if (k === "github_issue") h += `<p class="wh">${esc(f.repository || "저장소 미정")}</p>`;
      if (f.body) h += `<p class="wh body2">${esc(f.body)}</p>`;
      else if (v.summary && !EVENT.includes(k)) h += `<p class="wh">${esc(v.summary)}</p>`;
      return h;
    }

    function cardHtml(c) {
      const v = c.view, f = v.form || {}, u = uiOf(c.card_id), [kind, icon] = KIND[v.kind] || ["제안", "inbox"], id = esc(c.card_id);
      const top = `<article class="ac" data-id="${id}" aria-labelledby="cd-${id}-h" ${u.busy ? 'aria-busy="true"' : ""}><div class="hd">${ic(icon)}${kind}<span class="sp"></span>${v.kind === "todo" && c.status === "pending" && (!f.assignee_id || f.assignee_id === "UNASSIGNED") ? `<span class="pill wt">담당자 미확정</span>` : ""}${pill(c)}</div><h3 id="cd-${id}-h" tabindex="-1">${esc(titleOf(c))}</h3>`;
      const err = u.error ? `<p class="err" role="alert" style="margin-top:8px">${esc(u.error)}</p>` : "", off = u.busy ? "disabled" : "";
      if (u.conflict) return top + conflictHtml(c, u) + "</article>";
      if (u.draft && c.status === "pending") return top + `<form data-c="save" novalidate style="margin-top:12px"><div class="fg">${FORM[v.kind].map((k) => input(c, k, u.draft.form)).join("")}</div>${err}<div class="acts"><button class="btn sm" ${off}>고친 내용 저장</button><button type="button" class="btn gh sm" data-c="edit-x" ${off}>취소</button></div></form></article>`;

      let h = top + bodyHtml(c);
      const sim = v.similar_events || [], open = c.status === "pending";
      if (open && sim.length > 1) h += `<fieldset class="pick" ${off}><legend>비슷한 일정이 ${sim.length}개 있습니다. 바꿀 일정을 고르세요.</legend>${sim.map((e) => `<label class="ck"><input type="radio" name="cd-${id}-t" data-pick="${esc(e.event_id)}" ${f.target_event_id === e.event_id ? "checked" : ""}>${esc(e.title)} · ${esc(when(e))}</label>`).join("")}<label class="ck"><input type="radio" name="cd-${id}-t" data-pick="" ${f.target_event_id === null ? "checked" : ""}>새 일정으로 등록</label></fieldset>`;
      if (open && v.kind === "todo") h += `<label class="fld" style="margin-top:8px;max-width:240px">담당자<select class="inp" data-who id="cd-${id}-who" ${off}><option value="UNASSIGNED">미확정</option>${members.map((m) => `<option value="${esc(m.id)}" ${m.id === f.assignee_id ? "selected" : ""}>${esc(m.name)}</option>`).join("")}</select></label>`;
      else if (v.kind === "todo") h += `<p class="wh">담당자 ${esc(nameOf(f.assignee_id))}</p>`;

      const who = v.source.speaker ? `${esc(v.source.speaker)} · ` : "";
      const to = v.targets.map((t) => (SERVICE[t.service] || esc(t.service)) + (t.service === "internal" ? "" : ` (${t.account === "workspace" ? "팀 계정" : "내 계정"}${t.connected === false ? ", 연결 안 됨" : ""})`)).join(", ");
      h += `<dl><dt>원문</dt><dd>${(c.evidence_quotes || []).map((q) => `${who}“${esc(q)}”`).join("<br>")}</dd>${c.rationale ? `<dt>판단 이유</dt><dd>${esc(c.rationale)}</dd>` : ""}<dt>저장할 곳</dt><dd>${to}</dd></dl>`;

      if (failed(c)) return h + `<p class="err" style="margin-top:8px">저장하지 못한 곳이 있습니다. 다시 시도하면 실패한 곳에만 저장합니다.</p>${err}<div class="acts"><button class="btn sm" data-c="retry" ${off}>다시 시도</button></div></article>`;
      if (unknown(c)) return h + `<div class="note w" style="margin-top:10px"><span class="t">외부 결과 확인 필요 (자동 재전송 차단). 연결한 서비스에서 저장됐는지 확인해 주세요.</span></div></article>`;
      // 1차 승인이 끝난 카드. 동의를 받는 서버가 나올 때까지 버튼은 막아 둔다(FN-018).
      if (c.status === "awaiting_consent") return h + `<p class="wh" id="cd-${id}-w" style="margin-top:10px">대상 팀원이 모두 동의하면 저장합니다. 한 명이라도 거절하면 바로 반려됩니다.</p>${err}<div class="acts"><button class="btn sm" disabled aria-describedby="cd-${id}-w">동의</button><button class="btn ln sm" disabled aria-describedby="cd-${id}-w">거절</button><span class="pill">준비 중</span></div></article>`;
      if (!open) return h + err + "</article>";
      if (u.confirm) return h + `<div class="note e" style="margin-top:10px"><span class="t">이 일정을 취소할까요? 모든 팀원의 일정표에서 사라집니다.</span></div>${err}<div class="acts"><button class="btn rd sm" data-c="approve" ${off}>일정 취소하기</button><button class="btn gh sm" data-c="confirm-x" ${off}>돌아가기</button></div></article>`;

      const why = blockReason(c);
      if (why) h += `<p class="wh" id="cd-${id}-b" style="margin-top:10px"><b>${why}</b></p>`;
      return h + `${err}<div class="acts">${unlinked(c) ? `<a class="btn sm" href="#settings">계정 연결하기</a>` : ""}<button class="btn sm" data-c="${v.kind === "event_cancel" ? "confirm" : "approve"}" ${why || u.busy ? "disabled" : ""} ${why ? `aria-describedby="cd-${id}-b"` : ""}>${v.kind === "event_cancel" ? "승인" : "승인하고 저장"}</button>${FORM[v.kind].length ? `<button class="btn ln sm" data-c="edit" ${off}>수정</button>` : ""}<button class="btn ln sm" data-c="reject" ${off}>반려</button>${c.source_type === "chat" ? `<button class="btn tx" data-c="correct" ${off}>잡담으로 정정</button>` : ""}</div></article>`;
    }

    function render(focus) {
      if (gone) return;
      const active = !focus && root.contains(document.activeElement) ? document.activeElement.id : "";
      const box = (t, d, b = "") => `<div class="empty"><h3>${t}</h3><p>${d}</p>${b}</div>`;
      const old = remember(root);
      // 실행이 끝났거나 반려·만료된 카드는 바로 뺀다(FN-019). 단, 저장하지 못한 내 수정이 있으면 확인할 때까지 남긴다.
      const list = cards.filter((c) => c.status !== "draft" && (!CLOSED.includes(c.status) || uiOf(c.card_id).conflict));
      const groups = new Map();
      // 실행에 실패한 카드가 있는 묶음을 맨 위에 둔다.
      for (const c of [...list].sort((a, b) => failed(b) - failed(a))) {
        const g = c.view.source.group_id;
        groups.set(g, [...(groups.get(g) || []), c]);
      }
      if (phase === "loading") root.innerHTML = `<div class="row mut" role="status"><span class="spin"></span>불러오는 중…</div>`;
      else if (phase === "error") root.innerHTML = box("승인 카드를 불러오지 못했습니다.", "잠시 뒤 다시 시도해 주세요.", `<div class="acts"><button class="btn ln sm" data-c="reload">다시 시도</button></div>`);
      else if (!list.length) root.innerHTML = art + box("승인할 카드가 없습니다.", "대화와 회의에서 일정, 할 일, 결정을 찾으면 여기에 모입니다.");
      else root.innerHTML = [...groups.values()].map((g) => {
        const at = g[0].view?.source?.at;
        const whenLabel = validDate(at) ? ` · ${esc(day(at))}` : "";
        const items = g.map((c) => {
          try { return cardHtml(c); }
          catch (err) { console.error("card render error:", c.card_id, err); return ""; }
        }).join("");
        return `<section><h3 class="grp" data-g="${esc(g[0].view?.source?.group_id)}">${esc(g[0].view?.source?.label || "AI 제안")}${whenLabel} <span class="mut">${g.length}</span></h3>${items}</section>`;
      }).join("");
      settle(root, old);
      if (phase === "ready") onCount(cards.filter(waiting).length);
      if (focus || active) document.getElementById(focus || active)?.focus();
    }

    // ── 서버 요청 ──
    function put(card) {
      const i = cards.findIndex((c) => c.card_id === card.card_id);
      if (i < 0) cards.unshift(card);
      else if (card.version >= cards[i].version) {
        // 저장 중이던 카드가 끝나면 목록에서 사라지므로 결과를 알려 준다.
        if (cards[i].status === "approved" && card.status === "executed") toast(savedText(card));
        cards[i] = card;
      }
    }

    const savedText = (c) => `저장했습니다: ${titleOf(c)}` + (c.view.targets.some((x) => x.service === "google_calendar" && x.connected === false) ? " (캘린더는 연결한 뒤 동기화됩니다)" : "");

    async function load() {
      phase = "loading";
      render();
      try {
        cards = await client.list();
        phase = "ready";
      } catch (err) {
        console.error(err);
        phase = "error";
      }
      render();
    }

    async function run(id, work, { mine = null } = {}) {
      const u = uiOf(id);
      if (u.busy) return; // 두 번 눌러도 한 번만 보낸다
      const heading = `cd-${id}-h`;
      u.busy = true;
      u.error = "";
      render();
      try {
        await work(find(id), u);
      } catch (err) {
        if (err.status === 409 && ["VERSION_CONFLICT", "TARGET_REQUIRED"].includes(err.code)) {
          try { put(await client.get(id)); } catch (e) { console.error(e); }
          u.confirm = false;
          if (mine) { u.conflict = mine; u.draft = null; }
          else if (find(id)?.status === "pending") u.error = "그 사이 내용이 바뀌었습니다. 확인한 뒤 다시 눌러 주세요.";
          else toast("다른 팀원이 먼저 처리했습니다.");
        } else {
          console.error(err);
          u.error = err.message || "요청을 처리하지 못했습니다. 다시 시도해 주세요.";
        }
      }
      u.busy = false;
      render(heading);
    }

    const save = (id, version, form, done) => run(id, async (c, u) => {
      put(await client.save(id, version, form));
      u.draft = null;
      if (done) toast(done);
    }, { mine: form });

    const ACT = {
      reload: () => load(),
      edit(id) { const c = find(id); uiOf(id).draft = { version: c.version, form: { all_day: false, scope: "team", destination: "internal", ...c.view.form } }; uiOf(id).error = ""; render(`cd-${id}-${FORM[c.view.kind][0]}`); },
      "edit-x"(id) { uiOf(id).draft = null; uiOf(id).error = ""; render(`cd-${id}-h`); },
      confirm(id) { uiOf(id).confirm = true; render(`cd-${id}-h`); },
      "confirm-x"(id) { uiOf(id).confirm = false; render(`cd-${id}-h`); },
      latest(id) { uiOf(id).conflict = null; render(`cd-${id}-h`); },
      mine(id) { const u = uiOf(id), c = find(id); u.draft = { version: c.version, form: u.conflict }; u.conflict = null; render(`cd-${id}-${FORM[c.view.kind][0]}`); },
      approve: (id) => run(id, async (c, u) => {
        const res = await client.approve(id, c.version);
        put({ ...res.card, event_id: res.event_id });
        u.confirm = false;
        toast(res.card.status === "executed" ? savedText(res.card) : "승인했습니다. 저장하고 있습니다.");
      }),
      reject: (id) => run(id, async (c) => { put(await client.reject(id, c.version)); toast("제안을 반려했습니다."); }),
      correct: (id) => run(id, async (c) => { put(await client.correct(id, c.version)); toast("잡담으로 정정했습니다. AI가 다음 판단에 참고합니다."); }),
      retry: (id) => run(id, async (c) => { const res = await client.retry(id, c.version, c.event_id); put({ ...res.card, event_id: res.event_id }); }),
    };

    const onClick = (e) => {
      const b = e.target.closest("button[data-c]");
      if (b) ACT[b.dataset.c]?.(b.closest("[data-id]")?.dataset.id);
    };

    // 고치는 중인 값은 바로 보관한다. 다른 카드가 갱신돼도 쓰던 내용이 사라지지 않는다.
    const onInput = (e) => {
      const k = e.target.dataset.field, id = e.target.closest("[data-id]")?.dataset.id;
      if (!k || !uiOf(id).draft) return;
      const f = uiOf(id).draft.form, v = e.target.value;
      if (e.target.type === "checkbox") f[k] = e.target.checked;
      else if (e.target.type === "datetime-local") f[k] = v ? new Date(v).toISOString() : null;
      else f[k] = e.target.type === "date" ? v || null : v;
      if (k === "all_day") {
        for (const x of ["start", "end"]) if (f[x]) f[x] = f.all_day ? dayOf(f[x]) : new Date(`${f[x]}T${x === "start" ? "09:00" : "10:00"}`).toISOString();
        render(e.target.id);
      }
      const err = document.getElementById(e.target.id + "-e");
      if (err) err.textContent = "";
      e.target.removeAttribute("aria-invalid");
    };

    const onChange = (e) => {
      const id = e.target.closest("[data-id]")?.dataset.id, c = id && find(id);
      if (!c) return;
      if (e.target.dataset.who !== undefined) save(id, c.version, { ...c.view.form, assignee_id: e.target.value });
      else if (e.target.dataset.pick !== undefined) save(id, c.version, { ...c.view.form, target_event_id: e.target.dataset.pick || null });
    };

    const onSubmit = (e) => {
      if (e.target.dataset.c !== "save") return;
      e.preventDefault();
      const id = e.target.closest("[data-id]").dataset.id, d = uiOf(id).draft, bad = validate(find(id).view.kind, d.form);
      if (!bad) return save(id, d.version, d.form, "고친 내용을 저장했습니다.");
      const el = document.getElementById(`cd-${id}-${bad[0]}`);
      document.getElementById(el.id + "-e").textContent = bad[1];
      el.setAttribute("aria-invalid", "true");
      el.setAttribute("aria-describedby", el.id + "-e");
      el.focus();
    };

    const on = [["click", onClick], ["input", onInput], ["change", onChange], ["submit", onSubmit]];
    on.forEach(([n, f]) => root.addEventListener(n, f));
    load();
    return {
      reload: load,
      update(card) { put(card); render(); }, // 실시간으로 바뀐 카드
      sync(list) { // 서버 목록 전체를 받아 한 번만 그린다. 목록에서 빠진 카드도 뺀다.
        const ids = new Set(list.map((c) => c.card_id));
        cards = cards.filter((c) => ids.has(c.card_id) || uiOf(c.card_id).draft || uiOf(c.card_id).conflict);
        [...list].reverse().forEach(put);
        render();
      },
      enter() { enter(parts(root)); }, // 닫았던 창을 다시 열 때
      destroy() { gone = true; on.forEach(([n, f]) => root.removeEventListener(n, f)); root.innerHTML = ""; },
    };
  }

  return { mount, countWaiting: (cards) => cards.filter(waiting).length };
})();
