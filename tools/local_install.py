"""Incremental, offline Classic deployment on Windows. No game code is executed."""
from contextlib import contextmanager
from datetime import datetime, timezone
from pathlib import Path, PureWindowsPath
import hashlib
import json
import os
import re
import shutil
import stat
import subprocess
import tempfile
import time
import xml.etree.ElementTree as ET
import zipfile

MANIFEST = "filelist.xml"
NAME = "Barotrauma Classic"


def require(condition, message):
    if not condition:
        raise ValueError(message)


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def read_json(path):
    return json.loads(path.read_bytes())


def check_path(name):
    for part in name.split("/"):
        require(part and not part.endswith((".", " ")) and
                not re.search(r'[\\:<>"|?*\x00-\x1f]', part) and
                not (os.path.isreserved(part) if hasattr(os.path, "isreserved")
                     else PureWindowsPath(part).is_reserved()), f"Unsafe file name {name!r}")


def validate_index(index):
    require(isinstance(index, dict) and MANIFEST in index, "Missing package inventory")
    for name, value in index.items():
        check_path(name)
        require(re.fullmatch("[a-f0-9]{64}", value), f"Invalid digest for {name}")
    require(len(set(n.casefold() for n in index)) == len(index), "Duplicate paths in inventory")
    return index


def plain(path):
    try:
        info = path.lstat()
    except FileNotFoundError:
        return
    require(not (getattr(info, "st_file_attributes", 0) & stat.FILE_ATTRIBUTE_REPARSE_POINT)
            and not stat.S_ISLNK(info.st_mode), f"Refusing linked path {path}")


def safe(root, name):
    check_path(name)
    current = root
    plain(current)
    for part in name.split("/"):
        current = current / part
        plain(current)
    require(root.resolve() in current.resolve().parents, f"Outside deployment root {current}")
    return current


def inventory(base):
    plain(base)
    result = {}
    if not base.exists():
        return result
    todo = [base]
    while todo:
        for path in todo.pop().iterdir():
            plain(path)
            if path.is_dir():
                todo.append(path)
            else:
                require(path.is_file(), f"Unexpected entry {path}")
                result[path.relative_to(base).as_posix()] = digest(path)
    return result


def ensure_closed(game, expected):
    require(os.name == "nt" and (game/"Barotrauma.exe").is_file() and
            (game/"Barotrauma.dll").is_file() and (game/"Content").is_dir(),
            "Use --game pointing to the Windows Barotrauma installation.")
    # Native processes and .NET-hosted instances. Fail closed if enumeration fails.
    program = Path(os.environ["SystemRoot"])/"System32/WindowsPowerShell/v1.0/powershell.exe"
    code = r"""
$ErrorActionPreference='Stop'
$names=(Get-Process).ProcessName
$busy=$names -contains 'Barotrauma' -or $names -contains 'DedicatedServer'
if (!$busy -and $names -contains 'dotnet') {
  $busy=Get-CimInstance Win32_Process -Filter "Name='dotnet.exe'" |
    Where-Object { !$_.CommandLine -or $_.CommandLine -match '(?i)(Barotrauma|DedicatedServer)\.dll\b' }
}
if ($busy) { 'BUSY' } else { [Reflection.AssemblyName]::GetAssemblyName((Join-Path $PWD 'Barotrauma.dll')).Version.ToString() }
"""
    value = subprocess.check_output([program, "-NoProfile", "-NonInteractive", "-Command", code],
                                    cwd=game, text=True, timeout=15).strip()
    require(value != "BUSY", "Close Barotrauma and DedicatedServer before local installation.")
    require(value == expected, f"Expected Barotrauma {expected}, found {value}")


def inspect_target(game, mod, item):
    local = safe(game, "LocalMods")
    target = safe(local, mod)
    if local.exists():
        for path in local.iterdir():
            if path == target or not path.is_dir():
                continue
            plain(path)
            xml = safe(path, MANIFEST)
            if xml.exists():
                other = ET.parse(xml).getroot()
                names = {other.get("name", "").casefold(), other.get("altnames", "").casefold()}
                require(other.get("steamworkshopid") != item and not
                        names.intersection({NAME.casefold(), "barotrauma legacy restoration"}),
                        f"Conflicting local package {path}")
    if target.exists() and any(target.iterdir()):
        xml = safe(target, MANIFEST)
        require(xml.is_file(), f"Unidentified existing directory {target}")
        old = ET.parse(xml).getroot()
        require(old.get("name") == NAME and old.get("steamworkshopid", "") in ("", "0", item),
                "Existing package identity differs")
        require(old.get("modversion"), "Installed filelist has no version")
        return target, old.get("modversion")
    return target, ""


def reference(folder, filename):
    # Both files are inside the same trusted release bundle. Hashes detect corruption.
    sums = {}
    for line in (folder/"SHA256SUMS.txt").read_text("utf-8-sig").splitlines():
        if line.strip():
            value, name = line.split(maxsplit=1)
            sums[name] = value
    path = folder / filename
    require(filename in sums and digest(path) == sums[filename], f"SHA-256 mismatch for {path}")
    return path


@contextmanager
def package(args, root, internal, mod, version, game_version, stamp):
    output = args.output.resolve() if args.output else root/"build"
    filename = f"BarotraumaClassic-{version}-Workshop.zip"
    release = f"BarotraumaClassic-Release-{version}"
    choices = [root/release, root]
    if not internal:
        choices.extend([root.parent, root.parent/release])
    if not args.output:
        for folder in choices:
            if not (folder/filename).is_file():
                continue
            zpath = reference(folder, filename)
            index = validate_index(read_json(reference(folder, "Evidence/Workshop.sha256.json")))
            with zipfile.ZipFile(zpath) as archive:
                files = [entry.filename for entry in archive.infolist() if not entry.is_dir()]
                require(len(files) == len(index) and set(files) == index.keys(), "ZIP inventory mismatch")
                print("Verified release", zpath)
                yield index, archive.read
                return
    require((output/stamp).is_file(),
            "No prepared full release. Supply the verified release bundle or --output with a full Release build.")
    state = read_json(output/stamp)
    require((state.get("owner"), state.get("version"), state.get("game"),
             state.get("legacy"), state.get("configuration")) == (mod, version, game_version, True, "Release"),
            "Expected a complete verified Release build with Legacy Restoration")
    index = validate_index(state["files"])
    base = safe(output, mod)
    require(inventory(base) == index, "Prepared files differ from their build stamp")
    print("Verified build", base)
    yield index, lambda name: (base/name).read_bytes()


def checked_read(read, index, name):
    data = read(name)
    require(hashlib.sha256(data).hexdigest() == index[name], f"Source mismatch for {name}")
    return data


def check_full(index, read, mod, version, game_version, item):
    required = {f"{p}/net8.0/{mod}Server.dll" for p in ("Windows", "Linux", "Mac")}
    required.add(f"Windows/net8.0/{mod}Client.dll")
    require({n for n in index if n.lower().endswith((".dll", ".exe"))} == required,
            "Incomplete or unexpected binaries")
    for name in ("UI/UI_Atlas.png", "sound_manifest.xml", "sprite_manifest.xml"):
        require("Content/Legacy/"+name in index, f"Missing Legacy resource {name}")
    require(any(n.startswith("Content/Submarines/Legacy/") and n.endswith(".sub") for n in index),
            "No historical submarines")
    xml = ET.fromstring(checked_read(read, index, MANIFEST))
    require(xml.tag == "contentpackage" and xml.get("name") == NAME and
            xml.get("modversion") == version and xml.get("gameversion") == game_version and
            xml.get("steamworkshopid") == item, "Release identity or version mismatch")
    known = {n.casefold() for n in index}
    for node in xml.iter():
        path = node.get("file", "").replace("\\", "/")
        if path.lower().startswith("%moddir%/"):
            require(path[9:].casefold() in known, f"Missing filelist reference {path}")


def previous(root, records, item, old, before):
    if not before:
        return {}
    candidates = []
    if records.exists():
        candidates.extend(sorted(records.glob("*/installed.json"), reverse=True))
    if re.fullmatch(r"\d+(?:\.\d+){1,3}", old):
        candidates.append(root/f"BarotraumaClassic-Release-{old}/Evidence/Workshop.sha256.json")
    candidates.append(root/"Published-Workshop"/item/"author.json")
    for path in candidates:
        if path.is_file():
            index = validate_index(read_json(path))
            if index[MANIFEST] == before[MANIFEST]:
                print("Prior manifest matched", path)
                return index
    return {}


def plan(before, index, prior):
    changed = {n for n in index if before.get(n) != index[n]}
    obsolete = {n for n in prior.keys() - index.keys() if n in before and before[n] == prior[n]}
    for name in changed & before.keys():
        if prior:
            require(before[name] == prior.get(name), f"Local edit conflicts with update: {name}")
        else:
            require(name == MANIFEST or name.lower().endswith(".dll"),
                    f"No verified prior hash for changed resource {name}. Preserve local changes first.")
    extras = before.keys() - index.keys() - obsolete
    for name in extras:
        require(not name.lower().endswith((".dll", ".exe")), f"Unmanaged binary present: {name}")
    desired = dict(index)
    desired.update({n: before[n] for n in extras})
    require(len({n.casefold() for n in desired}) == len(desired), "Conflicting file names")
    print(f"Update {len(changed & before.keys())}, add {len(changed-before.keys())}, "
          f"remove {len(obsolete)}, unchanged {len(index)-len(changed)}, preserve extras {len(extras)}")
    return desired


def save(path, data):
    path.write_text(json.dumps(data, indent=2, sort_keys=True) + "\n", encoding="utf-8")


def replace_file(path, data):
    path.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.NamedTemporaryFile(dir=path.parent, delete=False, prefix=".classic-", suffix=".tmp") as f:
        temp = Path(f.name)
        try:
            f.write(data)
            f.flush()
            os.fsync(f.fileno())
        except BaseException:
            f.close()
            temp.unlink(missing_ok=True)
            raise
    try:
        temp.replace(path)
    finally:
        temp.unlink(missing_ok=True)


def apply_delta(target, before, desired, read, receipt, guard, dry_run, verbose):
    change = sorted((n for n in before.keys() | desired.keys() if before.get(n) != desired.get(n)),
                    key=lambda n: (n == MANIFEST, n))
    backup = receipt/"previous"
    for name in change:
        dest = safe(target, name)
        if name in before:
            require(dest.stat().st_nlink == 1, f"Hard-linked destination {dest}")
        else:
            require(not dest.exists(), f"Destination already exists {dest}")
        if verbose or dry_run:
            print("-" if name not in desired else "+" if name not in before else "~", name)
    if not change:
        print("Already verified. Nothing to write.")
        return False
    if dry_run:
        for name in change:
            if name in desired:
                checked_read(read, desired, name)
        print("Dry run complete. No writes.")
        return False

    receipt.mkdir(parents=True, exist_ok=False)
    save(receipt/"before.json", before)
    save(receipt/"after.json", desired)
    for name in change:
        if name in before:
            copy = safe(backup, name)
            copy.parent.mkdir(parents=True, exist_ok=True)
            shutil.copy2(safe(target, name), copy)
            require(digest(copy) == before[name], f"Rollback backup mismatch: {name}")
    print("Verified rollback delta", receipt, flush=True)
    guard()
    applied = []
    try:
        for name in change:
            dest = safe(target, name)
            expected = before.get(name)
            current = digest(dest) if dest.exists() else None
            require(current == expected, f"Destination changed during deployment: {dest}")
            if name in desired:
                replace_file(dest, checked_read(read, desired, name))
            else:
                dest.unlink()
            applied.append(name)
        require(inventory(target) == desired, "Installed file SHA-256 inventory differs")
        print("All", len(desired), "destination files verified by SHA-256")
    except BaseException:
        for name in reversed(applied):
            dest = safe(target, name)
            require((digest(dest) if dest.exists() else None) == desired.get(name),
                    f"Concurrent edit: recover manually from {receipt}")
            if name in before:
                replace_file(dest, checked_read(lambda n: safe(backup, n).read_bytes(), before, name))
            else:
                dest.unlink()
        require(inventory(target) == before, f"Recovery incomplete. Preserve {receipt}")
        print("Restored and verified the previous files.")
        raise
    return True


def deploy(args, game, workspace, internal, mod, version, game_version, item, stamp):
    started = time.monotonic()
    guard = lambda: ensure_closed(game, game_version)
    guard()
    target, old = inspect_target(game, mod, item)
    print("Barotrauma", game_version, "target", target, "installed", old or "(none)", flush=True)
    records = safe(workspace, "LocalDeployments" if internal else ".classic-deployments")
    require(game != records and game not in records.parents, "Keep receipts outside the game")
    receipt = records/datetime.now(timezone.utc).strftime("%Y%m%dT%H%M%S-%fZ")
    before = inventory(target)
    options = dict(guard=guard, dry_run=args.dry_run, verbose=args.verbose)
    if args.rollback:
        record = args.rollback.resolve(strict=True)
        require(record.parent == records and (record/"installed.json").is_file(),
                "Select a successful installation receipt in the local deployment directory")
        require(before == read_json(record/"after.json"), "Changes since installation. Rollback stopped.")
        original = read_json(record/"before.json")
        if original:
            validate_index(original)
        restored = apply_delta(target, before, original, lambda n: safe(record/"previous", n).read_bytes(),
                               receipt, **options)
        if restored:
            print("Rolled back", target)
    else:
        require(not old or re.fullmatch(r"\d+(?:\.\d+){1,3}", old) and
                tuple(map(int, old.split("."))) <= tuple(map(int, version.split("."))),
                f"Refusing downgrade or unknown installed version {old}")
        with package(args, workspace, internal, mod, version, game_version, stamp) as (index, read):
            check_full(index, read, mod, version, game_version, item)
            prior = previous(workspace, records, item, old, before)
            desired = plan(before, index, prior)
            print("Full Classic", version, "Workshop ID", item, "managed files", len(index))
            if apply_delta(target, before, desired, read, receipt, **options):
                save(receipt/"installed.json", index)
                print("Installed", version, "at", target)
    print(f"Elapsed {time.monotonic()-started:.2f} s")
