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
        private bool checkListeners=true,sceneStarted;
        private int stored, hits, misses, bypass;
        private int fastReads;
        private TranslationSource text;
        private static string OriginalText(TextAsset input)
        {
            var instance=Active;
            if(instance!=null && instance.text!=null)
            {
                try
                {
                    if(!instance.CanReuse())instance.text.End();
                    else if(instance.checkListeners && !instance.sceneStarted)instance.BeforeTable();
                }
                catch(Exception){instance.text.End();}
                return instance.text.Read(input);
            }
            return input.text;
        }
        private long fastTicks;
        private bool fast;
        // The source local precedes the constructor. A patched constructor
        // can give the real splitter different text. Check before both lookup
        // and admission, and retire the table for the rest of this session.
        private static readonly MethodBase[] readerMethods={
            typeof(StringReader).GetConstructor(new[]{typeof(string)}),
            typeof(StringReader).GetMethod("Read",Type.EmptyTypes),
            typeof(StringReader).GetMethod("ReadLine",Type.EmptyTypes),
            typeof(StringReader).GetMethod("Peek",Type.EmptyTypes)
        };
        private static readonly Func<MethodBase,bool> unchanged=StartupHelpers.Unmodified;
        private static readonly MethodInfo rewrite=typeof(TranslationRows).GetMethod(nameof(Rewrite),
            BindingFlags.NonPublic|BindingFlags.Static|BindingFlags.DeclaredOnly);
        private bool retired;
        private bool Retire()
        {
            retired=true;
            byLength.Clear();
            text?.End();
            return false;
        }
        private bool Readers(Func<MethodBase,bool> pristine)
        {
            if(retired)return false;
            try{
                foreach(var m in readerMethods)if(m==null || !pristine(m))return Retire();
                return true;
            }catch(Exception){return Retire();}
        }
        private long retained;
        private readonly Stopwatch clock = Stopwatch.StartNew();
        [ThreadStatic] internal static TranslationRows Active;
        internal bool InWindow=>Active==this && clock.Elapsed.TotalMinutes<5;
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
                    !OuterCompatible(false) || !unchanged(Splitter) || !Readers(unchanged))
                    return false;
                hook = new Harmony(Id);
                hook.Patch(Loader,transpiler:new HarmonyMethod(typeof(TranslationRows),nameof(Rewrite)));
                if (!Matched || !OuterCompatible(true) || !unchanged(Splitter) || !Readers(unchanged))
                { Dispose(); return false; }
                fast = Splitter.Module.ModuleVersionId==ui.ManifestModule.ModuleVersionId;
                if(fast)text=TranslationSource.Create();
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
            if(body[make-1].opcode==OpCodes.Callvirt && body[make-1].blocks.Count==0 &&
               Equals(body[make-1].operand,typeof(TextAsset).GetProperty("text").GetMethod))
            {
                body[make-1].opcode=OpCodes.Call;
                body[make-1].operand=AccessTools.Method(typeof(TranslationRows),nameof(OriginalText));
            }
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
                   (installed ? info.Transpilers.Count == 1 && info.Transpilers[0].owner == Id &&
                                rewrite!=null && info.Transpilers[0].PatchMethod==rewrite
                              : info.Transpilers.Count == 0);
        }

        private bool CanReuse()
        {
            if(!InWindow || retired)return false;
            try{
                if(!unchanged(Splitter) || !OuterCompatible(true))return Retire();
                return Readers(unchanged);
            }catch(Exception){return Retire();}
        }

        private static Table Lookup(string source)
        {
            var cache = Active;
            if (cache == null) return null;
            try
            {
                if (cache.CanReuse())
                {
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
            if(retired || source==null)return null;
            if (byLength.TryGetValue(source.Length,out var matches))
                foreach (var pair in matches)
                    if (string.Equals(source,pair.Key,StringComparison.Ordinal)) { ++hits; return pair.Value; }
            ++misses;
            return null;
        }
        internal void Remember(Table rows,string source)
        {
            if (retired || source==null || rows == null || stored >= MaxFiles || source.Length > 6*1024*1024) return;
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
        // A mod can register its CSV postfix and immediately request a language
        // before the next plugin starts. Check once at the first table read after
        // each boundary. Only registered file helpers are eligible. Never change
        // the active reader or move any callback out of its normal position.
        internal void DuringChain()
        {
            checkListeners=shared && !sceneStarted && Active==this;
        }
        private void BeforeTable()
        {
            checkListeners=false;
            if(!shared || Active!=this || Loader==null || menu==null || clock.Elapsed.TotalMinutes>=5)return;
            try
            {
                if(menu.GetValue(null)!=null)return;
                if(files==null)files=TranslationFiles.Install(Loader,log,shared,trackNew:true);
                else files.Track(Loader,shared);
            }
            catch(Exception){ files?.Dispose();files=null; }
        }
        private bool EnterScene()
        {
            sceneStarted=true;
            checkListeners=false;
            if(!InWindow)return false;
            try
            {
                if(menu.GetValue(null)==null)
                {
                    if(files==null)files=TranslationFiles.Install(Loader,log,shared);
                    else
                    {
                        files.AtScene();
                        files.Track(Loader,shared);
                    }
                }
                return true;
            }
            catch(Exception ex)
            {
                log?.LogDebug("Keeping original localization during menu load. "+ex.GetBaseException().Message);
                return false;
            }
        }
        internal IEnumerator UntilMenu()
        {
            try
            {
                if(shared)
                {
                    // Allow Start callbacks to register the optional scene listener.
                    yield return null;
                    while(InWindow && ScenePreparation.Waiting)yield return null;
                }
                if(!EnterScene())yield break;
                var wait = new WaitForSecondsRealtime(.25f);
                while (InWindow)
                {
                    bool arrived;
                    try { arrived = menu.GetValue(null) != null; }
                    catch(Exception) { break; }
                    if (arrived) { yield return null; break; }
                    yield return wait;
                }
            }
            finally { Dispose(); }
        }
        public void Dispose()
        {
            if (Active == this) Active = null;
            var owned=files;
            files=null;
            owned?.Dispose();
            text?.End();
            byLength.Clear();
            if (hook == null) return;
            try {
                var info=Harmony.GetPatchInfo(Loader);
                // Limit cleanup to the known method, even if another component
                // has reused this Harmony ID on an unrelated method.
                if(info!=null && rewrite!=null &&
                   info.Transpilers.Count(p=>p.PatchMethod==rewrite)==1 &&
                   info.Transpilers.Any(p=>p.PatchMethod==rewrite && p.owner==Id) &&
                   !info.Prefixes.Concat(info.Postfixes).Concat(info.Finalizers).Concat(info.ILManipulators)
                         .Any(p=>p.PatchMethod==rewrite))
                    hook.Unpatch(Loader,rewrite);
            }
            catch(Exception ex) { log.LogWarning("Translation hook cleanup failed. "+ex.Message); }
            hook = null;
            log.LogInfo("Translation rows released. hits="+hits+" parses="+misses+" tables="+stored+
                " estimatedBytes="+retained+" bypass="+bypass+" direct="+fastReads+
                " retired="+retired+" scanMs="+(fastTicks*1000/Stopwatch.Frequency)+(text?.Summary??""));
        }
    }
}
