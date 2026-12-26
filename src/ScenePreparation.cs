using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using BepInEx.Logging;

namespace Oathforge
{
    // Move only our own optional menu setup into an existing asynchronous
    // load. Never block the game or queue a mod's actual startup callback.
    internal sealed class ScenePreparation : ILogListener
    {
        [ThreadStatic] private static ScenePreparation active;
        private readonly Stopwatch timer=Stopwatch.StartNew();
        private readonly Thread owner=Thread.CurrentThread;
        private bool loading;

        internal static bool IsStart(string message)
        {
            const string marker="Loading: Starting to load scene: start.unity (169d7618616154c03be07e9ad3af5893)";
            return message!=null && message.TrimEnd().EndsWith(marker,StringComparison.Ordinal);
        }
        public void LogEvent(object sender,LogEventArgs e)
        {
            if(!loading && Thread.CurrentThread==owner && e.Source.SourceName=="Unity Log" && IsStart(e.Data as string))
                loading=true;
        }
        internal static void Begin()
        {
            if(active!=null || !AppDomain.CurrentDomain.GetAssemblies().Any(a=>!a.IsDynamic &&
               a.GetName().Name=="assembly_valheim" &&
               a.ManifestModule.ModuleVersionId==new Guid("b3cf4adf-0876-4019-8324-77f50fd4f5af")))return;
            var listener=new ScenePreparation();
            BepInEx.Logging.Logger.Listeners.Add(listener);
            active=listener;
        }
        // A large mod pack can occupy the first frame for more than 3 seconds.
        // Yield only our own optional lookup work. Unity continues to run normally.
        internal static bool Waiting=>active!=null && !active.loading && active.timer.ElapsedMilliseconds<8000;
        internal static void Stop(ManualLogSource log)
        {
            var listener=active;
            if(listener==null)return;
            active=null;
            listener.Dispose();
            log?.LogInfo("Menu setup during initial load="+listener.loading+" elapsedMs="+listener.timer.ElapsedMilliseconds);
        }
        public void Dispose()
        {
            if(active==this)active=null;
            BepInEx.Logging.Logger.Listeners.Remove(this);
        }
    }
}
