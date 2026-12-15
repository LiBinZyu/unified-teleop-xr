import { mkdir, readdir, readFile, writeFile } from "node:fs/promises";
import { dirname, resolve } from "node:path";
import { fileURLToPath } from "node:url";

import { build } from "esbuild";
import { zipSync } from "fflate";

const root = dirname(fileURLToPath(import.meta.url));
const manifestFile = await readFile(resolve(root, "package.json"));
const manifest = JSON.parse(manifestFile.toString());
const entry = manifest.main.replace(/^\.\//, "");
const targets = {
  "win32-x64": ["cdds_plugin.dll", /^ddsc\.dll$/],
  "darwin-x64": ["libcdds_plugin.dylib", /^libddsc(?:\.\d+)*\.dylib$/],
  "darwin-arm64": ["libcdds_plugin.dylib", /^libddsc(?:\.\d+)*\.dylib$/],
  "linux-x64": ["libcdds_plugin.so", /^libddsc\.so(?:\.\d+)*$/],
  "linux-arm64": ["libcdds_plugin.so", /^libddsc\.so(?:\.\d+)*$/],
};
const defaultWindows = resolve(root, "../../Assets/CycloneDDS/Plugins/Windows/x86_64");

function matchesTarget(library, target) {
  if (target === "win32-x64") {
    if (library.length < 64 || library.toString("ascii", 0, 2) !== "MZ") return false;
    const header = library.readUInt32LE(60);
    return header + 6 <= library.length && library.readUInt32LE(header) === 0x4550 &&
      library.readUInt16LE(header + 4) === 0x8664;
  }
  const arm64 = target.endsWith("-arm64");
  if (target.startsWith("linux-")) {
    return library.length >= 20 && library.readUInt32BE(0) === 0x7f454c46 &&
      library[4] === 2 && library[5] === 1 && library.readUInt16LE(18) === (arm64 ? 183 : 62);
  }
  return library.length >= 8 && library.readUInt32LE(0) === 0xfeedfacf &&
    library.readUInt32LE(4) === (arm64 ? 0x0100000c : 0x01000007);
}

const nativeFiles = {};
for (const [target, [plugin, runtimeName]] of Object.entries(targets)) {
  let directory = resolve(root, "native-package", target);
  let names = await readdir(directory).catch((error) => {
    if (error.code === "ENOENT") return undefined;
    throw error;
  });
  if (names == undefined && target === "win32-x64") {
    directory = defaultWindows;
    names = await readdir(directory);
  }
  if (names == undefined) continue;
  const runtime = names.filter((name) => runtimeName.test(name)).sort();
  if (!names.includes(plugin) || runtime.length === 0) {
    throw new Error(`${directory} must contain ${plugin} and its Cyclone DDS runtime.`);
  }
  for (const name of [plugin, ...runtime]) {
    const library = await readFile(resolve(directory, name));
    if (!matchesTarget(library, target)) {
      throw new Error(`${name} is not a ${target} native library.`);
    }
    nativeFiles[`gateway/native/${target}/${name}`] = library;
  }
}

const bundle = await build({
  absWorkingDir: root,
  entryPoints: ["src/index.ts"],
  outfile: entry,
  bundle: true,
  platform: "browser",
  target: "es2022",
  format: "cjs",
  write: false,
});

const [script] = bundle.outputFiles;
await mkdir(dirname(resolve(root, entry)), { recursive: true });
await writeFile(resolve(root, entry), script.contents);

const archive = zipSync({
  "package.json": manifestFile,
  "README.md": await readFile(resolve(root, "README.md")),
  "CHANGELOG.md": await readFile(resolve(root, "CHANGELOG.md")),
  "LICENSE": await readFile(resolve(root, "../../LICENSE")),
  "licenses/CycloneDDS.txt": await readFile(resolve(root, "licenses/CycloneDDS.txt")),
  "gateway/gateway.py": await readFile(resolve(root, "gateway.py")),
  "gateway/gateway_messages.py": await readFile(resolve(root, "gateway_messages.py")),
  "gateway/xr_preview.py": await readFile(resolve(root, "xr_preview.py")),
  "gateway/requirements.txt": await readFile(resolve(root, "gateway-requirements.txt")),
  "subscriber/bridge.py": await readFile(resolve(root, "../subscriber/bridge.py")),
  [entry]: script.contents,
  ...nativeFiles,
}, { mtime: new Date(2025, 0, 1) });
const output = resolve(root, "dist", `${manifest.publisher}.${manifest.name}-${manifest.version}.foxe`);
await writeFile(output, archive);
console.log(output);
