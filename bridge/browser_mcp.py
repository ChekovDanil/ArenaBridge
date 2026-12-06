"""Launch curated browser MCP servers on private subprocess pipes."""

import json
import os
from pathlib import Path
import queue
import re
import shutil
import signal
import subprocess
import tempfile
import threading
import time
from urllib.parse import urlsplit

from project_tools import NO_WINDOW, ToolError, installed_tool, stop_process


PACKAGES = {
    "playwright": ("@playwright/mcp@0.0.86", ("--isolated", "--browser", "chrome")),
    "devtools": ("chrome-devtools-mcp@1.15.0",
                 ("--isolated", "--no-usage-statistics", "--no-performance-crux", "--experimentalStructuredContent")),
}
LABELS = {"playwright": "Playwright", "devtools": "Chrome DevTools"}
MAX_REPLY = 4 * 1024 * 1024
TARGET = re.compile(r"(?:e\d+|\d+_\d+)")


class BrowserStateError(ToolError):
    pass


def browser_origin(value):
    if not isinstance(value, str) or not value or len(value) > 2048 or any(ord(char) < 33 for char in value):
        raise ToolError("Введите обычный адрес сайта по HTTPS.")
    try:
        address = urlsplit(value)
        if (address.scheme != "https" or not address.hostname or address.username is not None
                or address.password is not None or address.port not in (None, 443) or "\\" in value):
            raise ValueError
        hostname = address.hostname.encode("idna").decode("ascii").lower()
        if not re.fullmatch(r"[a-z0-9][a-z0-9.-]*\.[a-z][a-z0-9-]*", hostname):
            raise ValueError
        return "https://" + hostname
    except (ValueError, UnicodeError):
        raise ToolError("Введите обычный адрес сайта по HTTPS без логина и пароля.") from None


def npm_launch():
    if os.name == "nt":
        node = installed_tool("nodejs", "node.exe")
        npx = node.parent / "node_modules/npm/bin/npx-cli.js" if node else None
        if node and npx.is_file():
            return [str(node), str(npx)]
    else:
        bins = [Path("/opt/homebrew/bin"), Path("/usr/local/bin"), Path("/usr/bin")]
        node_path = shutil.which("node")
        if node_path:
            bins.insert(0, Path(node_path).parent)
        for directory in bins:
            node, npx = directory / "node", directory / "npx"
            if node.is_file() and npx.is_file():
                return [str(node), str(npx.resolve())]
    raise ToolError("Установите Node.js 20 или новее с npm, затем повторите запуск MCP.")


class BrowserMcp:
    def __init__(self, provider, session):
        self.provider = provider
        self.session = session
        self.lock = threading.Lock()
        self.process = None
        self.directory = None
        self.answers = None
        self.request_id = 0
        self.origin = None
        self.page_id = None

    def begin(self, origin):
        package, flags = PACKAGES[self.provider]
        command = [*npm_launch(), "-y", package, *flags]
        if self.provider == "playwright":
            command.extend(("--allowed-origins", origin))
        self.directory = tempfile.TemporaryDirectory(prefix="arena-browser-", ignore_cleanup_errors=True)
        process = subprocess.Popen(command, cwd=self.directory.name, stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                                   stderr=subprocess.DEVNULL, env={**os.environ, "npm_config_audit": "false"},
                                   creationflags=NO_WINDOW, start_new_session=os.name != "nt")
        self.process = process
        self.answers = queue.Queue(maxsize=32)
        threading.Thread(target=self.read, args=(process.stdout, self.answers), daemon=True).start()
        self.request("initialize", {"protocolVersion": "2025-11-25", "capabilities": {},
                                    "clientInfo": {"name": "Arena Bridge", "version": "1"}}, timeout=55)
        self.send({"method": "notifications/initialized"})

    @staticmethod
    def read(stream, answers):
        try:
            while line := stream.readline(MAX_REPLY + 1):
                if len(line) > MAX_REPLY:
                    break
                message = json.loads(line)
                if "id" in message:
                    answers.put_nowait(message)
        except (ValueError, OSError, queue.Full):
            pass
        finally:
            try:
                answers.put_nowait(None)
            except queue.Full:
                pass

    def send(self, message):
        try:
            encoded = json.dumps({"jsonrpc": "2.0", **message}, ensure_ascii=False).encode("utf-8")
            self.process.stdin.write(encoded + b"\n")
            self.process.stdin.flush()
        except (OSError, ValueError):
            raise BrowserStateError("Локальный MCP закрылся. Проверьте Node.js и Chrome, затем повторите.") from None

    def request(self, method, params, timeout=16):
        self.request_id += 1
        self.send({"id": self.request_id, "method": method, "params": params})
        deadline = time.monotonic() + timeout
        while True:
            if self.session.done.is_set() or self.session.browsers.get(self.provider) is not self:
                raise ToolError("Браузерный MCP отключён.")
            if time.monotonic() >= deadline:
                raise BrowserStateError("Локальный MCP не ответил вовремя. Проверьте Node.js, Chrome и доступ к npm.")
            try:
                answer = self.answers.get(timeout=0.25)
                break
            except queue.Empty:
                continue
        if answer is None or answer.get("id") != self.request_id or "error" in answer:
            raise BrowserStateError("Локальный MCP завершился или вернул ошибку.")
        return answer["result"]

    def forward(self, name, args):
        reply = self.request("tools/call", {"name": name, "arguments": args})
        if reply.get("isError"):
            raise ToolError("Браузер не выполнил действие. Проверьте открытое окно и повторите.")
        return reply

    @staticmethod
    def messages(reply):
        return "\n".join(item["text"] for item in reply["content"] if item.get("type") == "text")

    def require_page(self, reply):
        progress = self.messages(reply)
        address = re.search(r"^- Page URL: (\S+)", progress, flags=re.MULTILINE)
        if not address or not self.on_site(address.group(1)):
            raise BrowserStateError("Открытая страница находится за пределами согласованного сайта.")

    def on_site(self, url):
        try:
            return browser_origin(url) == self.origin
        except ToolError:
            return False

    def devtools_page(self):
        reply = self.forward("list_pages", {})
        pages = reply.get("structuredContent", {}).get("pages", [])
        for page in pages:
            if page.get("selected") is True:
                return page["id"], page["url"]
        if len(pages) == 1:
            return pages[0]["id"], pages[0]["url"]
        raise ToolError("Не удалось определить открытую вкладку Chrome.")

    def run(self, action, args):
        if not self.lock.acquire(blocking=False):
            raise ToolError("Дождитесь завершения предыдущего действия в браузере.")
        try:
            if self.session.done.is_set() or self.session.browsers.get(self.provider) is not self:
                raise ToolError("Браузерный MCP отключён.")
            if action == "navigate":
                return self.navigate(args["url"])
            if not self.origin or not self.process:
                raise ToolError("Сначала откройте сайт через инструмент навигации.")
            if self.provider == "playwright":
                return self.playwright_action(action, args)
            page_id, url = self.devtools_page()
            if page_id != self.page_id or not self.on_site(url):
                raise BrowserStateError("Открытая вкладка изменилась. Сначала откройте разрешённый сайт.")
            commands = {
                "snapshot": ("take_snapshot", {}),
                "click": ("click", {"uid": args.get("target")}),
                "type": ("fill", {"uid": args.get("target"), "value": args.get("text")}),
            }
            name, params = commands[action]
            if action != "snapshot":
                snapshot = self.messages(self.forward("take_snapshot", {"pageId": page_id}))
                target = self.approve_action(action, args, snapshot, r"(?:^|\s)uid={}(?:\s|$)")
                current = self.devtools_page()
                fresh = self.messages(self.forward("take_snapshot", {"pageId": page_id})) if current == (page_id, url) else ""
                if target not in fresh.splitlines():
                    raise ToolError("Элемент изменился. Получите свежий снимок страницы.")
            reply = self.forward(name, {"pageId": page_id, **params})
            selected, current_url = self.devtools_page()
            if selected != page_id or not self.on_site(current_url):
                raise BrowserStateError("После действия браузер вышел за пределы согласованного сайта.")
            return reply
        except (BrowserStateError, OSError, KeyError, ValueError):
            self.close()
            raise
        finally:
            self.lock.release()

    def navigate(self, url):
        origin = browser_origin(url)
        if origin != self.origin:
            self.session.approve("Открыть сайт в " + LABELS[self.provider] + "?",
                                 origin + "\nАгент сможет читать открытые страницы. Для кликов и ввода будет отдельный запрос.")
            if self.session.done.is_set() or self.session.browsers.get(self.provider) is not self:
                raise ToolError("Сеанс уже остановлен.")
            self.close()
            try:
                self.begin(origin)
            except Exception:
                self.close()
                raise
            self.origin = origin
        if self.provider == "playwright":
            reply = self.forward("browser_navigate", {"url": url})
            self.require_page(reply)
            return reply
        self.page_id, _ = self.devtools_page()
        reply = self.forward("navigate_page", {"type": "url", "url": url, "pageId": self.page_id})
        page_id, actual = self.devtools_page()
        if page_id != self.page_id or not self.on_site(actual):
            raise BrowserStateError("Сайт перенаправил браузер на другой адрес.")
        return reply

    def approve_action(self, action, args, snapshot, reference):
        target = args["target"]
        if not isinstance(target, str) or not TARGET.fullmatch(target):
            raise ToolError("Используйте идентификатор элемента из последнего снимка.")
        pattern = re.compile(reference.format(re.escape(target)))
        line = next((line for line in snapshot.splitlines() if pattern.search(line)), None)
        if line is None:
            raise ToolError("Элемент изменился. Получите свежий снимок страницы.")
        title = "Нажать элемент в браузере?"
        detail = f"{self.origin}\n{line.strip()[:400]}"
        if action == "type":
            value = args["text"]
            if not isinstance(value, str) or len(value) > 1000:
                raise ToolError("Введите текст длиной до 1000 символов.")
            title = "Ввести текст в браузере?"
            detail += "\n\n" + value
        self.session.approve(title, detail)
        if self.session.done.is_set() or self.session.browsers.get(self.provider) is not self:
            raise ToolError("Браузерный MCP отключён.")
        return line

    def playwright_action(self, action, args):
        snapshot = self.forward("browser_snapshot", {})
        self.require_page(snapshot)
        if action == "snapshot":
            return snapshot
        line = self.approve_action(action, args, self.messages(snapshot), r"\[ref={}\]")
        fresh = self.forward("browser_snapshot", {})
        self.require_page(fresh)
        if line not in self.messages(fresh).splitlines():
            raise ToolError("Элемент изменился. Получите свежий снимок страницы.")
        params = {"target": args["target"]}
        if action == "type":
            params["text"] = args["text"]
        reply = self.forward("browser_" + action, params)
        self.require_page(reply)
        return reply

    def close(self):
        process, self.process = self.process, None
        if process:
            try:
                process.stdin.close()
            except OSError:
                pass
            try:
                process.wait(timeout=1)
            except subprocess.TimeoutExpired:
                if os.name != "nt":
                    try:
                        os.killpg(process.pid, signal.SIGTERM)
                    except ProcessLookupError:
                        pass
                stop_process(process)
                process.wait(timeout=3)
        if self.directory:
            self.directory.cleanup()
            self.directory = None
        self.origin = None
        self.page_id = None
