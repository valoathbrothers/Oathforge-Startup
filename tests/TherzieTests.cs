using System;
using System.IO;
using System.Linq;
using System.Reflection;

// Metadata only. Never start a plugin, Unity or the game.
class TherzieTests
{
    const BindingFlags All=BindingFlags.NonPublic|BindingFlags.Public|BindingFlags.Static|BindingFlags.Instance;
    static int checks;
    static void Expect(bool value,string title)
    {
        if(!value)throw new InvalidOperationException(title);
        checks++;
    }
    static void Main(string[] args)
    {
        var cache=Path.GetFullPath(args[3]);
        string FileFor(string mod,string version) =>
            Path.Combine(cache,"Therzie-"+mod,version,mod+".dll");
        string library=FileFor("TherzieLibrary","1.0.2");
        AppDomain.CurrentDomain.AssemblyResolve+=(s,e)=>{
            var dll=new AssemblyName(e.Name).Name+".dll";
            foreach(var dir in new[]{args[1],args[2],Path.GetDirectoryName(library),
                                   Path.Combine(cache,"ValheimModding-Jotunn","2.30.3","plugins")})
            {
                var candidate=Path.Combine(dir,dll);
                if(File.Exists(candidate))return Assembly.LoadFrom(candidate);
            }
            return null;
        };
        var lib=Assembly.LoadFrom(args[0]);
        var t=lib.GetType("Oathforge.TherzieBindings",true);
        bool Check(string method,params object[] x) => (bool)t.GetMethod(method,All).Invoke(null,x);
        var target=lib.GetType("Oathforge.BindingTarget",true);
        var asm=Assembly.LoadFrom(library);
        var actual=asm.ManifestModule.ModuleVersionId;
        foreach(var name in new[]{"TherzieLibrary","Warfare","Monstrum"})
        {
            var version=name=="Warfare"?"2.0.1":name=="Monstrum"?"1.7.1":"1.0.2";
            var old=name=="Warfare"?"2.0.0":name=="Monstrum"?"1.7.0":"1.0.0";
            var id=name=="TherzieLibrary"?"Therzie.Library":"Therzie."+name;
            var owner=Assembly.LoadFrom(FileFor(name,version)).ManifestModule.ModuleVersionId;
            var header="## Settings file was created by plugin "+name+" v";
            var guid="## Plugin GUID: "+id;
            Expect(Check("Header",owner,header+version,guid),name+" current");
            Expect(Check("Header",owner,header+old,guid),name+" prior");
            Expect(!Check("Header",owner,header+"1.9.6",guid),name+" migration");
            Expect(!Check("Header",owner,header+version,guid+"X"),name+" wrong id");
            Expect(Check("Owner",owner,name,id,version,owner,actual),name+" pair");
            Expect(!Check("Owner",owner,name,id,"9.9.9",owner,actual),name+" unverified version");
            Expect(!Check("Owner",owner,name,id,version,Guid.Empty,actual),name+" rebuild");
            Expect(!Check("Owner",owner,name,id,version,owner,Guid.Empty),name+" mixed");
            foreach(string v in new[]{version,old,"9.9.9"})
            {
                var message="Loading ["+name+" "+v+"] ("+id+")";
                var dispatch=target.GetMethod("ForLoad",All).Invoke(null,new object[]{message});
                Expect((dispatch!=null)==(v!="9.9.9"),message);
            }
        }
        foreach(var name in new[]{"Bind","BindHere","SetupLanguagePostfix","LoadFor"})
        {
            var kind=name.StartsWith("Bind")?"ConfigLayoutEngine":"Localizer";
            var body=(byte[])asm.GetType("TherzieLibrary."+kind,true).GetMethod(name,All).GetMethodBody().GetILAsByteArray().Clone();
            Expect(Check("Proof",name,body),name);
            for(int i=0;i<body.Length;i++){
                body[i]^=1;
                Expect(!Check("Proof",name,body),"mutation "+name);
                body[i]^=1;
            }
        }
        var group=lib.GetType("Oathforge.ReadGroup",true);
        var locations=group.GetField("Locations54",All).GetValue(null);
        var requests=(Array)group.GetField("Reads",All).GetValue(locations);
        var read=requests.GetValue(0);
        Expect(requests.Length==1 && (bool)read.GetType().GetProperty("Locations",All).GetValue(read),"single location request");
        foreach(var version in new[]{"5.4.0","5.3.1"}){
            var path=Path.Combine(cache,"warpalicious-More_World_Locations_AIO",version,"More_World_Locations_AIO.dll");
            using(var input=File.OpenRead(path)){
                var address=(long)read.GetType().GetMethod("Locate",All).Invoke(read,new object[]{input});
                Expect((address>0)==(version=="5.4.0"),"Location resource offset "+version);
            }
        }
        var cold=lib.GetType("Oathforge.FirstPieces",true);
        var architect=Assembly.LoadFrom(Path.Combine(cache,"OdinPlus-OdinArchitect","1.9.6","plugins","OdinArchitect","OdinArchitect.dll"));
        var piece=architect.GetType("OdinArchitect.PieceConfigMan",true);
        var verify=cold.GetMethod("Recognized",All);
        foreach(string n in new[]{"Piece","Bind","MigrateOldMiscEntries"})
            Expect((bool)verify.Invoke(null,new object[]{piece.GetMethod(n,All)})==(n!="MigrateOldMiscEntries"),"piece caller "+n);
        var pathName=Path.Combine(Path.GetDirectoryName(Path.GetFullPath(args[0])),Guid.NewGuid().ToString("N")+".test");
        var ownerFile=new object();
        var otherFile=new object();
        bool Observe(object window,object file) => (bool)cold.GetMethod("Observe",All).Invoke(window,new object[]{file,pathName});
        var token=Activator.CreateInstance(cold,true);
        var failed=Activator.CreateInstance(cold,true);
        var empty=Activator.CreateInstance(cold,true);
        var reload=Activator.CreateInstance(cold,true);
        Expect(!Observe(token,ownerFile) && !Observe(failed,ownerFile) && !Observe(empty,ownerFile) && !Observe(reload,ownerFile),"first write");
        Expect(!Observe(failed,ownerFile),"no successful write");
        try
        {
            File.WriteAllText(pathName,"");
            Expect(!Observe(empty,ownerFile),"empty file");
            File.WriteAllText(pathName,"## Settings file was created by plugin OdinArchitect v1.9.6\n## Plugin GUID: Raelaziel.OdinArchitect\n");
            Expect(!Observe(failed,ownerFile) && !Observe(empty,ownerFile),"no retry after failure");
            Expect(!Observe(Activator.CreateInstance(cold,true),ownerFile),"appeared before creation");
            Expect(Observe(token,ownerFile) && Observe(token,ownerFile),"already created");
            Expect(!Observe(token,otherFile) && !Observe(token,ownerFile),"second writer");
            Expect(Observe(reload,ownerFile),"before reload");
            cold.GetMethod("Stop",All).Invoke(reload,null);
            Expect(!Observe(reload,ownerFile),"after reload");
        }
        finally { File.Delete(pathName); }
        Console.WriteLine("Therzie bindings, localization, locations and first configuration checks passed "+checks);
    }
}
