using System;
using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace Oathforge
{
    // Reuse known comments and combine pre-insertion saves. Additional
    // grouping has a separate, short-lived scope in BackpackWrites.
    internal sealed partial class MenuComments : IDisposable
    {
        internal const string PluginId="vapok.mods.adventurebackpacks";
        private const string Id="oathforge.startup.menucomments";
        [ThreadStatic] private static MenuComments current;
        private static readonly MethodInfo save=AccessTools.DeclaredMethod(typeof(ConfigFile),"Save",Type.EmptyTypes);
        private static readonly MethodBase[] methods=FindFormatters();
        private static MethodBase[] FindFormatters()
        {
            var range=new[]{typeof(AcceptableValueRange<int>),typeof(AcceptableValueRange<float>)};
            return new MethodBase[]{
                typeof(ConfigEntryBase).GetMethod("WriteDescription",new[]{typeof(StreamWriter)}),
                typeof(TomlTypeConverter).GetMethod("ConvertToString",new[]{typeof(object),typeof(Type)})
            }.Concat(range.SelectMany(t=>new[]{"ToDescriptionString","get_MinValue","get_MaxValue"}
                .Select(name=>t.GetMethod(name,Type.EmptyTypes)))).ToArray();
        }
        private readonly ConfigFile file;
        private readonly ManualLogSource log;
        private readonly FieldInfo menu;
        private readonly Descriptions cache;
        private MethodInfo binder;
        private static readonly MethodInfo change=AccessTools.DeclaredMethod(typeof(ConfigFile),"OnSettingChanged",
            new[]{typeof(object),typeof(ConfigEntryBase)});
        private Harmony hook;
        private long ticks;
        internal int Writes, Errors, Joined;
        internal int Hits=>cache.Hits;
        internal MenuComments(ConfigFile file,ManualLogSource log=null,FieldInfo menu=null)
        {
            this.file=file;
            this.log=log;
            this.menu=menu;
            cache=new Descriptions(file,true);
        }
        internal static MenuComments Install(ManualLogSource log,bool group)
        {
            if(!Chainloader.PluginInfos.TryGetValue(PluginId,out var info) || info.Instance==null ||
               info.Instance.GetType().Module.ModuleVersionId!=new Guid("b564285b-f97a-48ae-9e19-7f1ecc86165d") ||
               info.Metadata.Version.ToString()!="2.4.12")return null;
            var file=info.Instance.Config;
            string path=Path.Combine(Paths.ConfigPath,PluginId+".cfg");
            if(!string.Equals(path,file.ConfigFilePath,StringComparison.OrdinalIgnoreCase) || !File.Exists(path))return null;
            var asm=AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(x=>!x.IsDynamic && x.GetName().Name=="assembly_valheim");
            if(asm==null || asm.ManifestModule.ModuleVersionId!=new Guid("b3cf4adf-0876-4019-8324-77f50fd4f5af"))return null;
            var menu=AccessTools.DeclaredField(asm.GetType("FejdStartup",true),"m_instance");
            if(menu==null || !menu.IsStatic || menu.GetValue(null)!=null)return null;
            var result=new MenuComments(file,log,menu);
            if(!result.Attach())return null;
            if(group)
            {
                try
                {
                    var manager=info.Instance.GetType().Module.GetType("Vapok.Common.Managers.Configuration.ConfigSyncBase",true);
                    var add=AccessTools.DeclaredMethod(manager,"AddConfig");
                    if(add!=null && add.IsPrivate && add.IsStatic && add.IsGenericMethodDefinition &&
                       add.GetGenericArguments().Length==1 && add.GetParameters().Length==7 &&
                       add.GetParameters()[0].ParameterType==typeof(ConfigFile) && add.ReturnType==typeof(void))
                    {
                        result.EnableDefaults(add);
                        result.InstallFactory(info.Instance.GetType().Module);
                    }
                }
                catch(Exception){log.LogDebug("Keeping all backpack constructor writes.");}
            }
            return result;
        }

        private static bool OwnChange(Patches p)
        {
            if(p==null || p.Prefixes.Count!=0 || p.Postfixes.Count!=0 || p.Finalizers.Count!=0 ||
               p.ILManipulators.Count!=0 || p.Transpilers.Count!=1)return false;
            var tr=p.Transpilers[0];
            return (tr.owner==Id || tr.owner==RegistrationWrites.Id+".itemsettings") &&
                tr.PatchMethod.DeclaringType==typeof(ConstructorSaves) && tr.PatchMethod.Name==nameof(ConstructorSaves.Rewrite);
        }
        internal void EnableDefaults(MethodInfo method)
        {
            if(current!=this || change==null || method==null || !method.IsGenericMethodDefinition ||
                Harmony.GetPatchInfo(method)?.Owners.Count>0)return;
            if(!(Harmony.GetPatchInfo(change)?.Owners.Count>0))
                hook.Patch(change,transpiler:new HarmonyMethod(typeof(ConstructorSaves),nameof(ConstructorSaves.Rewrite)));
            if(ConstructorSaves.Matched && OwnChange(Harmony.GetPatchInfo(change)))binder=method;
        }

        internal static bool CanJoin(ConfigFile candidate,ConfigEntryBase entry)
        {
            var c=current;
            if(c==null || c.binder==null || !ReferenceEquals(candidate,c.file) || c.Writes==0 ||
                c.Errors!=0 || Descriptions.Active!=null)return false;
            try
            {
                // Exclude changed and detached entries. Wait for one successful write.
                if((c.external!=null && (!(c.external.GetValue(null) is IList externalBags) || externalBags.Count!=0)) ||
                   !ConstructorSaves.IsNewBinding(candidate,entry,c.file) ||
                   !ConstructorSaves.FromOwner(null,null,null,false,c.binder) ||
                   !Compatible(true) || !OwnChange(Harmony.GetPatchInfo(change)) ||
                   Harmony.GetPatchInfo(c.binder)?.Owners.Count>0)return false;
                // Keep a sharing violation at its original point, before the
                // loader inserts the key. Never create, truncate or write here.
                if(!c.Accessible())return false;
                ++c.Joined;
                return true;
            }
            catch(Exception){c.binder=null;return false;}
        }

        private static bool Compatible(bool attached)
        {
            if(save==null || methods.Any(m=>m==null || Harmony.GetPatchInfo(m)?.Owners.Count>0))return false;
            var patches=Harmony.GetPatchInfo(save);
            if(patches==null)return !attached;
            if(patches.Postfixes.Count!=0 || patches.ILManipulators.Count!=0)return false;
            foreach(var p in patches.Prefixes)
            {
                if(p.owner==RegistrationWrites.Id+".itemsettings" && p.PatchMethod.DeclaringType==typeof(RegistrationWrites)
                    && p.PatchMethod.Name=="BeforeSave")continue;
                if(attached && p.owner==Id && p.PatchMethod.DeclaringType==typeof(MenuComments) && p.PatchMethod.Name==nameof(Begin))continue;
                return false;
            }
            if(!attached)return patches.Transpilers.Count==0 && patches.Finalizers.Count==0;
            return patches.Transpilers.Count==1 && patches.Transpilers[0].owner==Id &&
                patches.Transpilers[0].PatchMethod.DeclaringType==typeof(Descriptions) &&
                patches.Finalizers.Count==1 && patches.Finalizers[0].owner==Id &&
                patches.Finalizers[0].PatchMethod.DeclaringType==typeof(MenuComments);
        }
        internal bool Attach()
        {
            if(current!=null || Descriptions.Active!=null || !Compatible(false))return false;
            try
            {
                hook=new Harmony(Id);
                hook.Patch(save,prefix:new HarmonyMethod(typeof(MenuComments),nameof(Begin)),
                    transpiler:new HarmonyMethod(typeof(Descriptions),nameof(Descriptions.Rewrite)),
                    finalizer:new HarmonyMethod(typeof(MenuComments),nameof(Finish)));
                if(!Descriptions.Matched || !Compatible(true)){Dispose();return false;}
                current=this;
                return true;
            }
            catch{Dispose();throw;}
        }

        private static bool Begin(ConfigFile __instance,out long __state)
        {
            __state=0;
            var c=current;
            if(c==null || Descriptions.Active!=null)return true;
            if(!ReferenceEquals(__instance,c.file))
            {
                c.OtherInstance(__instance);
                return true;
            }
            try
            {
                if(!Compatible(true)){c.suspended=true;return true;}
                if(c.DeferBinding())return false;
                __state=Stopwatch.GetTimestamp();
                Descriptions.Active=c.cache;
            }
            catch(Exception){c.suspended=true;}
            return true;
        }
        private static void Finish(long __state,Exception __exception)
        {
            var c=current;
            if(c==null || __state==0)return;
            if(ReferenceEquals(Descriptions.Active,c.cache))Descriptions.Active=null;
            c.ticks+=Stopwatch.GetTimestamp()-__state;
            if(__exception!=null){++c.Errors;c.cache.Clear();}
            else {++c.Writes;c.pending=0;}
        }
        internal IEnumerator UntilMenu()
        {
            var timer=Stopwatch.StartNew();
            var wait=new WaitForSecondsRealtime(.25f);
            while(hook!=null && timer.Elapsed.TotalSeconds<40)
            {
                try {if(menu.GetValue(null)!=null)break;}
                catch(Exception){break;}
                yield return wait;
            }
            Dispose();
        }
        internal static void End(){current?.Dispose();}
        public void Dispose()
        {
            if(current==this)FinishGroup();
            if(current==this)current=null;
            if(ReferenceEquals(Descriptions.Active,cache))Descriptions.Active=null;
            if(hook==null)return;
            var h=hook;
            hook=null;
            try {h.UnpatchSelf();}
            catch(Exception e){log?.LogWarning("Comment cleanup failed. "+e.GetBaseException().Message);}
            log?.LogInfo("Menu comments writes="+Writes+" errors="+Errors+" reused="+Hits+
                " captured="+cache.NewRows+" normal="+cache.Bypassed+" writeMs="+ticks*1000/Stopwatch.Frequency+
                " constructors="+Joined+" deferred="+Deferred+" extraFlushes="+ExtraFlushes);
            cache.Clear();
        }
    }
}
