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
using OathforgeAdaptive;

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
        private LayoutScope layout;
        private ConfigEntry<bool> layoutOption,batchOption,defaultOption,adaptiveOption;
        private ConfigEntry<string> selectedFiles;
        private string startupFiles;
        private int warfareInitial,warfareReloads;
        private ConfigFile pending;
        private ConfigFile raftFile;
        private bool groupRaft;
        private int raftDeferred, raftDefaults;
        private BundleReads bundles;
        private bool sequenceTried;
        private bool independentSequence;
        private ItemTrigger itemTrigger;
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
        private string missingArchitect;
        private string missingRaft, raftRelease, raftStamp;
        private ConfigFile observing;
        private int raftWrites;
        private RaftEvidence.Window raftWindow;
        private bool cleanLoader, retry, attempted;
        private Func<bool> recheckRaft;
        private const string RaftKey="raft.settings", RaftLabel="ValheimRAFT settings";

        private void Awake()
        {
            try
            {
                batchOption=Config.Bind("Startup","BatchBindings",true,"Coalesce repeated binding saves for selected existing config files during plugin initialization only.");
                batch=batchOption.Value;
                bool reuse=Config.Bind("Startup","ReuseDescriptions",true,"Reuse unchanged loader-generated config comments within one plugin startup. Never caches current setting values.").Value;
                if(!batch && !reuse)return;
                if(typeof(ConfigFile).Module.ModuleVersionId!=new Guid("fca32019-e8e4-4f4f-9f48-9fcb90a6b753"))
                    throw new NotSupportedException("Unverified BepInEx assembly.");
                if(Chainloader.PluginInfos.ContainsKey("valheimmods.ValPerfPatcher") ||
                    Directory.Exists(Path.Combine(Paths.PluginPath,"BarryWhite-ValPerfPatcher")))
                    throw new NotSupportedException("ValPerfPatcher installed.");
                bool trackPlugins=Config.Bind("Startup","DetectPluginChanges",true,
                    "Record plugin identity tokens only. Never store resource data.").Value;
                Recovery.Start(this,"Startup",Config,s=>Logger.LogInfo(s),trackPlugins);
                bool firstPieces=batch && Config.Bind("Startup","FirstArchitectPieces",true,
                    "Allow later piece settings to group after OdinArchitect creates its own verified file on first launch.").Value;
                selectedFiles=Config.Bind("Startup","Files",
                    string.Join(",",new List<string>(System.Linq.Enumerable.Distinct(Array.ConvertAll(BindingTarget.Known,t=>t.FileName)))),
                    "Supported config filenames. Unknown versions use normal saves. FirstArchitectPieces requires its filename here. Restart after changes.");
                startupFiles=selectedFiles.Value;
                foreach(string name in startupFiles.Split(','))
                {
                    string file=name.Trim();
                    if(!BindingTarget.IsKnown(file)) continue;
                    string path=Path.GetFullPath(Path.Combine(Paths.ConfigPath,file));
                    if(File.Exists(path) && new FileInfo(path).Length>0) allowed.Add(path);
                    else if(Recovery.Enabled && file==RaftFamily.Key+".cfg" && FirstPieces.Missing(path))missingRaft=path;
                    else if(firstPieces && file==FirstPieces.FileName && FirstPieces.Missing(path))missingArchitect=path;
                }
                batch &= allowed.Count>0 || missingArchitect!=null || missingRaft!=null;
                groupRaft=batch && Config.Bind("Startup","GroupRaftHelper",true,
                    "Group automatic writes from the verified RAFT configuration helper until setup returns.").Value;
                registrationEnabled=groupRaft && Config.Bind("Startup","GroupRaftRegistration",true,
                    "Group only automatic configuration writes during the supported RAFT menu registration.").Value;
                itemSettingsEnabled=batch && Config.Bind("Startup","GroupItemSettings",true,
                    "Group automatic ItemStacks binding writes during menu setup and the next verified item registration.").Value;
                if(batch)
                {
                    defaultOption=Config.Bind("Startup","GroupInitialDefaults",true,
                        "For verified mods, group automatic writes of settings still being constructed into an already pending startup save.");
                    groupDefaults=defaultOption.Value;
                    if(Recovery.Enabled && Config.TryGetEntry("Adaptive","Enabled",out adaptiveOption))
                        layoutOption=Config.Bind("Startup","GroupSharedLayouts",true,
                            "Group repeated automatic writes inside reviewed weather, terrain and Therzie settings blocks. Requires Adaptive, BatchBindings and GroupInitialDefaults.");
                }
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
                    independentSequence=batch;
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
                if(trackPlugins)changes=new UpdateIndex(Paths.PluginPath);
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
                Recovery.EndReview();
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
        internal static ConfigBatch BeginRaft(ConfigFile file,RaftFamily family,Func<bool> recheck)
        {
            var c=current;
            if(ReferenceEquals(c,null) || !c.active || c.owner!=Thread.CurrentThread ||
               !c.groupRaft || c.flushing || c.raftFile!=null || c.observing!=null || file==null ||
               c.target?.FileName!=RaftFamily.Key+".cfg" || !file.SaveOnConfigSet ||
               (c.pending!=null && !ReferenceEquals(c.pending,file)) || !c.Uncontested(c.saveChecks) ||
               !RaftEvidence.BindOwners(StartupHelpers.Unmodified))return null;
            bool existing=c.allowed.Contains(file.ConfigFilePath);
            var watch=RaftEvidence.Window.Open(c.Config,file,Recovery.Enabled);
            if(watch==null)return null;
            if(Recovery.Enabled)
            {
                if(!string.Equals(file.ConfigFilePath,Path.Combine(Paths.ConfigPath,RaftFamily.Key+".cfg"),StringComparison.OrdinalIgnoreCase))return null;
                c.raftRelease=family.Release;
                c.raftStamp=Recovery.Fingerprint(RaftKey,"bind-owner-2",family.Release,family.Shared.ToString("N"),family.Vehicles.ToString("N"),
                    c.groupDefaults.ToString(),c.defaultHook.ToString(),c.rewriter.ToString());
                if(!existing)
                {
                    if(c.missingRaft==null || c.recheckRaft!=null)return null;
                    // The setup detour itself is deliberately released before
                    // the menu. Its plugin and detector must still be present,
                    // enabled and configured to install it next launch.
                    if(!Chainloader.PluginInfos.TryGetValue(Plugin.Id,out var startup) ||
                       !(startup.Instance is Plugin host) || !Chainloader.PluginInfos.TryGetValue(Plugin.Detector,out var source) ||
                       source.Instance==null)return null;
                    var detector=source.Instance;
                    var gate=RaftEvidence.OwnerGate(host.Config,c.Config.ConfigFilePath,()=>host!=null && host.isActiveAndEnabled &&
                        detector!=null && detector.isActiveAndEnabled && !Removing && Compatible &&
                        Chainloader.PluginInfos.TryGetValue(Plugin.Id,out var h) && ReferenceEquals(host,h.Instance) &&
                        Chainloader.PluginInfos.TryGetValue(Plugin.Detector,out var d) && ReferenceEquals(detector,d.Instance));
                    if(gate==null)return null;
                    // Observe only. The plugin must create and save its own file.
                    c.observing=file;c.raftWindow=watch;c.recheckRaft=()=>gate() && recheck();
                    return c;
                }
                c.retry=Recovery.WasPending(RaftKey,c.raftStamp);
                if(c.retry && !RaftEvidence.Eligible(file.ConfigFilePath,family.Release,2,true))
                {
                    Recovery.Decline(RaftKey,RaftLabel,c.raftStamp,"settings changed before retry");
                    return null;
                }
                if(!Recovery.Begin(RaftKey,RaftLabel,c.raftStamp))return null;
                c.attempted=true;
            }
            if(!existing)return null;
            c.raftFile=file;
            c.raftWindow=watch;
            c.raftWrites=c.writes;
            c.raftDeferred=c.deferred;
            c.raftDefaults=c.joined;
            return c;
        }

        internal void EndRaft(bool returned)
        {
            if(observing!=null)
            {
                if(!returned || !active || !groupRaft || saveConflict || !raftWindow.Confirmed())
                    recheckRaft=null;
                observing=null;
                if(recheckRaft==null)raftWindow=null;
                return;
            }
            var file=raftFile;
            raftFile=null;
            if(file==null)return;
            try { if(ReferenceEquals(pending,file))Flush(); }
            finally
            {
                int grouped=deferred-raftDeferred;
                int avoided=RaftEvidence.Avoided(grouped,writes-raftWrites);
                bool valid=raftWindow!=null && raftWindow.Allowed();
                raftWindow=null;
                if(attempted)
                {
                    bool ok=returned && active && valid && !saveConflict && pending==null && (!retry || avoided>0);
                    Recovery.Finish(RaftKey,ok);
                    if(ok)Recovery.Record(RaftKey,grouped,avoided);
                    if(retry)Logger.LogInfo("Rechecked scheduled RAFT settings, active="+ok);
                    attempted=retry=false;
                }
                Logger.LogInfo("RAFT setup grouped requests="+grouped+" automatic writes avoided="+avoided+
                    " defaults="+(joined-raftDefaults));
            }
        }

        private void CheckMissedSetup()
        {
            var verify=recheckRaft;
            var evidence=raftWindow;
            recheckRaft=null;
            raftWindow=null;
            if(verify==null || evidence==null || !Recovery.Enabled)return;
            try
            {
                bool Ready() => this!=null && isActiveAndEnabled && cleanLoader && groupRaft && !saveConflict &&
                    Chainloader.PluginInfos.TryGetValue(Id,out var owner) && ReferenceEquals(owner.Instance,this) &&
                    evidence.Confirmed() && StartupHelpers.CanGroup() && RaftEvidence.BindOwners(StartupHelpers.Unmodified) && verify() &&
                    Chainloader.PluginInfos.TryGetValue(RaftFamily.Key,out var p) && p.Instance!=null &&
                    p.Instance.isActiveAndEnabled && ReferenceEquals(p.Instance.Config,evidence.File) &&
                    RaftEvidence.Eligible(missingRaft,raftRelease,evidence.Missed,true);
                if(!Uncontested(saveChecks) || !Ready())return;
                Type VerifiedRegistration()
                {
                    if(!Chainloader.PluginInfos.TryGetValue(Plugin.Detector,out var detector) || detector.Instance==null)return null;
                    var module=detector.Instance.GetType().Module;
                    var family=RaftFamily.For(module.ModuleVersionId);
                    if(family==null || family.Release!=raftRelease ||
                        !family.RegistrationUnmodified(module,StartupHelpers.Unmodified) ||
                        !StartupHelpers.Unmodified(typeof(ConfigFile).GetProperty("Keys").GetGetMethod()) ||
                        !StartupHelpers.Unmodified(typeof(ConfigFile).GetProperty("Item",new[]{typeof(ConfigDefinition)}).GetGetMethod()) ||
                        !StartupHelpers.Unmodified(typeof(ConfigEntry<bool>).GetProperty("Value").GetGetMethod()) ||
                        !StartupHelpers.Unmodified(typeof(ConfigEntry<string>).GetProperty("Value").GetGetMethod()))return null;
                    return module.GetType("ValheimVehicles.Prefabs.PrefabRegistryController",false);
                }
                var unchanged=RaftEvidence.ForRegistration(evidence.File,Config.ConfigFilePath,VerifiedRegistration);
                if(unchanged==null)return;
                Recovery.Late(RaftKey,RaftLabel,raftStamp,()=>{
                    // This runs after Cleanup. Our own startup hooks must
                    // be gone and no competing writer may have taken over.
                    foreach(var method in saveChecks)if(!StartupHelpers.Unmodified(method))return false;
                    return unchanged() && Ready();
                });
            }
            catch(Exception){Logger.LogInfo("No confirmed RAFT restart benefit.");}
        }

        private bool JoinDefault(ConfigFile file,ConfigEntryBase entry)
        {
            if(!active || flushing || Thread.CurrentThread!=owner)return false;
            if(layout!=null && layout.Open)return CheckWrite(file) && layout.Join(file,entry);
            if(target==null || !ConstructorSaves.IsNewBinding(file,entry,pending))return false;
            if(ReferenceEquals(file,raftFile) && (raftWindow==null || !raftWindow.Allowed()))return false;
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
            if(ReferenceEquals(c,null) || !c.active || c.flushing || Thread.CurrentThread!=c.owner) return true;
            if(c.saveConflict)return c.layout==null || c.layout.BeforeSave(__instance,false);
            if(c.loading==SuiteEntry.Earlier)MemoryRequest.OnConfiguration(c.hook);
            if(!c.sequenceTried && c.bundles!=null && c.loading==ItemPipeline.Window)
            {
                c.sequenceTried=true;
                ItemPipeline.TryBegin(c.hook,c.Logger);
            }
            if(c.layout!=null && c.layout.Open)return c.layout.BeforeSave(__instance,c.CheckWrite(__instance));
            try
            {
                if(!c.CheckWrite(__instance))return true;
                if(ReferenceEquals(c.observing,__instance))
                {
                    if(c.raftWindow!=null && c.raftWindow.Missed<2 && c.target!=null)
                        c.raftWindow.Observe(BindingCaller(c.target,__instance.ConfigFilePath,true,finalOnly:true));
                    return true;
                }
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
                bool eligible=__instance.SaveOnConfigSet &&
                    (!ReferenceEquals(__instance,c.raftFile) || (c.raftWindow!=null && c.raftWindow.Allowed())) &&
                    (c.target.Fresh==null || (string.Equals(__instance.ConfigFilePath,c.missingArchitect,StringComparison.OrdinalIgnoreCase) &&
                    c.target.Fresh.Observe(__instance,__instance.ConfigFilePath))) &&
                    BindingCaller(c.target,__instance.ConfigFilePath,ReferenceEquals(__instance,c.raftFile));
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
        internal static bool BindingCaller(BindingTarget target, string path, bool inRaft,MethodBase only=null,bool finalOnly=false,bool checkClosed=false)
        {
            bool binding=false;
            // On this Mono build StackTrace constructs StackFrame objects up to
            // the top of the thread. Stop at the first caller outside the loader.
            for(int i=1;i<=16;i++)
            {
                var method=new StackFrame(i,false).GetMethod();
                if(method==null)return false;
                if(method.DeclaringType==typeof(ConfigBatch) || method.DeclaringType==typeof(LayoutScope) || method.DeclaringType==typeof(RegistrationWrites) ||
                    method.DeclaringType==typeof(MenuComments))continue;
                if(method.DeclaringType==typeof(ConfigFile) && method.Name=="Bind"){binding=true;continue;}
                if(binding && only is MethodInfo generic && generic.IsGenericMethodDefinition)
                    return method is MethodInfo m && m.IsGenericMethod && Equals(m.GetGenericMethodDefinition(),generic) &&
                        (!checkClosed || StartupHelpers.Unmodified(m));
                if(binding)return only!=null ? Equals(method,only) : target.MatchesCaller(path,Paths.ConfigPath,method,inRaft,
                    target.NeedsParent ? new StackFrame(i+1,false).GetMethod() : null);
                // Never cross a settings notification to reach the ItemStacks
                // constructor. The generated Save wrapper still has to reach
                // the existing Save-frame check below on the installed Mono.
                if(!finalOnly && !(only is ConstructorInfo) && method.DeclaringType!=null &&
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
            c.layout?.Reload(__instance);
            if(c.layoutOption!=null && string.Equals(Path.GetFileName(__instance.ConfigFilePath),"Therzie.Warfare.cfg",StringComparison.OrdinalIgnoreCase))
            {
                var frames=new StackTrace(1,false).GetFrames();
                if(frames!=null && Array.Exists(frames,f=>f.GetMethod()?.DeclaringType==typeof(ConfigFile) &&
                    f.GetMethod().IsConstructor))++c.warfareInitial;
                else ++c.warfareReloads;
            }
            if(c.raftWindow!=null && ReferenceEquals(c.raftWindow.File,__instance))c.raftWindow.Stop();
            if(c.target?.Fresh!=null && string.Equals(__instance.ConfigFilePath,c.missingArchitect,StringComparison.OrdinalIgnoreCase))
                c.target.Fresh.Stop();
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
        private bool LayoutEnabled() =>
            active && batch && groupDefaults && defaultHook && !saveConflict && pending==null && target==null &&
            layoutOption!=null && layoutOption.Value && adaptiveOption.Value && batchOption.Value && defaultOption.Value &&
            selectedFiles.Value==startupFiles;
        private void EndLayout()
        {
            var old=layout;
            layout=null;
            old?.Release();
        }
        public void LogEvent(object sender,LogEventArgs args)
        {
            if(!active || flushing || owner!=Thread.CurrentThread)return;
            if(layout!=null && (args.Level&(LogLevel.Error|LogLevel.Fatal))!=0)layout.OnFailure();
            if(args.Source.SourceName!="BepInEx" || !(args.Data is string message))return;
            if(message.StartsWith("Loading [",StringComparison.Ordinal))
            {
                EndLayout();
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
                if(target?.Loading==FirstPieces.Load && missingArchitect!=null)
                {
                    if(FirstPieces.Missing(missingArchitect))
                    {
                        allowed.Add(missingArchitect);
                        target=new BindingTarget(target,new FirstPieces());
                    }
                    else target=null;
                }
                if(target!=null && !TherzieBindings.Begin(target.Loading,Paths.ConfigPath))
                {
                    Logger.LogInfo("Unverified settings header or migration. Standard writes retained for "+target.FileName);
                    target=null;
                }
                if(LayoutEnabled())
                {
                    var plan=LayoutPlan.Select(message);
                    if(plan!=null && (!plan.Therzie || allowed.Contains(Path.Combine(Paths.ConfigPath,plan.Id+".cfg"))))
                        layout=LayoutScope.Arm(plan,hook,Logger,LayoutEnabled);
                }
                if(target==null && layout==null && batch && BindingTarget.KnownOtherVersion(message))
                    Logger.LogInfo("Version-specific config grouping skipped for "+message.Substring(8)+". Standard writes retained.");
                if(batch && target?.FileName==BindingScope.Fuel+".cfg")
                    scope=new BindingScope(Id,EndFuelSetup);
                loading=message.Substring(8);
                StreamSuite.Enter(loading);
                if(independentSequence && saveConflict && !batch && bundles!=null &&
                   (loading==SuiteEntry.Earlier || (!sequenceTried && loading==ItemPipeline.Window)))
                    itemTrigger=ItemTrigger.Arm(hook,Logger,loading,StartIndependentSequence);
                translations?.DuringChain();
                initialHits=descriptions?.Hits ?? 0;
                initialBinds=deferred;
                initialJoined=joined;
            }
            else if(message.StartsWith("Chainloader startup complete",StringComparison.Ordinal))
            {
                EndLayout();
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
                cleanLoader=clean;
                bundles?.Report(Logger,clean);
                if(changes!=null && clean)
                    Logger.LogInfo(changes.Snapshot(Path.Combine(Paths.BepInExRootPath,"cache")));
                Logger.LogInfo("Startup plugin names read="+(namesReader?.Reads ?? 0));
                if(layoutOption!=null)Logger.LogInfo("Warfare config reads at construction="+warfareInitial+
                    " laterReloads="+warfareReloads+" during plugin loading.");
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
        private void StartIndependentSequence(string window)
        {
            if(!ReferenceEquals(current,this) || !active || flushing || owner!=Thread.CurrentThread ||
               loading!=window || bundles==null || !saveConflict || batch)return;
            if(window==SuiteEntry.Earlier)
            {
                MemoryRequest.OnConfiguration(hook);
                return;
            }
            if(window!=ItemPipeline.Window || sequenceTried)return;
            sequenceTried=true;
            ItemPipeline.TryBegin(hook,Logger);
        }
        private void CloseItemTrigger()
        {
            itemTrigger?.Release();
            itemTrigger=null;
        }
        private void ReportCoverage()
        {
            CloseItemTrigger();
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
            CloseItemTrigger();
            StreamSuite.End();
            ItemPipeline.End(Logger);
            BundleReads.Active=null;
        }
        public void Dispose(){EndLayout();FinishReads();emission?.Stop();active=false;scope?.Release();scope=null;languageJson?.Release();ConstructorSaves.CanJoin=null;Flush();}
        private void Cleanup()
        {
            EndLayout();
            CloseItemTrigger();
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
                CheckMissedSetup();
                BeginMenu();
                if(translations==null)return;
                try
                {
                    if(TranslationRows.Active==translations || translations.Install())
                        scheduled=StartCoroutine(ObserveMenu(translations.UntilMenu()))!=null;
                }
                catch(Exception e){Logger.LogDebug("Translation startup skipped. "+e.GetBaseException().Message);}
                if(!scheduled)Logger.LogInfo("Standard translation parsing retained.");
            }
            finally
            {
                // Release the read-only revision even if the menu coroutine
                // never starts, is cancelled or the loader was incomplete.
                Recovery.EndReview();
                MenuNotifications.DropUnused();
                if(!scheduled){EndTranslations();if(Compatible && cleanLoader)Recovery.Seal();}
            }
        }
        private System.Collections.IEnumerator ObserveMenu(System.Collections.IEnumerator rows)
        {
            try { while(rows.MoveNext())yield return rows.Current; }
            finally
            {
                (rows as IDisposable)?.Dispose();
                if(cleanLoader && isActiveAndEnabled)Recovery.Seal();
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
                    MenuNotifications.Prepare(Recovery.Enabled);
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
            Recovery.EndReview();
            try { FinishReads();StartupHelpers.Disable();metadata?.Dispose(); }
            finally { EndMenu(); }
        }
        private void OnDestroy()
        {
            try { StartupHelpers.Disable();metadata?.Dispose(); }
            finally { try { EndMenu(); } finally { try { Cleanup(); } finally { Recovery.Stop(); } } }
        }
    }

    internal static class RaftEvidence
    {
        // Reviewed loader metadata. A competing writer may no longer finish
        // a registration with exactly one automatic save. Check only when
        // opening the window or reviewing a possible restart.
        internal static bool BindOwners(Func<MethodBase,bool> free)
        {
            try
            {
                var module=typeof(ConfigFile).Module;
                if(module.ModuleVersionId!=new Guid("fca32019-e8e4-4f4f-9f48-9fcb90a6b753"))return false;
                for(int row=543;row<=545;++row)
                {
                    var bind=module.ResolveMethod(0x06000000+row);
                    if(bind.DeclaringType!=typeof(ConfigFile) || bind.Name!="Bind" ||
                        !bind.IsGenericMethodDefinition || !free(bind))return false;
                }
                return free(typeof(ConfigFile).GetProperty("Count").GetGetMethod()) &&
                    free(typeof(ConfigFile).GetProperty("SaveOnConfigSet").GetGetMethod());
            }
            catch(Exception){return false;}
        }
        // Keep the actual entries so rechecking an opt-out does not enumerate
        // the configuration, split strings, hash code or access disk per bind.
        internal sealed class Window
        {
            private ConfigEntry<bool> batch,group,adapt;
            private ConfigEntry<string> files;
            private string selected;
            private int lastCount;
            private bool stopped;
            internal ConfigFile File {get;private set;}
            internal int Missed {get;private set;}
            internal static Window Open(ConfigFile options,ConfigFile file,bool adaptive)
            {
                var window=new Window{File=file,lastCount=file.Count};
                if(!options.TryGetEntry("Startup","BatchBindings",out window.batch) ||
                    !options.TryGetEntry("Startup","GroupRaftHelper",out window.group) ||
                    !options.TryGetEntry("Startup","Files",out window.files) ||
                    (adaptive && !options.TryGetEntry("Adaptive","Enabled",out window.adapt)))return null;
                window.selected=window.files.Value;
                if(window.selected==null || !Array.Exists(window.selected.Split(','),name=>
                    name.Trim().Equals(RaftFamily.Key+".cfg",StringComparison.OrdinalIgnoreCase)))return null;
                return window.Allowed()?window:null;
            }
            internal void Stop(){stopped=true;}
            internal bool Allowed()
            {
                try
                {
                    if(!stopped && batch.Value && group.Value && (adapt==null || adapt.Value) &&
                        File.SaveOnConfigSet && files.Value==selected)return true;
                }
                catch(Exception){ }
                stopped=true;
                return false;
            }
            internal void Observe(bool finalBind)
            {
                if(!Allowed() || !finalBind || Missed>=2)return;
                int count=File.Count;
                if(count<=lastCount)return;
                lastCount=count;
                ++Missed;
            }
            internal bool Confirmed()
            {
                try
                {
                    var config=batch.ConfigFile;
                    return Missed>=2 && Allowed() && File.Count>=lastCount &&
                        ReferenceEquals(config[batch.Definition],batch) &&
                        ReferenceEquals(config[group.Definition],group) &&
                        ReferenceEquals(config[files.Definition],files) &&
                        (adapt==null || ReferenceEquals(config[adapt.Definition],adapt));
                }
                catch(Exception){return false;}
            }
        }
        internal static int Avoided(int requests,int flushes) =>
            requests>0 && flushes>=0 && flushes<requests ? requests-flushes : 0;

        // The RAFT startup switch belongs to the second Oathforge plugin.
        // Reading the live value alone misses edits made without a Reload.
        internal static Func<bool> OwnerGate(ConfigFile options,string groupingPath,Func<bool> present)
        {
            try
            {
                if(!present() || !options.TryGetEntry<bool>("Startup","RaftConfig",out var enabled) ||
                    !enabled.Value)return null;
                string path=options.ConfigFilePath;
                var same=AtNotice(path,groupingPath);
                if(same==null)return null;
                bool startup=false,found=false;
                using(var reader=new StreamReader(path))
                {
                    if(reader.BaseStream.Length>4194304)return null;
                    string line;
                    while((line=reader.ReadLine())!=null)
                    {
                        line=line.Trim();
                        if(line.Length==0 || line[0]=='#')continue;
                        if(line[0]=='['){startup=line=="[Startup]";continue;}
                        int at=line.IndexOf('=');
                        if(!startup || at<1 || line.Substring(0,at).Trim()!="RaftConfig")continue;
                        if(found || !bool.TryParse(line.Substring(at+1).Trim(),out var value) || !value)return null;
                        found=true;
                    }
                }
                if(!found || !same())return null;
                bool retired=false;
                return ()=>{
                    if(retired)return false;
                    try
                    {
                        if(present() && enabled.Value && options.TryGetEntry<bool>("Startup","RaftConfig",out var current) &&
                            ReferenceEquals(current,enabled) && same())return true;
                    }
                    catch(Exception){ }
                    retired=true;
                    return false;
                };
            }
            catch(Exception){return null;}
        }

        // A newly created RAFT config can grow a second time in menu registration.
        // Only accept a strict extension of the original bound settings. Nothing
        // here calls a serializer, writes a setting or replays registration.
        internal static Func<bool> ForRegistration(ConfigFile file,string optionsPath,Func<Type> reviewed)
        {
            string path=file.ConfigFilePath;
            var check=AtNotice(path,optionsPath);
            if(check==null)return null;
            string options=Stamp(optionsPath);
            var registry=reviewed?.Invoke();
            var initial=registry!=null?Bindings(file,null,null):null;
            bool stopped=options==null || !check(),extended=false;
            return ()=>{
                if(stopped)return false;
                try
                {
                    if(check())
                    {
                        if(!extended || (reviewed()==registry && Bindings(file,initial,registry)!=null))return true;
                        stopped=true;
                        return false;
                    }
                    stopped=true;
                    if(extended || initial==null || file.Count<=initial.Count || options!=Stamp(optionsPath) ||
                       reviewed==null || reviewed()!=registry)return false;
                    var stable=AtNotice(path,optionsPath);
                    if(stable==null)return false;
                    var current=Bindings(file,initial,registry);
                    if(current==null || current.Count<=initial.Count)return false;
                    foreach(var prior in initial)
                        if(!current.TryGetValue(prior.Key,out var digest) || prior.Value!=digest)return false;
                    if(!stable() || options!=Stamp(optionsPath))return false;
                    check=stable;extended=true;stopped=false;
                    return true;
                }
                catch(Exception){stopped=true;return false;}
            };
        }
        // The verified registry stores the ConfigEntry references it actually
        // bound. Check them after the menu pass, without invoking registration,
        // a third-party converter, a custom collection, or an entry serializer.
        private static Dictionary<string,ConfigEntryBase> RegistrationEntries(Type type,ConfigFile file)
        {
            const BindingFlags fields=BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.DeclaredOnly;
            const BindingFlags members=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.DeclaredOnly;
            object Read(string name)=>type.GetField(name,fields)?.GetValue(null);
            if(!ReferenceEquals(Read("_config"),file) || !Equals(Read("_finalized"),true))return null;
            var result=new Dictionary<string,ConfigEntryBase>(StringComparer.Ordinal);
            void Exclusion(string name,string key)
            {
                if(Read(name) is ConfigEntry<string> item && item.GetType()==typeof(ConfigEntry<string>) &&
                   item.Value==string.Empty)result.Add("PrefabRegistry\0"+key,item);
            }
            Exclusion("_excludedPrefabNamesCsv","ExcludedPrefabs");
            Exclusion("_excludedPrefabRegexCsv","ExcludedPrefabRegex");
            bool Collect(string field,string section)
            {
                if(!(Read(field) is System.Collections.IDictionary values))return false;
                var t=values.GetType();
                if(!t.IsGenericType || t.GetGenericTypeDefinition()!=typeof(Dictionary<,>) ||
                    t.GetGenericArguments()[0]!=typeof(string) || values.Count>8192)return false;
                var node=t.GetGenericArguments()[1];
                var enabled=node.GetField("EnabledConfig",members);
                var name=node.GetField("Name",members);
                if(enabled?.FieldType!=typeof(ConfigEntry<bool>) || name?.FieldType!=typeof(string))return false;
                foreach(System.Collections.DictionaryEntry pair in values)
                {
                    var value=enabled.GetValue(pair.Value);
                    if(value==null)continue;
                    if(value.GetType()!=typeof(ConfigEntry<bool>))return false;
                    var id=name.GetValue(pair.Value) as string;
                    if(string.IsNullOrEmpty(id))return false;
                    result.Add(section+"\0"+id,(ConfigEntry<bool>)value);
                }
                return true;
            }
            return Collect("_prefabEntries","Prefabs") && Collect("_pieceEntries","Pieces")?result:null;
        }
        private static Dictionary<string,string> Bindings(ConfigFile file,Dictionary<string,string> prior,Type registry)
        {
            try
            {
                if(file.Count<2 || file.Count>8192)return null;
                var additions=prior!=null?RegistrationEntries(registry,file):null;
                if(prior!=null && additions==null)return null;
                var expected=new Dictionary<string,ConfigDefinition>(StringComparer.Ordinal);
                foreach(var key in file.Keys)
                    expected.Add(key.Section+"\0"+key.Key,key);
                var result=new Dictionary<string,string>(StringComparer.Ordinal);
                using(var sha=System.Security.Cryptography.SHA256.Create())
                using(var reader=new StreamReader(file.ConfigFilePath))
                {
                    if(reader.BaseStream.Length>4194304)return null;
                    string section=null,line;
                    while((line=reader.ReadLine())!=null)
                    {
                        var clean=line.Trim();
                        if(clean.Length==0 || clean[0]=='#')continue;
                        if(clean.Length>=2 && clean[0]=='[' && clean[clean.Length-1]==']')
                        {section=clean.Substring(1,clean.Length-2);continue;}
                        int eq=clean.IndexOf('=');
                        if(section==null || eq<1)return null;
                        string id=section+"\0"+clean.Substring(0,eq).Trim();
                        if(!expected.TryGetValue(id,out var definition))return null;
                        expected.Remove(id);
                        if(prior!=null && !prior.ContainsKey(id))
                        {
                            if(!additions.TryGetValue(id,out var entry) || !ReferenceEquals(file[definition],entry) ||
                                !ReferenceEquals(entry.ConfigFile,file))return null;
                            string value=entry is ConfigEntry<bool> toggle?(toggle.Value?"true":"false"):string.Empty;
                            if(line!=definition.Key+" = "+value)return null;
                        }
                        result.Add(id,RecoveryBook.Token(line,sha));
                    }
                    return expected.Count==0 && result.Count==file.Count?result:null;
                }
            }
            catch(Exception){return null;}
        }

        // A same-size edit can retain both original header lines. Compare
        // bounded, memory-only hashes at the two decision points, never on
        // each frame or bind. No values or setting hashes enter the ledger.
        internal static Func<bool> AtNotice(string raftPath,string optionsPath)
        {
            string raft=Stamp(raftPath),options=Stamp(optionsPath);
            if(raft==null || options==null)return null;
            return ()=>raft==Stamp(raftPath) && options==Stamp(optionsPath);
        }
        private static string Stamp(string path)
        {
            try
            {
                if((File.GetAttributes(path)&(FileAttributes.Directory|FileAttributes.ReparsePoint))!=0)return null;
                using(var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read))
                using(var hash=System.Security.Cryptography.SHA256.Create())
                    return input.Length>0 && input.Length<=4194304 ? Convert.ToBase64String(hash.ComputeHash(input)) : null;
            }
            catch(Exception){return null;}
        }
        internal static bool Eligible(string path,string release,int missed,bool verified)
        {
            if(!verified || missed<2 || string.IsNullOrEmpty(path) ||
                (release!="6.0.4" && release!="5.1.4"))return false;
            try
            {
                if(Path.GetFileName(path)!=RaftFamily.Key+".cfg" ||
                   (File.GetAttributes(path)&(FileAttributes.Directory|FileAttributes.ReparsePoint))!=0)return false;
                using(var input=new StreamReader(path))
                {
                    if(input.BaseStream.Length>4194304)return false;
                    if(input.ReadLine()!="## Settings file was created by plugin ValheimRAFT v"+release ||
                        input.ReadLine()!="## Plugin GUID: "+RaftFamily.Key)return false;
                    // A truncated or replaced file can retain a valid header.
                    // Require two distinct serialized settings, not comments,
                    // duplicate lines or an empty section.
                    string section=null,firstSection=null,firstKey=null,line;
                    while((line=input.ReadLine())!=null)
                    {
                        line=line.Trim();
                        if(line.Length==0 || line[0]=='#')continue;
                        if(line.Length>2 && line[0]=='[' && line[line.Length-1]==']'){section=line;continue;}
                        int at=line.IndexOf('=');
                        if(section==null || at<1)continue;
                        string key=line.Substring(0,at).Trim();
                        if(key.Length==0)continue;
                        if(firstKey==null){firstSection=section;firstKey=key;}
                        else if(key!=firstKey || section!=firstSection)return true;
                    }
                    return false;
                }
            }
            catch(Exception){return false;}
        }
    }
}
