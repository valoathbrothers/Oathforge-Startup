using System;
using System.Reflection;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;

namespace Oathforge
{
    // Chainloader logs the plugin before loading its assembly. During construction,
    // the stock metadata lookup runs once the plugin location is known, before
    // Awake can request the first bundle. Observe its result without replacing it.
    internal sealed class ItemTrigger
    {
        private const string Id="001.oathforge.config";
        private const string Key="southsil.SouthsilArmor";
        [ThreadStatic] private static ItemTrigger active;
        private readonly Harmony hook;
        private readonly MethodInfo target,observer;
        private readonly ManualLogSource log;
        private readonly string window;
        private Action<string> begin;
        private bool closed;

        private ItemTrigger(Harmony owner,MethodInfo method,MethodInfo callback,ManualLogSource logger,
                            string announcement,Action<string> start)
        {
            hook=owner; target=method; observer=callback; log=logger; window=announcement; begin=start;
        }

        // Only certify the read trigger on this tested combination. This does
        // not authorize a configuration write or resolve a settings conflict.
        internal static bool KnownProfiler(Assembly[] assemblies)
        {
            bool found=false;
            foreach(var a in assemblies)
            {
                if(!string.Equals(a.GetName().Name,"LoadTimeProfiler",StringComparison.OrdinalIgnoreCase))continue;
                if(found || a.IsDynamic || a.FullName!="LoadTimeProfiler, Version=1.3.10.0, Culture=neutral, PublicKeyToken=null" ||
                   a.ManifestModule.ModuleVersionId!=new Guid("a7adb839-0bba-40e6-988d-106eaec44829"))return false;
                found=true;
            }
            return found;
        }
        internal static MethodInfo Lookup()
        {
            var m=typeof(MetadataHelper).GetMethod(nameof(MetadataHelper.GetMetadata),
                BindingFlags.Public|BindingFlags.Static|BindingFlags.DeclaredOnly,null,new[]{typeof(Type)},null);
            if(m==null || m.ReturnType!=typeof(BepInPlugin) || m.MetadataToken!=0x0600008b ||
               m.Module.ModuleVersionId!=new Guid("fca32019-e8e4-4f4f-9f48-9fcb90a6b753") ||
               m.GetMethodBody()?.GetILAsByteArray().Length!=33)return null;
            return m;
        }
        internal static bool Own(Patches info,MethodInfo observer)
        {
            if(info==null || observer==null || info.Postfixes.Count!=1 || info.Prefixes.Count!=0 ||
               info.Transpilers.Count!=0 || info.ILManipulators.Count!=0 || info.Finalizers.Count!=0)return false;
            var p=info.Postfixes[0];
            return p!=null && p.owner==Id && p.PatchMethod==observer && p.priority==400 &&
                   !p.wrapTryCatch && p.before?.Length==0 && p.after?.Length==0;
        }
        internal static bool Selected(string announcement,Type type,BepInPlugin result)
        {
            if(result==null || type==null || type.Assembly.IsDynamic || type.Module!=type.Assembly.ManifestModule)return false;
            if(announcement==SuiteEntry.Earlier)
                return result.GUID==MemorySource.Id && result.Name==MemorySource.AssemblyName &&
                    result.Version==new Version(1,1,2) && type.FullName=="Dragonlands.Plugin" &&
                    type.Module.ModuleVersionId==MemorySource.Version;
            return announcement==ItemPipeline.Window && result.GUID==Key && result.Name=="SouthsilArmor" &&
                   result.Version==new Version(3,2,3) && type.FullName==ItemSequence.TypeName &&
                   type.Module.ModuleVersionId==ItemSequence.Id;
        }
        internal static ItemTrigger Arm(Harmony owner,ManualLogSource logger,string announcement,Action<string> start)
        {
            ItemTrigger next=null;
            try
            {
                if((announcement!=ItemPipeline.Window && announcement!=SuiteEntry.Earlier) ||
                    active!=null || start==null || owner?.Id!=Id || !BundleReads.CanRequest ||
                    UnityEngine.Application.isBatchMode || !KnownProfiler(AppDomain.CurrentDomain.GetAssemblies()))return null;
                var method=Lookup();
                var callback=typeof(ItemTrigger).GetMethod(nameof(Observe),BindingFlags.NonPublic|BindingFlags.Static);
                if(method==null || callback==null || !StartupHelpers.Unmodified(method))return null;
                next=new ItemTrigger(owner,method,callback,logger,announcement,start);
                owner.Patch(method,postfix:new HarmonyMethod(callback));
                if(!Own(Harmony.GetPatchInfo(method),callback)){next.Release();return null;}
                active=next;
                return next;
            }
            catch(Exception e)
            {
                next?.Release();
                logger.LogInfo("Keeping ordinary item loading. "+e.GetBaseException().GetType().Name);
                return null;
            }
        }
        private static void Observe(Type __0,BepInPlugin __result,MethodBase __originalMethod)
        {
            var a=active;
            if(a==null || a.closed || a.begin==null)return;
            try
            {
                if(!Selected(a.window,__0,__result))return;
                var start=a.begin;
                a.begin=null;
                if(!Equals(a.target,__originalMethod) || !Own(Harmony.GetPatchInfo(a.target),a.observer) ||
                   !BundleReads.CanRequest)return;
                start(a.window);
            }
            catch(Exception){a.begin=null;}
        }
        internal void Release()
        {
            if(closed)return;
            closed=true;
            begin=null;
            if(active==this)active=null;
            try { hook.Unpatch(target,observer); }
            catch(Exception e){log.LogInfo("Item metadata observer disabled pending startup cleanup. "+e.GetBaseException().GetType().Name);}
        }
    }
}
