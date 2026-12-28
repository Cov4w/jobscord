import hashlib
import hmac
import json
import os
import re
from http.client import HTTPSConnection, HTTPException
from http.server import BaseHTTPRequestHandler, HTTPServer

TOOLS = {"calendar.create", "calendar.update", "calendar.delete", "docs.create", "issues.create"}
# shortcut: in-memory idempotency store, replace with PostgreSQL unique table in WBS 6.5
store = {}


def create_issue(args, token):
    repo = args.get("repository_id")
    if (not isinstance(repo, str) or not re.fullmatch(r"[\w-]+/(?!\.{1,2}$)[\w.-]+", repo, re.ASCII)
            or not isinstance(args.get("title"), str) or not args["title"].strip()
            or not isinstance(args.get("body"), str)):
        return 400, {"error": "INVALID_ARGUMENTS"}

    github = HTTPSConnection("api.github.com", timeout=10)
    try:
        github.request("POST", f"/repos/{repo}/issues",
                       json.dumps({"title": args["title"], "body": args["body"]}),
                       {"Authorization": f"Bearer {token}", "User-Agent": "JobsCord",
                        "Content-Type": "application/json"})
        response = github.getresponse()
        if response.status in (401, 403):
            return 400, {"error": "SCOPE_REQUIRED"}
        if response.status == 201:
            issue_id = json.load(response)["id"]
            if type(issue_id) is int:
                return 200, str(issue_id)
    except (OSError, HTTPException, ValueError, TypeError, KeyError, RecursionError):
        pass
    finally:
        github.close()
    return 503, {"error": "UNKNOWN_RESULT"}


def execute(data, token):
    if (not isinstance(data, dict)
            or not all(isinstance(data.get(k), str) and data[k].strip()
                       for k in ("idempotency_key", "card_id", "tool_name", "oauth_scope_ref"))
            or type(data.get("expected_version")) is not int or data["expected_version"] <= 0
            or not isinstance(data.get("arguments"), dict)):
        return 400, {"error": "INVALID_REQUEST"}
    tool = data["tool_name"]
    if tool not in TOOLS:
        return 400, {"error": "TOOL_NOT_ALLOWED"}

    key = data["idempotency_key"]
    digest = hashlib.sha256(json.dumps(data, sort_keys=True, allow_nan=False).encode()).hexdigest()
    if key in store:
        previous, result = store[key]
        if previous != digest:
            return 409, {"error": "KEY_CONFLICT"}
        return result

    mode = os.getenv("MCP_EXECUTION_MODE", "mock")
    if mode == "mock":
        result_id = f"mock-{tool.replace('.', '-')}-{digest[:16]}"
    elif mode == "live" and tool == "issues.create":
        if not token or not token.strip():
            return 400, {"error": "SCOPE_REQUIRED"}
        status, result_id = create_issue(data["arguments"], token)
        if status != 200:
            # Do not repeat a POST whose outcome is unknown.
            if status == 503:
                store[key] = digest, (status, result_id)
            return status, result_id
    else:
        return 503, {"error": "TOOL_UNAVAILABLE"}

    result = 200, {"event_id": key, "card_id": data["card_id"],
                   "status": "executed", "result_id": result_id}
    store[key] = digest, result
    return result


class Handler(BaseHTTPRequestHandler):
    def log_message(self, *args):
        pass

    def reply(self, status, body):
        payload = json.dumps(body).encode()
        self.send_response(status)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(payload)))
        self.end_headers()
        self.wfile.write(payload)

    def do_GET(self):
        if self.path == "/health":
            return self.reply(200, {"status": "ok", "service": "mcp_server"})
        self.reply(404, {"error": "NOT_FOUND"})

    def do_POST(self):
        if self.path != "/mcp/execute":
            return self.reply(404, {"error": "NOT_FOUND"})
        secret = os.getenv("MCP_INTERNAL_SECRET", "")
        supplied = self.headers.get("X-Internal-Secret", "")
        if not secret.strip() or not hmac.compare_digest(secret.encode(), supplied.encode()):
            return self.reply(401, {"error": "UNAUTHORIZED"})
        try:
            size = int(self.headers.get("Content-Length", "0"))
            if not 0 < size <= 1048576:
                raise ValueError
            data = json.loads(self.rfile.read(size))
            result = execute(data, self.headers.get("X-OAuth-Access-Token"))
        except (ValueError, RecursionError):
            return self.reply(400, {"error": "INVALID_REQUEST"})
        self.reply(*result)


if __name__ == "__main__":
    # A single handler serializes lookup, provider call and cache write.
    HTTPServer(("", 8090), Handler).serve_forever()
