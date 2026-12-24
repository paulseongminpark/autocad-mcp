from __future__ import annotations

import contextlib
import json
import mmap
import os
import winreg

MAP_BYTES = 65536


def _root() -> str:
    return os.environ.get("AUTOCAD_MCP_ACAD_PROFILE_ROOT") or r"Software\Autodesk\AutoCAD"


def _subkeys(path: str) -> list[str]:
    try:
        with winreg.OpenKey(winreg.HKEY_CURRENT_USER, path) as key:
            return [winreg.EnumKey(key, i) for i in range(winreg.QueryInfoKey(key)[0])]
    except FileNotFoundError:
        return []


def _value(path: str, name: str):
    with winreg.OpenKey(winreg.HKEY_CURRENT_USER, path) as key:
        try:
            return winreg.QueryValueEx(key, name)[0]
        except FileNotFoundError:
            return None


def _read() -> list[dict]:
    settings = []
    for release in _subkeys(_root()):
        for product in _subkeys(rf"{_root()}\{release}"):
            home = rf"{_root()}\{release}\{product}"
            places = [(rf"{home}\FixedProfile\General Configuration", "FileDialog")]
            places += [(rf"{home}\Profiles\{profile}\General Configuration", "ReportError")
                       for profile in _subkeys(rf"{home}\Profiles")]
            for path, name in places:
                with contextlib.suppress(FileNotFoundError):
                    settings.append({"path": path, "name": name, "value": _value(path, name)})
    return settings


def _write_back(settings: list[dict]) -> None:
    for setting in settings:
        path, name, value = setting["path"], setting["name"], setting["value"]
        with contextlib.suppress(FileNotFoundError):
            if _value(path, name) == value:
                continue
            with winreg.OpenKey(winreg.HKEY_CURRENT_USER, path, 0,
                                winreg.KEY_SET_VALUE) as key:
                if value is None:
                    winreg.DeleteValue(key, name)
                else:
                    winreg.SetValueEx(key, name, 0, winreg.REG_DWORD, value)


def _shared(memory: mmap.mmap) -> list[dict] | None:
    size = int.from_bytes(memory[:4], "little")
    return json.loads(memory[4:4 + size].decode("utf-8")) if size else None


@contextlib.contextmanager
def kept():
    name = "Local\\autocad-mcp." + _root().replace("\\", ".")
    with mmap.mmap(-1, MAP_BYTES, tagname=name) as memory:
        settings = _shared(memory)
        if settings is None:
            mine = _read()
            settings = _shared(memory)
            if settings is None:
                settings = mine
                data = json.dumps(settings).encode("utf-8")
                memory[4:4 + len(data)] = data
                memory[:4] = len(data).to_bytes(4, "little")
        try:
            yield
        finally:
            _write_back(settings)
