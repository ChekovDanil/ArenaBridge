import http.client
import json
import queue
import subprocess
import sys
import tempfile
import threading
import time
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
from urllib.parse import urlsplit


def mcp(port, *, token=None, method="ping", params=None):
    headers = {"Content-Type": "application/json", "Accept": "application/json"}
    if token:
        headers["Authorization"] = f"Bearer {token}"
    content = json.dumps({"jsonrpc": "2.0", "id": 1, "method": method, "params": params or {}})
    connection = http.client.HTTPConnection("127.0.0.1", port, timeout=5)
    try:
        connection.request("POST", "/mcp", body=content, headers=headers)
        response = connection.getresponse()
        return response.status, response.read()
    finally:
        connection.close()


def call_tool(port, token, name, arguments, *, expect_error=False):
    status, body = mcp(port, token=token, method="tools/call",
                       params={"name": name, "arguments": arguments})
    assert status == 200
    result = json.loads(body)["result"]
    assert bool(result.get("isError")) is expect_error, f"Unexpected result status for {name}"
    return result["content"][0]["text"]


def check_project_tasks(port, token, workspace, worker, lines):
    source = workspace / "math_fixture.py"
    source.write_text("def add(a, b):\n    return a - b\n", encoding="utf-8")
    tests = workspace / "tests"
    tests.mkdir()
    (tests / "test_math_fixture.py").write_text(
        "import unittest\nfrom math_fixture import add\n\n"
        "class MathTest(unittest.TestCase):\n"
        "    def test_add(self):\n        self.assertEqual(add(2, 3), 5)\n", encoding="utf-8")
    subprocess.run(["git", "init", "-q", str(workspace)], check=True)
    subprocess.run(["git", "-C", str(workspace), "add", "math_fixture.py"], check=True)
    status = json.loads(call_tool(port, token, "pc_git", {"operation": "status"}))
    assert status["exit_code"] == 0 and "math_fixture.py" in status["output"]
    search = call_tool(port, token, "pc_search_code", {"query": "return a - b"})
    assert "math_fixture.py" in search
    edits = {"edits": [{"path": "math_fixture.py", "old": "return a - b", "new": "return a + b"}]}
    preview = json.loads(call_tool(port, token, "pc_patch_preview", edits))
    assert "return a + b" in preview["files"][0]["diff"]
    assert "return a - b" in source.read_text(encoding="utf-8")
    call_tool(port, token, "pc_patch_apply", {"patch_id": preview["patch_id"]})
    diff = json.loads(call_tool(port, token, "pc_git", {"operation": "diff", "file": "math_fixture.py"}))
    assert diff["exit_code"] == 0 and "return a + b" in diff["output"]
    checks = json.loads(call_tool(port, token, "pc_project_checks", {}))["checks"]
    assert any(item["id"] == "python_unittest" and item["available"] for item in checks)
    with ThreadPoolExecutor(max_workers=1) as clients:
        for allowed in (False, True):
            task = clients.submit(call_tool, port, token, "pc_run_check",
                                  {"check_id": "python_unittest"}, expect_error=not allowed)
            deadline = time.monotonic() + 3
            while True:
                event = json.loads(lines.get(timeout=max(0.01, deadline - time.monotonic())))
                if event["event"] == "approval":
                    break
                assert time.monotonic() < deadline, "No approval request"
            worker.stdin.write(json.dumps({"action": "approval", "id": event["id"], "allow": allowed}) + "\n")
            worker.stdin.flush()
            result = task.result(timeout=6)
            if allowed:
                job = json.loads(result)["job_id"]
    for _ in range(60):
        state = json.loads(call_tool(port, token, "pc_job_status", {"job_id": job}))
        if state["state"] != "running":
            assert state["state"] == "complete", state
            return
        time.sleep(0.1)
    raise AssertionError("Project check did not finish")


def collect_output(stream, lines):
    for line in stream:
        lines.put(line)


def check_worker(resources, *, allow_changes=True):
    with tempfile.TemporaryDirectory(prefix="arena-macos-smoke-") as directory:
        workspace = Path(directory) / "Test project"
        workspace.mkdir()
        (workspace / "fixture.txt").write_text("Arena Bridge smoke\n", encoding="utf-8")
        config = {"mode": "pc", "pc_scope": "workspace", "path": str(workspace),
                  "renders": str(Path(directory) / "renders"), "local": True,
                  "allow_write": allow_changes, "allow_execution": allow_changes}
        with subprocess.Popen(
            [sys.executable, "-E", "-s", "-u", str(resources / "bridge.py")],
            stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE,
            text=True, encoding="utf-8",
        ) as worker:
            lines = queue.Queue()
            threading.Thread(target=collect_output, args=(worker.stdout, lines), daemon=True).start()
            try:
                worker.stdin.write(json.dumps(config) + "\n")
                worker.stdin.flush()
                event = json.loads(lines.get(timeout=15))
                assert event["event"] == "connection", "Worker did not start"
                url = urlsplit(event["url"])
                assert url.scheme == "http" and url.hostname == "127.0.0.1" and url.path == "/mcp"
                token = event["token"]
                assert mcp(url.port)[0] == 401
                assert mcp(url.port, token="invalid")[0] == 401
                status, body = mcp(url.port, token=token, method="initialize")
                assert status == 200 and json.loads(body)["result"]["serverInfo"]["name"] == "Arena Bridge"
                status, body = mcp(url.port, token=token, method="tools/list")
                assert status == 200
                tools = {item["name"] for item in json.loads(body)["result"]["tools"]}
                assert {"pc_list_workspace", "pc_search_code"}.issubset(tools)
                assert "pc_list_drives" not in tools
                assert "fixture.txt" in call_tool(url.port, token, "pc_list_workspace", {})
                text = json.loads(call_tool(url.port, token, "pc_read_file", {"path": "fixture.txt"}))
                assert text["data"] == "Arena Bridge smoke\n"
                if not allow_changes:
                    assert not {"pc_create_folder", "pc_write_file", "pc_patch_apply", "pc_run_check"} & tools
                    call_tool(url.port, token, "pc_create_folder", {"path": "Generated"}, expect_error=True)
                    assert not (workspace / "Generated").exists()
                    worker.stdin.close()
                    assert worker.wait(timeout=10) == 0
                    return token
                call_tool(url.port, token, "pc_create_folder", {"path": "Generated"})
                path = "Generated/result.txt"
                call_tool(url.port, token, "pc_write_file", {"path": path, "data": "Привет из macOS"})
                assert (workspace / path).read_text(encoding="utf-8") == "Привет из macOS"
                call_tool(url.port, token, "pc_write_file", {"path": path, "data": "no replace"}, expect_error=True)
                assert (workspace / path).read_text(encoding="utf-8") == "Привет из macOS"
                binary = "Generated/result.bin"
                call_tool(url.port, token, "pc_write_file", {"path": binary, "data": "/wAB", "encoding": "base64"})
                assert (workspace / binary).read_bytes() == bytes([255, 0, 1])
                (Path(directory) / "outside.txt").write_text("outside fixture", encoding="utf-8")
                (workspace / "outside-link").symlink_to(Path(directory) / "outside.txt")
                call_tool(url.port, token, "pc_read_file", {"path": "outside-link"}, expect_error=True)
                check_project_tasks(url.port, token, workspace, worker, lines)
                worker.stdin.close()
                assert worker.wait(timeout=10) == 0
                return token
            except Exception:
                if worker.poll() is None:
                    worker.kill()
                    worker.wait(timeout=5)
                print(worker.stderr.read(), file=sys.stderr, end="")
                raise
            finally:
                if worker.poll() is None:
                    worker.kill()
                    worker.wait(timeout=5)


if __name__ == "__main__":
    resources = Path(sys.argv[1]).resolve(strict=True)
    assert check_worker(resources) != check_worker(resources, allow_changes=False), "A restart reused the session token"
    print("PASS macOS worker: scoped files, Git, code search, preview and apply, approval, unittest, read-only session and token rotation")
