import hmac
import json
import logging
import os
import re
import threading
import time
import urllib.parse
import urllib.request
import uuid
from datetime import datetime
from http.server import BaseHTTPRequestHandler, HTTPServer

from gate import M5Gate, VoiceBatchBuffer
from memory import Conflict, InMemoryStore, build_prefix_cache_key
from pc2_client import Pc2Client
from queue_manager import PriorityQueueManager


def validate(data, required, optional=()):
    if not required <= data.keys() or data.keys() - required - set(optional):
        raise ValueError
    for key, value in data.items():
        if key in ("seq", "last_uttr_seq", "source_version"):
            if type(value) is not int or not 1 <= value < 2**53:
                raise ValueError
        elif key in ("is_final", "is_silence"):
            if type(value) is not bool:
                raise ValueError
        elif not isinstance(value, str) or (key != "raw_text" and not value.strip()):
            raise ValueError


class Busy(Exception):
    pass


class AmbientServer(HTTPServer):
    # One event loop serializes UPSERT, admission and timer callbacks.
    def __init__(self, address, store=None, pc2=None, analysis_callback=None):
        super().__init__(address, Handler)
        self.store = store if store is not None else InMemoryStore()
        self.queue = PriorityQueueManager()
        self.gate = M5Gate()
        self.buffer = VoiceBatchBuffer()
        self.pc2 = pc2 if pc2 is not None else Pc2Client()
        self.batch = os.getenv("VOICE_GATE_MODE", "A") == "A+D"
        self.retry = {}
        self._jobs_lock = threading.Lock()
        self._active = {}
        self._minutes = {}
        self.job_ttl = float(os.getenv("ACTIVE_JOB_TTL_SECONDS", "120"))
        self.analysis_callback = analysis_callback
        self.open_pending_until = {}
        self._stop = threading.Event()

    def _notify(self, event):
        try:
            if self.analysis_callback is not None:
                self.analysis_callback(event)
                return
            url = os.getenv("ANALYSIS_CALLBACK_URL")
            if not url:
                logging.warning("AnalysisChanged callback not configured")
                return
            headers = {"Content-Type": "application/json",
                       "X-Internal-Secret": os.getenv("AMBIENT_INTERNAL_SECRET", "")}
            req = urllib.request.Request(url, json.dumps(event).encode(), headers)
            with urllib.request.urlopen(req, timeout=2):
                pass
        except Exception:
            logging.warning("AnalysisChanged callback failed", exc_info=True)

    def _prune(self):
        now = time.monotonic()
        for uid, state in list(self._active.items()):
            if state["expires_at"] <= now:
                del self._active[uid]
                if not state["remaining"]:
                    self._minutes.pop(state.get("group"), None)

    def active_jobs(self, ws, viewer):
        with self._jobs_lock:
            self._prune()
            result = []
            for state in self._active.values():
                event = state["event"]
                if event["workspace_id"] != ws or (event["kind"] == "qa" and viewer != event["viewer_id"]):
                    continue
                result.append({k: v for k, v in event.items() if k != "viewer_id"})
            return result

    def _enqueue(self, priority, payload, key, *, viewer=None, group=None, next_offset=None, **options):
        # Publish the queue entry and its lifecycle together before a worker can dequeue it.
        with self._jobs_lock:
            self._prune()
            accepted, job = self.queue.enqueue(priority, payload, key, **options)
            if not accepted:
                raise Busy
            if job is None:
                return
            state = self._minutes.get(group)
            if state is None:
                kind = {"P0": "qa", "P1": "approval_card", "P2": "minutes"}[priority]
                event = dict(job_id=uuid.uuid4().hex, workspace_id=key[0], kind=kind, phase="started", seq=1)
                if viewer is not None:
                    event["viewer_id"] = viewer
                state = dict(event=event, remaining=0, failed=False, group=group,
                             expires_at=time.monotonic() + self.job_ttl)
                self._active[event["job_id"]] = state
                if group:
                    self._minutes[group] = state
            else:
                event = None
            state["remaining"] += 1
            state["next_offset"] = next_offset
            job["analysis"] = state
        if event:
            self._notify(event.copy())

    def _finish(self, state, failed):
        with self._jobs_lock:
            state["failed"] |= failed
            state["remaining"] -= 1
            if state["remaining"]:
                return
            event = state["event"]
            if state["next_offset"] is not None:
                # A 503 retry still has chunks to admit.
                if event["job_id"] not in self._active:
                    self._minutes.pop(state["group"], None)
                return
            self._minutes.pop(state["group"], None)
            self._active.pop(event["job_id"], None)
        self._notify(dict(event, phase="failed" if state["failed"] else "completed", seq=2))

    def process_one(self):
        with self._jobs_lock:
            job = self.queue.dequeue()
        if job is None:
            return False
        failed = False
        try:
            self.pc2.handle(job)
        except Exception:
            failed = True
            logging.getLogger("ambient.server").exception(
                "Ambient worker job failed priority=%s", job.get("priority")
            )
        if "analysis" in job:
            self._finish(job["analysis"], failed)
        return True

    def start_worker(self):
        def loop():
            while not self._stop.is_set():
                if not self.process_one():
                    self._stop.wait(0.1)
        threading.Thread(target=loop, name="ambient-pc2-worker", daemon=True).start()

    def server_close(self):
        self._stop.set()
        super().server_close()

    @staticmethod
    def _has_chat_event(batch, incoming):
        uid = incoming["events"][0]["uttr_id"]
        return any(e["uttr_id"] == uid for e in batch["events"])

    @staticmethod
    def _merge_chat(batch, incoming):
        events = {e["uttr_id"]: e for e in batch["events"] + incoming["events"]}
        batch["events"] = sorted(events.values(), key=lambda e: e["seq"])
        batch["recent_context"] = [r for r in incoming["recent_context"] if r["uttr_id"] not in events]

    def dispatch(self, events):
        first = events[0]
        ws = first["workspace_id"]
        key = ws, tuple(e["uttr_id"] for e in events)
        meeting = first.get("meeting_id")
        chat = not meeting and first.get("source_type", "chat") == "chat"
        context = self.store.get_l1(ws, meeting, chat_only=chat)
        if chat:
            context = [r for r in context if r["uttr_id"] not in key[1]]
        payload = dict(events=events, recent_context=context, top15=[], identity_slots=[], timezone="UTC")
        self._enqueue("P1", payload, key, coalesce_key=("chat", ws) if chat else None,
                      merge_fn=self._merge_chat, has_uttr_fn=self._has_chat_event)

    def flush(self, ws, meeting):
        key = ws, meeting
        if key in self.buffer.pending:
            self.dispatch(self.buffer.pending[key][1])
            self.buffer.flush(ws, meeting)

    def service_actions(self):
        for key in self.buffer.due():
            try:
                self.flush(*key)
            except Busy:
                break

    def event(self, data, voice):
        required = {"workspace_id", "uttr_id", "seq", "speaker_id", "raw_text",
                    "lang", "is_final", "timestamp"}
        optional = {"translated_text", "source_type"}
        if voice:
            required.update(("meeting_id", "source_version"))
            optional.update(("is_silence", "target_lang"))
            if "translated_text" in data:
                required.add("target_lang")
        validate(data, required, optional)
        source = "voice" if voice else "chat"
        if data.get("source_type", source) != source or not voice and not data["raw_text"].strip():
            raise ValueError
        for field in ("lang", "target_lang"):
            if field in data and not re.fullmatch(r"[a-zA-Z]{2,8}(-[a-zA-Z0-9]{1,8})*", data[field]):
                raise ValueError
        stamp = data["timestamp"]
        if not re.fullmatch(r"\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d(\.\d+)?(Z|\+00:00)", stamp):
            raise ValueError
        datetime.fromisoformat(stamp)
        fresh = self.store.save_utterance(data)
        key = data["workspace_id"], data["uttr_id"]
        sent, score = False, None
        version = data.get("source_version", 0)
        retry = key in self.retry and version >= self.retry[key]
        if data["is_final"] and (fresh or retry):
            if voice and self.batch:
                self.buffer.add(data)
            else:
                ws = data["workspace_id"]
                has_open = self.open_pending_until.get(ws, 0.0) > time.monotonic()
                sent, score = self.gate.should_dispatch(data["raw_text"], has_open_pending=has_open)
                if sent:
                    self.retry[key] = version
                    self.dispatch([data])
                    del self.retry[key]
                    self.open_pending_until[ws] = time.monotonic() + 600.0
        return dict(stored=True, dispatched=sent, m5_score=score, priority="P1" if sent else None)

    def question(self, data, headers):
        validate(data, {"workspace_id", "request_id", "question"}, {"meeting_id"})
        viewer = headers.get("X-Viewer-Id", "").strip()
        acl = headers.get("X-Acl-Version", "").strip()
        ws, meeting = data["workspace_id"], data.get("meeting_id")
        if (not viewer or not acl or len(headers.get_all("X-Viewer-Id")) != 1
                or len(headers.get_all("X-Acl-Version")) != 1
                or any(":" in v or not v.isascii() or not v.isprintable() for v in (viewer, acl, ws))):
            raise ValueError
        l1 = self.store.get_l1(ws, meeting)
        l3 = self.store.search_l3(ws, data["question"], viewer)
        ranges = set()
        if meeting:
            ranges.update((meeting, start, end) for start, end in self.store.l2_ranges(ws, meeting))
        for hit in l3:
            mid, seq = hit.get("meeting_id"), hit["seq"]
            if mid and hit not in l1:
                ranges.update((mid, start, end) for start, end in self.store.l2_ranges(ws, mid)
                              if start <= seq <= end)
        originals = {}
        for mid, start, end in sorted(ranges):
            for row in self.store.get_l2_originals(ws, mid, start, end):
                originals[row["uttr_id"]] = row
        context = dict(L1=l1, L2_originals=list(originals.values()), L3=l3, timezone="UTC")
        prefix = build_prefix_cache_key(ws, viewer, acl, os.getenv("MODEL_VERSION", "poc"),
                                        json.dumps(context, sort_keys=True))
        payload = dict(request_id=data["request_id"], question=data["question"], **context)
        payload["X-Prefix-Cache-Key"] = prefix
        self._enqueue("P0", payload, (ws, viewer, acl, data["request_id"]), viewer=viewer)
        return {"priority": "P0", "X-Prefix-Cache-Key": prefix}

    def reconcile(self, data):
        validate(data, {"workspace_id", "meeting_id", "last_uttr_seq"})
        ws, mid, end = data["workspace_id"], data["meeting_id"], data["last_uttr_seq"]
        self.flush(ws, mid)
        rows = self.store.get_range_until(ws, mid, end)
        key = ws, mid, end
        with self._jobs_lock:
            self._prune()
            offset = self._minutes.get(key, {}).get("next_offset", 0)
        if offset is None:
            return {"priority": "P2"}
        for i in range(offset, max(1, len(rows)), 25):
            payload = dict(last_uttr_seq=end, transcript_chunks=[rows[i:i+25]], drafts=[],
                           top15=[], identity_slots=[], scope=dict(workspace_id=ws, meeting_id=mid))
            self._enqueue("P2", payload, (*key, i), group=key,
                          next_offset=i + 25 if i + 25 < len(rows) else None)
        return {"priority": "P2"}


class Handler(BaseHTTPRequestHandler):
    def log_message(self, *args):
        pass

    def reply(self, status, body):
        payload = json.dumps(body).encode()
        self.send_response(status)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(payload)))
        if "X-Prefix-Cache-Key" in body:
            self.send_header("X-Prefix-Cache-Key", body["X-Prefix-Cache-Key"])
        self.end_headers()
        self.wfile.write(payload)

    def do_GET(self):
        url = urllib.parse.urlsplit(self.path)
        if url.path == "/health":
            return self.reply(200, {"status": "ok", "service": "ambient_service"})
        if url.path != "/internal/ai/active-jobs":
            return self.reply(404, {"error": "NOT_FOUND"})
        if not self.authorized():
            return self.reply(401, {"error": "UNAUTHORIZED"})
        params = urllib.parse.parse_qs(url.query, keep_blank_values=True)
        ws = params.get("workspace_id", [""])[0]
        if not ws.strip():
            return self.reply(400, {"error": "INVALID_REQUEST"})
        self.reply(200, self.server.active_jobs(ws, params.get("viewer_id", [None])[0]))

    def authorized(self):
        secret = os.getenv("AMBIENT_INTERNAL_SECRET", "")
        supplied = self.headers.get("X-Internal-Secret", "")
        return (bool(secret.strip()) and len(self.headers.get_all("X-Internal-Secret", [])) == 1
                and hmac.compare_digest(secret.encode(), supplied.encode()))

    def do_POST(self):
        if not self.authorized():
            return self.reply(401, {"error": "UNAUTHORIZED"})
        try:
            size = int(self.headers.get("Content-Length", "0"))
            if not 0 < size <= 1048576:
                raise ValueError
            data = json.loads(self.rfile.read(size).decode())
            if not isinstance(data, dict):
                raise ValueError
            if data.get("source_type") == "dm":
                return self.reply(400, {"error": "DM_EXCLUDED_FROM_AI"})
            if self.path in ("/internal/events/chat", "/internal/events/voice"):
                result = self.server.event(data, self.path.endswith("/voice"))
            elif self.path == "/internal/questions":
                result = self.server.question(data, self.headers)
            elif self.path == "/internal/reconcile":
                result = self.server.reconcile(data)
            else:
                return self.reply(404, {"error": "NOT_FOUND"})
        except (ValueError, RecursionError):
            return self.reply(400, {"error": "INVALID_REQUEST"})
        except Conflict:
            return self.reply(409, {"error": "UTTERANCE_CONFLICT"})
        except Busy:
            return self.reply(503, {"error": "PC2_BUSY"})
        self.reply(202, result)


if __name__ == "__main__":
    logging.basicConfig(level=logging.INFO, format="%(asctime)s %(levelname)s %(name)s: %(message)s")
    srv = AmbientServer(("", 8091))
    srv.start_worker()
    srv.serve_forever()
