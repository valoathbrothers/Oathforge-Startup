using System;
using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;

namespace Oathforge
{
    // One synchronous factory, no external definitions. Only automatic writes
    // from this build's AddConfig<T> qualify. Keep callbacks, the loader lock,
    // live values, manual saves and the first complete write in place.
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
            AttachFactory(method,field);
        }
        private static bool ReloadCompatible(bool ours)
        {
            if(reload==null)return false;
            var p=Harmony.GetPatchInfo(reload);
            if(p==null)return !ours;
            if(p.Postfixes.Count!=0 || p.Transpilers.Count!=0 || p.ILManipulators.Count!=0 || p.Finalizers.Count!=0)return false;
            int matched=0;
            foreach(var patch in p.Prefixes)
            {
                var m=patch.PatchMethod;
                if(patch.owner==RegistrationWrites.Id+".itemsettings" && m.DeclaringType==typeof(RegistrationWrites) &&
                   m.Name=="BeforeReload")continue;
                if(patch.owner==Id && m.DeclaringType==typeof(MenuComments) && m.Name==nameof(CheckReload)){++matched;continue;}
                return false;
            }
            return matched==(ours?1:0);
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
        private bool Eligible()
        {
            if(suspended || Errors!=0 || binder==null || !file.SaveOnConfigSet ||
                !(external.GetValue(null) is IList definitions) || definitions.Count!=0)return false;
            var info=Harmony.GetPatchInfo(factory);
            return info!=null && info.Owners.All(id=>id==Id) &&
                !(Harmony.GetPatchInfo(binder)?.Owners.Count>0) && ReloadCompatible(true) && Compatible(true);
        }

        private bool DeferBinding()
        {
            if(!grouping || publishing || pending>=MaxPending || Writes<=atStart || !Eligible() ||
                !ConfigBatch.BindingCaller(null,null,false,binder))return false;
            long now=Stopwatch.GetTimestamp();
            if(pending>0 && now-opened>=Stopwatch.Frequency/10)return false;
            if(!Accessible())return false;
            if(pending++==0)opened=now;
            ++Deferred;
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
            grouping=false;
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
