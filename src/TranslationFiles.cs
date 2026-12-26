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
    internal sealed class TranslationFiles : IDisposable
    {
        internal const string Id="oathforge.startup.filenames";
        private static readonly Guid LibraryId=new Guid("2e26dc12-7e3f-4821-b786-3841bab06706");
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
        private readonly HashSet<MethodBase> installed=new HashSet<MethodBase>();
        private IntPtr tree, parent;
        private bool disabled;
        internal FileCatalog Catalog;
        internal int Indexed,Walks;
        // Only the disposable tester retains names for an independent, post-clock
        // comparison against Directory.GetFiles. Never store translation contents.
        internal static List<KeyValuePair<string,string[]>> Audit;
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
        internal static bool Compatible(MethodBase target,bool installed)
        {
            var info=Harmony.GetPatchInfo(target);
            if(info==null)return !installed;
            if(info.Postfixes.Count!=0 || info.ILManipulators.Count!=0 ||
                info.Transpilers.Count!=(installed ? 1 : 0) ||
                (installed && info.Transpilers[0].owner!=Id))return false;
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
            return n==690 || n==701 || n==785 || n==797 || n==271;
        }
        private static bool LibrarySearch(MethodInfo target)
        {
            return target!=null && target.IsStatic && !target.IsGenericMethod && target.ReturnType==typeof(void) &&
                target.Name=="LoadFor" && target.Module.ModuleVersionId==LibraryId &&
                target.DeclaringType?.FullName=="TherzieLibrary.Localizer" && target.GetMethodBody()?.GetILAsByteArray().Length==604;
        }
        private void CheckLibrary(MethodInfo callback,Type language)
        {
            if(callback.Name!="SetupLanguagePostfix" || callback.Module.ModuleVersionId!=LibraryId ||
                callback.DeclaringType?.FullName!="TherzieLibrary.Localizer" || !Compatible(callback,false))return;
            var owner=callback.DeclaringType.GetNestedType("Owner",BindingFlags.NonPublic|BindingFlags.Public);
            if(owner==null || !callback.GetParameters().Select(x=>x.ParameterType).SequenceEqual(new[]{language,typeof(string)}))return;
            var target=AccessTools.DeclaredMethod(callback.DeclaringType,"LoadFor",new[]{owner,language,typeof(string)});
            if(LibrarySearch(target))Attach(target);
        }
        private readonly HashSet<MethodBase> candidates=new HashSet<MethodBase>();
        private void Attach(MethodInfo target)
        {
            if(target==null || !Compatible(target,false) || !candidates.Add(target) || candidates.Count>96)return;
            try { hook.Patch(target,transpiler:new HarmonyMethod(typeof(TranslationFiles),nameof(Rewrite))); }
            catch(Exception ex) { log?.LogDebug("Original language helper retained. "+ex.GetBaseException().Message); }
        }
        internal static TranslationFiles Install(MethodInfo csv,ManualLogSource log,bool shared=false)
        {
            if(csv==null || Active!=null || Environment.OSVersion.Platform!=PlatformID.Win32NT ||
               Harmony.GetPatchInfo(GetFiles)?.Owners.Count>0)return null;
            var c=new TranslationFiles(Paths.BepInExRootPath,log);
            try
            {
                if(!string.Equals(Path.GetDirectoryName(Paths.PluginPath),c.root,StringComparison.Ordinal))return null;
                try
                {
                    c.Catalog=FileCatalog.ForUnity(m=>m!=null && !(Harmony.GetPatchInfo(m)?.Owners.Count>0));
                    string trial=Environment.GetEnvironmentVariable("OATHFORGE_TRIAL");
                    if(!string.IsNullOrEmpty(trial) && Path.Combine(trial,"BepInEx")==c.root)
                    {
                        Audit=new List<KeyValuePair<string,string[]>>();
                    }
                }
                catch(Exception e)
                {
                    c.Catalog=null;
                    log.LogInfo("Keeping per-pattern scans. "+e.GetType().Name);
                }
                var setup=AccessTools.DeclaredMethod(csv.DeclaringType,"SetupLanguage",new[]{typeof(string)});
                c.hook=new Harmony(Id);
                Active=c;
                foreach(var method in new[]{csv,setup})
                {
                    if(method==null)continue;
                    var info=Harmony.GetPatchInfo(method);
                    if(info==null)continue;
                    foreach(var patch in info.Prefixes.Concat(info.Postfixes))
                    {
                        var target=patch.PatchMethod;
                        if(shared && method==setup && target!=null && target.IsStatic && target.ReturnType==typeof(void) &&
                            !ResourcePolicy.Restricted(target.Module) && target.Module.ModuleVersionId==LibraryId)
                        {
                            c.CheckLibrary(target,csv.DeclaringType);
                            continue;
                        }
                        if(target==null || ResourcePolicy.Restricted(target.Module) || !target.IsStatic || target.ReturnType!=typeof(void) ||
                            target.Name!="LoadLocalization" || target.DeclaringType?.FullName!="LocalizationManager.Localizer" ||
                            c.installed.Contains(target) ||
                            !Compatible(target,false))continue;
                        var args=target.GetParameters();
                        if(args.Length!=2 || args[0].ParameterType!=csv.DeclaringType || args[1].ParameterType!=typeof(string))continue;
                        if(Known.Contains(target.Module.ModuleVersionId)){c.Attach(target);continue;}
                        if(shared && TeleportIds.Contains(target.Module.ModuleVersionId) && SharedShape(target)){c.Attach(target);continue;}
                        if(!shared || patch.owner!="org.bepinex.helpers.LocalizationManager" ||
                            patch.priority!=400 || !SharedShape(target))continue;
                        if(target.GetMethodBody().GetILAsByteArray().Length!=271){c.Attach(target);continue;}
                        // CSV-based helpers separate directory enumeration from parsing.
                        var local=target.DeclaringType;
                        var search=AccessTools.DeclaredMethod(local,"FindExternalTranslations",Type.EmptyTypes);
                        if(search!=null && search.IsStatic && search.ReturnType==typeof(Dictionary<string,string>) &&
                            search.GetMethodBody()?.GetILAsByteArray().Length==303)c.Attach(search);
                    }
                }
                if(c.installed.Count!=0)return c;
            }
            catch(Exception e){log?.LogInfo("Keeping original localization file searches. "+e.GetBaseException().Message);}
            c.Dispose();
            return null;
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
                var expected=new[]{"get_PluginPath","GetDirectoryName","get_plugin","get_Info","get_Metadata","get_Name"};
                for(int i=0;i<expected.Length;++i)
                    if(!(body[at-9+i].operand is MethodInfo m) || m.Name!=expected[i])return body;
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
            if(c!=null && !c.disabled)
            {
                bool ok=false;
                try
                {
                    var method=MethodBase.GetMethodFromHandle(caller);
                    ok=c.installed.Contains(method) && Compatible(method,true) &&
                        !(Harmony.GetPatchInfo(GetFiles)?.Owners.Count>0);
                    if(ok && method.Module.ModuleVersionId==LibraryId)++c.libraryQueries;
                    if(ok && TeleportIds.Contains(method.Module.ModuleVersionId))++c.teleportQueries;
                }
                catch(Exception) { }
                if(ok)return c.Read(path,pattern,option);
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
            Catalog?.Clear();
            if(Valid(tree))FindCloseChangeNotification(tree);
            if(Valid(parent))FindCloseChangeNotification(parent);
            tree=parent=IntPtr.Zero;
        }
        private bool Arm()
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
        {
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
                    if(watch && results.TryGetValue(pattern,out var files))
                    {
                        var copy=(string[])files.Clone();
                        if(Unchanged()){++Hits;return copy;}
                        watch=false;
                    }
                }
                catch(Exception){disabled=true;Clear();}
            }
            string[] expected=null;
            if(watch && Catalog!=null && results.Count<48)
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
                        if(first)expected=filtered;
                        else
                        {
                            results[pattern]=(string[])filtered.Clone();
                            if(Unchanged())
                            {
                                Audit?.Add(new KeyValuePair<string,string[]>(pattern,(string[])filtered.Clone()));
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
            // Keep the original enumeration outside the catch. Preserve its I/O
            // exceptions exactly, including failures after a file system change.
            long before=Stopwatch.GetTimestamp();
            var matches=Directory.GetFiles(path,pattern,option);
            ticks+=Stopwatch.GetTimestamp()-before;
            ++Scans;
            if(expected!=null && !matches.SequenceEqual(expected,StringComparer.Ordinal))Catalog=null;
            if(watch && results.Count<48 && matches.Length<=256)
            {
                try { if(Unchanged())results[pattern]=(string[])matches.Clone(); }
                catch(Exception){disabled=true;Clear();}
            }
            return matches;
        }
        public void Dispose()
        {
            disabled=true;
            if(Active==this)Active=null;
            Clear();
            if(hook==null)return;
            try { hook.UnpatchSelf(); }
            catch(Exception e){log?.LogWarning("Localization search cleanup failed. "+e.GetBaseException().Message);}
            hook=null;
            log?.LogInfo("Localization filenames helpers="+installed.Count+" searches="+(Scans+Walks)+
                " reused="+Hits+" resets="+Resets+" scanningMs="+(ticks*1000/Stopwatch.Frequency)+
                " catalogs="+Walks+" filtered="+Indexed+" teleport="+teleportQueries+" library="+libraryQueries);
        }
    }
}
