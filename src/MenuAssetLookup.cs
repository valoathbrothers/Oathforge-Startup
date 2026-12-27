using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace Oathforge
{
    // This object lives in a local variable of one synchronous menu callback.
    // It holds the complete array, never a choice of which asset should win.
    internal sealed class SearchWindow<T> where T : class
    {
        internal MenuAssetNames<T> Names;
        private T[] prior;
        private int remaining;
        internal bool Verified => remaining > 0;
        internal bool Changed { get; private set; }

        internal T[] Next()
        {
            if (remaining == 0 || Changed) return null;
            remaining--;
            return prior;
        }

        private static bool HasNull(T[] found)
        {
            foreach (var value in found) if (ReferenceEquals(value, null)) return true;
            return false;
        }

        internal void Observe(T[] found)
        {
            remaining = 0;
            if (Changed) return;
            if (found == null || found.Length == 0 || HasNull(found))
            {
                Changed = true;
                return;
            }
            if (prior != null)
            {
                if (prior.Length != found.Length) { Changed = true; return; }
                for (int i = 0; i < prior.Length; i++)
                    if (!ReferenceEquals(prior[i], found[i])) { Changed = true; return; }
                // Two fresh reads before any reuse, then recheck every 16th request.
                remaining = 15;
            }
            prior = found;
        }
    }

    internal sealed class MenuAssetLookup : IDisposable
    {
        internal const string Id = "oathforge.startup.menulookup";
        // Only the reviewed read-only traversals on FejdStartup.Awake are eligible.
        private static readonly HashSet<string> Modules = new HashSet<string>(StringComparer.Ordinal)
        {
            "b1b70bce-c175-449c-9520-549e06fccfe2", // Boat Additions
            "235dde38-3948-4c24-a63f-0a4fb5310845", // Clay Build Pieces
            "131a2eec-d49d-428b-ba96-fea7c24cf66a", // Core Wood Pieces
            "7a124e08-acbc-447d-ad2b-965bf13bafd8", // Feather Collector
            "1c958bf3-7c1c-4d55-b8c7-a1828e40ce25", // Fine Wood Build Pieces
            "e483b32a-e592-4941-9198-f028661aaa01", // Fine Wood Furnitures
            "346ada36-0dc5-4ecb-a026-e9b163ca6a13", // Glass Pieces
            "ed9e2bc4-6c94-424f-af2d-c207b4e5da27", // Herbalist
            "fccf1e5b-db96-42e5-ac82-11af15c1d693", // Odins Hares
            "78715368-746d-492d-af53-648153383d60", // Ore Mines
            "603285e7-8ee8-4f63-997d-01c90e040fb5", // Refined Stone Pieces
            "6931692b-474f-41f0-b9c8-afbef63b809e", // Seed Bed
            "f7624a10-83a2-4369-8554-5f7cc9e44510", // Simple Elevators
            "5bee8d75-8d8f-4099-a7df-e6af18df43bc", // Tar Collector
            "2183106c-1bcd-46a2-9ac0-1ae295ecd8a0"  // Weapon Additions
        };

        private readonly ManualLogSource log;
        private readonly Stopwatch clock = new Stopwatch();
        private FieldInfo menu;
        private Harmony hook;
        private MethodInfo installing;
        private static readonly MethodInfo rewrite=typeof(MenuAssetLookup).GetMethod(nameof(Rewrite),
            BindingFlags.NonPublic|BindingFlags.Static);
        private readonly Dictionary<MethodBase,MethodBase[]> callbacks=new Dictionary<MethodBase,MethodBase[]>();
        private MethodBase[] readInputs;
        private readonly bool useNames;
        private readonly NameStats stats = new NameStats();
        private int matched, windows, scans, hits, checks, changes;
        private long scanTicks, first, last;
        [ThreadStatic] private static MenuAssetLookup active;

        private readonly bool scan, recognize;
        private int discovered;
        internal MenuAssetLookup(ManualLogSource log, bool useNames, bool scan, bool recognize)
        { this.log = log; this.useNames = useNames; this.scan = scan && useNames; this.recognize = recognize; }

        internal static bool Reviewed(MethodInfo method,bool recognize=false)
        {
            if (method == null || !method.IsStatic || !method.IsPrivate || method.IsGenericMethod ||
                method.ReturnType != typeof(void) || method.GetParameters().Length != 0 ||
                method.Name != "ReplaceShaderPatch" || method.DeclaringType?.Name != "ShaderReplacer" ||
                method.Module.Assembly.IsDynamic || ResourcePolicy.Restricted(method.Module)) return false;
            var body = method.GetMethodBody();
            return body != null && body.InitLocals && body.LocalVariables.Count == 5 &&
                   body.ExceptionHandlingClauses.Count == 1 && body.GetILAsByteArray().Length == 377 &&
                   (Modules.Contains(method.Module.ModuleVersionId.ToString()) || (recognize && MenuPattern.Matches(method)));
        }

        private static bool Conflict(MethodBase m)
        {
            var t = m.DeclaringType;
            return t == typeof(Resources) || t == typeof(ResourcesAPI) ||
                t?.FullName == "UnityEngine.ResourcesAPIInternal" ||
                t?.FullName == "UnityEngine.Material" || t?.FullName == "UnityEngine.Shader" ||
                (t == typeof(UnityEngine.Object) && m.Name == "get_name");
        }
        private static MethodBase[] ReadInputs(List<CodeInstruction> src)
        {
            const BindingFlags all=BindingFlags.Static|BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
            var methods=src.Select(x=>x.operand).OfType<MethodBase>().Where(Conflict).ToList();
            foreach(var type in new[]{typeof(Resources),typeof(ResourcesAPI),
                typeof(Resources).Assembly.GetType("UnityEngine.ResourcesAPIInternal")})
            {
                if(type==null)continue;
                methods.AddRange(type.GetMethods(all).Where(m=>m.Name=="FindObjectsOfTypeAll" ||
                    m.Name=="get_ActiveAPI" || m.Name=="get_overrideAPI"));
            }
            methods.AddRange(typeof(UnityEngine.Object).GetMethods(all).Where(m=>m.Name=="get_name" ||
                m.Name=="GetName" || m.Name=="op_Implicit" || m.Name=="op_Equality" || m.Name=="op_Inequality"));
            return AssetGuard.Inputs(methods);
        }
        private void StopReuse()
        {
            ++changes;
            stats.stopped=true;
        }
        internal bool AllowRead(Func<MethodBase,bool> free)
        {
            if(changes!=0)return false;
            if(AssetGuard.Clear(readInputs,free))return true;
            StopReuse();
            return false;
        }
        // A different owner can hook a selector or a Unity API long after
        // installation. Inspect the callback once before its first instruction.
        private static void EnterCallback(RuntimeMethodHandle handle)
        {
            var self=active;
            if(self==null || self.changes!=0)return;
            try
            {
                var method=MethodBase.GetMethodFromHandle(handle);
                if(self.callbacks.TryGetValue(method,out var inputs) &&
                    AssetGuard.Own(Harmony.GetPatchInfo(method),Id,rewrite,false) &&
                    AssetGuard.Clear(inputs,StartupHelpers.Unmodified) &&
                    !Harmony.GetAllPatchedMethods().Any(Conflict))return;
            }
            catch(Exception){}
            self.StopReuse();
        }

        internal bool Install()
        {
            if (active != null || typeof(Harmony).Module.ModuleVersionId != new Guid("474744d6-5d8e-460f-a08c-d5fd82b5d65f") ||
                typeof(Resources).Module.ModuleVersionId != new Guid("f3cbccc0-a7a6-4989-ab38-1135c726b330") ||
                ResourcesAPI.overrideAPI != null) return false;
            var game = AppDomain.CurrentDomain.GetAssemblies().SingleOrDefault(a => !a.IsDynamic &&
                a.GetName().Name == "assembly_valheim" &&
                a.ManifestModule.ModuleVersionId == new Guid("b3cf4adf-0876-4019-8324-77f50fd4f5af"));
            if (game == null) return false;
            var type = game.GetType("FejdStartup", true);
            menu = AccessTools.DeclaredField(type, "m_instance");
            if (menu == null || !menu.IsStatic || menu.FieldType != type || menu.GetValue(null) != null) return false;
            var info = Harmony.GetPatchInfo(AccessTools.DeclaredMethod(type, "Awake", Type.EmptyTypes));
            if (info == null) return false;
            var methods = info.Postfixes.Where(p => p.owner == "blacks7ar.utilities.ShaderReplacer" &&
                p.priority == 700).Select(p => p.PatchMethod).Where(m=>Reviewed(m,recognize)).Distinct().ToArray();
            if (methods.Length == 0 || Harmony.GetAllPatchedMethods().Any(Conflict)) return false;
            clock.Start();
            hook = new Harmony(Id);
            active = this;
            foreach (var method in methods)
            {
                if (!StartupHelpers.Unmodified(method)) continue;
                if(!Modules.Contains(method.Module.ModuleVersionId.ToString()))++discovered;
                installing = method;
                hook.Patch(method, transpiler: new HarmonyMethod(typeof(MenuAssetLookup), nameof(Rewrite)));
                installing = null;
            }
            if (matched == 0) { Dispose(); return false; }
            log.LogInfo("Menu resource searches enabled callbacks=" + matched + " setupMs=" + clock.ElapsedMilliseconds+" recognizedCopies="+discovered);
            return true;
        }

        // Substitute resource and name reads only. The original loop still visits the
        // full array in order and executes all of its own comparisons and writes.
        private static IEnumerable<CodeInstruction> Rewrite(IEnumerable<CodeInstruction> instructions,
            MethodBase original, ILGenerator generator)
        {
            var self = active;
            if (self == null || !Equals(self.installing, original)) return instructions;
            var src = instructions.ToList();
            var inputs=AssetGuard.Inputs(src.Where(x=>x.opcode==OpCodes.Ldftn || x.opcode==OpCodes.Ldvirtftn)
                .Select(x=>x.operand as MethodBase));
            var reads=ReadInputs(src);
            if(!AssetGuard.Clear(inputs,StartupHelpers.Unmodified) ||
               !AssetGuard.Clear(reads,StartupHelpers.Unmodified))return src;
            if (!TryRewrite(src, generator, self.useNames, self.scan)) return src;
            self.callbacks[original]=inputs;
            self.readInputs=self.readInputs==null ? reads : AssetGuard.Inputs(self.readInputs.Concat(reads));
            src.Insert(0,new CodeInstruction(OpCodes.Call,AccessTools.DeclaredMethod(typeof(MenuAssetLookup),nameof(EnterCallback))));
            src.Insert(0,new CodeInstruction(OpCodes.Ldtoken,original));
            self.matched++;
            return src;
        }

        // Checks for the two name reads, equality and single conditional assignment.
        // Never patch a Unity API. Keep both reference reads and the actual setter.
        private static bool NameSites(List<CodeInstruction> src, Type asset)
        {
            var getter = src[95].operand as MethodInfo;
            var setter = src[103].operand as MethodInfo;
            var name = typeof(UnityEngine.Object).GetProperty("name").GetGetMethod();
            var same = typeof(string).GetMethod("op_Equality", new[]{typeof(string),typeof(string)});
            if (getter == null || setter == null || getter.Name != "get_shader" || setter.Name != "set_shader" ||
                getter.DeclaringType?.FullName != "UnityEngine.Material" || getter.DeclaringType != setter.DeclaringType ||
                getter.Module != asset.Module || getter.ReturnType != asset || getter.GetParameters().Length != 0 ||
                setter.ReturnType != typeof(void) || setter.GetParameters().Length != 1 ||
                setter.GetParameters()[0].ParameterType != asset) return false;
            for (int i = 94; i <= 103; i++)
                if (src[i].labels.Count != 0 || src[i].blocks.Count != 0) return false;
            return src[90].opcode == OpCodes.Ldloc_2 && src[91].opcode == OpCodes.Ldloc_3 &&
                src[92].opcode == OpCodes.Ldelem_Ref && src[93].opcode == OpCodes.Stloc_S &&
                src[94].opcode == OpCodes.Ldloc_1 && src[95].opcode == OpCodes.Callvirt &&
                src[96].Calls(name) && src[97].opcode == OpCodes.Ldloc_S && src[98].Calls(name) &&
                src[99].Calls(same) && (src[100].opcode == OpCodes.Brfalse_S || src[100].opcode == OpCodes.Brfalse) &&
                src[100].operand is Label target && src[104].labels.Contains(target) &&
                src[101].opcode == OpCodes.Ldloc_1 && src[102].opcode == OpCodes.Ldloc_S &&
                src[103].opcode == OpCodes.Callvirt && src[104].opcode == OpCodes.Ldloc_3;
        }

        private static void AddNameReads(List<CodeInstruction> src, Type asset, LocalBuilder slot)
        {
            var owner = typeof(MenuAssetLookup);
            src.InsertRange(104, new[] {
                new CodeInstruction(OpCodes.Ldloc, slot),
                new CodeInstruction(OpCodes.Call, AccessTools.DeclaredMethod(owner, nameof(Assigned)).MakeGenericMethod(asset))
            });
            foreach (int index in new[] {98, 96})
            {
                string helper = index == 96 ? nameof(CurrentName) : nameof(CandidateName);
                src[index] = new CodeInstruction(OpCodes.Call, AccessTools.DeclaredMethod(owner, helper).MakeGenericMethod(asset));
                src.InsertRange(index, new[] {
                    new CodeInstruction(OpCodes.Ldloc_3),
                    new CodeInstruction(OpCodes.Ldloc, slot)
                });
            }
        }

        internal static string CurrentName<T>(T value, int i, SearchWindow<T> window) where T : UnityEngine.Object
        {
            return window?.Names == null ? value.name : window.Names.Source(value, i);
        }

        internal static string CandidateName<T>(T value, int i, SearchWindow<T> window) where T : UnityEngine.Object
        {
            return window?.Names == null ? value.name : window.Names.Candidate(value, i);
        }

        internal static void Assigned<T>(SearchWindow<T> window) where T : UnityEngine.Object
        {
            window?.Names?.Assigned();
        }

        internal static int Advance<T>(int i,SearchWindow<T> window) where T:UnityEngine.Object
        {
            return window?.Names==null ? i+1 : window.Names.Advance(i);
        }

        internal static bool TryRewrite(List<CodeInstruction> src, ILGenerator generator, bool names = false, bool scan=false)
        {
            const int pos = 85;
            if (src.Count != 123 || src[pos - 1].opcode != OpCodes.Stloc_1 ||
                src[pos + 1].opcode != OpCodes.Stloc_2 || src[pos + 2].opcode != OpCodes.Ldc_I4_0 ||
                src[pos].opcode != OpCodes.Call || src[pos].labels.Count != 0 || src[pos].blocks.Count != 0)
                return false;
            var query = src[pos].operand as MethodInfo;
            if (query == null || query.DeclaringType != typeof(Resources) || !query.IsGenericMethod ||
                query.Name != nameof(Resources.FindObjectsOfTypeAll) || query.GetParameters().Length != 0 ||
                query.GetGenericArguments().Length != 1) return false;
            var asset = query.GetGenericArguments()[0];
            if (asset.FullName != "UnityEngine.Shader" || asset.Module != typeof(Resources).Module ||
                query.ReturnType != asset.MakeArrayType()) return false;
            if (names && !NameSites(src, asset)) return false;
            if (scan && (!names || src[105].opcode!=OpCodes.Ldc_I4_1 || src[106].opcode!=OpCodes.Add ||
                src[107].opcode!=OpCodes.Stloc_3 || src[108].opcode!=OpCodes.Ldloc_3 ||
                src[109].opcode!=OpCodes.Ldloc_2 || src[110].opcode!=OpCodes.Ldlen ||
                src.Skip(105).Take(3).Any(x=>x.labels.Count!=0 || x.blocks.Count!=0)))return false;
            var read = AccessTools.DeclaredMethod(typeof(MenuAssetLookup), nameof(Read)).MakeGenericMethod(asset);
            var slot = generator.DeclareLocal(typeof(SearchWindow<>).MakeGenericType(asset));
            if(scan)
            {
                src[105]=new CodeInstruction(OpCodes.Ldloc,slot);
                src[106]=new CodeInstruction(OpCodes.Call,AccessTools.DeclaredMethod(typeof(MenuAssetLookup),nameof(Advance)).MakeGenericMethod(asset));
            }
            if (names) AddNameReads(src, asset, slot);
            src[pos] = new CodeInstruction(OpCodes.Call, read);
            src.Insert(pos, new CodeInstruction(OpCodes.Ldloca, slot));
            src.Insert(0, new CodeInstruction(OpCodes.Stloc, slot));
            src.Insert(0, new CodeInstruction(OpCodes.Ldnull));
            return true;
        }

        internal static T[] Read<T>(ref SearchWindow<T> window) where T : UnityEngine.Object
        {
            var self = active;
            if (self == null || self.changes != 0)
            {
                if (window != null) window.Names = null;
                return Resources.FindObjectsOfTypeAll<T>();
            }
            // A selector may run between two material searches in this callback.
            // Recheck the small live API surface before returning a saved array.
            if (!self.AllowRead(StartupHelpers.Unmodified) || ResourcesAPI.overrideAPI != null)
            {
                if(self.changes==0)self.StopReuse();
                if(window!=null)window.Names=null;
                return Resources.FindObjectsOfTypeAll<T>();
            }
            if (window == null)
            {
                window = new SearchWindow<T>();
                if (self.useNames) window.Names = new MenuAssetNames<T>(self.stats, value => value.name);
                if (self.windows++ == 0) self.first = self.clock.ElapsedMilliseconds;
            }
            var previous = window.Next();
            if (previous != null)
            {
                // Unity can destroy a native asset before its managed wrapper dies.
                foreach (var value in previous)
                    if (!value)
                    {
                        self.changes++; self.stats.stopped = true;
                        return Resources.FindObjectsOfTypeAll<T>();
                    }
                window.Names?.Begin(previous, true);
                self.hits++;
                return previous;
            }
            long start = Stopwatch.GetTimestamp();
            var found = Resources.FindObjectsOfTypeAll<T>();
            self.scanTicks += Stopwatch.GetTimestamp() - start;
            self.scans++;
            self.last = self.clock.ElapsedMilliseconds;
            window.Observe(found);
            if (window.Changed) { self.changes++; self.stats.stopped = true; }
            else if (window.Verified) self.checks++;
            window.Names?.Begin(found, false);
            return found;
        }

        internal IEnumerator UntilMenu()
        {
            var wait = new WaitForSecondsRealtime(.2f);
            while (active == this && clock.Elapsed.TotalSeconds < 55)
            {
                try { if (menu.GetValue(null) != null) break; }
                catch (Exception) { break; }
                yield return wait;
            }
            Dispose();
        }

        public void Dispose()
        {
            if (active == this) active = null;
            installing = null;
            if (hook == null) return;
            try { hook.UnpatchSelf(); }
            catch (Exception ex) { log.LogWarning("Menu search cleanup failed. " + ex.Message); }
            hook = null;
            if (useNames) log.LogInfo("Menu names sourceHits=" + stats.sourceHits + " candidateHits=" + stats.candidateHits +
                " fresh=" + stats.fresh + " checks=" + stats.checks + " assignments=" + stats.writes + " stopped=" + stats.stopped+
                " managedMisses="+stats.nonmatches);
            log.LogInfo("Menu resource searches callbacks=" + matched + " traversals=" + windows +
                " scans=" + scans + " reused=" + hits + " verified=" + checks + " changes=" + changes +
                " scanMs=" + scanTicks * 1000 / Stopwatch.Frequency + " firstMs=" + first + " lastScanMs=" + last);
        }
    }
}
