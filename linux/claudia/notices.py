"""任務通知的去重和節流（照搬 Windows 版 app/src/TaskNoticePolicy.cs）"""

import time

from . import store

class TaskNoticePolicy:
    def __init__(self, started_at):
        self.started = started_at
        self.seen = set()
        self.shown = {}

    def accept(self, nid, kind, ts, now, enabled, foreground, background_only):
        if not nid or nid in self.seen:
            return False
        self.seen.add(nid)
        if len(self.seen) > 2000:
            self.seen = {nid}
        if kind not in ("complete", "error", "waiting"):
            return False
        if ts != ts or ts < self.started or ts > now + 5 or now - ts > 60:
            return False
        if not enabled or background_only and foreground:
            return False
        # 一小段時間裡來好幾條（重複的訊號）只彈一次，也不攢著補彈
        if kind in self.shown and now - self.shown[kind] < 8:
            return False
        self.shown[kind] = now
        return True


def legacy_notice(state):
    if "noticeV" in state or "ts" not in state:
        return None
    pose, ev = state.get("pose"), state.get("event")
    kind = "waiting" if pose == "asking" else "complete" if ev == "Stop" and pose in ("happy", "proud") else \
        "error" if ev == "Stop" and pose == "oops" else None
    if kind:
        try:
            return f"state:{state['ts']}:{kind}", kind, float(state["ts"])
        except (TypeError, ValueError):
            pass
    return None


def pending_notices(stamps):
    cutoff = time.time() - 120
    for file in store.STATE.glob("claude-notify-*.json"):
        result = store.changed_state(file, stamps, max_bytes=100000, not_before=cutoff)
        if result is None:
            continue
        events = result[0].get("events")
        if not isinstance(events, list):
            continue
        for event in events:
            if isinstance(event, dict) and {"id", "kind", "ts"} <= event.keys():
                try:
                    yield str(event["id"]), str(event["kind"]), float(event["ts"])
                except (TypeError, ValueError):
                    pass
