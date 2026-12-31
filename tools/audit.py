"""Verify the export tree and all committed blobs, including deleted files."""
from pathlib import Path
import hashlib, json, re, subprocess

root=Path(__file__).resolve().parents[1]
known={a['sha256'] for p in (root/'assets').glob('*.manifest.json') for a in json.loads(p.read_text('utf8'))}
def inspect(name,data):
    if Path(name).suffix.lower() not in {'.py','.cs','.csproj','.props','.md','.txt','.xml','.config','.json','.sln'} and name not in {'.gitignore','.gitattributes'}:
        raise ValueError('Not an export file: '+name)
    if set(Path(name).parts)&{'bin','obj','build','.vs','.git','Logs','Data','Workshop','LocalMods'}:
        raise ValueError('Private directory: '+name)
    if hashlib.sha256(data).hexdigest() in known or data.startswith((b'MZ',b'PK\x03\x04',b'OggS',b'\x89PNG',b'\x1f\x8b')):
        raise ValueError('Game file or binary: '+name)
    text=data.decode('utf-8-sig')
    if '\0' in text or re.search(r'(?i)[a-z]:[\\/]users[\\/]|BEGIN \w+ PRIVATE KEY|github[_]pat_|data:\w+/\w+;base64,|[A-Za-z0-9+/]{300,}|\b(?:0x[0-9a-f]{2},\s*){50,}',text):
        raise ValueError('Check possible binary or private data: '+name)
def git(*args):
    return subprocess.check_output(['git',*args],cwd=root)
def files():
    for path in root.rglob('*'):
        if '.git' not in path.relative_to(root).parts and path.is_file():
            if path.is_symlink():
                raise ValueError('Unexpected symlink')
            yield path.relative_to(root).as_posix(),path.read_bytes()
tree=dict(files())
for p,data in tree.items():
    inspect(p,data)
print(len(tree),'text files inspected against',len(known),'fingerprints')
if (root/'.git').is_dir():
    if git('remote').strip() or git('rev-parse','--show-object-format').strip()!=b'sha1':
        raise ValueError('Expected an isolated SHA-1 repository')
    if set(git('ls-files','-z').decode().split('\0')[:-1])!=set(tree) or git('status','--porcelain'):
        raise ValueError('Index and tree must agree')
    entries=set()
    commits=git('rev-list','--all').splitlines()
    for commit in commits:
        for record in git('ls-tree','-r','-z',commit.decode()).split(b'\0')[:-1]:
            label,name=record.split(b'\t',1)
            mode,kind,oid=label.split()
            if mode not in (b'100644',b'100755') or kind!=b'blob':
                raise ValueError('Unexpected object '+name.decode())
            entries.add((oid,name.decode()))
    items=sorted(entries)
    proc=subprocess.run(['git','cat-file','--batch'],input=b''.join(oid+b'\n' for oid,p in items),cwd=root,stdout=subprocess.PIPE,check=True)
    pos=0
    for oid,p in items:
        end=proc.stdout.index(b'\n',pos)
        size=int(proc.stdout[pos:end].split()[-1])
        pos=end+1
        inspect(p,proc.stdout[pos:pos+size])
        pos+=size+1
    print(len(commits),'commits,',len(items),'historical entries inspected')
