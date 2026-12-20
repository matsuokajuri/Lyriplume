"""Compiles the pixel shader of the app with the compiler that comes with Windows.

    python scripts/Build-Shader.py

Only needed after a change to SoftFocus.hlsl; the result, SoftFocus.ps, is in the repository.
"""

import ctypes
from ctypes import POINTER, byref, c_char_p, c_size_t, c_uint, c_void_p
from pathlib import Path

FOLDER = Path(__file__).resolve().parent.parent / "src" / "AppleMusicDesktopLyrics.App" / "Effects"


def contents(blob):
    """The bytes of an ID3DBlob: its methods 3 and 4 are GetBufferPointer and GetBufferSize."""
    methods = ctypes.cast(ctypes.cast(blob, POINTER(c_void_p))[0], POINTER(c_void_p))
    pointer = ctypes.WINFUNCTYPE(c_void_p, c_void_p)(methods[3])(blob)
    size = ctypes.WINFUNCTYPE(c_size_t, c_void_p)(methods[4])(blob)
    return ctypes.string_at(pointer, size)


def compile_shader(source, name):
    function = ctypes.WinDLL("d3dcompiler_47").D3DCompile
    function.argtypes = [
        c_char_p, c_size_t, c_char_p, c_void_p, c_void_p, c_char_p, c_char_p, c_uint, c_uint,
        POINTER(c_void_p), POINTER(c_void_p)]
    function.restype = ctypes.c_long
    code, errors = c_void_p(), c_void_p()
    result = function(source, len(source), name.encode(), None, None, b"main", b"ps_2_0", 0, 0, byref(code), byref(errors))
    if result < 0:
        raise SystemExit(contents(errors).decode(errors="replace") if errors else f"Error {result & 0xFFFFFFFF:#x}")
    return contents(code)


if __name__ == "__main__":
    shader = FOLDER / "SoftFocus.hlsl"
    result = compile_shader(shader.read_bytes(), shader.name)
    shader.with_suffix(".ps").write_bytes(result)
    print(f"{shader.with_suffix('.ps').name}: {len(result)} bytes")
