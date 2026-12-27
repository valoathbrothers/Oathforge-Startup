// Use the compiled candidate and otherwise absent, separately compiled
// plugins. Exercise the real resolver and watched Directory.GetFiles path,
// never a plugin constructor, game method or live profile.
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using BepInEx;
using HarmonyLib;

internal static class AdaptiveLanguageTests
{
    const BindingFlags Static=BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic;
    const BindingFlags Instance=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
    static int checks;
    static void Check(bool ok,string message)
    {
        if(!ok)throw new InvalidOperationException(message);
        checks++;
    }
    static void Main(string[] args)
    {
        var outDir=Path.GetDirectoryName(args[0]);
        AppDomain.CurrentDomain.AssemblyResolve+=(sender,e)=>{
            string name=new AssemblyName(e.Name).Name+".dll";
            foreach(var directory in args.Skip(1)){
                var f=Path.Combine(directory,name);
                if(File.Exists(f))return Assembly.LoadFrom(f);
            }
            return null;
        };
        Run(args[0],outDir);
    }
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static void Run(string dll,string outDir)
    {
        // Confine ResourcePolicy to the current test process's output folder.
        typeof(Paths).GetProperty("PluginPath").GetSetMethod(true).Invoke(null,new object[]{outDir});
        var plugin=Assembly.LoadFrom(dll);
        var files=plugin.GetType("Oathforge.TranslationFiles",true);
        var site=plugin.GetType("Oathforge.TranslationCallsite",true);
        var probe=site.GetMethod("Probe",Static);
        var registration=site.GetMethod("Registration",Static);
        var sw=Stopwatch.StartNew();
        string owner="org.bepinex.helpers.LocalizationManager";
        bool Accept(string id,int priority=400,bool post=true,int before=0,int after=0)=>
            (bool)registration.Invoke(null,new object[]{id,priority,post,before,after});
        Check(Accept(owner),"Original registration");
        Check(!Accept(owner+"2") && !Accept(null),"Changed owner");
        Check(!Accept(owner,401) && !Accept(owner,post:false),"Changed priority or phase");
        Check(!Accept(owner,before:1) && !Accept(owner,after:1),"Changed order");
        Check(!AppDomain.CurrentDomain.GetAssemblies().Any(a=>a.GetType("LocalizationManager.Localizer")!=null),
            "Start without the original helper");
        Type first=null;
        foreach(var variant in new[]{"NEW","SECOND","SPLIT","BADROOT","BADMASK","BADORDER","DUPLICATE"})
        {
            var fixture=Assembly.LoadFrom(Path.Combine(outDir,"Fixture"+variant+".dll"));
            var local=fixture.GetType("LocalizationManager.Localizer",true);
            var callback=local.GetMethod("LoadLocalization",Static);
            if(first==null)first=local;
            Check(!(bool)files.GetMethod("SharedShape",Static).Invoke(null,new object[]{callback}),
                "Must be outside old size list");
            var language=fixture.GetType("Localization",true);
            MethodInfo Resolve(Type type)=>(MethodInfo)probe.Invoke(null,new object[]{callback,type});
            var result=Resolve(language);
            if(variant=="NEW" || variant=="SECOND")Check(result==callback,"New direct helper "+variant);
            else if(variant=="SPLIT")Check(result==local.GetMethod("FindExternalTranslations",Static),"Split search");
            else Check(result==null,"Original call retained "+variant);
            Check(Resolve(typeof(string))==null,"Incorrect language receiver "+variant);
            var matches=files.GetMethod("MatchesOwner",Static);
            Patch Postfix(string id)=>new Patch(new HarmonyMethod(callback){priority=400},0,id);
            bool Live(params Patch[] patches)=>(bool)matches.Invoke(null,new object[]{
                new Patches(new Patch[0],patches,new Patch[0],new Patch[0],new Patch[0]),callback});
            Check(Live(Postfix(owner)),"Authenticated registration "+variant);
            Check(!Live(Postfix(owner+"-late")) && !Live() && !Live(Postfix(owner),Postfix(owner)),
                "Registration changed, removed or duplicated "+variant);
            var originalRegistration=Postfix(owner);
            var sameMethod=Postfix(owner);
            bool Pinned(Patch ticket)
            {
                var check=files.GetMethod("SameOwner",Static);
                if(check==null)return Live(ticket);
                var actions=new Patches(new Patch[0],new[]{ticket},new Patch[0],new Patch[0],new Patch[0]);
                return (bool)check.Invoke(null,new object[]{actions,callback,originalRegistration});
            }
            Check(Pinned(originalRegistration) && !Pinned(sameMethod),"replacement with the same method and owner text "+variant);
            var rewrite=files.GetMethod("Rewrite",Static);
            Patch Editor(string name)=>new Patch(new HarmonyMethod(rewrite),0,name);
            var firstEdit=Editor("oathforge.startup.filenames");
            Patch Select(params Patch[] entries)
            {
                var hooks=new Patches(new Patch[0],new Patch[0],entries,new Patch[0],new Patch[0]);
                return (Patch)files.GetMethod("FindEdit",Static).Invoke(null,new object[]{hooks});
            }
            Check(ReferenceEquals(firstEdit,Select(firstEdit)) && !ReferenceEquals(firstEdit,Select(Editor(firstEdit.owner))),
                "preserve exact edit identity "+variant);
            Check(Select(firstEdit,Editor("foreign"))==null && Select(Editor("other"))==null && Select()==null,
                "never remove a competing edit "+variant);
            // Feed Harmony's resolved IL through the actual transpiler. Ensure
            // exactly one call changes and only its caller token is inserted.
            using(var session=(IDisposable)Activator.CreateInstance(files,Instance,null,new object[]{null,null},null))
            {
                files.GetField("Active",Static).SetValue(null,session);
                var method=result??callback;
                var original=PatchProcessor.GetOriginalInstructions(method);
                var rewritten=((System.Collections.Generic.IEnumerable<CodeInstruction>)files.GetMethod("Rewrite",Static)
                    .Invoke(null,new object[]{original,method,null})).ToArray();
                int index=Array.FindIndex(rewritten,i=>i.operand is MethodInfo m && m.DeclaringType==files && m.Name=="Search");
                if(result==null)Check(index==-1 && rewritten.Length==original.Count,"No rewrite "+variant);
                else
                {
                    Check(index>0 && rewritten.Length==original.Count+1 && Equals(rewritten[index-1].operand,method),
                        "Caller token and search "+variant);
                    var pristine=PatchProcessor.GetOriginalInstructions(method);
                    var changed=rewritten.Where((i,n)=>n!=index-1 && n!=index).ToArray();
                    var expected=pristine.Where((i,n)=>n!=index-1).ToArray();
                    Check(changed.Length==expected.Length && changed.Zip(expected,(x,y)=>x.opcode==y.opcode).All(ok=>ok),
                        "Surrounding operation retained "+variant);
                    pristine[index-4].operand="*.txt";
                    var rejected=(System.Collections.Generic.IEnumerable<CodeInstruction>)files.GetMethod("Rewrite",Static)
                        .Invoke(null,new object[]{pristine,method,null});
                    Check(rejected.Count()==pristine.Count,"Post-probe instruction change "+variant);
                }
            }
        }
        long probeTicks=sw.ElapsedTicks;
        string root=Directory.CreateDirectory(Path.Combine(outDir,"review-"+Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(root,"a"));
            Directory.CreateDirectory(Path.Combine(root,"b"));
            var one=Path.Combine(root,"a","Fixture.csv");
            File.WriteAllText(one,"one");
            File.WriteAllText(Path.Combine(root,"b","Fixture.yaml"),"two");
            File.WriteAllText(Path.Combine(root,"Other.csv"),"other");
            var entryType=files.GetNestedType("Adaptation",BindingFlags.NonPublic);
            object Entry(string key)
            {
                object x=Activator.CreateInstance(entryType,true);
                entryType.GetField("Key",Instance).SetValue(x,key);
                return x;
            }
            var a=Entry("language.one");
            var b=Entry("language.two");
            int Hits(object entry)=>(int)entryType.GetField("Hits",Instance).GetValue(entry);
            string Text(string[] paths)=>(string)first.GetMethod("Translate",Static).Invoke(null,new object[]{paths});
            var read=files.GetMethod("ReadScoped",Instance);
            using(var session=(IDisposable)Activator.CreateInstance(files,Instance,null,new object[]{root,null},null))
            {
                string[] Read(object entry)=>(string[])read.Invoke(session,new object[]{root,"Fixture.*",SearchOption.AllDirectories,entry});
                string[] Original()=>Directory.GetFiles(root,"Fixture.*",SearchOption.AllDirectories);
                var initial=Original();
                var answer=Read(a);
                Check(initial.Length==2 && answer.SequenceEqual(initial) && Hits(a)==0,"Original first result");
                answer[0]="changed by caller";
                Check(Read(a).SequenceEqual(initial) && Hits(a)==1,"Order and caller mutation");
                Check(Read(b).SequenceEqual(initial) && Hits(b)==0,"Second caller independent first search");
                Check(Read(b).SequenceEqual(initial) && Hits(b)==1,"Second caller independent hit");
                int Eligible(object entry)=>(int)entryType.GetField("Eligible",Instance).GetValue(entry);
                Check(Eligible(a)==1 && Eligible(b)==1,"Each caller needs a first native query");
                ((System.Collections.IDictionary)files.GetField("adaptiveResults",Instance).GetValue(session)).Clear();
                Check(Read(a).SequenceEqual(initial) && Hits(a)==1 && Eligible(a)==2,"Lost reuse remains visible");
                File.WriteAllText(one,"updated");
                Check(Text(Read(a))==Text(Original()) && Text(Read(b)).Contains("updated"),"Translation reads stay live");
                var next=Path.Combine(root,"Fixture.json");
                File.WriteAllText(next,"three");
                Check(Read(a).SequenceEqual(Original()) && Read(b).SequenceEqual(Original()),"Insertion invalidates both");
                File.Delete(next);
                Check(Read(a).SequenceEqual(Original()) && Read(b).SequenceEqual(Original()),"Removal invalidates both");
                Exception expected=null,actual=null;
                string invalid="Fixture\0.*";
                try{Directory.GetFiles(root,invalid,SearchOption.AllDirectories);}
                catch(Exception e){expected=e;}
                try{read.Invoke(session,new object[]{root,invalid,SearchOption.AllDirectories,a});}
                catch(TargetInvocationException e){actual=e.InnerException;}
                Check(expected!=null && actual?.GetType()==expected.GetType() &&
                    (bool)entryType.GetField("Retired",Instance).GetValue(a),"Original exception retires caller");
                int previous=Hits(b);
                Check(Read(b).SequenceEqual(Original()) && Hits(b)==previous+1,"Malformed caller leaves second cache intact");
                files.GetField("fileHooksUnchanged",Instance).SetValue(session,(Func<bool>)(()=>false));
                int before=Hits(b);
                Check(Read(b).SequenceEqual(Original()) && Hits(b)==before,"Late file hook");
            }
        }
        finally{Directory.Delete(root,true);}
        Console.WriteLine("Adaptive language checks passed {0} ({1:F2} ms including 7 plugin loads, {2} ms total)",
            checks,probeTicks*1000.0/Stopwatch.Frequency,sw.ElapsedMilliseconds);
    }
}
