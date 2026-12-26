using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace Oathforge
{
    // Valheim tracks a sorted list of requests, including duplicates. Hold one
    // ticket while the first scene loads. Never write Unity's priority directly.
    internal sealed class SceneBudget : ILogListener
    {
        private readonly ManualLogSource log;
        private readonly Stopwatch elapsed = new Stopwatch();
        private Action<ThreadPriority> release;
        private FieldInfo menu;
        private bool watching, sawInitialLow;
        private bool uploads, attempted, changed, restored;
        private int originalSlice=-1;
        private long startScene,sceneMs;
        private const int Slice=8;
        private System.Threading.Thread owner;

        internal SceneBudget(ManualLogSource log) { this.log = log; }

        // Valheim applies its startup default before the first Start callback.
        // Unity can report BelowNormal at Start even with an empty request list.
        // Demand a fresh, matching game announcement before accepting that case.
        internal void WatchInitialBudget()
        {
            owner=System.Threading.Thread.CurrentThread;
            BepInEx.Logging.Logger.Listeners.Add(this);
            watching=true;
        }
        private void StopWatching()
        {
            if(!watching)return;
            watching=false;
            BepInEx.Logging.Logger.Listeners.Remove(this);
        }
        public void LogEvent(object sender,LogEventArgs args)
        {
            if(!watching || owner!=System.Threading.Thread.CurrentThread ||
                args.Source.SourceName!="Unity Log" || !(args.Data is string message))return;
            if(uploads)
            {
                try
                {
                    if(!attempted && ScenePreparation.IsStart(message))
                    {
                        attempted=true;
                        startScene=elapsed.ElapsedMilliseconds;
                        originalSlice=QualitySettings.asyncUploadTimeSlice;
                        if(originalSlice==2)
                        {
                            changed=true;
                            QualitySettings.asyncUploadTimeSlice=Slice;
                        }
                    }
                    else if(attempted && sceneMs==0 && message.IndexOf("Loading: Done, Total time:",StringComparison.Ordinal)>=0)
                    {
                        sceneMs=elapsed.ElapsedMilliseconds-startScene;
                        RestoreUploadTime();
                    }
                }
                catch(Exception){uploads=false;RestoreUploadTime();}
                return;
            }
            Observe(message);
        }
        // This is the CPU time budget for the native upload queue. Keep memory,
        // resolution and content identical. Leave non-default budgets alone.
        private void ObserveUploads()
        {
            try
            {
                if(typeof(QualitySettings).Module.ModuleVersionId!=new Guid("f3cbccc0-a7a6-4989-ab38-1135c726b330"))return;
                var property=typeof(QualitySettings).GetProperty("asyncUploadTimeSlice");
                if(property==null || !property.CanRead || !property.CanWrite ||
                    property.GetAccessors().Any(x=>Harmony.GetPatchInfo(x)?.Owners.Count>0))return;
                uploads=true;
                WatchInitialBudget();
            }
            catch(Exception){uploads=false;StopWatching();}
        }
        private void RestoreUploadTime()
        {
            if(!changed || restored || originalSlice!=2)return;
            try
            {
                if(QualitySettings.asyncUploadTimeSlice==Slice)QualitySettings.asyncUploadTimeSlice=originalSlice;
                restored=QualitySettings.asyncUploadTimeSlice==originalSlice;
                if(!restored)changed=false; // A different component owns the budget.
            }
            catch(Exception){ /* Retry during teardown. */ }
        }
        internal void Observe(string message)
        {
            const string tag="Set background loading budget to ";
            int start=message.LastIndexOf(tag,StringComparison.Ordinal);
            if(start<0 || (start>0 && (start<2 || message[start-2]!=':' || message[start-1]!=' ')))return;
            sawInitialLow=message.Substring(start+tag.Length).TrimEnd()=="Low";
        }

        internal string Reason { get; private set; }
        private bool Skip(string reason) { Reason = reason; return false; }

        internal bool Begin()
        {
            try
            {
                Reason = null;
                var game = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a =>
                    !a.IsDynamic && a.GetName().Name == "assembly_valheim");
                if (game == null || game.ManifestModule.ModuleVersionId !=
                    new Guid("b3cf4adf-0876-4019-8324-77f50fd4f5af")) return Skip(game == null ? "assembly unavailable" :
                        "unknown game build " + game.ManifestModule.ModuleVersionId);
                var startup = game.GetType("FejdStartup", true);
                menu = AccessTools.DeclaredField(startup, "m_instance");
                if (menu == null || !menu.IsStatic || menu.FieldType != startup)
                    return Skip("menu signature");
                if (menu.GetValue(null) != null) return Skip("menu already present");
                var controller = game.GetType("BackgroundLoadingBudgetController", true);
                foreach (var method in AccessTools.GetDeclaredMethods(controller))
                    if (Harmony.GetPatchInfo(method)?.Owners.Count > 0) return Skip("controller hook " + method.Name);
                var signature = new[] { typeof(ThreadPriority) };
                var request = controller.GetMethod("RequestLoadingBudget", signature);
                var cancel = controller.GetMethod("ReleaseLoadingBudgetRequest", signature);
                var list = AccessTools.DeclaredField(controller, "m_budgetRequests");
                if (request == null || !request.IsStatic || cancel == null || !cancel.IsStatic ||
                    list == null || !list.IsStatic) return Skip("controller signature");
                var acquire = (Func<ThreadPriority,ThreadPriority>)Delegate.CreateDelegate(
                    typeof(Func<ThreadPriority,ThreadPriority>), request);
                var remove = (Action<ThreadPriority>)Delegate.CreateDelegate(typeof(Action<ThreadPriority>), cancel);
                return Take(list.GetValue(null) as List<ThreadPriority>, Application.backgroundLoadingPriority,
                    acquire, remove);
            }
            catch (Exception e)
            {
                Dispose();
                log.LogWarning("Skipped scene budget. " + e.GetBaseException().Message);
                return Skip("controller exception");
            }
        }

        internal bool Take(List<ThreadPriority> requests, ThreadPriority current,
            Func<ThreadPriority,ThreadPriority> acquire, Action<ThreadPriority> remove)
        {
            if (requests == null) return Skip("unavailable request list");
            if (requests.Count != 0) return Skip("existing requests " + requests.Count);
            if (release != null || acquire == null || remove == null) return Skip("invalid lease");
            if (current != ThreadPriority.Low && !(sawInitialLow && current==ThreadPriority.BelowNormal))
                return Skip("initial priority " + current);
            Reason = null;
            // On this game build the request is inserted before Unity and log
            // listeners run. A listener can throw after insertion.
            try
            {
                if (acquire(ThreadPriority.High) != ThreadPriority.High ||
                    !requests.Contains(ThreadPriority.High)) return Skip("request declined");
                release = remove;
                elapsed.Restart();
                return true;
            }
            finally
            {
                if (release == null && requests.Contains(ThreadPriority.High)) remove(ThreadPriority.High);
            }
        }

        // A first-frame Unity priority can still be transitioning. Allow a short
        // settling period, but never override an active request or custom priority.
        internal IEnumerator UntilMenu()
        {
            StopWatching();
            log.LogInfo("First scene priority="+Application.backgroundLoadingPriority+" gameDefaultObserved="+sawInitialLow);
            bool ready = Begin();
            if (!ready && Reason != null && Reason.StartsWith("initial priority ",StringComparison.Ordinal))
            {
                log.LogInfo("Waiting for scene budget. " + Reason);
                var started = Stopwatch.StartNew();
                var tick = new WaitForSecondsRealtime(.25f);
                while (started.Elapsed.TotalSeconds < 4)
                {
                    yield return tick;
                    if (started.Elapsed.TotalSeconds >= 4) break;
                    ready = Begin();
                    if (ready || Reason == null || !Reason.StartsWith("initial priority ",StringComparison.Ordinal)) break;
                }
            }
            if (!ready)
            {
                log.LogInfo("Keeping existing scene budget. Reason=" + Reason);
                yield break;
            }
            log.LogInfo("Scene budget requested through Valheim.");
            ObserveUploads();
            var wait = new WaitForSecondsRealtime(.1f);
            while (release != null && elapsed.Elapsed.TotalSeconds < 35)
            {
                try { if (menu.GetValue(null) != null) break; }
                catch (Exception) { break; }
                yield return wait;
            }
            Dispose();
        }

        public void Dispose()
        {
            StopWatching();
            RestoreUploadTime();
            var remove = release;
            if (remove == null) return;
            release = null;
            elapsed.Stop();
            try
            {
                remove(ThreadPriority.High);
                log?.LogInfo("Initial scene ms="+sceneMs+" uploadOriginal="+originalSlice+
                    " uploadWindow="+changed+" uploadRestored="+restored);
                log?.LogInfo("Scene budget released afterMs=" + elapsed.ElapsedMilliseconds);
            }
            catch (Exception e) { log?.LogWarning("Scene budget release failed. " + e.GetBaseException().Message); }
        }
    }
}
