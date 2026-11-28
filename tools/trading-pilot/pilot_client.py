"""Standard-library HTTP sessions and disposable participant identities for the trading pilot."""

import base64
import hashlib
import ipaddress
import json
import os
import re
import secrets
import stat
import tempfile
from http.client import HTTPException
from http.cookiejar import CookieJar
from pathlib import Path
from urllib.error import HTTPError, URLError
from urllib.parse import urlsplit
from urllib.request import (
    HTTPCookieProcessor, HTTPRedirectHandler, ProxyHandler, Request, build_opener,
)


class ApiError(Exception):
    def __init__(self, status: int, code: str):
        self.status = status
        self.code = code
        super().__init__(f"{status} {code}")


def _origin(base_url: str) -> str:
    parts = urlsplit(base_url)
    host = parts.hostname
    if (not host or parts.scheme not in ("http", "https") or parts.username is not None
            or parts.password is not None or parts.path not in ("", "/") or parts.query
            or parts.fragment or "\\" in base_url or any(c.isspace() for c in base_url)):
        raise ValueError("The API URL must be a plain HTTP(S) origin")
    try:
        loopback = ipaddress.ip_address(host).is_loopback
    except ValueError:
        loopback = host == "localhost"
    if parts.scheme == "http" and not loopback:
        raise ValueError("Remote API origins require HTTPS")
    port = parts.port
    authority = f"[{host}]" if ":" in host else host
    if port is not None and port != (443 if parts.scheme == "https" else 80):
        authority += f":{port}"
    return f"{parts.scheme}://{authority}"


class _NoRedirects(HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, msg, headers, newurl):
        return None


class PilotClient:
    def __init__(self, base_url: str):
        self.base_url = _origin(base_url)
        self.handle = None
        self.wallet_id = None
        self._token = None
        self._opener = build_opener(ProxyHandler({}), HTTPCookieProcessor(CookieJar()), _NoRedirects())

    def get(self, path: str):
        return self._request("GET", path)

    def post(self, path: str, body, *, permitted=None):
        return self._request("POST", path, body, permitted=permitted)

    def delete(self, path: str):
        return self._request("DELETE", path)

    def _request(self, method: str, path: str, body=None, permitted=None):
        if (not path.startswith("/") or path.startswith("//") or "\\" in path or "#" in path
                or any(ord(c) < 32 for c in path)):
            raise ValueError("Expected an absolute path on the configured API origin")
        data = None if body is None else json.dumps(body, allow_nan=False).encode("utf-8")
        headers = {"Accept": "application/json", "User-Agent": "Premarex-Trading-Pilot/1.0 (+https://premarex.com)"}
        if data is not None:
            headers["Content-Type"] = "application/json"
        if method != "GET":
            if self._token is None:
                csrf = self.get("/api/auth/csrf")
                if not isinstance(csrf, dict) or not isinstance(csrf.get("token"), str) or not csrf["token"]:
                    raise ApiError(200, "invalid_csrf_response")
                self._token = csrf["token"]
            headers["X-CSRF-TOKEN"] = self._token
        request = Request(self.base_url + path, data, headers, method=method)
        if permitted is not None and not permitted():
            raise ApiError(0, "pilot_window_closed")
        try:
            with self._opener.open(request, timeout=15) as response:
                status = response.status
                raw = response.read()
        except HTTPError as exc:
            with exc:
                status = exc.code
                if status in (400, 401, 403):
                    self._token = None
                code = f"http_{status}"
                if 300 <= status < 400:
                    code = "redirect_rejected"
                else:
                    try:
                        problem = json.loads(exc.read(8192))
                        reported = problem.get("error") if isinstance(problem, dict) else None
                        if isinstance(problem, dict) and problem.get("title") == "Command rejected":
                            code = "command_rejected"
                            reported = problem.get("detail")
                        if isinstance(reported, str) and re.fullmatch(r"[a-z][a-z0-9_]{0,95}", reported):
                            code = reported
                    except (ValueError, OSError, HTTPException, UnicodeError):
                        pass
                raise ApiError(status, code) from None
        except (URLError, OSError, HTTPException):
            raise ApiError(0, "transport_error") from None
        if method == "POST" and path in ("/api/auth/login", "/api/auth/register", "/api/auth/logout"):
            self._token = None
        try:
            return json.loads(raw) if raw else None
        except (ValueError, UnicodeError):
            raise ApiError(status, "invalid_json_response") from None


def _windows_dpapi(data: bytes, encrypt: bool) -> bytes:
    """Protect the seed using the Windows account of the process, even on inherited ACLs."""
    import ctypes
    from ctypes import wintypes

    class Blob(ctypes.Structure):
        _fields_ = [("size", wintypes.DWORD), ("data", ctypes.c_void_p)]

    buffer = ctypes.create_string_buffer(data)
    incoming = Blob(len(data), ctypes.cast(buffer, ctypes.c_void_p))
    outgoing = Blob()
    crypt = ctypes.windll.crypt32
    function = crypt.CryptProtectData if encrypt else crypt.CryptUnprotectData
    if not function(ctypes.byref(incoming), None, None, None, None, 1, ctypes.byref(outgoing)):
        raise OSError("Cannot access the pilot credential using Windows user protection")
    try:
        return ctypes.string_at(outgoing.data, outgoing.size)
    finally:
        ctypes.windll.kernel32.LocalFree(ctypes.c_void_p(outgoing.data))


def _load_seed(path: Path) -> bytes:
    flags = os.O_RDONLY | getattr(os, "O_NOFOLLOW", 0) | getattr(os, "O_BINARY", 0)
    with os.fdopen(os.open(path, flags), "rb") as source:
        info = os.fstat(source.fileno())
        if (not stat.S_ISREG(info.st_mode) or
                (os.name != "nt" and (info.st_uid != os.getuid() or info.st_mode & 0o077))):
            raise ValueError("Pilot credentials must be private regular files owned by the current user")
        data = source.read(8192)
    seed = _windows_dpapi(data, False) if os.name == "nt" else data
    if len(seed) != 32:
        raise ValueError("Invalid pilot credential file")
    return seed


def _seed(path: Path):
    try:
        return _load_seed(path), False
    except FileNotFoundError:
        pass
    seed = secrets.token_bytes(32)
    data = _windows_dpapi(seed, True) if os.name == "nt" else seed
    fd, temporary = tempfile.mkstemp(dir=path.parent, suffix=".key")
    try:
        with os.fdopen(fd, "wb") as stream:
            stream.write(data)
            stream.flush()
            os.fsync(stream.fileno())
        # Install a complete file without ever replacing a concurrently created identity.
        try:
            if os.name == "nt":
                os.rename(temporary, path)  # Windows rename refuses an existing destination.
            else:
                os.link(temporary, path)
        except FileExistsError:
            return _load_seed(path), False
        if os.name != "nt":
            directory = os.open(path.parent, os.O_RDONLY)
            try:
                os.fsync(directory)
            finally:
                os.close(directory)
        return seed, True
    finally:
        Path(temporary).unlink(missing_ok=True)


def _sign_in(client, registration, new, may_register):
    login = {key: registration[key] for key in ("email", "password")}
    if not new:
        try:
            return client.post("/api/auth/login", login)
        except ApiError as error:
            if error.status != 401 or not may_register():
                raise
    if not may_register():
        raise ApiError(0, "pilot_registration_closed")
    try:
        return client.post("/api/auth/register", registration, permitted=may_register)
    except ApiError as error:
        if (error.status != 0 and not (error.status == 409 and
                error.code in ("account_exists_join_required", "email_already_registered"))):
            raise
    # Registration may have committed before the connection failed. Recover exactly that identity.
    return client.post("/api/auth/login", login)


def connect_bots(base_url: str, secret_dir, count: int = 3, *, may_register=lambda: True) -> list[PilotClient]:
    origin = _origin(base_url)
    if count < 1:
        raise ValueError("Expected at least one pilot participant")
    directory = Path(secret_dir) / "secrets"
    directory.mkdir(mode=0o700, parents=True, exist_ok=True)
    info = directory.lstat()
    if (not stat.S_ISDIR(info.st_mode) or
            (os.name != "nt" and (info.st_uid != os.getuid() or info.st_mode & 0o077))):
        raise ValueError("Pilot credential directory must be private and owned by the current user")
    target = hashlib.sha256(origin.encode()).hexdigest()
    clients = []
    for index in range(count):
        path = directory / f"{target}-{index}.key"
        if may_register():
            seed, new = _seed(path)
        else:
            try:
                seed, new = _load_seed(path), False
            except FileNotFoundError:
                raise ApiError(0, "pilot_identity_missing") from None
        public_id = hashlib.sha256(seed).hexdigest()[:16]
        handle = f"testbot_{public_id}"
        registration = {
            "email": f"{handle}@pilot.invalid",
            "handle": handle,
            "displayName": f"TEST · Trading pilot {index + 1}",
            "password": base64.urlsafe_b64encode(seed).decode("ascii") + "aA1!",
        }
        client = PilotClient(origin)
        identity = _sign_in(client, registration, new, may_register)
        if (not isinstance(identity, dict) or identity.get("handle") != handle
                or not isinstance(identity.get("email"), str) or identity["email"].lower() != registration["email"]
                or not identity.get("walletId")):
            raise ApiError(200, "unexpected_pilot_identity")
        client.handle = handle
        client.wallet_id = identity["walletId"]
        clients.append(client)
    return clients
