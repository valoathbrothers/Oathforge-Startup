using System;
using System.IO;
using System.Linq;
using BepInEx.Bootstrap;

namespace Oathforge
{
    // Never start a request across an unfamiliar plugin, even for a rebuild
    // whose discovery flags, mod version and last write time look unchanged.
    // This object keeps only identity and path strings for one short window.
    internal sealed class ReadPredecessors
    {
        private sealed class Entry
        {
            internal readonly string Id,Title,Version;
            internal readonly Guid Module;
            internal Entry(string id,string title,string version,string module)
            {
                Id=id;Title=title;Version=version;Module=new Guid(module);
            }
        }
        private static readonly Entry[] supported={
            new Entry("advize.PlantEasily","PlantEasily","2.3.1","352cb100-af13-4ddf-b73b-d6ef33172bd8"),
            new Entry("advize.PlantEverything","PlantEverything","1.21.4","6a9bbd85-0969-406f-b119-e7fd6e9d104d"),
            new Entry("aedenthorn.CraftFromContainers","Craft From Containers","4.1.0","b1b5a5e0-4229-46f5-b083-2bc89618513a"),
            new Entry("blacks7ar.MagicPlugin","MagicPlugin","2.2.2","54162f35-ce8b-4fc7-9051-df9e944991b0"),
            new Entry("southsil.SouthsilArmor","SouthsilArmor","3.2.3","c5f0e9ab-5438-4fd2-9d7f-ac8e2f189ecf"),
            new Entry("Therzie.Armory","Armory","1.5.0","f1036390-0b10-4fbc-af15-901a45814f13"),
            new Entry("Therzie.Armory","Armory","1.5.2",RegistrySet.Armory152),
            new Entry("com.jotunn.jotunn","Jotunn","2.30.3","7c217502-a8f7-41ac-a39d-27d84de131ac"),
            new Entry("com.frenvius.Valharvest","Valharvest","3.4.4","507f73ef-3cfc-4543-b396-a203b0020b5e"),
            new Entry("M2Valheim.Dragonlands","Dragonlands","1.1.2","783be135-6145-4f06-9ca5-320cc93934df"),
            new Entry(Plugin.Id,"Oathforge Startup Public",Plugin.Version,typeof(ReadPredecessors).Module.ModuleVersionId.ToString()),
            new Entry("odinplus.TeleportBoats","TeleportBoats","0.1.9","519694a4-1fb9-4e17-80d8-aef00e54f6e0"),
            new Entry("odinplus.TeleportCreatures","TeleportCreatures","0.4.1","5a122ade-6846-4574-ba20-30a8a6bc8bc6"),
            new Entry("odinplus.TeleportCarts","TeleportCarts","0.3.1","ff377c1d-be94-47a5-97c0-e210e8c3afe9"),
            new Entry("odinplus.TeleportEverything","TeleportEverything","3.0.20","6db1aad5-6815-4d44-ade0-4229169cec49"),
            new Entry("Raelaziel.OdinArchitect","OdinArchitect","1.9.6","49f3e069-ed67-45b9-8071-b75eecd57515"),
            new Entry("Raelaziel.OdinHorse","OdinHorse","1.9.5","5fa6b146-7efe-4e9e-afe4-e17a0901ec25"),
            new Entry("Raelaziel.OdinArchitect","OdinArchitect","1.9.8","09faa9eb-501f-476a-9fec-dd8cd25f5b83"),
            new Entry("Raelaziel.OdinHorse","OdinHorse","1.9.6","38782de7-8637-4d20-806f-41b980fec887"),
            new Entry("Raelaziel.OdinArchitect","OdinArchitect","1.9.10",ReadGroup.Architect1910),
            new Entry("Raelaziel.OdinHorse","OdinHorse","1.9.8",ReadGroup.Horse198),
            new Entry("valheimmods.ValPerfMonitor","ValPerfMonitor","1.6.1","4a7810a6-0501-4117-9d47-e8e7c780b81c"),
            new Entry("Therzie.Monstrum","Monstrum","1.7.0","04fb4363-eb91-4681-8989-4922509c3288"),
            new Entry("Therzie.Monstrum","Monstrum","1.7.1",TherzieBindings.Monstrum),
            new Entry("Therzie.Monstrum","Monstrum","1.7.2","10e5daf2-abfb-4825-a79a-786a45709a61"),
            new Entry("Therzie.Monstrum","Monstrum","1.7.4","614526f7-9cda-4c9b-a5ec-324c820cdef5"),
            new Entry("warpalicious.More_World_Locations_AIO","More_World_Locations_AIO","5.5.0","5ac6f313-4105-4f05-8890-0b8d04af2e11"),
            new Entry("warpalicious.More_World_Locations_AIO","More_World_Locations_AIO","5.4.0","31727763-8d68-4f28-85b3-a46bc56e325f"),
            new Entry("warpalicious.More_World_Locations_AIO","More_World_Locations_AIO","5.3.1","3ca08b3e-c409-4620-8be4-1d66ee9fdfaf"),
            new Entry("zolantris.ZdoWatcher","ZdoWatcher","1.2.0","b4ea38eb-51dd-4f37-b1c7-19566404f416"),
            new Entry("zolantris.DynamicLocations","DynamicLocations","1.2.0","ab871817-dc28-4a9d-beb4-caa4a6f703b8"),
            new Entry("zolantris.ValheimRAFT","ValheimRAFT","5.1.4","994c85b1-031c-4e68-b1f2-4b4a18faa9b5"),
            new Entry("zolantris.ZdoWatcher","ZdoWatcher","1.2.0","f3c43e77-958a-4627-983e-a7da35a650ed"),
            new Entry("zolantris.DynamicLocations","DynamicLocations","1.2.0","1fc135d9-bf69-4c96-93bf-8a0a2fa84e43"),
            new Entry("zolantris.ValheimRAFT","ValheimRAFT","6.0.4","c3533e4c-90e3-4869-97f5-d9d3560c7f9c")
        };
        private readonly Entry[] items;
        private readonly string[] paths;
        private ReadPredecessors(int length){items=new Entry[length];paths=new string[length];}
        internal static bool Matches(string id,string title,string version,Guid module)
        {
            foreach(var item in supported)
                if(item.Id==id && item.Version==version && item.Title==title && item.Module==module)return true;
            return false;
        }
        internal static ReadPredecessors Check(ReadSchedule plan,string root,string[] ids)
        {
            if(plan==null || ids==null || ids.Length==0 || ids.Length>16 ||
               typeof(Mono.Cecil.ModuleDefinition).Module.ModuleVersionId!=new Guid("6034b380-a22b-41a5-96c9-dc29d282c0a9"))return null;
            var proof=new ReadPredecessors(ids.Length);
            for(int i=0;i<ids.Length;i++){
                var id=ids[i];
                if(!plan.Info.TryGetValue(id,out var item) || item?.Metadata?.GUID!=id)return null;
                var version=item.Metadata.Version.ToString();
                if(!supported.Any(x=>x.Id==id && x.Version==version && x.Title==item.Metadata.Name) ||
                   !plan.Files.TryGetValue(id,out var path) || !CompatibilityInput.Allowed(path,root))return null;
                using(var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read))
                using(var mod=Mono.Cecil.ModuleDefinition.ReadModule(input))
                {
                    if(ResourcePolicy.Restricted(mod.Assembly.Name.Name,mod.Mvid))return null;
                    var expected=supported.SingleOrDefault(x=>x.Id==id && x.Version==version &&
                        x.Title==item.Metadata.Name && x.Module==mod.Mvid);
                    if(expected==null)return null;
                    // The bundled utilities kept their versions. Never mix the old and new families.
                    if(id=="zolantris.ZdoWatcher" || id=="zolantris.DynamicLocations"){
                        if(!plan.Info.TryGetValue("zolantris.ValheimRAFT",out var boat))return null;
                        bool newer=expected.Module==new Guid("f3c43e77-958a-4627-983e-a7da35a650ed") ||
                                   expected.Module==new Guid("1fc135d9-bf69-4c96-93bf-8a0a2fa84e43");
                        if(boat.Metadata.Version.ToString()!=(newer?"6.0.4":"5.1.4"))return null;
                    }
                    proof.items[i]=expected;
                }
                proof.paths[i]=path;
            }
            return proof;
        }
        private bool AtPath(int i,System.Reflection.Module module)
        {
            return module!=null && !module.Assembly.IsDynamic && !ResourcePolicy.Restricted(module) &&
                module.Assembly.ManifestModule==module &&
                string.Equals(paths[i],module.Assembly.Location,StringComparison.OrdinalIgnoreCase);
        }
        // A request can originate in the middle of a verified item constructor.
        // BepInEx may not have assigned Instance until Awake returns. In this one
        // case require the exact executing assembly and matching plugin record.
        internal bool Initializing(System.Reflection.Assembly owner)
        {
            if(owner==null || owner.IsDynamic || items.Length!=2 || items[0].Id!="southsil.SouthsilArmor" ||
                !Chainloader.PluginInfos.TryGetValue(items[0].Id,out var p) || p.Metadata.GUID!=items[0].Id ||
                !string.Equals(paths[0],p.Location,StringComparison.OrdinalIgnoreCase) ||
                (!ReferenceEquals(p.Instance,null) && p.Instance.GetType().Assembly!=owner))return false;
            var mod=owner.ManifestModule;
            return AtPath(0,mod) && Matches(items[0].Id,p.Metadata.Name,p.Metadata.Version.ToString(),mod.ModuleVersionId);
        }
        // The loader announces the next plugin before its instance exists.
        // Revalidate the preceding one against the module that really loaded.
        internal bool Arrived(int count)
        {
            if(count<0 || count>items.Length)return false;
            for(int i=0;i<count;i++){
                var id=items[i].Id;
                if(!Chainloader.PluginInfos.TryGetValue(id,out var p) || p.Instance==null || p.Metadata.GUID!=id ||
                   !string.Equals(paths[i],p.Location,StringComparison.OrdinalIgnoreCase))return false;
                var mod=p.Instance.GetType().Module;
                if(!AtPath(i,mod) || mod.ModuleVersionId!=items[i].Module ||
                   !Matches(id,p.Metadata.Name,p.Metadata.Version.ToString(),mod.ModuleVersionId))return false;
            }
            return true;
        }
    }
}
