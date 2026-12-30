using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

// Check every lead and short fallback in the compiled plugin. Create only
// synthetic loader records. No plugin directory, running client or profile.
internal static class ReadPlanTests
{
    const BindingFlags All=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    const BindingFlags Static=BindingFlags.Static|BindingFlags.NonPublic|BindingFlags.Public;
    static Type item,metadata,process,dependency,table,group,plan;
    static MethodInfo start,before;
    static int checks;
    static void Check(bool ok)
    {
        if(!ok)throw new Exception("Read group check "+(checks+1));
        checks++;
    }
    static object Get(object o,string name)=>o.GetType().GetField(name,All).GetValue(o);
    static void Set(object o,string name,object value)=>o.GetType().GetProperty(name,All).SetValue(o,value);
    static object Data(string id,string version)
    {
        var p=Activator.CreateInstance(item,true);
        Set(p,"Metadata",Activator.CreateInstance(metadata,new object[]{id,"Example",version}));
        Set(p,"Processes",Array.CreateInstance(process,0));
        Set(p,"Dependencies",Array.CreateInstance(dependency,0));
        return p;
    }
    static bool Before(IDictionary infos,string[] order,string[] seen,string[] ids,string[] versions)
    {
        var record=Activator.CreateInstance(plan,All,null,new object[]{infos,new Dictionary<string,string>(),order},null);
        return (bool)before.Invoke(record,new object[]{seen,ids,versions});
    }
    static void Exercise(object g)
    {
        var ids=(string[])Get(g,"Ids");
        var versions=(string[])Get(g,"Versions");
        var first=(string)Get(g,"First");
        var reads=(Array)Get(g,"Reads");
        Check(ids.Length==versions.Length && ids.Length>0 && reads.Length>0);
        Check(first.EndsWith(" "+versions[0]+"] ("+ids[0]+")",StringComparison.Ordinal));
        Check((bool)start.Invoke(null,new object[]{first}));
        Check(!(bool)start.Invoke(null,new object[]{first+" "}));
        Check(!(bool)start.Invoke(null,new object[]{first.Replace(" "+versions[0]+"]"," 99.0.0]")}));
        var owners=new Dictionary<string,string>{
            {"Valharvest","com.frenvius.Valharvest"},{"OdinArchitect","Raelaziel.OdinArchitect"},
            {"OdinHorse","Raelaziel.OdinHorse"},{"More_World_Locations_AIO","warpalicious.More_World_Locations_AIO"},
            {"ValheimVehicles","zolantris.ValheimRAFT"}};
        var positions=new HashSet<int>();
        foreach(var r in reads)
        {
            var at=(int)Get(r,"Index");
            Check(at>=0 && at<ids.Length && positions.Add(at));
            Check(ids[at]==owners[(string)Get(r,"Name")]);
            Check((int)Get(r,"FileSize")>(int)Get(r,"Size") && (int)Get(r,"Size")>0);
            Check((Guid)Get(r,"Module")!=Guid.Empty);
        }
        var infos=(IDictionary)Activator.CreateInstance(table);
        var prefix=new[]{"lab.one","lab.two"};
        var order=prefix.Concat(ids).ToArray();
        for(int i=0;i<ids.Length;i++)infos[ids[i]]=Data(ids[i],versions[i]);
        Check(Before(infos,order,prefix,ids,versions));
        Check(!Before(infos,order,prefix.Reverse().ToArray(),ids,versions));
        Check(!Before(infos,order,new[]{"lab.one"},ids,versions));
        Check(!Before(infos,order,prefix,ids,new string[0]));
        Check(!Before(infos,order,prefix,null,versions));
        Check(!Before(infos,order.Take(order.Length-1).ToArray(),prefix,ids,versions));
        for(int i=0;i<ids.Length;i++)
        {
            var original=infos[ids[i]];
            var other=(string[])order.Clone();
            other[prefix.Length+i]="lab.unexpected";
            Check(!Before(infos,other,prefix,ids,versions));
            infos[ids[i]]=Data(ids[i],"99.0.0");
            Check(!Before(infos,order,prefix,ids,versions));
            infos[ids[i]]=original;
            var list=Array.CreateInstance(process,1);
            list.SetValue(Activator.CreateInstance(process,new object[]{"other.exe"}),0);
            Set(original,"Processes",list);
            Check(!Before(infos,order,prefix,ids,versions));
            Set(original,"Processes",Array.CreateInstance(process,0));
            var deps=Array.CreateInstance(dependency,1);
            deps.SetValue(Activator.CreateInstance(dependency,new object[]{"lab.missing","2.0.0"}),0);
            Set(original,"Dependencies",deps);
            Check(!Before(infos,order,prefix,ids,versions));
            Set(original,"Dependencies",Array.CreateInstance(dependency,0));
            Check(Before(infos,order,prefix,ids,versions));
        }
    }
    static void LanguageLead()
    {
        const string a="ishid4.mods.betterarchery",b="M2Valheim.Dragonlands";
        var inputs=(IDictionary)Activator.CreateInstance(table);
        var order=new[]{"lab.prev",a,b};
        string[] seen={"lab.prev"};
        var p=Activator.CreateInstance(plan,All,null,new object[]{inputs,new Dictionary<string,string>(),order},null);
        var check=plan.GetMethod("BeforeDragonlands",All);
        Func<bool> ok=()=>(bool)check.Invoke(p,new object[]{seen});
        Action<string,string,string> add=(id,name,version)=>{
            var row=Data(id,version);
            Set(row,"Metadata",Activator.CreateInstance(metadata,new object[]{id,name,version}));
            inputs[id]=row;
        };
        add(a,"Better Archery","2.0.5");
        add(b,"Dragonlands","1.1.2");
        Check(ok());
        seen=new string[0];Check(!ok());
        seen=new[]{"lab.prev",a};Check(!ok());
        seen=new[]{"lab.prev"};Check(ok());
        order[2]="lab.unknown";Check(!ok());order[2]=b;
        order[1]=b;order[2]=a;Check(!ok());order[1]=a;order[2]=b;
        add(a,"Better Archery","2.0.6");Check(!ok());
        add(a,"Other","2.0.5");Check(!ok());
        add(a,"Better Archery","2.0.5");Check(ok());
        add(b,"Dragonlands","1.1.3");Check(!ok());
        add(b,"Other","1.1.2");Check(!ok());
        add(b,"Dragonlands","1.1.2");Check(ok());
        var deps=Array.CreateInstance(dependency,1);
        deps.SetValue(Activator.CreateInstance(dependency,new object[]{a,"2.0.5"}),0);
        Set(inputs[b],"Dependencies",deps);Check(!ok());
    }
    static void VerifiedSequence(Assembly lib)
    {
        var lead=lib.GetType("Oathforge.LanguageLead",true);
        var reviewed=lead.GetMethod("ReviewedModule",Static);
        var reviewedId=new Guid("ee6dc9d2-94f1-44de-aa25-158972b51f2f");
        bool vehicle(int index,Guid id,string name,long size)
            =>(bool)reviewed.Invoke(null,new object[]{index,id,name,size});
        Check(vehicle(4,reviewedId,"ValheimVehicles",69856256L));
        Check(vehicle(4,new Guid("a97e7d60-1119-4204-b2c4-4f74185d14a8"),"ValheimVehicles",39939584L));
        Check(!vehicle(4,reviewedId,"ValheimVehicles",69856255L));
        Check(!vehicle(4,reviewedId,"Renamed",69856256L));
        Check(!vehicle(5,reviewedId,"ValheimVehicles",69856256L));
        Check(!vehicle(4,Guid.Empty,"ValheimVehicles",69856256L));
        var fits=lead.GetMethod("Fits",Static);
        var entries=((Array)lead.GetField("steps",Static).GetValue(null)).Cast<object>().ToArray();
        var inputs=(IDictionary)Activator.CreateInstance(table);
        var ids=entries.Select(x=>(string)Get(x,"Id")).Concat(new[]{"M2Valheim.Dragonlands"}).ToArray();
        Check(ids.Length==10 && ids.Distinct(StringComparer.OrdinalIgnoreCase).Count()==ids.Length);
        string[] seen={"lab.previous"};
        var sorted=seen.Concat(ids).ToArray();
        Func<string[],string[],bool> ok=(slots,live)=>{
            var p=Activator.CreateInstance(plan,All,null,new object[]{inputs,new Dictionary<string,string>(),slots},null);
            return (bool)fits.Invoke(null,new object[]{p,live});
        };
        foreach(var e in entries)
        {
            string id=(string)Get(e,"Id"),version=(string)Get(e,"Version"),name=(string)Get(e,"Name");
            var row=Data(id,version);
            Set(row,"Metadata",Activator.CreateInstance(metadata,new object[]{id,name,version}));
            Check((Guid)Get(e,"Module")!=Guid.Empty && (string)Get(e,"Announcement")=="["+name+" "+version+"] ("+id+")");
            inputs.Add(id,row);
        }
        var observed=Activator.CreateInstance(lead,All,null,new object[]{ids,ids,
            entries.Select(x=>(Guid)Get(x,"Module")).ToArray(),lead.GetField("steps",Static).GetValue(null)},null);
        var stage=lead.GetProperty("Starting",All);
        for(int at=-1;at<=11;at++){
            lead.GetField("index",All).SetValue(observed,at);
            Check((bool)stage.GetValue(observed)==(at==1));
        }
        Check(ids[1]=="com.maxsch.valheim.MultiUserChest");
        var dragon=Data(ids.Last(),"1.1.2");
        Set(dragon,"Metadata",Activator.CreateInstance(metadata,new object[]{ids.Last(),"Dragonlands","1.1.2"}));
        inputs.Add(ids.Last(),dragon);
        Check(ok(sorted,seen));
        const string library="com.jotunn.jotunn";
        var rowJ=Data(library,"2.30.3");
        Set(rowJ,"Metadata",Activator.CreateInstance(metadata,new object[]{library,"Jotunn","2.30.3"}));
        inputs.Add(library,rowJ);
        var longer=seen.Concat(new[]{library}).Concat(ids).ToArray();
        var fitLong=lead.GetMethod("IncludesLibrary",Static);
        bool Long(string[] slots,string[] live){
            var p=Activator.CreateInstance(plan,All,null,new object[]{inputs,new Dictionary<string,string>(),slots},null);
            return (bool)fitLong.Invoke(null,new object[]{p,live});
        }
        Check(Long(longer,seen));
        const string quickId="elg.QuickTeleport";
        var oldQuick=inputs[quickId];
        foreach(var version in new[]{"2.1.0","2.1.1","2.0.10","2.1.0.1"})
        {
            var replacement=Data(quickId,version);
            inputs[quickId]=replacement;
            Set(replacement,"Metadata",Activator.CreateInstance(metadata,new object[]{quickId,"QuickTeleport",version}));
            Check(Long(longer,seen)==(version=="2.1.0"));
            Check(ok(sorted,seen)==(version=="2.1.0"));
            var shuffled=(string[])sorted.Clone();
            int q=Array.IndexOf(shuffled,quickId);
            shuffled[q]=sorted[q+1];shuffled[q+1]=sorted[q];
            Check(!ok(shuffled,seen));
            Set(replacement,"Metadata",Activator.CreateInstance(metadata,new object[]{quickId,"Other",version}));
            Check(!Long(longer,seen) && !ok(sorted,seen));
        }
        inputs[quickId]=oldQuick;
        Check(Long(longer,seen) && ok(sorted,seen));
        // Replace the disabled Max Dungeon Rooms with the actual Expand World
        // Data step after QuickTeleport. Keep the older order independently valid.
        const string max="digitalroot.mods.maxdungeonrooms",ewd="expand_world_data";
        var oldMax=inputs[max];
        inputs.Remove(max);
        var modern=sorted.Where(x=>x!=max).ToList();
        modern.Insert(modern.IndexOf(quickId)+1,ewd);
        object Entry(string id,string title,string ver)
        {
            var value=Data(id,ver);
            Set(value,"Metadata",Activator.CreateInstance(metadata,new object[]{id,title,ver}));
            return value;
        }
        inputs[quickId]=Entry(quickId,"QuickTeleport","2.1.0");
        inputs[ewd]=Entry(ewd,"Expand World Data","1.87");
        Check(ok(modern.ToArray(),seen));
        Check(Long(seen.Concat(new[]{library}).Concat(modern.Skip(1)).ToArray(),seen));
        Check(!ok(sorted,seen));
        foreach(var id in modern){
            Check(!ok(modern.Where(k=>k!=id).ToArray(),seen));
            var shuffled=modern.ToList();
            shuffled.Insert(shuffled.IndexOf(id),"unknown");
            Check(!ok(shuffled.ToArray(),seen));
        }
        foreach(var ver in new[]{"1.87.0","1.88","1.86"}){
            inputs[ewd]=Entry(ewd,"Expand World Data",ver);
            Check(!ok(modern.ToArray(),seen));
        }
        inputs[ewd]=Entry(ewd,"Expand World Data 2","1.87");
        Check(!ok(modern.ToArray(),seen));
        inputs[ewd]=Entry(ewd,"Expand World Data","1.87");
        inputs[quickId]=oldQuick;
        Check(!ok(modern.ToArray(),seen));
        inputs.Remove(ewd);
        inputs.Add(max,oldMax);
        Check(Long(longer,seen) && ok(sorted,seen));
        Check(!Long(longer,null));
        Check(!Long(sorted,seen));
        Check(!Long(longer,seen.Concat(new[]{library}).ToArray()));
        foreach(var id in longer){
            Check(!Long(longer.Where(x=>x!=id).ToArray(),seen));
            var mix=longer.ToList();
            mix.Insert(Array.IndexOf(longer,id),"other");
            Check(!Long(mix.ToArray(),seen));
        }
        var currentJ=rowJ.GetType().GetProperty("Metadata",All).GetValue(rowJ);
        foreach(var v in new[]{"2.30.2","2.30.4","2.31.0","3.0.0"}){
            Set(rowJ,"Metadata",Activator.CreateInstance(metadata,new object[]{library,"Jotunn",v}));
            Check(!Long(longer,seen));
        }
        Set(rowJ,"Metadata",Activator.CreateInstance(metadata,new object[]{library,"Jotun","2.30.3"}));
        Check(!Long(longer,seen));
        Set(rowJ,"Metadata",currentJ);
        Check(Long(longer,seen));
        inputs.Remove(library);
        var suite=lead.Assembly.GetType("Oathforge.StreamSuite",true).GetMethod("Ordered",Static);
        foreach(int width in new[]{4,5}){
            var pred=new[]{"third","validated","dragon"};
            var list=pred.Concat(Enumerable.Range(0,width).Select(x=>"read"+x)).ToArray();
            bool Ready(string[] expected,string[] current,int finish,int count)
             =>(bool)suite.Invoke(null,new object[]{expected,current,finish,count});
            Check(!Ready(null,pred,0,width));
            Check(!Ready(list,null,0,width));
            Check(!Ready(list,pred,-1,width));
            Check(!Ready(list,pred,width+1,width));
            Check(!Ready(list,pred,0,3));
            Check(!Ready(list,pred,0,6));
            Check(!Ready(pred,pred,0,width));
            for(int finish=0;finish<=width;finish++){
                var done=list.Take(pred.Length+finish).ToArray();
                Check(Ready(list,done,finish,width));
                Check(!Ready(list,done.Concat(new[]{"other"}).ToArray(),finish,width));
                Check(!Ready(list,done.Reverse().ToArray(),finish,width));
                foreach(var id in done){
                    Check(!Ready(list,done.Where(x=>x!=id).ToArray(),finish,width));
                    Check(!Ready(list,done.Select(x=>x==id?x+"new":x).ToArray(),finish,width));
                }
            }
        }
        Check(!ok(sorted,null));
        Check(!ok(sorted,new[]{"lab.different"}));
        Check(!ok(sorted,seen.Concat(new[]{"lab.more"}).ToArray()));
        foreach(string id in ids)
        {
            var now=inputs[id];
            Check(!ok(sorted.Where(x=>x!=id).ToArray(),seen));
            int pos=Array.IndexOf(sorted,id);
            var unexpected=new List<string>(sorted);
            unexpected.Insert(pos,"lab.unexpected");
            Check(!ok(unexpected.ToArray(),seen));
            inputs[id]=Data(id,"9.9.9");
            Check(!ok(sorted,seen));
            inputs[id]=now;
            var previous=now.GetType().GetProperty("Metadata",All).GetValue(now);
            string version=previous.GetType().GetProperty("Version",All).GetValue(previous).ToString();
            Set(now,"Metadata",Activator.CreateInstance(metadata,new object[]{id,"Modified",version}));
            Check(!ok(sorted,seen));
            Set(now,"Metadata",previous);
            Check(ok(sorted,seen));
        }
    }
    static void CheckArmory(Assembly lib)
    {
        var suite=lib.GetType("Oathforge.SuiteEntry",true);
        var first=suite.GetField("ValheimArmory",Static).GetValue(null);
        var newer=suite.GetField("Armory139",Static).GetValue(null);
        var optional=dependency.GetNestedType("DependencyFlags",BindingFlags.Public|BindingFlags.NonPublic);
        const string extension="MidnightsFX.ValheimArmoryEvolution";
        object Dep(string id,int flag)=>Activator.CreateInstance(dependency,new object[]{id,Enum.ToObject(optional,flag)});
        var libDep=Dep("com.jotunn.jotunn",1);
        var soft=Dep(extension,2);
        bool ok(object version,string[] extra,params object[] deps)
        {
            var list=Array.CreateInstance(dependency,deps.Length);
            for(int j=0;j<deps.Length;++j)list.SetValue(deps[j],j);
            return (bool)suite.GetMethod("ArmoryDependencies",All).Invoke(version,new object[]{list,new Version(2,30,3),extra});
        }
        var none=new string[0];
        Check(ok(first,none,libDep));
        Check(!ok(first,none,libDep,soft));
        Check(ok(newer,none,libDep,soft));
        Check(ok(newer,none,soft,libDep));
        Check(!ok(newer,none,libDep));
        Check(!ok(newer,new[]{extension},libDep,soft));
        Check(!ok(newer,new[]{extension.ToLowerInvariant()},libDep,soft));
        Check(!ok(newer,none,libDep,Dep(extension,1)));
        Check(!ok(newer,none,libDep,Dep(extension+"2",2)));
        Check(!ok(newer,none,libDep,soft,soft));
        var current=suite.GetField("Armory1391",Static).GetValue(null);
        Check(ok(current,none,libDep,soft));
        Check(ok(current,none,soft,libDep));
        Check(!ok(current,none,libDep));
        Check(!ok(current,new[]{extension},libDep,soft));
        Check(!ok(current,new[]{extension.ToLowerInvariant()},libDep,soft));
        Check(!ok(current,none,libDep,Dep(extension,1)));
        Check(!ok(current,none,libDep,Dep(extension+"2",2)));
        Check(!ok(current,none,libDep,soft,soft));
    }
    static void Main(string[] args)
    {
        var loader=Assembly.LoadFrom(Path.Combine(args[1],"BepInEx.dll"));
        AppDomain.CurrentDomain.AssemblyResolve+=(sender,eventArgs)=>
            string.Equals(eventArgs.Name,loader.FullName,StringComparison.Ordinal)?loader:null;
        var lib=Assembly.LoadFrom(args[0]);
        item=loader.GetType("BepInEx.PluginInfo",true);
        metadata=loader.GetType("BepInEx.BepInPlugin",true);
        process=loader.GetType("BepInEx.BepInProcess",true);
        dependency=loader.GetType("BepInEx.BepInDependency",true);
        table=typeof(Dictionary<,>).MakeGenericType(typeof(string),item);
        group=lib.GetType("Oathforge.ReadGroup",true);
        plan=lib.GetType("Oathforge.ReadSchedule",true);
        start=group.GetMethod("IsStart",Static);
        before=plan.GetMethod("Before",All);
        var groups=(Array)group.GetField("starts",Static).GetValue(null);
        Check(groups.Length>=13);
        foreach(var g in groups)Exercise(g);
        LanguageLead();
        CheckArmory(lib);
        VerifiedSequence(lib);
        var check=lib.GetType("Oathforge.ReadPredecessors",true);
        var members=(Array)check.GetField("supported",Static).GetValue(null);
        var match=check.GetMethod("Matches",Static);
        Check(members.Length==35);
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var modules=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var entry in members){
            string id=(string)Get(entry,"Id"),title=(string)Get(entry,"Title"),version=(string)Get(entry,"Version");
            Guid module=(Guid)Get(entry,"Module");
            bool accepts(string k,string t,string v,Guid a)=>(bool)match.Invoke(null,new object[]{k,t,v,a});
            Check(module!=Guid.Empty && title.Length>0 && modules.Add(id+"@"+version+"@"+module));
            seen.Add(id+"@"+version);
            Check(accepts(id,title,version,module));
            Check(!accepts(id,title,version,Guid.Empty));
            var bytes=module.ToByteArray();
            for(int bit=0;bit<128;bit++){
                bytes[bit/8]^=(byte)(1<<(bit%8));
                Check(!accepts(id,title,version,new Guid(bytes)));
                bytes[bit/8]^=(byte)(1<<(bit%8));
            }
            Check(!accepts(id+".changed",title,version,module));
            Check(!accepts(id,title+"*",version,module));
            Check(!accepts(id,title,version+".1",module));
        }
        foreach(var g in groups){
            var ids=(string[])Get(g,"Ids");
            var versions=(string[])Get(g,"Versions");
            for(int i=0;i<ids.Length;i++)Check(seen.Contains(ids[i]+"@"+versions[i]));
        }
        Console.WriteLine("Compiled read order checks passed "+checks);
    }
}
