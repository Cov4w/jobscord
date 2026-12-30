import json
import os
import threading
import unittest
from http.client import HTTPConnection
from unittest.mock import patch

import server


class McpTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.http = server.HTTPServer(("localhost", 0), server.Handler)
        threading.Thread(target=cls.http.serve_forever, daemon=True).start()

    @classmethod
    def tearDownClass(cls):
        cls.http.shutdown()
        cls.http.server_close()

    def setUp(self):
        server.store.clear()
        self.enterContext(patch.dict(os.environ, MCP_INTERNAL_SECRET="dev-secret",
                                     MCP_EXECUTION_MODE="mock"))
        self.headers = {"X-Internal-Secret": "dev-secret", "X-OAuth-Access-Token": "dev-token"}
        self.data = dict(idempotency_key="key", card_id="card", expected_version=1,
                         tool_name="issues.create", oauth_scope_ref="scope",
                         arguments=dict(repository_id="owner/repo", title="test", body="body"))

    def call(self, health=False):
        conn = HTTPConnection("localhost", self.http.server_port, timeout=3)
        self.addCleanup(conn.close)
        if health:
            conn.request("GET", "/health")
        else:
            conn.request("POST", "/mcp/execute", json.dumps(self.data), self.headers)
        response = conn.getresponse()
        body = response.read()
        self.assertNotIn(b"dev-token", body)
        return response.status, json.loads(body)

    def test_health(self):
        self.assertEqual(self.call(True), (200, {"status": "ok", "service": "mcp_server"}))

    def test_secret(self):
        self.headers["X-Internal-Secret"] = "wrong"
        self.assertEqual(self.call()[0], 401)
        del os.environ["MCP_INTERNAL_SECRET"]
        del self.headers["X-Internal-Secret"]
        self.assertEqual(self.call()[0], 401)

    def test_validation(self):
        for field in list(self.data):
            value = self.data.pop(field)
            self.assertEqual(self.call()[0], 400)
            self.data[field] = value
        for version in (False, True, 0, -1, 1.5, "1"):
            self.data["expected_version"] = version
            self.assertEqual(self.call()[0], 400)
        self.data.update(expected_version=1, arguments=[])
        self.assertEqual(self.call()[0], 400)

    def test_denied(self):
        for tool in ("github.update_issue", "docs.create"):
            self.data["tool_name"] = tool
            self.assertEqual(self.call(), (400, {"error": "TOOL_NOT_ALLOWED"}))

    def test_mock(self):
        for tool in ("calendar.create", "calendar.update", "calendar.delete", "issues.create"):
            self.data.update(tool_name=tool, idempotency_key=tool)
            status, body = self.call()
            self.assertEqual(status, 200)
            self.assertTrue(body["result_id"].startswith("mock-" + tool.replace(".", "-")))
            self.assertEqual(self.call(), (status, body))
            self.data["expected_version"] += 1
            self.assertEqual(self.call(), (409, {"error": "KEY_CONFLICT"}))

    @patch("server.HTTPSConnection")
    def test_live(self, github):
        os.environ["MCP_EXECUTION_MODE"] = "live"
        del self.headers["X-OAuth-Access-Token"]
        self.assertEqual(self.call(), (400, {"error": "SCOPE_REQUIRED"}))
        self.headers["X-OAuth-Access-Token"] = "dev-token"
        response = github.return_value.getresponse.return_value
        response.status = 201
        response.read.return_value = b'{"id":42,"body":"dev-token"}'
        expected = 200, dict(event_id="key", card_id="card", status="executed", result_id="42")
        self.assertEqual(self.call(), expected)
        self.data["arguments"] = dict(reversed(self.data["arguments"].items()))
        self.assertEqual(self.call(), expected)
        github.return_value.request.assert_called_once()
        args = github.return_value.request.call_args.args
        self.assertEqual(args[:2], ("POST", "/repos/owner/repo/issues"))
        self.assertEqual(args[3]["Authorization"], "Bearer dev-token")

    @patch("server.HTTPSConnection")
    def test_unknown_result(self, github):
        os.environ["MCP_EXECUTION_MODE"] = "live"
        github.return_value.getresponse.side_effect = TimeoutError("dev-token")
        for _ in range(2):
            self.assertEqual(self.call(), (503, {"error": "UNKNOWN_RESULT"}))
        github.return_value.request.assert_called_once()
