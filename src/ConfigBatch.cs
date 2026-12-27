using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;
using BepInEx;
using BepInEx.Logging;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using HarmonyLib;

namespace Oathforge
{
    // Load before content mods. This pass is limited to startup, not world loads or settings changes.
    [BepInPlugin("001.oathforge.config", "Oathforge Startup Public Config", Plugin.Version)]
    public sealed class ConfigBatch : BaseUnityPlugin, ILogListener
    {
        private const string Id="001.oathforge.config";
        private static ConfigBatch current;
        internal static bool Removing {get;private set;}
        private Harmony hook;
        private Thread owner;
        private bool active, flushing;
        private int deferred, writes, explicitWrites;
        private BindingTarget target;
        private BindingScope scope;
        private ConfigFile pending;
        private ConfigFile raftFile;
        private bool groupRaft;
        private int raftDeferred, raftDefaults;
        private BundleReads bundles;
        private bool sequenceTried;
        private UpdateIndex changes;
        private MethodBase[] saveChecks,commentChecks;
        private bool saveConflict, commentConflict, rewriter, defaultHook;
        internal static bool Compatible {get;private set;}
        private PatchEmission emission;
        private StartupMetadata metadata;
        private RegistrationWrites registration,items;
        private bool itemSettingsEnabled;
        private bool registrationEnabled;
        private Descriptions descriptions;
        private MenuComments menuComments;
        private TranslationRows translations;
        private TranslationJson languageJson;
        private PluginNames namesReader;
        private int initialReads;
        private bool batch,groupDefaults;
        private int detected;
        private string loading;
        private int initialHits, initialBinds;
        private int joined, initialJoined;
        private bool reportedFallback;
        private readonly HashSet<string> allowed=new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private void Awake()
        {
            try
            {
                batch=Config.Bind("Startup","BatchBindings",true,"Coalesce repeated binding saves for selected existing config files during plugin initialization only.").Value;
                bool reuse=Config.Bind("Startup","ReuseDescriptions",true,"Reuse unchanged loader-generated config comments within one plugin startup. Never caches current setting values.").Value;
                if(!batch && !reuse)return;
                if(typeof(ConfigFile).Module.ModuleVersionId!=new Guid("fca32019-e8e4-4f4f-9f48-9fcb90a6b753"))
                    throw new NotSupportedException("Unverified BepInEx assembly.");
                if(Chainloader.PluginInfos.ContainsKey("valheimmods.ValPerfPatcher") ||
                    Directory.Exists(Path.Combine(Paths.PluginPath,"BarryWhite-ValPerfPatcher")))
                    throw new NotSupportedException("ValPerfPatcher installed.");
                string names=Config.Bind("Startup","Files",
                    string.Join(",",new List<string>(System.Linq.Enumerable.Distinct(Array.ConvertAll(BindingTarget.Known,t=>t.FileName)))),
                    "Subset of supported existing config filenames. Unknown versions and files always use normal saves. Restart after changes.").Value;
                foreach(string name in names.Split(','))
                {
                    string file=name.Trim();
                    if(!BindingTarget.IsKnown(file)) continue;
                    string path=Path.GetFullPath(Path.Combine(Paths.ConfigPath,file));
                    if(File.Exists(path) && new FileInfo(path).Length>0) allowed.Add(path);
                }
                batch &= allowed.Count>0;
                groupRaft=batch && Config.Bind("Startup","GroupRaftHelper",true,
                    "Group automatic writes from the verified RAFT configuration helper until setup returns.").Value;
                registrationEnabled=groupRaft && Config.Bind("Startup","GroupRaftRegistration",true,
                    "Group only automatic configuration writes during the supported RAFT menu registration.").Value;
                itemSettingsEnabled=batch && Config.Bind("Startup","GroupItemSettings",true,
                    "Group automatic ItemStacks binding writes during menu setup and the next verified item registration.").Value;
                groupDefaults=batch && Config.Bind("Startup","GroupInitialDefaults",true,
                    "For verified mods, group automatic writes of settings still being constructed into an already pending startup save.").Value;
                var comments=AccessTools.Method(typeof(ConfigEntryBase),nameof(ConfigEntryBase.WriteDescription));
                if(comments==null || Harmony.GetPatchInfo(comments)?.Owners.Count>0 ||
                   Harmony.GetPatchInfo(AccessTools.Method(typeof(TomlTypeConverter),nameof(TomlTypeConverter.ConvertToString)))?.Owners.Count>0)reuse=false;
                if(!batch && !reuse)return;
                var save=AccessTools.Method(typeof(ConfigFile),"Save",Type.EmptyTypes);
                var reload=AccessTools.Method(typeof(ConfigFile),"Reload",Type.EmptyTypes);
                saveChecks=groupDefaults ? new MethodBase[]{save,reload,AccessTools.DeclaredMethod(typeof(ConfigFile),"OnSettingChanged",
                    new[]{typeof(object),typeof(ConfigEntryBase)})} : new MethodBase[]{save,reload};
                commentChecks=new MethodBase[]{comments,AccessTools.Method(typeof(TomlTypeConverter),nameof(TomlTypeConverter.ConvertToString))};
                // An unrelated writer or a changed profiler is not evidence
                // against game startup, loader inventory, or stream tuning.
                // Install no Save, Reload or change hooks on this path.
                if(!StartupHelpers.CanGroup() || !StartupHelpers.Unmodified(save) ||
                    !StartupHelpers.Unmodified(reload))
                {
                    DisableWrites();
                    reuse=false;
                    Logger.LogInfo("Keeping original config handling. Other startup checks remain independent.");
                }
                owner=Thread.CurrentThread;
                current=this;
                hook=new Harmony(Id);
                if(batch) hook.Patch(reload,prefix:new HarmonyMethod(typeof(ConfigBatch),nameof(BeforeReload)));
                if(batch || reuse)hook.Patch(save,
                    prefix:batch ? new HarmonyMethod(typeof(ConfigBatch),nameof(BeforeSave)) : null,
                    transpiler:reuse ? new HarmonyMethod(typeof(Descriptions),nameof(Descriptions.Rewrite)) : null);
                rewriter=reuse;
                if(reuse && Descriptions.Matched)descriptions=new Descriptions(null,Config.Bind("Startup","RangeDescriptions",true,
                    "Reuse unchanged comments for stock numeric ranges with the same read-only number format.").Value);
                if (Config.Bind("Startup","ReadPluginNames",true,
                    "Use a direct getter for current plugin type names during supported Jotunn startup scans.").Value)
                    namesReader=new PluginNames();
                if(groupDefaults)InstallDefaultGrouping();
                if(Config.Bind("Startup","DetectPluginChanges",true,
                    "Record plugin identity tokens only. Never store resource data.").Value)
                    changes=new UpdateIndex(Paths.PluginPath);
                if(Config.Bind("Startup","EmbeddedBundleReads",true,
                    "Read only UnityFS layout metadata and tune native streaming. No asset store.").Value)
                    bundles=BundleReads.Install(hook,Logger,Config.Bind("Startup","NativeAsync",true,
                        "Tune native asynchronous reads and overlap verified original requests during startup. Requires EmbeddedBundleReads.").Value);

                var emit=Config.Bind("Startup","PatchEmission",true,
                    "Use verified instruction writers through the first menu on the supported MonoMod build.").Value;
                var fastKeys=Config.Bind("Startup","ConfigKeyChecks",true,
                    "Scan setting names with the loader's current list of restricted characters.").Value;
                fastKeys&=!saveConflict;
                var lookups=Config.Bind("Startup","SharedMetadata",true,
                    "Reuse successful Harmony field and method lookups during startup.").Value;
                if(lookups)
                {
                    try { CompatibilityInput.Install(hook,Logger); }
                    catch(Exception e){CompatibilityInput.Stop(Logger);Logger.LogInfo("Keeping normal compatibility input. "+e.GetBaseException().Message);}
                }
                metadata=new StartupMetadata(Logger);
                try { if(!metadata.Install(fastKeys,lookups))metadata=null; }
                catch(Exception e)
                {
                    metadata?.Dispose(); metadata=null;
                    Logger.LogInfo("Keeping standard metadata searches. "+e.GetBaseException().Message);
                }
                if(emit)
                {
                    try { emission=metadata!=null ? metadata.PrepareEmitter() : PatchEmission.Install(hook); }
                    catch(Exception ex){Logger.LogInfo("Standard patch helpers retained. "+ex.GetBaseException().Message);}
                    Logger.LogInfo("Patch helpers enabled="+(emission!=null));
                }
                BepInEx.Logging.Logger.Listeners.Add(this);
                active=true;
                Compatible=true;
                Logger.LogInfo("Binding pass enabled="+batch+", shared comment reuse="+(descriptions!=null)+".");
                if (Config.Bind("Startup","ReuseTranslationRows",true,
                    "Reuse identical language table parsing until the menu loads. Every translation registration still runs.").Value &&
                    StartupHelpers.CanGroup(true))
                {
                    translations = new TranslationRows(Logger,Config.Bind("Startup","SharedLocalization",true,
                        "Reuse verified language filenames during plugin and menu setup. File contents and registrations remain live.").Value);
                    translations.Install();
                    if(batch && Config.Bind("Startup","ReadTranslationJson",true,
                        "Use a strict string-only reader for supported embedded translation tables during startup.").Value)
                        languageJson=new TranslationJson(Logger);
                }
            }
            catch(Exception e)
            {
                Compatible=false;
                itemSettingsEnabled=registrationEnabled=false;
                try { metadata?.Dispose();Logger.LogWarning("Binding pass skipped: "+e.GetBaseException().Message);Cleanup(); }
                finally { EndTranslations(); }
            }
        }

        private void InstallDefaultGrouping()
        {
            try
            {
                var changed=AccessTools.DeclaredMethod(typeof(ConfigFile),"OnSettingChanged",
                    new[]{typeof(object),typeof(ConfigEntryBase)});
                if(changed==null || changed.IsStatic || changed.ReturnType!=typeof(void) ||
                    Harmony.GetPatchInfo(changed)?.Owners.Count>0)
                    throw new NotSupportedException("Changed or intercepted loader event.");
                hook.Patch(changed,transpiler:new HarmonyMethod(typeof(ConstructorSaves),nameof(ConstructorSaves.Rewrite)));
                defaultHook=true;
                if(!ConstructorSaves.Matched)throw new NotSupportedException("Unknown loader write site.");
                ConstructorSaves.CanJoin=JoinDefault;
                Logger.LogInfo("Initial default grouping enabled.");
            }
            catch(Exception e){Logger.LogWarning("Initial default grouping skipped. "+e.GetBaseException().Message);}
        }

        // Only RaftConfig's verified setup detour can open this window.
        internal static ConfigBatch BeginRaft(ConfigFile file)
        {
            var c=current;
            if(ReferenceEquals(c,null) || !c.active || c.owner!=Thread.CurrentThread ||
               !c.groupRaft || c.flushing || c.raftFile!=null || file==null ||
               c.target?.FileName!="zolantris.ValheimRAFT.cfg" || !c.allowed.Contains(file.ConfigFilePath) ||
               !file.SaveOnConfigSet || (c.pending!=null && !ReferenceEquals(c.pending,file)))return null;
            c.raftFile=file;
            c.raftDeferred=c.deferred;
            c.raftDefaults=c.joined;
            return c;
        }

        internal void EndRaft()
        {
            var file=raftFile;
            raftFile=null;
            if(file==null)return;
            if(ReferenceEquals(pending,file))Flush();
            Logger.LogInfo("RAFT setup grouped requests="+(deferred-raftDeferred)+" defaults="+(joined-raftDefaults));
        }

        private bool JoinDefault(ConfigFile file,ConfigEntryBase entry)
        {
            if(!active || flushing || target==null || Thread.CurrentThread!=owner ||
               !ConstructorSaves.IsNewBinding(file,entry,pending))return false;
            if(scope!=null && !scope.Open)return false;
            bool known=ConstructorSaves.FromOwner(target,file.ConfigFilePath,Paths.ConfigPath,ReferenceEquals(file,raftFile));
            if(!known)
            {
                if(!reportedFallback)
                {
                    reportedFallback=true;
                    var trace=new StackTrace(1,false);
                    var names=new List<string>();
                    for(int i=0;i<trace.FrameCount && i<16;i++)names.Add(trace.GetFrame(i).GetMethod()?.Name);
                    Logger.LogDebug("Initial default kept on loader path. "+string.Join(" > ",names));
                }
                return false;
            }
            if(!CheckWrite(file))return false;
            ++joined;
            return true;
        }

        // Only saves internal to Bind<T> are eligible. Keep explicit saves, later setting changes,
        // worker threads and calls whose origin cannot be established on the original path.
        private static bool BeforeSave(ConfigFile __instance)
        {
            var c=current;
            if(ReferenceEquals(c,null) || !c.active || c.saveConflict || c.flushing || Thread.CurrentThread!=c.owner) return true;
            if(c.loading==SuiteEntry.Earlier)MemoryRequest.OnConfiguration(c.hook);
            if(!c.sequenceTried && c.bundles!=null && c.loading==ItemPipeline.Window)
            {
                c.sequenceTried=true;
                ItemPipeline.TryBegin(c.hook,c.Logger);
            }
            try
            {
                if(!c.CheckWrite(__instance))return true;
                if(c.target==null || !c.allowed.Contains(__instance.ConfigFilePath)) return true;
                if(c.target.FileName==TranslationJson.EpicId+".cfg" && __instance.ConfigFilePath.EndsWith(c.target.FileName,StringComparison.OrdinalIgnoreCase))
                    c.languageJson?.TryInstall(c.hook);
                if(c.scope!=null && !c.scope.Open)
                {
                    if(Chainloader.PluginInfos.TryGetValue(BindingScope.Fuel,out var plugin))
                        c.scope.Arm(c.hook,c.target,__instance.ConfigFilePath,Paths.ConfigPath,plugin.Location);
                    return true;
                }
                if(c.pending!=null && !ReferenceEquals(c.pending,__instance))
                {
                    if(c.SamePath(__instance)) { c.Flush(); c.target=null; }
                    return true;
                }
                bool eligible=__instance.SaveOnConfigSet && BindingCaller(c.target,__instance.ConfigFilePath,ReferenceEquals(__instance,c.raftFile));
                if(!eligible)
                {
                    // An explicit full save includes all current bindings. Never queue a second
                    // write over it. Errors from the original save propagate normally.
                    if(ReferenceEquals(c.pending,__instance)){c.pending=null;++c.explicitWrites;}
                    return true;
                }
                c.pending=__instance;
                ++c.deferred;
                return false;
            }
            catch(Exception){return true;}
        }
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        internal static bool BindingCaller(BindingTarget target, string path, bool inRaft,MethodBase only=null)
        {
            bool binding=false;
            // On this Mono build StackTrace constructs StackFrame objects up to
            // the top of the thread. Stop at the first caller outside the loader.
            for(int i=1;i<=16;i++)
            {
                var method=new StackFrame(i,false).GetMethod();
                if(method==null)return false;
                if(method.DeclaringType==typeof(ConfigBatch) || method.DeclaringType==typeof(RegistrationWrites) ||
                    method.DeclaringType==typeof(MenuComments))continue;
                if(method.DeclaringType==typeof(ConfigFile) && method.Name=="Bind"){binding=true;continue;}
                if(binding && only is MethodInfo generic && generic.IsGenericMethodDefinition)
                    return method is MethodInfo m && m.IsGenericMethod && Equals(m.GetGenericMethodDefinition(),generic);
                if(binding)return only!=null ? Equals(method,only) : target.MatchesCaller(path,Paths.ConfigPath,method,inRaft,
                    target.NeedsParent ? new StackFrame(i+1,false).GetMethod() : null);
                // Never cross a settings notification to reach the ItemStacks
                // constructor. The generated Save wrapper still has to reach
                // the existing Save-frame check below on the installed Mono.
                if(!(only is ConstructorInfo) && method.DeclaringType!=null &&
                   method.Module==typeof(ConfigFile).Module &&
                   method.DeclaringType.Namespace=="BepInEx.Configuration" &&
                   (method.Name=="OnSettingChanged" || method.Name=="set_Value" ||
                    method.Name=="set_BoxedValue" || method.Name=="SetSerializedValue" ||
                    method.Name==".ctor"))continue;
                if(method.Name.Contains("ConfigFile") && method.Name.Contains("Save") &&
                   (method.Name.Contains("DMD") || method.Name.Contains("Trampoline")))continue;
                if(method.DeclaringType==typeof(ConfigFile) && method.Name=="Save")continue;
                return false;
            }
            return false;
        }
        private bool SamePath(ConfigFile file)
        {
            return pending!=null && string.Equals(pending.ConfigFilePath,file.ConfigFilePath,StringComparison.OrdinalIgnoreCase);
        }
        private static void BeforeReload(ConfigFile __instance)
        {
            var c=current;
            if(ReferenceEquals(c,null) || !c.active || c.flushing || Thread.CurrentThread!=c.owner) return;
            if(c.loading==SuiteEntry.Earlier)MemoryRequest.OnConfiguration(c.hook);
            if(!c.SamePath(__instance))return;
            if(!ReferenceEquals(c.pending,__instance))c.target=null;
            c.Flush();
        }
        // Recheck all callback groups. A patch with another method under
        // our name must never qualify. Also notice a later removal of our hook.
        private bool Uncontested(MethodBase[] methods)
        {
            try
            {
                if(methods==saveChecks)
                {
                    if(saveChecks.Length<2 || saveChecks[0]==null || saveChecks[1]==null)return false;
                    if(!StartupHelpers.BindHooks(Harmony.GetPatchInfo(saveChecks[0]),0,batch,rewriter))return false;
                    if(!StartupHelpers.BindHooks(Harmony.GetPatchInfo(saveChecks[1]),1,batch,false))return false;
                    if(saveChecks.Length==3 && (saveChecks[2]==null ||
                       !StartupHelpers.BindHooks(Harmony.GetPatchInfo(saveChecks[2]),2,false,defaultHook)))return false;
                    return true;
                }
                foreach(var method in methods)if(!StartupHelpers.Unmodified(method))return false;
                return true;
            }
            catch(Exception){return false;}
        }
        private void DisableWrites()
        {
            saveConflict=true;
            batch=groupRaft=itemSettingsEnabled=registrationEnabled=groupDefaults=false;
            ConstructorSaves.CanJoin=null;
        }
        // Also verify inside each supported settings window. A plugin can
        // change a loader method during its own Awake. The current Save (or
        // the ordinary call from ConstructorSaves) covers its pending file.
        // Another pending file must retain its order before that live call.
        private bool CheckWrite(ConfigFile file)
        {
            RecheckHooks();
            if(!saveConflict)return true;
            if(ReferenceEquals(pending,file))
            {
                pending=null;
                ++explicitWrites;
            }
            else if(pending!=null)Flush();
            return false;
        }

        private void RecheckHooks()
        {
            if(!saveConflict && !Uncontested(saveChecks))
            {
                DisableWrites();
                Logger.LogInfo("Config hooks changed. Keeping standard saves for remaining plugins.");
            }
            if(!commentConflict && (saveConflict || !Uncontested(commentChecks)))
            {
                commentConflict=true;
                descriptions?.Clear();
                descriptions=null;
                Descriptions.Active=null;
                Logger.LogInfo("Config hooks changed. Keeping standard comments.");
            }
        }
        public void LogEvent(object sender,LogEventArgs args)
        {
            if(!active || flushing || owner!=Thread.CurrentThread ||
                args.Source.SourceName!="BepInEx" || !(args.Data is string message))return;
            if(message.StartsWith("Loading [",StringComparison.Ordinal))
            {
                emission?.Recheck();
                scope?.Release();
                scope=null;
                Flush();
                ReportCoverage();
                detected++;
                descriptions?.Clear();
                RecheckHooks();
                Descriptions.Active=descriptions;
                namesReader?.TryInstall(hook,Logger);
                languageJson?.TryLibrary(hook);
                initialReads=namesReader?.Reads ?? 0;
                target=batch ? BindingTarget.ForLoad(message) : null;
                if(target==null && batch && BindingTarget.KnownOtherVersion(message))
                    Logger.LogInfo("Version-specific config grouping skipped for "+message.Substring(8)+". Standard writes retained.");
                if(batch && target?.FileName==BindingScope.Fuel+".cfg")
                    scope=new BindingScope(Id,EndFuelSetup);
                loading=message.Substring(8);
                StreamSuite.Enter(loading);
                translations?.DuringChain();
                initialHits=descriptions?.Hits ?? 0;
                initialBinds=deferred;
                initialJoined=joined;
            }
            else if(message.StartsWith("Chainloader startup complete",StringComparison.Ordinal))
            {
                if(metadata==null)emission?.Stop();
                if(emission!=null)Logger.LogInfo(emission.Summary);
                scope?.Release();
                scope=null;
                active=false;
                ConstructorSaves.CanJoin=null;
                Flush();
                ReportCoverage();
                Descriptions.Active=null;
                PluginNames.Active=null;
                if(languageJson!=null && languageJson.InScene && message.EndsWith(", 0 skipped, 0 failed)",StringComparison.Ordinal))
                {
                    languageJson.EndPlugin();
                    languageJson=null; // The metadata scope now owns the reader and its cleanup.
                }
                else languageJson?.Release();
                CompatibilityInput.Stop(Logger);
                StreamSuite.End();
                BundleReads.Active=null;
                bool clean=message.EndsWith(", 0 skipped, 0 failed)",StringComparison.Ordinal);
                bundles?.Report(Logger,clean);
                if(changes!=null && clean)
                    Logger.LogInfo(changes.Snapshot(Path.Combine(Paths.BepInExRootPath,"cache")));
                Logger.LogInfo("Startup plugin names read="+(namesReader?.Reads ?? 0));
                if(descriptions!=null)
                {
                    Logger.LogInfo("Plugin starts observed="+detected+" config comments reused="+descriptions.Hits+
                        " captured="+descriptions.NewRows+" normal="+descriptions.Bypassed+" directOnFlush="+descriptions.Direct+
                        " bufferedSaves="+descriptions.Buffered);
                    descriptions.Clear();
                }
                Logger.LogInfo("Binding totals requests="+deferred+" flushes="+writes+" explicit="+explicitWrites+" initialDefaults="+joined);
            }
        }
        private void ReportCoverage()
        {
            if(loading==null)return;
            if(loading==ItemPipeline.Window)ItemPipeline.End(Logger);
            languageJson?.EndPlugin();
            bundles?.Window(Logger,loading);
            int reused=descriptions==null?0:descriptions.Hits-initialHits;
            int grouped=deferred-initialBinds;
            int reads=(namesReader?.Reads ?? 0)-initialReads;
            if(reused!=0 || grouped!=0 || reads!=0)
                Logger.LogInfo("During "+loading+" reused comments="+reused+" deferred requests="+grouped+
                    " initialDefaults="+(joined-initialJoined)+" nameReads="+reads);
            loading=null;
        }
        private void EndFuelSetup()
        {
            int before=writes;
            Flush();
            Logger.LogInfo("AutomaticFuel settings grouped="+(deferred-initialBinds)+" flushes="+(writes-before)+
                " defaults="+(joined-initialJoined)+" before config cleanup.");
        }
        private void Flush()
        {
            if(flushing || pending==null)return;
            flushing=true;
            try
            {
                var file=pending;
                try
                {
                    RecheckHooks();
                    if(descriptions==null)file.Save();
                    else descriptions.Flush(file.Save);
                    pending=null;
                    ++writes;
                }
                catch(Exception e){active=false; Logger.LogError("Config write failed for "+file.ConfigFilePath+": "+e.Message);return;}
                Logger.LogInfo("Flushed "+Path.GetFileName(file.ConfigFilePath)+" at request "+deferred+".");
            }
            finally {flushing=false;}
        }
        private void FinishReads()
        {
            StreamSuite.End();
            ItemPipeline.End(Logger);
            BundleReads.Active=null;
        }
        public void Dispose(){FinishReads();emission?.Stop();active=false;scope?.Release();scope=null;languageJson?.Release();ConstructorSaves.CanJoin=null;Flush();}
        private void Cleanup()
        {
            StreamSuite.End();
            ItemPipeline.End(Logger);
            CompatibilityInput.Stop(Logger);
            if(metadata==null)emission?.Stop();
            emission=null;
            languageJson?.Release();
            scope?.Release();
            scope=null;
            active=false;
            ConstructorSaves.CanJoin=null;
            Flush();
            Descriptions.Active=null;
            descriptions?.Clear();
            PluginNames.Active=null;
            BundleReads.Active=null;
            
            bundles=null;
            raftFile=null;
            BepInEx.Logging.Logger.Listeners.Remove(this);
            if(ReferenceEquals(current,this))current=null;
            if(hook!=null){hook.UnpatchSelf();hook=null;}
        }
        private void Start()
        {
            bool scheduled=false;
            try
            {
                if(Removing || !Compatible)return;
                BeginMenu();
                if(translations==null)return;
                try
                {
                    if(TranslationRows.Active==translations || translations.Install())
                        scheduled=StartCoroutine(translations.UntilMenu())!=null;
                }
                catch(Exception e){Logger.LogDebug("Translation startup skipped. "+e.GetBaseException().Message);}
                if(!scheduled)Logger.LogInfo("Standard translation parsing retained.");
            }
            finally
            {
                MenuNotifications.DropUnused();
                if(!scheduled)EndTranslations();
            }
        }
        private void BeginMenu()
        {
            Cleanup();
            
            Logger.LogInfo("Startup configuration hooks released.");
            if(metadata!=null)
            {
                try { StartCoroutine(metadata.UntilMenu()); }
                catch(Exception){ metadata.Dispose(); }
            }
            if(saveConflict || !StartupHelpers.CanGroup()){Logger.LogInfo("Keeping standard menu writes after configuration check.");return;}
            string path=Path.GetFullPath(Path.Combine(Paths.ConfigPath,"zolantris.ValheimRAFT.cfg"));
            if(registrationEnabled && allowed.Contains(path))
            {
                try
                {
                    registration=RegistrationWrites.InstallRaft(Logger,path,groupDefaults);
                    if(registration!=null)StartCoroutine(registration.UntilMenu());
                }
                catch(Exception e)
                {
                    registration?.Dispose();
                    Logger.LogInfo("RAFT registration kept standard writes. "+e.GetBaseException().Message);
                }
            }
            string itemPath=Path.GetFullPath(Path.Combine(Paths.ConfigPath,"net.mtnewton.itemstacks.cfg"));
            if(itemSettingsEnabled && allowed.Contains(itemPath))
            {
                if(groupDefaults && descriptions!=null &&
                   allowed.Contains(Path.Combine(Paths.ConfigPath,MenuComments.PluginId+".cfg")))
                    MenuNotifications.Prepare();
                try
                {
                    items=RegistrationWrites.InstallItems(Logger,itemPath);
                    if(items!=null)StartCoroutine(items.UntilMenu());
                }
                catch(Exception e)
                {
                    items?.Dispose();
                    Logger.LogInfo("Item settings kept standard writes. "+e.GetBaseException().Message);
                }
            }
            if(descriptions!=null && allowed.Contains(Path.Combine(Paths.ConfigPath,MenuComments.PluginId+".cfg")))
            {
                try
                {
                    menuComments=MenuComments.Install(Logger,groupDefaults);
                    if(menuComments!=null && StartCoroutine(menuComments.UntilMenu())==null)menuComments.Dispose();
                }
                catch(Exception){menuComments?.Dispose();Logger.LogInfo("Keeping original setup comments.");}
            }
        }
        private void EndTranslations()
        {
            var rows=translations;
            translations=null;
            rows?.Dispose();
        }
        private void EndMenu()
        {
            try { menuComments?.Dispose();items?.Dispose();registration?.Dispose(); }
            finally { MenuNotifications.Stop();EndTranslations(); }
        }
        private void OnDisable()
        {
            try { FinishReads();StartupHelpers.Disable();metadata?.Dispose(); }
            finally { EndMenu(); }
        }
        private void OnDestroy()
        {
            try { StartupHelpers.Disable();metadata?.Dispose(); }
            finally { try { EndMenu(); } finally { Cleanup(); } }
        }
    }
}
