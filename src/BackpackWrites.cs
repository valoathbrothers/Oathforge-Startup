using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;

namespace Oathforge
{
    // The effects register one setting per nonzero biome in a private loop.
    // Limit the scope to a single invocation on each built-in implementation.
    // An effect added through the public API must keep all ordinary writes.
    internal sealed class BackpackEffects
    {
        private const string Prefix="AdventureBackpacks.Assets.Effects.";
        private readonly HashSet<Type> remaining=new HashSet<Type>();
        private readonly FieldInfo extras;
        private readonly MethodInfo count;
        internal readonly MethodInfo Loop,Quality,Sync,SyncInt,BindInt;
        private static readonly Version Version=new Version(2,4,12);
        private static readonly Guid Identity=new Guid("b564285b-f97a-48ae-9e19-7f1ecc86165d");
        internal static bool Supported(Version version,Guid id)=>Version.Equals(version) && id==Identity;

        internal BackpackEffects(Module module,MethodInfo binder)
        {
            var baseType=module.GetType(Prefix+"EffectsBase",true);
            var factory=module.GetType("AdventureBackpacks.Assets.Factories.EffectsFactory",true);
            var biomes=module.GetType("AdventureBackpacks.API.BackpackBiomes",true);
            foreach(string name in new[]{"ColdResistance","Demister","FeatherFall","FrostResistance","TrollArmor","Waterproof"})
            {
                var type=module.GetType(Prefix+name,true);
                if(type.BaseType!=baseType || type.Module!=module || !remaining.Add(type))throw new NotSupportedException();
            }
            Loop=AccessTools.DeclaredMethod(baseType,"FillBiomeSettings",Type.EmptyTypes);
            Quality=AccessTools.DeclaredMethod(baseType,"RegisterEffectBiomeQuality",new[]{biomes,typeof(int)});
            Sync=AccessTools.DeclaredMethod(binder.DeclaringType,"SyncedConfig");
            extras=AccessTools.DeclaredField(factory,"_externalEffects");
            if(Loop==null || !Loop.IsPrivate || Loop.IsStatic || Loop.IsVirtual || Loop.ReturnType!=typeof(void) ||
                Loop.GetMethodBody()?.GetILAsByteArray().Length!=71 ||
                Quality==null || Quality.IsStatic || Quality.IsVirtual || Quality.ReturnType!=typeof(void) ||
                Quality.GetMethodBody()?.GetILAsByteArray().Length!=232 ||
                Sync==null || !Sync.IsStatic || !Sync.IsGenericMethodDefinition || Sync.ReturnType!=typeof(void) ||
                Sync.GetMethodBody()?.GetILAsByteArray().Length!=40 || binder.Module!=module ||
                extras==null || !extras.IsStatic || extras.FieldType!=typeof(HashSet<>).MakeGenericType(baseType) ||
                !biomes.IsEnum || Enum.GetValues(biomes).Length!=14)throw new NotSupportedException();
            count=extras.FieldType.GetProperty("Count").GetMethod;
            SyncInt=Sync.MakeGenericMethod(typeof(int));
            BindInt=binder.MakeGenericMethod(typeof(int));
        }

        internal bool Unchanged()
        {
            if(Harmony.GetPatchInfo(Quality)?.Owners.Count>0 || Harmony.GetPatchInfo(Sync)?.Owners.Count>0 ||
               Harmony.GetPatchInfo(SyncInt)?.Owners.Count>0 || Harmony.GetPatchInfo(BindInt)?.Owners.Count>0 ||
               Harmony.GetPatchInfo(count)?.Owners.Count>0)return false;
            object external=extras.GetValue(null);
            return external!=null && external.GetType()==extras.FieldType && (int)count.Invoke(external,null)==0;
        }
        internal bool First(object instance)=>instance!=null && remaining.Remove(instance.GetType());
        // Keep the first and thirteenth saves in the original helper. Early
        // returns and exceptions still reach the finalizer with any pending work.
        internal static bool Middle(int writes,int pending)=>writes==1 && pending>=0 && pending<11;
    }

    // One synchronous factory or effect loop, no external definitions. Only
    // automatic writes from this build's AddConfig<T> qualify. Keep callbacks,
    // the loader lock, live values, manual saves and the first complete write.
    internal sealed partial class MenuComments
    {
        private const int MaxPending=15;
        private static readonly MethodInfo reload=AccessTools.DeclaredMethod(typeof(ConfigFile),"Reload",Type.EmptyTypes);
        private MethodInfo factory;
        private FieldInfo external;
        private bool grouping,suspended,attempted,publishing;
        private int pending,atStart;
        private long opened;
        internal int Deferred,ExtraFlushes;
        private BackpackEffects effects;
        private bool effect;
        private int effectGroups,effectDeferred,effectWrites;
        private long effectTicks,effectStart;

        private bool Accessible()
        {
            string path=file.ConfigFilePath;
            if((File.GetAttributes(path)&(FileAttributes.ReparsePoint|FileAttributes.ReadOnly))!=0)return false;
            using(var check=File.Open(path,FileMode.Open,FileAccess.Write,FileShare.Read))
                return check.Length>0;
        }

        private void InstallFactory(Module module)
        {
            var type=module.GetType("AdventureBackpacks.Assets.Factories.BackpackFactory",true);
            var method=AccessTools.DeclaredMethod(type,"CreateAssets",Type.EmptyTypes);
            var field=AccessTools.DeclaredField(type,"_externalBackpacks");
            if(method==null || method.IsStatic || !method.IsVirtual || method.ReturnType!=typeof(void) ||
               field==null || !field.IsStatic || !typeof(IList).IsAssignableFrom(field.FieldType))return;
            if(!AttachFactory(method,field))return;
            try
            {
                var candidate=new BackpackEffects(module,binder);
                if(Harmony.GetPatchInfo(candidate.Loop)?.Owners.Count>0)return;
                hook.Patch(candidate.Loop,prefix:new HarmonyMethod(typeof(MenuComments),nameof(BeginEffect)),
                    finalizer:new HarmonyMethod(typeof(MenuComments),nameof(EndEffect)));
                effects=candidate;
            }
            catch(Exception){log?.LogDebug("Keeping ordinary backpack effect writes.");}
        }
        private static bool ReloadCompatible(bool ours)
        {
            if(reload==null)return false;
            var p=Harmony.GetPatchInfo(reload);
            return StartupHelpers.ConfigHooks(p,false,ours,p!=null && p.Prefixes.Count>(ours?1:0));
        }
        internal bool AttachFactory(MethodInfo method,FieldInfo field)
        {
            if(current!=this || binder==null || factory!=null || !ReloadCompatible(false) ||
                Harmony.GetPatchInfo(method)?.Owners.Count>0)return false;
            hook.Patch(reload,prefix:new HarmonyMethod(typeof(MenuComments),nameof(CheckReload)));
            hook.Patch(method,prefix:new HarmonyMethod(typeof(MenuComments),nameof(BeginGroup)),
                finalizer:new HarmonyMethod(typeof(MenuComments),nameof(EndGroup)));
            factory=method;
            external=field;
            return true;
        }
        private static void BeginGroup(MethodBase __originalMethod,out MenuComments __state)
        {
            __state=null;
            var c=current;
            if(c==null || c.factory!=__originalMethod || c.suspended)return;
            if(c.grouping){c.FinishGroup();c.suspended=true;return;}
            if(c.attempted)return;
            c.attempted=true;
            try
            {
                if(!c.Eligible())return;
                c.grouping=true;
                c.atStart=c.Writes;
                __state=c;
            }
            catch(Exception){c.suspended=true;}
        }
        private static void BeginEffect(object __instance,MethodBase __originalMethod,out MenuComments __state)
        {
            __state=null;
            var c=current;
            if(c==null || c.effects==null || c.effects.Loop!=__originalMethod || c.suspended)return;
            if(c.grouping){c.FinishGroup();c.suspended=true;return;}
            if(!c.attempted || c.publishing || c.pending!=0 || c.Writes==0)return;
            try
            {
                if(!c.Eligible() || !c.EffectReady() || !c.effects.First(__instance))return;
                c.effectStart=Stopwatch.GetTimestamp();
                c.atStart=c.Writes;
                c.grouping=c.effect=true;
                ++c.effectGroups;
                __state=c;
            }
            catch(Exception){c.suspended=true;}
        }
        private static bool OwnGroup(MethodInfo method,string prefix,string finalizer)
        {
            if(method==null)return false;
            var p=Harmony.GetPatchInfo(method);
            return p!=null && p.Owners.Count==1 && p.Owners[0]==Id &&
                p.Transpilers.Count+p.Postfixes.Count+p.ILManipulators.Count==0 &&
                p.Prefixes.Count==1 && p.Finalizers.Count==1 &&
                p.Prefixes[0].PatchMethod.DeclaringType==typeof(MenuComments) &&
                p.Prefixes[0].PatchMethod.Name==prefix &&
                p.Finalizers[0].PatchMethod.DeclaringType==typeof(MenuComments) &&
                p.Finalizers[0].PatchMethod.Name==finalizer;
        }
        private bool EffectReady()=>effects!=null &&
            OwnGroup(effects.Loop,nameof(BeginEffect),nameof(EndEffect)) && effects.Unchanged();
        // Both automatic writes use this guard. If a loop is rejected it never
        // opens a group. Do not touch the effects registry before a verified loop.
        private bool InGroup()=>grouping && !suspended && !publishing && (!effect || EffectReady());
        private static void EndEffect(MenuComments __state)
        {
            if(__state==null)return;
            __state.FinishGroup();
            __state.effectWrites+=__state.Writes-__state.atStart;
            __state.effectTicks+=Stopwatch.GetTimestamp()-__state.effectStart;
        }
        private bool Eligible()
        {
            if(suspended || Errors!=0 || binder==null || external==null || !file.SaveOnConfigSet ||
                !(external.GetValue(null) is IList definitions) || definitions.Count!=0)return false;
            return OwnGroup(factory,nameof(BeginGroup),nameof(EndGroup)) && OwnChange(Harmony.GetPatchInfo(change)) &&
                !(Harmony.GetPatchInfo(binder)?.Owners.Count>0) && ReloadCompatible(true) && Compatible(true);
        }

        private bool DeferBinding()
        {
            if(pending>=MaxPending || Writes<=atStart || !InGroup() ||
                (effect && !BackpackEffects.Middle(Writes-atStart,pending)) || !Eligible() ||
                !ConfigBatch.BindingCaller(null,null,false,binder))return false;
            long now=Stopwatch.GetTimestamp();
            if(pending>0 && now-opened>=Stopwatch.Frequency/10)return false;
            if(!Accessible())return false;
            if(pending++==0)opened=now;
            ++Deferred;
            if(effect)++effectDeferred;
            return true;
        }

        private static void CheckReload(ConfigFile __instance)
        {
            var c=current;
            if(c==null || (!c.grouping && c.pending==0) || !c.SamePath(__instance))return;
            c.suspended=true;
            c.FinishGroup(true);
        }
        private bool SamePath(ConfigFile other)
        {
            return other!=null && string.Equals(file.ConfigFilePath,other.ConfigFilePath,StringComparison.OrdinalIgnoreCase);
        }
        private void OtherInstance(ConfigFile other)
        {
            if((!grouping && pending==0) || !SamePath(other))return;
            suspended=true;
            FinishGroup(true);
        }
        private static void EndGroup(MenuComments __state){__state?.FinishGroup();}
        private void FinishGroup(bool beforeAccess=false)
        {
            grouping=effect=false;
            if(publishing || pending==0)return;
            publishing=true;
            try
            {
                // Mirror the verified helper's two waits on I/O errors at the
                // final boundary. A persistent failure is logged as an error.
                for(int attempt=1;attempt<=3;++attempt)
                {
                    try
                    {
                        file.Save();
                        ++ExtraFlushes;
                        pending=0;
                        return;
                    }
                    catch(IOException) when(attempt<3){System.Threading.Thread.Sleep(35*attempt);}
                }
            }
            catch(Exception e)
            {
                suspended=true;
                log?.LogError("Backpack settings flush failed. "+e.GetBaseException().Message);
                if(beforeAccess)throw;
            }
            finally{publishing=false;}
        }
    }
}
