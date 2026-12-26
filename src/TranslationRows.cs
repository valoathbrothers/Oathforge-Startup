using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using Table = System.Collections.Generic.List<System.Collections.Generic.List<string>>;

namespace Oathforge
{
    // Reuse only the private, read-only result of splitting identical CSV text.
    // The original method still checks headers, selects a language and calls AddWord.
    internal sealed class TranslationRows : IDisposable
    {
        private const string Id = "oathforge.startup.rows";
        private const int MaxFiles = 32;
        private const long Budget = 48L * 1024 * 1024;
        private readonly Dictionary<int,List<KeyValuePair<string,Table>>> byLength =
            new Dictionary<int,List<KeyValuePair<string,Table>>>();
        private readonly ManualLogSource log;
        private FieldInfo menu;
        private Harmony hook;
        private TranslationFiles files;
        private int stored, hits, misses, bypass;
        private int fastReads;
        private long fastTicks;
        private bool fast;
        private static readonly MethodInfo[] readerMethods=new[]{"Read","ReadLine","Peek"}
            .Select(name=>typeof(StringReader).GetMethod(name,Type.EmptyTypes)).ToArray();
        private long retained;
        private readonly Stopwatch clock = Stopwatch.StartNew();
        [ThreadStatic] internal static TranslationRows Active;
        internal static MethodInfo Loader, Splitter;
        internal static bool Matched;

        private readonly bool shared;
        internal TranslationRows(ManualLogSource log,bool shared=false) { this.log = log; this.shared=shared; }

        internal bool Install()
        {
            try
            {
                var loaded = AppDomain.CurrentDomain.GetAssemblies();
                var ui = loaded.FirstOrDefault(x => !x.IsDynamic && x.GetName().Name == "assembly_guiutils");
                var game = loaded.FirstOrDefault(x => !x.IsDynamic && x.GetName().Name == "assembly_valheim");
                if (ui == null || game == null || ui.ManifestModule.ModuleVersionId !=
                    new Guid("1e12feee-2925-4731-bbec-d9400b335dd2")) return false;
                var loc = ui.GetType("Localization",true);
                var start = game.GetType("FejdStartup",true);
                menu = AccessTools.DeclaredField(start,"m_instance");
                Loader = AccessTools.DeclaredMethod(loc,"LoadCSV",new[]{typeof(TextAsset),typeof(string)});
                Splitter = AccessTools.DeclaredMethod(loc,"DoQuoteLineSplit",new[]{typeof(StringReader)});
                if (menu == null || !menu.IsStatic || menu.FieldType != start ||
                    Loader == null || Loader.IsStatic || Loader.ReturnType != typeof(bool) ||
                    Splitter == null || !Splitter.IsPrivate || Splitter.IsStatic || Splitter.ReturnType != typeof(Table) ||
                    !OuterCompatible(false) || Harmony.GetPatchInfo(Splitter)?.Owners.Count > 0)
                    return false;
                hook = new Harmony(Id);
                hook.Patch(Loader,transpiler:new HarmonyMethod(typeof(TranslationRows),nameof(Rewrite)));
                if (!Matched) { Dispose(); return false; }
                fast = Splitter.Module.ModuleVersionId==ui.ManifestModule.ModuleVersionId &&
                    readerMethods.All(m=>m!=null && !(Harmony.GetPatchInfo(m)?.Owners.Count>0));
                Active = this;
                log.LogInfo("Startup translation parsing enabled.");
                return true;
            }
            catch(Exception ex)
            {
                log.LogWarning("Normal translation parsing retained. " + ex.GetBaseException().Message);
                Dispose();
                return false;
            }
        }

        // Keep the original call in the miss branch so errors and other patches propagate.
        internal static IEnumerable<CodeInstruction> Rewrite(IEnumerable<CodeInstruction> original, ILGenerator generator)
        {
            Matched = false;
            var body = new List<CodeInstruction>(original);
            var reader = typeof(StringReader).GetConstructor(new[]{typeof(string)});
            int make = body.FindIndex(i => i.opcode == OpCodes.Newobj && Equals(i.operand,reader));
            int split = body.FindIndex(i => i.opcode == OpCodes.Call && Equals(i.operand,Splitter));
            if (make < 1 || split < make+5 || split+1 >= body.Count ||
                body.Count(i => Equals(i.operand,reader)) != 1 || body.Count(i => Equals(i.operand,Splitter)) != 1 ||
                body[make+1].opcode != OpCodes.Stloc_0 ||
                body[split-2].opcode != OpCodes.Ldarg_0 || body[split-1].opcode != OpCodes.Ldloc_0 ||
                !Equals(body[split+1].operand,typeof(Table).GetMethod("GetEnumerator",Type.EmptyTypes)) ||
                body[make].labels.Count != 0 || body[make].blocks.Count != 0 ||
                body[split-2].blocks.Count != 0 ||
                body.Skip(split-1).Take(3).Any(x => x.labels.Count != 0 || x.blocks.Count != 0)) return body;
            var source = generator.DeclareLocal(typeof(string));
            var probe = new CodeInstruction(OpCodes.Ldloc,source);
            // The valid-language branch targets the original receiver load.
            probe.labels.AddRange(body[split-2].labels);
            body[split-2].labels.Clear();
            var ready = generator.DefineLabel();
            body[split+1].labels.Add(ready);
            body.InsertRange(split+1,new[]{
                new CodeInstruction(OpCodes.Ldloc,source),
                new CodeInstruction(OpCodes.Call,AccessTools.Method(typeof(TranslationRows),nameof(Store)))
            });
            body.InsertRange(split-2,new[]{
                probe,
                new CodeInstruction(OpCodes.Call,AccessTools.Method(typeof(TranslationRows),nameof(Lookup))),
                new CodeInstruction(OpCodes.Dup),
                new CodeInstruction(OpCodes.Brtrue,ready),
                new CodeInstruction(OpCodes.Pop)
            });
            body.InsertRange(make,new[]{new CodeInstruction(OpCodes.Dup),new CodeInstruction(OpCodes.Stloc,source)});
            Matched = true;
            return body;
        }

        // Postfixes on LoadCSV register mod translations after the loader has consumed
        // the rows. They never see the private list. Leave every such callback in place.
        private static bool OuterCompatible(bool installed)
        {
            var info = Harmony.GetPatchInfo(Loader);
            if (info == null) return !installed;
            return info.Prefixes.Count == 0 && info.Finalizers.Count == 0 &&
                   info.ILManipulators.Count == 0 &&
                   (installed ? info.Transpilers.Count == 1 && info.Transpilers[0].owner == Id
                              : info.Transpilers.Count == 0);
        }

        private bool CanReuse()
        {
            if (clock.Elapsed.TotalMinutes > 5 || Harmony.GetPatchInfo(Splitter)?.Owners.Count > 0) return false;
            return OuterCompatible(true);
        }

        private static Table Lookup(string source)
        {
            var cache = Active;
            if (cache == null) return null;
            try
            {
                if (cache.CanReuse())
                {
                    if(readerMethods.Any(m=>Harmony.GetPatchInfo(m)?.Owners.Count>0))return null;
                    var found=cache.Find(source);
                    if(found!=null || !cache.fast || cache.stored>=MaxFiles)return found;
                    long start=Stopwatch.GetTimestamp();
                    var parsed=CsvTable.Read(source);
                    if(parsed==null)return null;
                    cache.fastTicks+=Stopwatch.GetTimestamp()-start;
                    ++cache.fastReads;
                    cache.Remember(parsed,source);
                    return parsed;
                }
                ++cache.bypass;
            }
            catch(Exception) { Active = null; }
            return null;
        }
        private static Table Store(Table rows,string source)
        {
            var cache = Active;
            if (cache == null) return rows;
            try { if (cache.CanReuse()) cache.Remember(rows,source); }
            catch(Exception) { Active = null; }
            return rows;
        }
        internal Table Find(string source)
        {
            if (byLength.TryGetValue(source.Length,out var matches))
                foreach (var pair in matches)
                    if (string.Equals(source,pair.Key,StringComparison.Ordinal)) { ++hits; return pair.Value; }
            ++misses;
            return null;
        }
        internal void Remember(Table rows,string source)
        {
            if (rows == null || stored >= MaxFiles || source.Length > 6*1024*1024) return;
            // Conservative estimate for UTF-16 source, split fields and list capacity.
            long size = 256L + source.Length*4L + rows.Capacity*8L;
            foreach (var row in rows)
            {
                size += 96L + row.Capacity*8L + row.Count*40L;
                if (size+retained > Budget) return;
            }
            if (retained+size > Budget) return;
            if (!byLength.TryGetValue(source.Length,out var matches))
                byLength.Add(source.Length,matches=new List<KeyValuePair<string,Table>>());
            matches.Add(new KeyValuePair<string,Table>(source,rows));
            retained += size;
            ++stored;
        }
        internal IEnumerator UntilMenu()
        {
            if(shared)
            {
                // Allow Start callbacks to register the optional scene listener.
                yield return null;
                while(Active==this && ScenePreparation.Waiting)yield return null;
            }
            if(Active==this && menu.GetValue(null)==null)
                files=TranslationFiles.Install(Loader,log,shared);
            var wait = new WaitForSecondsRealtime(.25f);
            while (Active == this && clock.Elapsed.TotalMinutes < 5)
            {
                bool arrived;
                try { arrived = menu.GetValue(null) != null; }
                catch(Exception) { break; }
                if (arrived) { yield return null; break; }
                yield return wait;
            }
            Dispose();
        }
        public void Dispose()
        {
            files?.Dispose();
            files=null;
            if (Active == this) Active = null;
            byLength.Clear();
            if (hook == null) return;
            try { hook.UnpatchSelf(); }
            catch(Exception ex) { log.LogWarning("Translation hook cleanup failed. "+ex.Message); }
            hook = null;
            log.LogInfo("Translation rows released. hits="+hits+" parses="+misses+" tables="+stored+
                " estimatedBytes="+retained+" bypass="+bypass+" direct="+fastReads+
                " scanMs="+(fastTicks*1000/Stopwatch.Frequency));
        }
    }
}
