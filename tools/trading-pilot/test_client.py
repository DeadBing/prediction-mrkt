import json
import tempfile
import threading
import unittest
from concurrent.futures import ThreadPoolExecutor
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path

import pilot_client as pilot


class TestApi(BaseHTTPRequestHandler):
    def log_message(self, *args):
        pass

    def send_json(self, status, body=None, headers=None):
        self.send_response(status)
        for key, value in (headers or {}).items():
            self.send_header(key, value)
        self.end_headers()
        if body is not None:
            self.wfile.write(json.dumps(body).encode())

    def identity(self):
        cookie = self.headers.get("Cookie", "")
        return cookie.removeprefix("pilot=") if cookie.startswith("pilot=") else "anon"

    def do_GET(self):
        self.server.requests.append(("GET", self.path))
        if self.headers.get("User-Agent") != "Premarex-Trading-Pilot/1.0 (+https://premarex.com)":
            return self.send_json(403)
        if self.path == "/api/auth/csrf":
            self.send_json(200, {"token": self.identity() + "-csrf"})
        elif self.path == "/api/redirect":
            self.send_json(302, headers={"Location": self.server.redirect})
        else:
            self.send_json(200, self.identity())

    def do_POST(self):
        self.server.requests.append(("POST", self.path))
        payload = json.loads(self.rfile.read(int(self.headers["Content-Length"])))
        if self.headers.get("X-CSRF-TOKEN") != self.identity() + "-csrf":
            return self.send_json(400, {"error": "csrf_failed"})
        if self.server.limited:
            return self.send_json(429, {"error": "secret-token: SENSITIVE"})
        if self.path == "/api/auth/register":
            if payload["email"] in self.server.users:
                return self.send_json(409, {"error": "account_exists_join_required"})
            self.server.users[payload["email"]] = payload
            if self.server.drop_registration:
                self.server.drop_registration = False
                self.close_connection = True
                return
        elif self.path != "/api/auth/login":
            return self.send_json(200, self.identity())
        entry = self.server.users.get(payload["email"])
        if not entry or entry["password"] != payload["password"]:
            return self.send_json(401)
        identity = {k: entry[k] for k in ("email", "handle")}
        identity["email"] = identity["email"].upper()
        identity["walletId"] = "wallet-" + entry["handle"]
        self.send_json(200, identity, {"Set-Cookie": f"pilot={entry['handle']}; Path=/; HttpOnly"})

    def do_DELETE(self):
        self.send_json(204 if self.headers.get("X-CSRF-TOKEN") == self.identity() + "-csrf" else 400)


class PilotClientTests(unittest.TestCase):
    def setUp(self):
        self.directory = tempfile.TemporaryDirectory()
        self.addCleanup(self.directory.cleanup)
        self.server = self.serve()
        self.url = f"http://127.0.0.1:{self.server.server_port}"

    def serve(self):
        server = ThreadingHTTPServer(("127.0.0.1", 0), TestApi)
        server.requests = []
        server.users = {}
        server.limited = False
        server.drop_registration = False
        thread = threading.Thread(target=server.serve_forever, kwargs={"poll_interval": 0.01}, daemon=True)
        thread.start()
        self.addCleanup(server.server_close)
        self.addCleanup(thread.join, 3)
        self.addCleanup(server.shutdown)
        return server

    def test_participant_sessions_csrf_and_restart(self):
        bots = pilot.connect_bots(self.url, self.directory.name, 3)
        self.assertEqual(len({bot.handle for bot in bots}), 3)
        for bot in bots:
            self.assertRegex(bot.handle, r"^testbot_[a-f0-9]{16}$")
            self.assertEqual(bot.wallet_id, "wallet-" + bot.handle)
            self.assertEqual(bot.post("/api/orders", {}), bot.handle)
            self.assertIsNone(bot.delete("/api/orders/example"))
        retry = pilot.connect_bots(self.url + "/", self.directory.name, 3)
        self.assertEqual([b.handle for b in retry], [b.handle for b in bots])
        self.assertEqual(self.server.requests.count(("POST", "/api/auth/register")), 3)
        self.assertEqual(self.server.requests.count(("POST", "/api/auth/login")), 3)

    def test_other_origin_has_distinct_accounts_and_rejects_redirects(self):
        second = self.serve()
        origin = f"http://127.0.0.1:{second.server_port}"
        self.server.redirect = origin + "/api/other"
        first = pilot.connect_bots(self.url, self.directory.name, 1)[0]
        with self.assertRaises(pilot.ApiError) as failure:
            first.get("/api/redirect")
        self.assertEqual(failure.exception.code, "redirect_rejected")
        self.assertEqual(second.requests, [])
        other = pilot.connect_bots(origin, self.directory.name, 1)[0]
        self.assertNotEqual(first.handle, other.handle)

    def test_registration_lost_response_recovers_same_account(self):
        self.server.drop_registration = True
        bot = pilot.connect_bots(self.url, self.directory.name, 1)[0]
        self.assertEqual(bot.get("/api/me"), bot.handle)
        self.assertEqual(self.server.requests.count(("POST", "/api/auth/register")), 1)
        self.assertEqual(self.server.requests.count(("POST", "/api/auth/login")), 1)

    def test_throttle_stops_before_provisioning_another_identity(self):
        self.server.limited = True
        with self.assertRaises(pilot.ApiError) as failure:
            pilot.connect_bots(self.url, self.directory.name, 3)
        self.assertEqual((failure.exception.status, failure.exception.code), (429, "http_429"))
        self.assertNotIn("SENSITIVE", str(failure.exception))
        self.assertEqual(self.server.requests.count(("POST", "/api/auth/register")), 1)
        self.assertEqual(self.server.requests.count(("POST", "/api/auth/login")), 0)
        self.assertEqual(len(list(Path(self.directory.name).rglob("*.key"))), 1)

    def test_external_plaintext_credentials_and_cross_origin_paths_are_refused(self):
        for url in ("http://example.com", "https://name:password@example.com", "https://example.com/api"):
            with self.subTest(url=url), self.assertRaises(ValueError):
                pilot.PilotClient(url)
        client = pilot.PilotClient(self.url)
        for path in ("//example.com/api", "https://example.com/api", "/\\example.com"):
            with self.subTest(path=path), self.assertRaises(ValueError):
                client.post(path, {})
        self.assertEqual(self.server.requests, [])

    def test_competing_first_runs_use_the_same_complete_seed(self):
        path = Path(self.directory.name) / "race.key"
        with ThreadPoolExecutor(max_workers=6) as pool:
            results = list(pool.map(lambda _: pilot._seed(path), range(12)))
        self.assertEqual(len({seed for seed, _ in results}), 1)
        self.assertEqual(sum(created for _, created in results), 1)


if __name__ == "__main__":
    unittest.main()
