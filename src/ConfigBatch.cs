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
        private Assembly firstLoaded;
        private long checkTicks;
        private ConfigFile pending;
        private ConfigFile raftFile;
        private bool groupRaft;
        private int raftDeferred, raftDefaults;
        private BundleReads bundles;
        private bool sequenceTried;
        private UpdateIndex changes;
        private MethodBase[] saveChecks,commentChecks;
        private bool saveConflict, commentConflict;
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
        private bool observing;
        private PatchIntervals intervals;
        private long compatibilityTicks;
        private int compatibilityCalls;
        private long firstAssembly,firstConfig;
        private long configStart,configEnd,saveTicks,firstSaveTicks;
        private int saveCount;
        private int newTargets, assemblyLoads, collections;
        private long startTicks, firstTarget, lastTarget, initialMemory, lastConfig, firstMemoryBundle;
        private bool reportedFallback;
        private readonly HashSet<string> allowed=new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private void Awake()
        {
            var began=Stopwatch.GetTimestamp();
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
                string ltp=Path.Combine(Paths.ConfigPath,"sighsorry.LoadTimeProfiler.cfg");
                if(File.Exists(ltp) && !System.Text.RegularExpressions.Regex.IsMatch(File.ReadAllText(ltp),
                    @"(?im)^\s*ConfigWriteCoalescingEnabled\s*=\s*false\s*$"))
                    throw new NotSupportedException("LoadTimeProfiler coalescing not explicitly disabled.");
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
                    "Group automatic writes from the verified ItemStacks setup before the menu.").Value;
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
                foreach(var method in new[]{save,reload})
                {
                    var prior=Harmony.GetPatchInfo(method);
                    if(prior!=null && prior.Owners.Count!=0)
                        throw new NotSupportedException("Another mod intercepts config "+method.Name+".");
                }
                owner=Thread.CurrentThread;
                current=this;
                hook=new Harmony(Id);
                if(batch) hook.Patch(reload,prefix:new HarmonyMethod(typeof(ConfigBatch),nameof(BeforeReload)));
                hook.Patch(save,
                    prefix:batch ? new HarmonyMethod(typeof(ConfigBatch),nameof(BeforeSave)) : null,
                    transpiler:reuse ? new HarmonyMethod(typeof(Descriptions),nameof(Descriptions.Rewrite)) : null);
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
                // Private tester only. Measure existing Harmony work, including
                // the time spent checking plugin compatibility before assembly load.
                string trial=Environment.GetEnvironmentVariable("OATHFORGE_TRIAL");
                if(!string.IsNullOrEmpty(trial) && Path.Combine(trial,"BepInEx")==Paths.BepInExRootPath &&
                   typeof(Harmony).Module.ModuleVersionId==new Guid("474744d6-5d8e-460f-a08c-d5fd82b5d65f"))
                {
                    observing=true;
                    Logger.LogInfo("Trial early marker setupMs="+((Stopwatch.GetTimestamp()-began)*1000/Stopwatch.Frequency)+
                        " nowUtc="+DateTime.UtcNow.ToString("o"));
                    try {intervals=PatchIntervals.Listen();}
                    catch(Exception){intervals=null;}
                    ObserveCompatibility();
                    ObserveSettings(save);
                    HarmonyLib.Public.Patching.PatchManager.ResolvePatcher+=CountTarget;
                    AppDomain.CurrentDomain.AssemblyLoad+=CountAssembly;
                }
                active=true;
                Compatible=true;
                Logger.LogInfo("Binding pass enabled="+batch+", shared comment reuse="+(descriptions!=null)+".");
                if (Config.Bind("Startup","ReuseTranslationRows",true,
                    "Reuse identical language table parsing until the menu loads. Every translation registration still runs.").Value &&
                    (!File.Exists(ltp) || System.Text.RegularExpressions.Regex.IsMatch(File.ReadAllText(ltp),
                        @"(?im)^\s*LocalizationCacheEnabled\s*=\s*false\s*$")))
                {
                    translations = new TranslationRows(Logger,Config.Bind("Startup","SharedLocalization",true,
                        "Reuse supported directory searches. Embedded plugin dictionaries remain on their original path.").Value);
                    translations.Install();
                    if(batch && Config.Bind("Startup","ReadTranslationJson",true,
                        "Use a strict string-only reader for supported embedded translation tables during startup.").Value)
                        languageJson=new TranslationJson(Logger);
                }
            }
            catch(Exception e){Compatible=false;metadata?.Dispose();itemSettingsEnabled=registrationEnabled=false;Logger.LogWarning("Binding pass skipped: "+e.GetBaseException().Message);Cleanup();}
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
            long started=observing?Stopwatch.GetTimestamp():0;
            bool known=ConstructorSaves.FromOwner(target,file.ConfigFilePath,Paths.ConfigPath,ReferenceEquals(file,raftFile));
            if(observing)checkTicks+=Stopwatch.GetTimestamp()-started;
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
            ++joined;
            return true;
        }

        // Only saves internal to Bind<T> are eligible. Keep explicit saves, later setting changes,
        // worker threads and calls whose origin cannot be established on the original path.
        private static bool BeforeSave(ConfigFile __instance)
        {
            var c=current;
            if(ReferenceEquals(c,null) || !c.active || c.flushing || Thread.CurrentThread!=c.owner) return true;
            if(c.loading==SuiteEntry.Earlier)MemoryRequest.OnConfiguration(c.hook);
            if(!c.sequenceTried && c.bundles!=null && c.loading==ItemPipeline.Window)
            {
                c.sequenceTried=true;
                ItemPipeline.TryBegin(c.hook,c.Logger);
            }
            if(c.observing)
            {
                c.lastConfig=Stopwatch.GetTimestamp();
                if(c.firstConfig==0)c.firstConfig=c.lastConfig;
            }
            try
            {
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
                long started=c.observing?Stopwatch.GetTimestamp():0;
                bool eligible=__instance.SaveOnConfigSet && BindingCaller(c.target,__instance.ConfigFilePath,ReferenceEquals(__instance,c.raftFile));
                if(c.observing)c.checkTicks+=Stopwatch.GetTimestamp()-started;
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
                // Creating a default and reading the existing value can also cause
                // a save. Continue ONLY through BepInEx configuration internals.
                // A mod callback or a different assembly ends the search.
                if(method.DeclaringType!=null && method.Module==typeof(ConfigFile).Module &&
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
        internal static bool Uncontested(MethodBase[] methods)
        {
            try
            {
                foreach(var method in methods)
                {
                    if(method==null)return false;
                    var info=Harmony.GetPatchInfo(method);
                    if(info!=null)foreach(var ownerId in info.Owners)if(ownerId!=Id)return false;
                }
                return true;
            }
            catch(Exception){return false;}
        }
        // A plugin may patch the loader after our Awake. Check again at
        // plugin boundaries, outside the hot path of individual settings.
        private void RecheckHooks()
        {
            if(!saveConflict && !Uncontested(saveChecks))
            {
                saveConflict=true;
                batch=groupRaft=itemSettingsEnabled=registrationEnabled=false;
                ConstructorSaves.CanJoin=null;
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
                emission?.Recheck(); StartupHelpers.CheckEmitter();
                scope?.Release();
                scope=null;
                Flush();
                ReportCoverage();
                detected++;
                if(observing)
                {
                    newTargets=assemblyLoads=0;
                    intervals?.Reset();
                    firstConfig=firstAssembly=0;
                    configStart=configEnd=saveTicks=firstSaveTicks=0;
                    saveCount=0;
                    firstLoaded=null;
                    checkTicks=0;
                    compatibilityTicks=0;
                    compatibilityCalls=0;
                    firstTarget=lastTarget=0;
                    lastConfig=firstMemoryBundle=0;
                    startTicks=Stopwatch.GetTimestamp();
                    initialMemory=GC.GetTotalMemory(false);
                    collections=GC.CollectionCount(0);
                }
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
                if(observing && intervals!=null)
                {
                    try { Logger.LogInfo("Trial patch costs "+intervals.Summary()); }
                    catch(Exception) { Logger.LogDebug("Trial details unavailable."); }
                }
                StopObserving();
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
        internal static void NoteMemoryBundle()
        {
            var c=current;
            if(!ReferenceEquals(c,null) && c.observing && c.owner==Thread.CurrentThread && c.firstMemoryBundle==0)
                c.firstMemoryBundle=Stopwatch.GetTimestamp();
        }
        private void ObserveCompatibility()
        {
            try
            {
                foreach(var assembly in AppDomain.CurrentDomain.GetAssemblies())
                {
                    if(assembly.IsDynamic || assembly.GetName().Name!="HarmonyXInterop" ||
                       assembly.ManifestModule.ModuleVersionId!=new Guid("81f08ef1-cea9-4311-8daa-f2303fc9e291"))continue;
                    var type=assembly.GetType("HarmonyXInterop.HarmonyInterop",true);
                    var method=type.GetMethod("TryShim",BindingFlags.Public|BindingFlags.Static);
                    if(method==null || method.ReturnType!=typeof(byte[]) || method.GetParameters().Length!=4 ||
                        Harmony.GetPatchInfo(method)?.Owners.Count>0)return;
                    hook.Patch(method,prefix:new HarmonyMethod(typeof(ConfigBatch),nameof(BeforeCompatibility)),
                        postfix:new HarmonyMethod(typeof(ConfigBatch),nameof(AfterCompatibility)));
                    return;
                }
            }
            catch(Exception){Logger.LogDebug("Compatibility timing unavailable.");}
        }
        private void ObserveSettings(MethodInfo save)
        {
            try
            {
                var ctor=typeof(ConfigFile).GetConstructor(new[]{typeof(string),typeof(bool),typeof(BepInPlugin)});
                if(ctor!=null && !(Harmony.GetPatchInfo(ctor)?.Owners.Count>0))
                    hook.Patch(ctor,prefix:new HarmonyMethod(typeof(ConfigBatch),nameof(StartingFile)),
                        postfix:new HarmonyMethod(typeof(ConfigBatch),nameof(FinishedFile)));
                hook.Patch(save,prefix:new HarmonyMethod(typeof(ConfigBatch),nameof(StartingSave)),
                    postfix:new HarmonyMethod(typeof(ConfigBatch),nameof(FinishedSave)));
            }
            catch(Exception){Logger.LogDebug("Trial file timing unavailable.");}
        }
        private static ConfigBatch TimerOwner()
        {
            var c=current;
            return !ReferenceEquals(c,null) && c.observing && c.owner==Thread.CurrentThread && c.loading!=null ? c : null;
        }
        private static void StartingFile(out bool __state)
        {
            var c=TimerOwner();
            __state=!ReferenceEquals(c,null) && c.configStart==0;
            if(__state)c.configStart=Stopwatch.GetTimestamp();
        }
        private static void FinishedFile(bool __state)
        {
            var c=TimerOwner();
            if(__state && !ReferenceEquals(c,null))c.configEnd=Stopwatch.GetTimestamp();
        }
        private static void StartingSave(out long __state)
        {
            var c=TimerOwner();
            __state=ReferenceEquals(c,null)?0:Stopwatch.GetTimestamp();
            if(__state!=0 && c.firstConfig==0)c.firstConfig=__state;
        }
        private static void FinishedSave(long __state)
        {
            var c=TimerOwner();
            if(__state==0 || ReferenceEquals(c,null))return;
            c.lastConfig=Stopwatch.GetTimestamp();
            long dt=c.lastConfig-__state;
            if(c.saveCount++==0)c.firstSaveTicks=dt;
            c.saveTicks+=dt;
        }
        private static void BeforeCompatibility(out long __state)
        {
            __state=Stopwatch.GetTimestamp();
        }
        private static void AfterCompatibility(long __state)
        {
            var c=current;
            if(ReferenceEquals(c,null) || !c.observing || Thread.CurrentThread!=c.owner)return;
            c.compatibilityTicks+=Stopwatch.GetTimestamp()-__state;
            ++c.compatibilityCalls;
        }
        private void CountTarget(object sender,HarmonyLib.Public.Patching.PatchManager.PatcherResolverEventArgs args)
        {
            if(Thread.CurrentThread!=owner)return;
            lastTarget=Stopwatch.GetTimestamp();
            if(newTargets++==0)firstTarget=lastTarget;
        }
        private void CountAssembly(object sender,AssemblyLoadEventArgs args)
        {
            if(Thread.CurrentThread==owner && assemblyLoads++==0)
            {
                firstAssembly=Stopwatch.GetTimestamp();
                firstLoaded=args.LoadedAssembly;
            }
        }
        private void StopObserving()
        {
            if(!observing)return;
            observing=false;
            intervals?.Dispose();
            intervals=null;
            HarmonyLib.Public.Patching.PatchManager.ResolvePatcher-=CountTarget;
            AppDomain.CurrentDomain.AssemblyLoad-=CountAssembly;
        }
        private void ReportCoverage()
        {
            if(loading==null)return;
            if(loading==ItemPipeline.Window)ItemPipeline.End(Logger);
            languageJson?.EndPlugin();
            if(observing)
            {
                long now=Stopwatch.GetTimestamp();
                long mid=newTargets>0 ? firstTarget : now;
                Logger.LogInfo("Startup window "+loading+" targets="+newTargets+
                    " assemblies="+assemblyLoads+" collections="+(GC.CollectionCount(0)-collections)+
                    " preMs="+((mid-startTicks)*1000/Stopwatch.Frequency)+
                    " spanMs="+((lastTarget-firstTarget)*1000/Stopwatch.Frequency)+
                    " endMs="+(newTargets>0 ? (now-lastTarget)*1000/Stopwatch.Frequency : 0)+
                    " startMiB="+(initialMemory/1048576)+" endMiB="+(GC.GetTotalMemory(false)/1048576)+
                    " lastConfigMs="+(lastConfig>0 ? (lastConfig-startTicks)*1000/Stopwatch.Frequency : -1)+
                    " arrayLoadMs="+(firstMemoryBundle>0 ? (firstMemoryBundle-startTicks)*1000/Stopwatch.Frequency : -1)+
                    " firstAssemblyMs="+(firstAssembly>0 ? (firstAssembly-startTicks)*1000/Stopwatch.Frequency : -1)+
                    " firstConfigMs="+(firstConfig>0 ? (firstConfig-startTicks)*1000/Stopwatch.Frequency : -1)+
                    " patchMs="+(intervals?.Milliseconds??-1)+" pairs="+(intervals?.Count??-1)+
                    " unmatched="+(intervals?.Incomplete??-1)+" callerMs="+(checkTicks*1000/Stopwatch.Frequency)+
                    " firstLoaded="+(firstLoaded?.GetName().Name??"-")+
                    " compatMs="+(compatibilityTicks*1000/Stopwatch.Frequency)+" compatCalls="+compatibilityCalls+
                    " configStartMs="+(configStart==0 ? -1 : (configStart-startTicks)*1000/Stopwatch.Frequency)+
                    " configEndMs="+(configEnd==0 ? -1 : (configEnd-startTicks)*1000/Stopwatch.Frequency)+
                    " firstSaveMs="+firstSaveTicks*1000/Stopwatch.Frequency+
                    " saveMs="+saveTicks*1000/Stopwatch.Frequency+" saves="+saveCount);
                firstLoaded=null;
            }
            bundles?.Window(Logger,loading);
            int reused=(descriptions?.Hits ?? 0)-initialHits;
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
        public void Dispose(){FinishReads();emission?.Stop();active=false;scope?.Release();scope=null;languageJson?.Release();ConstructorSaves.CanJoin=null;Flush();StopObserving();}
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
            StopObserving();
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
            if(Removing)return;
            
            Cleanup();
            
            Logger.LogInfo("Startup configuration hooks released.");
            if(metadata!=null)
            {
                try { StartCoroutine(metadata.UntilMenu()); }
                catch(Exception){ metadata.Dispose(); }
            }
            string path=Path.GetFullPath(Path.Combine(Paths.ConfigPath,"zolantris.ValheimRAFT.cfg"));
            if(registrationEnabled && allowed.Contains(path))
            {
                try
                {
                    registration=RegistrationWrites.InstallRaft(Logger,path);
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
                    if(menuComments!=null)StartCoroutine(menuComments.UntilMenu());
                }
                catch(Exception){menuComments?.Dispose();Logger.LogInfo("Keeping original setup comments.");}
            }
            if (translations != null)
            {
                if (TranslationRows.Active == translations || translations.Install())
                    StartCoroutine(translations.UntilMenu());
                else Logger.LogInfo("Standard translation parsing retained.");
            }
        }
        private void OnDisable(){FinishReads();StartupHelpers.Disable();metadata?.Dispose();menuComments?.Dispose();items?.Dispose();registration?.Dispose();translations?.Dispose();}
        private void OnDestroy(){StartupHelpers.Disable();metadata?.Dispose();menuComments?.Dispose();items?.Dispose();registration?.Dispose();translations?.Dispose();Cleanup();}
    }
}
