"""Client for the local component bridge used by ArmorControl."""

import json
import os
from pathlib import Path
import time
from uuid import uuid4


IPC_DIRECTORY = Path("BuildArtifacts/KSPComponentControl/ipc")
TELEMETRY_CHANNELS = frozenset(("fast", "regular", "panel", "automation", "kos", "landingReadback"))


def find_game_root(configured=None):
    given = configured or os.environ.get("KSP_ROOT")
    if given:
        candidates = (Path(given).expanduser().resolve(),)
    else:
        candidates = (Path.cwd(), *Path(__file__).resolve().parents)
    for path in candidates:
        if (path / "KSP_x64.exe").is_file() and (path / "GameData").is_dir():
            return path
    raise ValueError("Set gameRoot or KSP_ROOT to the directory containing KSP_x64.exe and GameData")


class Component:
    def __init__(self, game_root):
        self.root = game_root / IPC_DIRECTORY

    def read(self, op, **fields):
        if op not in ("status", "parts", "telemetry"):
            raise ValueError("Unsupported telemetry operation")
        return self.call(op, timeout=2, **fields)

    def call(self, op, timeout=135, **fields):
        session_file = self.root / "session.txt"
        session = session_file.read_text(encoding="utf-8-sig").strip()
        ident = uuid4().hex
        frame = dict(fields, op=op, session=session, id=ident)
        if op == "armor":
            params = frame.pop("params", {})
            name = frame.pop("name")
            vessel = frame["vesselId"]
            packet = dict(params, type="command", commandId=ident, name=name,
                          vesselId=vessel, expectedVesselId=vessel)
            frame["payload"] = json.dumps(packet, ensure_ascii=False, separators=(",", ":"))
        request = self.root / "requests" / f"{time.time_ns():020d}-{ident}.req"
        temporary = request.with_suffix(".tmp")
        response = self.root / "results" / f"{ident}.json"
        try:
            temporary.write_text(json.dumps(frame, ensure_ascii=False), encoding="utf-8")
            os.replace(temporary, request)
            deadline = time.monotonic() + timeout
            while time.monotonic() < deadline:
                if response.is_file():
                    result = json.loads(response.read_text(encoding="utf-8-sig"))
                    if result.get("session") != session or result.get("id") != ident:
                        raise RuntimeError("KSP acknowledgement does not match the request")
                    return result
                if session_file.read_text(encoding="utf-8-sig").strip() != session:
                    raise RuntimeError("KSP restarted before acknowledgement")
                time.sleep(0.05)
            raise TimeoutError("KSP acknowledgement timed out")
        finally:
            for path in (temporary, request, response):
                try:
                    path.unlink(missing_ok=True)
                except OSError:
                    pass
