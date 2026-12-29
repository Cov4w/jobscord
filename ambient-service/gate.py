import re
import time

FOLLOWUP_RE = re.compile(
    r"(\d{1,2}\s*시|\d{1,2}:\d{2}|\d{1,2}\s*분|오전|오후|내일|모레|오늘|다음\s*주|"
    r"좋아요|좋아|봐요|확정|오케이|ok|콜|어때|할까요|변경|미루|취소|그때|그날)",
    re.IGNORECASE,
)


class M5Gate:
    def __init__(self, threshold=0.50):
        self.threshold = threshold

    # shortcut: heuristic M5 stub; plug in trained M5 SoftVoting artifact in WBS 6.2
    def score(self, text, has_open_pending=False):
        words = ("회의", "일정", "마감", "까지", "하자", "할게", "결정", "예약", "해주세요",
                 "meeting", "schedule", "deadline", "todo", "i will")
        if any(word in text.casefold() for word in words):
            return 0.9
        if has_open_pending and FOLLOWUP_RE.search(text):
            return 0.75
        return 0.1

    def should_dispatch(self, text, has_open_pending=False):
        score = self.score(text, has_open_pending=has_open_pending)
        return score >= self.threshold, score


class VoiceBatchBuffer:
    def __init__(self, window_seconds=10.0, clock=time.monotonic):
        self.window = window_seconds
        self.clock = clock
        self.pending = {}

    def add(self, event):
        if not event["raw_text"].strip() or event.get("is_silence"):
            return
        key = event["workspace_id"], event["meeting_id"]
        self.pending.setdefault(key, (self.clock() + self.window, []))[1].append(event)

    def due(self):
        now = self.clock()
        return [key for key, (deadline, _) in self.pending.items() if deadline <= now]

    def flush(self, workspace_id, meeting_id):
        return self.pending.pop((workspace_id, meeting_id), (None, []))[1]
