"""Standalone Mono checks. Use 'all' for isolated, sequential processes."""
from ctypes import CDLL, POINTER, c_char_p as text, c_int, c_void_p as ptr
from hashlib import sha256
from pathlib import Path
import os
import subprocess
import sys

def run(name):
    here = Path(__file__).resolve().parents[1]
    out = here/'build'
    core = Path(os.environ['BEPINEX_CORE']).resolve(strict=True)
    cache = Path(os.environ['APPDATA'])/'Thunderstore Mod Manager/DataFolder/Valheim/cache'
    game = Path(os.environ['ProgramFiles(x86)'])/'Steam/steamapps/common/Valheim'
    managed = game/'valheim_Data/Managed'
    runtime = game/'MonoBleedingEdge'
    mono = runtime/'EmbedRuntime/mono-2.0-bdwgc.dll'
    plugin = out/'OathforgeStartupPublic.dll'
    jotunn = cache/'ValheimModding-Jotunn/2.30.3/plugins'
    if name not in ('5.1.4','6.0.4','settings','language','timers'):
        raise ValueError('Expected RAFT 5.1.4, 6.0.4, settings, language or timers')
    runner = out/('TherzieTests.exe' if name=='settings' else 'RaftFamilyTests.exe')
    paths = [managed,core,jotunn]
    inputs = [runner,plugin,core,managed]
    if name=='timers':
        runner=out/'ItemHookTests.exe'
        paths=[managed,core]
        load=cache/'sighsorry-LoadTimeProfiler/1.3.7/patchers/LoadTimeProfiler.dll'
        vm=cache/'BarryWhite-ValPerfMonitor/1.6.1/plugins/ValPerfMonitor.dll'
        for path,digest in [
            (load,'DA8919E02A7D60EBF7590D7222FA80F4A47DAE7313E12338C7406DFE6E293069'),
            (vm,'328B114E1B86022CA2ADC60ACF3B4BDD7A5C64B76DC7F3F3A5763E03552A2C87')]:
            if path.resolve(strict=True)!=path or sha256(path.read_bytes()).hexdigest().upper()!=digest:
                raise ValueError('Timer test input changed')
        inputs=[runner,plugin,core,managed,load,vm]
    elif name=='language':
        runner=out/'AdaptiveLanguageTests.exe'
        inputs[0]=runner
        paths=[managed,core]
    elif name=='settings':
        paths.append(cache/'Therzie-TherzieLibrary/1.0.2')
        inputs.append(cache)
    else:
        paths.append(cache/'zolantris-ValheimRAFT'/name/'plugins')
        inputs.extend([paths[-1],name,jotunn])
    for p in [*paths,runner,plugin,mono]:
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
    if sys.argv[1]=='all':
        for case in ('5.1.4','6.0.4','settings','language','timers'):
            subprocess.run([sys.executable,'-I','-B',str(Path(__file__).resolve()),case],check=True)
        sys.exit(0)
    sys.exit(run(sys.argv[1]))
