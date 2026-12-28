// Offline metadata only. No runtime hooks, plugin construction or game sessions.
using System;
using System.IO;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx;
using HarmonyLib;

internal static class ItemTriggerTests
{
    const BindingFlags Methods=BindingFlags.NonPublic|BindingFlags.Static;
    static int checks;
    static void Check(bool ok,string test)
    {
        if(!ok)throw new InvalidDataException(test);
        ++checks;
    }
    static int Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve+=(sender,ev)=>{
            string leaf=new AssemblyName(ev.Name).Name+".dll";
            foreach(var dir in new[]{args[1],args[2]})
            {
                var file=Path.Combine(dir,leaf);
                if(File.Exists(file))return Assembly.LoadFrom(file);
            }
            return null;
        };
        try
        {
            Verify(args);
            Console.WriteLine("Independent item activation checks passed "+checks);
            return 0;
        }
        catch(Exception e){Console.Error.WriteLine(e);return 1;}
    }
    static void Verify(string[] args)
    {
        var dll=Assembly.LoadFrom(args[0]);
        var trigger=dll.GetType("Oathforge.ItemTrigger",true);
        var helper=dll.GetType("Oathforge.StartupHelpers",true);
        var profiler=Assembly.LoadFrom(args[3]);
        var approved=profiler.GetName().Version.ToString()=="1.3.10.0";
        bool Known(params Assembly[] modules)=>(bool)trigger.GetMethod("KnownProfiler",Methods)
            .Invoke(null,new object[]{modules});
        Check(!Known(dll),"absent profiler");
        Check(Known(dll,profiler)==approved,"reviewed profiler");
        Check(!Known(profiler,profiler),"duplicate");
        var fake=AppDomain.CurrentDomain.DefineDynamicAssembly(profiler.GetName(),AssemblyBuilderAccess.Run);
        Check(!Known(fake) && !Known(fake,profiler),"wrong module");
        bool writes=(bool)helper.GetMethod("ProfilerAllows",Methods).Invoke(null,new object[]{new[]{profiler},true});
        Check(writes!=approved,"independent grouping guard retained");
        var target=trigger.GetMethod("Lookup",Methods).Invoke(null,null) as MethodInfo;
        Check(target!=null && target==typeof(MetadataHelper).GetMethod("GetMetadata",new[]{typeof(Type)}),
            "expected public lookup, not settings or constructor");
        var callback=trigger.GetMethod("Observe",Methods);
        var argsInfo=callback.GetParameters();
        Check(callback.ReturnType==typeof(void) && argsInfo.Length==3 && argsInfo[0].ParameterType==typeof(Type) &&
              argsInfo[1].ParameterType==typeof(BepInPlugin) && argsInfo[2].ParameterType==typeof(MethodBase),
              "read only observer");
        var empty=new Patch[0];
        const string owner="001.oathforge.config";
        Patch Entry(MethodInfo method,string id=owner,int priority=400,bool wrap=false)=>
            new Patch(method,0,id,priority,Array.Empty<string>(),Array.Empty<string>(),false,wrap,null);
        var own=new[]{Entry(callback)};
        bool Own(Patches p)=>(bool)trigger.GetMethod("Own",Methods).Invoke(null,new object[]{p,callback});
        Check(Own(new Patches(empty,own,empty,empty,empty)),"postfix");
        Check(!Own(null),"missing owners");
        Check(!Own(new Patches(empty,empty,empty,empty,empty)),"empty observer");
        Check(!Own(new Patches(own,own,empty,empty,empty)),"extra prefix");
        Check(!Own(new Patches(empty,own,own,empty,empty)),"extra transpiler");
        Check(!Own(new Patches(empty,own,empty,own,empty)),"extra finalizer");
        Check(!Own(new Patches(empty,own,empty,empty,own)),"extra IL manipulator");
        foreach(var row in new[]{Entry(callback,"other"),Entry(callback,priority:1),Entry(target),Entry(callback,wrap:true)})
        {
            Check(!Own(new Patches(empty,new[]{row},empty,empty,empty)),"changed patch");
            Check(!Own(new Patches(empty,new[]{own[0],row},empty,empty,empty)),"another owner");
        }
        var type=Assembly.LoadFrom(args[4]).GetType("Southsil.Armor.SouthsilArmor",true);
        var selection=trigger.GetMethod("Selected",Methods);
        const string southsil="[SouthsilArmor 3.2.3] (southsil.SouthsilArmor)";
        const string dragon="[Dragonlands 1.1.2] (M2Valheim.Dragonlands)";
        bool Selected(Type t,BepInPlugin m,string window=southsil)=>
            (bool)selection.Invoke(null,new object[]{window,t,m});
        const string id="southsil.SouthsilArmor",name="SouthsilArmor",version="3.2.3";
        var good=new BepInPlugin(id,name,version);
        Check(Selected(type,good),"authentic assembly");
        Check(!Selected(type,null) && !Selected(null,good),"missing identity");
        Check(!Selected(type,new BepInPlugin(id,name,"3.2.4")),"new plugin");
        Check(!Selected(type,new BepInPlugin("another",name,version)),"changed id");
        Check(!Selected(type,new BepInPlugin(id,"another",version)),"changed name");
        Check(!Selected(typeof(ItemTriggerTests),good),"different type");
        var copy=fake.DefineDynamicModule("copy").DefineType(type.FullName,TypeAttributes.Public).CreateType();
        Check(!Selected(copy,good),"lookalike type");
        var dragonType=Assembly.LoadFrom(args[5]).GetType("Dragonlands.Plugin",true);
        var dragonInfo=new BepInPlugin("M2Valheim.Dragonlands","Dragonlands","1.1.2");
        Check(Selected(dragonType,dragonInfo,dragon),"real Dragonlands trigger");
        Check(!Selected(dragonType,dragonInfo) && !Selected(type,good,dragon),"reversed windows");
        Check(!Selected(dragonType,good,dragon) && !Selected(type,dragonInfo,dragon),"reversed types");
        Check(!Selected(dragonType,dragonInfo,dragon+".") && !Selected(type,good,null),"unexpected window");
        Check(!Selected(dragonType,new BepInPlugin("M2Valheim.Dragonlands","Dragonlands","1.1.3"),dragon),
            "updated Dragonlands");
        var identity=dll.GetType("Oathforge.LanguageLead",true).GetMethod("QuickIdentity",Methods);
        bool Reviewed(Guid guid,string name,Stream stream)=>(bool)identity.Invoke(null,new object[]{guid,name,stream});
        using(var f=File.OpenRead(args[6]))
        using(var module=Mono.Cecil.ModuleDefinition.ReadModule(f))
        {
            var mvid=module.Mvid;
            var moduleName=module.Assembly.Name.Name;
            var typeDef=module.GetType("QuickTeleport.QuickTeleportPlugin");
            Check(typeDef!=null && typeDef.BaseType.FullName=="BepInEx.BaseUnityPlugin","QuickTeleport plugin class");
            foreach(var reference in module.GetTypeReferences())
                if(reference.FullName=="UnityEngine.AssetBundle" || reference.FullName=="UnityEngine.Resources" ||
                   reference.FullName=="Dragonlands.Plugin")throw new Exception("unreviewed resource reference");
            f.Position=175;
            Check(Reviewed(mvid,moduleName,f) && f.Position==175,"2.1.0 MVID, hash and position");
            Check(!Reviewed(Guid.Empty,moduleName,f) && !Reviewed(mvid,"renamed",f),"changed QuickTeleport identity");
            using(var altered=new MemoryStream(new byte[485376],false))
                Check(!Reviewed(mvid,moduleName,altered),"changed QuickTeleport assembly");
            using(var wrong=new MemoryStream(new byte[485375],false))
                Check(!Reviewed(mvid,moduleName,wrong),"changed QuickTeleport size");
        }
    }
}
