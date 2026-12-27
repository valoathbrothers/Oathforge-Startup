using System;
using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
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
        [ThreadStatic] private static RegistrationWrites owner, writer, completing;
        private bool completed;
        private readonly ManualLogSource log;
        private readonly ConfigFile file;
        private readonly FieldInfo registryFile;
        private readonly MethodBase final;
        private readonly bool itemSettings,allowDefaults;
        private byte[] beforeWrites;
        private readonly Stopwatch elapsed=new Stopwatch();
        private Harmony listener, writes;
        private FieldInfo menu;
        private bool pending, flushing, attempted, active;
        internal int Grouped, Saved, Defaults, Requests;
        private string reason;
        private static readonly MethodInfo Save=AccessTools.DeclaredMethod(typeof(ConfigFile),"Save",Type.EmptyTypes);
        private static readonly MethodInfo Reload=AccessTools.DeclaredMethod(typeof(ConfigFile),"Reload",Type.EmptyTypes);

        internal RegistrationWrites(ManualLogSource log,ConfigFile file,FieldInfo registryFile,MethodBase final,bool allowDefaults=true)
        {
            this.log=log;
            this.file=file;
            this.registryFile=registryFile;
            this.final=final;
            itemSettings=final is ConstructorInfo;
            this.allowDefaults=allowDefaults && !itemSettings;
        }
        private static bool Free(MethodBase m) => StartupHelpers.Unmodified(m);
        internal static RegistrationWrites InstallRaft(ManualLogSource log,string path,bool defaults)
        {
            if(!Chainloader.PluginInfos.TryGetValue(Plugin.Detector,out var detector) ||
               !Chainloader.PluginInfos.TryGetValue("zolantris.ValheimRAFT",out var raft) ||
               Chainloader.PluginInfos.ContainsKey("local.raftstartup") ||
               raft.Instance==null || detector.Instance==null)return null;
            var module=detector.Instance.GetType().Module;
            var family=RaftFamily.For(module.ModuleVersionId);
            var file=raft.Instance.Config;
            if(family==null || !family.Host(raft.Instance.GetType().Module,raft.Metadata.Version.ToString()) ||
               !family.Registration(module) ||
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
            var result=new RegistrationWrites(log,file,field,end,defaults){menu=menu};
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
                if(info==null || info.ILManipulators.Count!=0 || info.Owners.Any(x=>x!=Id)){c.reason="other listeners";return;}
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
            writes.Patch(Save,prefix:new HarmonyMethod(typeof(RegistrationWrites),nameof(BeforeSave)),
                postfix:itemSettings?new HarmonyMethod(typeof(RegistrationWrites),nameof(AfterSave)):null);
            var change=AccessTools.DeclaredMethod(typeof(ConfigFile),"OnSettingChanged",
                new[]{typeof(object),typeof(ConfigEntryBase)});
            if(allowDefaults && Free(change))
            {
                writes.Patch(change,transpiler:new HarmonyMethod(typeof(ConstructorSaves),nameof(ConstructorSaves.Rewrite)));
                if(ConstructorSaves.Matched)ConstructorSaves.CanJoin=JoinDefault;
            }
            writer=this;
            active=true;
            elapsed.Start();
            return true;
        }
        // Never hold an ItemStacks default or restored-value notification.
        // Bind's final automatic save alone may be combined. Capture only a
        // digest of the user's config before the first such save. No file
        // contents survive the call or leave the process.
        private byte[] ReadStamp()
        {
            try
            {
                using(var stream=new FileStream(file.ConfigFilePath,FileMode.Open,FileAccess.Read,FileShare.Read))
                using(var hash=SHA256.Create())
                    return stream.Length<=8388608 ? hash.ComputeHash(stream) : null;
            }
            catch(IOException){return null;}
            catch(UnauthorizedAccessException){return null;}
            catch(CryptographicException){return null;}
        }
        private bool Unchanged()
        {
            if(!itemSettings)return true;
            var now=ReadStamp();
            return beforeWrites!=null && now!=null && beforeWrites.SequenceEqual(now);
        }
        private bool MayGroup()
        {
            if(!itemSettings)return true;
            if(!ReferenceEquals(registryFile.GetValue(null),file) ||
               !StartupHelpers.WriterSafe(final,Save,Reload))return false;
            if(!pending)beforeWrites=ReadStamp();
            return beforeWrites!=null;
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
                    if(c.MayGroup())
                    {
                        c.pending=true;
                        ++c.Grouped;
                        return false;
                    }
                    c.reason="owner or configuration changed";
                    c.active=false;
                }
            }
            catch(Exception) { c.reason="caller check failed";c.active=false; }
            // The item writer observes completion separately. No failed or
            // suppressed manual Save may clear outstanding automatic work.
            if(!c.itemSettings)c.pending=false;
            return true;
        }
        private static void AfterSave(ConfigFile __instance,bool __runOriginal)
        {
            var closing=completing;
            if(closing!=null && ReferenceEquals(__instance,closing.file))
            {
                closing.completed=__runOriginal;
                return;
            }
            var c=writer;
            if(__runOriginal && c!=null && c.itemSettings && !c.flushing && ReferenceEquals(c.file,__instance))
            {
                c.pending=false;
                c.beforeWrites=null;
            }
        }
        private void Flush()
        {
            if(!pending || flushing)return;
            if(itemSettings && (!ReferenceEquals(registryFile.GetValue(null),file) || !Unchanged()))
            {
                // Preserve an intervening edit, replacement or deletion. The
                // original Reload can now read it without our stale write.
                pending=false;
                active=false;
                beforeWrites=null;
                log?.LogWarning("Item settings changed or could no longer be verified. Left the file untouched.");
                return;
            }
            flushing=true;
            var last=completing;
            try
            {
                if(itemSettings){completed=false;completing=this;}
                file.Save();
                if(itemSettings && !completed)
                {
                    // Another prefix may have suppressed the original. Let
                    // that decision stand without reporting a successful save.
                    active=false;
                    pending=false;
                    log?.LogWarning("Item settings save was skipped. Keeping normal binding writes.");
                    return;
                }
                ++Saved;
                pending=false;
                beforeWrites=null;
            }
            finally { completing=last;flushing=false; }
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
            catch(IOException) when(itemSettings)
            {
                // One recovery attempt on close, only against unchanged data.
                // Even if it succeeds, preserve the original I/O error.
                try { if(pending && Unchanged())Flush(); }
                catch(Exception e){log?.LogWarning("Item settings recovery failed. "+e.GetType().Name);}
                throw;
            }
            finally
            {
                beforeWrites=null;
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
