// Each fixture runs in a separate process. Only temporary settings are written.
// No RAFT code, loader hooks, save paths or game methods are invoked.
using System;
using System.IO;
using System.Reflection;

static class RaftFamilyTests
{
    private const BindingFlags Any=BindingFlags.NonPublic|BindingFlags.Public|BindingFlags.Instance|BindingFlags.Static;
    private static int checks;
    static void Expect(bool ok,string test)
    {
        if(!ok)throw new InvalidOperationException("RAFT "+test);
        ++checks;
    }
    static int Main(string[] args)
    {
        var root=Path.GetFullPath(args[3]);
        AppDomain.CurrentDomain.AssemblyResolve+=(s,e)=>{
            var dll=new AssemblyName(e.Name).Name+".dll";
            foreach(string dir in new[]{args[1],args[2],root,args[5]}) {
                string file=Path.Combine(dir,dll);
                if(File.Exists(file))return Assembly.LoadFrom(file);
            }
            return null;
        };
        try { Verify(args[0],root,args[4]); return 0; }
        catch(Exception e){Console.Error.WriteLine(e);return 1;}
    }
    static void Verify(string file,string root,string version)
    {
        var plugin=Assembly.LoadFrom(file);
        VerifyEvidence(plugin,Path.GetDirectoryName(file),version);
        var family=plugin.GetType("Oathforge.RaftFamily",true);
        var targets=plugin.GetType("Oathforge.BindingTarget",true);
        var helpers=plugin.GetType("Oathforge.StartupHelpers",true);
        var free=(Func<MethodBase,bool>)Delegate.CreateDelegate(typeof(Func<MethodBase,bool>),
            helpers.GetMethod("Unmodified",Any,null,new[]{typeof(MethodBase)},null));
        Func<MethodBase,bool> conflict=m=>false;
        Module Load(string name)=>Assembly.LoadFrom(Path.Combine(root,name+".dll")).ManifestModule;
        var host=Load("ValheimRAFT");
        var vehicles=Load("ValheimVehicles");
        var shared=Load("Zolantris.Shared");
        var selected=family.GetMethod("For",Any).Invoke(null,new object[]{vehicles.ModuleVersionId});
        bool VerifyGuard(string method,params object[] args)=>(bool)family.GetMethod(method,Any).Invoke(selected,args);
        Expect(selected!=null && (string)family.GetField("Release",Any).GetValue(selected)==version,"actual vehicle family");
        Expect(VerifyGuard("Host",host,version),"actual plugin and Awake");
        Expect(VerifyGuard("Setup",vehicles,free),"actual setup");
        Expect(VerifyGuard("Lookups",shared,free),"both lookups and selectors");
        Expect(VerifyGuard("Writes",shared,free),"bind helpers");
        Expect(VerifyGuard("Groups",vehicles,free),"all reviewed config groups");
        Func<MethodBase,bool> changedGroup=m=>m.DeclaringType.Name!="WaterConfig";
        Expect(!VerifyGuard("Groups",vehicles,changedGroup) && VerifyGuard("Lookups",shared,changedGroup),
            "settings conflict does not disable independent lookup");
        Expect(VerifyGuard("Registration",vehicles),"both registration methods");
        Func<MethodBase,bool> changedInit=m=>m.Name!="Initialize";
        Expect(VerifyGuard("RegistrationUnmodified",vehicles,free) &&
            !VerifyGuard("RegistrationUnmodified",vehicles,changedInit),"registration owner includes exclusion settings");
        Expect(!VerifyGuard("Host",host,"6.0.5") && !VerifyGuard("Host",vehicles,version),"wrong plugin");
        Expect(!VerifyGuard("Setup",vehicles,conflict) && !VerifyGuard("Lookups",shared,conflict) &&
            !VerifyGuard("Writes",shared,conflict),"other owners");
        Expect(!VerifyGuard("Setup",shared,free) && !VerifyGuard("Writes",vehicles,free) &&
            !VerifyGuard("Lookups",host,free) && !VerifyGuard("Registration",shared),"wrong module");
        Expect(family.GetMethod("For",Any).Invoke(null,new object[]{Guid.Empty})==null,"unknown module");
        var other=family.GetField(version=="6.0.4"?"Previous":"Current",Any).GetValue(null);
        Expect(!(bool)family.GetMethod("Writes",Any).Invoke(other,new object[]{shared,free}),"mixed helpers");
        var body=family.GetMethod("Bodies",Any);
        Expect(!(bool)body.Invoke(null,new object[]{vehicles,vehicles.ModuleVersionId,"ValheimVehicles",
            family.GetField("late",Any).GetValue(selected),free,new[]{78}}),"changed method digest");

        var setup=vehicles.GetType("ValheimVehicles.ValheimVehiclesPlugin",true)
            .GetMethod("CreateConfigFromValheimRAFTPluginConfig",Any);
        var p=setup.GetParameters();
        Expect(setup.IsStatic && setup.MetadataToken==0x0600004e && p.Length==2 &&
            p[0].ParameterType.Module.ModuleVersionId==new Guid("57cee5fd-b352-4ae0-a1a9-946f501d4747") &&
            p[0].ParameterType.FullName=="ServerSync.ConfigSync" &&
            p[1].ParameterType.FullName=="BepInEx.Configuration.ConfigFile","live setup signature");
        object Target(string release)=>targets.GetMethod("ForLoad",Any).Invoke(null,new object[]{
            "Loading [ValheimRAFT "+release+"] (zolantris.ValheimRAFT)"});
        var target=Target(version);
        Expect(target!=null && Target("6.0.5")==null,"dispatch");
        var bind=shared.ResolveMethod(0x06000034);
        var group=vehicles.ResolveMethod(0x06000000+(version=="6.0.4"?6091:3281));
        bool Match(bool inside,string name)=>(bool)targets.GetMethod("MatchesCaller",Any).Invoke(target,
            new object[]{Path.Combine(root,name),root,bind,inside,group});
        Expect(Match(true,"zolantris.ValheimRAFT.cfg"),"real helper");
        bool Direct(MethodBase m)=>(bool)targets.GetMethod("MatchesCaller",Any).Invoke(target,
            new object[]{Path.Combine(root,"zolantris.ValheimRAFT.cfg"),root,m,true,null});
        int recipe=0x06000000+(version=="6.0.4"?6202:3341);
        Expect(Direct(vehicles.ResolveMethod(recipe)) && Direct(vehicles.ResolveMethod(recipe+1)) &&
            !Direct(setup),"exact direct recipe callers only");
        Expect(!Match(false,"zolantris.ValheimRAFT.cfg") && !Match(true,"unrelated.cfg"),"scope and path");
        Expect(!(bool)targets.GetMethod("MatchesCaller",Any).Invoke(Target(version=="6.0.4"?"5.1.4":"6.0.4"),
            new object[]{Path.Combine(root,"zolantris.ValheimRAFT.cfg"),root,bind,true,group}),"cross-release helper");
        RaftBindingTests.Check(plugin,vehicles,shared,version,Expect);

        var memo=plugin.GetType("Oathforge.RaftConfig+Memo",true);
        var cache=Activator.CreateInstance(memo,true);
        var ownership=memo.GetField("Unchanged",Any);
        ownership.SetValue(cache,(Func<bool>)(()=>true));
        int calls=0;
        Func<Type> original=()=>++calls==1 ? null : typeof(string);
        Type Resolve()=>(Type)memo.GetMethod("Resolve",Any).Invoke(cache,new object[]{original});
        Expect(Resolve()==null && Resolve()==typeof(string) && Resolve()==typeof(string) && calls==2,"positive-only memo");
        memo.GetMethod("Invalidate",Any).Invoke(cache,new object[]{null,null});
        Expect(Resolve()==typeof(string) && calls==3,"assembly invalidation");
        ownership.SetValue(cache,(Func<bool>)(()=>false));
        Expect(Resolve()==typeof(string) && calls==4 && !(bool)memo.GetField("Active",Any).GetValue(cache),
            "late lookup owner retires only this helper");
        ownership.SetValue(cache,(Func<bool>)(()=>true));
        Expect(Resolve()==typeof(string) && calls==5,"cache teardown");
        cache=Activator.CreateInstance(memo,true);
        ownership.SetValue(cache,(Func<bool>)(()=>{throw new InvalidOperationException();}));
        Expect(Resolve()==typeof(string) && Resolve()==typeof(string) && calls==7,"ambiguous owner fails closed");
        cache=Activator.CreateInstance(memo,true);
        var lookup=shared.ResolveMethod(0x06000000+60);
        ownership.SetValue(cache,(Func<bool>)(()=>free(lookup)));
        var resolve=(Func<Func<Type>,Type>)Delegate.CreateDelegate(typeof(Func<Func<Type>,Type>),cache,memo.GetMethod("Resolve",Any));
        Expect(resolve(original)==typeof(string),"positive cache admission with live owner");
        int baseline=calls;
        var timer=System.Diagnostics.Stopwatch.StartNew();
        for(int n=0;n<10000;++n)resolve(original);
        timer.Stop();
        Expect(calls==baseline && (int)memo.GetField("Hits",Any).GetValue(cache)==10000,
            "unchanged owner keeps using the lookup");
        Console.WriteLine("RAFT owner-guarded reuse 10000 calls {0:F2} ms",timer.Elapsed.TotalMilliseconds);
        Console.WriteLine("RAFT "+version+" offline configuration guards passed "+checks);
    }
    static void VerifyEvidence(Assembly plugin,string output,string version)
    {
        var evidence=plugin.GetType("Oathforge.RaftEvidence",true).GetMethod("Eligible",Any);
        bool Accept(string file,string release,int count=2,bool verified=true)=>
            (bool)evidence.Invoke(null,new object[]{file,release,count,verified});
        string folder=Directory.CreateDirectory(Path.Combine(output,"evidence-"+Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            string file=Path.Combine(folder,"zolantris.ValheimRAFT.cfg");
            string other=Path.Combine(folder,"other.cfg");
            string header="## Settings file was created by plugin ValheimRAFT v"+version+"\r\n";
            const string id="## Plugin GUID: zolantris.ValheimRAFT\r\n";
            string sample=header+id+"\r\n[Controls]\r\nEnabled = true\r\nSecond = 1\r\n";
            Expect(!Accept(file,version) && !File.Exists(file),"No file created during evidence review");
            Expect(!Accept(null,version) && !Accept("",version),"No path");
            File.WriteAllText(file,sample);
            Expect(Accept(file,version) && Accept(file,version,99),"Verified generated settings");
            Expect(!Accept(file,version=="6.0.4"?"5.1.4":"6.0.4"),"Another supported version");
            Expect(!Accept(file,"6.0.5"),"Unsupported version");
            Expect(!Accept(file,version,-1) && !Accept(file,version,0) && !Accept(file,version,1),
                "Too few missed automatic writes");
            Expect(!Accept(file,version,2,false),"Incomplete proof");
            Expect(File.ReadAllText(file)==sample,"No modification of generated settings");
            File.WriteAllText(other,sample);
            Expect(!Accept(other,version),"Another filename");
            var capture=plugin.GetType("Oathforge.RaftEvidence",true).GetMethod("AtNotice",Any);
            var verify=(Func<bool>)capture.Invoke(null,new object[]{file,other});
            Expect(verify!=null && verify(),"initial notice snapshot");
            File.WriteAllText(other,sample.Replace("Second = 1","Second = 0"));
            Expect(!verify(),"late settings change cancels notice");
            File.WriteAllText(other,sample);
            File.WriteAllText(file,sample.Replace("Second = 1","Second = 0"));
            Expect(!verify(),"same-header same-size edit cancels notice");
            File.Delete(other);
            Expect(capture.Invoke(null,new object[]{file,other})==null,"missing options prevent notice");
            foreach(var wrong in new[]{"",header,id+header,header+"## Plugin GUID: Wrong\r\n",
                header+id,header+id+"[Controls]\r\n# Comment = ignore\r\nEnabled = true\r\nEnabled = false\r\n",
                header.Replace("RAFT","Raft")+id,header.Replace(version,"6.0.5")+id})
            {
                File.WriteAllText(file,wrong);
                Expect(!Accept(file,version),"Wrong or incomplete settings header");
            }
            File.WriteAllText(file,sample);
            using(var locked=new FileStream(file,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
            {
                Expect(!Accept(file,version),"Settings still in use");
                locked.SetLength(4194305);
            }
            Expect(!Accept(file,version),"Oversized input");
        }
        finally{Directory.Delete(folder,true);}
    }
}
