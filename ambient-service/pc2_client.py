import hashlib
import json
import logging
import os
import re
import urllib.error
import urllib.request
from datetime import datetime, timedelta, timezone

log = logging.getLogger("ambient.pc2")

KST = timezone(timedelta(hours=9))
ALLOWED_ACTIONS = frozenset({"create_event", "update_event", "todo", "decision", "summary"})
ISO_DATE_RE = re.compile(r"^\d{4}-\d{2}-\d{2}(T\d{2}:\d{2}(:\d{2}(\.\d+)?)?(Z|[+-]\d{2}:\d{2})?)?$")

P1_SYSTEM_PROMPT = (
    "You are Puzzle's stateless ambient extraction assistant. "
    "Use only the provided events, recent_context, and current_time_kst. "
    "Output ONLY a JSON array of candidate objects. If there is no actionable item, output []. "
    "Each object MUST have: source_ids (array of uttr_id strings), action_type "
    "(one of: create_event, update_event, todo, decision, summary), assignee_id "
    "(speaker_id or 'UNASSIGNED'), proposal (object with only values stated in text, e.g. title, start, end, due, content), "
    "rationale (short Korean reason), evidence_quotes (array of exact substrings from raw_text, same length as source_ids). "
    "For proposal.start, proposal.end, and proposal.due: ALWAYS convert relative expressions using current_time_kst into strict ISO-8601 "
    "(e.g. '2026-12-30T15:00:00+09:00' or '2026-12-30'). NEVER output relative text like '내일 13:00' or '13:00'. "
    "Never invent values not in the text. One object per actionable item."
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


def validate_candidates(raw_items, events):
    if not isinstance(raw_items, list):
        return []
    by_id = {e["uttr_id"]: e["raw_text"] for e in events}
    source_type = events[0].get("source_type", "chat") if events else "chat"
    ws_id = events[0]["workspace_id"] if events else ""
    valid = []
    for idx, item in enumerate(raw_items):
        if not isinstance(item, dict):
            continue
        action = item.get("action_type")
        if action not in ALLOWED_ACTIONS:
            continue
        sids = item.get("source_ids")
        quotes = item.get("evidence_quotes")
        if (not isinstance(sids, list) or not isinstance(quotes, list)
                or not sids or len(sids) != len(quotes)):
            continue
        if not all(isinstance(s, str) and isinstance(q, str) and s in by_id and q.strip() and q in by_id[s]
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
        key_seed = f"{ws_id}:{source_type}:{','.join(sids)}:{action}:{idx}"
        idem = hashlib.sha256(key_seed.encode()).hexdigest()[:32]
        valid.append({
            "source_type": source_type,
            "source_ids": sids,
            "action_type": action,
            "assignee_id": assignee,
            "proposal": proposal,
            "rationale": rationale,
            "evidence_quotes": quotes,
            "idempotency_key": idem,
        })
    return valid


class Pc2Client:
    def __init__(self, base_url=None, model=None, api_key=None, timeout=None,
                 main_server_url=None, internal_secret=None, opener=None):
        self.base_url = (base_url if base_url is not None else os.getenv("PC2_LLM_BASE_URL", "")).rstrip("/")
        self.model = model if model is not None else os.getenv("PC2_LLM_MODEL", "qwen4")
        self.api_key = api_key if api_key is not None else os.getenv("PC2_LLM_API_KEY", "")
        self.timeout = float(timeout if timeout is not None else os.getenv("PC2_TIMEOUT_SECONDS", "20"))
        self.main_server_url = (main_server_url if main_server_url is not None
                                else os.getenv("MAIN_SERVER_URL", "")).rstrip("/")
        self.internal_secret = (internal_secret if internal_secret is not None
                                else os.getenv("AMBIENT_INTERNAL_SECRET", ""))
        self.opener = opener or urllib.request.urlopen

    @property
    def configured(self):
        return bool(self.base_url)

    def _post_json(self, url, body, headers):
        req = urllib.request.Request(
            url,
            data=json.dumps(body).encode("utf-8"),
            headers={"Content-Type": "application/json", **headers},
            method="POST",
        )
        with self.opener(req, timeout=self.timeout) as resp:
            return json.loads(resp.read().decode("utf-8"))

    def extract_p1(self, payload):
        if not self.configured:
            return []
        events = payload.get("events", [])
        if not events:
            return []
        headers = {"Authorization": f"Bearer {self.api_key}"} if self.api_key else {}
        prompt_payload = {
            **payload,
            "timezone": "Asia/Seoul",
            "current_time_kst": datetime.now(KST).isoformat(timespec="seconds"),
        }
        body = {
            "model": self.model,
            "temperature": 0.1,
            "messages": [
                {"role": "system", "content": P1_SYSTEM_PROMPT},
                {"role": "user", "content": json.dumps(prompt_payload, ensure_ascii=False)},
            ],
        }
        try:
            log.info("Calling PC2 P1 model=%s events=%d", self.model, len(events))
            res = self._post_json(f"{self.base_url}/chat/completions", body, headers)
            content = res["choices"][0]["message"]["content"]
            parsed = json.loads(_strip_fences(content))
        except (urllib.error.URLError, TimeoutError, KeyError, IndexError, ValueError, TypeError) as exc:
            log.warning("PC2 P1 call failed (isolated per NFR-13): %s", exc)
            return []
        valid = validate_candidates(parsed, events)
        log.info("PC2 P1 returned raw=%d valid=%d", len(parsed) if isinstance(parsed, list) else -1, len(valid))
        return valid

    def push_cards(self, workspace_id, cards):
        if not cards or not self.main_server_url or not self.internal_secret.strip():
            return 0
        try:
            res = self._post_json(
                f"{self.main_server_url}/internal/ai-cards",
                {"workspace_id": workspace_id, "cards": cards},
                {"X-Internal-Secret": self.internal_secret},
            )
            inserted = int(res.get("inserted", 0))
            log.info("Pushed %d/%d cards to MainServer for workspace=%s", inserted, len(cards), workspace_id)
            return inserted
        except (urllib.error.URLError, TimeoutError, ValueError, TypeError) as exc:
            log.warning("MainServer card push failed: %s", exc)
            return 0

    def handle(self, job):
        if job["priority"] == "P1":
            events = job["payload"].get("events", [])
            if not events:
                return 0
            cards = self.extract_p1(job["payload"])
            return self.push_cards(events[0]["workspace_id"], cards)
        return 0
