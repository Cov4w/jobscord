import hashlib
import json
import logging
import os
import re
import time
import urllib.error
import urllib.parse
import urllib.request
from datetime import datetime, timedelta, timezone

log = logging.getLogger("ambient.pc2")

KST = timezone(timedelta(hours=9))
ALLOWED_ACTIONS = frozenset({"create_event", "update_event", "todo", "decision", "summary"})
ISO_DATE_RE = re.compile(r"^\d{4}-\d{2}-\d{2}(T\d{2}:\d{2}(:\d{2}(\.\d+)?)?(Z|[+-]\d{2}:\d{2})?)?$")

P1_SYSTEM_PROMPT = (
    "You are Puzzle's stateless ambient extraction assistant. "
    "Use only the provided events, recent_context, open_pending_cards, and current_time_kst. "
    "Output ONLY a JSON array of candidate objects. If there is no actionable item, output []. "
    "Each object MUST have: source_ids (array of uttr_id strings), action_type "
    "(one of: create_event, update_event, todo, decision, summary), assignee_id "
    "(speaker_id or 'UNASSIGNED'), proposal (object with only values stated in text, e.g. title, start, end, due, content), "
    "rationale (short Korean reason), evidence_quotes (array of exact substrings from raw_text, same length as source_ids). "
    "Korean multi-turn rules (from 1217_date_test): "
    "1) If time/date changed or was narrowed down across messages (e.g. '내일 회의' -> '13시 어때요' -> '그럼 13시에 봐요'), use the LAST agreed value. "
    "2) In work context without AM/PM, 1~7 o'clock means PM (13:00~19:00). "
    "3) Ignore jokes, dismissals, or casual banter (e.g. '싫어요', '무슨 회의야 밥 먹자'). "
    "4) ALWAYS convert relative expressions using current_time_kst into strict ISO-8601 "
    "(e.g. '2026-12-30T13:00:00+09:00' or '2026-12-30'). NEVER output relative text like '내일 13:00'. "
    "5) MERGE RULE: If open_pending_cards already has a pending card for the same topic/meeting/todo, "
    "DO NOT create a duplicate card; instead include merge_card_id (that card's card_id) and expected_version (that card's version) "
    "with the updated proposal fields and the new evidence_quotes. "
    "Never invent values not in the text. One object per actionable item. "
    "Keep internal reasoning to 1-2 brief sentences and output JSON immediately."
)


def _is_valid_iso_date(value):
    if not isinstance(value, str) or not ISO_DATE_RE.fullmatch(value.strip()):
        return False
    try:
        datetime.fromisoformat(value.strip().replace("Z", "+00:00"))
        return True
    except ValueError:
        return False


def _strip_fences(text):
    cleaned = text.strip()
    m = re.match(r"^```(?:json)?\s*(.*?)\s*```$", cleaned, re.DOTALL)
    return m.group(1).strip() if m else cleaned


def _source_type(event):
    return event.get("source_type", "voice" if event.get("meeting_id") else "chat")


def validate_candidates(raw_items, events, recent_context=None, open_pending=None):
    if not isinstance(raw_items, list):
        return []
    by_id = {row["uttr_id"]: row for row in (recent_context or [])
             if isinstance(row, dict) and "uttr_id" in row and "raw_text" in row}
    by_id.update((row["uttr_id"], row) for row in events)
    pending_by_id = {
        str(c["card_id"]): int(c["version"])
        for c in (open_pending or [])
        if isinstance(c, dict) and c.get("card_id") and isinstance(c.get("version"), int)
    }
    source_type = _source_type(events[0]) if events else "chat"
    ws_id = events[0]["workspace_id"] if events else ""
    valid = []
    patches = {}
    for item in raw_items:
        if not isinstance(item, dict):
            continue
        action = item.get("action_type")
        if not isinstance(action, str) or action not in ALLOWED_ACTIONS:
            continue
        sids = item.get("source_ids")
        quotes = item.get("evidence_quotes")
        if (not isinstance(sids, list) or not isinstance(quotes, list)
                or not sids or len(sids) != len(quotes)):
            continue
        if not all(isinstance(s, str) and isinstance(q, str) and s in by_id and q.strip() and q in by_id[s]["raw_text"]
                   for s, q in zip(sids, quotes)):
            continue
        proposal = item.get("proposal")
        proposal = dict(proposal) if isinstance(proposal, dict) else {}
        for date_key in ("start", "end", "due"):
            if date_key in proposal and not _is_valid_iso_date(proposal[date_key]):
                proposal.pop(date_key, None)
        assignee = item.get("assignee_id")
        if not isinstance(assignee, str) or not assignee.strip():
            assignee = "UNASSIGNED"
        rationale = item.get("rationale")
        rationale = rationale.strip() if isinstance(rationale, str) and rationale.strip() else None
        merge_id = item.get("merge_card_id")
        cand = {
            "source_type": source_type,
            "source_ids": sids,
            "action_type": action,
            "assignee_id": assignee,
            "proposal": proposal,
            "rationale": rationale,
            "evidence_quotes": quotes,
        }
        if isinstance(merge_id, str) and merge_id in pending_by_id:
            if merge_id not in patches:
                patches[merge_id] = []
                valid.append({"merge_card_id": merge_id, "expected_version": pending_by_id[merge_id]})
            patches[merge_id].append(cand)
        else:
            valid.append(cand)

    for card in valid[:20]:
        if "merge_card_id" in card:
            group = patches[card["merge_card_id"]]
            group.sort(key=lambda c: max(by_id[sid].get("seq", 0) for sid in c["source_ids"]))
            proposal, evidence = {}, {}
            for patch in group:
                proposal.update(patch["proposal"])
                for pair in zip(patch["source_ids"], patch["evidence_quotes"]):
                    evidence[pair] = None
            card.update(group[-1])
            card["proposal"] = proposal
            card["source_ids"] = [sid for sid, _ in evidence]
            card["evidence_quotes"] = [quote for _, quote in evidence]
        seed = json.dumps([ws_id, source_type, sorted(set(card["source_ids"])),
                           card["action_type"], card["proposal"]], sort_keys=True, separators=(",", ":"))
        card["idempotency_key"] = hashlib.sha256(seed.encode()).hexdigest()[:32]
    return valid[:20]


class Pc2Client:
    def __init__(self, base_url=None, model=None, api_key=None, timeout=None,
                 main_server_url=None, internal_secret=None, opener=None, reasoning_effort=None):
        self.base_url = (base_url if base_url is not None else os.getenv("PC2_LLM_BASE_URL", "")).rstrip("/")
        self.model = model if model is not None else os.getenv("PC2_LLM_MODEL", "qwen4")
        self.api_key = api_key if api_key is not None else os.getenv("PC2_LLM_API_KEY", "")
        self.timeout = float(timeout if timeout is not None else os.getenv("PC2_TIMEOUT_SECONDS", "45"))
        self.reasoning_effort = (reasoning_effort if reasoning_effort is not None
                                 else os.getenv("PC2_REASONING_EFFORT", "low")).strip()
        self.main_server_url = (main_server_url if main_server_url is not None
                                else os.getenv("MAIN_SERVER_URL", "")).rstrip("/")
        self.internal_secret = (internal_secret if internal_secret is not None
                                else os.getenv("AMBIENT_INTERNAL_SECRET", ""))
        self.opener = opener or urllib.request.urlopen

    @property
    def configured(self):
        return bool(self.base_url)

    def _request_json(self, url, headers, body=None, *, timeout):
        data = json.dumps(body).encode("utf-8") if body is not None else None
        req_headers = {**headers}
        if data is not None:
            req_headers["Content-Type"] = "application/json"
        req = urllib.request.Request(url, data=data, headers=req_headers, method="POST" if data is not None else "GET")
        with self.opener(req, timeout=timeout) as resp:
            return json.loads(resp.read().decode("utf-8"))

    def fetch_open_pending(self, workspace_id, source_type=None):
        if not workspace_id or not self.main_server_url or not self.internal_secret.strip():
            return []
        try:
            params = {"workspace_id": workspace_id}
            if source_type is not None:
                params["source_type"] = source_type
            qs = urllib.parse.urlencode(params)
            res = self._request_json(
                f"{self.main_server_url}/internal/ai-cards/pending?{qs}",
                {"X-Internal-Secret": self.internal_secret},
                timeout=3.0,
            )
            return res if isinstance(res, list) else []
        except (urllib.error.URLError, TimeoutError, ValueError, TypeError) as exc:
            log.warning("Fetch open pending cards failed: %s", exc)
            return []

    def extract_p1(self, payload, open_pending=None):
        if not self.configured:
            return []
        events = payload.get("events", [])
        if not events:
            return []
        headers = {"Authorization": f"Bearer {self.api_key}"} if self.api_key else {}
        event_ids = {e["uttr_id"] for e in events}
        sent_context = [r for r in payload.get("recent_context", [])
                        if r["uttr_id"] not in event_ids][-12:]
        prompt_payload = {
            **payload,
            "events": [{k: e.get(k) for k in ("uttr_id", "seq", "speaker_id", "raw_text", "timestamp")}
                       for e in events],
            "recent_context": [{k: r.get(k) for k in ("uttr_id", "speaker_id", "raw_text")}
                               for r in sent_context],
            "open_pending_cards": open_pending or [],
            "timezone": "Asia/Seoul",
            "current_time_kst": datetime.now(KST).isoformat(timespec="minutes"),
        }
        body = {
            "model": self.model,
            "temperature": 0.1,
            "messages": [
                {"role": "system", "content": P1_SYSTEM_PROMPT},
                {"role": "user", "content": json.dumps(prompt_payload, ensure_ascii=False)},
            ],
        }
        if self.reasoning_effort:
            body["reasoning_effort"] = self.reasoning_effort
        started = time.monotonic()
        finish_reason = None
        try:
            res = self._request_json(f"{self.base_url}/chat/completions", headers, body=body,
                                     timeout=self.timeout)
            choice = res["choices"][0]
            if not isinstance(choice, dict):
                raise ValueError("invalid PC2 choice")
            finish_reason = choice.get("finish_reason")
            content = choice["message"]["content"]
            if not isinstance(content, str):
                raise ValueError("invalid PC2 content")
            parsed = json.loads(_strip_fences(content))
        except (urllib.error.URLError, TimeoutError, KeyError, IndexError, ValueError, TypeError) as exc:
            log.warning("PC2 P1 call failed (isolated per NFR-13): %s", exc)
            return []
        finally:
            log.log(logging.WARNING if finish_reason == "length" else logging.INFO,
                    "PC2 P1 model=%s elapsed_s=%.3f finish_reason=%s events=%d open_pending=%d",
                    self.model, time.monotonic() - started, finish_reason, len(events), len(open_pending or []))
        valid = validate_candidates(parsed, events, sent_context, open_pending)
        log.info("PC2 P1 returned raw=%d valid=%d", len(parsed) if isinstance(parsed, list) else -1, len(valid))
        return valid

    def push_cards(self, workspace_id, cards):
        if not cards or not self.main_server_url or not self.internal_secret.strip():
            return 0
        try:
            res = self._request_json(
                f"{self.main_server_url}/internal/ai-cards",
                {"X-Internal-Secret": self.internal_secret},
                body={"workspace_id": workspace_id, "cards": cards},
                timeout=5.0,
            )
            inserted = int(res.get("inserted", 0))
            merged = int(res.get("merged", 0))
            log.info("Pushed cards to MainServer workspace=%s inserted=%d merged=%d total=%d",
                     workspace_id, inserted, merged, len(cards))
            return inserted + merged
        except (urllib.error.URLError, TimeoutError, ValueError, TypeError) as exc:
            log.warning("MainServer card push failed: %s", exc)
            return 0

    def handle(self, job):
        if job["priority"] == "P1":
            events = job["payload"].get("events", [])
            if not events:
                return 0
            ws_id = events[0]["workspace_id"]
            open_pending = self.fetch_open_pending(ws_id, _source_type(events[0]))
            cards = self.extract_p1(job["payload"], open_pending=open_pending)
            return self.push_cards(ws_id, cards)
        return 0
