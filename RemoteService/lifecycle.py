"""Windows process lifecycle for one KSP installation."""

import json
import os
import subprocess
from threading import Lock
from component import IPC_DIRECTORY


class LifecycleError(RuntimeError):
    pass


def powershell(script, **values):
    try:
        result = subprocess.run(
            ["powershell.exe", "-NoProfile", "-NonInteractive", "-Command",
             "[Console]::OutputEncoding = [Text.Encoding]::UTF8\n" + script],
            env={**os.environ, **values}, capture_output=True, encoding="utf-8-sig",
            creationflags=subprocess.CREATE_NO_WINDOW, timeout=12, check=True,
        )
        return json.loads(result.stdout)
    except (subprocess.SubprocessError, OSError, ValueError) as error:
        raise LifecycleError("Windows could not inspect or close KSP") from error


class KspProcess:
    def __init__(self, root):
        self.exe = root / "KSP_x64.exe"
        self.component_session = root / IPC_DIRECTORY / "session.txt"
        self.lock = Lock()
        self.child = None
        self.closing = None

    def _find(self):
        rows = powershell("""
$processes = @(Get-Process -Name KSP_x64 -ErrorAction SilentlyContinue | ForEach-Object {
    try {
        if ($_.Path) {
            [pscustomobject]@{ pid=$_.Id; path=$_.Path;
                started=([DateTimeOffset]$_.StartTime).ToUnixTimeMilliseconds() }
        }
    } catch {}
})
ConvertTo-Json -InputObject $processes -Compress
""")
        matches = [row for row in rows if os.path.normcase(row["path"]) ==
                   os.path.normcase(str(self.exe))]
        if len(matches) > 1:
            raise LifecycleError("Multiple processes match this KSP installation")
        return matches[0] if matches else None

    def _inspect(self):
        active = self._find()
        if not active:
            self.closing = None
            if self.child is not None and self.child.poll() is None:
                return {"state": "starting", "pid": self.child.pid, "componentReady": False}
            self.child = None
            return {"state": "stopped", "pid": None, "componentReady": False}
        identity = (active["pid"], active["started"])
        stopping = self.closing == identity
        if not stopping:
            self.closing = None
        try:
            ready = self.component_session.stat().st_mtime_ns // 1_000_000 >= active["started"]
        except FileNotFoundError:
            ready = False
        return {"state": "stopping" if stopping else "running" if ready else "starting",
                "pid": active["pid"], "started": active["started"],
                "componentReady": ready and not stopping}

    def status(self):
        with self.lock:
            return self._inspect()

    def start(self):
        with self.lock:
            current = self._inspect()
            if current["state"] != "stopped":
                return current
            self.child = subprocess.Popen([str(self.exe)], cwd=self.exe.parent,
                                          stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL,
                                          stderr=subprocess.DEVNULL)
            return {"state": "starting", "pid": self.child.pid, "componentReady": False}

    def stop(self):
        with self.lock:
            current = self._inspect()
            if current["state"] in ("stopped", "stopping"):
                return current
            if "started" not in current:
                raise LifecycleError("KSP is starting. Retry when its window is available")
            sent = powershell("""
$p = Get-Process -Id ([int]$env:KSP_SERVICE_PID) -ErrorAction SilentlyContinue
$accepted = $false
if ($p -and $p.Path -eq $env:KSP_SERVICE_EXE -and
    ([DateTimeOffset]$p.StartTime).ToUnixTimeMilliseconds() -eq [long]$env:KSP_SERVICE_STARTED) {
    $accepted = $p.CloseMainWindow()
}
ConvertTo-Json -InputObject $accepted -Compress
""", KSP_SERVICE_PID=str(current["pid"]), KSP_SERVICE_EXE=str(self.exe),
                KSP_SERVICE_STARTED=str(current["started"]))
            if not sent:
                raise LifecycleError("KSP has no closeable window yet or is waiting for input")
            self.closing = (current["pid"], current["started"])
            return {**current, "state": "stopping", "componentReady": False}
