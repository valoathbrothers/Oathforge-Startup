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
        private static MethodBase constructor, target;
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
        // The connection profiler attaches after the menu and leaves before
        // gameplay. Its two reviewed callbacks only time the original call.
        // Both paths of its finalizer return the original exception. Accept
        // the exact observed pair only while we still own both our callbacks.
        private const string ProfileId="sighsorry.LoadTimeProfiler.deep-lobby-attribution";
        private static bool Bare(Patch p,int index,int priority) =>
            p!=null && p.index==index && p.priority==priority && !p.wrapTryCatch &&
            p.before?.Length==0 && p.after?.Length==0;
        private static bool Profile(Patch p,bool prefix,int index=1)
        {
            if(!Bare(p,index,prefix?int.MaxValue:int.MinValue) || p.owner!=ProfileId)return false;
            var m=p.PatchMethod;
            if(m==null || !m.IsStatic || !m.IsPrivate || m.IsGenericMethod ||
               m.DeclaringType?.FullName!="LoadTimeProfiler.DeepLobbyAttributionProfiler" ||
               m.Module.Assembly.IsDynamic ||
               m.Module.Assembly.FullName!="LoadTimeProfiler, Version=1.3.7.0, Culture=neutral, PublicKeyToken=null" ||
               m.Module.ModuleVersionId!=new Guid("b4d74047-29ce-4ae2-bf8e-1b50e1c59f11") ||
               m.MetadataToken!=(prefix?0x060000E5:0x060000E6) ||
               m.Name!=(prefix?"ProfiledCallbackPrefix":"ProfiledCallbackFinalizer") ||
               !Unmodified(m))return false;
            var state=m.DeclaringType.GetNestedType("CallbackState",BindingFlags.Public|BindingFlags.NonPublic);
            var a=m.GetParameters();
            if(state==null || a.Length!=2)return false;
            if(prefix)return m.ReturnType==typeof(void) && a[0].ParameterType==typeof(MethodBase) &&
                a[0].Name=="__originalMethod" && a[1].Name=="__state" && a[1].IsOut &&
                a[1].ParameterType==state.MakeByRefType();
            return m.ReturnType==typeof(Exception) && a[0].ParameterType==state && a[0].Name=="__state" &&
                a[1].ParameterType==typeof(Exception) && a[1].Name=="__exception";
        }
        // With both timing tools installed, preserve all three distinct
        // priorities. These two void callbacks inspect their own timer state.
        // They neither replace the method result nor edit config files.
        private static bool ObservedTimer(Patch patch,bool prefix,int index)
        {
            if(!Bare(patch,index,prefix?800:0) || !Timer(patch,prefix?"Prefix":"Finalizer"))return false;
            var m=patch.PatchMethod;
            if(!m.IsPrivate || m.IsGenericMethod || m.Module.Assembly.IsDynamic ||
               m.Module.Assembly.FullName!="ValPerfMonitor, Version=1.6.1.0, Culture=neutral, PublicKeyToken=null" ||
               m.MetadataToken!=(prefix?0x06000498:0x06000499) || !Unmodified(m) ||
               m.GetMethodBody()?.GetILAsByteArray()?.Length!=(prefix?106:201))return false;
            var a=m.GetParameters();
            if(prefix)return a.Length==1 && a[0].ParameterType==typeof(bool).MakeByRefType() &&
                  a[0].IsOut && a[0].Name=="__state";
            return a.Length==2 && a[0].ParameterType==typeof(MethodBase) && a[0].Name=="__originalMethod" &&
                a[1].ParameterType==typeof(bool) && a[1].Name=="__state";
        }
        private static bool TimedRegistration(Patches info)
        {
            var p=info.Prefixes;var f=info.Finalizers;
            // The connection timer must arrive last. Only the two startup
            // pairs may trade registration order. Each must be complete.
            int mine=p[0]?.owner==Id?0:1;
            int monitor=1-mine;
            return Bare(p[mine],mine,400) && Bare(f[mine],mine,400) &&
                Ours(p[mine],"Begin") && Ours(f[mine],"End") &&
                ObservedTimer(p[monitor],true,monitor) && ObservedTimer(f[monitor],false,monitor) &&
                p[monitor].PatchMethod.Module==f[monitor].PatchMethod.Module &&
                Profile(p[2],true,2) && Profile(f[2],false,2) && p[2].PatchMethod.Module==f[2].PatchMethod.Module;
        }
        internal static bool Unmodified(MethodBase m)
        {
            if(m==null)return false;
            var h=Harmony.GetPatchInfo(m);
            return h==null || (h.Prefixes.Count==0 && h.Postfixes.Count==0 && h.Transpilers.Count==0 &&
                h.Finalizers.Count==0 && h.ILManipulators.Count==0);
        }
        // Validate the whole shared Save/Reload surface. Backpack comments
        // affect a different file. Neither owner can authorize a partial pair.
        private static bool Uses(Patch patch,Type type,string owner,string method) =>
            patch!=null && patch.owner==owner && patch.priority==400 && !patch.wrapTryCatch &&
            patch.before?.Length==0 && patch.after?.Length==0 && patch.PatchMethod!=null &&
            patch.PatchMethod==type.GetMethod(method,BindingFlags.NonPublic|BindingFlags.Static);
        // 0 = Save, 1 = Reload, 2 = OnSettingChanged. Only the startup
        // phase patches from the current assembly have these exact signatures.
        internal static bool BindHooks(Patches h,int at,bool prefix,bool rewrite)
        {
            if(at<0 || at>2 || (at==1 && rewrite) || (at==2 && prefix))return false;
            if(h==null)return !prefix && !rewrite;
            if(h.ILManipulators.Count!=0 || h.Postfixes.Count!=0 || h.Finalizers.Count!=0 ||
               h.Prefixes.Count!=(prefix?1:0) || h.Transpilers.Count!=(rewrite?1:0))return false;
            const string id="001.oathforge.config";
            return (!prefix || Uses(h.Prefixes[0],typeof(ConfigBatch),id,at==0?"BeforeSave":"BeforeReload")) &&
                   (!rewrite || Uses(h.Transpilers[0],at==0?typeof(Descriptions):typeof(ConstructorSaves),id,"Rewrite"));
        }
        internal static bool ConfigHooks(Patches h,bool save,bool menu,bool item)
        {
            if(h==null)return !menu && !item;
            if(h.ILManipulators.Count!=0 || h.Prefixes.Count!=(menu?1:0)+(item?1:0) ||
               h.Postfixes.Count!=(save && item?1:0) ||
               h.Transpilers.Count!=(save && menu?1:0) || h.Finalizers.Count!=(save && menu?1:0))return false;
            const string items=RegistrationWrites.Id+".itemsettings";
            const string comments=MenuComments.Id;
            bool seenMenu=false,seenItem=false;
            foreach(var p in h.Prefixes)
            {
                if(item && !seenItem && Uses(p,typeof(RegistrationWrites),items,save?"BeforeSave":"BeforeReload"))seenItem=true;
                else if(menu && !seenMenu && Uses(p,typeof(MenuComments),comments,save?"Begin":"CheckReload"))seenMenu=true;
                else return false;
            }
            return (!save || !item || Uses(h.Postfixes[0],typeof(RegistrationWrites),items,"AfterSave")) &&
                   (!save || !menu || (Uses(h.Transpilers[0],typeof(Descriptions),comments,"Rewrite") &&
                                        Uses(h.Finalizers[0],typeof(MenuComments),comments,"Finish")));
        }
        internal static bool WriterSafe(MethodBase ctor,MethodBase save,MethodBase reload)
        {
            // In the world pass even our own menu hooks must be gone.
            return Unmodified(ctor) &&
                ConfigHooks(Harmony.GetPatchInfo(save),true,!entered && MenuComments.Attached,true) &&
                ConfigHooks(Harmony.GetPatchInfo(reload),false,!entered && MenuComments.ChecksReload,true) &&
                (!entered || (listener!=null && target!=null && ctor==constructor && Compatible(Harmony.GetPatchInfo(target),true)));
        }

        internal static bool ConfigAllowsGrouping(string document,bool translation)
        {
            if(string.IsNullOrEmpty(document) || document.Length>1048576 ||
               document.IndexOfAny(new[]{'\0','\ufffd'})>=0)return false;
            string key=translation?"LocalizationCacheEnabled":"ConfigWriteCoalescingEnabled";
            bool general=false,seenSection=false,found=false;
            using(var reader=new StringReader(document))
            {
                string row;
                while((row=reader.ReadLine())!=null)
                {
                    row=row.Trim();
                    if(row.Length==0 || row[0]=='#')continue;
                    if(row[0]=='[')
                    {
                        if(row.Length<3 || row[row.Length-1]!=']' || row.IndexOf(']')!=row.Length-1 ||
                           row.IndexOf('[',1)>=0)return false;
                        general=row=="[General]";
                        if(general && seenSection)return false;
                        if(general)seenSection=true;
                        else if(string.Equals(row.Substring(1,row.Length-2).Trim(),"General",StringComparison.OrdinalIgnoreCase))return false;
                        continue;
                    }
                    int i=row.IndexOf('=');
                    if(i<=0)return false;
                    string name=row.Substring(0,i).Trim();
                    if(!string.Equals(name,key,StringComparison.OrdinalIgnoreCase))continue;
                    if(found || !general || name!=key || row.Substring(i+1).Trim()!="false")return false;
                    found=true;
                }
            }
            return found;
        }
        // Compare the loaded profiler itself, independently of display names
        // or config guesses. No asset reads and no reliance on cached identity.
        internal static bool ProfilerAllows(Assembly[] modules,bool hasSettings)
        {
            if(modules==null)return false;
            bool installed=false;
            foreach(var assembly in modules)
            {
                if(assembly==null)return false;
                if(!string.Equals(assembly.GetName().Name,"LoadTimeProfiler",StringComparison.OrdinalIgnoreCase))continue;
                if(assembly.IsDynamic || installed ||
                   assembly.FullName!="LoadTimeProfiler, Version=1.3.7.0, Culture=neutral, PublicKeyToken=null" ||
                   assembly.ManifestModule.ModuleVersionId!=new Guid("b4d74047-29ce-4ae2-bf8e-1b50e1c59f11"))return false;
                installed=true;
            }
            return !installed || hasSettings;
        }
        internal static bool CanGroup(bool translation=false)
        {
            try
            {
                string path=Path.Combine(Paths.ConfigPath,"sighsorry.LoadTimeProfiler.cfg");
                bool exists=File.Exists(path);
                if(!ProfilerAllows(AppDomain.CurrentDomain.GetAssemblies(),exists))return false;
                if(!exists)return true;
                var file=new FileInfo(path);
                if(file.Length>1048576 || (file.Attributes&FileAttributes.ReparsePoint)!=0)return false;
                return ConfigAllowsGrouping(File.ReadAllText(path),translation);
            }
            catch(Exception){return false;}
        }
        private static bool Ours(Patch p,string name) =>
            p.owner==Id && p.PatchMethod==typeof(StartupHelpers).GetMethod(name,BindingFlags.Static|BindingFlags.NonPublic);
        private static bool Compatible(Patches info,bool attached)
        {
            if(typeof(Harmony).Module.ModuleVersionId!=new Guid("474744d6-5d8e-460f-a08c-d5fd82b5d65f"))return false;
            if(info==null)return !attached;
            if(info.Transpilers.Count!=0 || info.Postfixes.Count!=0 || info.ILManipulators.Count!=0 ||
               info.Prefixes.Count!=info.Finalizers.Count || info.Prefixes.Count>(attached?3:1))return false;
            if(attached && info.Prefixes.Count==3)return TimedRegistration(info);
            if(attached && info.Prefixes.Count==2 && info.Prefixes[1].owner==ProfileId)
            {
                var before=info.Prefixes[0];var end=info.Finalizers[0];
                var first=info.Prefixes[1];var last=info.Finalizers[1];
                return Bare(before,0,400) && Bare(end,0,400) && Ours(before,"Begin") && Ours(end,"End") &&
                    Profile(first,true) && Profile(last,false) && first.PatchMethod.Module==last.PatchMethod.Module;
            }
            int prefixes=0,ends=0,timers=0,stops=0;
            foreach(var patch in info.Prefixes){
                if(Ours(patch,"Begin"))prefixes++;
                else if(Timer(patch,"Prefix"))timers++;
                else return false;
            }
            foreach(var patch in info.Finalizers){
                if(Ours(patch,"End"))ends++;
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
                   outer.Module.ModuleVersionId!=new Guid("fbc45e4a-8e75-45a2-8185-94dd8720b5b5") ||
                   outer.MetadataToken!=0x0600000C || outer.DeclaringType?.FullName!="ItemStacks.ItemStacksPlugin" ||
                   outer.Module.ModuleVersionId!=ctor.Module.ModuleVersionId || outer.GetParameters().Length!=1 ||
                   outer.GetParameters()[0].ParameterType.FullName!="ObjectDB"){
                    log.LogInfo("Item registration signature changed. Keeping standard writes.");return;
                }
                var current=Harmony.GetPatchInfo(outer);
                if(!Compatible(current,false)){
                    log.LogInfo("Item registration already patched by "+string.Join(",",current.Owners));return;
                }
                logger=log;registry=field;settings=file;constructor=ctor;target=outer;main=Thread.CurrentThread;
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
            main=null;logger=null;registry=null;settings=null;constructor=null;target=null;
        }
        private static void Begin(MethodBase __originalMethod,out RegistrationWrites __state)
        {
            __state=null;
            if(listener==null || entered || main!=Thread.CurrentThread)return;
            RegistrationWrites window=null;
            try
            {
                var info=Harmony.GetPatchInfo(__originalMethod);
                if(__originalMethod!=target || !Compatible(info,true) || !CanGroup()){
                    logger.LogInfo("Item registration ownership changed.");
                    if(info!=null)logger.LogInfo("Item registration pairs="+info.Prefixes.Count+"/"+info.Finalizers.Count+
                        " other="+(info.Transpilers.Count+info.Postfixes.Count+info.ILManipulators.Count));
                    Stop();return;}
                if(info.Prefixes.Count==3)logger.LogInfo("Item registration verified both timing pairs.");
                window=new RegistrationWrites(logger,settings,registry,constructor);
                if(!window.OpenWrites()){logger.LogInfo("Item registration retained standard writes because the writer was unavailable.");window.Dispose();Stop();return;}
                entered=true;
                __state=window;
                logger.LogInfo("Item registration collecting automatic settings saves.");
            }
            catch(Exception e){logger.LogInfo("Keeping ordinary item config saves. "+e.GetBaseException().Message);
                try {window?.Dispose();}finally{Stop();}}
        }
        private static void End(RegistrationWrites __state,Exception __exception)
        {
            if(__state==null)return;
            try {__state.Dispose();}
            catch(Exception e) when(__exception!=null)
            {
                // Keep a previous game error as the original failure.
                logger?.LogWarning("Item settings cleanup also failed. "+e.GetType().Name);
            }
            finally{Stop();}
        }
    }
}
