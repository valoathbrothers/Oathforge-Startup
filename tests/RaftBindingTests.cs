using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using ModuleDefinition=Mono.Cecil.ModuleDefinition;
using MethodReference=Mono.Cecil.MethodReference;
using GenericInstanceType=Mono.Cecil.GenericInstanceType;

internal static class RaftBindingTests
{
    private const BindingFlags Any=BindingFlags.NonPublic|BindingFlags.Public|BindingFlags.Instance|BindingFlags.Static;
    private sealed class Node
    {
        public string Name;
        public ConfigEntry<bool> EnabledConfig;
    }
    private static class Registry
    {
        internal static bool _finalized;
        internal static ConfigFile _config;
        internal static ConfigEntry<string> _excludedPrefabNamesCsv,_excludedPrefabRegexCsv;
        internal static readonly Dictionary<string,Node> _pieceEntries=new Dictionary<string,Node>();
        internal static readonly Dictionary<string,Node> _prefabEntries=new Dictionary<string,Node>();
    }
    internal static void Check(Assembly plugin,Module vehicles,Module shared,string version,Action<bool,string> expect)
    {
        var dir=Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(plugin.Location),"bind-"+Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            // The BepInEx static constructor reads its core path. Set that path
            // in this isolated process before touching any configuration.
            typeof(Paths).GetProperty("BepInExConfigPath",Any).GetSetMethod(true).Invoke(null,new object[]{Path.Combine(dir,"core.cfg")});
            typeof(Paths).GetProperty("ConfigPath",Any).GetSetMethod(true).Invoke(null,new object[]{dir});
            VerifyOrder(plugin,vehicles,shared,version,expect);
            RealWrites(plugin,dir,version,expect);
        }
        finally{Directory.Delete(dir,true);}
    }

    private static void VerifyOrder(Assembly plugin,Module vehicle,Module shared,string version,Action<bool,string> expect)
    {
        bool current=version=="6.0.4";
        var targets=plugin.GetType("Oathforge.BindingTarget",true);
        object target=targets.GetMethod("ForLoad",Any).Invoke(null,new object[]{
            "Loading [ValheimRAFT "+version+"] (zolantris.ValheimRAFT)"});
        var member=targets.GetMethod("MatchesCaller",Any);
        string root=Path.GetDirectoryName(plugin.Location);
        bool Accept(MethodBase m,MethodBase parent)=>(bool)member.Invoke(target,new object[]{
            Path.Combine(root,"zolantris.ValheimRAFT.cfg"),root,m,true,parent});
        var helper=shared.ResolveMethod(0x06000034);
        var first=vehicle.ResolveMethod(0x06000000+(current?6091:3281));
        expect((bool)targets.GetProperty("NeedsParent",Any).GetValue(target),"caller must collect group context");
        expect(!Accept(helper,null) && !Accept(helper,vehicle.ResolveMethod(0x0600004e)),
            "missing or unrelated parent must retain normal writes");
        for(int n=52;n<=56;++n)expect(Accept(shared.ResolveMethod(0x06000000+n),first),"seven-argument family");
        expect(!Accept(shared.ResolveMethod(0x06000039),first),"eight-argument overload");
        expect(!Accept(vehicle.ResolveMethod(0x06000000+(current?11515:6184)),first),"hammer callbacks remain ungrouped");
        // Count static call sites, not supposed elapsed time or runtime calls.
        int[] order=current ?
            new[]{6091,6189,6001,6364,6203,6402,6264,6070,6004,6461,6099,6064,6053,5992,6368,6374,6051,6114,6270,6046,6062,6056,6074} :
            new[]{3281,3335,3240,3497,3342,3535,3402,3260,3243,3562,3289,3254,3249,3231,3501,3507,3247,3302,3264};
        int at=0,unique=0,recipes=0,inputs=0;
        using(var module=ModuleDefinition.ReadModule(vehicle.FullyQualifiedName))
        {
            var registry=module.GetType("ValheimVehicles.Prefabs.PrefabRegistryController");
            foreach(var field in new[]{"_finalized","_config","_excludedPrefabNamesCsv","_excludedPrefabRegexCsv","_pieceEntries","_prefabEntries"})
                expect(registry.Fields.Any(f=>f.Name==field && f.IsStatic),"registry field "+field);
            foreach(var name in new[]{"PrefabEntry","PieceEntry"})
            {
                var node=registry.NestedTypes.Single(t=>t.Name==name);
                expect(node.Fields.Single(f=>f.Name=="EnabledConfig").FieldType.FullName==
                    "BepInEx.Configuration.ConfigEntry`1<System.Boolean>" &&
                    node.Fields.Single(f=>f.Name=="Name").FieldType.FullName=="System.String","bool config references "+name);
            }
            var setup=(Mono.Cecil.MethodDefinition)module.LookupToken(0x0600004e);
            foreach(var call in setup.Body.Instructions.Select(i=>i.Operand).OfType<MethodReference>().Where(m=>m.Name=="BindConfig"))
            {
                string name=((GenericInstanceType)call.DeclaringType).GenericArguments[0].FullName;
                var group=module.GetType(name).Methods.Single(m=>m.Name=="OnBindConfig");
                int row=(int)group.MetadataToken.RID;
                expect(row==order[at++],"reviewed group order "+name);
                var owner=vehicle.ResolveMethod(0x06000000+row);
                foreach(var op in group.Body.Instructions.Select(i=>i.Operand).OfType<MethodReference>())
                {
                    if(op.Name=="BindUnique")
                    {
                        expect(op.Parameters.Count==7 && op.DeclaringType.Name=="BepInExConfigUtils" &&
                            Accept(helper,owner),"group ownership "+name);
                        ++unique;
                    }
                    if(op.Name=="BindPanelInputSetting")
                    {
                        expect(current && Accept(helper,vehicle.ResolveMethod(0x06000000+6057)),"nested input binder");
                        ++inputs;
                    }
                    if(op.Name=="Bind" && op.DeclaringType.Name=="ConfigFile")
                    {
                        expect(Accept(owner,null),"direct recipe binder");
                        ++recipes;
                    }
                }
            }
            expect(at==order.Length && unique==(current?387:226) && recipes==(current?2:1) && inputs==(current?5:0),
                "unchanged session shape");
            var hull=(Mono.Cecil.MethodDefinition)module.LookupToken(0x06000000+(current?6202:3341));
            expect(hull.Body.Instructions.Select(i=>i.Operand).OfType<MethodReference>().Count(m=>
                m.Name=="Bind" && m.DeclaringType.Name=="ConfigFile")==5,"hull recipe bind count");
        }
    }

    // A real BepInEx config object, on temporary text files. Compare its normal
    // writes and a model of deferring just the automatic saves until the end.
    // No detour is installed in the game or even in the offline test process.
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void RealWrites(Assembly plugin,string dir,string version,Action<bool,string> expect)
    {
        var evidence=plugin.GetType("Oathforge.RaftEvidence",true);
        var watch=plugin.GetType("Oathforge.RaftEvidence+Window",true);
        bool Free(Func<MethodBase,bool> clear)=>(bool)evidence.GetMethod("BindOwners",Any).Invoke(null,new object[]{clear});
        expect(Free(m=>true),"reviewed loader bind methods");
        expect(!Free(m=>m.Name!="Bind") && !Free(m=>m.Name!="get_Count") && !Free(m=>m.Name!="get_SaveOnConfigSet"),
            "changed bind or file ownership");
        expect(!Free(m=>throw new InvalidOperationException()),"unreadable bind ownership");
        var options=new ConfigFile(Path.Combine(dir,"options.cfg"),false){SaveOnConfigSet=false};
        var batch=options.Bind("Startup","BatchBindings",true,"");
        var group=options.Bind("Startup","GroupRaftHelper",true,"");
        var names=options.Bind("Startup","Files","other.cfg, zolantris.ValheimRAFT.cfg","");
        var adaptive=options.Bind("Adaptive","Enabled",true,"");
        var owner=new BepInPlugin("zolantris.ValheimRAFT","ValheimRAFT",version);
        var file=new ConfigFile(Path.Combine(dir,"zolantris.ValheimRAFT.cfg"),false,owner);
        object Open(bool enabled=true)=>watch.GetMethod("Open",Any).Invoke(null,new object[]{options,file,enabled});
        object window=Open();
        bool Confirmed()=>(bool)watch.GetMethod("Confirmed",Any).Invoke(window,null);
        void Observe(bool final)=>watch.GetMethod("Observe",Any).Invoke(window,new object[]{final});
        int Missed()=>(int)watch.GetProperty("Missed",Any).GetValue(window);
        expect(window!=null && !Confirmed(),"zero eligible bindings");
        Observe(true);
        expect(Missed()==0,"an empty save is not a binding");
        file.Bind("General","One",11,"first");
        Observe(false);
        expect(Missed()==0,"manual and nested writes are not evidence");
        Observe(true);
        file.Bind("General","One",12,"duplicate");
        Observe(true);
        expect(Missed()==1 && !Confirmed(),"duplicate bindings cannot trigger a notice");
        file.Bind("General","Two",true,"second");
        Observe(true);
        expect(Missed()==2 && Confirmed(),"two distinct bindings");
        expect((bool)evidence.GetMethod("Eligible",Any).Invoke(null,new object[]{file.ConfigFilePath,version,Missed(),Confirmed()}),
            "actual loader-generated header");
        options.Save();
        var main=new ConfigFile(Path.Combine(dir,"oathforge.startup.cfg"),false);
        var raftSwitch=main.Bind("Startup","RaftConfig",true,"enable the setup hook");
        bool present=true;
        Func<bool> Gate()=>(Func<bool>)evidence.GetMethod("OwnerGate",Any).Invoke(null,
            new object[]{main,options.ConfigFilePath,(Func<bool>)(()=>present)});
        var detached=Gate();
        expect(detached!=null && detached(),"live startup owner after detour release");
        present=false;
        expect(!detached() && Gate()==null,"unloaded host or detector");
        present=true;
        expect(!detached(),"replacement cannot revive the old notice");
        var disabled=Gate();
        main.SaveOnConfigSet=false;
        raftSwitch.Value=false;
        expect(!disabled() && Gate()==null,"disabled in memory with stale disk value");
        raftSwitch.Value=true;
        var edited=Gate();
        var text=File.ReadAllText(main.ConfigFilePath);
        File.WriteAllText(main.ConfigFilePath,text.Replace("RaftConfig = true","RaftConfig = false"));
        expect(!edited() && Gate()==null,"disabled on disk with stale live value");
        File.WriteAllText(main.ConfigFilePath,text+"RaftConfig = true\r\n");
        expect(Gate()==null,"ambiguous config on disk");
        File.WriteAllText(main.ConfigFilePath,text);
        expect(Gate()(),"restored settings allow a new review");
        var changedEarly=Gate();
        var originalOptions=File.ReadAllText(options.ConfigFilePath);
        File.WriteAllText(options.ConfigFilePath,originalOptions.Replace("BatchBindings = true","BatchBindings = false"));
        expect(!changedEarly(),"disk change before grouping startup releases its hooks");
        File.WriteAllText(options.ConfigFilePath,originalOptions);
        Func<bool> Watch(Func<bool> reviewed)
        {
            var bind=evidence.GetMethod("ForRegistration",Any);
            Func<Type> source=()=>reviewed()?typeof(Registry):null;
            return (Func<bool>)bind.Invoke(null,new object[]{file,options.ConfigFilePath,source});
        }
        var grows=Watch(()=>true);
        bool ownerOK=true;
        var guarded=Watch(()=>ownerOK);
        var unknown=Watch(()=>false);
        expect(grows!=null && grows() && unknown(),"matching setup without late registration");
        var unfinished=Watch(()=>true);
        var absent=Watch(()=>true);
        var wrongValue=Watch(()=>true);
        Registry._config=file;
        Registry._excludedPrefabNamesCsv=file.Bind("PrefabRegistry","ExcludedPrefabs","","");
        Registry._excludedPrefabRegexCsv=file.Bind("PrefabRegistry","ExcludedPrefabRegex","","");
        Registry._pieceEntries["Menu"]=new Node{Name="Menu",EnabledConfig=file.Bind("Pieces","Menu",true,"")};
        var other=file.Bind("Prefabs","Other",false,"");
        expect(!unfinished(),"incomplete registry");
        Registry._finalized=true;
        expect(!absent(),"unowned setting even under expected section");
        Registry._prefabEntries["Other"]=new Node{Name="Other",EnabledConfig=other};
        var correct=File.ReadAllText(file.ConfigFilePath);
        File.WriteAllText(file.ConfigFilePath,correct.Replace("Menu = true","Menu = false"));
        expect(!wrongValue(),"late same-key edit before first registration check");
        File.WriteAllText(file.ConfigFilePath,correct);
        expect(grows(),"reviewed menu bindings can extend a newly generated settings file");
        expect(guarded(),"confirmed menu registration");
        ownerOK=false;
        expect(!guarded(),"replacement owner during first visible frame cancels a previously valid claim");
        expect(!unknown(),"foreign registration must not authorize a notice");
        var generated=File.ReadAllText(file.ConfigFilePath);
        File.WriteAllText(file.ConfigFilePath,generated.Replace("One = 11","One = 99"));
        expect(!grows(),"setup edit after registration");
        File.WriteAllText(file.ConfigFilePath,generated);
        expect(!grows(),"expired evidence cannot be revived");
        var stale=Watch(()=>true);
        var foreign=Watch(()=>true);
        file.Bind("General","Later",42,"extra");
        expect(!foreign(),"unrelated plugin cannot authorize extension via ConfigFile.Bind");
        generated=File.ReadAllText(file.ConfigFilePath);
        File.WriteAllText(file.ConfigFilePath,generated.Replace("Later = 42","Unbound = 42"));
        expect(!stale(),"new key absent from actual loader");
        File.WriteAllText(file.ConfigFilePath,generated);
        var allowed=(Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>),window,watch.GetMethod("Allowed",Any));
        var timer=Stopwatch.StartNew();
        for(int i=0;i<100000;++i)if(!allowed())throw new InvalidOperationException("Unexpected opt-out");
        timer.Stop();
        Console.WriteLine("RAFT option checks 100000 calls {0:F2} ms",timer.Elapsed.TotalMilliseconds);
        group.Value=false;
        expect(!Confirmed() && Open()==null,"late group opt-out");
        group.Value=true;
        expect(!Confirmed(),"a retired attempt stays retired");
        batch.Value=false;
        expect(Open()==null,"all binding optimizations disabled");
        batch.Value=true;
        adaptive.Value=false;
        expect(Open()==null && Open(false)!=null,"recovery bypass retains baseline");
        adaptive.Value=true;
        window=Open();
        names.Value="notzolantris.ValheimRAFT.cfg";
        expect(!(bool)watch.GetMethod("Allowed",Any).Invoke(window,null) && Open()==null,"filename removed");
        names.Value="zolantris.ValheimRAFT.cfg";
        window=Open();
        file.SaveOnConfigSet=false;
        expect(!(bool)watch.GetMethod("Allowed",Any).Invoke(window,null) && Open()==null,"automatic writes off");
        file.SaveOnConfigSet=true;
        window=Open();
        watch.GetMethod("Stop",Any).Invoke(window,null);
        expect(!(bool)watch.GetMethod("Allowed",Any).Invoke(window,null),"reload retires the observation");
        int Saved(int n,int flushes)=>(int)evidence.GetMethod("Avoided",Any).Invoke(null,new object[]{n,flushes});
        expect(Saved(0,0)==0 && Saved(1,1)==0 && Saved(5,1)==4 && Saved(1,2)==0,"flush accounting");
        string Document(bool grouped)
        {
            string path=Path.Combine(dir,grouped?"grouped.cfg":"normal.cfg");
            File.WriteAllText(path,"[General]\r\nOne = 42\r\n\r\n[Other]\r\nUnknown = keep\r\n");
            var fixture=new ConfigFile(path,false,owner){SaveOnConfigSet=!grouped};
            expect(fixture.Bind("General","One",11,"first").Value==42,"existing value retained");
            fixture.Bind("General","Two",true,"second");
            fixture.Save(); // explicit write must remain visible
            expect(File.ReadAllText(path).Contains("Two = true"),"explicit save order");
            fixture.Bind("General","Third","sample","third");
            fixture.Bind("General","One",12,"duplicate");
            if(grouped)fixture.Save();
            return File.ReadAllText(path);
        }
        string normal=Document(false);
        expect(normal.Contains("Unknown = keep") && normal==Document(true),"grouped output preserves values and order");
    }
}
