"""Build the standalone Classic plugin and import only local assets."""
from pathlib import Path
import argparse, copy, hashlib, json, os, re, shutil, subprocess, sys, tempfile, uuid
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parent
INTERNAL = ROOT.name == "Portable" and not (ROOT / "Source/BuildData.props").exists()
SOURCE_ROOT = ROOT.parent / "BarotraumaLegacyRestoration" if INTERNAL else ROOT
PROPS = ET.parse(SOURCE_ROOT / "Source/BuildData.props")
MOD = PROPS.findtext("PropertyGroup/ModName")
VERSION = PROPS.findtext("PropertyGroup/ModVersion")
GAME = PROPS.findtext("PropertyGroup/GameVersion")
PROFILES = {"Hybrid": ("Hybrid", "1"), "Hybrid-Gentle": ("Hybrid", "0.55"), "Vanilla": ("Vanilla", "1")}
STAMP = ".classic-build.json"
WORKSHOP_ID = "3865853486"

def spec(name):
    return json.loads((ROOT / "assets" / (name + ".json")).read_text("utf8"))

def digest(p):
    with p.open("rb") as f:
        return hashlib.file_digest(f, "sha256").hexdigest()

def inventory(base):
    return {f.relative_to(base).as_posix():digest(f) for f in sorted(base.rglob("*")) if f.is_file()}

def detect():
    import winreg
    roots = [Path(os.getenv("ProgramFiles(x86)", "Program Files (x86)")) / "Steam"]
    for hive,key,value in [(winreg.HKEY_CURRENT_USER,r"Software\Valve\Steam","SteamPath"),
                           (winreg.HKEY_LOCAL_MACHINE,r"SOFTWARE\WOW6432Node\Valve\Steam","InstallPath"),
                           (winreg.HKEY_LOCAL_MACHINE,r"SOFTWARE\Valve\Steam","InstallPath")]:
        try:
            with winreg.OpenKey(hive, key) as reg:
                roots.append(Path(winreg.QueryValueEx(reg,value)[0]))
        except OSError:
            pass
    for root in roots.copy():
        vdf = root / "steamapps/libraryfolders.vdf"
        if vdf.exists():
            roots.extend(Path(p.replace("\\\\","\\")) for p in re.findall(
                r'"(?:path|\d+)"\s*"([^"]+)"', vdf.read_text("utf-8-sig"),re.I))
    for root in roots:
        app = root / "steamapps"
        manifest = app / "appmanifest_602960.acf"
        folder = "Barotrauma"
        if manifest.is_file():
            match = re.search(r'"installdir"\s*"([^"]+)"', manifest.read_text("utf-8-sig"),re.I)
            if match:
                folder = match[1]
        if (app / "common" / folder / "Barotrauma.dll").is_file():
            return (app / "common" / folder).resolve()
    raise ValueError('Steam installation not found. Run python build.py --game "<Barotrauma>" --legacy "<Legacy>"')

def historical(p):
    for sub in [".","Content","BarotraumaShared/Content","Barotrauma/BarotraumaShared/Content","bin/ReleaseWindows/Content"]:
        c = (p / sub).resolve()
        if c.name.lower()=="content" and (c/"Items").is_dir():
            return c
    raise ValueError(f"No Legacy Content/Items under {p}. Pass --legacy pointing to the compatible tree or use --no-legacy.")

def run(cmd, cwd, verbose):
    if verbose:
        print(subprocess.list2cmdline([str(i) for i in cmd]),flush=True)
    subprocess.run(cmd, check=True, cwd=cwd, env={**os.environ,"DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE":"true",
                   "DOTNET_CLI_TELEMETRY_OPTOUT":"1"})

def check_inputs(game, legacy, code):
    if not shutil.which("dotnet") or (not code and not shutil.which("ffmpeg")):
        raise ValueError("Install a .NET SDK with net8.0 targeting packs and FFmpeg with libvorbis (package builds).")
    issues, inputs = [], {}
    for family,base in [("modern",game),("legacy",legacy.parent if legacy else None)]:
        if not base:
            continue
        for item in spec(family+".manifest"):
            if not legacy and item["transform"]!="reference":
                continue
            path = base / item["source"]
            if not path.is_file() and not item["required"]:
                continue
            if not path.is_file() or digest(path)!=item["sha256"]:
                issues.append(("Missing " if not path.is_file() else "Incompatible ")+str(path))
            else:
                inputs[family+"/"+item["source"]]=item["sha256"]
    if issues:
        raise ValueError("\n".join(issues)+f"\nRestore matching Barotrauma {GAME} and Legacy files, including Submarines beside Content. Check --game and --legacy.")
    return inputs

def compile_tool(folder, target, game, cfg, verbose):
    args = ["dotnet","build",folder,"-c",cfg,"-p:NuGetAudit=false","--nologo","-v:n" if verbose else "-v:q"]
    if target:
        args += ["-o",target]
    if game:
        args += ["-p:BarotraumaDir="+str(game)]
    run(args, folder.parent, verbose)

def binaries(stage, result, game, cfg, verbose):
    for side in ("Client","Server"):
        stem=MOD+side
        compile_tool(stage/"Source"/(side+"Project")/(stem+".csproj"),None,game,cfg,verbose)
        for platform in (["Windows"] if side=="Client" else ["Windows","Linux","Mac"]):
            folder=result/platform/"net8.0"
            folder.mkdir(parents=True,exist_ok=True)
            shutil.copyfile(stage/"Windows/net8.0"/(stem+".dll"),folder/(stem+".dll"))

def equipment(stage, result, verbose):
    app=stage/"equipment-bin"
    compile_tool(stage/"tools/Equipment",app,None,"Release",verbose)
    temp=stage/"draw"
    temp.mkdir()
    run(["dotnet",app/"Equipment.dll",temp/"Content"],temp,verbose)
    run([sys.executable,stage/"tools/foley.py",temp/"Content/Diving"],temp,verbose)
    for path in spec("equipment"):
        shutil.copyfile(temp/path,result/path)

def characters(game,result):
    for target,recipe in spec("characters").items():
        sources=[list(ET.parse(game/path).iter()) for path in recipe["inputs"]]
        def make(r):
            if "from" in r:
                j,i=r["from"]
                n=sources[j][i]
                if r.get("whole"):
                    return copy.deepcopy(n)
                out=ET.Element(r.get("as",n.tag),n.attrib)
            else:
                out=ET.Element(r["as"])
            for attr in r.get("remove",[]):
                del out.attrib[attr]
            out.attrib.update(r.get("set",{}))
            out.extend(make(child) for child in r.get("children",[]))
            return out
        path=result/target
        path.parent.mkdir(parents=True,exist_ok=True)
        root=make(recipe["root"])
        ET.indent(root)
        ET.ElementTree(root).write(path,encoding="utf-8",xml_declaration=True)

def art(stage,game,legacy,verbose):
    app=stage/"pipe"
    tool=stage/"Source/Tools/LegacyAssetPipeline"
    compile_tool(tool,app,None,"Release",verbose)
    raw=stage/"primary"
    for name in ("MaterialCatalog.xml","SurfaceLibrary.xml"):
        dest=raw/"Source/Tools/LegacyAssetPipeline"/name
        dest.parent.mkdir(parents=True,exist_ok=True)
        shutil.copyfile(tool/name,dest)
    base=["dotnet",app/"LegacyAssetPipeline.dll"]
    paths=[legacy,game/"Content",raw]
    run(base+paths+["--classic-import"],stage,verbose)
    for profile,(mode,strength) in PROFILES.items():
        run(base+["--art-profile",mode]+paths+[stage/("images-"+profile),stage/("proof-"+profile),
            "--cache-only","--intensity="+strength],stage,verbose)
    return raw

def restore(raw,result,game,legacy):
    for rel in spec("products"):
        src=raw/rel
        if not src.is_file() and src.name in ("WindowIcon.bmp","WindowIcon.ico") and not (legacy.parent/"Icon.ico").is_file():
            continue
        dst=result/rel
        dst.parent.mkdir(parents=True,exist_ok=True)
        shutil.copyfile(src,dst)
    for entry in spec("legacy.manifest"):
        if entry["transform"]=="copy":
            dst=result/entry["target"]
            dst.parent.mkdir(parents=True,exist_ok=True)
            shutil.copyfile(legacy.parent/entry["source"],dst)
    characters(game,result)
    for profile in PROFILES:
        source=raw.parent/("images-"+profile)
        dest=result/"Content/ArtProfiles"/profile
        dest.mkdir(parents=True)
        shutil.copyfile(source/"index.xml",dest/"index.xml")
        for entry in ET.parse(source/"index.xml").iter("Atlas"):
            path=entry.get("file")
            if digest(source/path)!=entry.get("sha") or digest(result/entry.get("target"))!=entry.get("baseSha"):
                raise ValueError("Profile mismatch: "+path)
            shutil.copyfile(source/path,dest/path)

def metadata(result,legacy):
    root=ET.parse(ROOT/"filelist.xml").getroot()
    root.set("modversion",VERSION)
    root.set("gameversion",GAME)
    if legacy:
        root.set("steamworkshopid",WORKSHOP_ID)
    if not legacy:
        for x in list(root):
            if x.tag=="FileGroup" or any("/Content/"+s+"/" in x.get("file","") for s in ("UniqueLegacy","ContentRestoration","Submarines")):
                root.remove(x)
    ET.indent(root)
    ET.ElementTree(root).write(result/"filelist.xml",encoding="utf-8",xml_declaration=True)
    shutil.copyfile(ROOT/"NOTICE.txt",result/"NOTICE.txt")
    for p in (ROOT/"Content").rglob("*.xml"):
        rel=p.relative_to(ROOT)
        if legacy or rel.parts[1] not in ("UniqueLegacy","ContentRestoration"):
            (result/rel).parent.mkdir(exist_ok=True,parents=True)
            shutil.copyfile(p,result/rel)
    run([sys.executable, ROOT/"tools/exertion.py", result/"Content/Ocean/Exertion.png"],result,False)

def verify(result):
    missing=set()
    for path in result.rglob("*.xml"):
        for n in ET.parse(path).iter():
            for k,val in n.items():
                if val.lower().startswith("%moddir%/") and not (result/val[9:]).exists():
                    missing.add(val)
                if k=="legacyPath" and not (result/"Content/Legacy"/val).is_file():
                    missing.add(val)
    if missing:
        raise ValueError("Broken XML references: "+", ".join(sorted(missing)))

def parse():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--version",action="version",version=VERSION)
    parser.add_argument("--game",type=Path)
    group=parser.add_mutually_exclusive_group()
    group.add_argument("--legacy",type=Path)
    group.add_argument("--no-legacy",action="store_true")
    group.add_argument("--code-only",action="store_true")
    group.add_argument("--install",action="store_true",help="Verify and incrementally install a prepared full Release in LocalMods")
    group.add_argument("--rollback",type=Path,metavar="RECEIPT",help="Restore a verified local deployment delta")
    parser.add_argument("--package",choices=["workshop"],default="workshop")
    parser.add_argument("--output",type=Path)
    parser.add_argument("--configuration",choices=["Debug","Release"],default="Release")
    for flag in ["clean","check","dry-run","verbose"]:
        parser.add_argument("--"+flag,action="store_true")
    opts=parser.parse_args()
    if opts.install or opts.rollback:
        if opts.clean or opts.check or opts.configuration!="Release" or (opts.rollback and opts.output):
            parser.error("Deployment requires Release and cannot clean, check or rebuild.")
    elif not (opts.clean or opts.no_legacy or opts.code_only or opts.legacy):
        parser.error("Choose --install, --legacy <directory>, --no-legacy or --code-only")
    return opts

def main():
    args=parse()
    if args.install or args.rollback:
        sys.dont_write_bytecode=True
        sys.path.insert(0,str(ROOT/"tools"))
        from local_install import deploy
        game=args.game.resolve() if args.game else detect()
        workspace=ROOT.parents[1] if INTERNAL else ROOT
        deploy(args,game,workspace,INTERNAL,MOD,VERSION,GAME,WORKSHOP_ID,STAMP)
        return
    if INTERNAL:
        raise ValueError("For compilation use export_sources.py and run build.py in the exported source tree.")
    out=(args.output or ROOT/"build").resolve()
    marker=out/STAMP
    if out==ROOT or out in ROOT.parents or (out.exists() and not out.is_dir()):
        raise ValueError("Unsafe output location")
    state=json.loads(marker.read_text("utf8")) if marker.is_file() else {}
    if out.exists() and any(out.iterdir()) and (state.get("owner")!=MOD or any(x.name not in (MOD,STAMP) for x in out.iterdir())):
        raise ValueError("Use a dedicated empty output directory.")
    current=out/MOD
    if current.is_symlink() or current.resolve().parent!=out:
        raise ValueError("Unsafe output link")
    if args.clean:
        if state and not args.dry_run:
            if inventory(current)!=state["files"]:
                raise ValueError("Output modified. Preserve your changes before cleaning.")
            shutil.rmtree(current)
            marker.unlink()
        return
    game=args.game.resolve() if args.game else detect()
    legacy=historical(args.legacy) if args.legacy else None
    if any(x and (out==x or x in out.parents or out in x.parents) for x in (game,legacy.parent if legacy else None)):
        raise ValueError("Keep build output separate from game files")
    print("Classic",VERSION,"game",game,"Legacy",legacy,"output",current,flush=True)
    inputs=check_inputs(game,legacy,args.code_only)
    if args.dry_run or args.check:
        print("Validated",len(inputs),"local inputs. No output written.")
        return
    for name in ["Source","tools","assets","Content","filelist.xml","NOTICE.txt","build.py","NuGet.Config"]:
        p=ROOT/name
        inputs[name]=inventory(p) if p.is_dir() else digest(p)
    key=hashlib.sha256(json.dumps([inputs,args.code_only,args.configuration],sort_keys=True).encode()).hexdigest()
    if state:
        if state["files"]!=inventory(current):
            raise ValueError("Existing output changed. Use a new --output.")
        if state["key"]==key:
            print("Verified cached output")
            return
    out.mkdir(exist_ok=True,parents=True)
    with tempfile.TemporaryDirectory(dir=out,prefix="work-") as work:
        stage=Path(work)
        result=stage/MOD
        for name in ["Source","tools"]:
            shutil.copytree(ROOT/name,stage/name,ignore=shutil.ignore_patterns("bin","obj","__pycache__"))
        shutil.copyfile(ROOT/"NuGet.Config",stage/"NuGet.Config")
        binaries(stage,result,game,args.configuration,args.verbose)
        if not args.code_only:
            metadata(result,legacy)
            equipment(stage,result,args.verbose)
            if legacy:
                restore(art(stage,game,legacy,args.verbose),result,game,legacy)
            verify(result)
        stamp=stage/STAMP
        stamp.write_text(json.dumps(dict(owner=MOD,key=key,files=inventory(result),
            version=VERSION,game=GAME,legacy=bool(legacy),configuration=args.configuration),indent=2),"utf8")
        old=stage/"previous"
        if state:
            current.rename(old)
        try:
            result.rename(current)
            stamp.replace(marker)
        except OSError:
            if current.exists():
                current.rename(result)
            if state:
                old.rename(current)
            raise
    print("Built",current)

if __name__=="__main__":
    try:
        main()
    except (ValueError,OSError,ET.ParseError,subprocess.CalledProcessError) as error:
        sys.exit("Build failed: "+str(error))
