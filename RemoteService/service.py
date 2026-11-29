"""Authenticated loopback API for KSP process control and telemetry."""

import argparse
from hmac import compare_digest
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from ipaddress import IPv4Address
import json
import os
from pathlib import Path
import re
import secrets
from shutil import copyfileobj
from threading import Lock
from urllib.parse import urlsplit

from lifecycle import KspProcess, LifecycleError, powershell
from recordings import Recordings
from component import Component, TELEMETRY_CHANNELS, find_game_root
from telemetry.capture import capture, export
from telemetry.final_trace import attach_final_samples


DEFAULT_LISTEN_IP = "127.0.0.1"
DEFAULT_PORT = 18771
DEFAULT_CONFIG = Path(__file__).resolve().with_name("config.json")
MAX_BODY = 65536
VESSEL_ID = re.compile(r"[0-9a-f]{32}\Z")

# All listed operations are implemented by the installed component plugin.
# Test-only fixture shortcuts remain available through the local test client.
OPERATIONS = {
    "status": ((), ()), "saves": ((), ()),
    "snapshots": (("save",), ()), "craft": (("save",), ()),
    "vessels": (("save",), ()), "parts": (("save", "vesselId"), ()),
    "telemetry": (("save", "vesselId", "kind"), ()),
    "load": (("save", "snapshot"), ("vesselId",)),
    "spacecenter": (("save", "snapshot"), ()),
    "launch": (("save", "craft"), ("site",)),
    "focus": (("save", "vesselId"), ()),
    "checkpoint": (("save", "vesselId", "snapshot"), ()),
    "armor": (("save", "vesselId", "name"), ("params",)),
}


class ApiError(RuntimeError):
    def __init__(self, status, message, receipt=None):
        super().__init__(message)
        self.status = status
        self.receipt = receipt


def public_receipt(receipt):
    return {key: value for key, value in receipt.items() if key != "session"}


def control_arguments(body):
    op = body.get("op")
    if not isinstance(op, str) or op not in OPERATIONS:
        raise ApiError(400, "Unknown component operation")
    required, optional = OPERATIONS[op]
    fields = {key: value for key, value in body.items() if key != "op"}
    if not set(required) <= fields.keys() or fields.keys() - set(required + optional):
        raise ApiError(400, f"{op} requires {', '.join(required) or 'no fields'}")
    for key, value in fields.items():
        if key == "params":
            if not isinstance(value, dict):
                raise ApiError(400, "params must be an object")
        elif not isinstance(value, str) or not value.strip() or "\0" in value or len(value) > 1024:
            raise ApiError(400, f"Invalid {key}")
    if "vesselId" in fields and not VESSEL_ID.fullmatch(fields["vesselId"]):
        raise ApiError(400, "Use the vesselId from KSP without hyphens")
    if op == "armor" and fields["name"].startswith(("game.", "server.")):
        raise ApiError(400, "Use a vessel-scoped ArmorControl command")
    if op == "telemetry" and fields["kind"] not in TELEMETRY_CHANNELS:
        raise ApiError(400, "Unknown telemetry channel")
    return op, fields


class Application:
    def __init__(self, game, recordings, component):
        self.game = game
        self.recordings = recordings
        self.component = component
        self.commands = Lock()

    def _call(self, op, timeout=5, **fields):
        try:
            return public_receipt(self.component(op, timeout=timeout, **fields))
        except TimeoutError:
            raise ApiError(504, "KSP acknowledgement timed out. Check state before retrying") from None
        except (OSError, ValueError, RuntimeError):
            raise ApiError(503, "KSP component interface is unavailable") from None

    def status(self):
        game = self.game.status()
        component = None
        if game["componentReady"]:
            try:
                candidate = self._call("status", timeout=2)
                if candidate.get("ok"):
                    component = candidate
            except ApiError:
                pass
        return {"ksp": game, "component": component, "telemetry": self.recordings.status()}

    def lifecycle(self, start):
        with self.commands:
            if start:
                return self.game.start()
            state = self.game.stop()
            self.recordings.stop()
            return state

    def control(self, body):
        op, fields = control_arguments(body)
        with self.commands:
            if not self.game.status()["componentReady"]:
                raise ApiError(503, "KSP component interface is not ready")
            current = self._call("status")
            if not current.get("ok"):
                raise ApiError(503, "KSP state is unavailable")
            if op == "status":
                return current
            if op in ("armor", "checkpoint", "parts", "telemetry"):
                if not current.get("flightReady") or any(current.get(k) != fields[k] for k in ("save", "vesselId")):
                    raise ApiError(409, "The requested vessel is no longer the active flight")
            if op in ("focus", "launch", "vessels") and current.get("save") != fields["save"]:
                raise ApiError(409, "The requested save is no longer active")
            response = self._call(op, timeout=130 if op in ("load", "focus", "spacecenter", "launch") else 15,
                                  **fields)
            if not response.get("ok"):
                raise ApiError(409, response.get("error") or "KSP rejected the command", response)
            return response


class Service(ThreadingHTTPServer):
    daemon_threads = True

    def __init__(self, listen_ip, port, key, app):
        self.key = key
        self.app = app
        super().__init__((listen_ip, port), Request)


class Request(BaseHTTPRequestHandler):
    def setup(self):
        self.request.settimeout(15)
        super().setup()

    def log_message(self, *_):
        # Request paths and authorization data need not be persisted.
        pass

    def _headers(self, status, content_type, size):
        self.send_response(status)
        self.send_header("Content-Type", content_type)
        self.send_header("Content-Length", str(size))
        self.send_header("Cache-Control", "no-store")
        self.send_header("X-Content-Type-Options", "nosniff")

    def _json(self, status, payload):
        data = json.dumps(payload, ensure_ascii=False).encode()
        self._headers(status, "application/json; charset=utf-8", len(data))
        self.end_headers()
        self.wfile.write(data)

    def _body(self):
        lengths = self.headers.get_all("Content-Length", [])
        if self.headers.get("Transfer-Encoding") or len(lengths) != 1 or not lengths[0].isascii() or not lengths[0].isdigit():
            raise ApiError(400, "A Content-Length is required")
        if len(lengths[0]) > 6 or not 0 < int(lengths[0]) <= MAX_BODY:
            raise ApiError(413, "Invalid body size")
        if self.headers.get_content_type() != "application/json":
            raise ApiError(415, "Use application/json")
        try:
            body = json.loads(self.rfile.read(int(lengths[0])).decode("utf-8"))
        except (ValueError, RecursionError):
            raise ApiError(400, "Invalid JSON") from None
        if not isinstance(body, dict):
            raise ApiError(400, "Use a JSON object")
        return body

    def _authorize(self):
        local_ip = self.request.getsockname()[0]
        hosts = {local_ip}
        if IPv4Address(local_ip).is_loopback:
            hosts.add("localhost")
        port = self.server.server_port
        authorities = {f"{host}:{port}" for host in hosts}
        if port == 80:
            authorities.update(hosts)
        received = self.headers.get_all("Host", [])
        if len(received) != 1 or received[0].lower() not in authorities:
            raise ApiError(400, "Use the service's IP address")
        auth = self.headers.get_all("Authorization", [])
        if len(auth) != 1 or not auth[0].isascii() or not compare_digest(auth[0], "Bearer " + self.server.key):
            raise ApiError(401, "A valid service key is required")

    def do_GET(self):
        self._execute()

    def do_POST(self):
        self._execute()

    def _execute(self):
        try:
            self._authorize()
            target = urlsplit(self.path)
            if target.query or target.fragment or target.netloc or target.scheme:
                raise ApiError(400, "Use a service path without query parameters")
            app = self.server.app
            route = (self.command, target.path)
            if route == ("GET", "/v1/status"):
                return self._json(200, app.status())
            if route in (("POST", "/v1/ksp/start"), ("POST", "/v1/ksp/stop")):
                return self._json(202, app.lifecycle(start=target.path.endswith("/start")))
            if route == ("POST", "/v1/control"):
                return self._json(200, app.control(self._body()))
            if route == ("GET", "/v1/telemetry/status"):
                return self._json(200, app.recordings.status())
            if route == ("POST", "/v1/telemetry/start"):
                return self._json(202, app.recordings.start())
            if route == ("POST", "/v1/telemetry/stop"):
                return self._json(202, app.recordings.stop())
            if route == ("GET", "/v1/recordings"):
                return self._json(200, {"recordings": app.recordings.list()})
            parts = target.path.split("/")
            if self.command == "GET" and len(parts) == 5 and parts[:3] == ["", "v1", "recordings"]:
                return self._download(parts[3], parts[4])
            raise ApiError(404, "Unknown route")
        except ApiError as error:
            payload = {"error": str(error)}
            if error.receipt is not None:
                payload["receipt"] = error.receipt
            self._json(error.status, payload)
        except LifecycleError as error:
            self._json(409, {"error": str(error)})
        except (ConnectionError, TimeoutError):
            pass
        except OSError:
            self._json(503, {"error": "Local KSP or recording I/O is unavailable"})

    def _download(self, ident, name):
        try:
            path, mime = self.server.app.recordings.download(ident, name)
            stream = path.open("rb")
        except FileNotFoundError:
            raise ApiError(404, "Recording or file is unavailable") from None
        with stream:
            self._headers(200, mime, os.fstat(stream.fileno()).st_size)
            self.send_header("Content-Disposition", f'attachment; filename="{ident}-{name}"')
            self.end_headers()
            copyfileobj(stream, self.wfile)


def initialize(config_file, listen_ip, port, game_root):
    key_file = config_file.with_suffix(".key")
    if config_file.exists() or key_file.exists():
        raise ValueError("Configuration or key already exists")
    config_file.parent.mkdir(parents=True, exist_ok=True)
    if os.name == "nt":
        create_windows_key(key_file)
    else:
        with open(key_file, "x", encoding="ascii", opener=private_file) as stream:
            stream.write(secrets.token_urlsafe(32) + "\n")
    with config_file.open("x", encoding="utf-8") as stream:
        json.dump({"listenIp": listen_ip, "port": port, "gameRoot": str(game_root)}, stream,
                  ensure_ascii=False, indent=2)
        stream.write("\n")


def private_file(path, flags):
    return os.open(path, flags, 0o600)


def create_windows_key(path):
    try:
        powershell("""
$ErrorActionPreference = 'Stop'
$security = [Security.AccessControl.FileSecurity]::new()
$security.SetAccessRuleProtection($true, $false)
$userSid = [Security.Principal.WindowsIdentity]::GetCurrent().User
foreach ($sid in @($userSid.Value, 'S-1-5-18', 'S-1-5-32-544')) {
    $identity = [Security.Principal.SecurityIdentifier]::new($sid)
    $rule = [Security.AccessControl.FileSystemAccessRule]::new($identity, 'FullControl', 'Allow')
    $security.AddAccessRule($rule)
}
$entropy = [byte[]]::new(32)
$random = [Security.Cryptography.RandomNumberGenerator]::Create()
try { $random.GetBytes($entropy) } finally { $random.Dispose() }
$token = [Convert]::ToBase64String($entropy).TrimEnd('=').Replace('+','-').Replace('/','_')
$bytes = [Text.Encoding]::ASCII.GetBytes($token + [char]10)
$stream = [IO.FileStream]::new($env:KSP_SERVICE_KEY_PATH, 'CreateNew', 'WriteData', 'None', 4096, 'None', $security)
try {
    $stream.Write($bytes, 0, $bytes.Length)
} finally {
    $stream.Dispose()
}
'true'
""", KSP_SERVICE_KEY_PATH=str(path))
    except LifecycleError as error:
        raise OSError("Could not create the Windows service key with restricted permissions") from error


def application(game_root):
    component = Component(game_root)
    recordings = Recordings(game_root / "BuildArtifacts/KSPTelemetryRecorder",
                            game_root / "Logs/ArmorControl/Recovery",
                            component.read, capture, attach_final_samples, export)
    return Application(KspProcess(game_root), recordings, component.call)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--config", type=Path, default=DEFAULT_CONFIG)
    parser.add_argument("--game-root", type=Path)
    commands = parser.add_subparsers(dest="mode", required=True)
    create = commands.add_parser("init")
    create.add_argument("--listen-ip", type=IPv4Address, default=DEFAULT_LISTEN_IP)
    create.add_argument("--port", type=int, default=DEFAULT_PORT)
    commands.add_parser("serve")
    args = parser.parse_args()
    config_file = args.config.expanduser().resolve()
    if args.mode == "init":
        if not 1 <= args.port <= 65535:
            parser.error("Use a port between 1 and 65535")
        try:
            root = find_game_root(args.game_root)
        except ValueError as error:
            parser.error(str(error))
        initialize(config_file, str(args.listen_ip), args.port, root)
        print(f"Created {config_file} and {config_file.with_suffix('.key')}")
        return
    data = json.loads(config_file.read_text(encoding="utf-8-sig"))
    if not isinstance(data, dict) or "port" not in data or data.keys() - {"port", "listenIp", "gameRoot"}:
        parser.error("Configuration requires port and accepts listenIp and gameRoot")
    try:
        listen_ip = str(IPv4Address(str(data.get("listenIp", DEFAULT_LISTEN_IP))))
    except ValueError:
        parser.error("listenIp must be an IPv4 address")
    port = data["port"]
    key = config_file.with_suffix(".key").read_text(encoding="ascii").strip()
    if type(port) is not int or not 1 <= port <= 65535 or not re.fullmatch(r"[A-Za-z0-9_-]{32,128}", key):
        parser.error("Invalid port or service key")
    if "gameRoot" in data and not isinstance(data["gameRoot"], str):
        parser.error("gameRoot must be a path")
    try:
        root = find_game_root(args.game_root or data.get("gameRoot"))
    except ValueError as error:
        parser.error(str(error))
    app = application(root)
    with Service(listen_ip, port, key, app) as server:
        print(f"KSP Remote Service listening on http://{listen_ip}:{port}", flush=True)
        try:
            server.serve_forever()
        except KeyboardInterrupt:
            pass
        finally:
            app.recordings.close()


if __name__ == "__main__":
    main()
