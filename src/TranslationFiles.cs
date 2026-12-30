using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.InteropServices;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;

namespace Oathforge
{
    // These copies of the localization helper ask for the same recursive list
    // once per language or even per CSV. External file contents always stay live.
    internal sealed partial class TranslationFiles : IDisposable
    {
        internal const string Id="oathforge.startup.filenames";
        private static readonly Guid LibraryId=new Guid("2e26dc12-7e3f-4821-b786-3841bab06706");
        private static bool IsLibrary(Module m) =>
            m.ModuleVersionId==LibraryId || m.ModuleVersionId==TherzieBindings.LibraryId ||
            m.ModuleVersionId==LayoutPlan.Library.ModuleId;
        private static bool KnownLibraryCode(MethodInfo method) =>
            method.Module.ModuleVersionId==LibraryId ||
            (method.Module.ModuleVersionId==TherzieBindings.LibraryId &&
             method.Module.Assembly.GetName().Name=="TherzieLibrary" &&
             TherzieBindings.Proof(method.Name,method.GetMethodBody()?.GetILAsByteArray())) ||
            (method.Module.ModuleVersionId==LayoutPlan.Library.ModuleId && !method.Module.Assembly.IsDynamic &&
             method.Module.Assembly.GetName().Name=="TherzieLibrary" &&
             Library105(method.Name,method.GetMethodBody()?.GetILAsByteArray()));
        // Permission here is only for the exact search call. The library
        // must still enumerate owners, open files and register translations.
        private static bool Library105(string name,byte[] body)
        {
            if(name=="SetupLanguagePostfix")
                return LayoutPlan.Digest("64A3A4DEC51BF9D1768070C5046A015F2A5C570722CDDCEBFAF8F8BF139975CD",body);
            return name=="LoadFor" &&
                LayoutPlan.Digest("3F3EA0E5182AFC5EEF74B20FF5926AA4B9E7DF4AA37DDFAC40D830020C61C6DD",body);
        }
        private static readonly HashSet<Guid> TeleportIds=new HashSet<Guid>{
            new Guid("519694a4-1fb9-4e17-80d8-aef00e54f6e0"),new Guid("ff377c1d-be94-47a5-97c0-e210e8c3afe9"),
            new Guid("5a122ade-6846-4574-ba20-30a8a6bc8bc6"),new Guid("6db1aad5-6815-4d44-ade0-4229169cec49")
        };
        private int teleportQueries,libraryQueries;
        private static readonly HashSet<Guid> Known=new HashSet<Guid>{
            new Guid("54162f35-ce8b-4fc7-9051-df9e944991b0"), new Guid("783be135-6145-4f06-9ca5-320cc93934df"),
            new Guid("40336f7b-7a0e-41ee-8f6d-a22d7ef601d1"), new Guid("627a3286-5f57-42a8-b7c0-413fa9a54f0d"),
            new Guid("79322d0e-2ef8-47d4-97fd-867d70c3873d"), new Guid("00e9cf1c-4c68-499b-9853-088dbfe2d09d"),
            new Guid("35295794-02d7-4605-87fa-8fe6421d4e88"), new Guid("d36925aa-6665-489d-8477-a7bf469ab3f5"),
            new Guid("a73d52a8-47b5-4f99-85ed-5b5dfdcee562"), new Guid("f1036390-0b10-4fbc-af15-901a45814f13"),
            new Guid("70e6aab1-5931-4101-b681-3d1a85403a06"), new Guid("97a3817c-e115-436e-8291-382457c46117")
        };
        [ThreadStatic] internal static TranslationFiles Active;
        internal static readonly MethodInfo GetFiles=typeof(Directory).GetMethod("GetFiles",
            new[]{typeof(string),typeof(string),typeof(SearchOption)});
        private readonly ManualLogSource log;
        private readonly string root;
        private readonly Dictionary<string,string[]> results=new Dictionary<string,string[]>(StringComparer.Ordinal);
        private readonly Dictionary<string,string[]> adaptiveResults=new Dictionary<string,string[]>(StringComparer.Ordinal);
        private readonly HashSet<MethodBase> installed=new HashSet<MethodBase>();
        private IntPtr tree, parent;
        private bool disabled;
        private Func<bool> fileHooksUnchanged;
        private TranslationRows session;
        private static readonly MethodInfo rewrite=typeof(TranslationFiles).GetMethod(nameof(Rewrite),
            BindingFlags.Static|BindingFlags.NonPublic);
        private static bool Free(MethodBase method)=>StartupHelpers.Unmodified(method);
        // More mods can install hooks after the first table. Stop using old
        // results if the exact APIs that produced them are no longer clear.
        private void CheckFileHooks()
        {
            if(disabled || fileHooksUnchanged==null)return;
            try { if(fileHooksUnchanged())return; }
            catch(Exception){ }
            disabled=true;
            Clear();
        }
        internal FileCatalog Catalog;
        internal int Indexed,Walks,Multi;
        private Harmony hook;
        internal int Scans, Hits, Resets;
        private long ticks;
        internal TranslationFiles(string root,ManualLogSource log){this.root=root;this.log=log;}

        // The verified monitor adds only a start timer and a finalizer. Keep
        // both. No foreign replacement, control-flow change or argument hook.
        private static bool IsTimer(Patch p,string name)
        {
            var m=p.PatchMethod;
            return p.owner=="valheimmods.ValPerfMonitor.loadpatches" && m!=null && m.IsStatic &&
                m.Module.ModuleVersionId==new Guid("4a7810a6-0501-4117-9d47-e8e7c780b81c") &&
                m.DeclaringType?.FullName=="ValPerfMonitor.LoadPatches" && m.Name==name &&
                m.ReturnType==typeof(void);
        }
        internal static bool Compatible(MethodBase target,bool installed) =>
            CompatibleInfo(target,installed,Harmony.GetPatchInfo(target));
        private static bool CompatibleInfo(MethodBase target,bool installed,Patches info)
        {
            if(info==null)return !installed;
            if(info.Postfixes.Count!=0 || info.ILManipulators.Count!=0 ||
                info.Transpilers.Count!=(installed ? 1 : 0) ||
                (installed && (info.Transpilers[0].owner!=Id || info.Transpilers[0].PatchMethod!=rewrite)))return false;
            if(info.Prefixes.Count==0)
            {
                if(info.Finalizers.Count==0)return true;
                // AutomaticFuel's verified finalizer returns immediately on
                // success. Keep its original exception and fallback path.
                if(info.Finalizers.Count!=1)return false;
                var guard=info.Finalizers[0];
                var m=guard.PatchMethod;
                return guard.owner=="TastyChickenLegs.AutomaticFuel.localisation-guard" &&
                    target.Module.ModuleVersionId==new Guid("a73d52a8-47b5-4f99-85ed-5b5dfdcee562") &&
                    target.DeclaringType?.FullName=="LocalizationManager.Localizer" && target.Name=="LoadLocalization" &&
                    m!=null && m.Module==target.Module && m.IsStatic && m.ReturnType==typeof(Exception) &&
                    m.DeclaringType?.FullName=="AutomaticFuel.LibraryLoadGuard" && m.Name=="SwallowAndTakeOver";
            }
            return info.Prefixes.Count==1 && info.Finalizers.Count==1 &&
                IsTimer(info.Prefixes[0],"Prefix") && IsTimer(info.Finalizers[0],"Finalizer");
        }

        internal static bool SharedShape(MethodInfo m)
        {
            if(m==null || m.IsGenericMethod || !m.IsStatic || m.ReturnType!=typeof(void) ||
               m.DeclaringType?.FullName!="LocalizationManager.Localizer" || m.Name!="LoadLocalization" ||
               m.Module.Assembly.IsDynamic)return false;
            var body=m.GetMethodBody();
            int n=body?.GetILAsByteArray().Length ?? 0;
            return TranslationCallsite.RecognizedSize(n);
        }
        private static bool LibrarySearch(MethodInfo target)
        {
            return target!=null && target.IsStatic && !target.IsGenericMethod && target.ReturnType==typeof(void) &&
                target.Name=="LoadFor" && KnownLibraryCode(target) &&
                target.DeclaringType?.FullName=="TherzieLibrary.Localizer" && target.GetMethodBody()?.GetILAsByteArray().Length==604;
        }
        private void CheckLibrary(MethodInfo callback,Type language)
        {
            if(callback.Name!="SetupLanguagePostfix" || !KnownLibraryCode(callback) ||
                callback.DeclaringType?.FullName!="TherzieLibrary.Localizer" || !Compatible(callback,false))return;
            if(callback.Module.ModuleVersionId==LayoutPlan.Library.ModuleId &&
               !LayoutPlan.LoadedLibrary(callback.Module))return;
            var owner=callback.DeclaringType.GetNestedType("Owner",BindingFlags.NonPublic|BindingFlags.Public);
            if(owner==null || !callback.GetParameters().Select(x=>x.ParameterType).SequenceEqual(new[]{language,typeof(string)}))return;
            var target=AccessTools.DeclaredMethod(callback.DeclaringType,"LoadFor",new[]{owner,language,typeof(string)});
            if(LibrarySearch(target))Attach(target);
        }
        private readonly HashSet<MethodBase> candidates=new HashSet<MethodBase>();
        private readonly Dictionary<MethodBase,Patch> edits=new Dictionary<MethodBase,Patch>();
        private static Patch FindEdit(Patches info)
        {
            if(info==null)return null;
            // Harmony's method-based removal can affect multiple registrations.
            // Accept only one matching method, belonging to this instance.
            Patch found=null;
            foreach(var patch in info.Transpilers)
            {
                if(patch.PatchMethod!=rewrite)continue;
                if(found!=null || patch.owner!=Id)return null;
                found=patch;
            }
            if(found==null)return null;
            foreach(var p in info.Prefixes)if(p.PatchMethod==rewrite)return null;
            foreach(var p in info.Postfixes)if(p.PatchMethod==rewrite)return null;
            foreach(var p in info.Finalizers)if(p.PatchMethod==rewrite)return null;
            foreach(var p in info.ILManipulators)if(p.PatchMethod==rewrite)return null;
            return found;
        }
        private void ApplyEdit(MethodInfo target)
        {
            if(!Compatible(target,false))return;
            try { hook.Patch(target,transpiler:new HarmonyMethod(rewrite)); }
            finally
            {
                var patch=FindEdit(Harmony.GetPatchInfo(target));
                if(patch!=null)edits[target]=patch;
            }
        }
        private bool OurEdit(MethodBase method)
        {
            var info=Harmony.GetPatchInfo(method);
            return edits.TryGetValue(method,out var original) && CompatibleInfo(method,true,info) &&
                ReferenceEquals(original,info.Transpilers[0]);
        }
        private void RemoveEdit(MethodBase method)
        {
            if(!edits.TryGetValue(method,out var original))return;
            edits.Remove(method);
            if(ReferenceEquals(original,FindEdit(Harmony.GetPatchInfo(method))))hook.Unpatch(method,rewrite);
        }
        private void Attach(MethodInfo target)
        {
            if(disabled || rewrite==null || target==null || target.IsGenericMethod || target.ContainsGenericParameters ||
               target.DeclaringType==null || target.DeclaringType.IsGenericType || candidates.Count>=96 ||
               candidates.Contains(target) || !Compatible(target,false))return;
            candidates.Add(target);
            TryAttach(target,()=>ApplyEdit(target),()=>OurEdit(target),()=>RemoveEdit(target));
        }
        // Harmony can register our transpiler even when it returns the original
        // body. A rejected helper must not retain an owner until menu cleanup.
        private void TryAttach(MethodInfo target,Action patch,Func<bool> compatible,Action rollback)
        {
            bool keep=false;
            try
            {
                patch();
                keep=Active==this && !disabled && installed.Contains(target) && compatible();
            }
            catch(Exception ex) { log?.LogDebug("Original language helper retained. "+ex.GetBaseException().Message); }
            finally
            {
                if(!keep)
                {
                    installed.Remove(target);
                    try { rollback(); }
                    catch(Exception ex)
                    {
                        disabled=true;
                        Clear();
                        log?.LogWarning("Localization helper rollback failed. "+ex.GetBaseException().Message);
                    }
                }
            }
        }
        internal static TranslationFiles Install(MethodInfo csv,ManualLogSource log,bool shared=false,bool trackNew=false)
        {
            var owner=TranslationRows.Active;
            if(owner==null || !owner.InWindow || csv==null || Active!=null || Environment.OSVersion.Platform!=PlatformID.Win32NT ||
               !Free(GetFiles))return null;
            var c=new TranslationFiles(Paths.BepInExRootPath,log){session=owner};
            try
            {
                if(!string.Equals(Path.GetDirectoryName(Paths.PluginPath),c.root,StringComparison.Ordinal))return null;
                try
                {
                    var inputs=new HashSet<MethodBase>{GetFiles};
                    c.Catalog=FileCatalog.ForUnity(m=>
                    {
                        if(m==null)return false;
                        inputs.Add(m);
                        return Free(m);
                    });
                    var methods=inputs.ToArray();
                    c.fileHooksUnchanged=()=>
                    {
                        foreach(var m in methods)if(!Free(m))return false;
                        return true;
                    };
                    c.CheckFileHooks();
                    if(c.disabled)return null;
                }
                catch(Exception e)
                {
                    c.Catalog=null;
                    log.LogInfo("Keeping per-pattern scans. "+e.GetType().Name);
                }
                c.setup=AccessTools.DeclaredMethod(csv.DeclaringType,"SetupLanguage",new[]{typeof(string)});
                c.hook=new Harmony(Id);
                Active=c;
                c.Track(csv,shared);
                if(!c.disabled && (trackNew || c.installed.Count>0))return c;
            }
            catch(Exception e){log?.LogInfo("Keeping original localization file searches. "+e.GetBaseException().Message);}
            c.Dispose();
            return null;
        }
        private MethodInfo setup;
        internal void Track(MethodInfo csv,bool shared)
        {
            if(disabled || hook==null || Active!=this || csv==null)return;
            CheckFileHooks();
            if(disabled)return;
            try
            {
                foreach(var method in new[]{csv,setup})
                {
                    if(method==null)continue;
                    var info=Harmony.GetPatchInfo(method);
                    if(info==null)continue;
                    foreach(var patch in info.Prefixes.Concat(info.Postfixes))
                    {
                        var target=patch.PatchMethod;
                        if(shared && method==setup && target!=null && target.IsStatic && target.ReturnType==typeof(void) &&
                            !ResourcePolicy.Restricted(target.Module) && IsLibrary(target.Module))
                        {
                            CheckLibrary(target,csv.DeclaringType);
                            continue;
                        }
                        if(target==null || ResourcePolicy.Restricted(target.Module) || !target.IsStatic || target.ReturnType!=typeof(void) ||
                            target.Name!="LoadLocalization" || target.DeclaringType?.FullName!="LocalizationManager.Localizer" ||
                            installed.Contains(target) || target.ContainsGenericParameters)continue;
                        var args=target.GetParameters();
                        if(args.Length!=2 || args[0].ParameterType!=csv.DeclaringType || args[1].ParameterType!=typeof(string))continue;
                        if(Known.Contains(target.Module.ModuleVersionId)){Attach(target);continue;}
                        if(shared && TeleportIds.Contains(target.Module.ModuleVersionId) && SharedShape(target)){Attach(target);continue;}
                        if(!shared)continue;
                        if(!SharedShape(target))
                        {
                            Consider(method,patch,target);
                            continue;
                        }
                        if(patch.owner!=TranslationCallsite.Owner || patch.priority!=400 || !Compatible(target,false))continue;
                        if(target.GetMethodBody().GetILAsByteArray().Length!=271){Attach(target);continue;}
                        // CSV-based helpers separate directory enumeration from parsing.
                        var local=target.DeclaringType;
                        var search=AccessTools.DeclaredMethod(local,"FindExternalTranslations",Type.EmptyTypes);
                        if(search!=null && search.IsStatic && search.ReturnType==typeof(Dictionary<string,string>) &&
                            search.GetMethodBody()?.GetILAsByteArray().Length==303)Attach(search);
                        else Consider(method,patch,target);
                    }
                }
            }
            catch(Exception){disabled=true;Clear();}
        }
        // A new scene receives a fresh enumeration even if no change was signalled.
        internal void AtScene()
        {
            if(Active!=this || hook==null)return;
            log?.LogInfo("Early file queries helpers="+installed.Count+" hits="+Hits+" catalogs="+Walks+
                " filtered="+Indexed+" searches="+Scans+" resets="+Resets+" timeMs="+(ticks*1000/Stopwatch.Frequency));
            Clear();
            Resets=0;
        }
        internal static IEnumerable<CodeInstruction> Rewrite(IEnumerable<CodeInstruction> source,MethodBase __originalMethod,ILGenerator generator)
        {
            var body=new List<CodeInstruction>(source);
            if(ResourcePolicy.Restricted(__originalMethod.Module))return body;
            var at=body.FindIndex(i=>i.opcode==OpCodes.Call && Equals(i.operand,GetFiles));
            if(Active==null || at<9 || !( __originalMethod is MethodInfo method) ||
                body.Count(i=>Equals(i.operand,GetFiles))!=1 || body[at-1].opcode!=OpCodes.Ldc_I4_1 ||
                body[at-3].opcode!=OpCodes.Ldstr || !Equals(body[at-3].operand,".*") ||
                body[at].labels.Count>0 || body[at].blocks.Count>0)return body;
            if(LibrarySearch(method))
            {
                // The library passes the registered owner directly. Keep the
                // getter, search root, mask, and external file reads unchanged.
                var first=method.GetParameters()[0].ParameterType;
                if(!body[at-7].Calls(AccessTools.PropertyGetter(typeof(Paths),"PluginPath")) ||
                    !body[at-6].Calls(typeof(Path).GetMethod("GetDirectoryName",new[]{typeof(string)})) ||
                    body[at-5].opcode!=OpCodes.Ldarg_0 ||
                    !body[at-4].Calls(AccessTools.PropertyGetter(first,"Name")))return body;
            }
            else
            {
                if(!TranslationCallsite.Match(body,method))return body;
            }
            if(!Equals(body[at-2].operand,typeof(string).GetMethod("Concat",new[]{typeof(string),typeof(string)})))return body;
            body[at].operand=AccessTools.DeclaredMethod(typeof(TranslationFiles),nameof(Search));
            body.Insert(at,new CodeInstruction(OpCodes.Ldtoken,method));
            Active.installed.Add(method);
            return body;
        }
        private static string[] Search(string path,string pattern,SearchOption option,RuntimeMethodHandle caller)
        {
            var c=Active;
            if(c!=null && !c.disabled && c.session!=null && c.session.InWindow)
            {
                bool ok=false;
                Adaptation entry=null;
                try
                {
                    var method=MethodBase.GetMethodFromHandle(caller);
                    c.adapted.TryGetValue(method,out entry);
                    ok=c.installed.Contains(method) && c.OurEdit(method) &&
                        (c.fileHooksUnchanged!=null || Free(GetFiles));
                    if(entry!=null)ok=c.Verify(entry,ok);
                    if(ok && IsLibrary(method.Module))++c.libraryQueries;
                    if(ok && TeleportIds.Contains(method.Module.ModuleVersionId))++c.teleportQueries;
                }
                catch(Exception) { ok=false; }
                if(ok)return c.ReadScoped(path,pattern,option,entry);
            }
            return Directory.GetFiles(path,pattern,option);
        }
        // Windows invalidates the snapshot for changes to file or directory
        // names, attributes or access permissions. Also watch the root's parent
        // for replacement of the root itself. A signalled handle is retired.
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        private static extern IntPtr FindFirstChangeNotificationW(string path,bool recursive,uint filter);
        [DllImport("kernel32.dll")] private static extern bool FindCloseChangeNotification(IntPtr handle);
        [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(IntPtr handle,uint milliseconds);
        private static bool Valid(IntPtr handle) => handle!=IntPtr.Zero && handle!=new IntPtr(-1);
        private static bool Quiet(IntPtr handle) => Valid(handle) && WaitForSingleObject(handle,0)==258;
        private bool Unchanged() => Quiet(tree) && Quiet(parent);
        private void Clear()
        {
            results.Clear();
            adaptiveResults.Clear();
            foreach(var entry in adapted.Values)entry.Masks.Clear();
            Catalog?.Clear();
            if(Valid(tree))FindCloseChangeNotification(tree);
            if(Valid(parent))FindCloseChangeNotification(parent);
            tree=parent=IntPtr.Zero;
        }
        private long armTicks;
        private bool Arm()
        {
            long begin=Stopwatch.GetTimestamp();
            try{return ArmAndCheck();}
            finally{armTicks+=Stopwatch.GetTimestamp()-begin;}
        }
        private bool ArmAndCheck()
        {
            if(disabled || Environment.OSVersion.Platform!=PlatformID.Win32NT || root==null ||
                root.Length<4 || root[1]!=':' || root[2]!='\\' || Path.GetFullPath(root)!=root ||
                new DriveInfo(root.Substring(0,3)).DriveType!=DriveType.Fixed)return false;
            for(var dir=new DirectoryInfo(root);dir!=null;dir=dir.Parent)
                if(!dir.Exists || (dir.Attributes&FileAttributes.ReparsePoint)!=0)return false;
            parent=FindFirstChangeNotificationW(Path.GetDirectoryName(root),false,0x102);
            tree=FindFirstChangeNotificationW(root,true,0x107);
            if(!Unchanged())return false;
            // A junction or symlink could point outside the notification tree.
            if(Catalog!=null && Catalog.Joint)
                return Catalog.CheckTree(root) && Unchanged();
            var todo=new Stack<string>();
            todo.Push(root);
            int left=2048;
            while(todo.Count>0)
                foreach(var dir in Directory.EnumerateDirectories(todo.Pop()))
                {
                    if(--left<0 || (File.GetAttributes(dir)&FileAttributes.ReparsePoint)!=0)return false;
                    todo.Push(dir);
                }
            return Unchanged();
        }
        internal string[] Read(string path,string pattern,SearchOption option)
            => ReadScoped(path,pattern,option,null);
        private string[] ReadScoped(string path,string pattern,SearchOption option,Adaptation entry)
        {
            CheckFileHooks();
            // New identities must each complete their own real first lookup,
            // even with identical plugin display names and search masks.
            string slot=entry==null ? pattern : entry.Key+"\0"+pattern;
            var store=entry==null ? results : adaptiveResults;
            bool watch=false;
            if(!disabled && option==SearchOption.AllDirectories && path==root && !string.IsNullOrEmpty(pattern) &&
               pattern.Length<128 && pattern.EndsWith(".*",StringComparison.Ordinal) && pattern.IndexOfAny(new[]{'\\','/',':','?'})<0 &&
               pattern.IndexOf('*')==pattern.Length-1)
            {
                try
                {
                    if(Valid(tree) && !Unchanged()){++Resets;Clear();}
                    if(!Valid(tree) && (Resets>5 || !Arm())){disabled=true;Clear();}
                    watch=!disabled && Unchanged();
                    // Count repeat opportunities independently of our cache.
                    // A full or ineligible cache must not mask a lost hit.
                    if(entry!=null && watch)
                    {
                        if(entry.Masks.Contains(pattern))++entry.Eligible;
                        else if(entry.Masks.Count<48)entry.Masks.Add(pattern);
                    }
                    if(watch && store.TryGetValue(slot,out var files))
                    {
                        var copy=(string[])files.Clone();
                        if(Unchanged()){++Hits;if(entry!=null)++entry.Hits;return copy;}
                        watch=false;
                    }
                }
                catch(Exception){disabled=true;Clear();}
            }
            string[] expected=null;
            if(watch && entry==null && Catalog!=null && results.Count<48)
            {
                long begin=Stopwatch.GetTimestamp();
                try
                {
                    bool first=!Catalog.Ready;
                    if(first)
                    {
                        ++Walks;
                        if(!Catalog.Collect(path))Catalog=null;
                    }
                    var filtered=Catalog?.Select(pattern);
                    if(filtered!=null && Unchanged())
                    {
                        // Cross-check the first result in each fresh directory
                        // snapshot against the original search before reusing it.
                        if(first || (filtered.Length>1 && !Catalog.VerifiedOrder))expected=filtered;
                        else
                        {
                            results[pattern]=(string[])filtered.Clone();
                            if(Unchanged())
                            {
                                if(filtered.Length>1)++Multi;
                                ++Indexed;
                                return filtered;
                            }
                            results.Remove(pattern);
                            watch=false;
                        }
                    }
                    else if(first)Catalog?.Clear();
                }
                catch(Exception){Catalog=null;}
                finally {ticks+=Stopwatch.GetTimestamp()-begin;}
            }
            // Keep original enumeration separate from speculative work.
            long before=Stopwatch.GetTimestamp();
            string[] matches;
            try {matches=Directory.GetFiles(path,pattern,option);}
            catch{
                if(entry!=null)
                {
                    // The adaptive path never consults the shared catalog.
                    // Preserve its original exception and isolate the failure.
                    entry.Retired=true;
                    entry.FailedRead=true;
                    throw;
                }
                // The first snapshot may not have passed its original comparison.
                // Preserve the original exception and retire earlier results too.
                disabled=true;
                try{Clear();}catch(Exception){}
                throw;
            }
            ticks+=Stopwatch.GetTimestamp()-before;
            ++Scans;
            // The first actual multiple match must agree in order. Require
            // the complete native walk as independent evidence, in the same
            // monitored interval, before accepting any other multi-match.
            // A different order permanently retains ordinary calls until reset.
            if(expected!=null && expected.Length>1 && Catalog!=null && Catalog.Joint &&
               !Catalog.VerifiedOrder && watch && fileHooksUnchanged!=null)
            {
                long check=Stopwatch.GetTimestamp();
                try
                {
                    CheckFileHooks();
                    if(!disabled && Catalog!=null && Unchanged())
                    {
                        Catalog.ConfirmOrder(path,matches.SequenceEqual(expected,StringComparer.Ordinal));
                        if(!Unchanged()){Clear();watch=false;}
                    }
                    else watch=false;
                }
                catch(Exception){Clear();watch=false;}
                finally {ticks+=Stopwatch.GetTimestamp()-check;}
            }
            if(expected!=null && !matches.SequenceEqual(expected,StringComparer.Ordinal) &&
               (matches.Length!=expected.Length || matches.Length<2 ||
                !matches.OrderBy(x=>x,StringComparer.Ordinal).SequenceEqual(
                    expected.OrderBy(x=>x,StringComparer.Ordinal),StringComparer.Ordinal))){
                disabled=true;
                Clear();
                Catalog=null;
                return matches;
            }
            if(watch && store.Count<48 && matches.Length<=256)
            {
                try { if(Unchanged())store[slot]=(string[])matches.Clone(); }
                catch(Exception){disabled=true;Clear();}
            }
            return matches;
        }
        public void Dispose()
        {
            disabled=true;
            if(Active==this)Active=null;
            session=null;
            fileHooksUnchanged=null;
            Clear();
            ReportAdaptations();
            if(hook==null)return;
            foreach(var target in installed)
                try { RemoveEdit(target); }
                catch(Exception e){log?.LogWarning("Localization search cleanup failed. "+e.GetType().Name);}
            hook=null;
            log?.LogInfo("Localization filenames helpers="+installed.Count+" searches="+(Scans+Walks)+
                " reused="+Hits+" resets="+Resets+" scanningMs="+(ticks*1000/Stopwatch.Frequency)+
                " catalogs="+Walks+" filtered="+Indexed+" teleport="+teleportQueries+" library="+libraryQueries+
                " ordered="+Multi+" orderChecks="+(Catalog?.OrderChecks??0)+" orderMismatch="+(Catalog?.OrderMismatches??0)+
                " combined="+(Catalog?.Combined??0)+" armMs="+(armTicks*1000/Stopwatch.Frequency));
        }
    }
}
