"""Manage a headless capture using the desktop recorder's data pipeline."""

from datetime import datetime
import json
import os
from pathlib import Path
import re
from threading import Event, Lock, Thread
import time


RECORDING_ID = re.compile(r"[0-9]{4}-[0-9]{2}-[0-9]{2}_[0-9]{6}-[0-9]{6}\Z")
ASSETS = {"telemetry.jsonl": "application/x-ndjson",
          "telemetry.csv": "text/csv; charset=utf-8",
          "telemetry.html": "text/html; charset=utf-8"}


def finished(folder):
    try:
        file = folder / "telemetry.jsonl"
        with file.open("rb") as stream:
            stream.seek(max(0, file.stat().st_size - 8192), os.SEEK_SET)
            return json.loads(stream.read().rstrip().splitlines()[-1]).get("kind") == "end"
    except (OSError, ValueError, IndexError, AttributeError):
        return False


class Recordings:
    def __init__(self, directory, raw_traces, read, capture, merge, export):
        self.directory = Path(directory).resolve()
        self.raw_traces = raw_traces
        self.read, self.capture, self.merge, self.export = read, capture, merge, export
        self.lock = Lock()
        self.stop_requested = None
        self.state = {"state": "idle", "id": None, "samples": 0}
        self.thread = None

    def status(self):
        with self.lock:
            return dict(self.state)

    def start(self):
        with self.lock:
            if self.stop_requested is not None:
                return dict(self.state)
            folder = self.directory / datetime.now().strftime("%Y-%m-%d_%H%M%S-%f")
            folder.mkdir(parents=True, exist_ok=False)
            self.state = {"id": folder.name, "state": "waiting", "samples": 0}
            self.stop_requested = Event()
            self.thread = Thread(target=self._run, args=(folder, self.stop_requested), daemon=True)
            self.thread.start()
            return dict(self.state)

    def stop(self):
        with self.lock:
            if self.stop_requested is not None and not self.stop_requested.is_set():
                self.stop_requested.unix_ms = time.time_ns() // 1_000_000
                self.stop_requested.set()
                self.state["state"] = "finalizing"
            return dict(self.state)

    def close(self):
        self.stop()
        if self.thread is not None:
            self.thread.join()

    def _run(self, folder, stop_event):
        def notify(kind, data):
            with self.lock:
                if stop_event.is_set():
                    return
                if kind == "state":
                    self.state.update(state="recording", samples=data["count"], vessel=data.get("vessel"))
                    self.state.pop("detail", None)
                elif kind == "waiting":
                    self.state.update(state="waiting", detail=data)

        try:
            self.capture(folder, stop_event, notify, self.read)
            final_frames = self.merge(folder, self.raw_traces)
            _, samples = self.export(folder)
            result = {"state": "complete" if samples else "empty", "samples": samples,
                      "finalFrames": final_frames}
            if not samples:
                result["detail"] = "recording finished without a single sample"
        except Exception as error:
            result = {"state": "failed", "detail": str(error)}
        with self.lock:
            self.state.pop("detail", None)
            self.state.update(result)
            self.stop_requested = None

    def _folder(self, ident):
        if not RECORDING_ID.fullmatch(ident):
            return None
        folder = self.directory / ident
        resolved = folder.resolve()
        return folder if resolved == folder and folder.is_dir() else None

    def _assets(self, ident):
        folder = self._folder(ident)
        current = self.status()
        if folder is None or (current["id"] == ident and current["state"] in
                              ("waiting", "recording", "finalizing")):
            return {}
        return {name: path for name in ASSETS if (path := folder / name).is_file()
                and path.resolve() == path}

    def list(self):
        if not self.directory.is_dir():
            return []
        return [{"id": folder.name, "files": list(assets)}
                for folder in sorted(self.directory.iterdir(), reverse=True)
                if (assets := self._assets(folder.name)) and
                "telemetry.jsonl" in assets and finished(folder)]

    def download(self, ident, name):
        assets = self._assets(ident)
        if name not in assets or "telemetry.jsonl" not in assets or not finished(assets["telemetry.jsonl"].parent):
            raise FileNotFoundError(name)
        return assets[name], ASSETS[name]
