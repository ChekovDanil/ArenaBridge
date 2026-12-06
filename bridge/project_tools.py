"""Workspace tools for code search, reviewed edits, Git and project checks."""

import difflib
from itertools import islice
import json
import os
from pathlib import Path
import stat
import subprocess
import sys
import tempfile
import threading
import time
import secrets


NO_WINDOW = subprocess.CREATE_NO_WINDOW if os.name == "nt" else 0
WINDOWS_REPARSE_POINT = getattr(stat, "FILE_ATTRIBUTE_REPARSE_POINT", 0)
MAX_TEXT = 512 * 1024
MAX_OUTPUT = 24 * 1024
SKIP = {".git", ".hg", ".svn", ".venv", "__pycache__", "node_modules", "vendor", ".next", "dist", "build", "bin", "obj"}


class ToolError(Exception):
    pass


def read_bounded(path, limit=MAX_TEXT):
    with path.open("rb") as stream:
        return stream.read(limit + 1)


def clean_entry(entry, kind):
    return kind(entry.st_mode) and not getattr(entry, "st_file_attributes", 0) & WINDOWS_REPARSE_POINT


def installed_tool(*parts):
    if os.name != "nt":
        return None
    for key in ("ProgramW6432", "ProgramFiles", "ProgramFiles(x86)", "LOCALAPPDATA"):
        base = os.environ.get(key)
        if not base:
            continue
        root = Path(base)
        if key == "LOCALAPPDATA":
            root /= "Programs"
        executable = root.joinpath(*parts)
        if executable.is_file():
            return executable
    return None


def stop_process(process):
    if process.poll() is not None:
        return
    if os.name == "nt":
        taskkill = Path(os.environ.get("SystemRoot", r"C:\Windows")) / "System32" / "taskkill.exe"
        try:
            subprocess.run([taskkill, "/F", "/T", "/PID", str(process.pid)], stdin=subprocess.DEVNULL,
                           stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, timeout=3, creationflags=NO_WINDOW)
        except (OSError, subprocess.TimeoutExpired):
            pass
    if process.poll() is None:
        process.kill()


class ProcessOutput:
    def __init__(self, process, keep_tail=False):
        self.lock = threading.Lock()
        self.data = bytearray()
        self.truncated = False
        self.thread = threading.Thread(target=self.read, args=(process.stdout, keep_tail), daemon=True)
        self.thread.start()

    def read(self, stream, keep_tail):
        try:
            with stream:
                for block in iter(lambda: stream.read1(8192), b""):
                    with self.lock:
                        self.data.extend(block)
                        if len(self.data) > MAX_OUTPUT:
                            self.truncated = True
                            if keep_tail:
                                del self.data[:-MAX_OUTPUT]
                            else:
                                del self.data[MAX_OUTPUT:]
        except OSError:
            pass

    def result(self):
        self.thread.join(1)
        with self.lock:
            return self.data.decode("utf-8", errors="replace"), self.truncated or self.thread.is_alive()


class ProjectWorkspace:
    def __init__(self, session):
        self.session = session
        self.previews = {}

    def search(self, args):
        query = args["query"]
        match_case = args.get("case_sensitive", False)
        if not isinstance(query, str) or not query.strip() or len(query) > 250 or "\n" in query or "\r" in query:
            raise ToolError("Enter a non-empty single-line search phrase of up to 250 characters.")
        if type(match_case) is not bool:
            raise ToolError("case_sensitive must be true or false.")
        suffix = args.get("extension", "")
        if not isinstance(suffix, str) or len(suffix) > 24 or (suffix and not suffix.lstrip(".").isalnum()):
            raise ToolError("Enter a file extension such as .py or .ts.")
        suffix = "." + suffix.lstrip(".").casefold() if suffix else ""
        start = self.session.workspace_path(args.get("path", ""))
        root = self.session.workspace_root
        term = query if match_case else query.casefold()
        matches = []
        deadline = time.monotonic() + 4
        visited = 0
        truncated = False
        remaining = [start]
        while remaining:
            directory = remaining.pop()
            try:
                with os.scandir(directory) as entries:
                    for entry in entries:
                        visited += 1
                        if visited > 6000 or time.monotonic() > deadline or self.session.done.is_set() or len(matches) >= 60:
                            return {"matches": matches, "truncated": True}
                        if entry.name.casefold() in SKIP:
                            continue
                        try:
                            path = Path(entry.path)
                            info = entry.stat(follow_symlinks=False)
                            if clean_entry(info, stat.S_ISDIR):
                                remaining.append(path)
                                continue
                            if not clean_entry(info, stat.S_ISREG) or (suffix and path.suffix.casefold() != suffix):
                                continue
                            if info.st_size > MAX_TEXT:
                                truncated = True
                                continue
                            relative = path.relative_to(root).as_posix()
                            path = self.session.workspace_path(relative, file=True)
                            data = read_bounded(path)
                            if len(data) > MAX_TEXT or b"\0" in data:
                                continue
                            lines = data.decode("utf-8-sig").splitlines()
                            for number, line in enumerate(lines, 1):
                                found = (line if match_case else line.casefold()).find(term)
                                if found >= 0:
                                    matches.append({"path": relative, "line": number,
                                                    "text": line[max(0, found - 80):found + len(query) + 180]})
                                    if len(matches) == 60:
                                        return {"matches": matches, "truncated": True}
                        except (OSError, UnicodeError, ToolError):
                            continue
            except OSError:
                continue
        return {"matches": matches, "truncated": truncated}

    def preview(self, edits):
        if not isinstance(edits, list) or not 1 <= len(edits) <= 16:
            raise ToolError("Provide between 1 and 16 edits.")
        root = self.session.workspace_root
        files = {}
        for edit in edits:
            if not isinstance(edit, dict) or set(edit) != {"path", "old", "new"}:
                raise ToolError("Every edit needs path, old and new fields.")
            old, new = edit["old"], edit["new"]
            if not isinstance(old, str) or not isinstance(new, str) or not old or "\0" in old or "\0" in new:
                raise ToolError("Provide a non-empty text to replace and the replacement text.")
            path = self.session.workspace_path(edit["path"], file=True)
            if path not in files:
                original = read_bounded(path)
                if len(original) > MAX_TEXT or b"\0" in original:
                    raise ToolError("Edits support UTF-8 text files of up to 512 KiB.")
                encoding = "utf-8-sig" if original.startswith(b"\xef\xbb\xbf") else "utf-8"
                try:
                    text = original.decode(encoding)
                except UnicodeDecodeError:
                    raise ToolError("Edits support UTF-8 text files.") from None
            else:
                original, encoding, text = files[path]
            if "\r\n" in text:
                old = old.replace("\r\n", "\n").replace("\n", "\r\n")
                new = new.replace("\r\n", "\n").replace("\n", "\r\n")
            position = text.find(old)
            if position < 0 or text.find(old, position + 1) >= 0:
                raise ToolError("The old text must match exactly once. Read the file and include more surrounding text.")
            updated = text[:position] + new + text[position + len(old):]
            if len(updated.encode(encoding)) > MAX_TEXT:
                raise ToolError("The updated file would exceed 512 KiB.")
            files[path] = (original, encoding, updated)
        changes, summaries = {}, []
        total_size = 0
        preview_budget = MAX_OUTPUT
        for path, (original, encoding, text) in files.items():
            revised = text.encode(encoding)
            if revised == original:
                continue
            total_size += len(original) + len(revised)
            if total_size > 3 * 1024 * 1024:
                raise ToolError("Split these changes into smaller patches.")
            relative = path.relative_to(root).as_posix()
            changes[relative] = (original, revised)
            result = []
            truncated = False
            for line in difflib.unified_diff(original.decode(encoding).splitlines(), text.splitlines(),
                                            fromfile=relative, tofile=relative, lineterm=""):
                if len(line) + 1 > preview_budget:
                    truncated = True
                    break
                result.append(line)
                preview_budget -= len(line) + 1
            summaries.append({"path": relative, "diff": "\n".join(result), "truncated": truncated})
        if not changes:
            return {"status": "unchanged", "files": []}
        if len(self.previews) >= 4:
            del self.previews[next(iter(self.previews))]
        patch_id = secrets.token_hex(12)
        self.previews[patch_id] = (root, changes)
        return {"status": "preview", "patch_id": patch_id, "files": summaries}

    def apply(self, patch_id):
        plan = self.previews.pop(patch_id, None) if isinstance(patch_id, str) else None
        if plan is None or plan[0] != self.session.workspace_root:
            raise ToolError("This preview is unavailable in the current project. Create a new preview.")
        _, changes = plan
        for relative, (before, _) in changes.items():
            self.check_snapshot(relative, before)
        staged = {}
        replaced = []
        try:
            for relative, (before, after) in changes.items():
                path = self.check_snapshot(relative, before)
                staged[relative] = self.stage(path, after)
            for relative, (before, _) in changes.items():
                path = self.check_snapshot(relative, before)
                if self.session.done.is_set():
                    raise ToolError("The session ended before the patch could be applied.")
                os.replace(staged[relative], path)
                replaced.append(relative)
        except (ToolError, OSError):
            missed = []
            for relative in reversed(replaced):
                before, after = changes[relative]
                recovery = None
                try:
                    path = self.check_snapshot(relative, after)
                    recovery = self.stage(path, before)
                    os.replace(recovery, self.check_snapshot(relative, after))
                except (ToolError, OSError):
                    missed.append(relative)
                finally:
                    if recovery is not None:
                        self.remove_stage(recovery)
            if missed:
                raise ToolError("Patch stopped. Review these files before retrying: " + ", ".join(missed)) from None
            raise
        finally:
            for temporary in staged.values():
                self.remove_stage(temporary)
        return {"status": "applied", "files": list(changes)}

    def check_snapshot(self, relative, expected):
        try:
            path = self.session.workspace_path(relative, file=True)
            if read_bounded(path) == expected:
                return path
        except OSError:
            pass
        raise ToolError("A file changed after preview. Read it again and create a fresh preview.")

    @staticmethod
    def stage(path, data):
        temporary = None
        try:
            with tempfile.NamedTemporaryFile(dir=path.parent, delete=False) as stream:
                temporary = Path(stream.name)
                stream.write(data)
            return temporary
        except OSError:
            if temporary is not None:
                ProjectWorkspace.remove_stage(temporary)
            raise

    @staticmethod
    def remove_stage(path):
        try:
            path.unlink(missing_ok=True)
        except OSError:
            pass

    def git(self, args):
        operation = args["operation"]
        if operation not in ("status", "diff", "log"):
            raise ToolError("Choose status, diff or log.")
        if ("file" in args or "staged" in args) and operation != "diff":
            raise ToolError("The file and staged options apply to diff.")
        if type(args.get("staged", False)) is not bool:
            raise ToolError("staged must be true or false.")
        if sys.platform == "darwin":
            git = Path("/usr/bin/git")
            if not os.access(git, os.X_OK):
                raise ToolError("Install the Xcode Command Line Tools to use local Git tools.")
        else:
            git = installed_tool("Git", "cmd", "git.exe")
            if git is None:
                raise ToolError("Git for Windows was not found. Install Git to use local Git tools.")
        root = self.session.workspace_root
        directory = self.session.workspace_path(args.get("path", ""))
        relative = directory.relative_to(root)
        try:
            metadata = self.session.workspace_path(str(relative / ".git"))
            config = self.session.workspace_path(str(relative / ".git" / "config"), file=True)
        except (OSError, ToolError):
            raise ToolError("Choose the directory of a Git repository with its own .git folder.") from None
        if (metadata / "objects" / "info" / "alternates").exists():
            raise ToolError("This repository uses a shared object directory. Select a standalone clone.")
        env = {key: value for key, value in os.environ.items() if not key.upper().startswith("GIT_")}
        env.update(GIT_CONFIG_GLOBAL=os.devnull, GIT_CONFIG_NOSYSTEM="1", GIT_ATTR_NOSYSTEM="1",
                   GIT_TERMINAL_PROMPT="0", GIT_OPTIONAL_LOCKS="0")
        options = [git, "--no-pager", "--no-optional-locks", "--literal-pathspecs", "-c", "core.fsmonitor=false",
                   "-c", "core.untrackedCache=false", "-c", "core.hooksPath=" + os.devnull,
                   "-c", "core.attributesFile=" + os.devnull, "-c", "core.excludesFile=" + os.devnull,
                   "-c", "core.quotePath=false", "-c", "log.showSignature=false"]
        config_keys = self.git_command(options + ["config", "--file", str(config), "--no-includes", "--null",
                                                  "--name-only", "--list"], directory, env)
        if config_keys["exit_code"] or config_keys["truncated"] or any(
                name.startswith(("filter.", "include.", "includeif.")) or name == "extensions.worktreeconfig"
                for name in config_keys["output"].casefold().split("\0")):
            raise ToolError("This repository uses Git filters or external config. Review its output in local Git.")
        command = options + ["--git-dir", str(metadata), "--work-tree", str(directory)]
        if operation == "status":
            command += ["status", "--short", "--branch", "--ignore-submodules=all"]
        elif operation == "log":
            command += ["log", "-n", "20", "--no-notes", "--no-show-signature", "--date=iso-strict",
                        "--format=%h %ad %s"]
        else:
            command += ["diff", "--no-ext-diff", "--no-textconv", "--no-color", "--ignore-submodules=all"]
            if args.get("staged"):
                command.append("--cached")
            if "file" in args:
                value = args["file"]
                if not isinstance(value, str) or not value or value.startswith(("/", "\\")) or ":" in value:
                    raise ToolError("Enter a file path relative to the repository.")
                file = self.session.workspace_path(str(relative / value), file=True, create=True)
                command.extend(("--", file.relative_to(directory).as_posix()))
        return self.git_command(command, directory, env)

    def git_command(self, command, directory, env):
        with subprocess.Popen(command, cwd=directory, env=env, stdin=subprocess.DEVNULL,
                              stdout=subprocess.PIPE, stderr=subprocess.STDOUT, creationflags=NO_WINDOW) as process:
            output = ProcessOutput(process)
            deadline = time.monotonic() + 8
            while process.poll() is None:
                if self.session.done.wait(0.1) or time.monotonic() >= deadline:
                    stop_process(process)
                    raise ToolError("Git did not finish in time, or the session ended.")
            value, truncated = output.result()
            return {"output": value, "exit_code": process.returncode, "truncated": truncated}

    def checks(self, value):
        root = self.session.workspace_root
        if not isinstance(value, str):
            raise ToolError("Enter a project-relative path.")
        if Path(value).suffix.casefold() in (".sln", ".slnx", ".csproj", ".fsproj", ".vbproj"):
            dotnet_target = self.session.workspace_path(value, file=True)
            folder = dotnet_target.parent
        else:
            folder = self.session.workspace_path(value)
            dotnet_target = None
        relative = folder.relative_to(root)
        commands = {}

        def find(name, file=True):
            try:
                return self.session.workspace_path(str(relative / name), file=file)
            except FileNotFoundError:
                return None

        manifest = find("package.json")
        if manifest is not None:
            try:
                data = read_bounded(manifest)
                config = json.loads(data) if len(data) <= MAX_TEXT else {}
            except (ValueError, RecursionError):
                raise ToolError("Could not read package.json. Check that it is valid JSON.") from None
            scripts = config.get("scripts", {}) if isinstance(config, dict) else {}
            node = installed_tool("nodejs", "node.exe")
            npm = node.parent / "node_modules" / "npm" / "bin" / "npm-cli.js" if node is not None else None
            for name in ("test", "lint", "build"):
                if isinstance(scripts, dict) and isinstance(scripts.get(name), str):
                    available = npm is not None and npm.is_file()
                    commands["npm_" + name] = (f"npm run {name}", [node, npm, "run", name] if available else None)

        if dotnet_target is None:
            solutions, projects = [], []
            with os.scandir(folder) as entries:
                for entry in islice(entries, 2048):
                    suffix = Path(entry.name).suffix.casefold()
                    if suffix in (".sln", ".slnx", ".csproj", ".fsproj", ".vbproj") and entry.is_file(follow_symlinks=False):
                        (solutions if suffix in (".sln", ".slnx") else projects).append(entry.name)
            selected = solutions or projects
            if len(selected) == 1:
                dotnet_target = find(selected[0])
        if dotnet_target is not None:
            dotnet = installed_tool("dotnet", "dotnet.exe")
            for name in ("build", "test"):
                command = [dotnet, name, str(dotnet_target), "--no-restore", "--nologo"] if dotnet is not None else None
                commands["dotnet_" + name] = (f"dotnet {name} {dotnet_target.name} --no-restore", command)

        tests = find("tests", file=False)
        if tests is not None:
            bootstrap = "import sys,unittest; sys.path.insert(0,'.'); unittest.main(module=None,argv=['unittest','discover','-s','tests'])"
            commands["python_unittest"] = ("python -m unittest discover -s tests", [sys.executable, "-I", "-B", "-c", bootstrap])
            python = find(".venv/Scripts/python.exe")
            if python is not None and find(".venv/Lib/site-packages/pytest/__main__.py") is not None:
                commands["python_pytest"] = ("pytest tests (project .venv)", [python, "-I", "-B", "-m", "pytest", "tests"])
        return folder, commands

    def list_checks(self, args):
        folder, commands = self.checks(args.get("path", ""))
        return {"path": folder.relative_to(self.session.workspace_root).as_posix(),
                "checks": [{"id": name, "command": label, "available": command is not None}
                           for name, (label, command) in commands.items()]}

    def run_check(self, args):
        name, value = args["check_id"], args.get("path", "")
        folder, commands = self.checks(value)
        selected = commands.get(name) if isinstance(name, str) else None
        if selected is None or selected[1] is None:
            raise ToolError("Choose an available check returned by pc_project_checks.")
        self.session.ensure_job_slot()
        label, command = selected
        self.session.approve("Запустить проверку проекта?", f"{label}\n{folder}\nКод проекта запустится с правами текущего пользователя. Система может разрешить ему доступ за пределами папки.")
        if self.checks(value) != (folder, commands):
            raise ToolError("The project's check configuration changed. List checks and try again.")
        return self.session.queue_project_job(name, folder, command=command)

    def run_check_process(self, job, folder, command):
        with self.session.lock:
            if job["cancel"].is_set() or self.session.done.is_set():
                return {}
            process = subprocess.Popen(command, cwd=folder, stdin=subprocess.DEVNULL, stdout=subprocess.PIPE,
                                       stderr=subprocess.STDOUT, creationflags=NO_WINDOW)
            job["process"] = process
        output = ProcessOutput(process, keep_tail=True)
        deadline = time.monotonic() + 600
        timed_out = False
        while process.poll() is None:
            timed_out = time.monotonic() >= deadline
            if job["cancel"].wait(0.15) or self.session.done.is_set() or timed_out:
                stop_process(process)
                break
        process.wait(timeout=4)
        value, truncated = output.result()
        result = {"exit_code": process.returncode, "output": value, "truncated": truncated}
        if timed_out:
            result["message"] = "The check exceeded its 10-minute limit."
        return result
