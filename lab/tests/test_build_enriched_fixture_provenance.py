from __future__ import annotations

import json
from pathlib import Path
from types import SimpleNamespace



import build_enriched_fixture as builder  # noqa: E402
from envelopes import ran


def test_run_chain_uses_only_canonical_bound_result_path_and_sha(tmp_path, monkeypatch):
    source = tmp_path / "source.dwg"
    source.write_bytes(b"source")
    run_dir = tmp_path / "run"
    output = tmp_path / "fixtures" / "enriched.dwg"
    manifest_path = tmp_path / "measure" / "manifest.json"
    output.parent.mkdir()
    manifest_path.parent.mkdir()
    chain_result = tmp_path / "canonical-result.dwg"
    chain_result.write_bytes(b"canonical-result")
    commands = []

    monkeypatch.setattr(
        builder,
        "_CHAIN",
        [{"ref": "solid_a", "op": "write.entity.solid3d.primitive", "args": {}}],
    )
    monkeypatch.setattr(builder, "_REPO", str(tmp_path))
    monkeypatch.setattr(builder, "_RUN_DIR", str(run_dir))
    monkeypatch.setattr(builder, "_OUT_DWG", str(output))
    monkeypatch.setattr(builder, "_MANIFEST", str(manifest_path))
    monkeypatch.setattr(builder, "_PROBE", str(tmp_path / "probe_reachability.py"))

    def fake_run(cmd, **kwargs):
        commands.append(list(cmd))
        operation = cmd[cmd.index("--probe-one") + 1]
        baseline = Path(cmd[cmd.index("--dwg") + 1]).resolve()
        out_dir = Path(cmd[cmd.index("--out-dir") + 1])
        out_dir.mkdir(parents=True, exist_ok=True)
        if operation == "inspect.database.graph":
            native_result = {
                "entities": [
                    {
                        "handle": "S1",
                        "dxf_name": "AcDb3dSolid",
                        "layer": builder._LAYER,
                        "xdata": [{"app": "ARIADNE_P3B_TAIL"}],
                    },
                    {
                        "handle": "L1",
                        "dxf_name": "AcDbLine",
                        "layer": builder._LAYER,
                        "start": [1.0, 2.0, 0.0],
                    },
                    {
                        "handle": "L2",
                        "dxf_name": "AcDbLine",
                        "layer": builder._LAYER,
                        "start": [0.0, 0.0, 0.0],
                    },
                    {
                        "handle": "C1",
                        "dxf_name": "AcDbCircle",
                        "layer": builder._LAYER,
                    },
                ]
            }
            envelope = ran(operation, native_result, write_mode="read")
        else:
            envelope = ran(operation, {"created": True, "handle": "S1"},
                           path=chain_result.resolve(), sha256="d" * 64)
        (out_dir / "probe_result.json").write_text(
            json.dumps(envelope), encoding="utf-8"
        )
        return SimpleNamespace(returncode=0, stdout="", stderr="")

    monkeypatch.setattr(builder.subprocess, "run", fake_run)

    assert builder.run_chain(str(source)) == 0

    harvest_cmd = commands[1]
    assert harvest_cmd[harvest_cmd.index("--dwg") + 1] == str(chain_result.resolve())
    assert output.read_bytes() == chain_result.read_bytes()
    manifest = json.loads(manifest_path.read_text(encoding="utf-8"))
    assert manifest["steps"][0]["staged_result_sha256"] == "d" * 64


def test_run_chain_rejects_executed_success_without_receipt(tmp_path, monkeypatch):
    source = tmp_path / "source.dwg"
    source.write_bytes(b"source")
    run_dir = tmp_path / "run"
    monkeypatch.setattr(
        builder,
        "_CHAIN",
        [{"ref": "solid_a", "op": "write.entity.solid3d.primitive", "args": {}}],
    )
    monkeypatch.setattr(builder, "_REPO", str(tmp_path))
    monkeypatch.setattr(builder, "_RUN_DIR", str(run_dir))
    monkeypatch.setattr(builder, "_PROBE", str(tmp_path / "probe_reachability.py"))

    def fake_run(cmd, **kwargs):
        out_dir = Path(cmd[cmd.index("--out-dir") + 1])
        out_dir.mkdir(parents=True, exist_ok=True)
        (out_dir / "probe_result.json").write_text(
            json.dumps({"status": "ok", "executed": True, "result": {"handle": "S1"}}),
            encoding="utf-8",
        )
        return SimpleNamespace(returncode=0, stdout="", stderr="")

    monkeypatch.setattr(builder.subprocess, "run", fake_run)

    assert builder.run_chain(str(source)) == 1
