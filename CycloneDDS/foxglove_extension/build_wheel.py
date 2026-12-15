"""Build a platform wheel from the gateway payload in the UTXR .foxe."""

import argparse
import json
from pathlib import Path, PurePosixPath
import platform
import re
import subprocess
import sys
import sysconfig
from tempfile import TemporaryDirectory
from zipfile import ZipFile


ROOT = Path(__file__).resolve().parent
NAME = "utxr-foxglove-gateway"
MODULE = NAME.replace("-", "_")

# The DDS libraries use ctypes, so the wheel is platform-specific without a Python ABI.
SETUP = """\
from setuptools import Distribution, setup
from setuptools.command.bdist_wheel import bdist_wheel

class NativeDistribution(Distribution):
    def has_ext_modules(self):
        return True

class PlatformWheel(bdist_wheel):
    def get_tag(self):
        return "py3", "none", super().get_tag()[2]

setup(distclass=NativeDistribution, cmdclass={"bdist_wheel": PlatformWheel})
"""


def native_target():
    machine = platform.machine().lower()
    architecture = {"x86_64": "x64", "amd64": "x64", "aarch64": "arm64", "arm64": "arm64"}.get(machine)
    if sys.platform == "win32" and sysconfig.get_platform() == "win-amd64":
        return "win32-x64"
    if sys.platform in ("darwin", "linux") and architecture and sys.maxsize > 2**32 and not hasattr(sys, "getandroidapilevel"):
        return f"{sys.platform}-{architecture}"
    raise ValueError(f"No wheel target for {sysconfig.get_platform()}. On Windows use x64 Python.")


def stage(package, project, target):
    manifest = json.loads(package.read("package.json"))
    if (manifest["publisher"], manifest["name"]) != ("utxr", "utxr-playground"):
        raise ValueError("Expected a UTXR .foxe archive.")
    module = project / MODULE
    module.mkdir()
    (module / "__init__.py").write_text('"""UTXR DDS gateway for Foxglove."""\n', encoding="utf-8")
    (module / "__main__.py").write_text("from .gateway import main\n\nmain()\n", encoding="utf-8")
    for file in ("gateway.py", "gateway_messages.py", "xr_preview.py"):
        (module / file).write_bytes(package.read(f"gateway/{file}"))
    (module / "_dds.py").write_bytes(package.read("subscriber/bridge.py"))

    native = module / "native" / target
    native.mkdir(parents=True)
    relative_native = PurePosixPath("gateway/native", target)
    plugin, runtime = {
        "win32": ("cdds_plugin.dll", r"ddsc\.dll"),
        "darwin": ("libcdds_plugin.dylib", r"libddsc(?:\.\d+)*\.dylib"),
        "linux": ("libcdds_plugin.so", r"libddsc\.so(?:\.\d+)*"),
    }[sys.platform]
    runtime_files = []
    for entry in package.namelist():
        path = PurePosixPath(entry)
        if path.parent == relative_native and re.fullmatch(runtime, path.name):
            runtime_files.append(entry)
    plugin_entry = str(relative_native / plugin)
    if plugin_entry not in package.namelist() or not runtime_files:
        raise ValueError(f"The .foxe is missing the native libraries for {target}.")
    for entry in (plugin_entry, *runtime_files):
        (native / PurePosixPath(entry).name).write_bytes(package.read(entry))

    for source, name in (("LICENSE", "LICENSE"), ("licenses/CycloneDDS.txt", "LICENSE-CycloneDDS.txt")):
        (project / name).write_bytes(package.read(source))
    dependencies = package.read("gateway/requirements.txt").decode().splitlines()
    (project / "setup.py").write_text(SETUP, encoding="utf-8")
    (project / "pyproject.toml").write_text(f"""\
[build-system]
requires = ["setuptools>=77"]
build-backend = "setuptools.build_meta"

[project]
name = {json.dumps(NAME)}
version = {json.dumps(manifest['version'])}
description = "Bridge UTXR Cyclone DDS topics to Foxglove WebSocket"
requires-python = ">=3.10"
dependencies = {json.dumps(dependencies)}
license = "MIT AND (EPL-2.0 OR BSD-3-Clause)"
license-files = ["LICENSE*"]

[project.scripts]
{NAME} = "{MODULE}.gateway:main"

[tool.setuptools]
packages = ["{MODULE}"]

[tool.setuptools.package-data]
{MODULE} = ["native/{target}/*"]
""", encoding="utf-8")


def main():
    manifest = json.loads((ROOT / "package.json").read_text(encoding="utf-8"))
    default = ROOT / "dist" / f"{manifest['publisher']}.{manifest['name']}-{manifest['version']}.foxe"
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("archive", nargs="?", type=Path, default=default)
    args = parser.parse_args()
    try:
        target = native_target()
        with ZipFile(args.archive) as package, TemporaryDirectory(prefix="utxr-wheel-") as work:
            stage(package, Path(work), target)
            subprocess.run([sys.executable, "-m", "pip", "wheel", "--no-deps", "--wheel-dir", str(ROOT / "dist"),
                            work], check=True)
    except (KeyError, OSError, ValueError) as error:
        parser.exit(1, f"{error}\nBuild the .foxe with npm run package first.\n")
    except subprocess.CalledProcessError as error:
        raise SystemExit(error.returncode) from error


if __name__ == "__main__":
    main()
