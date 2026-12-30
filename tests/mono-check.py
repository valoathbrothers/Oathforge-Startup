"""Recheck the New Mods build under the game's standalone Mono library.
Use a disposable build directory with compiled tests, never a game profile.
Each suite runs in a separate Python process. No game launch, mods or cache.
"""
from ctypes import CDLL, POINTER, c_char_p as text, c_int, c_void_p as ptr
from hashlib import sha256
from pathlib import Path
import os
import subprocess
import sys

CASES = ("layout","therzie","events","reads","language","raft")


def run(name, output, fixture):
    out = Path(output).absolute()
    base = Path(fixture).absolute()
    core = base/'core'
    plugins = base/'plugins'
    game = Path(os.environ['ProgramFiles(x86)'])/'Steam/steamapps/common/Valheim'
    managed = game/'valheim_Data/Managed'
    runtime = game/'MonoBleedingEdge'
    mono = runtime/'EmbedRuntime/mono-2.0-bdwgc.dll'
    plugin = out/'OathforgeStartupPublic.dll'
    jotunn = plugins/'ValheimModding-Jotunn'
    raft = plugins/'zolantris-ValheimRAFT'
    paths = [managed,core]
    if name not in CASES:
        raise ValueError("Specify one of "+", ".join(CASES))
    if not base.is_dir() or not out.is_dir() or base in out.parents or base == out:
        raise ValueError('Use a separate, disposable test output folder')
    if sha256(plugin.read_bytes()).hexdigest().upper() != '801AEA8F1507CFD15E318AF04B1330D68755B71F8C7BB79A389D49DC07308EC7':
        raise ValueError("Recheck the selected DLL")
    common = [plugin,core,managed]
    if name=='raft':
        runner=out/'RaftFamilyTests.exe'
        paths.extend([jotunn,raft])
        inputs=[runner,*common,raft,'6.0.4',jotunn]
    elif name=='events':
        runner=out/'NotificationTests.exe'
        inputs=[runner,core,plugin]
    elif name=='language':
        runner=out/'AdaptiveLanguageTests.exe'
        inputs=[runner,*common]
    else:
        runner=out/('NewModsReads.exe' if name=='reads' else 'LayoutTests.exe')
        inputs=[runner,*common,plugins]
        if name=='therzie':
            inputs.append('Therzie')
    for p in [*paths,runner,plugin,plugins,mono]:
        if p.resolve(strict=True)!=p:
            raise ValueError('Indirect input')
    if sha256(mono.read_bytes()).hexdigest().upper()!='61FE54F7274AC8B607BC0598219BC1939664C558B03800BA54890E46C83268CF':
        raise ValueError('Runtime changed')
    for var in ('MONO_CFG_DIR','MONO_PATH','MONO_ENV_OPTIONS'):
        os.environ.pop(var,None)
    os.chdir(out)
    lib = CDLL(str(mono))
    def api(key,ret,*args):
        function = getattr(lib,'mono_'+key)
        function.restype, function.argtypes = ret,args
        return function
    def enc(p):return str(p).encode('utf8')
    api('set_dirs',None,text,text)(enc(managed),enc(runtime/'etc'))
    api('set_assemblies_path',None,text)(b';'.join(map(enc,paths)))
    api('config_parse',None,text)(None)
    domain = api('jit_init_version',ptr,text,text)(b'OathforgeOfflineStartup',b'v4.0.30319')
    if not domain:raise ValueError('Runtime unavailable')
    try:
        test = api('domain_assembly_open',ptr,ptr,text)(domain,enc(runner))
        if not test:raise ValueError('Test assembly unavailable')
        argv=(text*(len(inputs)+1))(*map(enc,inputs),None)
        return api('jit_exec',c_int,ptr,ptr,c_int,POINTER(text))(domain,test,len(inputs),argv)
    finally:
        api('jit_cleanup',None,ptr)(domain)

if __name__=='__main__':
    if len(sys.argv)!=4:
        raise SystemExit("Usage: mono-check.py all|SUITE BUILD_OUTPUT DISPOSABLE_BEPINEX_DIRECTORY")
    if sys.argv[1]=='all':
        for case in CASES:
            print("Mono",case,flush=True)
            subprocess.run([sys.executable,'-I','-B',str(Path(__file__).resolve()),case,*sys.argv[2:]],check=True)
        sys.exit(0)
    sys.exit(run(*sys.argv[1:]))
