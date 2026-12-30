// Run against the built DLL and reviewed New Mods files without invoking Unity or a mod.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

internal static class NewModsReads
{
    const BindingFlags Flags=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.Static;
    static int count;
    static void Require(bool ok,string reason)
    {
        if(!ok)throw new InvalidDataException(reason);
        ++count;
    }
    static object Get(Type t,string key)=>t.GetField(key,Flags).GetValue(null);
    static object Get(object value,string key)=>value.GetType().GetField(key,Flags).GetValue(value);
    static bool Valid(object read,string path,int position=0)
    {
        using(var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read)){
            input.Position=position;
            var result=read.GetType().GetMethod("Locate",Flags).Invoke(read,new object[]{input});
            if(result is long offset)return offset>0 && offset+(int)Get(read,"Size")<=input.Length;
            var offsets=result as long[];
            return offsets!=null && offsets.Length==2 && offsets.Distinct().Count()==2 &&
                offsets.Zip((int[])Get(read,"sizes"),(p,n)=>p>0 && p+n<=input.Length).All(x=>x);
        }
    }
    public static void Main(string[] args)
    {
        if(args.Length!=4)throw new ArgumentException("DLL core managed plugins");
        AppDomain.CurrentDomain.AssemblyResolve+=(s,e)=>{
            var file=new AssemblyName(e.Name).Name+".dll";
            foreach(var root in new[]{args[1],args[2]}){
                var path=Path.Combine(root,file);
                if(File.Exists(path))return Assembly.LoadFrom(path);
            }
            return null;
        };
        var plugin=Assembly.LoadFrom(args[0]);
        var groups=plugin.GetType("Oathforge.ReadGroup",true);
        var registry=plugin.GetType("Oathforge.RegistrySet",true);
        var pair=(object[])Get(Get(groups,"Builders1910"),"Reads");
        var raft=(object[])Get(Get(groups,"Vehicles55"),"Reads");
        Require(pair.Length==2 && raft.Length==1 && (string)Get(raft[0],"Name")=="ValheimVehicles","only main vehicle");
        Require((int)Get(raft[0],"Index")==3,"new MWL must not submit a vendor request");
        var inputs=new[]{
            @"OdinPlus-OdinArchitect\OdinArchitect\OdinArchitect.dll", @"OdinPlus-OdinHorse\OdinHorse.dll",
            @"zolantris-ValheimRAFT\ValheimVehicles.dll", @"Therzie-Armory\Armory.dll",
            @"warpalicious-More_World_Locations_AIO\More_World_Locations_AIO.dll",
            @"Ivvty-WeatherOverhaul\WeatherOverhaul.dll", @"Ivvty-FarLands\FarLands.dll",
            @"JereKuusela-Expand_World_Data\ExpandWorldData.dll"
        }.Select(x=>Path.Combine(args[3],x)).ToArray();
        var current=new[]{pair[0],pair[1],raft[0],Get(registry,"Equipment152")};
        for(int i=0;i<current.Length;i++){
            var read=current[i];
            for(int j=0;j<inputs.Length;j++)
                Require(Valid(read,inputs[j])==(i==j),"new resource identity "+i+" vs "+j);
            Require(!Valid(read,inputs[i],1),"wrong stream position");
        }
        foreach(string group in new[]{"Builders","Builders198","Locations54"}){
            foreach(var old in (Array)Get(Get(groups,group),"Reads"))
                foreach(var path in inputs)Require(!Valid(old,path),"older shortcut must decline");
        }
        Require(!Valid(Get(registry,"Equipment"),inputs[3]),"older Armory");
        var suite=plugin.GetType("Oathforge.SuiteEntry",true);
        var locate=suite.GetMethod("Locate",Flags);
        var armory=Path.Combine(args[3],@"MidnightMods-ValheimArmory\ValheimArmory.dll");
        foreach(var field in new[]{"ValheimArmory","Armory139","Armory1391"})
        using(var file=File.OpenRead(armory)){
            var spec=Get(suite,field);
            object[] vals={file,null};
            long p=(long)locate.Invoke(spec,vals);
            Require(field=="Armory1391" ? p>0 && p+30687301<=file.Length && (string)vals[1]=="vabundle" :
                p==-1 && vals[1]==null,field);
            file.Position=1;
            Require((long)locate.Invoke(spec,vals)==-1,field+" position");
        }
        var lead=plugin.GetType("Oathforge.LanguageLead",true).GetMethod("ExpandIdentity",Flags);
        using(var input=File.OpenRead(inputs[7])){
            Guid id=new Guid("646482b5-9345-49d9-9c12-866607efd1b3");
            bool Match(Guid key,string name,Stream file)=>(bool)lead.Invoke(null,new object[]{key,name,file});
            input.Position=13;
            Require(Match(id,"ExpandWorldData",input) && input.Position==13,"EWD module");
            Require(!Match(Guid.Empty,"ExpandWorldData",input),"EWD same version");
            Require(!Match(id,"ExpandWorldData2",input),"EWD wrong assembly");
            using(var empty=new MemoryStream(new byte[941568],false))
                Require(!Match(id,"ExpandWorldData",empty),"EWD changed file");
        }
        var target=plugin.GetType("Oathforge.BindingTarget",true);
        foreach(string entry in new[]{"OdinArchitect 1.9.10] (Raelaziel.OdinArchitect","Armory 1.5.2] (Therzie.Armory",
                "Monstrum 1.7.4] (Therzie.Monstrum","Warfare 2.0.4] (Therzie.Warfare"})
            Require(target.GetMethod("ForLoad",Flags).Invoke(null,new object[]{"Loading ["+entry+")"})==null,
                "read eligibility must not grant ordinary deferred writes");
        Console.WriteLine("New Mods resource and fallback checks passed "+count);
    }
}
