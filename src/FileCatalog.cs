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
            foreach(string name in new[]{"NormalizeInputs","MatchesPattern","UserFiles"})
            {
                var handler=factory.GetMethod(name,BindingFlags.NonPublic|BindingFlags.Static|BindingFlags.Public);
                if(handler==null || !free(handler))return null;
            }
            if(sensitive==null || !free(sensitive) || !free(typeof(Directory).GetMethod("EnumerateFiles",
                new[]{typeof(string),typeof(string),typeof(SearchOption)})))return null;
            return Create(runtime,!(bool)sensitive.Invoke(null,null),free);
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
        internal void Clear(){paths=null;names=null;}
        internal bool Collect(string root)
        {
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
