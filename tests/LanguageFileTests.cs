// Validate the compiled language search behavior on synthetic names only.
// These tests never enumerate or open a real loader, profile or save directory.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

internal static class LanguageFileTests
{
    const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    static int checks;
    static Type files;
    static MethodInfo read;
    static void Check(bool ok,string why)
    {
        if(!ok)throw new InvalidOperationException(why);
        checks++;
    }
    static object Field(object x,string name)=>files.GetField(name,Members).GetValue(x);
    static int Count(object x,string name)=>(int)Field(x,name);
    static IDisposable Session(string path)=>(IDisposable)Activator.CreateInstance(files,Members,null,new object[]{path,null},null);
    static void Installation()
    {
        var active=files.GetField("Active",BindingFlags.Static|BindingFlags.NonPublic);
        var target=typeof(LanguageFileTests).GetMethod("Installation",BindingFlags.Static|BindingFlags.NonPublic);
        var attach=files.GetMethod("TryAttach",Members);
        foreach(string scenario in new[]{"valid","mismatch","throwBefore","throwAfter","foreign","lostOwner","failedCheck","failedRollback"})
        using(var session=Session(null))
        {
            var installed=(HashSet<MethodBase>)Field(session,"installed");
            active.SetValue(null,session);
            int attempts=0,removed=0;
            Action patch=()=>{
                ++attempts;
                if(scenario=="throwBefore")throw new InvalidOperationException();
                if(scenario!="mismatch")installed.Add(target);
                if(scenario=="throwAfter")throw new InvalidOperationException();
                if(scenario=="lostOwner")active.SetValue(null,null);
            };
            Func<bool> compatible=()=>{
                if(scenario=="failedCheck")throw new InvalidOperationException();
                return scenario!="foreign" && scenario!="failedRollback";
            };
            Action rollback=()=>{
                ++removed;
                if(scenario=="failedRollback")throw new InvalidOperationException();
            };
            attach.Invoke(session,new object[]{target,patch,compatible,rollback});
            Check(attempts==1 && removed==(scenario=="valid"?0:1),"Scoped rollback "+scenario);
            Check(installed.Contains(target)==(scenario=="valid"),"Installation ledger "+scenario);
            Check((bool)Field(session,"disabled")== (scenario=="failedRollback"),"Rollback failure "+scenario);
        }
        Check(active.GetValue(null)==null,"Installation context released");
    }
    static void Lifetime()
    {
        var rows=files.Assembly.GetType("Oathforge.TranslationRows",true);
        var active=rows.GetField("Active",BindingFlags.Static|BindingFlags.NonPublic);
        var fileOwner=files.GetField("Active",BindingFlags.Static|BindingFlags.NonPublic);
        using(var instance=(IDisposable)Activator.CreateInstance(rows,Members,null,new object[]{null,true},null))
        using(var search=Session(null))
        {
            bool Open()=>(bool)rows.GetProperty("InWindow",Members).GetValue(instance);
            Check(!Open(),"No early translation owner");
            active.SetValue(null,instance);
            fileOwner.SetValue(null,search);
            rows.GetField("files",Members).SetValue(instance,search);
            files.GetField("session",Members).SetValue(search,instance);
            Check(Open(),"Early translation owner");
            Check(!(bool)rows.GetMethod("EnterScene",Members).Invoke(instance,null),"Missing scene marker");
            active.SetValue(null,null);
            Check(!Open(),"An invalidated owner cannot reuse filenames");
            active.SetValue(null,instance);
            instance.Dispose();
            Check(!Open() && fileOwner.GetValue(null)==null && Field(search,"session")==null &&
                (bool)Field(search,"disabled"),"Both contexts retired");
        }
    }
    static string[] Compare(object x,string root,string pattern="Example.*",SearchOption option=SearchOption.AllDirectories)
    {
        string[] want=Directory.GetFiles(root,pattern,option);
        string[] seen=(string[])read.Invoke(x,new object[]{root,pattern,option});
        Check(want.SequenceEqual(seen,StringComparer.Ordinal),"Search order or membership changed: "+pattern);
        return seen;
    }
    static void Test(string folder)
    {
        string root=Directory.CreateDirectory(Path.Combine(folder,"Root")).FullName;
        string sub=Directory.CreateDirectory(Path.Combine(root,"Nested")).FullName;
        string a=Path.Combine(root,"Example.yaml"),b=Path.Combine(sub,"Example.JSON");
        string c=Path.Combine(sub,"Example.fr.yml"), renamed=Path.Combine(sub,"Second.yml");
        string extra=Path.Combine(root,"Override");
        File.WriteAllText(a,"one");
        File.WriteAllText(b,"two");
        using(var x=Session(root))
        {
            string[] first=Compare(x,root);
            Check(first.Length==2 && Count(x,"Scans")==1,"Initial search");
            first[0]="changed by caller";
            string[] second=Compare(x,root);
            Check(Count(x,"Hits")==1 && !ReferenceEquals(first,second),"Repeat must be a fresh array");
            File.WriteAllText(a,"live replacement");
            Check(File.ReadAllText(Compare(x,root).Single(p=>p==a))=="live replacement","File contents remain live");
            Compare(x,root,"Missing.*");
            Compare(x,root,"Missing.*");
            File.WriteAllText(c,"three");
            Check(Compare(x,root).Length==3,"Addition");
            File.Move(c,renamed);
            Check(Compare(x,root).Length==2 && Compare(x,root,"Second.*").Length==1,"Rename");
            File.Delete(b);
            Check(Compare(x,root).Length==1,"Removal");
            Directory.CreateDirectory(extra);
            File.WriteAllText(Path.Combine(extra,"Example.txt"),"new");
            Check(Compare(x,root).Length==2,"New directory");
            Check(Count(x,"Resets")>=4,"Watch notifications");
            int before=Count(x,"Hits");
            for(int i=0;i<2;i++)
            {
                Compare(x,root,"Example.*",SearchOption.TopDirectoryOnly);
                Compare(x,root,"*.yaml");
                Compare(x,root,"Ex?mple.*");
                Compare(x,root,"Example.yaml");
                Compare(x,sub,"Second.*");
            }
            Check(Count(x,"Hits")==before,"Unsupported paths or patterns were reused");
            x.Dispose();
            File.WriteAllText(b,"four");
            Compare(x,root);
            Compare(x,root);
            Check(Count(x,"Hits")==before && (bool)Field(x,"disabled"),"Disposed session should stay inactive");
        }
        using(var x=Session(root))
        {
            Compare(x,root);
            for(int i=0;i<8;i++)
            {
                File.WriteAllText(Path.Combine(sub,"Example."+i),"test");
                Compare(x,root);
            }
            Check((bool)Field(x,"disabled"),"Repeated changes must return to regular searches");
            int scans=Count(x,"Scans");
            Compare(x,root);
            Check(Count(x,"Scans")==scans+1,"Fallback after repeated changes");
        }
        using(var x=Session(root))
        {
            Compare(x,root);
            Directory.Move(root,Path.Combine(folder,"Old"));
            Directory.CreateDirectory(root);
            Check(Compare(x,root).Length==0,"Root was replaced");
            Directory.Delete(root);
            try
            {
                read.Invoke(x,new object[]{root,"Example.*",SearchOption.AllDirectories});
                throw new Exception("Exception suppressed");
            }
            catch(TargetInvocationException e){Check(e.InnerException is DirectoryNotFoundException,"Preserve file API failures");}
        }
    }
    // Use a narrow, predictable predicate for the test data. The live Unity
    // matcher's results are checked independently against its own GetFiles.
    static void WithCatalog(string folder)
    {
        string root=Directory.CreateDirectory(Path.Combine(folder,"Catalog")).FullName;
        string child=Directory.CreateDirectory(Path.Combine(root,"Nested")).FullName;
        string first=Path.Combine(root,"Example.yaml"),other=Path.Combine(child,"Extra.json");
        File.WriteAllText(first,"alpha");
        File.WriteAllText(other,"beta");
        foreach(bool throws in new[]{true,false})
        using(var x=Session(root))
        {
            bool conflict=false;
            Func<bool> stable=()=>
            {
                if(conflict && throws)throw new InvalidOperationException();
                return !conflict;
            };
            files.GetField("fileHooksUnchanged",Members).SetValue(x,stable);
            Compare(x,root);
            Compare(x,root);
            Check(Count(x,"Hits")==1,"Pre-conflict reuse");
            conflict=true;
            Compare(x,root);
            conflict=false;
            Compare(x,root);
            Check((bool)Field(x,"disabled") && Count(x,"Scans")==3 && Count(x,"Hits")==1,
                "Later hooks or failed checks must disable reuse permanently");
        }
        var field=files.GetField("Catalog",Members);
        Func<string,string> translate=s=>s.Substring(0,s.Length-1);
        Func<string,string,bool,bool> match=(prefix,name,ignore)=>name.StartsWith(prefix,
            ignore?StringComparison.OrdinalIgnoreCase:StringComparison.Ordinal);
        using(var x=Session(root))
        {
            var catalog=Activator.CreateInstance(field.FieldType,Members,null,
                new object[]{translate,match,true},null);
            field.SetValue(x,catalog);
            Compare(x,root);
            Check(Count(x,"Walks")==1 && Count(x,"Scans")==1,"First catalog must be cross-checked");
            var value=Compare(x,root,"Extra.*");
            Check(Count(x,"Indexed")==1 && value.Length==1,"First filtered lookup");
            value[0]="caller";
            Check(Compare(x,root,"Extra.*").Single()==other,"Return filtered arrays by value");
            Compare(x,root,"Missing.*");
            File.WriteAllText(Path.Combine(root,"Missing.json"),"gamma");
            Check(Compare(x,root,"Missing.*").Length==1 && Count(x,"Walks")==2,"Negative result invalidated");
            File.Delete(other);
            Compare(x,root,"Extra.*");
            Check(Count(x,"Walks")==3,"Deleted entry invalidated");
            var select=field.FieldType.GetMethod("Select",Members);
            foreach(string pattern in new[]{"*",null,"","../Example.*","*.yaml","Ex?mple.*",
                "Example:\u0000.*","x<y.*","x|y.*","a\\b.*","a"+new string('b',130)+".*"})
                Check(select.Invoke(catalog,new object[]{pattern})==null,"Ambiguous selector");
        }
        using(var x=Session(root))
        {
            // Simulate a runtime mismatch. The first answer must remain the
            // unmodified platform result and filtered lookups must stop.
            Func<string,string,bool,bool> never=(p,n,c)=>false;
            field.SetValue(x,Activator.CreateInstance(field.FieldType,Members,null,new object[]{translate,never,true},null));
            Check(Compare(x,root).Single()==first && field.GetValue(x)==null,"Failed full check");
            Check((bool)Field(x,"disabled") && ((System.Collections.IDictionary)Field(x,"results")).Count==0,
                "A failed comparison invalidates all derived answers");
            Compare(x,root,"Missing.*");
            Check(Count(x,"Indexed")==0 && Count(x,"Scans")==2,"Failed filter remains disabled");
        }
        using(var x=Session(root))
        {
            Func<string,string> fail=s=>{throw new NotSupportedException();};
            field.SetValue(x,Activator.CreateInstance(field.FieldType,Members,null,new object[]{fail,match,true},null));
            Check(Compare(x,root).Single()==first && field.GetValue(x)==null,"Unexpected matcher exception");
        }
    }
    static void JointWalk(string folder)
    {
        string root=Directory.CreateDirectory(Path.Combine(folder,"Joint")).FullName;
        var alphabet=Directory.CreateDirectory(Path.Combine(root,"a")).FullName;
        var nested=Directory.CreateDirectory(Path.Combine(alphabet,"deep")).FullName;
        var extra=Directory.CreateDirectory(Path.Combine(root,"z")).FullName;
        foreach(var dir in new[]{root,alphabet,nested,extra})
            File.WriteAllText(Path.Combine(dir,"Multi.json"),"data");
        var only=Path.Combine(nested,"Only.json");
        File.WriteAllText(only,"one");
        var hidden=Path.Combine(extra,"Hidden.yml");
        File.WriteAllText(hidden,"test");File.SetAttributes(hidden,FileAttributes.Hidden);
        var member=files.GetField("Catalog",Members);
        var type=member.FieldType;
        var order=type.GetMethod("SameOrder",Members|BindingFlags.Static);
        var list=new[]{"a","b","z"};
        bool Same(string[] other)=>(bool)order.Invoke(null,new object[]{list,other});
        Check(Same(new[]{"a","b","z"}),"full traversal");
        Check(!Same(new[]{"a","b","Z"}),"case changed");
        Check(!Same(new[]{"a","z","b"}),"different order");
        Check(!Same(new[]{"a","b","a"}),"replaced name");
        Check(!Same(new[]{"a","b"}),"short list");
        Check(!Same(new[]{"a","b","z","x"}),"new name");
        Check(!Same(new[]{"a",null,"z"}),"null name");
        Check(!Same(null),"absent evidence");
        Func<string,string> translate=p=>p.Substring(0,p.Length-1);
        Func<string,string,bool,bool> match=(prefix,name,ignore)=>name.StartsWith(prefix,
            ignore?StringComparison.OrdinalIgnoreCase:StringComparison.Ordinal);
        object Catalog(){
            var c=Activator.CreateInstance(type,Members,null,new object[]{translate,match,true},null);
            type.GetField("Joint",Members).SetValue(c,true);
            return c;
        }
        using(var session=Session(root)){
            var c=Catalog();member.SetValue(session,c);
            Compare(session,root,"Absent.*");
            var detect=type.GetMethod("ConfirmOrder",Members);
            bool Verified()=>(bool)type.GetProperty("VerifiedOrder",Members).GetValue(c);
            Check(!(bool)detect.Invoke(c,new object[]{root+"a",true}) && !Verified(),"unrelated root");
            Check(!(bool)detect.Invoke(c,new object[]{root,false}) && !Verified(),"observer order rejected");
            Check(!(bool)detect.Invoke(c,new object[]{root,true}) && !Verified(),"no second chance in snapshot");
            Compare(session,root,"Multi.*");
            Check(Count(session,"Scans")==2 && Count(session,"Multi")==0,"ambiguous stays on direct path");
        }
        using(var session=Session(root)){
            var c=Catalog();member.SetValue(session,c);
            files.GetField("fileHooksUnchanged",Members).SetValue(session,(Func<bool>)(()=>true));
            Compare(session,root,"Absent.*");
            // Match the actual order from this system for the positive case.
            var observed=Directory.EnumerateFiles(root,"*",SearchOption.AllDirectories).ToArray();
            type.GetField("paths",Members).SetValue(c,observed);
            type.GetField("names",Members).SetValue(c,observed.Select(Path.GetFileName).ToArray());
            Check(Compare(session,root,"Multi.*").Length==4 && Count(session,"Scans")==2,"one real ambiguous walk");
            Check((bool)type.GetProperty("VerifiedOrder",Members).GetValue(c),"no match without full order proof");
            var viaIndex=Compare(session,root,"mUlTi.*");
            Check(viaIndex.Length==4 && Count(session,"Multi")==1 && Count(session,"Scans")==2,"verified multiple choice");
            viaIndex[0]="changed";
            Check(Compare(session,root,"mUlTi.*").Length==4,"copy of verified result");
            File.WriteAllText(Path.Combine(extra,"Multi.yml"),"new");
            Check(Compare(session,root,"Multi.*").Length==5,"new member invalidates ordered result");
            Check(Count(session,"Scans")==3,"new membership always rescanned");
            File.Delete(Path.Combine(extra,"Multi.yml"));
        }
        using(var session=Session(root)){
            var c=Catalog();member.SetValue(session,c);
            // Force an exception in the unmodified search after gathering names.
            Exception reference=null,observed=null;
            const string invalid="X\0.*";
            try{Directory.GetFiles(root,invalid,SearchOption.AllDirectories);}
            catch(Exception e){reference=e;}
            try{read.Invoke(session,new object[]{root,invalid,SearchOption.AllDirectories});}
            catch(TargetInvocationException e){observed=e.InnerException;}
            Check(reference!=null && observed?.GetType()==reference.GetType(),"Original exception is preserved");
            Check(Count(session,"Walks")==1 && (bool)Field(session,"disabled") &&
                !(bool)type.GetProperty("Ready",Members).GetValue(c),"Failed first search retires the index");
            Check(Compare(session,root,"Only.*").Single()==only && Count(session,"Indexed")==0,"Use the original after failure");
        }
        using(var session=Session(root)){
            var c=Catalog();member.SetValue(session,c);
            Compare(session,root,"Absent.*");Compare(session,root,"Only.*");
            // Earlier answers must disappear after a subsequent mismatch.
            Func<string,string,bool,bool> all=(prefix,name,ignore)=>true;
            var fake=Activator.CreateInstance(type,Members,null,new object[]{translate,all,true},null);
            type.GetField("Joint",Members).SetValue(fake,true);
            member.SetValue(session,fake);
            Compare(session,root,"Multi.*");
            Check((bool)Field(session,"disabled") && ((System.Collections.IDictionary)Field(session,"results")).Count==0,
                "A mismatch retires earlier successful queries");
            Compare(session,root,"Only.*");
            Check(Count(session,"Hits")==0,"Previously cached arrays were discarded");
        }
        using(var session=Session(root)){
            var c=Catalog();member.SetValue(session,c);
            Compare(session,root,"Absent.*");
            Check(Count(session,"Walks")==1 && Count(session,"Scans")==1 &&
                (int)type.GetField("Combined",Members).GetValue(c)==1,"The first query must still use GetFiles");
            Check(Compare(session,root,"Only.*").Single()==only,"Single match from a nested child");
            Check(Compare(session,root,"Hidden.*").Single()==hidden,"Hidden file in the same search");
            Check(Count(session,"Indexed")==2,"Indexed single files");
            Check(Compare(session,root,"Multi.*").Length==4 && Count(session,"Scans")==2,
                  "The original call decides order for multiple matches");
            var values=Compare(session,root,"Multi.*");values[0]="mutated";
            Check(Compare(session,root,"Multi.*").Length==4,"Input array independence");
            Check(!(bool)Field(session,"disabled"),"Different order after original multi-match");
            var moved=Path.Combine(nested,"Later.json");File.Move(only,moved);
            Check(Compare(session,root,"Only.*").Length==0,"Rename invalidates positive result");
            Check(Compare(session,root,"Later.*").Single()==moved,"New path after rename");
            File.WriteAllText(Path.Combine(extra,"Absent.yml"),"added");
            Check(Compare(session,root,"Absent.*").Length==1,"Refresh negative match");
            Directory.Move(nested,Path.Combine(extra,"renamed"));
            Check(Compare(session,root,"Later.*").Single()!=moved,"Refresh nested path");
            Compare(session,root,"Multi.*",SearchOption.TopDirectoryOnly);
            Check(Count(session,"Resets")>=3,"Re-arm on edits");
        }
        using(var session=Session(root)){
            var c=Catalog();member.SetValue(session,c);
            Compare(session,root,"Absent.*");
            var clear=files.GetMethod("Clear",Members);
            clear.Invoke(session,null);
            foreach(var name in new[]{"paths","names","pending","pendingRoot"})
                Check(type.GetField(name,Members).GetValue(c)==null,"Clear "+name);
            files.GetField("fileHooksUnchanged",Members).SetValue(session,(Func<bool>)(()=>false));
            Compare(session,root,"Multi.*");
            Check((bool)Field(session,"disabled"),"A new file hook disables combined scans");
            Check(!(bool)type.GetMethod("CheckTree",Members).Invoke(c,new object[]{root+Path.DirectorySeparatorChar+"."}),
                "Reject noncanonical path");
        }
    }
    // Exercise the actual compiled session with a metadata predicate. Nothing
    // here patches a framework method or starts the game. The original split
    // returning altered rows must not poison later reads of identical input.
    static void ChangedReaders()
    {
        var type=files.Assembly.GetType("Oathforge.TranslationRows",true);
        var methods=(MethodBase[])type.GetField("readerMethods",BindingFlags.NonPublic|BindingFlags.Static).GetValue(null);
        var baseline=new MethodBase[]{typeof(StringReader).GetConstructor(new[]{typeof(string)}),
            typeof(StringReader).GetMethod("Read",Type.EmptyTypes),typeof(StringReader).GetMethod("ReadLine",Type.EmptyTypes),
            typeof(StringReader).GetMethod("Peek",Type.EmptyTypes)};
        Check(baseline.SequenceEqual(methods),"Reader surface");
        foreach(var changed in baseline)
        foreach(int phase in new[]{1,2,3})
        {
            var context=Activator.CreateInstance(type,Members,null,new object[]{null,false},null);
            bool changedNow=false;
            Func<MethodBase,bool> unchanged=m=>{
                if(!changedNow || m!=changed)return true;
                if(phase==3)throw new InvalidOperationException("metadata changed");
                return false;
            };
            bool Open()=> (bool)type.GetMethod("Readers",Members).Invoke(context,new object[]{unchanged});
            object Find(string key)=>type.GetMethod("Find",Members).Invoke(context,new object[]{key});
            void Store(string value,string key)=>type.GetMethod("Remember",Members).Invoke(context,new object[]{
                new List<List<string>>{new List<string>{value}},key});
            var table=(System.Collections.IDictionary)type.GetField("byLength",Members).GetValue(context);
            Check(Open(),"Initially eligible");
            Store("first","same");
            Check(Find("same")!=null && table.Count==1,"First parse");
            if(phase==2)Check(Open() && Find("uncached")==null,"Clean lookup before a changed split");
            changedNow=true;
            Check(!Open() && table.Count==0,"Sticky fallback and clear");
            Check(Find("same")==null,"Old result leaked");
            Store("changed","uncached");
            Check(table.Count==0,"Changed result stored");
            changedNow=false;
            Check(!Open(),"Invalidated session reused after unpatch");
            Store("bad","same");
            Check(Find("same")==null && Find("uncached")==null,"Wrong rows after unpatch");
        }
    }
    static void Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve+=(sender,ev)=>{
            string name=new AssemblyName(ev.Name).Name+".dll";
            if(Path.GetFileName(name)!=name)return null;
            foreach(var root in args.Skip(1)){
                string path=Path.Combine(root,name);
                if(File.Exists(path))return Assembly.LoadFrom(path);
            }
            return null;
        };
        var refs=new[]{Assembly.LoadFrom(Path.Combine(args[1],"BepInEx.dll")),
            Assembly.LoadFrom(Path.Combine(args[1],"0Harmony.dll"))};
        AppDomain.CurrentDomain.AssemblyResolve+=(sender,ev)=>refs.FirstOrDefault(x=>x.FullName==ev.Name);
        files=Assembly.LoadFrom(args[0]).GetType("Oathforge.TranslationFiles",true);
        read=files.GetMethod("Read",Members);
        ChangedReaders();
        Installation();
        Lifetime();
        if(Environment.OSVersion.Platform!=PlatformID.Win32NT)
        {
            Console.WriteLine("Windows directory notification tests require a Windows host.");
            return;
        }
        string parent=Path.GetDirectoryName(Path.GetFullPath(args[0]));
        string folder=Path.Combine(parent,"TestLanguages-"+Guid.NewGuid().ToString("N"));
        if(Directory.Exists(folder) || File.Exists(folder))throw new IOException("Scratch directory is already in use");
        Directory.CreateDirectory(folder);
        try { Test(folder); WithCatalog(folder); JointWalk(folder); }
        finally
        {
            if(Path.GetDirectoryName(Path.GetFullPath(folder))==parent &&
                (File.GetAttributes(folder)&FileAttributes.ReparsePoint)==0)
                Directory.Delete(folder,true);
        }
        Console.WriteLine("Compiled language file checks passed "+checks);
    }
}
