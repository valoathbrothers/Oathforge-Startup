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
    // Only bind-triggered writes from the known menu registration callers are
    // eligible. Leave values, change events and SaveOnConfigSet alone.
    internal sealed class RegistrationWrites : IDisposable
    {
        internal const string Id="oathforge.startup.registration";
        [ThreadStatic] private static RegistrationWrites owner, writer;
        private readonly ManualLogSource log;
        private readonly ConfigFile file;
        private readonly FieldInfo registryFile;
        private readonly MethodBase final;
        private readonly bool itemSettings;
        private readonly Stopwatch elapsed=new Stopwatch();
        private Harmony listener, writes;
        private FieldInfo menu;
        private bool pending, flushing, attempted, active;
        internal int Grouped, Saved, Defaults, Requests;
        private string reason;
        private static readonly MethodInfo Save=AccessTools.DeclaredMethod(typeof(ConfigFile),"Save",Type.EmptyTypes);
        private static readonly MethodInfo Reload=AccessTools.DeclaredMethod(typeof(ConfigFile),"Reload",Type.EmptyTypes);

        internal RegistrationWrites(ManualLogSource log,ConfigFile file,FieldInfo registryFile,MethodBase final)
        {
            this.log=log;
            this.file=file;
            this.registryFile=registryFile;
            this.final=final;
            itemSettings=final is ConstructorInfo;
        }
        private static bool Free(MethodBase m) => m!=null && !(Harmony.GetPatchInfo(m)?.Owners.Count>0);
        internal static RegistrationWrites InstallRaft(ManualLogSource log,string path)
        {
            if(!Chainloader.PluginInfos.TryGetValue(Plugin.Detector,out var detector) ||
               !Chainloader.PluginInfos.TryGetValue("zolantris.ValheimRAFT",out var raft) ||
               Chainloader.PluginInfos.ContainsKey("local.raftstartup") ||
               raft.Instance==null || detector.Instance==null ||
               raft.Instance.GetType().Module.ModuleVersionId!=new Guid("994c85b1-031c-4e68-b1f2-4b4a18faa9b5"))return null;
            var module=detector.Instance.GetType().Module;
            var file=raft.Instance.Config;
            if(module.ModuleVersionId!=new Guid("a97e7d60-1119-4204-b2c4-4f74185d14a8") ||
               !string.Equals(path,file.ConfigFilePath,StringComparison.OrdinalIgnoreCase) || !File.Exists(path))return null;
            var game=AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a=>!a.IsDynamic && a.GetName().Name=="assembly_valheim");
            if(game==null || game.ManifestModule.ModuleVersionId!=new Guid("b3cf4adf-0876-4019-8324-77f50fd4f5af"))return null;
            var startup=game.GetType("FejdStartup",true);
            var menu=AccessTools.DeclaredField(startup,"m_instance");
            if(menu==null || !menu.IsStatic || menu.FieldType!=startup || menu.GetValue(null)!=null)return null;
            var registry=module.GetType("ValheimVehicles.Prefabs.PrefabRegistryController",true);
            var outer=AccessTools.DeclaredMethod(registry,"InitAfterVanillaItemsAndPrefabsAreAvailable",Type.EmptyTypes);
            var end=AccessTools.DeclaredMethod(registry,"FinalizeRegistration",Type.EmptyTypes);
            var field=AccessTools.DeclaredField(registry,"_config");
            if(field==null || !field.IsStatic || field.FieldType!=typeof(ConfigFile))return null;
            var result=new RegistrationWrites(log,file,field,end){menu=menu};
            return result.Attach(outer) ? result : null;
        }
        internal static RegistrationWrites InstallItems(ManualLogSource log,string path)
        {
            if(!Chainloader.PluginInfos.TryGetValue("net.mtnewton.itemstacks",out var plugin) ||
               plugin.Instance==null || plugin.Metadata.Version.ToString()!="1.2.0")return null;
            var module=plugin.Instance.GetType().Module;
            if(module.ModuleVersionId!=new Guid("fbc45e4a-8e75-45a2-8185-94dd8720b5b5"))return null;
            var file=plugin.Instance.Config;
            if(!string.Equals(path,file.ConfigFilePath,StringComparison.OrdinalIgnoreCase) || !File.Exists(path))return null;
            var game=AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a=>!a.IsDynamic && a.GetName().Name=="assembly_valheim");
            if(game==null || game.ManifestModule.ModuleVersionId!=new Guid("b3cf4adf-0876-4019-8324-77f50fd4f5af"))return null;
            var start=game.GetType("FejdStartup",true);
            var menu=AccessTools.DeclaredField(start,"m_instance");
            if(menu==null || !menu.IsStatic || menu.FieldType!=start || menu.GetValue(null)!=null)return null;
            var field=AccessTools.DeclaredField(plugin.Instance.GetType(),"config");
            var tracker=module.GetType("ItemStacks.ItemTracker",true);
            var ctor=AccessTools.DeclaredConstructor(tracker,new[]{game.GetType("ItemDrop",true)});
            if(field==null || !field.IsStatic || field.FieldType!=typeof(ConfigFile) || !Free(ctor))return null;
            var result=new RegistrationWrites(log,file,field,ctor){menu=menu};
            try
            {
                if(!result.OpenWrites())return null;
                return result;
            }
            catch{result.Dispose();throw;}
        }
        internal bool Attach(MethodInfo outer)
        {
            if(owner!=null || !Free(outer) || !Free(final) || !outer.IsStatic || !final.IsStatic ||
                outer.ReturnType!=typeof(void) || !(final is MethodInfo finish) || finish.ReturnType!=typeof(void))return false;
            try
            {
                listener=new Harmony(Id);
                listener.Patch(outer,prefix:new HarmonyMethod(typeof(RegistrationWrites),nameof(Begin)),
                    finalizer:new HarmonyMethod(typeof(RegistrationWrites),nameof(Finish)));
                owner=this;
                return true;
            }
            catch { Dispose(); throw; }
        }
        private static void Begin(MethodBase __originalMethod,out RegistrationWrites __state)
        {
            __state=null;
            var c=owner;
            if(c==null || c.attempted)return;
            c.attempted=true;
            try
            {
                MenuComments.End();
                if(writer!=null && writer.itemSettings)writer.Dispose();
                var info=Harmony.GetPatchInfo(__originalMethod);
                if(info==null || info.Owners.Any(x=>x!=Id)){c.reason="other listeners";return;}
                if(!c.OpenWrites())return;
                __state=c;
            }
            catch(Exception e)
            {
                c.Close();
                c.log?.LogInfo("Keeping normal RAFT registration writes. "+e.GetBaseException().Message);
            }
        }
        internal bool OpenWrites()
        {
            if(writer!=null || ConstructorSaves.CanJoin!=null){reason="busy";return false;}
            if(!Free(final) || !Free(Save) || !Free(Reload)){reason="another hook";return false;}
            if(!file.SaveOnConfigSet || !ReferenceEquals(registryFile.GetValue(null),file))
                {reason="settings ownership";return false;}
            writes=new Harmony(Id+(itemSettings?".itemsettings":".writes"));
            writes.Patch(Reload,prefix:new HarmonyMethod(typeof(RegistrationWrites),nameof(BeforeReload)));
            writes.Patch(Save,prefix:new HarmonyMethod(typeof(RegistrationWrites),nameof(BeforeSave)));
            var change=AccessTools.DeclaredMethod(typeof(ConfigFile),"OnSettingChanged",
                new[]{typeof(object),typeof(ConfigEntryBase)});
            if(Free(change))
            {
                writes.Patch(change,transpiler:new HarmonyMethod(typeof(ConstructorSaves),nameof(ConstructorSaves.Rewrite)));
                if(ConstructorSaves.Matched)ConstructorSaves.CanJoin=JoinDefault;
            }
            writer=this;
            active=true;
            elapsed.Start();
            return true;
        }
        private bool IsTarget(ConfigFile candidate)
        {
            if(!active || flushing)return false;
            if(ReferenceEquals(candidate,file))return true;
            if(string.Equals(candidate.ConfigFilePath,file.ConfigFilePath,StringComparison.OrdinalIgnoreCase))
            {
                active=false;
                Flush();
            }
            return false;
        }
        private static void BeforeReload(ConfigFile __instance)
        {
            var c=writer;
            if(c!=null && c.IsTarget(__instance)){c.active=false;c.Flush();}
        }
        private bool JoinDefault(ConfigFile candidate,ConfigEntryBase entry)
        {
            if(!active || flushing || !pending || !ReferenceEquals(candidate,file) ||
                (itemSettings ? !(entry is ConfigEntry<int> || entry is ConfigEntry<float>) : !(entry is ConfigEntry<bool>)) ||
                !ConstructorSaves.IsNewBinding(candidate,entry,file) ||
                !ConstructorSaves.FromOwner(null,null,null,false,final))return false;
            ++Defaults;
            return true;
        }
        private static bool BeforeSave(ConfigFile __instance)
        {
            var c=writer;
            if(c==null || !c.IsTarget(__instance))return true;
            ++c.Requests;
            try
            {
                if(__instance.SaveOnConfigSet && ConfigBatch.BindingCaller(null,null,false,c.final))
                {
                    c.pending=true;
                    ++c.Grouped;
                    return false;
                }
            }
            catch(Exception) { }
            // A manual save writes the pending bindings, too.
            c.pending=false;
            return true;
        }
        private void Flush()
        {
            if(!pending || flushing)return;
            pending=false;
            flushing=true;
            try { file.Save();++Saved; }
            finally { flushing=false; }
        }
        private static void Finish(RegistrationWrites __state){__state?.Close();}
        private void Close()
        {
            active=false;
            if(writer==this)writer=null;
            if(writes==null)return;
            var hooks=writes;
            writes=null;
            if(ConstructorSaves.CanJoin==JoinDefault)ConstructorSaves.CanJoin=null;
            try { Flush(); }
            finally
            {
                elapsed.Stop();
                hooks.UnpatchSelf();
                if(itemSettings)StartupHelpers.Watch(log,file,registryFile,final);
                log?.LogInfo((itemSettings?"ItemStacks settings":"RAFT registration")+" grouped="+Grouped+" flushes="+Saved+" durationMs="+elapsed.ElapsedMilliseconds+
                    " defaults="+Defaults+" observed="+Requests);
            }
        }
        internal IEnumerator UntilMenu()
        {
            var timeout=Stopwatch.StartNew();
            var delay=new WaitForSecondsRealtime(.25f);
            int menuPolls=0;
            while(!attempted && (!itemSettings || active) && timeout.Elapsed.TotalMinutes<3)
            {
                try
                {
                    // FejdStartup sets m_instance in Awake, but adds ObjectDB in
                    // Start, after sceneLoaded. Keep the configuration listener
                    // until that call or the earlier handoff to RAFT.
                    if(menu.GetValue(null)!=null && ReadyToRelease(itemSettings,Grouped,++menuPolls))break;
                }
                catch(Exception) { break; }
                yield return delay;
            }
            Dispose();
        }
        internal static bool ReadyToRelease(bool items,int grouped,int polls)
        {
            return !items || grouped>0 || polls>=3;
        }
        public void Dispose()
        {
            if(reason!=null){log?.LogDebug("Keeping normal registration writes. "+reason);reason=null;}
            if(owner==this)owner=null;
            try { Close(); }
            finally { listener?.UnpatchSelf();listener=null; }
        }
    }
}
