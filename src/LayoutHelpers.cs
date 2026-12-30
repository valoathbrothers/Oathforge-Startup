using System;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;

namespace Oathforge
{
    internal sealed partial class LayoutScope
    {
        // A method-level scope for the library and spawns. Warfare has several
        // distinct calls, so arm both closing checks before enabling its start.
        // Its exact, original Awake must remain the caller of the bundle API.
        private sealed class Helper
        {
            internal readonly int Index;
            internal readonly string Prefix,Postfix,Finalizer;
            internal Helper(int index,string prefix=null,string postfix=null,string finalizer=null)
            {
                Index=index; Prefix=prefix; Postfix=postfix; Finalizer=finalizer;
            }
            internal bool Owned(Patches p) =>
                p!=null && p.Transpilers.Count==0 && p.ILManipulators.Count==0 &&
                (Prefix==null?p.Prefixes.Count==0:p.Prefixes.Count==1 && Ours(p.Prefixes[0],Prefix)) &&
                (Postfix==null?p.Postfixes.Count==0:p.Postfixes.Count==1 && Ours(p.Postfixes[0],Postfix)) &&
                (Finalizer==null?p.Finalizers.Count==0:p.Finalizers.Count==1 && Ours(p.Finalizers[0],Finalizer));
        }
        private static Helper[] SelectHelpers(LayoutPlan plan)
        {
            if(plan==LayoutPlan.Library)return new[]{new Helper(9,nameof(LibraryBegin),finalizer:nameof(HelperEnd))};
            if(plan==LayoutPlan.Monsters)return new[]{new Helper(9,nameof(SpawnBegin),finalizer:nameof(HelperEnd))};
            if(plan==LayoutPlan.War)return new[]{
                new Helper(6,nameof(BeforeWatcher)),
                new Helper(13,nameof(BeforeHook)),
                new Helper(14,postfix:nameof(AfterInit))};
            return null;
        }
        private Helper[] helpers;
        private int beforeHook;
        private static HarmonyMethod Callback(string name)=>name==null?null:new HarmonyMethod(Local(name));
        private void InstallHelpers()
        {
            helpers=SelectHelpers(plan);
            foreach(var spec in helpers)
            {
                var method=methods[spec.Index];
                if(spec.Index<=0 || method.Name=="Awake" || method.IsGenericMethod || method.ReturnType!=typeof(void) ||
                   !StartupHelpers.Unmodified(method))return;
                hook.Patch(method,prefix:Callback(spec.Prefix),postfix:Callback(spec.Postfix),finalizer:Callback(spec.Finalizer));
            }
            installed=HelpersOwned();
        }
        private bool HelpersOwned()
        {
            for(int i=0;i<methods.Length;i++)
            {
                Helper spec=null;
                foreach(var helper in helpers)if(helper.Index==i){spec=helper;break;}
                if(spec==null ? !StartupHelpers.Unmodified(methods[i]) :
                    !spec.Owned(Harmony.GetPatchInfo(methods[i])))return false;
            }
            return true;
        }
        private void ReleaseHelpers()
        {
            if(helpers==null)return;
            installed=false;
            foreach(var spec in helpers)
                foreach(var name in new[]{spec.Prefix,spec.Postfix,spec.Finalizer})
                {
                    if(name==null)continue;
                    try { hook.Unpatch(methods[spec.Index],Local(name)); }
                    catch(Exception){logger.LogInfo("Inactive settings helper awaiting startup cleanup.");}
                }
        }
        private static void LibraryBegin(BaseUnityPlugin __0)
        {
            if(current?.plan==LayoutPlan.Library)Enter(__0);
        }
        private static void SpawnBegin(BaseUnityPlugin __instance)
        {
            if(current?.plan==LayoutPlan.Monsters)Enter(__instance);
        }
        private static void HelperEnd(MethodBase __originalMethod,Exception __exception)
        {
            var s=current;
            if(s?.batch==null || !Equals(__originalMethod,s.methods[9]))return;
            if(__exception==null){s.batch.End();return;}
            s.OnFailure();
        }
        private static void AfterInit(ConfigFile __0)
        {
            var s=current;
            if(s?.plan!=LayoutPlan.War || !s.installed || s.closed || s.batch!=null)return;
            s.BeginFile(__0);
        }
        private static void BeforeHook()
        {
            var s=current;
            if(s?.plan!=LayoutPlan.War || s.batch==null)return;
            ++s.beforeHook;
            s.batch.Stop();
        }
        internal void OnFailure()
        {
            if(!Open)return;
            try { batch.Stop(); }
            catch(Exception e)
            {
                logger.LogError("Layout write failed while preserving an earlier error. "+e.GetType().Name);
            }
        }
    }
}
