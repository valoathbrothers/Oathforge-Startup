using System;
using System.IO;
using System.Reflection;
using System.Threading;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;

namespace Oathforge
{
    // Verified configuration integration for the public loader.
    internal static partial class StartupHelpers
    {
        // The dispatch table has already matched the exact loading message. Validate
        // the real plugin and helper modules as well as the file on every bind.
        // Called exclusively by ConfigBatch on the loading thread.
        private static BindingTarget verified,verifiedMonster;
        private static Guid owner,monsterOwner;
        internal static bool Library(BindingTarget target,string path,string root,MethodBase caller)
        {
            if(caller==null || caller.DeclaringType?.FullName!="TherzieLibrary.ConfigLayoutEngine" ||
               !((caller.Name=="Bind" && caller.IsStatic) || (caller.Name=="BindHere" && !caller.IsStatic)) ||
               caller.Module.ModuleVersionId!=new Guid("2e26dc12-7e3f-4821-b786-3841bab06706"))return false;
            bool monster=target.FileName=="Therzie.Monstrum.cfg";
            if(!monster && target.FileName!="Therzie.Warfare.cfg")return false;
            if(target==verified || target==verifiedMonster)return target.Matches(path,root,monster?monsterOwner:owner);
            if(!Chainloader.PluginInfos.TryGetValue(monster?"Therzie.Monstrum":"Therzie.Warfare",out var plugin))return false;
            foreach(var asm in AppDomain.CurrentDomain.GetAssemblies())
                if(!asm.IsDynamic && asm.GetName().Name==(monster?"Monstrum":"Warfare") &&
                   String.Equals(asm.Location,plugin.Location,StringComparison.OrdinalIgnoreCase) &&
                   target.Matches(path,root,asm.ManifestModule.ModuleVersionId)){
                    if(monster){monsterOwner=asm.ManifestModule.ModuleVersionId;verifiedMonster=target;}
                    else {owner=asm.ManifestModule.ModuleVersionId;verified=target;}
                    return true;
                }
            return false;
        }

        // ItemStacks adds additional item definitions after its initial menu pass.
        // Reuse the existing constructor-only writer during one verified registration.
        // No patch on ObjectDB, any item, inventory, simulation or graphics method.
        private const string Id="oathforge.startup.private.itemsettings";
        private static Harmony listener;
        private static ManualLogSource logger;
        private static FieldInfo registry;
        private static ConfigFile settings;
        private static MethodBase constructor;
        private static Thread main;
        private static bool entered,disabled;
        // This exact profiler uses a void stopwatch prefix and a void timing
        // finalizer. Neither can suppress the item method or replace an exception.
        private static bool Timer(Patch patch,string method)
        {
            if(patch.owner!="valheimmods.ValPerfMonitor.loadpatches")return false;
            var fn=patch.PatchMethod;
            return fn!=null && fn.IsStatic && fn.ReturnType==typeof(void) &&
                fn.Module.ModuleVersionId==new Guid("4a7810a6-0501-4117-9d47-e8e7c780b81c") &&
                fn.DeclaringType.FullName=="ValPerfMonitor.LoadPatches" && fn.Name==method;
        }
        private static bool Compatible(Patches info,bool attached)
        {
            if(info==null)return !attached;
            if(info.Transpilers.Count!=0 || info.Postfixes.Count!=0)return false;
            int prefixes=0,ends=0,timers=0,stops=0;
            foreach(var patch in info.Prefixes){
                if(patch.owner==Id && patch.PatchMethod.DeclaringType==typeof(StartupHelpers) && patch.PatchMethod.Name=="Begin")prefixes++;
                else if(Timer(patch,"Prefix"))timers++;
                else return false;
            }
            foreach(var patch in info.Finalizers){
                if(patch.owner==Id && patch.PatchMethod.DeclaringType==typeof(StartupHelpers) && patch.PatchMethod.Name=="End")ends++;
                else if(Timer(patch,"Finalizer"))stops++;
                else return false;
            }
            return timers==stops && timers<=1 && prefixes==ends && prefixes==(attached?1:0);
        }
        internal static void Watch(ManualLogSource log, ConfigFile file,FieldInfo field,MethodBase ctor)
        {
            if(disabled || listener!=null || entered || !(ctor is ConstructorInfo) || log==null)return;
            try
            {
                var outer=AccessTools.DeclaredMethod(field.DeclaringType,"ModifyItemStackSizeAndWeight");
                if(outer==null || !outer.IsStatic || outer.ReturnType!=typeof(void) ||
                   outer.Module.ModuleVersionId!=ctor.Module.ModuleVersionId || outer.GetParameters().Length!=1 ||
                   outer.GetParameters()[0].ParameterType.FullName!="ObjectDB"){
                    log.LogInfo("Item registration signature changed. Keeping standard writes.");return;
                }
                var current=Harmony.GetPatchInfo(outer);
                if(!Compatible(current,false)){
                    log.LogInfo("Item registration already patched by "+string.Join(",",current.Owners));return;
                }
                logger=log;registry=field;settings=file;constructor=ctor;main=Thread.CurrentThread;
                listener=new Harmony(Id);
                listener.Patch(outer,prefix:new HarmonyMethod(typeof(StartupHelpers),"Begin"),
                    finalizer:new HarmonyMethod(typeof(StartupHelpers),"End"));
                log.LogInfo("Item registration ready for the next settings pass.");
            }
            catch(Exception e){Stop();log.LogInfo("Item registration retained standard writes. "+e.GetBaseException().Message);}
        }
        internal static void Disable()
        {
            disabled=true;
            Stop();
        }
        private static void Stop()
        {
            var old=listener;
            listener=null;
            if(old==null)return;
            try {old.UnpatchSelf();} catch(Exception e){logger.LogWarning(e.GetBaseException().Message);}
            main=null;logger=null;registry=null;settings=null;constructor=null;
        }
        private static void Begin(MethodBase __originalMethod,out RegistrationWrites __state)
        {
            __state=null;
            if(listener==null || entered || main!=Thread.CurrentThread)return;
            RegistrationWrites window=null;
            try
            {
                var info=Harmony.GetPatchInfo(__originalMethod);
                if(!Compatible(info,true)){logger.LogInfo("Item registration ownership changed.");Stop();return;}
                window=new RegistrationWrites(logger,settings,registry,constructor);
                if(!window.OpenWrites()){logger.LogInfo("Item registration retained standard writes because the writer was unavailable.");window.Dispose();Stop();return;}
                entered=true;
                __state=window;
                logger.LogInfo("Item registration collecting automatic settings saves.");
            }
            catch(Exception e){logger.LogInfo("Keeping ordinary item config saves. "+e.GetBaseException().Message);
                try {window?.Dispose();}finally{Stop();}}
        }
        private static void End(RegistrationWrites __state)
        {
            if(__state==null)return;
            try {__state.Dispose();}finally{Stop();}
        }
    }
}
