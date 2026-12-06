"""Exercise the packaged worker using its real process pipes and HTTP entry point."""

import concurrent.futures
import http.client
import io
import importlib.util
import json
from pathlib import Path
import queue
import subprocess
import sys
import threading
import time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from types import SimpleNamespace
from urllib.parse import urlsplit


class Worker:
    def __init__(self, stage, config):
        self.events = queue.Queue()
        self.process = subprocess.Popen([stage / "runtime" / "python.exe", "-I", "-B", stage / "bridge.py"],
                                        stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True, encoding="utf-8")
        threading.Thread(target=self.read, daemon=True).start()
        self.send(config)
        event = self.event("connection")
        self.url = urlsplit(event["url"])
        self.token = event["token"]

    def read(self):
        for line in self.process.stdout:
            self.events.put(json.loads(line))

    def event(self, name, timeout=35):
        while True:
            event = self.events.get(timeout=timeout)
            if event["event"] == "error":
                raise RuntimeError(event["message"])
            if event["event"] == name:
                return event

    def send(self, value):
        self.process.stdin.write(json.dumps(value) + "\n")
        self.process.stdin.flush()

    def post(self, method="ping", params=None, token=True, origin=None, path="/mcp"):
        body = json.dumps({"jsonrpc": "2.0", "id": 11, "method": method, "params": params or {}})
        headers = {"Content-Type": "application/json", "Accept": "application/json, text/event-stream"}
        if token:
            headers["Authorization"] = "Bearer " + (self.token if token is True else token)
        if origin:
            headers["Origin"] = origin
        conn = http.client.HTTPConnection(self.url.hostname, self.url.port, timeout=30)
        try:
            conn.request("POST", path, body=body, headers=headers)
            result = conn.getresponse()
            response = result.read()
            return result.status, json.loads(response) if response else None
        finally:
            conn.close()

    def call(self, tool, **args):
        status, response = self.post("tools/call", {"name": tool, "arguments": args})
        assert status == 200 and "result" in response, response
        return response["result"]

    def approve(self, event, allow):
        self.send({"action": "approval", "id": event["id"], "allow": allow})

    def close(self):
        if self.process.poll() is None:
            self.send({"action": "stop"})
            self.process.wait(timeout=8)


def wait_for_session_tools(worker, expected, *, enabled):
    deadline = time.monotonic() + 4
    while time.monotonic() < deadline:
        _, response = worker.post("tools/list")
        tools = {item["name"] for item in response["result"]["tools"]}
        if (expected <= tools if enabled else not expected & tools):
            return
        time.sleep(0.05)
    raise AssertionError(f"Browser tools did not update: {tools}")


def pc(stage, workspace):
    folder_name = "Survival RPG Anim Set"
    selected = workspace / folder_name
    (selected / folder_name).mkdir(parents=True)
    config = {"mode": "pc", "path": str(selected), "local": True}
    worker = Worker(stage, config)
    previous_token = worker.token
    try:
        assert worker.post(token=False)[0] == 401
        assert worker.post(token="invalid")[0] == 401
        assert worker.post("tools/call", {"name": "pc_write_file", "arguments": {
            "path": "unauthorized.txt", "data": "test"
        }}, token=False)[0] == 401
        assert not (selected / "unauthorized.txt").exists()
        assert worker.post(origin="https://other.invalid")[0] == 403
        assert worker.post(path="/host")[0] == 404
        assert worker.post()[1]["result"] == {}
        init = worker.post("initialize", {"protocolVersion": "2025-03-26"})[1]
        assert init["result"]["protocolVersion"] == "2025-03-26"
        assert worker.call("playwright_snapshot")["isError"]
        worker.send({"action": "enabled_mcp", "names": ["playwright", "devtools", "context7", "unknown"]})
        wait_for_session_tools(worker, {"playwright_navigate", "devtools_snapshot", "context7_search"}, enabled=True)
        assert worker.call("playwright_navigate", url="file:///C:/Windows")["isError"]
        assert worker.call("playwright_run_code", code="console.log(1)")["isError"]
        with concurrent.futures.ThreadPoolExecutor() as pool:
            opening = pool.submit(worker.call, "playwright_navigate", url="https://example.com/")
            request = worker.event("approval")
            assert "https://example.com" in request["detail"]
            worker.approve(request, False)
            assert opening.result()["isError"]
        worker.send({"action": "enabled_mcp", "names": []})
        wait_for_session_tools(worker, {"playwright_navigate", "devtools_snapshot", "context7_search"}, enabled=False)
        assert worker.token == previous_token and worker.call("context7_search", library="React", query="Hooks")["isError"]
        names = {item["name"] for item in worker.post("tools/list")[1]["result"]["tools"]}
        assert names == {
            "pc_status", "pc_list_workspace", "pc_read_file", "pc_create_folder", "pc_write_file",
            "bridge_get_guidance", "pc_list_apps", "pc_find_projects", "pc_job_start", "pc_job_status", "pc_job_cancel",
            "pc_search_code", "pc_patch_preview", "pc_patch_apply", "pc_git", "pc_project_checks", "pc_run_check"
        }, names
        assert not worker.call("pc_status")["isError"]
        assert worker.call("exec", command="echo hi")["isError"]
        with concurrent.futures.ThreadPoolExecutor(max_workers=1) as pool:
            inventory = pool.submit(worker.call, "pc_list_apps", query="arena bridge")
            request = worker.event("approval")
            assert "программы" in request["title"] and "arena bridge" in request["detail"]
            worker.approve(request, False)
            assert inventory.result(timeout=8)["isError"]

            inventory = pool.submit(worker.call, "pc_list_apps", query="arena bridge")
            worker.approve(worker.event("approval"), True)
            reply = inventory.result(timeout=8)
            assert not reply["isError"], reply
            assert "applications" in json.loads(reply["content"][0]["text"])

        def result(tool_name, **arguments):
            reply = worker.call(tool_name, **arguments)
            assert not reply["isError"], reply
            return json.loads(reply["content"][0]["text"])

        assert result("pc_list_workspace")["entries"] == [folder_name + "/"]
        assert result("pc_list_workspace", path=folder_name)["entries"] == []
        nested = folder_name + "/Assets"
        assert result("pc_create_folder", path=nested)["directory"]
        note = nested + "/readme.txt"
        assert result("pc_write_file", path=note, data="hello world")["bytes_written"] == 11
        first = result("pc_read_file", path=note, length=5)
        assert first["data"] == "hello" and first["next_offset"] == 5
        assert result("pc_read_file", path=note, offset=first["next_offset"])["data"] == " world"
        assert worker.call("pc_write_file", path=note, data="collision")["isError"]
        assert (selected / note).read_text(encoding="utf-8") == "hello world"
        assert result("pc_write_file", path=note, data="Привет", replace=True)["bytes_written"] == 12
        assert (selected / note).read_text(encoding="utf-8") == "Привет"
        asset = nested + "/asset.bin"
        assert result("pc_write_file", path=asset, encoding="base64", data="AP+AAQ==")["bytes_written"] == 4
        binary = result("pc_read_file", path=asset)
        assert binary["encoding"] == "base64" and binary["data"] == "AP+AAQ=="
        assert worker.call("pc_write_file", path=asset, encoding="base64", data="!!", replace=True)["isError"]
        assert (selected / asset).read_bytes() == b"\0\xff\x80\x01"
        assert worker.call("pc_write_file", path=asset, data="x" * 65537, replace=True)["isError"]
        assert result("pc_list_workspace", path=nested)["entries"] == ["asset.bin", "readme.txt"]
        for path in ("..", "../outside.txt", str(workspace), "/Windows", r"\\host\share", "NUL", "file:stream"):
            assert worker.call("pc_list_workspace", path=path)["isError"]
            assert worker.call("pc_read_file", path=path)["isError"]
            assert worker.call("pc_write_file", path=path, data="outside")["isError"]
        assert worker.call("pc_read_file", path=note, offset=-1)["isError"]
        assert worker.call("pc_read_file", path=nested)["isError"]
        assert worker.call("pc_read_file", path="missing.txt")["isError"]
        assert not (workspace / "outside.txt").exists()
        try:
            (selected / "linked").symlink_to(workspace, target_is_directory=True)
        except OSError:
            pass
        else:
            assert worker.call("pc_list_workspace", path="linked")["isError"]
            assert worker.call("pc_write_file", path="linked/escape.txt", data="test")["isError"]
        with concurrent.futures.ThreadPoolExecutor(max_workers=2) as pool:
            writers = [pool.submit(worker.call, "pc_write_file", path="race.txt", data=value)
                       for value in ("first", "second")]
            assert sum(not pending.result()["isError"] for pending in writers) == 1
            assert (selected / "race.txt").read_text(encoding="utf-8") in {"first", "second"}
        many = selected / "Many"
        many.mkdir()
        for index in range(203):
            (many / f"{index:03}.txt").touch()
        first_page = result("pc_list_workspace", path="Many")
        tail = result("pc_list_workspace", path="Many", after=first_page["next_cursor"])
        assert len(first_page["entries"]) == 200 and tail == {
            "entries": ["200.txt", "201.txt", "202.txt"], "truncated": False
        }
        with worker.events.mutex:
            assert all(event["event"] != "approval" for event in worker.events.queue)
    finally:
        worker.close()
    worker = Worker(stage, config)
    try:
        assert worker.token != previous_token and worker.post(token=previous_token)[0] == 401
    finally:
        worker.close()
    print("PC: MCP handshake, scoped workspace without popups, nested and paginated listing, text and binary file operations, token rotation.")


def project_workflow(stage, workspace):
    root = workspace / "Development fixture"
    root.mkdir()
    repo = root / "nested repo"
    repo.mkdir()
    source = repo / "login.py"
    source.write_bytes(b"\xef\xbb\xbfLOGIN = 'original'\r\nenabled = True\r\n")
    config = repo / "config.json"
    config.write_text('{"enabled":true}', encoding="utf-8")
    dependency = repo / "node_modules"
    dependency.mkdir()
    (dependency / "ignored.js").write_text("LOGIN", encoding="utf-8")
    tests = repo / "tests"
    tests.mkdir()
    case = tests / "test_login.py"
    case.write_text("import unittest\nfrom login import LOGIN\n"
                    "class LoginTests(unittest.TestCase):\n"
                    "    def test_login(self):\n"
                    "        self.assertEqual(LOGIN, 'updated')\n", encoding="utf-8")
    git = stage_drive_tool("Git", "cmd", "git.exe")
    if git:
        def git_fixture(*args):
            fixture = subprocess.run([git, "-c", "safe.directory=" + repo.as_posix(), *args], cwd=repo,
                                     stdout=subprocess.DEVNULL, stderr=subprocess.PIPE)
            assert fixture.returncode == 0, fixture.stderr.decode("utf-8", errors="replace")
        git_fixture("init", "--quiet")
        git_fixture("add", "login.py", "config.json")
        git_fixture("-c", "user.name=Arena fixture", "-c", "user.email=fixture@example.invalid",
                    "-c", "commit.gpgsign=false", "commit", "--quiet", "-m", "Development baseline")
    worker = Worker(stage, {"mode": "pc", "path": str(root), "local": True})

    def result(tool, **args):
        response = worker.call(tool, **args)
        assert not response["isError"], response
        return json.loads(response["content"][0]["text"])

    def finish(job, timeout=30):
        deadline = time.monotonic() + timeout
        while time.monotonic() < deadline:
            status = result("pc_job_status", job_id=job["job_id"])
            if status["state"] not in ("running", "cancelling"):
                return status
            time.sleep(0.08)
        raise AssertionError("Project check did not reach a terminal state.")

    def launch(pool, check_id, allow=True, path=None):
        check = pool.submit(worker.call, "pc_run_check", check_id=check_id, path=path or repo.name)
        notice = worker.event("approval")
        assert repo.name in notice["detail"] and "с правами текущего пользователя" in notice["detail"]
        worker.approve(notice, allow)
        response = check.result()
        assert response["isError"] != allow, response
        return json.loads(response["content"][0]["text"])

    try:
        guidance = result("bridge_get_guidance")["instructions"]
        assert all(name in guidance for name in ("pc_search_code", "pc_patch_preview", "pc_run_check"))
        matches = result("pc_search_code", query="login", extension=".py", path=repo.name)
        assert any(item["path"].endswith("login.py") and item["line"] == 1 for item in matches["matches"]), matches
        ignored = result("pc_search_code", query="LOGIN", case_sensitive=True, path=repo.name)
        assert all("node_modules" not in item["path"] for item in ignored["matches"]), ignored
        assert worker.call("pc_search_code", query="LOGIN", path="../")["isError"]
        edits = [{"path": f"{repo.name}/login.py", "old": "'original'", "new": "'updated'"},
                 {"path": f"{repo.name}/config.json", "old": "true", "new": "false"}]
        preview = result("pc_patch_preview", edits=edits)
        assert "'updated'" in preview["files"][0]["diff"]
        assert source.read_bytes().endswith(b"'original'\r\nenabled = True\r\n")
        config.write_text('{"enabled":true,"other":0}', encoding="utf-8")
        assert worker.call("pc_patch_apply", patch_id=preview["patch_id"])["isError"]
        assert b"'original'" in source.read_bytes()
        preview = result("pc_patch_preview", edits=edits)
        assert result("pc_patch_apply", patch_id=preview["patch_id"])["status"] == "applied"
        assert source.read_bytes() == b"\xef\xbb\xbfLOGIN = 'updated'\r\nenabled = True\r\n"
        assert "false" in config.read_text(encoding="utf-8")
        assert worker.call("pc_patch_apply", patch_id=preview["patch_id"])["isError"]
        if git:
            status = result("pc_git", operation="status", path=repo.name)
            assert status["exit_code"] == 0 and "login.py" in status["output"], status
            diff = result("pc_git", operation="diff", path=repo.name, file="login.py")
            assert diff["exit_code"] == 0 and "'updated'" in diff["output"] and "config.json" not in diff["output"], diff
            assert "Development baseline" in result("pc_git", operation="log", path=repo.name)["output"]
            git_fixture("config", "filter.fixture.clean", "echo fixture")
            assert worker.call("pc_git", operation="status", path=repo.name)["isError"]
            git_fixture("config", "--unset", "filter.fixture.clean")
        assert any(check["id"] == "python_unittest" and check["available"]
                   for check in result("pc_project_checks", path=repo.name)["checks"])
        assert worker.call("pc_run_check", check_id="arbitrary", path=repo.name)["isError"]
        with concurrent.futures.ThreadPoolExecutor() as pool:
            launch(pool, "python_unittest", allow=False)
            passed = finish(launch(pool, "python_unittest"))
            assert passed["state"] == "complete" and "Ran 1 test" in passed["output"], passed
            case.write_text("import unittest\nclass Broken(unittest.TestCase):\n"
                            "    def test_failure(self):\n        self.fail('fixture failure')\n", encoding="utf-8")
            failed = finish(launch(pool, "python_unittest"))
            assert failed["state"] == "failed" and "fixture failure" in failed["output"], failed
            case.write_text("import time, unittest\nclass Slow(unittest.TestCase):\n"
                            "    def test_slow(self):\n        time.sleep(60)\n", encoding="utf-8")
            job = launch(pool, "python_unittest")
            result("pc_job_cancel", job_id=job["job_id"])
            assert finish(job)["state"] == "cancelled"
            node = stage_drive_tool("nodejs", "node.exe")
            if node and (node.parent / "node_modules/npm/bin/npm-cli.js").is_file():
                (repo / "package.json").write_text(json.dumps({"scripts": {
                    "test": 'node -e "console.log(42)"',
                    "build": 'node -e "console.log(22)"',
                    "lint": 'node -e "console.log(11)"',
                }}), encoding="utf-8")
                for check_id, value in (("npm_test", "42"), ("npm_build", "22"), ("npm_lint", "11")):
                    check = finish(launch(pool, check_id))
                    assert check["state"] == "complete" and value in check["output"], check
            dotnet = stage_drive_tool("dotnet", "dotnet.exe")
            if dotnet:
                version = subprocess.check_output([dotnet, "--version"], cwd=repo, text=True).strip()
                framework = f"net{int(version.split('.')[0])}.0"
                project = repo / "Fixture.csproj"
                project.write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup>'
                                   f'<TargetFramework>{framework}</TargetFramework>'
                                   '</PropertyGroup></Project>', encoding="utf-8")
                (repo / "Fixture.cs").write_text("public class ArenaFixture {}", encoding="utf-8")
                subprocess.run([dotnet, "restore", str(project), "--source", str(repo), "--nologo"],
                               cwd=repo, capture_output=True, check=True, timeout=30)
                relative = f"{repo.name}/{project.name}"
                available = result("pc_project_checks", path=relative)["checks"]
                assert {check["id"] for check in available if check["available"]} >= {"dotnet_build", "dotnet_test"}, available
                built = finish(launch(pool, "dotnet_build", path=relative))
                assert built["state"] == "complete" and (repo / "bin" / "Debug" / framework / "Fixture.dll").is_file(), built
    finally:
        worker.close()
    print("Development: scoped search, preview, conflicts, Git status/diff/log, Python and npm checks, .NET build, local approval, failures and cancellation.")


def stage_drive_tool(*parts):
    from os import environ
    for key in ("ProgramW6432", "ProgramFiles"):
        if key in environ:
            path = Path(environ[key]).joinpath(*parts)
            if path.is_file():
                return path
    return None


def blender(stage, workspace, executable, scene):
    worker = Worker(stage, {"mode": "blender", "local": True, "path": str(scene), "executable": str(executable),
                            "renders": str(workspace / "renders")})
    try:
        assert worker.call("blender_render_frame", frame=True)["isError"]
        assert worker.call("blender_render_frame", frame=1, script="example")["isError"]
        with concurrent.futures.ThreadPoolExecutor() as pool:
            declined = pool.submit(worker.call, "blender_render_frame", frame=2)
            approval = worker.event("approval")
            assert worker.call("blender_render_frame", frame=3)["isError"]
            worker.approve(approval, False)
            assert declined.result()["isError"]
            pending = pool.submit(worker.call, "blender_render_frame", frame=1)
            worker.approve(worker.event("approval"), True)
            assert not pending.result()["isError"]
        result = worker.event("render", timeout=60)
        assert result["success"] and (Path(result["folder"]) / "frame_000001.png").is_file(), result
        frame_status = json.loads(worker.call("blender_status")["content"][0]["text"])
        assert frame_status["state"] == "complete" and frame_status["frame"] == 1
    finally:
        worker.close()
    print("Blender: concurrent request rejected, another declined, approved frame rendered and completed status confirmed.")


def load_bridge(stage):
    spec = importlib.util.spec_from_file_location("bridge", stage / "bridge.py")
    bridge = importlib.util.module_from_spec(spec)
    sys.path.insert(0, str(stage / "runtime"))
    try:
        spec.loader.exec_module(bridge)
    finally:
        sys.path.pop(0)
    return bridge


def windows_relay(stage, workspace, probe):
    worker = Worker(stage, {"mode": "pc", "path": str(workspace), "local": True})
    seen = []

    class Relay(BaseHTTPRequestHandler):
        def log_message(self, *_):
            pass

        def do_GET(self):
            assert self.headers.get("Authorization") is None
            seen.append("GET")
            if seen == ["GET"]:
                self.send_response(502)
                self.send_header("CF-Ray", "fixture")
                self.send_header("Content-Length", "0")
                self.end_headers()
                return
            self.forward()

        def do_POST(self):
            seen.append("POST")
            self.forward()

        def forward(self):
            names = ("Authorization", "Accept", "Content-Type")
            headers = {name: self.headers[name] for name in names if name in self.headers}
            body = self.rfile.read(int(self.headers["Content-Length"])) if self.command == "POST" else None
            connection = http.client.HTTPConnection(worker.url.hostname, worker.url.port, timeout=4)
            try:
                connection.request(self.command, self.path, body, headers)
                reply = connection.getresponse()
                response = reply.read()
                self.send_response(reply.status)
                for name in ("WWW-Authenticate", "X-Arena-Bridge", "Content-Type", "Content-Length"):
                    if reply.getheader(name) is not None:
                        self.send_header(name, reply.getheader(name))
                self.send_header("CF-Ray", "fixture")
                self.end_headers()
                if response:
                    self.wfile.write(response)
            finally:
                connection.close()

    def check(url, token, retry=False):
        args = [probe, "--probe-worker", url]
        if retry:
            args.append("--retry")
        result = subprocess.run(args, input=(token + "\n").encode("ascii"), capture_output=True, timeout=16)
        return result.returncode, result.stdout.decode("utf-8-sig"), result.stderr.decode("utf-8-sig")

    try:
        direct = check(worker.url.geturl(), worker.token)
        assert direct[0] == 0 and direct[1].strip() == "OK", direct
        with ThreadingHTTPServer(("127.0.0.1", 0), Relay) as server:
            thread = threading.Thread(target=server.serve_forever, daemon=True)
            thread.start()
            try:
                address = f"http://127.0.0.1:{server.server_port}/mcp"
                recovered = check(address, worker.token, retry=True)
                assert recovered[0] == 0 and "HTTP 502" in recovered[1] and recovered[1].rstrip().endswith("OK"), recovered
                assert seen == ["GET", "GET", "POST"], seen
                denied = check(address, "wrong-token")
                assert denied[0] == 1 and "ping" in denied[1] and "HTTP 401" in denied[1], denied
            finally:
                server.shutdown()
                thread.join(timeout=3)
    finally:
        worker.close()
    print("Windows readiness against the packaged worker: loopback, proxy 502 then recovery, authenticated ping, bad token.")


def tunnel_lifecycle(stage):
    from unittest.mock import patch

    bridge = load_bridge(stage)
    config = {"cloudflared": "fixture", "tunnel_config": "fixture.yml"}
    api = 'failed to request quick Tunnel: Post "https://api.trycloudflare.com/tunnel": '
    blocked = api + "connectex: An attempt was made to access a socket in a way forbidden by its access permissions."
    temporary = api + "dial tcp: lookup api.trycloudflare.com: no such host"
    slow = api + "context deadline exceeded (Client.Timeout exceeded while awaiting headers)"
    ready = "| https://arena-fixture.trycloudflare.com |"
    real_popen = subprocess.Popen

    def run(lines, stop_on_ready=False):
        events, processes = [], []
        session = SimpleNamespace(done=threading.Event(), token="fixture-secret", lock=threading.Lock(), client_reported=True)

        def launch(command, **kwargs):
            assert command[-2:] == ["--url", "http://127.0.0.1:99"]
            line = lines[len(processes)]
            script = f"import sys, time; print({line!r}, flush=True); "
            script += "time.sleep(30)" if stop_on_ready and line == ready else "sys.exit(1)"
            process = real_popen([sys.executable, "-I", "-B", "-c", script], **kwargs)
            processes.append(process)
            return process

        def collect(event, **fields):
            events.append((event, fields))
            if event == "connection" and stop_on_ready:
                session.done.set()

        with patch.object(bridge.subprocess, "Popen", launch), patch.object(bridge, "emit", collect):
            bridge.run_tunnel(session, config, "http://127.0.0.1:99")
        assert processes and all(process.poll() is not None for process in processes)
        return events, len(processes)

    events, attempts = run([blocked])
    assert attempts == 1 and [event for event, _ in events] == ["log", "error"]
    assert "заблокировала" in events[-1][1]["message"]
    events, attempts = run([slow, ready], stop_on_ready=True)
    assert attempts == 2 and not any(event == "error" for event, _ in events)
    assert [(fields["url"], fields["localPort"]) for event, fields in events if event == "connection"] == [
        ("https://arena-fixture.trycloudflare.com/mcp", 99)
    ]
    assert all("arena-fixture.trycloudflare.com" not in fields["message"] for event, fields in events if event == "log")
    events, attempts = run([temporary] * 3)
    assert attempts == 3 and events[-1][0] == "error" and "DNS" in events[-1][1]["message"]
    events, attempts = run([ready])
    assert attempts == 1 and [event for event, _ in events] == ["connection", "log", "error"]
    events, attempts = run([ready + "\n2026-12-04T21:23:06Z INF Registered tunnel connection connIndex=0 protocol=http2"])
    assert attempts == 1 and [event for event, _ in events] == ["connection", "log", "tunnel_registered", "log", "error"]
    events, attempts = run(["\n".join((
        ready,
        "INF Registered tunnel connection connIndex=0 protocol=http2",
        "INF Registered tunnel connection connIndex=1 protocol=http2",
        "ERR Connection terminated error=context-canceled connIndex=0",
        "ERR Connection terminated error=context-canceled connIndex=1",
        "INF Registered tunnel connection connIndex=1 protocol=http2",
    ))])
    assert attempts == 1 and [event for event, _ in events if event.startswith("tunnel_")] == [
        "tunnel_registered", "tunnel_disconnected", "tunnel_registered"
    ]
    for line, expected in (
        (api + "429 Too Many Requests", "ограничил частоту"),
        (api + "x509: certificate signed by unknown authority", "сертификата"),
        ("unexpected failure", "код 1"),
    ):
        events, attempts = run([line])
        assert attempts == 1 and expected in events[-1][1]["message"]
    assert "TCP 7844" in bridge.tunnel_failure(["dial tcp 192.0.2.1:7844: i/o timeout"], 1)[0]
    assert "недоступен" in bridge.tunnel_failure([api + "HTTP 503"], 1)[0]
    with patch.object(bridge.subprocess, "Popen", side_effect=FileNotFoundError), patch.object(bridge, "emit") as output:
        bridge.run_tunnel(SimpleNamespace(done=threading.Event()), config, "http://127.0.0.1:99")
        assert output.call_args.args == ("error",) and "Не удалось запустить" in output.call_args.kwargs["message"]
    print("Cloudflare fixture: access denied, DNS retries and recovery, stop and disconnect, 429/503, certificate, edge and missing executable.")


def external_client(stage, workspace):
    from unittest.mock import patch

    bridge = load_bridge(stage)
    session = bridge.Session({"mode": "pc", "path": str(workspace), "local": False})
    received, logs = queue.Queue(), []

    def capture(event, **fields):
        if event == "log":
            logs.append(fields["message"])
        else:
            received.put(event)

    with patch.object(bridge, "emit", capture), bridge.Server(session) as server:
        thread = threading.Thread(target=server.serve_forever, daemon=True)
        thread.start()

        def initialize(token, forwarded):
            headers = {"Content-Type": "application/json", "Authorization": "Bearer " + token}
            if forwarded:
                headers["CF-Ray"] = "fixture"
            body = json.dumps({"jsonrpc": "2.0", "id": 1, "method": "initialize", "params": {}})
            connection = http.client.HTTPConnection("127.0.0.1", server.server_port, timeout=4)
            try:
                connection.request("POST", "/mcp", body, headers)
                reply = connection.getresponse()
                reply.read()
                return reply.status
            finally:
                connection.close()

        try:
            assert initialize("invalid", forwarded=True) == 401
            assert initialize(session.token, forwarded=False) == 200
            assert received.empty()
            assert initialize(session.token, forwarded=True) == 200
            assert received.get(timeout=4) == "client_ready"
            assert initialize(session.token, forwarded=True) == 200
        finally:
            server.shutdown()
            thread.join(timeout=3)
        assert received.empty()
        assert any("HTTP 401" in message for message in logs)
        assert any("локально · initialize · выполнено" in message for message in logs)
        assert any("через туннель · initialize · выполнено" in message for message in logs)
        assert all(session.token not in message for message in logs)
    print("External MCP confirmation: valid forwarded initialize, rejected token, loopback and duplicate ignored.")


def unreal_transport(stage):
    bridge = load_bridge(stage)
    expected = bridge.EDITOR_TOOLSET + ".GetSelectedActors"
    replies = [(False, False), (True, True), (False, None)]
    for session_id, direct in replies:
        seen = []

        class Fixture(BaseHTTPRequestHandler):
            def log_message(self, *_):
                pass

            def do_POST(self):
                message = json.loads(self.rfile.read(int(self.headers["Content-Length"])))
                method = message["method"]
                version = self.headers.get("MCP-Protocol-Version")
                session = self.headers.get("Mcp-Session-Id")
                seen.append((method, version, session, message.get("params")))
                if method == "notifications/initialized":
                    self.send_response(202)
                    self.end_headers()
                    return
                result = {"initialize": {"protocolVersion": "2025-11-25"},
                          "tools/list": {"tools": [] if direct is None else [{"name": expected if direct else "call_tool"}]},
                          "tools/call": {"content": [{"type": "text", "text": "AuditActor"}]}}[method]
                payload = json.dumps({"jsonrpc": "2.0", "id": message["id"], "result": result})
                self.send_response(200)
                self.send_header("Content-Type", "text/event-stream")
                if method == "initialize" and session_id:
                    self.send_header("Mcp-Session-Id", "audit-session")
                self.end_headers()
                # Split the JSON at a valid whitespace boundary over two SSE data lines.
                prefix, suffix = payload.split(", ", 1)
                self.wfile.write(f": comment\r\nevent: message\r\ndata: {prefix},\r\ndata: {suffix}\r\n\r\n".encode())

        with ThreadingHTTPServer(("127.0.0.1", 0), Fixture) as server:
            worker = threading.Thread(target=server.serve_forever, daemon=True)
            worker.start()
            try:
                client = bridge.UnrealClient(server.server_port)
                if direct is None:
                    try:
                        client.connect()
                    except bridge.ToolError as error:
                        assert "no available Editor Toolset actions" in str(error)
                    else:
                        raise AssertionError("an editor without tools was marked ready")
                    continue
                client.connect()
                result = client.call("GetSelectedActors")
                assert result["content"][0]["text"] == "AuditActor"
                assert [item[0] for item in seen] == ["initialize", "notifications/initialized", "tools/list", "tools/call"]
                assert all(item[1:3] == ("2025-11-25", "audit-session" if session_id else None) for item in seen[1:])
                call = seen[-1][3]
                assert call["name"] == (expected if direct else "call_tool")
                assert call["arguments"] == ({} if direct else {"toolset_name": bridge.EDITOR_TOOLSET,
                                                                "tool_name": "GetSelectedActors", "arguments": {}})
            finally:
                server.shutdown()
                worker.join(timeout=3)
    print("Unreal fixture: legacy and direct tools, version headers with and without session, multiline SSE, selected actors, missing toolset.")


def offline(stage, workspace, extra):
    import types
    bridge = load_bridge(stage)
    messages = queue.Queue()
    bridge.emit = lambda event, **fields: messages.put({"event": event, **fields})
    session = bridge.Session({"mode": "pc", "path": str(workspace)})

    class Peer:
        def __init__(self, raw):
            self.input = io.BytesIO(raw)
            self.output = io.BytesIO()

        def makefile(self, mode, *_):
            return self.input if mode == "rb" else self.output

        def sendall(self, value):
            self.output.write(value)

        def settimeout(self, _):
            pass

    def request(method="ping", params=None, auth=None, path="/mcp", origin=None):
        body = json.dumps({"jsonrpc": "2.0", "id": 4, "method": method, "params": params or {}}).encode()
        lines = [f"POST {path} HTTP/1.1", "Host: localhost", "Content-Type: application/json", f"Content-Length: {len(body)}"]
        if auth is not None:
            lines.append("Authorization: Bearer " + auth)
        if origin is not None:
            lines.append("Origin: " + origin)
        peer = Peer("\r\n".join(lines).encode() + b"\r\n\r\n" + body)
        bridge.Gateway(peer, ("127.0.0.1", 49152), types.SimpleNamespace(session=session))
        head, body = peer.output.getvalue().split(b"\r\n\r\n", 1)
        return int(head.split(b" ")[1]), json.loads(body) if body else None

    def call(name, **args):
        status, response = request("tools/call", {"name": name, "arguments": args}, session.token)
        assert status == 200 and "result" in response
        return response["result"]

    def next_event(name, timeout=15):
        while True:
            event = messages.get(timeout=timeout)
            if event["event"] == name:
                return event

    def approve(allow):
        event = next_event("approval")
        with session.lock:
            assert session.pending[0] == event["id"]
            session.pending[2] = allow
            session.pending[1].set()

    assert request()[0] == 401
    assert request(auth="wrong")[0] == 401
    assert request(auth=session.token, origin="https://other.invalid")[0] == 403
    assert request(auth=session.token, path="/host")[0] == 404
    assert request(auth=session.token)[1]["result"] == {}
    assert request("initialize", {"protocolVersion": "2025-03-26"}, session.token)[1]["result"]["protocolVersion"] == "2025-03-26"
    assert request("tools/list", auth=session.token)[1]["result"]["tools"] == list(session.tools.values())
    assert bridge.Session(session.config).token != session.token
    assert call("exec", command="echo hi")["isError"]
    assert not call("pc_list_workspace", path=".")["isError"]
    assert call("pc_list_workspace", path="..")["isError"]
    assert call("pc_list_drives")["isError"]
    assert call("pc_list_folder", path=str(workspace))["isError"]
    assert not call("pc_status")["isError"]
    assert not call("pc_list_workspace")["isError"]
    with messages.mutex:
        assert all(event["event"] != "approval" for event in messages.queue)
    print("PC: HTTP parser, authentication, workspace listing without popups and fresh token passed without network.")

    session = bridge.Session({"mode": "pc", "path": "", "pc_scope": "computer", "drives": [workspace.anchor]})
    assert bridge.PROJECT_SELECT in request("tools/list", auth=session.token)[1]["result"]["tools"]
    assert call("pc_list_workspace")["isError"]
    assert call("pc_read_file", path="test.txt")["isError"]
    assert call("pc_write_file", path="test.txt", data="outside")["isError"]
    assert call("exec", command="echo hi")["isError"]
    for path in (".", r"\\host\share", workspace.drive + r"\..\Windows",
                 workspace.drive + r"\NUL", workspace.drive + r"\folder:stream"):
        assert call("pc_list_folder", path=path)["isError"]
    with concurrent.futures.ThreadPoolExecutor() as pool:
        drives = pool.submit(call, "pc_list_drives")
        approve(True)
        assert json.loads(drives.result()["content"][0]["text"])["drives"] == [workspace.anchor.upper()]
        denied = pool.submit(call, "pc_list_folder", path=str(workspace))
        approve(False)
        assert denied.result()["isError"]
        allowed = pool.submit(call, "pc_list_folder", path=workspace.as_posix())
        approve(True)
        assert not allowed.result()["isError"]
    print("PC scopes: separate MCP tools, local drive and folder approvals, declined access and invalid paths passed.")

    session = bridge.Session({"mode": "unreal", "path": str(workspace / "Sample.uproject")})
    class Editor:
        def call(self, name):
            assert name == "GetSelectedActors"
            return bridge.content(["ExampleActor"])
    session.editor_ready, session.upstream = True, Editor()
    assert not call("unreal_selected_actors")["isError"]
    assert call("call_tool", toolset_name="Other", tool_name="exec")["isError"]
    assert call("unreal_selected_actors", command="ignored")["isError"]
    print("Unreal: fixed editor dispatch and argument restrictions passed with a simulated upstream.")

    if extra:
        executable, scene = extra
        session = bridge.Session({"mode": "blender", "path": str(scene), "executable": str(executable),
                                  "renders": str(workspace / "renders")})
        assert call("blender_render_frame", frame=True)["isError"]
        assert call("blender_render_frame", frame=1, script="example")["isError"]
        with concurrent.futures.ThreadPoolExecutor() as pool:
            render = pool.submit(call, "blender_render_frame", frame=1)
            approve(True)
            assert not render.result()["isError"]
        result = next_event("render", timeout=60)
        assert result["success"] and (Path(result["folder"]) / "frame_000001.png").is_file(), result
        print("Blender: locally approved render produced a real PNG frame.")


if __name__ == "__main__":
    stage, workspace, *extra = map(lambda value: Path(value).resolve(),
                                   (value for value in sys.argv[1:] if value not in ("--offline", "--windows-relay")))
    if "--offline" in sys.argv:
        offline(stage, workspace, extra)
    elif "--windows-relay" in sys.argv:
        windows_relay(stage, workspace, extra[0])
    else:
        pc(stage, workspace)
        project_workflow(stage, workspace)
        tunnel_lifecycle(stage)
        external_client(stage, workspace)
        unreal_transport(stage)
        if extra:
            blender(stage, workspace, *extra)
