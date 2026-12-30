using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BepInEx;
using BepInEx.Bootstrap;
using Mono.Cecil;

namespace Oathforge
{
    // Try the longest vetted sequence first. A smaller sequence is eligible
    // only when its own first plugin is actually about to load.
    internal sealed class ReadGroup
    {
        internal readonly string[] Ids,Versions;
        internal readonly OriginalRead[] Reads;
        internal readonly string First;
        internal static readonly ReadGroup Harvest=new ReadGroup(
            "MagicPlugin",
            new[]{"blacks7ar.MagicPlugin",SuiteEntry.Jotunn,"com.frenvius.Valharvest"},
            new[]{"2.2.2","2.30.3","3.4.4"},
            new OriginalRead(2,"Valharvest","507f73ef-3cfc-4543-b396-a203b0020b5e",32147456,31969200,
                "Valharvest.Bundles.valharvest","Valharvest.Main","AssetLoad",111,10,true));
        internal static readonly ReadGroup Builders=new ReadGroup(
            "TeleportBoats",
            new[]{"odinplus.TeleportBoats","odinplus.TeleportCreatures","odinplus.TeleportCarts","odinplus.TeleportEverything",
                  "Raelaziel.OdinArchitect","Raelaziel.OdinHorse"},
            new[]{"0.1.9","0.4.1","0.3.1","3.0.20","1.9.6","1.9.5"},
            new OriginalRead(4,"OdinArchitect","49f3e069-ed67-45b9-8071-b75eecd57515",21382656,21165141,
                "OdinArchitect.Assets.odinarchitect","OdinArchitect.OdinArchitect","OA_LoadAssets",53,21,true),
            new OriginalRead(5,"OdinHorse","5fa6b146-7efe-4e9e-afe4-e17a0901ec25",15693312,15021418,
                "OdinHorse.assets.horsesets","OdinHorse.OdinHorse","LoadAssetBundle",242,49,false));
        // Same stream APIs and resource layout, different loader modules.
        // These pins grant no permission to batch settings for either mod.
        private static readonly ReadGroup Builders198=new ReadGroup(
            "TeleportBoats",Builders.Ids,
            new[]{"0.1.9","0.4.1","0.3.1","3.0.20","1.9.8","1.9.6"},
            new OriginalRead(4,"OdinArchitect","09faa9eb-501f-476a-9fec-dd8cd25f5b83",21391872,21165141,
                "OdinArchitect.Assets.odinarchitect","OdinArchitect.OdinArchitect","OA_LoadAssets",53,21,true),
            new OriginalRead(5,"OdinHorse","38782de7-8637-4d20-806f-41b980fec887",15703040,15021418,
                "OdinHorse.assets.horsesets","OdinHorse.OdinHorse","LoadAssetBundle",242,49,false));
        internal const string Architect1910="1822be63-38b2-4d5b-94d6-3174099c1fab";
        internal const string Horse198="d655dfbf-d9d8-4095-abec-eb411aa26e44";
        internal static readonly ReadGroup Builders1910=new ReadGroup(
            "TeleportBoats",Builders.Ids,
            new[]{"0.1.9","0.4.1","0.3.1","3.0.20","1.9.10","1.9.8"},
            new OriginalRead(4,"OdinArchitect",Architect1910,21392896,21165141,
                "OdinArchitect.Assets.odinarchitect","OdinArchitect.OdinArchitect","OA_LoadAssets",53,21,true),
            new OriginalRead(5,"OdinHorse",Horse198,15704576,15021418,
                "OdinHorse.assets.horsesets","OdinHorse.OdinHorse","LoadAssetBundle",242,49,false));
        internal const string Vehicles="dev.zolantris.inventorypatchdetector";
        internal static readonly ReadGroup Boats=new ReadGroup(
            "ValPerfMonitor",
            new[]{"valheimmods.ValPerfMonitor","warpalicious.More_World_Locations_AIO","zolantris.ZdoWatcher",
                  "zolantris.DynamicLocations","zolantris.ValheimRAFT"},
            new[]{"1.6.1","5.3.1","1.2.0","1.2.0","5.1.4"},
            new OriginalRead(1,"More_World_Locations_AIO","3ca08b3e-c409-4620-8be4-1d66ee9fdfaf",10011648,8665203,
                "More_World_Locations_AIO.assets.vendornpc","More_World_Locations_AIO.Prefabs","LoadPrefabBundles",141,50,true),
            new OriginalRead(4,"ValheimVehicles","a97e7d60-1119-4204-b2c4-4f74185d14a8",39939584,38416873,
                "valheim-vehicles","ValheimVehicles.Prefabs.PrefabRegistryController","LoadAssetBundleFromResources",143,123,false));
        // 5.4.0 retained the original vendor request. Keep its window independent
        // of the new vehicle loader and its extra shader bundle.
        internal static readonly ReadGroup Locations54=new ReadGroup(
            "More_World_Locations_AIO",new[]{"warpalicious.More_World_Locations_AIO"},new[]{"5.4.0"},
            new OriginalRead(0,"More_World_Locations_AIO","31727763-8d68-4f28-85b3-a46bc56e325f",10022400,8665203,
                "More_World_Locations_AIO.assets.vendornpc","More_World_Locations_AIO.Prefabs","LoadPrefabBundles",141,50,true));
        // Only queue the reviewed primary bundle. 6.0.4 also calls this helper
        // for shaders, which must always pass through the original stream.
        internal static readonly ReadGroup Vessels604=new ReadGroup(
            "More_World_Locations_AIO",
            new[]{"warpalicious.More_World_Locations_AIO","zolantris.ZdoWatcher","zolantris.DynamicLocations","zolantris.ValheimRAFT"},
            new[]{"5.4.0","1.2.0","1.2.0","6.0.4"},
            Locations54.Reads[0],
            new OriginalRead(3,"ValheimVehicles","ee6dc9d2-94f1-44de-aa25-158972b51f2f",69856256,66675146,
                "valheim-vehicles","ValheimVehicles.Prefabs.PrefabRegistryController","LoadAssetBundleFromStreamRetained",55,8,false));
        private static readonly ReadGroup Observed604=Vessels604.Lead("ValPerfMonitor","valheimmods.ValPerfMonitor","1.6.1");
        private static readonly ReadGroup Monstrum604=Vessels604.Lead("Monstrum","Therzie.Monstrum","1.7.1");
        private static readonly ReadGroup Recorded604=Observed604.Lead("Monstrum","Therzie.Monstrum","1.7.1");
        private static readonly ReadGroup Monstrum172=Vessels604.Lead("Monstrum","Therzie.Monstrum","1.7.2");
        private static readonly ReadGroup Recorded172=Observed604.Lead("Monstrum","Therzie.Monstrum","1.7.2");
        // MWL 5.5 has changed resources and external bundles. Leave all of
        // those to its own loader. Only overlap RAFT's unchanged primary read.
        internal static readonly ReadGroup Vehicles55=new ReadGroup(
            "More_World_Locations_AIO",Vessels604.Ids,
            new[]{"5.5.0","1.2.0","1.2.0","6.0.4"},Vessels604.Reads[1]);
        private static readonly ReadGroup Monstrum174=Vehicles55.Lead("Monstrum","Therzie.Monstrum","1.7.4");
        internal readonly bool LoadsLibrary;
        private static readonly ReadGroup[] starts={
            // A longer lead needs the same checked chain as the smaller
            // group, plus its exact, already announced predecessor.
            Harvest.Lead("Craft From Containers","aedenthorn.CraftFromContainers","4.1.0"),
            Builders.Lead("Oathforge Startup Public",Plugin.Id,Plugin.Version),
            Builders198.Lead("Oathforge Startup Public",Plugin.Id,Plugin.Version),
            Builders1910.Lead("Oathforge Startup Public",Plugin.Id,Plugin.Version),
            Harvest, Builders, Builders198, Builders1910, Boats,
            Monstrum174.Lead("Armory","Therzie.Armory","1.5.2"),
            Monstrum174, Vehicles55,
            Recorded172.Lead("Armory","Therzie.Armory","1.5.0"),
            Monstrum172.Lead("Armory","Therzie.Armory","1.5.0"),
            Recorded604.Lead("Armory","Therzie.Armory","1.5.0"),
            Monstrum604.Lead("Armory","Therzie.Armory","1.5.0"),
            Recorded604,Monstrum604,Recorded172,Monstrum172,
            Observed604,Vessels604,
            Locations54.Lead("Monstrum","Therzie.Monstrum","1.7.1"),
            Locations54.Lead("Monstrum","Therzie.Monstrum","1.7.2"),
            Locations54.Lead("ValPerfMonitor","valheimmods.ValPerfMonitor","1.6.1"),
            Locations54,
            // Without ValPerfMonitor, one verified plugin still runs before the
            // location and vessel pair. The original request, owner, name and
            // fallback checks apply unchanged. No dependency on Monstrum.
            new ReadGroup("Monstrum",
                new[]{"Therzie.Monstrum"}.Concat(Boats.Ids.Skip(1)).ToArray(),
                new[]{"1.7.0"}.Concat(Boats.Versions.Skip(1)).ToArray(),Boats.Reads),
            Harvest.Part("Jotunn",1,2),
            Builders1910.Part("OdinArchitect",4,2),
            Builders1910.Part("OdinArchitect",4,1),
            Builders1910.Part("OdinHorse",5,1),
            Builders.Part("OdinArchitect",4,2),
            Builders198.Part("OdinArchitect",4,2),
            Builders198.Part("OdinArchitect",4,1),
            Builders198.Part("OdinHorse",5,1),
            Builders.Part("OdinArchitect",4,1),
            Builders.Part("OdinHorse",5,1),
            Boats.Part("More_World_Locations_AIO",1,4),
            Boats.Part("More_World_Locations_AIO",1,1),
            Boats.Part("ValheimRAFT",4,1)
        };
        private ReadGroup Lead(string name,string id,string version)
        {
            return new ReadGroup(name,new[]{id}.Concat(Ids).ToArray(),new[]{version}.Concat(Versions).ToArray(),
                Reads.Select(r=>r.RelativeTo(-1)).ToArray());
        }
        private ReadGroup Part(string name,int at,int count)
        {
            return new ReadGroup(name,Ids.Skip(at).Take(count).ToArray(),Versions.Skip(at).Take(count).ToArray(),
                Reads.Where(r=>r.Index>=at && r.Index<at+count).Select(r=>r.RelativeTo(at)).ToArray());
        }
        internal static bool IsStart(string window)
        {
            foreach(var candidate in starts)if(window==candidate.First)return true;
            return false;
        }
        internal static ReadGroup Select(string window,ReadSchedule plan,IEnumerable<string> live,string root,out string[] windows)
        {
            windows=null;
            if(plan==null)return null;
            foreach(var candidate in starts)
            {
                if(candidate.First!=window)continue;
                var sequence=candidate.Windows(plan,live,root);
                if(sequence==null || sequence[0]!=window)continue;
                windows=sequence;
                return candidate;
            }
            return null;
        }
        private ReadGroup(string name,string[] ids,string[] versions,params OriginalRead[] reads)
        {
            Ids=ids;
            Versions=versions;
            Reads=reads;
            LoadsLibrary=ids.Contains(SuiteEntry.Jotunn);
            First="["+name+" "+versions[0]+"] ("+ids[0]+")";
        }
        internal string[] Windows(ReadSchedule schedule,IEnumerable<string> live,string root)
        {
            if(schedule==null || !schedule.Before(live,Ids,Versions) ||
               (!LoadsLibrary && !live.Contains(SuiteEntry.Jotunn)) ||
               !schedule.Info.TryGetValue(SuiteEntry.Jotunn,out var jotunn) ||
               jotunn.Metadata.Version!=new Version("2.30.3"))return null;
            if(LoadsLibrary)
            {
                var path=schedule.Files[SuiteEntry.Jotunn];
                if(!CompatibilityInput.Allowed(path,root) || new FileInfo(path).Length!=526848)return null;
                using(var module=ModuleDefinition.ReadModule(path))
                    if(module.Mvid!=new Guid("7c217502-a8f7-41ac-a39d-27d84de131ac"))return null;
            }
            var vehicle=Reads.FirstOrDefault(r=>r.Vehicles);
            if(vehicle!=null && (!live.Contains(Vehicles) || !schedule.Info.TryGetValue(Vehicles,out var detector) ||
               detector.Metadata.Version!=new Version("1.0.0") ||
               !string.Equals(Path.GetDirectoryName(schedule.Files[Vehicles]),Path.GetDirectoryName(schedule.Files[Ids[vehicle.Index]]),
                   StringComparison.OrdinalIgnoreCase)))return null;
            foreach(var r in Reads)
            {
                var file=schedule.Files[r.Vehicles?Vehicles:Ids[r.Index]];
                if(!CompatibilityInput.Allowed(file,root) || new FileInfo(file).Length!=r.FileSize ||
                    schedule.Files.Count(kv=>string.Equals(kv.Value,file,StringComparison.OrdinalIgnoreCase))!=1)return null;
            }
            return Ids.Select(id=>"["+schedule.Info[id].Metadata.Name+" "+schedule.Info[id].Metadata.Version+"] ("+id+")").ToArray();
        }
    }
    internal sealed class OriginalRead
    {
        internal readonly int Index,FileSize,Size;
        internal readonly string Name,Resource,Label,Type,Method;
        internal readonly Guid Module;
        internal readonly bool Library;
        internal bool Vehicles=>Name=="ValheimVehicles";
        internal bool RetainedVehicle=>Vehicles && Method=="LoadAssetBundleFromStreamRetained" && Size==66675146;
        internal bool Locations=>Name=="More_World_Locations_AIO";
        private readonly int length,offset;
        internal OriginalRead RelativeTo(int start)
            =>new OriginalRead(Index-start,Name,Module.ToString(),FileSize,Size,Resource,Type,Method,length,offset,Library);
        internal OriginalRead(int index,string name,string guid,int fileSize,int size,string resource,string type,string method,
                              int length,int offset,bool library)
        {
            Index=index;Name=name;Module=new Guid(guid);FileSize=fileSize;Size=size;
            Type=type;Resource=resource;Method=method;
            Label=resource.Substring(resource.LastIndexOf('.')+1);
            this.length=length;this.offset=offset;Library=library;
        }
        internal long Locate(FileStream f)
        {
            if(f.CanWrite || !f.CanRead || !f.CanSeek || f.Position!=0 || f.Length!=FileSize ||
               typeof(ModuleDefinition).Module.ModuleVersionId!=new Guid("6034b380-a22b-41a5-96c9-dc29d282c0a9"))return -1;
            using(var mod=ModuleDefinition.ReadModule(f))
            {
                if(mod.Mvid!=Module || mod.Assembly.Name.Name!=Name || mod.Resources.Count>32 ||
                   ResourcePolicy.Restricted(Name,Module))return -1;
                var t=mod.GetType(Type);
                var c=t?.Methods.SingleOrDefault(x=>x.Name==Method);
                if(c==null || !c.HasBody || c.Body.CodeSize!=length || c.Body.ExceptionHandlers.Count>2)return -1;
                string callee=Library?"LoadAssetBundleFromResources":"LoadFromStream";
                string api=Library?"Jotunn.Utils.AssetUtils":"UnityEngine.AssetBundle";
                if(c.Body.Instructions.Count(i=>i.Offset==offset && i.Operand is MethodReference mr &&
                    mr.DeclaringType.FullName==api && mr.Name==callee && mr.Parameters.Count==(Library?2:1))!=1)return -1;
                string trigger=Vehicles?"InitValheimVehiclesAssetBundle":"Awake";
                var host=Locations?mod.GetType("More_World_Locations_AIO.More_World_Locations_AIOPlugin"):t;
                if(Locations && !c.Body.Instructions.Any(i=>i.Offset==40 && (i.Operand as string)==Label))return -1;
                var a=host?.Methods.SingleOrDefault(x=>x.Name==trigger);
                if(a==null || !a.HasBody)return -1;
                if(RetainedVehicle)
                {
                    var reader=t.Methods.SingleOrDefault(x=>x.Name=="LoadAssetBundleFromResources");
                    if(reader==null || !reader.HasBody || reader.Body.CodeSize!=127 || a.Body.CodeSize!=190 ||
                       reader.Body.Instructions.Count(i=>i.Offset==116 && i.Operand is MethodReference read &&
                            read.Name=="GetManifestResourceStream" && read.Parameters.Count==1)!=1 ||
                       reader.Body.Instructions.Count(i=>i.Offset==121 && i.Operand==c)!=1 ||
                       a.Body.Instructions.Count(i=>i.Offset==76 && i.Operand as string==Resource)!=1 ||
                       a.Body.Instructions.Count(i=>i.Offset==82 && i.Operand==reader)!=1 ||
                       a.Body.Instructions.Count(i=>i.Offset==92 && i.Operand as string=="valheim-vehicles-shaders")!=1 ||
                       a.Body.Instructions.Count(i=>i.Offset==98 && i.Operand is MethodReference shader &&
                           shader.Name=="LoadOptionalAssetBundleFromResources")!=1)return -1;
                }
                else if(a.Body.Instructions.Count(i=>i.Operand==c)!=1)return -1;
                return SuiteEntry.DirectoryOffset(mod,f,Resource,Size);
            }
        }
    }
}
