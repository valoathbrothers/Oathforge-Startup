// Only synthetic methods are patched in this short-lived desktop process.
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Threading;
using BepInEx;
using HarmonyLib;
static class NamesCases
{
    static int Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve+=(s,ev)=>{
            var file=new AssemblyName(ev.Name).Name+".dll";
            foreach(string root in new[]{args[1],args[2]})
            {
                var full=Path.Combine(root,file);
                if(File.Exists(full))return Assembly.LoadFrom(full);
            }
            return null;
        };
        try
        {
            Suite.Run(Assembly.LoadFrom(args[0]));
            Console.WriteLine("Jotunn source guard checks passed "+Suite.Checks);
            int was=Suite.Checks;
            Suite.Discovery(Assembly.LoadFrom(args[0]));
            Console.WriteLine("Discovery handoff checks passed "+(Suite.Checks-was));
            was=Suite.Checks;
            Suite.RealDiscovery(Assembly.LoadFrom(args[0]));
            Console.WriteLine("Live query wrapper checks passed "+(Suite.Checks-was));
            was=Suite.Checks;
            Suite.Emission(Assembly.LoadFrom(args[0]));
            Console.WriteLine("Emitter ownership checks passed "+(Suite.Checks-was));
            was=Suite.Checks;
            Suite.BranchChecks(Assembly.LoadFrom(args[0]));
            Console.WriteLine("Rebuilt branch checks passed "+(Suite.Checks-was));
            return 0;
        }
        catch(Exception e){Console.Error.WriteLine(e);return 1;}
    }
    static class Suite
    {
        // Exercise the real two prefixes on a disposable pair of stand-ins.
        // Neither the engine nor any of MonoMod's methods are patched here.
        static int innerRuns,outerRuns,overrides;
        [MethodImpl(MethodImplOptions.NoInlining)]
        static object Inner(ILGenerator gen,object[] args){++innerRuns;return "regular";}
        [MethodImpl(MethodImplOptions.NoInlining)]
        static object Outer(ILGenerator gen,OpCode op,object value)
        {
            ++outerRuns;
            return Inner(gen,new object[]{op,value});
        }
        [MethodImpl(MethodImplOptions.NoInlining)]
        static void BranchSite(){}
        static IEnumerable<CodeInstruction> PassThrough(IEnumerable<CodeInstruction> code)=>code;
        static bool Supply(ref object __result){++overrides;__result="theirs";return false;}
        static void LeaveAlone(){}
        static void LateResult(ref object __result){++overrides;__result="post";}
        internal static void Emission(Assembly dll)
        {
            const BindingFlags I=BindingFlags.Instance|BindingFlags.NonPublic;
            var module=dll.GetType("Oathforge.PatchEmission",true);
            var helpers=dll.GetType("Oathforge.StartupHelpers",true);
            var owner=new Harmony("oathforge.offline.emission");
            var other=new Harmony("peer.offline.emission");
            var held=module.GetField("active",NS);
            var loader=helpers.GetField("loader",NS);
            var ticket=dll.GetType("Oathforge.EmissionTicket",true);
            var capture=ticket.GetMethod("Capture",NS);
            var direct=module.GetMethod("BeforeEmit",NS);
            var typed=helpers.GetMethod("EmitTyped",NS);
            var inner=Find("Inner");var outer=Find("Outer");
            object Get(MethodInfo site,MethodInfo patch,bool edit=false)=>capture.Invoke(null,new object[]{site,patch,owner.Id,edit});
            bool Live(object receipt)=>(bool)ticket.GetMethod("Live",I).Invoke(receipt,null);
            ILGenerator Gen()=>new DynamicMethod("proof",typeof(void),Type.EmptyTypes).GetILGenerator();
            object EmitOne()=>Outer(Gen(),OpCodes.Ldc_I4,21);
            void Stop()
            {
                held.SetValue(null,null);
                loader.SetValue(null,null);
                owner.UnpatchSelf();
                other.UnpatchSelf();
            }
            void Start()
            {
                innerRuns=outerRuns=overrides=0;
                object state=Activator.CreateInstance(module,I,null,new object[]{owner.Id},null);
                owner.Patch(inner,prefix:new HarmonyMethod(direct));
                var proof=Get(inner,direct);
                Check(proof!=null && Live(proof),"owner recorded");
                module.GetField("inner",I).SetValue(state,proof);
                owner.Patch(outer,prefix:new HarmonyMethod(typed));
                module.GetMethod("AttachOuter",I).Invoke(state,new object[]{outer,typed});
                loader.SetValue(null,Thread.CurrentThread);
                held.SetValue(null,state);
                Check(EmitOne()==null && innerRuns==0 && outerRuns==0,"typed fast path");
                Check(Inner(Gen(),new object[]{OpCodes.Ldc_I4,21})==null && innerRuns==0,"direct fast path");
                Check(Get(inner,typed)==null && Get(outer,direct)==null,"specific handler");
            }
            try
            {
                Start();
                bool offThread=false;
                var worker=new Thread(()=>{try{offThread=(string)EmitOne()=="regular";}catch(Exception){}});
                worker.Start();worker.Join();
                Check(offThread && innerRuns==1 && outerRuns==1,"off-thread uses source");
                Check(EmitOne()==null && outerRuns==1,"worker left loader intact");
                Stop();
                foreach(bool outside in new[]{false,true})
                {
                    foreach(bool sameId in new[]{false,true})
                    {
                        Start();
                        var site=outside?outer:inner;
                        var peer=sameId?owner:other;
                        var replacement=new HarmonyMethod(Find("Supply")){priority=Priority.First};
                        peer.Patch(site,prefix:replacement);
                        Check((string)EmitOne()=="theirs" && overrides==1 && innerRuns==0 &&
                            outerRuns==(outside?0:1),"prior result in same load interval");
                        Check(Get(site,outside?typed:direct)==null,"second prefix rejected");
                        peer.Unpatch(site,Find("Supply"));
                        Check((string)EmitOne()=="regular" && innerRuns==1,"removal stays retired");
                        Stop();
                    }
                    Start();
                    var edited=outside?outer:inner;
                    other.Patch(edited,postfix:new HarmonyMethod(Find("LateResult")));
                    Check((string)EmitOne()=="post" && overrides==1 && innerRuns==1 && outerRuns==1,"late postfix");
                    Stop();
                    Start();
                    var prior=outside?typed:direct;
                    owner.Unpatch(edited,prior);
                    owner.Patch(edited,prefix:new HarmonyMethod(prior));
                    Check((string)EmitOne()=="regular" && outerRuns==1 && innerRuns==1,"identical replacement rejected");
                    Stop();
                }
                Start();
                owner.Unpatch(inner,direct);
                Check((string)EmitOne()=="regular" && innerRuns==1,"unpatched inner immediately visible to outer");
                Stop();
                Start();
                owner.Unpatch(outer,typed);
                Check((string)EmitOne()=="regular" && innerRuns==1,"unpatched outer visible to inner");
                Stop();
                Start();
                var info=HarmonyLib.Public.Patching.PatchManager.GetPatchInfo(inner);
                var saved=info.prefixes[0];
                try
                {
                    info.prefixes[0]=HarmonyLib.Public.Patching.PatchManager.GetPatchInfo(outer).prefixes[0];
                    Check((string)EmitOne()=="regular" && innerRuns==1,"same array replaced registration");
                }
                finally{info.prefixes[0]=saved;}
                Stop();
                Start();
                saved=HarmonyLib.Public.Patching.PatchManager.GetPatchInfo(inner).prefixes[0];
                try
                {
                    saved.PatchMethod=Find("LeaveAlone");
                    Check((string)EmitOne()=="regular" && innerRuns==1,"in-place handler replacement");
                }
                finally{saved.PatchMethod=direct;}
                Stop();
                var branch=Find("BranchSite");var rewrite=Find("PassThrough");
                owner.Patch(branch,transpiler:new HarmonyMethod(rewrite));
                var path=Get(branch,rewrite,true);
                Check(path!=null && Live(path) && Get(branch,rewrite)==null,"branch registration");
                other.Patch(branch,finalizer:new HarmonyMethod(Find("LeaveAlone")));
                Check(!Live(path) && Get(branch,rewrite,true)==null,"finalizer displaced branch");
                Stop();
                owner.Patch(inner,prefix:new HarmonyMethod(direct){priority=Priority.High});
                Check(Get(inner,direct)==null,"changed priority");
                Stop();
                owner.Patch(inner,prefix:new HarmonyMethod(direct){after=new[]{other.Id}});
                Check(Get(inner,direct)==null,"changed order");
                Stop();
                other.Patch(inner,prefix:new HarmonyMethod(direct));
                Check(Get(inner,direct)==null,"wrong owner");
            }
            finally{Stop();}
            Check((string)EmitOne()=="regular","source restored");
        }
        [MethodImpl(MethodImplOptions.NoInlining)]
        static Mono.Cecil.Cil.OpCode NativePair(Mono.Cecil.Cil.OpCode value)
        {
            return MonoMod.Utils.Extensions.ToShortOp(MonoMod.Utils.Extensions.ToLongOp(value));
        }
        static int inspected;
        static bool NativeCalls(IEnumerable<CodeInstruction> code)
        {
            int wide=0,small=0;
            foreach(var c in code)
            {
                if(!(c.operand is MethodInfo method))continue;
                if(method.DeclaringType?.FullName=="Oathforge.PatchEmission")return false;
                if(method.DeclaringType!=typeof(MonoMod.Utils.Extensions))continue;
                if(method.Name=="ToLongOp")wide++;
                if(method.Name=="ToShortOp")small++;
            }
            return wide==1 && small==1;
        }
        static IEnumerable<CodeInstruction> InspectBranch(IEnumerable<CodeInstruction> instructions)
        {
            var copy=new List<CodeInstruction>(instructions);
            if(!NativeCalls(copy))throw new InvalidOperationException("later transpiler lost the native pair");
            inspected++;
            return copy;
        }
        internal static void BranchChecks(Assembly dll)
        {
            var module=dll.GetType("Oathforge.PatchEmission",true);
            var owner=new Harmony("oathforge.offline.branch");
            var other=new Harmony("peer.offline.branch");
            var target=Find("NativePair");
            object Add()=>module.GetMethod("AttachBranches",NS).Invoke(null,new object[]{owner,target});
            bool Idle()=>module.GetField("opening",NS).GetValue(null)==null;
            bool Original()=>NativePair(Mono.Cecil.Cil.OpCodes.Br)==Mono.Cecil.Cil.OpCodes.Br_S;
            try
            {
                Check(Original(),"pair control");
                object receipt=Add();
                Check(Idle() && receipt!=null,"initial pair recognized");
                Check(Original(),"installed fallback dispatch");
                Check(NativeCalls(PatchProcessor.GetCurrentInstructions(target)),"outside instruction query");
                Check(Idle() && Add()==null,"no nested registration");
                inspected=0;
                other.Patch(target,transpiler:new HarmonyMethod(Find("InspectBranch")){priority=Priority.Last});
                Check(inspected>=1 && Original(),"later transpiler saw both source calls");
                Check(!(bool)receipt.GetType().GetMethod("Live",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(receipt,null),
                    "old pair retired");
                other.UnpatchSelf();
                Check(NativeCalls(PatchProcessor.GetCurrentInstructions(target)) && Original(),"no automatic reactivation");
                owner.UnpatchSelf();
                other.Patch(target,postfix:new HarmonyMethod(Find("LeaveAlone")));
                Check(Add()==null && Idle() && Original(),"preexisting conflict");
            }
            finally{other.UnpatchSelf();owner.UnpatchSelf();}
            Check(Idle() && Original(),"unchanged pair after disposal");
        }
        internal static int Checks;
        static int source,foreign;
        static PluginInfo item,modified;
        static string expected;
        const BindingFlags NS=BindingFlags.NonPublic|BindingFlags.Static;
        static MethodInfo Find(string name)=>typeof(Suite).GetMethod(name,NS);
        static void Check(bool ok,string what)
        {
            ++Checks;
            if(!ok)throw new InvalidOperationException(what);
        }
        [MethodImpl(MethodImplOptions.NoInlining)]
        static T Read<T>(object target,string name)
        {
            ++source;
            if(target==null)throw new ArgumentNullException();
            return (T)target.GetType().GetProperty(name,BindingFlags.Instance|BindingFlags.NonPublic).GetValue(target);
        }
        [MethodImpl(MethodImplOptions.NoInlining)]
        static PluginInfo Lookup(Type unused)=>Read<string>(item,"TypeName")==expected?item:modified;
        [MethodImpl(MethodImplOptions.NoInlining)]
        static PluginInfo Control(Type unused)=>Read<string>(item,"TypeName")==expected?item:modified;
        [MethodImpl(MethodImplOptions.NoInlining)]
        static PluginInfo Other(Type unused)=>Read<string>(item,"DifferentName")==expected?item:modified;
        [MethodImpl(MethodImplOptions.NoInlining)]
        static PluginInfo Miss(Type unused)=>Read<string>(null,"TypeName")==expected?item:modified;
        static void Mark(ref string __result){++foreign;__result="override";}
        static void Notice(ref PluginInfo __result){++foreign;__result=modified;}
        static PluginInfo Call(string method)
        {
            return (PluginInfo)Find(method).Invoke(null,new object[]{typeof(object)});
        }
        [MethodImpl(MethodImplOptions.NoInlining)]
        static bool SyntheticMethodSite(){return false;}
        [MethodImpl(MethodImplOptions.NoInlining)]
        static bool SyntheticAttributeSite(){return false;}
        static void NewSite(ref bool __result){__result=true;}
        static void EmptyAttributeExample(){}
        // Use private stand-ins for the two call sites. Never patch framework
        // reflection methods. The independent dispatch tests cover those.
        [MethodImpl(MethodImplOptions.NoInlining)]
        static MethodInfo[] ScanSample(Type sample)=>sample.GetMethods(NS);
        [MethodImpl(MethodImplOptions.NoInlining)]
        static object[] AttrSample(MethodInfo m)=>m.GetCustomAttributes(true);
        static int rebuilds;
        static void ScanChanged(){++rebuilds;}
        public static void RealDiscovery(Assembly dll)
        {
            var t=dll.GetType("Oathforge.StartupHelpers",true);
            var w=dll.GetType("Oathforge.MetadataWatch",true);
            var m=Find("ScanSample");var a=Find("AttrSample");
            var edit=t.GetMethod("UseDiscovery",NS);
            var original=Find("EmptyAttributeExample");
            var owner=new Harmony("lab.discovery.owner");
            var late=new Harmony("lab.discovery.late");
            object Watch(bool attrs,Type kind)=>w.GetMethod("Discovery",NS).Invoke(null,new object[]{attrs,kind});
            int Hits(string field)=>(int)t.GetField(field,NS).GetValue(null);
            void Put(string field,object value)=>t.GetField(field,NS).SetValue(null,value);
            MethodInfo[] Get()=>(MethodInfo[])m.Invoke(null,new object[]{typeof(Suite)});
            object[] Query()=>(object[])a.Invoke(null,new object[]{original});
            void Patch(MethodInfo site)
            {
                Put("installingDiscovery",site);
                t.GetField("registeringId",NS)?.SetValue(null,owner.Id);
                owner.Patch(site,transpiler:new HarmonyMethod(edit));
                Put("installingDiscovery",null);
                t.GetField("registeringId",NS)?.SetValue(null,null);
                var owns=t.GetMethod("DiscoveryOwner",NS);
                if(owns!=null)Check((bool)owns.Invoke(null,new object[]{site,owner.Id,false}) &&
                    !(bool)owns.Invoke(null,new object[]{site,late.Id,false}),"expected sole registration");
            }
            try
            {
                var read=Watch(false,typeof(object).GetType());var attr=Watch(true,original.GetType());
                Check(read!=null && attr!=null,"native dispatch sites");
                Put("loader",Thread.CurrentThread);
                Put("methodDiscovery",read);Put("attributeDiscovery",attr);
                Put("attributeRuntime",original.GetType());Put("emptyMethods",new HashSet<MethodInfo>());
                Patch(m);Patch(a);
                int rows=Hits("methodHits"),empty=Hits("emptyHits");
                var first=Get();var second=Get();var third=Get();
                Check(first.Length>0 && first.Length==second.Length && ReferenceEquals(first,third) &&
                    Hits("methodHits")==rows+1,"rewritten method array");
                Check(Query().Length==0 && Query().Length==0 && Hits("emptyHits")==empty+1,"rewritten attributes");
                late.Patch(m,postfix:new HarmonyMethod(Find("ScanChanged")));
                Check(!ReferenceEquals(first,Get()) && Hits("methodHits")==rows+1 && rebuilds==1,"scan rebuilt");
                Check(Query().Length==0 && Hits("emptyHits")==empty+2,"independent attribute query");
                late.Patch(a,postfix:new HarmonyMethod(Find("ScanChanged")));
                Check(Query().Length==0 && Hits("emptyHits")==empty+2 && rebuilds==2,"attributes rebuilt");
                late.UnpatchSelf();
                Check(!ReferenceEquals(first,Get()) && Query().Length==0 && Hits("methodHits")==rows+1 &&
                    Hits("emptyHits")==empty+2 && rebuilds==2,"regeneration stays original");
                owner.UnpatchSelf();
                Check(Get().Length==first.Length && Query().Length==0,"unaltered originals");
            }
            finally
            {
                Put("loader",null);Put("installingDiscovery",null);
                t.GetField("registeringId",NS)?.SetValue(null,null);
                late.UnpatchSelf();owner.UnpatchSelf();t.GetMethod("ForgetDiscovery",NS).Invoke(null,null);
            }
        }
        public static void Discovery(Assembly dll)
        {
            var t=dll.GetType("Oathforge.StartupHelpers",true);
            var w=dll.GetType("Oathforge.MetadataWatch",true);
            var methods=t.GetMethod("ClassMethods",NS);
            var attrs=t.GetMethod("AttributesOf",NS);
            var original=Find("EmptyAttributeExample");
            var m=Find("SyntheticMethodSite");var a=Find("SyntheticAttributeSite");
            var foreign=new Harmony("lab.discovery.synthetic");
            int Hits(string field)=>(int)t.GetField(field,NS).GetValue(null);
            void Put(string field,object value)=>t.GetField(field,NS).SetValue(null,value);
            object Guard(MethodInfo target)=>w.GetMethod("Observe",NS).Invoke(null,
                new object[]{new List<MethodBase>{target}});
            MethodInfo[] Get()=> (MethodInfo[])methods.Invoke(null,new object[]{typeof(Suite),NS});
            object[] Query(bool inherit=true)=>(object[])attrs.Invoke(null,new object[]{original,inherit});
            void Hook(MethodInfo site)
            {
                foreign.Patch(site,postfix:new HarmonyMethod(Find("NewSite")));
                Check((bool)site.Invoke(null,null),"synthetic override live");
            }
            try
            {
                int rows=Hits("methodHits"),empty=Hits("emptyHits");
                Check(original.GetCustomAttributes(true).Length==0,"empty sample");
                Put("loader",Thread.CurrentThread);
                Put("methodDiscovery",Guard(m));
                Put("attributeDiscovery",Guard(a));
                Put("attributeRuntime",original.GetType());
                Put("emptyMethods",new HashSet<MethodInfo>());
                var first=Get();var second=Get();var third=Get();
                Check(first.Length>0 && first.Length==second.Length && ReferenceEquals(first,third) &&
                    Hits("methodHits")==rows+1,"confirmed stable method order");
                Check(Query().Length==0 && Query().Length==0 && Hits("emptyHits")==empty+1,"empty reuse");
                Check(Query(false).Length==0 && Hits("emptyHits")==empty+1,"other attribute query");
                Hook(a);
                Check(Query().Length==0 && Hits("emptyHits")==empty+1,"late attribute hook");
                Check(ReferenceEquals(first,Get()) && Hits("methodHits")==rows+2,"method reuse remains");
                Hook(m);
                Check(!ReferenceEquals(first,Get()) && Hits("methodHits")==rows+2,"late method hook");
                foreign.UnpatchSelf();
                Check(!(bool)a.Invoke(null,null) && !(bool)m.Invoke(null,null),"foreign restoration");
                Check(Query().Length==0 && !ReferenceEquals(first,Get()) &&
                    Hits("emptyHits")==empty+1 && Hits("methodHits")==rows+2,"stay retired");
                var originalIL=new List<CodeInstruction>();
                var rewrite=t.GetMethod("UseDiscovery",NS);
                Check(ReferenceEquals(rewrite.Invoke(null,new object[]{originalIL,m}),originalIL),"late rebuild");
                t.GetMethod("ForgetDiscovery",NS).Invoke(null,null);
                foreach(string f in new[]{"methodDiscovery","attributeDiscovery","lastClass","lastMethods",
                    "emptyMethods","attributeRuntime"})Check(t.GetField(f,NS).GetValue(null)==null,"clear "+f);
            }
            finally{foreign.UnpatchSelf();Put("loader",null);t.GetMethod("ForgetDiscovery",NS).Invoke(null,null);}
        }
        public static void Run(Assembly dll)
        {
            var t=dll.GetType("Oathforge.PluginNames",true);
            var enable=t.GetMethod("Enable",BindingFlags.Instance|BindingFlags.NonPublic);
            var active=t.GetField("Active",NS);
            var reads=t.GetField("Reads",BindingFlags.NonPublic|BindingFlags.Instance);
            var property=typeof(PluginInfo).GetProperty("TypeName",BindingFlags.NonPublic|BindingFlags.Instance);
            Check(property!=null && property.CanWrite,"BepInEx type name");
            item=(PluginInfo)Activator.CreateInstance(typeof(PluginInfo),true);
            modified=(PluginInfo)Activator.CreateInstance(typeof(PluginInfo),true);
            expected="first";
            property.SetValue(item,expected);
            Check(Call("Lookup")==item && source==1,"stock owner lookup");
            var owner=new Harmony("001.oathforge.config");
            var other=new Harmony("oathforge.fixture.foreign");
            var reader=Find("Read");
            var closed=reader.MakeGenericMethod(typeof(string));
            object Fresh()=>Activator.CreateInstance(t,true);
            bool Enable(object value,string name,Harmony h)=>
                (bool)enable.Invoke(value,new object[]{h,Find(name),reader});
            var c=Fresh();
            int Hits()=>(int)reads.GetValue(c);
            try
            {
                Check(!Enable(Fresh(),"Lookup",other),"unrecognized owner");
                Check(!Enable(Fresh(),"Other",owner),"changed operand");
                Check(Enable(c,"Lookup",owner),"approved");
                Check(Call("Lookup")==item && Hits()==1 && source==1,"direct name");
                property.SetValue(item,"second");
                Check(Call("Lookup")==modified && Hits()==2,"no stale result");
                expected="second";
                Check(Call("Lookup")==item && Hits()==3,"live property");
                bool threadOkay=false;
                var thread=new Thread(()=>{try{threadOkay=Call("Lookup")==item;}catch(Exception){}});
                thread.Start();thread.Join();
                Check(threadOkay && Hits()==3 && source==2,"worker on source");
                Check(Call("Control")==item && source==3,"normal compiled control");
                other.Patch(closed,postfix:new HarmonyMethod(Find("Mark")));
                // Runtime generic sharing can dispatch an already-compiled direct
                // caller differently from MethodInfo.Invoke on desktop CLR.
                var control=Call("Control");
                int observed=foreign;
                Check(source==4 && (observed==0 && control==item || observed==1 && control==modified),"control shape");
                Check(Call("Lookup")==control && Hits()==3 && source==5 && foreign==observed*2,
                    "declined read must match the existing direct caller");
                Check((string)closed.Invoke(null,new object[]{item,"TypeName"})=="override" &&
                    foreign==observed*2+1 && source==6,"postfix active on this runtime");
                Console.WriteLine("Patched shared generic observable through compiled control and fallback={0}",observed==1);
                foreign=0;source=3;
                other.Unpatch(closed,HarmonyPatchType.All,other.Id);
                Check(Call("Lookup")==item && Hits()==3 && source==4,"removal stayed retired");
                other.Patch(Find("Lookup"),postfix:new HarmonyMethod(Find("Notice")));
                Check(Call("Lookup")==modified && Hits()==3 && source==5 && foreign==1,"target rebuilt");
                active.SetValue(null,null);
                Check(!Enable(Fresh(),"Miss",owner),"existing helper record");
                Check(!Enable(Fresh(),"Lookup",owner),"foreign owner");
                owner.UnpatchSelf();
                Check(Call("Lookup")==modified && source==6 && foreign==2,"foreign survived");
            }
            finally
            {
                active.SetValue(null,null);
                other.UnpatchSelf();
                owner.UnpatchSelf();
            }
            Check(Call("Lookup")==item && source==7 && foreign==2,"restored");
        }
    }
}
