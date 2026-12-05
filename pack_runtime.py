"""Package the local CPython runtime without pip or bundled application packages."""

import sys
from pathlib import Path
from zipfile import ZipFile, ZIP_DEFLATED


if __name__ == "__main__":
    source, target = map(Path, sys.argv[1:])
    excluded = {"site-packages", "test", "tests", "idlelib", "tkinter", "turtledemo", "ensurepip", "__pycache__"}
    with ZipFile(target, "w", ZIP_DEFLATED, compresslevel=8) as archive:
        for path in sorted(source.rglob("*.py")):
            relative = path.relative_to(source)
            if not excluded.intersection(relative.parts):
                archive.write(path, relative.as_posix())
