import asyncio
import importlib.metadata
import json
import os
import subprocess
import sys
from pathlib import Path

import pytest

ROOT = Path(__file__).resolve().parents[2]
SERVER = ROOT / "tools" / "cadagent_mcp.py"
EXE = Path(os.environ.get("AUTOCAD_MCP_EXE") or ROOT / "prebuilt" / "autocad-mcp.exe")
WANTED = os.environ.get("MCP_SDK_VERSION")

pytestmark = pytest.mark.skipif(not EXE.is_file(), reason=f"{EXE} is not built")


def field(model, camel, snake):
    return getattr(model, snake) if hasattr(model, snake) else getattr(model, camel)


async def talk(use):
    from mcp import ClientSession
    from mcp.client.stdio import StdioServerParameters, stdio_client

    server = StdioServerParameters(command=sys.executable, args=[str(SERVER), "--serve"], cwd=str(ROOT), env=dict(os.environ))
    async with stdio_client(server) as (reading, writing), ClientSession(reading, writing) as session:
        hello = await session.initialize()
        return await use(session, field(hello, "serverInfo", "server_info"))


async def answer(session, name, arguments):
    result = await session.call_tool(name, arguments)
    return field(result, "structuredContent", "structured_content"), field(result, "isError", "is_error")


def test_the_sdk_under_test_is_the_one_asked_for():
    assert WANTED in (None, importlib.metadata.version("mcp"))


def test_the_sdk_lists_every_tool_the_server_announces():
    async def use(session, server):
        await session.send_ping()
        return server.name, [tool.model_dump(by_alias=True) for tool in (await session.list_tools()).tools]

    name, tools = asyncio.run(talk(use))
    told = subprocess.run([sys.executable, str(SERVER)], capture_output=True, encoding="utf-8").stdout
    manifest = json.JSONDecoder().raw_decode(told)[0]
    assert name == manifest["server"]
    assert {t["name"]: t["inputSchema"] for t in tools} == {t["name"]: t["inputSchema"] for t in manifest["tools"]}


def test_every_tool_answers_a_call_without_arguments():
    async def use(session, _):
        return {tool.name: await answer(session, tool.name, {}) for tool in (await session.list_tools()).tools}

    for name, (envelope, failed) in asyncio.run(talk(use)).items():
        assert failed is (envelope["ok"] is False), name


def test_a_missing_drawing_is_a_blocked_answer_and_not_an_error(tmp_path):
    arguments = {"dwg_path": str(tmp_path / "missing.dwg"), "out_dir": str(tmp_path / "out")}
    envelope, failed = asyncio.run(talk(lambda session, _: answer(session, "cad.inspect_drawing", arguments)))
    assert (failed, envelope["ok"], envelope["result"]["status"]) == (False, True, "blocked")


def test_an_unknown_tool_is_refused():
    async def use(session, _):
        try:
            return (await answer(session, "cad.does_not_exist", {}))[1]
        except Exception as refusal:
            return "cad.does_not_exist" in str(refusal)

    assert asyncio.run(talk(use)) is True
