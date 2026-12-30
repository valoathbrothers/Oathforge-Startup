using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BepInEx;
using BepInEx.Bootstrap;

namespace Oathforge
{
    // A read can start only if every intervening assembly is known, in order,
    // and present in the current discovery results. A new or changed plugin
    // returns the request to its ordinary start. No change to the plugin list.
    internal sealed class LanguageLead
    {
        private sealed class Step
        {
            internal readonly string Id,Name,Version,Announcement;
            internal readonly Guid Module;
            internal Step(string id,string name,string version,string module)
            {
                Id=id;Name=name;Version=version;Module=new Guid(module);
                Announcement="["+name+" "+version+"] ("+id+")";
            }
        }
        private static readonly Step MaxRooms=new Step("digitalroot.mods.maxdungeonrooms","Max Dungeon Rooms","2.0.42",
            "3d4df97a-0686-455f-b4e1-57e0e2cade5f");
        private static readonly Step[] steps={
            new Step("com.frenvius.Valharvest","Valharvest","3.4.4","507f73ef-3cfc-4543-b396-a203b0020b5e"),
            new Step("com.maxsch.valheim.MultiUserChest","MultiUserChest","0.6.2","9193039f-ddb6-445b-ba99-8ba5a538206b"),
            new Step("com.ValheimModding.NewtonsoftJsonDetector","Newtonsoft.Json Detector","1.0.0","cf7d12a1-4552-4905-bb2d-7b83e74d7122"),
            new Step("com.ValheimModding.YamlDotNetDetector","YamlDotNet Detector","1.0.0","258e48bf-5df3-4a27-86c7-aa6959fbba2b"),
            new Step("dev.zolantris.inventorypatchdetector","Inventory Patch Detector","1.0.0","a97e7d60-1119-4204-b2c4-4f74185d14a8"),
            MaxRooms,
            new Step("elg.QuickTeleport","QuickTeleport","2.0.9","3281d593-3fb3-4eba-8e98-e156464a5fd3"),
            new Step("goldenrevolver.quick_stack_store","Quick Stack - Store - Sort - Trash - Restock","1.4.16","62f4d0c5-db24-4123-8adb-8e8676735d38"),
            new Step("ishid4.mods.betterarchery","Better Archery","2.0.5","9597fda4-c7b4-4262-9d1b-abce6260b6af")
        };
        // QuickTeleport is an intervening loader, not a source for our requests.
        // Pin the exact reviewed second version without changing the original plan.
        private static readonly Step Quick210=new Step("elg.QuickTeleport","QuickTeleport","2.1.0",
            "b98ace08-cc1b-41db-b11f-f88ff615ff4b");
        private static readonly Step Expand187=new Step("expand_world_data","Expand World Data","1.87",
            "646482b5-9345-49d9-9c12-866607efd1b3");
        private static readonly Step[] quickPlan=steps.Select(x=>x.Id==Quick210.Id?Quick210:x).ToArray();
        private static readonly Step[] expandedPlan=quickPlan.Select(x=>x==MaxRooms?Quick210:x==Quick210?Expand187:x).ToArray();
        private static Step[] PlanSteps(ReadSchedule plan)
        {
            if(!plan.Info.TryGetValue(Quick210.Id,out var entry) ||
                entry?.Metadata?.Version?.ToString()!=Quick210.Version)return steps;
            // The installed profile has no Max Dungeon Rooms. Expand World Data
            // follows QuickTeleport. It is a predecessor only. Its export,
            // migration and watcher setup must still run in the original order.
            return !plan.Info.ContainsKey(MaxRooms.Id) && plan.Info.ContainsKey(Expand187.Id)?expandedPlan:quickPlan;
        }
        private static bool ExactFile(Stream stream,int length,string digest)
        {
            if(stream==null || !stream.CanSeek || !stream.CanRead || stream.CanWrite || stream.Length!=length)return false;
            var saved=stream.Position;
            try
            {
                stream.Position=0;
                using(var sha=System.Security.Cryptography.SHA256.Create())
                    return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-","")==digest;
            }
            finally{stream.Position=saved;}
        }
        private static bool QuickFile(Stream stream)=>ExactFile(stream,485376,
            "C14D283BAA30EA8A0FCA5D60E71631D846198959F6A19D9912CA7319A618D660");
        private static bool QuickIdentity(Guid module,string name,Stream stream) =>
            module==Quick210.Module && name=="QuickTeleport" && QuickFile(stream);
        private static bool ExpandIdentity(Guid module,string name,Stream stream) =>
            module==Expand187.Module && name=="ExpandWorldData" && ExactFile(stream,941568,
                "712978AF288162E51600E0BE23E1A9BA0D924EA2962099AF5963A24E395D2F75");
        internal static string First=>steps[0].Announcement;
        // Inventory Patch Detector kept its ID and version in ValheimVehicles 6.0.4.
        // Pin the module seen on disk, then require that exact module at arrival.
        private static readonly Guid Vehicles604=new Guid("ee6dc9d2-94f1-44de-aa25-158972b51f2f");
        private static bool ReviewedModule(int index,Guid actual,string name,long size)
        {
            return index>=0 && index<steps.Length && (actual==steps[index].Module ||
                (actual==Vehicles604 && steps[index].Id=="dev.zolantris.inventorypatchdetector" &&
                 name=="ValheimVehicles" && size==69856256));
        }
        private readonly string[] paths;
        private readonly Guid[] modules;
        private readonly Step[] expected;
        internal readonly string[] Order;
        private int index;
        internal const string Library="[Jotunn 2.30.3] ("+SuiteEntry.Jotunn+")";
        private ReadPredecessors prior;
        internal bool AtLibrary=>prior!=null;
        // Submit the grouped streams after the real predecessor is confirmed.
        // On a shorter path the caller still has to finish Valharvest first.
        internal bool Starting=>steps.Length==9 && (AtLibrary?
            index==0 && steps[index].Id=="com.frenvius.Valharvest" :
            index==1 && steps[index].Id=="com.maxsch.valheim.MultiUserChest");
        internal static bool IncludesLibrary(ReadSchedule plan,IEnumerable<string> live)
        {
            if(plan==null || live==null)return false;
            return plan.Before(live,new[]{SuiteEntry.Jotunn,steps[0].Id},new[]{"2.30.3",steps[0].Version}) &&
                plan.Info[SuiteEntry.Jotunn].Metadata.Name=="Jotunn" &&
                Fits(plan,live.Concat(new[]{SuiteEntry.Jotunn}));
        }
        private LanguageLead(string[] order,string[] files,Guid[] ids,Step[] selected)
        {Order=order;paths=files;modules=ids;expected=selected;}
        internal static bool Fits(ReadSchedule plan,IEnumerable<string> live)
        {
            if(plan==null || live==null)return false;
            var selected=PlanSteps(plan);
            string[] ids=selected.Select(x=>x.Id).ToArray();
            return plan.Before(live,ids,selected.Select(x=>x.Version).ToArray()) &&
                plan.BeforeDragonlands(live.Concat(ids.Take(ids.Length-1))) &&
                selected.All(x=>plan.Info[x.Id].Metadata.Name==x.Name) &&
                (!selected.Contains(Expand187) || !plan.Info[Expand187.Id].Dependencies.Any());
        }
        internal static LanguageLead Check(ReadSchedule plan,string root,bool library)
        {
            string[] live=Chainloader.PluginInfos.Keys.ToArray();
            ReadPredecessors predecessor=null;
            if(library){
                if(!IncludesLibrary(plan,live) || Chainloader.PluginInfos.ContainsKey(SuiteEntry.Jotunn))return null;
                predecessor=ReadPredecessors.Check(plan,root,new[]{SuiteEntry.Jotunn});
                if(predecessor==null || !plan.Files.TryGetValue(SuiteEntry.Jotunn,out var libraryPath) ||
                   new FileInfo(libraryPath).Length!=526848 ||
                   plan.Files.Values.Count(p=>string.Equals(p,libraryPath,StringComparison.OrdinalIgnoreCase))!=1 ||
                   AppDomain.CurrentDomain.GetAssemblies().Any(a=>!a.IsDynamic &&
                       string.Equals(a.GetName().Name,"Jotunn",StringComparison.OrdinalIgnoreCase)))return null;
                live=live.Concat(new[]{SuiteEntry.Jotunn}).ToArray();
            }else if(!Fits(plan,live))return null;
            var paths=new string[steps.Length];
            var ids=new Guid[steps.Length];
            var selected=PlanSteps(plan);
            for(int i=0;i<steps.Length;i++)
            {
                var item=selected[i];
                var path=plan.Files[item.Id];
                if(!CompatibilityInput.Allowed(path,root))return null;
                using(var f=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read))
                using(var m=Mono.Cecil.ModuleDefinition.ReadModule(f))
                {
                    bool reviewed=item==Quick210 ? QuickIdentity(m.Mvid,m.Assembly.Name.Name,f) :
                        item==Expand187 ? ExpandIdentity(m.Mvid,m.Assembly.Name.Name,f) :
                        ReviewedModule(i,m.Mvid,m.Assembly.Name.Name,f.Length);
                    if(!reviewed ||
                       ResourcePolicy.Restricted(m.Assembly.Name.Name,m.Mvid))return null;
                    ids[i]=m.Mvid;
                }
                paths[i]=path;
            }
            return new LanguageLead(live.Concat(selected.Select(x=>x.Id)).ToArray(),paths,ids,selected){prior=predecessor,index=library?-1:0};
        }
        internal bool Next(string announcement)
        {
            if(index>=steps.Length || Chainloader.DependencyErrors.Count!=0 ||
                !Chainloader.PluginInfos.Keys.SequenceEqual(Order.Take(Order.Length-steps.Length+index+1)))return false;
            if(index<0){
                if(index!=-1 || !AtLibrary || announcement!=First || !prior.Arrived(1) ||
                   !StreamSuite.ReadyForLibrary(AppDomain.CurrentDomain.GetAssemblies(),out _))return false;
                index=0;
                return true;
            }
            if(!Chainloader.PluginInfos.TryGetValue(expected[index].Id,out var plugin) || plugin.Instance==null ||
                !string.Equals(plugin.Location,paths[index],StringComparison.OrdinalIgnoreCase))return false;
            var m=plugin.Instance.GetType().Module;
            if(m.ModuleVersionId!=modules[index] || ResourcePolicy.Restricted(m) || m.Assembly.IsDynamic ||
               m.Assembly.ManifestModule!=m || !string.Equals(m.Assembly.Location,paths[index],StringComparison.OrdinalIgnoreCase) ||
               plugin.Metadata.GUID!=expected[index].Id || plugin.Metadata.Name!=expected[index].Name ||
               plugin.Metadata.Version.ToString()!=expected[index].Version)return false;
            if(expected[index]==Quick210)
            {
                if(plugin.Instance.GetType().FullName!="QuickTeleport.QuickTeleportPlugin" ||
                   !CompatibilityInput.Allowed(paths[index],Paths.PluginPath+Path.DirectorySeparatorChar))return false;
                using(var f=new FileStream(paths[index],FileMode.Open,FileAccess.Read,FileShare.Read))
                    if(!QuickIdentity(m.ModuleVersionId,m.Assembly.GetName().Name,f))return false;
            }
            if(expected[index]==Expand187)
            {
                if(plugin.Instance.GetType().FullName!="ExpandWorldData.EWD" ||
                   !CompatibilityInput.Allowed(paths[index],Paths.PluginPath+Path.DirectorySeparatorChar))return false;
                using(var f=new FileStream(paths[index],FileMode.Open,FileAccess.Read,FileShare.Read))
                    if(!ExpandIdentity(m.ModuleVersionId,m.Assembly.GetName().Name,f))return false;
            }
            if(announcement!=(index+1==steps.Length ? SuiteEntry.Earlier : expected[index+1].Announcement))return false;
            ++index;
            return true;
        }
    }
}
