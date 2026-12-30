import hashlib
import math
from abc import ABC, abstractmethod
from collections import Counter
from operator import itemgetter


def build_prefix_cache_key(workspace_id, viewer_id, acl_version, model_version, prefix_text):
    digest = hashlib.sha256(prefix_text.encode()).hexdigest()[:16]
    return f"ws:{workspace_id}:viewer:{viewer_id}:acl:{acl_version}:model:{model_version}:prefix:{digest}"


class Conflict(Exception):
    pass


class MemoryStore(ABC):
    @abstractmethod
    def save_utterance(self, event: dict) -> bool:
        """Return True only on first finalization."""

    @abstractmethod
    def get_l1(self, workspace_id: str, meeting_id: str | None = None, limit: int = 25, chat_only: bool = False) -> list[dict]: ...

    @abstractmethod
    def save_l2_summary(self, workspace_id: str, meeting_id: str, start_seq: int,
                        end_seq: int, summary: str): ...

    @abstractmethod
    def get_l2_originals(self, workspace_id: str, meeting_id: str, start_seq: int,
                         end_seq: int) -> list[dict]: ...

    def l2_ranges(self, workspace_id, meeting_id):
        return []

    @abstractmethod
    def search_l3(self, workspace_id: str, query: str, viewer_id: str, top_k: int = 10) -> list[dict]: ...

    @abstractmethod
    def get_range_until(self, workspace_id: str, meeting_id: str, last_uttr_seq: int) -> list[dict]: ...


def cosine(a, b):
    norm = math.hypot(*a) * math.hypot(*b)
    return math.sumprod(a, b) / norm if norm else 0


# shortcut: in-memory L1/L2/L3 store; Na Seongwon implements PgVectorMemoryStore in WBS 6.8
class InMemoryStore(MemoryStore):
    def __init__(self, embed_fn=None):
        self.rows = {}
        self.summaries = {}
        self.pending_translations = {}
        self.embed_fn = embed_fn

    def save_utterance(self, event):
        if event.get("source_type") == "dm":
            raise ValueError("DM_EXCLUDED_FROM_AI")
        rows = self.rows.setdefault(event["workspace_id"], {})
        uid = event["uttr_id"]
        old = rows.get(uid, {})
        if old and any(old.get(k) != event.get(k) for k in ("meeting_id", "seq", "speaker_id")):
            raise Conflict
        if "source_version" in event:
            version = event["source_version"]
            previous = old.get("source_version", 0)
            if version < previous:
                return False
            key = event["workspace_id"], uid
            if old.get("is_final") and version == previous:
                if event["is_final"] and event["raw_text"] != old["raw_text"]:
                    raise Conflict
                row = old.copy()
            elif old.get("is_final") and not event["is_final"]:
                # Keep the confirmed text visible until the revised original arrives.
                if "translated_text" in event:
                    patches = self.pending_translations.setdefault(key, {})
                    patches.setdefault(version, {})[event["target_lang"]] = event["translated_text"]
                return False
            else:
                row = old | event if version == previous else event.copy()
                if key in self.pending_translations:
                    patches = self.pending_translations[key]
                    if version in patches:
                        translations = patches[version]
                        lang = next(reversed(translations))
                        row.update(translations=translations, target_lang=lang, translated_text=translations[lang])
                    for v in list(patches):
                        if v <= version:
                            del patches[v]
                    if not patches:
                        del self.pending_translations[key]
            row.setdefault("translations", {})
            if "translated_text" in event:
                lang, text = event["target_lang"], event["translated_text"]
                row.update(target_lang=lang, translated_text=text,
                           translations=row["translations"] | {lang: text})
            rows[uid] = row
            return event["is_final"] and not old.get("is_final", False)
        if old.get("is_final"):
            if event["is_final"]:
                if old["raw_text"] != event["raw_text"]:
                    raise Conflict
                if "translated_text" in event:
                    rows[uid] = old | {"translated_text": event["translated_text"]}
            return False
        rows[uid] = old | event
        return event["is_final"]

    def _final(self, ws, meeting=None):
        return [r.copy() for r in self.rows.get(ws, {}).values()
                if r.get("source_type") != "dm" and r["is_final"]
                and (meeting is None or r.get("meeting_id") == meeting)]

    def get_l1(self, workspace_id, meeting_id=None, limit=25, chat_only=False):
        rows = self._final(workspace_id, meeting_id)
        if chat_only and meeting_id is None:
            rows = [r for r in rows if not r.get("meeting_id")]
        return sorted(rows, key=itemgetter("seq"))[-limit:] if limit > 0 else []

    def save_l2_summary(self, workspace_id, meeting_id, start_seq, end_seq, summary):
        if not 1 <= start_seq <= end_seq:
            raise ValueError
        self.summaries[workspace_id, meeting_id, start_seq, end_seq] = summary

    def l2_ranges(self, workspace_id, meeting_id):
        return sorted((start, end) for ws, mid, start, end in self.summaries
                      if (ws, mid) == (workspace_id, meeting_id))

    def get_l2_originals(self, workspace_id, meeting_id, start_seq, end_seq):
        return [r for r in self.get_range_until(workspace_id, meeting_id, end_seq)
                if r["seq"] >= start_seq]

    def get_range_until(self, workspace_id, meeting_id, last_uttr_seq):
        rows = self._final(workspace_id, meeting_id)
        return sorted((r for r in rows if r["seq"] <= last_uttr_seq), key=itemgetter("seq"))

    def search_l3(self, workspace_id, query, viewer_id, top_k=10):
        if not viewer_id.strip() or top_k <= 0:
            return []
        rows = {r["uttr_id"]: r for r in self._final(workspace_id)}
        terms = set(query.casefold().split())
        scores = Counter()
        vector = self.embed_fn(query) if self.embed_fn else None
        keywords, similarities = {}, {}
        for uid, row in rows.items():
            text = row["raw_text"]
            keywords[uid] = sum(text.casefold().count(t) for t in terms)
            if vector is not None:
                similarities[uid] = cosine(vector, self.embed_fn(text))
        for branch in (keywords, similarities):
            for rank, uid in enumerate(sorted(branch, key=branch.get, reverse=True), 1):
                if branch[uid] > 0:
                    scores[uid] += 1 / (60 + rank)
        return [rows[uid] for uid, _ in scores.most_common(top_k)]
