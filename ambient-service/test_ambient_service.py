import json
import os
import secrets
import unittest
from http.client import HTTPConnection
from threading import Event, Thread
from unittest.mock import patch

from gate import VoiceBatchBuffer
from memory import InMemoryStore, build_prefix_cache_key
from queue_manager import PriorityQueueManager
from server import AmbientServer


def event(n=1, text="점심 메뉴", ws="w", **extra):
    if "meeting_id" in extra:
        extra.setdefault("source_version", 1)
    return dict(workspace_id=ws, uttr_id=str(n), seq=n, raw_text=text, speaker_id="s",
                timestamp="2026-12-01T01:00:00Z", lang="ko", is_final=True) | extra


class CoreTests(unittest.TestCase):
    def test_isolation_and_ranges(self):
        store = InMemoryStore()
        for ws in ("w", "other"):
            for i in range(30, 0, -1):
                store.save_utterance(event(i, ws=ws, meeting_id="m"))
            store.save_l2_summary(ws, "m", 1, 5, ws)
        with self.assertRaises(ValueError):
            store.save_utterance(event(31, source_type="dm"))
        for rows, count in [(store.get_l1("w", "m"), 25),
                            (store.get_l2_originals("w", "m", 2, 5), 4),
                            (store.search_l3("w", "점심", "v"), 10),
                            (store.get_range_until("w", "m", 10), 10)]:
            self.assertEqual(len(rows), count)
            self.assertEqual({r["workspace_id"] for r in rows}, {"w"})
        self.assertEqual([r["seq"] for r in store.get_l1("w")], list(range(6, 31)))
        self.assertEqual(store.get_l2_originals("other", "missing", 1, 5), [])

    def test_rrf(self):
        vectors = {"q": [1, 0], "q q": [0, 1], "q x": [1, 1], "x": [1, 0]}
        store = InMemoryStore(vectors.__getitem__)
        store.save_utterance(event(ws="other"))
        for i, text in enumerate(("q q", "q x", "x"), 1):
            store.save_utterance(event(i, text))
        hits = store.search_l3("w", "q", "v")
        self.assertEqual(hits[0]["raw_text"], "q x")
        self.assertEqual(len({r["uttr_id"] for r in hits}), len(hits))
        self.assertEqual(len(hits), 3)

    def test_priority_fifo_and_aging(self):
        now = 0
        q = PriorityQueueManager(lambda: now)
        for p in ("P2", "P1", "P0"):
            for i in range(2):
                q.enqueue(p, p + str(i))
        now = 14.99
        self.assertEqual(q.dequeue()["payload"], "P00")
        now = 15
        self.assertEqual([q.dequeue()["payload"] for _ in range(5)],
                         ["P20", "P01", "P10", "P11", "P21"])
        self.assertIsNone(q.dequeue())

    def test_capacity_and_dedup(self):
        q = PriorityQueueManager()
        for i in range(56):
            self.assertTrue(q.enqueue("P1", i, i)[1])
        self.assertEqual(q.enqueue("P1", 0, 0), (True, None))
        for p in ("P1", "P2"):
            self.assertEqual(q.enqueue(p, {}), (False, None))
        for i in range(8):
            self.assertTrue(q.enqueue("P0", i)[1])
        self.assertEqual(q.enqueue("P0", {}), (False, None))
        self.assertEqual(sum(q.dequeue() is not None for _ in range(65)), 64)


class HttpTests(unittest.TestCase):
    def setUp(self):
        self.secret = secrets.token_hex()
        env = patch.dict(os.environ, AMBIENT_INTERNAL_SECRET=self.secret, VOICE_GATE_MODE="A")
        env.start()
        self.addCleanup(env.stop)
        self.changes = []
        self.app = AmbientServer(("127.0.0.1", 0), analysis_callback=self.changes.append)
        self.addCleanup(self.app.server_close)
        thread = Thread(target=self.app.serve_forever, args=(0.01,))
        thread.start()
        self.addCleanup(thread.join)
        self.addCleanup(self.app.shutdown)
        self.pop = self.app.queue.dequeue

    def request(self, path, data=None, status=202, **headers):
        conn = HTTPConnection(*self.app.server_address, timeout=3)
        headers.setdefault("X-Internal-Secret", self.secret)
        try:
            if data is None:
                conn.request("GET", path, headers={} if path == "/health" else headers)
            else:
                conn.request("POST", "/internal/" + path, json.dumps(data), headers)
            response = conn.getresponse()
            body = json.load(response)
            self.assertEqual(response.status, status, body)
            if "X-Prefix-Cache-Key" in body:
                self.assertEqual(response.getheader("X-Prefix-Cache-Key"), body["X-Prefix-Cache-Key"])
            return body
        finally:
            conn.close()

    def test_auth_and_dm(self):
        self.assertEqual(self.request("/health", status=200), {"status": "ok", "service": "ambient_service"})
        for secret in ("", "wrong"):
            self.request("events/chat", event(), 401, **{"X-Internal-Secret": secret})
        with patch.dict(os.environ, AMBIENT_INTERNAL_SECRET=""):
            self.request("events/chat", event(), 401)
        for path in ("events/chat", "events/voice"):
            result = self.request(path, event(source_type="dm"), 400)
            self.assertEqual(result["error"], "DM_EXCLUDED_FROM_AI")
        self.assertEqual(self.app.store.get_l1("w"), [])

    def test_deprecated_room_questions(self):
        self.assertEqual(self.request("room-questions", {}, 404), {"error": "NOT_FOUND"})
        self.request("events/chat", event(text="@puzzle 점심 메뉴"))
        self.assertIsNone(self.pop())
        self.assertFalse(self.changes)

    def test_dm_excluded_from_all_memory_reads(self):
        store = self.app.store
        dm = event(source_type="dm", meeting_id="m")
        with self.assertRaisesRegex(ValueError, "DM_EXCLUDED_FROM_AI"):
            store.save_utterance(dm)
        store.rows["w"] = {"1": dm}
        self.assertEqual(store.get_l1("w"), [])
        self.assertEqual(store.get_l2_originals("w", "m", 1, 1), [])
        self.assertEqual(store.get_range_until("w", "m", 1), [])
        self.assertEqual(store.search_l3("w", "점심", "v"), [])

    def test_voice_version_and_translation(self):
        path = "events/voice"
        raw = event(meeting_id="m", source_version=2)
        self.request(path, {k: v for k, v in raw.items() if k != "source_version"}, 400)
        for v in (True, 0, 2**53):
            self.request(path, dict(raw, source_version=v), 400)
        patch_en = dict(raw, is_final=False, raw_text="", translated_text="lunch")
        self.request(path, patch_en, 400)
        self.request(path, dict(patch_en, target_lang="en_US"), 400)
        self.request(path, dict(patch_en, target_lang="en"), 202)
        self.assertFalse(self.app.store.get_l1("w"))
        self.request(path, raw)
        self.request(path, dict(raw, raw_text="conflict"), 409)
        self.request(path, dict(patch_en, target_lang="fr", translated_text="déjeuner"))
        self.request(path, dict(raw, source_version=1, raw_text="old", target_lang="en", translated_text="old"))
        row, = self.app.store.get_l1("w")
        self.assertEqual(row["source_version"], 2)
        self.assertEqual(row["raw_text"], raw["raw_text"])
        self.assertEqual(row["translations"], {"en": "lunch", "fr": "déjeuner"})
        self.assertEqual(row["translated_text"], "déjeuner")

    def test_revised_translation_before_original(self):
        store = self.app.store
        raw = event(meeting_id="m")
        store.save_utterance(raw)
        revised = dict(raw, source_version=2, raw_text="수정")
        store.save_utterance(dict(revised, is_final=False, target_lang="en", translated_text="revision"))
        self.assertEqual(store.get_l1("w")[0]["source_version"], 1)
        store.save_utterance(revised)
        row, = store.get_l1("w")
        self.assertEqual(row["source_version"], 2)
        self.assertEqual(row["translations"], {"en": "revision"})

    def test_active_jobs(self):
        path = "/internal/ai/active-jobs"
        self.request(path, status=401, **{"X-Internal-Secret": "wrong"})
        self.request(path, status=400)
        self.request(path + "?workspace_id=%20", status=400)
        path += "?workspace_id=w"
        self.app.dispatch([event()])
        self.app.dispatch([event(ws="other")])
        for _ in range(2):
            self.request("questions", dict(workspace_id="w", request_id="r", question="?"),
                         **{"X-Viewer-Id": "v", "X-Acl-Version": "1"})
        public, other, private = self.changes
        self.assertEqual(private["viewer_id"], "v")
        self.assertEqual(private["kind"], "qa")
        self.assertEqual(self.request(path, status=200), [public])
        self.assertEqual(self.request(path + "&viewer_id=u", status=200), [public])
        visible = {k: v for k, v in private.items() if k != "viewer_id"}
        self.assertEqual(self.request(path + "&viewer_id=v", status=200), [public, visible])
        with patch("server.time.monotonic", return_value=float("inf")):
            self.assertEqual(self.app.active_jobs("w", "v"), [])
        self.assertEqual(self.request(path + "&viewer_id=v", status=200), [])

    def test_coalesced_lifecycle(self):
        from pc2_client import Pc2Client

        self.app.pc2 = Pc2Client(base_url="")
        for n in (1, 2):
            self.request("events/chat", event(n, "회의"))
        start, = self.changes
        self.assertEqual((start["kind"], start["phase"], start["seq"]), ("approval_card", "started", 1))
        self.assertEqual(self.app.active_jobs("w", None), [start])
        self.assertTrue(self.app.process_one())
        self.assertEqual(self.changes, [start, dict(start, phase="completed", seq=2)])
        self.assertFalse(self.app.active_jobs("w", None))

    def test_reconcile_lifecycle(self):
        for n in range(1, 27):
            self.app.store.save_utterance(event(n, meeting_id="m"))
        data = dict(workspace_id="w", meeting_id="m", last_uttr_seq=26)
        self.request("reconcile", data)
        self.app.process_one()
        self.request("reconcile", data)
        start, = self.changes
        self.assertEqual(start["kind"], "minutes")
        self.app.process_one()
        self.assertEqual(self.changes, [start, dict(start, phase="completed", seq=2)])
        self.assertFalse(self.app.process_one())

    def test_reconcile_failure_survives_busy_retry(self):
        for n in range(1, 27):
            self.app.store.save_utterance(event(n, meeting_id="m"))
        for i in range(55):
            self.app.queue.enqueue("P1", i)
        data = dict(workspace_id="w", meeting_id="m", last_uttr_seq=26)
        self.request("reconcile", data, 503)
        for _ in range(55):
            self.pop()
        with patch.object(self.app.pc2, "handle", side_effect=TimeoutError()), self.assertLogs(level="ERROR"):
            self.app.process_one()
        self.request("reconcile", data)
        start, = self.changes
        self.app.process_one()
        self.assertEqual(self.changes, [start, dict(start, phase="failed", seq=2)])

    def test_pc2_empty_vs_invalid_json(self):
        from pc2_client import Pc2Client

        self.app.pc2 = Pc2Client(base_url="https://example.invalid", main_server_url="")
        for content, phase in (("[]", "completed"), ("[", "failed")):
            self.app.dispatch([event()])
            response = {"choices": [{"message": {"content": content}}]}
            with patch.object(self.app.pc2, "_request_json", return_value=response):
                self.app.process_one()
            self.assertEqual(self.changes[-1]["phase"], phase)

    def test_push_error_and_callback_isolation(self):
        from pc2_client import Pc2Client

        client = Pc2Client(base_url="https://example.invalid", main_server_url="https://example.invalid")
        self.app.pc2 = client
        self.app.dispatch([event()])
        with patch.object(client, "extract_p1", return_value=[{}]), \
                patch.object(client, "_request_json", side_effect=[[], TimeoutError()]), \
                self.assertLogs(level="ERROR"):
            self.app.process_one()
        self.assertEqual(self.changes[-1]["phase"], "failed")
        self.app.analysis_callback = lambda event: 1 / 0
        with self.assertLogs(level="WARNING"):
            self.app.dispatch([event(2)])
            with patch.object(client, "handle", return_value=0):
                self.assertTrue(self.app.process_one())
        self.assertFalse(self.app.active_jobs("w", None))

    def test_drop_and_final(self):
        post = "events/chat"
        self.request(post, event(seq=True), 400)
        self.request(post, event(is_final=False))
        self.assertFalse(self.app.store.get_l1("w"))
        self.assertFalse(self.request(post, event())["dispatched"])
        self.request(post, event(text="회의", is_final=False))
        self.request(post, event(text="회의"), 409)
        self.request(post, event(translated_text="lunch"))
        rows = self.app.store.get_l1("w")
        self.assertEqual(rows, [event(translated_text="lunch")])
        self.assertEqual(self.app.store.search_l3("w", "점심", "v"), rows)
        self.assertIsNone(self.pop())
        self.assertTrue(self.request(post, event(2, "회의"))["dispatched"])
        self.assertEqual(self.pop()["priority"], "P1")
        self.request(post, event(2, "회의"))
        self.assertIsNone(self.pop())

    def test_questions(self):
        body = dict(workspace_id="w", request_id="r", question="@JobsCord 점심")
        for headers in ({"X-Viewer-Id": "v"}, {"X-Acl-Version": "1"}):
            self.request("questions", body, 400, **headers)
        self.app.gate.should_dispatch = lambda _: self.fail("M5")
        keys = set()
        for ws, viewer, acl in (("w", "v", "1"), ("z", "v", "1"), ("w", "u", "1"), ("w", "v", "2")):
            result = self.request("questions", body | {"workspace_id": ws},
                                  **{"X-Viewer-Id": viewer, "X-Acl-Version": acl})
            keys.add(result["X-Prefix-Cache-Key"])
            job = self.pop()
            self.assertEqual(job["priority"], "P0")
            self.assertTrue({"L1", "L2_originals", "L3"} <= job["payload"].keys())
        self.assertEqual(len(keys), 4)
        self.assertEqual(build_prefix_cache_key("w", "v", "1", "m", "abc"),
                         "ws:w:viewer:v:acl:1:model:m:prefix:ba7816bf8f01cfea")

    def test_l2_context_and_chunk_resume(self):
        for n in range(1, 28):
            self.app.store.save_utterance(event(n, meeting_id="m"))
        self.app.store.save_l2_summary("w", "m", 1, 2, "메뉴 논의")
        scope = dict(workspace_id="w", meeting_id="m")
        self.request("questions", dict(scope, request_id="r", question="메뉴"),
                     **{"X-Viewer-Id": "v", "X-Acl-Version": "1"})
        context = self.pop()["payload"]
        self.assertEqual([r["seq"] for r in context["L2_originals"]], [1, 2])
        self.assertEqual(context["L1"][0]["seq"], 3)
        for i in range(55):
            self.app.queue.enqueue("P1", i)
        data = dict(scope, last_uttr_seq=27)
        self.request("reconcile", data, 503)
        for _ in range(55):
            self.pop()
        self.assertEqual(len(self.pop()["payload"]["transcript_chunks"][0]), 25)
        self.request("reconcile", data)
        self.assertEqual([r["seq"] for r in self.pop()["payload"]["transcript_chunks"][0]], [26, 27])
        self.assertIsNone(self.pop())

    def test_busy(self):
        for i in range(64):
            self.app.queue.enqueue("P0", i)
        result = self.request("questions", dict(workspace_id="w", request_id="r", question="?"),
                              503, **{"X-Viewer-Id": "v", "X-Acl-Version": "1"})
        self.assertEqual(result["error"], "PC2_BUSY")
        self.request("events/chat", event(text="회의"), 503)
        self.assertEqual(len(self.app.store.get_l1("w")), 1)
        for _ in range(64):
            self.pop()
        self.request("events/chat", event(text="회의"))
        self.assertEqual(self.pop()["priority"], "P1")

    def test_stale_voice_cannot_take_pending_retry(self):
        raw = event(text="회의", meeting_id="m", source_version=2)
        for i in range(56):
            self.app.queue.enqueue("P1", i)
        self.request("events/voice", raw, 503)
        for _ in range(56):
            self.pop()
        self.request("events/voice", dict(raw, source_version=1))
        self.assertIsNone(self.pop())
        self.request("events/voice", raw)
        self.assertEqual(self.pop()["payload"]["events"], [raw])

    def test_voice_and_reconcile(self):
        now = 0
        self.app.buffer = VoiceBatchBuffer(clock=lambda: now)
        def voice(n, text="점심"):
            return self.request("events/voice", event(n, text, meeting_id="m"))
        self.assertFalse(voice(1)["dispatched"])
        self.assertTrue(voice(2, "일정")["dispatched"])
        self.pop()
        self.app.batch = True
        voice(3, " ")
        voice(4)
        now = 9.99
        voice(5)
        self.assertIsNone(self.pop())
        now = 10
        self.request("/health", status=200)
        self.assertEqual([e["seq"] for e in self.pop()["payload"]["events"]], [4, 5])
        voice(6)
        self.request("reconcile", dict(workspace_id="w", meeting_id="m", last_uttr_seq=5))
        self.assertEqual(self.pop()["payload"]["events"][0]["seq"], 6)
        job = self.pop()
        self.assertEqual(job["priority"], "P2")
        self.assertEqual([r["seq"] for r in job["payload"]["transcript_chunks"][0]], [1, 2, 3, 4, 5])
        self.assertIsNone(self.pop())

    def test_pc2_p1_extract_validates_quotes_and_pushes(self):
        import io
        from pc2_client import Pc2Client

        calls = []

        class FakeResp:
            def __init__(self, payload):
                self.payload = json.dumps(payload).encode()
            def read(self):
                return self.payload
            def __enter__(self):
                return self
            def __exit__(self, *args):
                pass

        def fake_opener(req, timeout=0):
            body = json.loads(req.data.decode()) if req.data else None
            calls.append((req.full_url, body, timeout))
            if "/internal/ai-cards/pending" in req.full_url:
                return FakeResp([])
            if req.full_url.endswith("/chat/completions"):
                return FakeResp({
                    "choices": [{"message": {"content": json.dumps([
                        {
                            "source_ids": ["1"],
                            "action_type": "create_event",
                            "assignee_id": "UNASSIGNED",
                            "proposal": {"title": "팀 회의", "start": "내일 13:00", "due": "2026-12-30"},
                            "rationale": "회의 일정 제안",
                            "evidence_quotes": ["내일 회의하자"],
                        },
                        {
                            "source_ids": ["1"],
                            "action_type": "todo",
                            "assignee_id": "s",
                            "proposal": {"title": "환각 할 일"},
                            "rationale": "근거 없음",
                            "evidence_quotes": ["원문에 없는 문장"],
                        },
                    ])}}]
                })
            return FakeResp({"inserted": 1, "merged": 0})

        self.app.pc2 = Pc2Client(
            base_url="http://pc2.local:8000/v1",
            model="qwen4",
            main_server_url="http://main_server:8080",
            internal_secret="secret",
            opener=fake_opener, timeout=47,
        )
        self.request("events/chat", event(1, "내일 회의하자"))
        self.assertTrue(self.app.process_one())
        self.assertEqual(len(calls), 3)
        self.assertIn("/internal/ai-cards/pending", calls[0][0])
        self.assertIn("source_type=chat", calls[0][0])
        self.assertEqual([c[2] for c in calls], [3, 47, 5])
        self.assertNotIn("max_tokens", calls[1][1])
        self.assertEqual(calls[1][1]["reasoning_effort"], "low")
        self.assertNotIn("chat_template_kwargs", calls[1][1])
        prompt = json.loads(calls[1][1]["messages"][1]["content"])
        self.assertEqual(set(prompt["events"][0]), {"uttr_id", "seq", "speaker_id", "raw_text", "timestamp"})
        self.assertEqual(prompt["recent_context"], [])
        self.assertRegex(prompt["current_time_kst"], r"T\d\d:\d\d\+09:00$")
        self.assertTrue(calls[1][0].endswith("/chat/completions"))
        self.assertEqual(calls[2][0], "http://main_server:8080/internal/ai-cards")
        pushed = calls[2][1]["cards"]
        self.assertEqual(len(pushed), 1)
        self.assertEqual(pushed[0]["action_type"], "create_event")
        self.assertEqual(pushed[0]["proposal"], {"title": "팀 회의", "due": "2026-12-30"})

    def test_multiturn_followup_gate_and_pending_merge(self):
        from pc2_client import Pc2Client

        self.assertFalse(self.request("events/chat", event(1, "그럼 13시에 봐요", ws="cold"))["dispatched"])
        self.assertTrue(self.request("events/chat", event(1, "내일 UI확정 회의 하시죠"))["dispatched"])
        self.pop()
        self.assertTrue(self.request("events/chat", event(2, "13시 어때요"))["dispatched"])
        self.pop()
        self.assertTrue(self.request("events/chat", event(3, "그럼 13시에 봐요"))["dispatched"])

        calls = []

        class FakeResp:
            def __init__(self, payload):
                self.payload = json.dumps(payload).encode()
            def read(self):
                return self.payload
            def __enter__(self):
                return self
            def __exit__(self, *args):
                pass

        def fake_opener(req, timeout=0):
            body = json.loads(req.data.decode()) if req.data else None
            calls.append((req.full_url, body))
            if "/internal/ai-cards/pending" in req.full_url:
                return FakeResp([{
                    "card_id": "c1",
                    "version": 1,
                    "action_type": "create_event",
                    "proposal": {"title": "UI확정 회의"},
                }])
            if req.full_url.endswith("/chat/completions"):
                return FakeResp({
                    "choices": [{"message": {"content": json.dumps([{
                        "merge_card_id": "c1",
                        "expected_version": 1,
                        "source_ids": ["1", "3"],
                        "action_type": "create_event",
                        "assignee_id": "UNASSIGNED",
                        "proposal": {"title": "UI확정 회의", "start": "2026-12-30T13:00:00+09:00"},
                        "rationale": "13시로 시간 확정",
                        "evidence_quotes": ["내일 UI확정 회의 하시죠", "그럼 13시에 봐요"],
                    }])}}]
                })
            return FakeResp({"inserted": 0, "merged": 1})

        self.app.pc2 = Pc2Client(
            base_url="http://pc2.local:8000/v1",
            model="qwen4",
            main_server_url="http://main_server:8080",
            internal_secret="secret",
            opener=fake_opener,
        )
        self.assertTrue(self.app.process_one())
        self.assertEqual(len(calls), 3)
        prompt_json = json.loads(calls[1][1]["messages"][1]["content"])
        self.assertEqual(prompt_json["open_pending_cards"][0]["card_id"], "c1")
        pushed = calls[2][1]["cards"]
        self.assertEqual(len(pushed), 1)
        self.assertEqual(pushed[0]["merge_card_id"], "c1")
        self.assertEqual(pushed[0]["expected_version"], 1)
        self.assertEqual(pushed[0]["proposal"]["start"], "2026-12-30T13:00:00+09:00")

    def test_chat_burst_while_pc2_blocked(self):
        from io import BytesIO
        from pc2_client import Pc2Client

        entered, release = Event(), Event()
        calls = []

        def opener(req, timeout):
            prompt = json.loads(json.loads(req.data)["messages"][1]["content"])
            calls.append([e["seq"] for e in prompt["events"]])
            if len(calls) == 1:
                entered.set()
                release.wait(5)
            return BytesIO(b'{"choices":[{"message":{"content":"[]"}}]}')

        self.app.pc2 = Pc2Client(base_url="http://pc2.local", main_server_url="", opener=opener)
        self.request("events/chat", event(1, "회의"))
        worker = Thread(target=self.app.process_one)
        worker.start()
        try:
            self.assertTrue(entered.wait(2))
            for n in (6, 4, 2, 3, 5):
                self.request("events/chat", event(n, "회의"))
            self.assertTrue(worker.is_alive())
        finally:
            release.set()
            worker.join(2)
        self.assertFalse(worker.is_alive())
        self.assertTrue(self.app.process_one())
        self.assertFalse(self.app.process_one())
        self.assertEqual(calls, [[1], [2, 3, 4, 5, 6]])

    def test_chat_full_batch_retry_and_split(self):
        # Retry at admission so store finalization cannot hide queue duplicates.
        for n in range(1, 11):
            self.app.dispatch([event(n)])
        self.app.dispatch([event(7)])
        self.app.dispatch([event(11)])
        self.app.dispatch([event(8)])
        self.assertEqual([e["seq"] for e in self.pop()["payload"]["events"]], list(range(1, 11)))
        self.assertEqual(self.pop()["payload"]["events"], [event(11)])
        self.assertIsNone(self.pop())

    def test_chat_context_before_voice_limit(self):
        self.app.store.save_utterance(event(1))
        for n in range(2, 27):
            self.app.store.save_utterance(event(n, meeting_id="m"))
        self.request("events/chat", event(27, "회의"))
        self.app.store.save_utterance(event(28))
        self.request("events/chat", event(29, "회의"))
        self.assertEqual(self.pop()["payload"]["recent_context"], [event(1), event(28)])

    def test_only_sent_context_can_supply_evidence(self):
        from pc2_client import Pc2Client

        client = Pc2Client(base_url="http://pc2.local")
        rows = [event(n, "quote") for n in range(1, 15)]
        items = [dict(source_ids=[uid], evidence_quotes=["quote"], action_type="todo")
                 for uid in ("1", "2")]
        response = {"choices": [{"message": {"content": json.dumps(items)}}]}
        with patch.object(client, "_request_json", return_value=response) as request:
            cards = client.extract_p1(dict(events=rows[-1:], recent_context=rows))
        prompt = json.loads(request.call_args.kwargs["body"]["messages"][1]["content"])
        context = prompt["recent_context"]
        self.assertEqual([r["uttr_id"] for r in context], [str(n) for n in range(2, 14)])
        self.assertEqual(set(context[0]), {"uttr_id", "speaker_id", "raw_text"})
        self.assertEqual([card["source_ids"] for card in cards], [["2"]])

    def test_chat_merge_at_capacity(self):
        self.app.dispatch([event(1)])
        for i in range(55):
            self.app.queue.enqueue("P1", i)
        self.app.dispatch([event(2)])
        self.app.dispatch([event(2)])
        self.assertEqual(self.pop()["payload"]["events"], [event(1), event(2)])

    def test_merge_partial_patches_in_sequence(self):
        from pc2_client import validate_candidates

        events = [event(1, "내일 회의", speaker_id="first"), event(2, "13시")]
        item = dict(action_type="todo", source_ids=["2", "1"], evidence_quotes=["13시", "내일"])
        self.assertEqual(validate_candidates([item], events[1:], events[:1])[0]["proposer_id"], "first")
        base = dict(action_type="create_event", merge_card_id="c1", expected_version=99)
        date = dict(base, source_ids=["1"], evidence_quotes=["내일"], proposal={"date": "2026-12-30"})
        hour = dict(base, source_ids=["2"], evidence_quotes=["13시"], proposal={"time": "13:00"})
        pending = [{"card_id": "c1", "version": 4}]
        cards = validate_candidates([hour, date, date], events, open_pending=pending)
        self.assertEqual(len(cards), 1)
        self.assertEqual(cards[0]["proposer_id"], "first")
        self.assertEqual(cards[0]["expected_version"], 4)
        self.assertEqual(cards[0]["proposal"], {"date": "2026-12-30", "time": "13:00"})
        self.assertEqual(cards[0]["source_ids"], ["1", "2"])
        self.assertEqual(cards[0]["evidence_quotes"], ["내일", "13시"])
        self.assertEqual(cards, validate_candidates([date, hour], events, open_pending=pending))

    def test_pc2_failure_is_isolated(self):
        from pc2_client import Pc2Client, validate_candidates

        def failing_opener(req, timeout=0):
            raise TimeoutError("pc2 down")

        self.app.pc2 = Pc2Client(
            base_url="http://pc2.local:8000/v1",
            main_server_url="http://main_server:8080",
            internal_secret="secret",
            opener=failing_opener,
        )
        self.request("events/chat", event(1, "내일 회의하자"))
        self.assertTrue(self.app.process_one())
        self.assertEqual(len(self.app.store.get_l1("w")), 1)

        start, finish = self.changes
        self.assertEqual(finish, dict(start, phase="failed", seq=2))

        # Unhashable action_type (e.g. list from LLM) must not raise TypeError
        ev = event(1, "내일 회의하자")
        valid = validate_candidates([
            {"action_type": ["create_event"], "source_ids": ["1"], "evidence_quotes": ["내일 회의하자"]},
            {"action_type": "create_event", "source_ids": ["1"], "evidence_quotes": ["내일 회의하자"], "proposal": {"title": "회의"}},
        ], [ev])
        self.assertEqual(len(valid), 1)

        # Unexpected exception inside pc2.handle must not kill worker loop
        seen = []

        class FlakyPc2:
            def handle(self, job):
                seq = job["payload"]["events"][0]["seq"]
                seen.append(seq)
                if seq == 2:
                    raise RuntimeError("boom")

        self.app.pc2 = FlakyPc2()
        self.request("events/chat", event(2, "내일 회의하자"))
        self.request("events/chat", event(3, "모레 회의하자", ws="w2"))
        self.assertTrue(self.app.process_one())
        self.assertTrue(self.app.process_one())
        self.assertEqual(seen, [2, 3])
