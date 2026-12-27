using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;

namespace Oathforge
{
    // The verified Unity runtime implements Directory.GetFiles with a shared
    // managed walker and the public FileSystemName matcher. Filter the very
    // same ordered file list. Unsupported runtimes retain separate searches.
    internal sealed class FileCatalog
    {
        private readonly Func<string,string> translate;
        private readonly Func<string,string,bool,bool> match;
        private readonly bool ignoreCase;
        private string[] paths,names;
        private string[] pending;
        private string pendingRoot;
        internal bool Joint;
        internal int Combined;
        private string combinedRoot;
        private bool checkedOrder;
        internal bool VerifiedOrder{get;private set;}
        internal int OrderChecks,OrderMismatches;
        // Restrict this shortcut to the exact reviewed Unity traversal. An
        // ordinary pattern must have agreed first. Compare every ordered full
        // name in a new native walk before reusing any multi-match result.
        internal bool ConfirmOrder(string root,bool sameQuery)
        {
            if(checkedOrder || !Joint || paths==null || paths.Length<2 || root==null ||
               combinedRoot!=root || !Ready)return false;
            checkedOrder=true;
            ++OrderChecks;
            try
            {
                if(sameQuery && SameOrder(paths,Directory.EnumerateFiles(root,"*",SearchOption.AllDirectories)))
                    return VerifiedOrder=true;
            }
            catch(Exception){}
            ++OrderMismatches;
            return false;
        }
        internal static bool SameOrder(string[] snapshot,IEnumerable<string> current)
        {
            if(snapshot==null || current==null)return false;
            int i=0;
            foreach(var entry in current)
            {
                if(i>=snapshot.Length || entry==null || !string.Equals(entry,snapshot[i],StringComparison.Ordinal))return false;
                ++i;
            }
            return i==snapshot.Length;
        }
        internal FileCatalog(Func<string,string> translate,Func<string,string,bool,bool> match,bool ignoreCase)
        {
            this.translate=translate;
            this.match=match;
            this.ignoreCase=ignoreCase;
        }

        internal static FileCatalog ForUnity(Func<MethodBase,bool> free)
        {
            var runtime=typeof(Directory).Assembly;
            if(Environment.OSVersion.Platform!=PlatformID.Win32NT ||
                runtime.ManifestModule.ModuleVersionId!=new Guid("b614edc3-7372-4a61-a1d1-a1bf528f0724"))return null;
            var path=runtime.GetType("System.IO.PathInternal",true);
            var sensitive=path.GetMethod("get_IsCaseSensitive",BindingFlags.Static|BindingFlags.NonPublic|BindingFlags.Public);
            var factory=runtime.GetType("System.IO.Enumeration.FileSystemEnumerableFactory",true);
            foreach(string name in new[]{"NormalizeInputs","MatchesPattern","UserFiles","FileSystemInfos"})
            {
                var handler=factory.GetMethod(name,BindingFlags.NonPublic|BindingFlags.Static|BindingFlags.Public);
                if(handler==null || !free(handler))return null;
            }
            if(!free(typeof(Path).GetMethod("GetFileName",new[]{typeof(string)})) ||
               !free(typeof(Path).GetMethod("GetFullPath",new[]{typeof(string)})))return null;
            if(sensitive==null || !free(sensitive) || !free(typeof(Directory).GetMethod("EnumerateFiles",
                new[]{typeof(string),typeof(string),typeof(SearchOption)})))return null;
            var result=Create(runtime,!(bool)sensitive.Invoke(null,null),free);
            if(result!=null){
                // These are all the additional public file methods used by the
                // checked, non-recursive walk. Recheck them with the other APIs.
                result.Joint=free(typeof(DirectoryInfo).GetMethod("EnumerateFileSystemInfos",
                        new[]{typeof(string),typeof(SearchOption)})) &&
                    free(typeof(FileSystemInfo).GetProperty("Attributes").GetGetMethod()) &&
                    free(typeof(FileInfo).GetProperty("FullName").GetGetMethod()) &&
                    free(typeof(DirectoryInfo).GetProperty("FullName").GetGetMethod()) &&
                    free(typeof(DirectoryInfo).GetConstructor(new[]{typeof(string)}));
            }
            return result;
        }

        internal static FileCatalog Create(Assembly runtime,bool ignoreCase,Func<MethodBase,bool> free)
        {
            var files=runtime.GetType("System.IO.Enumeration.FileSystemName",true);
            var convert=typeof(string).GetMethods(BindingFlags.Static|BindingFlags.Public)
                .Single(m=>m.Name=="op_Implicit" && m.ReturnType.Name=="ReadOnlySpan`1" &&
                       m.GetParameters().Length==1 && m.GetParameters()[0].ParameterType==typeof(string));
            var to=files.GetMethod("TranslateWin32Expression",new[]{typeof(string)});
            var matches=files.GetMethod("MatchesWin32Expression",new[]{convert.ReturnType,convert.ReturnType,typeof(bool)});
            if(!files.IsPublic || to==null || matches==null || !free(convert) || !free(to) || !free(matches))return null;
            // The desktop test compiler targets the earlier framework. Bind the
            // public string -> ReadOnlySpan<char> conversions on the loaded runtime.
            var bridge=new DynamicMethod("MatchLocalizationName",typeof(bool),
                new[]{typeof(string),typeof(string),typeof(bool)},typeof(FileCatalog),false);
            var il=bridge.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Call,convert);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Call,convert);
            il.Emit(OpCodes.Ldarg_2);
            il.Emit(OpCodes.Call,matches);
            il.Emit(OpCodes.Ret);
            return new FileCatalog((Func<string,string>)to.CreateDelegate(typeof(Func<string,string>)),
                (Func<string,string,bool,bool>)bridge.CreateDelegate(typeof(Func<string,string,bool,bool>)),ignoreCase);
        }

        internal bool Ready=>paths!=null;
        internal void Clear()
        {
            paths=null;names=null;pending=null;pendingRoot=null;
            combinedRoot=null;checkedOrder=VerifiedOrder=false;
        }

        // Decode only names during the existing topology check. Never recurse
        // through a link. The caller has already armed both change monitors.
        // Run GetFiles for the first query and again for the first multiple match.
        internal bool CheckTree(string root)
        {
            Clear();
            if(!Joint || string.IsNullOrEmpty(root) || Path.GetFullPath(root)!=root)return false;
            int directories=2048,remaining=2*1024*1024;
            var queue=new Queue<DirectoryInfo>();
            var entries=new List<string>();
            queue.Enqueue(new DirectoryInfo(root));
            while(queue.Count>0){
                var current=queue.Dequeue();
                if((current.Attributes&(FileAttributes.Directory|FileAttributes.ReparsePoint))!=FileAttributes.Directory)
                    return false;
                foreach(var entry in current.EnumerateFileSystemInfos("*",SearchOption.TopDirectoryOnly)){
                    var state=entry.Attributes;
                    if((state&FileAttributes.ReparsePoint)!=0)return false;
                    if((state&FileAttributes.Directory)!=0){
                        if(--directories<0 || !(entry is DirectoryInfo child))return false;
                        queue.Enqueue(child);
                    }else{
                        if(!(entry is FileInfo))return false;
                        var path=entry.FullName;
                        remaining-=path.Length;
                        if(remaining<0 || entries.Count>=8192)return false;
                        entries.Add(path);
                    }
                }
            }
            pending=entries.ToArray();pendingRoot=root;
            return true;
        }
        internal bool Collect(string root)
        {
            if(Joint && pending!=null && pendingRoot==root){
                var complete=pending;
                Clear();
                names=complete.Select(Path.GetFileName).ToArray();
                paths=complete;combinedRoot=root;
                ++Combined;
                return true;
            }
            Clear();
            var list=new List<string>();
            int left=2*1024*1024;
            foreach(string path in Directory.EnumerateFiles(root,"*",SearchOption.AllDirectories))
            {
                left-=path.Length;
                if(left<0 || list.Count>=8192)return false;
                list.Add(path);
            }
            names=list.Select(Path.GetFileName).ToArray();
            paths=list.ToArray();
            return true;
        }
        internal string[] Select(string pattern)
        {
            if(!Ready || string.IsNullOrEmpty(pattern) || pattern.Length<3 || pattern.Length>=128 ||
               !pattern.EndsWith(".*",StringComparison.Ordinal) || pattern.IndexOf('*')!=pattern.Length-1 ||
               pattern.IndexOfAny(new[]{'\\','/',':','?','<','>','"','|','\0'})>=0)return null;
            string normalized=translate(pattern);
            var result=new List<string>();
            for(int i=0;i<paths.Length;i++)
            {
                if(!match(normalized,names[i],ignoreCase))continue;
                if(result.Count==256)return null;
                result.Add(paths[i]);
            }
            return result.ToArray();
        }
    }
}
