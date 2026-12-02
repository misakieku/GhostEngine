#!/usr/bin/env python3
"""Locate baked GhostEngine shaders matching an NVIDIA Nsight / Aftermath DXIL shader hash."""

from __future__ import annotations

import argparse
import ctypes
import glob
import os
import struct
import sys
from pathlib import Path

AFTERMATH_API_VERSION = 0x000021B
AFTERMATH_RESULT_SUCCESS = 1
DXBC_MAGIC = b"DXBC"
DEFAULT_CACHE_DIR = Path(__file__).resolve().parent.parent / "src" / "Test" / "TestGame" / "obj" / "Release" / "net11.0" / "AssetCache"


class D3D12ShaderBytecode(ctypes.Structure):
    """Mirrors D3D12_SHADER_BYTECODE for GFSDK_Aftermath_GetShaderHash."""

    _fields_ = [
        ("pShaderBytecode", ctypes.c_void_p),
        ("BytecodeLength", ctypes.c_size_t),
    ]


def find_aftermath_dll(explicit_path: str | None) -> Path:
    """Locate GFSDK_Aftermath_Lib.x64.dll from an explicit path or Nsight installation."""
    if explicit_path:
        path = Path(explicit_path)
        if path.is_file():
            return path
        raise FileNotFoundError(f"Aftermath DLL not found: {path}")

    patterns = [
        r"C:\Program Files\NVIDIA Corporation\Nsight Graphics *\SDKs\NsightAftermathSDK\*\lib\x64\GFSDK_Aftermath_Lib.x64.dll",
        r"C:\Program Files\NVIDIA Corporation\Nsight Aftermath*\lib\x64\GFSDK_Aftermath_Lib.x64.dll",
    ]
    candidates: list[Path] = []
    for pattern in patterns:
        candidates.extend(Path(p) for p in glob.glob(pattern))

    if not candidates:
        raise FileNotFoundError(
            "Could not find GFSDK_Aftermath_Lib.x64.dll under NVIDIA Corporation. Pass --aftermath-dll explicitly."
        )

    candidates.sort(reverse=True)
    return candidates[0]


def load_get_shader_hash(dll_path: Path):
    """Load GFSDK_Aftermath_GetShaderHash from the Aftermath native library."""
    lib = ctypes.WinDLL(str(dll_path))
    func = lib.GFSDK_Aftermath_GetShaderHash
    func.argtypes = [ctypes.c_uint32, ctypes.POINTER(D3D12ShaderBytecode), ctypes.POINTER(ctypes.c_uint64)]
    func.restype = ctypes.c_uint32
    return func


def iter_dxbc_containers(data: bytes):
    """Yield (offset, blob_bytes) for every embedded DXBC/DXIL container inside a baked blob."""
    pos = 0
    while True:
        idx = data.find(DXBC_MAGIC, pos)
        if idx < 0 or idx + 32 > len(data):
            break

        version, total_size, _chunk_count = struct.unpack_from("<III", data, idx + 20)
        if version == 1 and 32 <= total_size <= len(data) - idx:
            yield idx, data[idx : idx + total_size]
            pos = idx + total_size
        else:
            pos = idx + 4


def parse_target_hash(hash_str: str) -> int:
    """Parse a hex shader hash string with or without 0x prefix."""
    normalized = hash_str.strip().lower()
    if normalized.startswith("0x"):
        normalized = normalized[2:]
    return int(normalized, 16)


def parse_args() -> argparse.Namespace:
    """Parse CLI arguments."""
    parser = argparse.ArgumentParser(description="Find GhostEngine baked shaders by Nsight/Aftermath shader hash.")
    parser.add_argument("hash", nargs="?", help="Hex shader hash from Nsight (for example 7A7DC3CE4624078 or 0x07A7DC3CE4624078).")
    parser.add_argument("--cache-dir", default=str(DEFAULT_CACHE_DIR), help="Baked AssetCache or Assets directory to scan.")
    parser.add_argument("--aftermath-dll", default=None, help="Optional path to GFSDK_Aftermath_Lib.x64.dll.")
    parser.add_argument("--list", action="store_true", help="List hashes for all embedded DXIL blobs.")
    args = parser.parse_args()
    if not args.list and not args.hash:
        parser.error("Provide a hex hash or --list.")
    return args


def main() -> int:
    """Entry point."""
    args = parse_args()
    cache_dir = Path(args.cache_dir)
    if not cache_dir.exists():
        print(f"Cache directory does not exist: {cache_dir}", file=sys.stderr)
        return 1

    dll_path = find_aftermath_dll(args.aftermath_dll)
    get_shader_hash = load_get_shader_hash(dll_path)
    target_hash = parse_target_hash(args.hash) if args.hash else None

    checked = 0
    matches = 0
    for root, _, files in os.walk(cache_dir):
        for name in files:
            if name.endswith(".deps"):
                continue
            file_path = Path(root) / name
            data = file_path.read_bytes()
            rel_path = file_path.relative_to(cache_dir)

            for blob_index, blob in enumerate(iter_dxbc_containers(data)):
                offset, blob_bytes = blob
                buf = (ctypes.c_ubyte * len(blob_bytes)).from_buffer_copy(blob_bytes)
                bytecode = D3D12ShaderBytecode(ctypes.addressof(buf), len(blob_bytes))
                out_hash = ctypes.c_uint64(0)
                result = get_shader_hash(AFTERMATH_API_VERSION, ctypes.byref(bytecode), ctypes.byref(out_hash))
                checked += 1
                if result != AFTERMATH_RESULT_SUCCESS:
                    print(f"Aftermath error 0x{result:08X} in {rel_path} blob={blob_index}", file=sys.stderr)
                    continue

                shader_hash = out_hash.value
                if args.list:
                    print(f"0x{shader_hash:016X} | {rel_path} | blob={blob_index} | offset=0x{offset:X} | size={len(blob_bytes)}")
                elif shader_hash == target_hash:
                    matches += 1
                    print(f"MATCH: {rel_path} | blob={blob_index} | offset=0x{offset:X} | size={len(blob_bytes)} | hash=0x{shader_hash:016X}")

    if not args.list:
        print(f"Checked {checked} DXIL blobs ({matches} match(es)) using {dll_path.name}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
