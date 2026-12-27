// Metadata only. No game, profile, live hooks or third-party callbacks.
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using HarmonyLib;

static class ItemHookTests
{
    static int count;
    const BindingFlags NonPublicStatic=BindingFlags.NonPublic|BindingFlags.Static;
    static void Check(bool ok,string reason)
    {
        count++;
        if(!ok)throw new InvalidOperationException(reason);
    }
    static int Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve+=(s,ev)=>{
            var name=new AssemblyName(ev.Name).Name+".dll";
            foreach(var root in new[]{args[1],args[2]}){
                var file=Path.Combine(root,name);
                if(File.Exists(file))return Assembly.LoadFrom(file);
            }
            return null;
        };
        try{Verify(args[0],args[3],args.Length>4?args[4]:null);Console.WriteLine("Item callback guard checks passed "+count);return 0;}
        catch(Exception e){Console.Error.WriteLine(e);return 1;}
    }

    static void Verify(string dll,string source,string monitorSource)
    {
        var helper=Assembly.LoadFrom(dll).GetType("Oathforge.StartupHelpers",true);
        var profiler=Assembly.LoadFrom(source).GetType("LoadTimeProfiler.DeepLobbyAttributionProfiler",true);
        var valid=helper.GetMethod("Compatible",NonPublicStatic);
        bool Matches(Patches info,bool attached=true) =>
            (bool)valid.Invoke(null,new object[]{info,attached});
        const string timer="sighsorry.LoadTimeProfiler.deep-lobby-attribution";
        const string self="oathforge.startup.private.itemsettings";
        var pre=profiler.GetMethod("ProfiledCallbackPrefix",NonPublicStatic);
        var fin=profiler.GetMethod("ProfiledCallbackFinalizer",NonPublicStatic);
        var begin=helper.GetMethod("Begin",NonPublicStatic);
        var end=helper.GetMethod("End",NonPublicStatic);
        var empty=Array.Empty<Patch>();
        Patch Hook(MethodInfo m,string owner,int index,int priority,bool wrap=false,string before=null,string after=null) =>
            new Patch(m,index,owner,priority,before==null?Array.Empty<string>():new[]{before},
                after==null?Array.Empty<string>():new[]{after},false,wrap,null);
        var approval=helper.GetMethod("ProfilerAllows",NonPublicStatic);
        bool AllowedList(Assembly[] modules,bool config)=>(bool)approval.Invoke(null,new object[]{modules,config});
        var approved=profiler.Assembly;
        Check(AllowedList(Array.Empty<Assembly>(),false),"no coalescer");
        Check(AllowedList(new[]{approved},true) && !AllowedList(new[]{approved},false),"reviewed profiler requires settings");
        Check(AllowedList(new[]{helper.Assembly,approved},true) && AllowedList(new[]{helper.Assembly},false),
            "independent unrelated update");
        Check(!AllowedList(new[]{approved,approved},true) && !AllowedList(null,true) &&
              !AllowedList(new Assembly[]{null},true),"duplicate and uncertain inventories");
        var fake=AppDomain.CurrentDomain.DefineDynamicAssembly(approved.GetName(),System.Reflection.Emit.AssemblyBuilderAccess.Run);
        Check(!AllowedList(new Assembly[]{fake},true) && !AllowedList(new Assembly[]{approved,fake},true),
            "unchanged display name with different implementation");
        var parser=helper.GetMethod("ConfigAllowsGrouping",NonPublicStatic);
        bool Allows(string text,bool translation=false)=>(bool)parser.Invoke(null,new object[]{text,translation});
        const string key="ConfigWriteCoalescingEnabled";
        const string validConfig="[General]\r\n"+key+" = false";
        Check(Allows(validConfig),"exact config");
        Check(!Allows(validConfig,true) && Allows(validConfig.Replace(key,"LocalizationCacheEnabled"),true),"separate localization setting");
        Check(!Allows(validConfig+"\nLocalizationCacheEnabled = true",true),"competing translation reader");
        Check(!Allows(validConfig+"\nLocalizationCacheEnabled = false\nLocalizationCacheEnabled = true",true),"ambiguous translation reader");
        Check(Allows("# "+key+" = true\n"+validConfig+"\n[Logging.Mods]\nplugin=Errors"),"comment and unrelated keys");
        foreach(var bad in new[]{null,"",key+"=false","[Other]\n"+key+"=false",validConfig+"\n"+key+"=false",
            validConfig+"\n"+key+"=true",validConfig+"\n"+key.ToLowerInvariant()+"=true",validConfig+"\n[General]",validConfig+"\n[general]",
            validConfig+"\n[Other]\n"+key+"=false",validConfig+"\n?",validConfig+"!","# "+validConfig.Replace("\r\n"," "),
            "[General]\n"+key+"=true",validConfig+"\0",validConfig+"\n[",validConfig+"\n[#] ]","[General]\n# "+key+"=false",
            validConfig+"\n#"+new string('x',1048576)})Check(!Allows(bad),"competing writer uncertainty");

        var surface=helper.GetMethod("ConfigHooks",NonPublicStatic);
        bool Surface(Patches h,bool save,bool menu,bool item) =>
           (bool)surface.Invoke(null,new object[]{h,save,menu,item});
        const string menuId="oathforge.startup.menucomments",itemId="oathforge.startup.registration.itemsettings";
        MethodInfo Fn(string type,string name)=>helper.Assembly.GetType("Oathforge."+type,true).GetMethod(name,NonPublicStatic);
        Patch Mk(string type,string owner,string name)=>Hook(Fn(type,name),owner,0,400);
        var ip=Mk("RegistrationWrites",itemId,"BeforeSave");
        var io=Mk("RegistrationWrites",itemId,"AfterSave");
        var ir=Mk("RegistrationWrites",itemId,"BeforeReload");
        var mp=Mk("MenuComments",menuId,"Begin");
        var mt=Mk("Descriptions",menuId,"Rewrite");
        var mf=Mk("MenuComments",menuId,"Finish");
        var mr=Mk("MenuComments",menuId,"CheckReload");
        var all=new Patches(new[]{ip,mp},new[]{io},new[]{mt},new[]{mf},empty);
        var both=new Patches(new[]{ir,mr},empty,empty,empty,empty);
        Check(Surface(all,true,true,true) && Surface(both,false,true,true),"shared menu and item pair");
        Check(Surface(new Patches(new[]{ip},new[]{io},empty,empty,empty),true,false,true),"item pass alone");
        Check(Surface(new Patches(new[]{mp},empty,new[]{mt},new[]{mf},empty),true,true,false),"menu alone");
        Check(!Surface(all,true,false,true) && !Surface(both,false,false,true),"menu disallowed after transition");
        foreach(var bad in new[]{
            new Patches(new[]{ip,mp},empty,new[]{mt},new[]{mf},empty),
            new Patches(new[]{ip,mp},new[]{io,io},new[]{mt},new[]{mf},empty),
            new Patches(new[]{ip,ip},new[]{io},new[]{mt},new[]{mf},empty),
            new Patches(new[]{ip,mp},new[]{ip},new[]{mt},new[]{mf},empty),
            new Patches(new[]{ip,mp},new[]{io},new[]{mt},new[]{mf},new[]{ip}),
            new Patches(new[]{ip,mp},new[]{io},new[]{mt},empty,empty),
            new Patches(new[]{ip,mp},new[]{Hook(io.PatchMethod,"other",0,400)},new[]{mt},new[]{mf},empty),
            new Patches(new[]{ip,mp},new[]{Hook(io.PatchMethod,itemId,0,410)},new[]{mt},new[]{mf},empty),
            new Patches(new[]{ip,mp},new[]{Hook(io.PatchMethod,itemId,0,400,true)},new[]{mt},new[]{mf},empty),
            new Patches(new[]{ip,mp},new[]{Hook(io.PatchMethod,itemId,0,400,false,"foreign")},new[]{mt},new[]{mf},empty)})
             Check(!Surface(bad,true,true,true),"changed write surface");
        var binds=helper.GetMethod("BindHooks",NonPublicStatic);
        bool BindMatches(Patches h,int at,bool p,bool t)=>(bool)binds.Invoke(null,new object[]{h,at,p,t});
        const string configId="001.oathforge.config";
        var bp=Mk("ConfigBatch",configId,"BeforeSave");
        var br=Mk("ConfigBatch",configId,"BeforeReload");
        var bt=Mk("Descriptions",configId,"Rewrite");
        var bc=Mk("ConstructorSaves",configId,"Rewrite");
        var bpairs=new Patches(new[]{bp},empty,new[]{bt},empty,empty);
        var bback=new Patches(new[]{br},empty,empty,empty,empty);
        var bchange=new Patches(empty,empty,new[]{bc},empty,empty);
        Check(BindMatches(bpairs,0,true,true) && BindMatches(bback,1,true,false) &&
              BindMatches(bchange,2,false,true),"verified binding window");
        Check(!BindMatches(bpairs,1,true,true) && !BindMatches(bchange,0,false,true) &&
              !BindMatches(bback,0,true,false),"different site or method");
        Check(!BindMatches(null,0,true,true) && !BindMatches(null,2,false,true) &&
              BindMatches(null,1,false,false),"owner vanished");
        Check(!BindMatches(new Patches(new[]{bp},new[]{io},new[]{bt},empty,empty),0,true,true),
            "new ordinary callback");
        Check(!BindMatches(new Patches(new[]{bp},empty,new[]{bt},empty,new[]{io}),0,true,true),
            "new IL callback");
        Check(!BindMatches(new Patches(new[]{Hook(ip.PatchMethod,configId,0,400)},empty,new[]{bt},empty,empty),0,true,true),
            "unrelated method claiming ownership");
        Check(!BindMatches(new Patches(new[]{bp,bp},empty,new[]{bt},empty,empty),0,true,true),"duplicate owner");
        Check(BindMatches(new Patches(empty,empty,new[]{bt},empty,empty),0,false,true) &&
              BindMatches(new Patches(new[]{bp},empty,empty,empty,empty),0,true,false),"separate opt outs");
        var left=Hook(begin,self,0,400);
        var right=Hook(end,self,0,400);
        var first=Hook(pre,timer,1,int.MaxValue);
        var last=Hook(fin,timer,1,int.MinValue);
        var prefixes=new[]{left,first};
        var ends=new[]{right,last};
        Patches Pair(Patch[] ps,Patch[] fs)=>new Patches(ps,empty,empty,fs,empty);
        Check(Matches(null,false) && !Matches(null),"empty installation");
        Check(Matches(Pair(empty,empty),false) && !Matches(Pair(empty,empty)),"empty hook lists");
        Check(Matches(Pair(new[]{left},new[]{right})),"own hooks only");
        Check(!Matches(Pair(new[]{left},new[]{right}),false),"duplicate setup");
        Check(!Matches(Pair(new[]{first},new[]{last}),false),"timer before listener");
        Check(Matches(Pair(prefixes,ends)),"reviewed callback pair rejected");
        if(monitorSource!=null){
            const string observer="valheimmods.ValPerfMonitor.loadpatches";
            var watch=Assembly.LoadFrom(monitorSource).GetType("ValPerfMonitor.LoadPatches",true);
            var enter=watch.GetMethod("Prefix",NonPublicStatic);
            var exit=watch.GetMethod("Finalizer",NonPublicStatic);
            foreach(var mine in new[]{0,1}){
                int vm=1-mine;
                var p=new Patch[3];var f=new Patch[3];
                p[mine]=Hook(begin,self,mine,400);
                f[mine]=Hook(end,self,mine,400);
                p[vm]=Hook(enter,observer,vm,800);
                f[vm]=Hook(exit,observer,vm,0);
                p[2]=Hook(pre,timer,2,int.MaxValue);
                f[2]=Hook(fin,timer,2,int.MinValue);
                Check(Matches(Pair(p,f)),"both timing pairs");
                Check(!Matches(Pair(p,f),false),"three pairs without listener");
                foreach(var side in new[]{p,f})
                    for(int i=0;i<3;i++){
                        var old=side[i];var fn=old.PatchMethod;var id=old.owner;int priority=old.priority;
                        foreach(var wrong in new[]{Hook(fn,id,3,priority),Hook(fn,id,i,priority^1),
                            Hook(fn,"unknown",i,priority),Hook(fn,id,i,priority,true),
                            Hook(fn,id,i,priority,false,"external"),Hook(fn,id,i,priority,false,null,"external"),
                            Hook(side[(i+1)%3].PatchMethod,id,i,priority),side[(i+1)%3]}){
                            side[i]=wrong;
                            Check(!Matches(Pair(p,f)),"changed timing chain");
                        }
                        side[i]=old;
                    }
                Check(!Matches(new Patches(p,new[]{left},empty,f,empty)),"extra observer postfix");
                Check(!Matches(new Patches(p,empty,new[]{left},f,empty)),"extra observer rewrite");
                Check(!Matches(new Patches(p,empty,empty,f,new[]{left})),"extra observer IL hook");
                Check(!Matches(Pair(new[]{p[0],p[1],p[2],p[2]},new[]{f[0],f[1],f[2],f[2]})),"fourth timer");
                Check(Matches(Pair(p,f)),"both pairs restored");
            }
        }
        Check(!Matches(Pair(prefixes,ends),false),"unexpected existing pair");
        foreach(var ps in new[]{empty,new[]{left},new[]{first},prefixes,new[]{first,left},
            new[]{first,first},new[]{left,left},new[]{left,first,first}})
            foreach(var fs in new[]{empty,new[]{right},new[]{last},ends,new[]{last,right},
                new[]{last,last},new[]{right,right},new[]{right,last,last}}){
                bool ok=ps.Length==1&&fs.Length==1&&ps[0]==left&&fs[0]==right ||
                        ReferenceEquals(ps,prefixes)&&ReferenceEquals(fs,ends);
                Check(Matches(Pair(ps,fs))==ok,"missing, reordered or duplicate callbacks");
            }
        var extras=new[]{Hook(begin,"other",0,400)};
        Check(!Matches(new Patches(prefixes,extras,empty,ends,empty)),"extra postfix");
        Check(!Matches(new Patches(prefixes,empty,extras,ends,empty)),"extra transpiler");
        Check(!Matches(new Patches(prefixes,empty,empty,ends,extras)),"extra IL manipulator");
        Check(!Matches(new Patches(empty,empty,empty,empty,extras),false),"preexisting IL manipulator");
        foreach(var fn in new[]{pre,fin,begin,end})
            foreach(var owner in new[]{timer,self,"changed"}){
                var x=Hook(fn,owner,1,int.MaxValue);
                var y=Hook(fn,owner,1,int.MinValue);
                Check(Matches(Pair(new[]{left,x},ends))==(owner==timer && fn==pre),"wrong prefix");
                Check(Matches(Pair(prefixes,new[]{right,y}))==(owner==timer && fn==fin),"wrong finalizer");
            }
        foreach(var role in new[]{0,1,2,3}){
            var fn=new[]{begin,end,pre,fin}[role];
            int i=role<2?0:1, priority=role<2?400:role==2?int.MaxValue:int.MinValue;
            var id=i==0?self:timer;
            foreach(var changed in new[]{Hook(fn,id,i+1,priority),Hook(fn,id,i,300),
                Hook(fn,id,i,priority,true),Hook(fn,id,i,priority,false,"other"),
                Hook(fn,id,i,priority,false,null,"other")}){
                var ps=new[]{left,first};var fs=new[]{right,last};
                if(role%2==0)ps[i]=changed;else fs[i]=changed;
                Check(!Matches(Pair(ps,fs)),"changed order, wrapper or dependency");
            }
        }
    }
}
