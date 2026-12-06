"""Verify that the shared worker exposes real browser MCP tools on its existing session."""

from concurrent.futures import ThreadPoolExecutor
import http.client
import json
from pathlib import Path
import queue
import subprocess
import sys
import tempfile
import threading
from urllib.parse import urlsplit


bridge = Path(__file__).resolve().parents[1] / "bridge.py"


def verify(browser_name):
    with tempfile.TemporaryDirectory() as folder, subprocess.Popen(
        [sys.executable, "-E", "-s", "-u", str(bridge)], stdin=subprocess.PIPE, stdout=subprocess.PIPE,
        text=True, encoding="utf-8",
    ) as worker:
        events = queue.Queue()

        def receive():
            for line in worker.stdout:
                events.put(json.loads(line))

        def send(message):
            worker.stdin.write(json.dumps(message) + "\n")
            worker.stdin.flush()

        def event(name):
            while True:
                item = events.get(timeout=80)
                assert item["event"] != "error", item
                if item["event"] == name:
                    return item

        threading.Thread(target=receive, daemon=True).start()
        try:
            send({"mode": "pc", "path": folder, "local": True, "enabled_mcp": [browser_name]})
            connection = event("connection")
            url = urlsplit(connection["url"])
            headers = {"Content-Type": "application/json", "Authorization": "Bearer " + connection["token"]}

            def post(method, params=None):
                client = http.client.HTTPConnection(url.hostname, url.port, timeout=100)
                try:
                    client.request("POST", url.path, json.dumps({
                        "jsonrpc": "2.0", "id": 1, "method": method, "params": params or {},
                    }), headers)
                    reply = client.getresponse()
                    assert reply.status == 200
                    return json.loads(reply.read())["result"]
                finally:
                    client.close()

            def tool(name, **args):
                return post("tools/call", {"name": browser_name + "_" + name, "arguments": args})

            assert browser_name + "_navigate" in {item["name"] for item in post("tools/list")["tools"]}
            with ThreadPoolExecutor() as pool:
                navigation = pool.submit(tool, "navigate", url="https://example.com/")
                approval = event("approval")
                assert "https://example.com" in approval["detail"]
                send({"action": "approval", "id": approval["id"], "allow": True})
                opened = navigation.result()
                assert not opened.get("isError"), opened
            snapshot = tool("snapshot")
            assert not snapshot.get("isError"), snapshot
            assert "Example Domain" in json.dumps(snapshot)
            print(f"PASS {browser_name}: approved navigation and real browser snapshot through Arena Bridge")
        finally:
            send({"action": "stop"})
            worker.wait(timeout=12)


if __name__ == "__main__":
    for browser in ("playwright", "devtools"):
        verify(browser)
