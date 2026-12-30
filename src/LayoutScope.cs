using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;

namespace Oathforge
{
    // Observe the loader's normal construction. Install only on verified,
    // unmodified methods before Awake. Never load a plugin ahead of the loader.
    internal sealed partial class LayoutScope
    {
        private const string Id="001.oathforge.config";
        [ThreadStatic] private static LayoutScope current;
        private readonly LayoutPlan plan;
        private readonly Harmony hook;
        private readonly ManualLogSource logger;
        private readonly Func<bool> enabled;
        private readonly MethodInfo lookup,observer;
        private PluginInfo owner;
        private Type pluginType;
        private MethodInfo[] methods;
        private bool attempted,matched,installed,closed;
        private LayoutBatch batch;
        private ConfigFile file;
        private int reloads,watchChecks,lateWrites;
        private static MethodInfo Local(string name) =>
            typeof(LayoutScope).GetMethod(name,BindingFlags.Static|BindingFlags.NonPublic);
        private LayoutScope(LayoutPlan plan,Harmony hook,ManualLogSource logger,Func<bool> enabled,MethodInfo lookup)
        {
            this.plan=plan; this.hook=hook; this.logger=logger; this.enabled=enabled;
            this.lookup=lookup; observer=Local(nameof(Observe));
        }
        internal static LayoutScope Arm(LayoutPlan plan,Harmony hook,ManualLogSource log,Func<bool> enabled)
        {
            if(plan==null || current!=null || hook?.Id!=Id)return null;
            LayoutScope state=null;
            try
            {
                var lookup=ItemTrigger.Lookup();
                if(!enabled() || !StartupHelpers.Unmodified(lookup) ||
                   !StartupHelpers.Unmodified(typeof(BaseUnityPlugin).GetProperty("Config").GetMethod) ||
                   !StartupHelpers.Unmodified(typeof(BaseUnityPlugin).GetProperty("Info").GetMethod) ||
                   !StartupHelpers.Unmodified(typeof(ConfigFile).GetProperty("ConfigFilePath").GetMethod) ||
                   !RaftEvidence.BindOwners(StartupHelpers.Unmodified) ||
                   !plan.ValidFile(Path.Combine(Paths.ConfigPath,plan.Id+".cfg"),true))return null;
                state=new LayoutScope(plan,hook,log,enabled,lookup);
                hook.Patch(lookup,postfix:new HarmonyMethod(state.observer));
                if(!ItemTrigger.Own(Harmony.GetPatchInfo(lookup),state.observer)){state.Release();return null;}
                return current=state;
            }
            catch(Exception e)
            {
                state?.Release();
                log.LogInfo("Standard layout writes for "+plan.Id+" ("+e.GetBaseException().GetType().Name+").");
                return null;
            }
        }
        private static void Observe(Type __0,BepInPlugin __result,MethodBase __originalMethod)
        {
            var s=current;
            if(s==null || s.closed || s.attempted || __result==null || __result.GUID!=s.plan.Id)return;
            s.attempted=true;
            try
            {
                if(__0==null || !Equals(__originalMethod,s.lookup) ||
                   !ItemTrigger.Own(Harmony.GetPatchInfo(s.lookup),s.observer) ||
                   !s.plan.Matches(__result.GUID,__result.Name,__result.Version?.ToString(),__0.FullName,__0.Module.ModuleVersionId) ||
                   !Chainloader.PluginInfos.TryGetValue(s.plan.Id,out var info) || info?.Metadata==null ||
                   !s.plan.Matches(info.Metadata.GUID,info.Metadata.Name,info.Metadata.Version?.ToString(),__0.FullName,__0.Module.ModuleVersionId) ||
                   ResourcePolicy.Restricted(__0.Module) ||
                   !string.Equals(info.Location,__0.Assembly.Location,StringComparison.OrdinalIgnoreCase) ||
                   !IndexSafety.LocalDirectory(Path.GetDirectoryName(info.Location)) || !IndexSafety.IsPlain(info.Location))return;
                s.methods=s.plan.Resolve(__0.Module,StartupHelpers.Unmodified,s.plan.LibraryModule(__0.Module));
                if(s.methods==null || s.methods[0].DeclaringType!=__0)return;
                s.owner=info;
                s.pluginType=__0;
                if(s.plan.Therzie)
                {
                    s.InstallHelpers();
                    return;
                }
                s.hook.Patch(s.methods[0],transpiler:new HarmonyMethod(Local(nameof(Rewrite))),
                    finalizer:new HarmonyMethod(Local(nameof(Finish))));
                s.installed=s.matched && Owned(Harmony.GetPatchInfo(s.methods[0]));
            }
            catch(Exception e)
            {
                s.installed=false;
                s.logger.LogInfo("Keeping original layout for "+s.plan.Id+" ("+e.GetBaseException().GetType().Name+").");
            }
        }
        private static bool Ours(Patch p,string name) =>
            p!=null && p.owner==Id && p.PatchMethod==Local(name) && p.priority==400 && !p.wrapTryCatch &&
            p.before?.Length==0 && p.after?.Length==0;
        internal static bool Owned(Patches p) =>
            p!=null && p.Prefixes.Count==0 && p.Postfixes.Count==0 && p.ILManipulators.Count==0 &&
            p.Transpilers.Count==1 && p.Finalizers.Count==1 && Ours(p.Transpilers[0],nameof(Rewrite)) &&
            Ours(p.Finalizers[0],nameof(Finish));

        // Insert around each weather configuration constructor, or the single
        // FarLands BindListed series. The stack and original instructions remain
        // intact. Finish the last write before defaults, migrations or callbacks.
        internal static bool Mark(LayoutPlan plan,MethodInfo[] methods,List<CodeInstruction> code)
        {
            // Never wrap a Therzie Awake. These methods rely on the caller's
            // assembly for resource resolution and Harmony registration.
            if(plan.Therzie)return false;
            var starts=new List<int>();
            var ends=new List<int>();
            int listed=0;
            for(int i=0;i<code.Count;i++)
            {
                var op=code[i];
                if(plan==LayoutPlan.Weather)
                {
                    if(op.opcode!=OpCodes.Newobj || !(op.operand is ConstructorInfo ctor) ||
                       ctor.DeclaringType?.Namespace!=plan.Name || !ctor.DeclaringType.Name.EndsWith("Config",StringComparison.Ordinal))continue;
                    if(starts.Count>=plan.Constructors.Length || ctor.Module!=methods[0].Module ||
                       ctor.DeclaringType.Name!=plan.Constructors[starts.Count] || !StartupHelpers.Unmodified(ctor))return false;
                    starts.Add(i); ends.Add(i);
                }
                else if(op.opcode==OpCodes.Call && op.operand is MethodInfo call && call.Name=="BindListed")
                {
                    if(!call.IsGenericMethod || !StartupHelpers.Unmodified(call))return false;
                    var definition=call.GetGenericMethodDefinition();
                    if(definition!=methods[3] && definition!=methods[4])return false;
                    if(++listed==1)starts.Add(i);
                    if(listed==39)ends.Add(i);
                }
            }
            if(plan==LayoutPlan.Weather?starts.Count!=plan.Constructors.Length:listed!=39)return false;
            for(int n=0;n<starts.Count;n++)
                for(int i=starts[n];i<=ends[n];i++)
                    if(code[i].blocks.Count!=0 || code[i].labels.Count!=0 ||
                       code[i].opcode.FlowControl==FlowControl.Branch || code[i].opcode.FlowControl==FlowControl.Cond_Branch ||
                       code[i].opcode.FlowControl==FlowControl.Return || code[i].opcode.FlowControl==FlowControl.Throw)return false;
            for(int n=starts.Count-1;n>=0;n--)
            {
                code.Insert(ends[n]+1,new CodeInstruction(OpCodes.Call,Local(nameof(Exit))));
                code.Insert(starts[n],new CodeInstruction(OpCodes.Call,Local(nameof(Enter))));
                code.Insert(starts[n],new CodeInstruction(OpCodes.Ldarg_0));
            }
            return true;
        }
        private static IEnumerable<CodeInstruction> Rewrite(IEnumerable<CodeInstruction> instructions,MethodBase __originalMethod)
        {
            var s=current;
            if(s==null || s.methods==null || !Equals(s.methods[0],__originalMethod))return instructions;
            if(s.matched){s.installed=false;return instructions;}
            var code=new List<CodeInstruction>(instructions);
            if(!Mark(s.plan,s.methods,code))return code;
            s.matched=true;
            return code;
        }
        private bool Allowed()
        {
            if(current!=this || closed || !installed || !enabled() || !file.SaveOnConfigSet ||
               !RaftEvidence.BindOwners(StartupHelpers.Unmodified))return false;
            if(plan.Therzie)return HelpersOwned();
            if(!Owned(Harmony.GetPatchInfo(methods[0])))return false;
            for(int i=1;i<methods.Length;i++)if(!StartupHelpers.Unmodified(methods[i]))return false;
            return true;
        }
        private static void Enter(BaseUnityPlugin plugin)
        {
            var s=current;
            if(s==null || !s.installed || s.closed)return;
            ConfigFile target=null;
            try
            {
                if(plugin!=null && plugin.GetType()==s.pluginType && ReferenceEquals(plugin.Info,s.owner))
                    target=plugin.Config;
            }
            catch(Exception){}
            s.BeginFile(target);
        }
        private void BeginFile(ConfigFile target)
        {
            try
            {
                if(target==null || target.GetType()!=typeof(ConfigFile) ||
                   (file!=null && !ReferenceEquals(target,file)))installed=false;
                else
                {
                    file=target;
                    if(batch==null && plan.ValidFile(file.ConfigFilePath,true))
                        batch=new LayoutBatch(file.Save,()=>plan.ValidFile(file.ConfigFilePath,false));
                    if(batch==null || !Allowed())installed=false;
                }
            }
            catch(Exception){installed=false;}
            if(!installed){batch?.Stop();return;}
            batch.Begin();
        }
        private static void Exit(){current?.batch?.End();}
        private static void BeforeWatcher()
        {
            var s=current;
            if(s==null || s.plan!=LayoutPlan.War || s.batch==null)return;
            ++s.watchChecks;
            if(s.batch.Open || s.batch.Pending)++s.lateWrites;
            s.batch.Stop();
        }
        private static void Finish(MethodBase __originalMethod,Exception __exception)
        {
            var s=current;
            if(s?.batch==null || !Equals(__originalMethod,s.methods[0]))return;
            try { s.batch.Stop(); }
            catch(Exception e) when(__exception!=null)
            {
                s.logger.LogError("Layout write also failed while propagating the plugin exception. "+e.GetType().Name);
            }
        }
        internal bool Open=>batch!=null && batch.Open;
        internal bool Join(ConfigFile target,ConfigEntryBase entry)
        {
            if(!Open || !batch.Pending || !ConstructorSaves.IsNewBinding(target,entry,file) || !Allowed())return false;
            return ConstructorSaves.FromOwner(null,null,null,only:methods[1],checkClosed:true) && batch.Join();
        }
        internal bool BeforeSave(ConfigFile target,bool valid)
        {
            if(!Open)return true;
            if(!ReferenceEquals(target,file)){batch.Stop();return true;}
            try
            {
                if(!valid || !Allowed()){batch.Cancel();return true;}
                return !batch.Bind(ConfigBatch.BindingCaller(null,null,false,methods[1],true,true),target.Count);
            }
            catch(Exception){batch.Cancel();return true;}
        }
        internal void Reload(ConfigFile target)
        {
            if(file==null || !string.Equals(file.ConfigFilePath,target.ConfigFilePath,StringComparison.OrdinalIgnoreCase))return;
            ++reloads;
            batch?.Stop();
        }
        internal void Release()
        {
            if(closed)return;
            closed=true;
            if(current==this)current=null;
            try { batch?.Stop(); }
            finally
            {
                try { hook.Unpatch(lookup,observer); }
                catch(Exception){logger.LogInfo("Layout observer awaiting startup cleanup.");}
                if(plan.Therzie)ReleaseHelpers();
                else if(methods!=null)
                {
                    try
                    {
                        hook.Unpatch(methods[0],Local(nameof(Rewrite)));
                        hook.Unpatch(methods[0],Local(nameof(Finish)));
                    }
                    catch(Exception){logger.LogInfo("Inactive layout hooks awaiting startup cleanup.");}
                }
            }
            if(batch!=null)
                logger.LogInfo("Layout "+plan.Id+" blocks="+batch.Groups+" binds="+batch.Binds+" defaults="+batch.Defaults+
                    " flushes="+batch.Flushes+" covered="+batch.Covered+" reloads="+reloads+" pending="+batch.Pending+
                    (plan==LayoutPlan.War?" beforeHook="+beforeHook+" watcherChecks="+watchChecks+" lateWrites="+lateWrites:""));
            else logger.LogInfo("Standard layout retained for "+plan.Id+".");
        }
    }
}
