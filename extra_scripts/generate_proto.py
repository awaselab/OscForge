#!/usr/bin/env python3
from __future__ import annotations

import os
import shutil
import subprocess
from pathlib import Path

try:
    SCRIPT_PATH = Path(__file__).resolve()
except NameError:
    SCRIPT_PATH = (Path.cwd() / "extra_scripts" / "generate_proto.py").resolve()

ROOT = SCRIPT_PATH.parents[1]
PROTO_PATH = ROOT / "proto" / "osc_forge.proto"
CPP_OUT_DIR = ROOT / "src"
PYTHON_OUT_DIR = ROOT / "tools" / "generated"
VENV_BIN_DIR = ROOT / ".venv" / ("Scripts" if os.name == "nt" else "bin")

if not PROTO_PATH.exists():
    raise FileNotFoundError(f"Proto file not found: {PROTO_PATH}")

plugin_path = VENV_BIN_DIR / "protoc-gen-nanopb"
if not plugin_path.exists():
    plugin_candidate = shutil.which("protoc-gen-nanopb")
    if not plugin_candidate:
        raise RuntimeError(
            "protoc-gen-nanopb was not found. Run `uv sync --dev` before building."
        )
    plugin_path = Path(plugin_candidate)

python_executable = VENV_BIN_DIR / "python"
if not python_executable.exists():
    python_path = shutil.which("python3") or shutil.which("python")
    if not python_path:
        raise RuntimeError("Python interpreter not found for protobuf generation.")
    python_executable = Path(python_path)

PYTHON_OUT_DIR.mkdir(parents=True, exist_ok=True)

cmd = [
    str(python_executable),
    "-m",
    "grpc_tools.protoc",
    f"--plugin=protoc-gen-nanopb={plugin_path}",
    f"--nanopb_out={CPP_OUT_DIR}",
    f"--python_out={PYTHON_OUT_DIR}",
    f"-I{ROOT}",
    str(PROTO_PATH),
]

subprocess.check_call(cmd, cwd=str(ROOT))
print(f"Generated Nanopb files in {CPP_OUT_DIR}")
print(f"Generated Python protobuf files in {PYTHON_OUT_DIR}")
