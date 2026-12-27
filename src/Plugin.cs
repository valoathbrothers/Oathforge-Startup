using System;
using BepInEx;
using BepInEx.Bootstrap;

[assembly: System.Reflection.AssemblyVersion(Oathforge.Plugin.Version + ".0")]
[assembly: System.Reflection.AssemblyInformationalVersion(Oathforge.Plugin.Version)]
[assembly: System.Reflection.AssemblyTitle("Oathforge Startup Public")]
[assembly: System.Reflection.AssemblyProduct("Oathforge Startup Public")]

namespace Oathforge
{
    // RAFT setup must run after its detector. The configuration pass loads earlier.
    [BepInPlugin(Id, "Oathforge Startup Public", Version)]
    [BepInDependency(Detector, BepInDependency.DependencyFlags.SoftDependency)]
    public sealed class Plugin : BaseUnityPlugin
    {
        internal const string Id = "oathforge.startup";
        internal const string Version = "2.5.0";
        internal const string Detector = "dev.zolantris.inventorypatchdetector";
        private RaftConfig raft;
        private SceneBudget budget;
        private AssetRows rows;
        private MenuAssetLookup lookup;
        private bool duringScene;

        private void Awake()
        {
            if(ConfigBatch.Removing || !ConfigBatch.Compatible)return;
            duringScene=Config.Bind("Startup","PrepareDuringScene",true,
                "Prepare optional menu lookups during the first asynchronous scene load when supported.").Value;
            if (Config.Bind("Startup","FirstSceneBudget",true,
                "Temporarily request Valheim's high loading budget before the menu. Can affect loading screen smoothness.").Value)
            {
                budget = new SceneBudget(Logger);
                budget.WatchInitialBudget();
            }
            if(Config.Bind("Startup","AssetRegistration",true,
                "Reduce repeated work in verified Jotunn asset registration through the main menu.").Value)
                rows=new AssetRows(Logger);
            if(Config.Bind("Startup","MenuAssetLookup",true,
                "Reuse stable resource lists within verified menu startup callbacks. Restart to change.").Value)
                lookup=new MenuAssetLookup(Logger,Config.Bind("Startup","MenuAssetNames",true,
                    "Reuse verified asset names within the same menu lookup. Requires MenuAssetLookup. Restart to change.").Value,
                    Config.Bind("Startup","MenuNameScan",true,
                    "Compare runs of nonmatching names within a verified menu traversal. Requires MenuAssetNames.").Value,
                    Config.Bind("Startup","RecognizeMenuCopies",true,
                    "Check matching menu helper routines in unlisted mods, including their selector code.").Value);
            var startup = Config.Bind("Startup","RaftConfig",true,
                "Reuse confirmed type lookups during supported ValheimRAFT config setup. Restart to change.");
            if (!startup.Value || !Chainloader.PluginInfos.TryGetValue(Detector, out var detector)) return;
            if (Chainloader.PluginInfos.ContainsKey("local.raftstartup") ||
                Chainloader.PluginInfos.ContainsKey("zolantris.ValheimRAFT"))
            {
                Logger.LogInfo("RAFT already loaded or RaftStartup present. Skipping.");
                return;
            }
            try
            {
                raft = new RaftConfig(Logger);
                raft.Install(detector.Instance.GetType().Assembly);
            }
            catch (Exception e)
            {
                Release();
                Logger.LogWarning("Skipped RAFT integration. " + e.GetBaseException().Message);
            }
        }

        private void Release()
        {
            raft?.Dispose();
            raft = null;
        }

        private System.Collections.IEnumerator PrepareMenu()
        {
            while(ScenePreparation.Waiting)yield return null;
            ScenePreparation.Stop(Logger);
            if(lookup!=null)
            {
                try { if(lookup.Install())StartCoroutine(lookup.UntilMenu()); }
                catch(Exception ex)
                {
                    lookup.Dispose();
                    Logger.LogInfo("Keeping original menu searches. "+ex.GetBaseException().Message);
                }
            }
        }

        private void Start()
        {
            if(ConfigBatch.Removing || !ConfigBatch.Compatible)return;
            Release();
            Logger.LogInfo("Startup RAFT hook released.");
            if(rows!=null)
            {
                try { if(rows.Install())StartCoroutine(rows.UntilMenu()); }
                catch(Exception) { rows.Dispose(); }
            }
            if (budget != null)
            {
                try { StartCoroutine(budget.UntilMenu()); }
                catch (Exception) { budget.Dispose(); }
            }
            else Logger.LogInfo("Keeping existing scene budget. Reason=disabled");
            try
            {
                if(duringScene)ScenePreparation.Begin();
                StartCoroutine(PrepareMenu());
            }
            catch(Exception){ ScenePreparation.Stop(Logger); lookup?.Dispose(); }
        }

        private void OnDisable() { StopAllCoroutines(); ScenePreparation.Stop(Logger); lookup?.Dispose(); rows?.Dispose(); budget?.Dispose(); }
        private void OnDestroy() { ScenePreparation.Stop(Logger); lookup?.Dispose(); rows?.Dispose(); budget?.Dispose(); Release(); }
    }
}
