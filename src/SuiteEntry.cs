using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Reflection;
using BepInEx;
using BepInEx.Bootstrap;
using Mono.Cecil;

namespace Oathforge
{
    // This is a single reviewed sequence, not a prediction from filenames.
    // Rely on the actual BepInEx sort and verify the running prefix as well.
    internal sealed class SuiteEntry
    {
        internal static readonly SuiteEntry[] Members={
            new SuiteEntry("AirAnimals","0.3.2","3157dd99-5113-49dc-b7d9-ad95129edf9c",17253376,16985183),
            new SuiteEntry("OdinShip","0.8.8","d4b47e47-349d-40df-90fe-d953f3f019e0",40244736,39993349),
            new SuiteEntry("SeaAnimals","0.3.9","066c320c-27f7-4053-9278-a465190f7edb",27876352,27614775),
            new SuiteEntry("TheFisher","0.3.9","40336f7b-7a0e-41ee-8f6d-a22d7ef601d1",71455744,70609904)
        };
        internal const string Initializer="ValheimAudio.ValheimSfxMixerFix";
        internal const string FirstCall="RouteEmbeddedBundlesToSfx";
        internal static readonly SuiteEntry ValheimArmory=new SuiteEntry("ValheimArmory","1.38.1",
            "4e348304-4e74-4705-be94-88c5a2565ff5",30219264,28944204,"MidnightsFX.ValheimArmory");
        internal static readonly SuiteEntry Armory139=new SuiteEntry("ValheimArmory","1.39.0",
            "6f939046-48d9-4986-89a7-bad7d4aa2630",37295104,30691921,"MidnightsFX.ValheimArmory");
        internal static readonly SuiteEntry Armory1391=new SuiteEntry("ValheimArmory","1.39.1",
            "6bf896db-f4ae-4380-a577-ceeb9ac7a80f",37291520,30687301,"MidnightsFX.ValheimArmory");
        private bool WithCompanion=>this==Armory139 || this==Armory1391;
        internal bool IsArmory=>this==ValheimArmory || WithCompanion;
        internal const string Jotunn="com.jotunn.jotunn";
        private const string ArmoryResource="ValheimArmory.AssetsEmbedded.vabundle";
        internal readonly string Id,Name,Version,Window;
        internal readonly Guid Module;
        internal readonly int FileBytes,Bytes;
        private SuiteEntry(string name,string version,string id,int size,int bytes,string plugin=null)
        {
            Name=name;
            Version=version;
            Id=plugin??"marlthon."+Name;
            Window="["+Name+" "+Version+"] ("+Id+")";
            Module=new Guid(id);
            FileBytes=size;
            Bytes=bytes;
        }
        internal static bool Consecutive(string[] scheduled,IEnumerable<string> live)
        {
            int index=Array.IndexOf(scheduled,Members[0].Id);
            return index>=0 && index+Members.Length<=scheduled.Length &&
                scheduled.Skip(index).Take(Members.Length).SequenceEqual(Members.Select(e=>e.Id)) &&
                live.SequenceEqual(scheduled.Take(index+1));
        }
        internal const string Earlier="[Dragonlands 1.1.2] (M2Valheim.Dragonlands)";
        internal static string[] PathsFor(Dictionary<string,CachedAssembly<PluginInfo>> cache,
                                          IEnumerable<string> live,string root,string process,bool earlier=false)
            =>PathsFor(cache,live,root,process,earlier,out _,out _);
        internal static string[] PathsFor(Dictionary<string,CachedAssembly<PluginInfo>> cache,
                                          IEnumerable<string> live,string root,string process,bool earlier,
                                          out ReadPredecessors dragon,out SuiteEntry selectedArmory)
        {
            dragon=null;
            selectedArmory=null;
            var plan=ReadSchedule.Create(cache,root,process);
            if(plan==null)return null;
            var info=plan.Info;
            var files=plan.Files;
            var sorted=plan.Sorted;
            foreach(var e in Members)
                if(!info.TryGetValue(e.Id,out var p) || p.Metadata.Version.ToString()!=e.Version ||
                   p.Metadata.Name!=e.Name || p.Dependencies.Any() || p.Processes.Any() ||
                   p.Incompatibilities.Any(x=>info.ContainsKey(x.IncompatibilityGUID)) ||
                   !CompatibilityInput.Allowed(files[e.Id],root) ||
                   new FileInfo(files[e.Id]).Length!=e.FileBytes || cache[files[e.Id]].CacheItems.Count!=1)return null;
            if(earlier)
            {
                var start=new[]{"M2Valheim.Dragonlands",Members[0].Id};
                if(!plan.Before(live,start,new[]{"1.1.2",Members[0].Version}) ||
                    info[start[0]].Metadata.Name!="Dragonlands" || info[start[0]].Dependencies.Any() ||
                    (dragon=ReadPredecessors.Check(plan,root,new[]{start[0]}))==null)return null;
                live=live.Concat(start);
            }
            if(!Consecutive(sorted,live))return null;
            var paths=Members.Select(e=>files[e.Id]).ToList();
            var version=info.TryGetValue(Armory139.Id,out var armory)?armory.Metadata.Version.ToString():null;
            var optional=version==Armory1391.Version?Armory1391:version==Armory139.Version?Armory139:ValheimArmory;
            int next=Array.IndexOf(sorted,Members[0].Id)+Members.Length;
            if(next<sorted.Length && sorted[next]==optional.Id && live.Contains(Jotunn) &&
                info.TryGetValue(Jotunn,out var library) && library.Metadata.Version==new Version(2,30,3) &&
                info.TryGetValue(optional.Id,out var extra) && extra.Metadata.Version.ToString()==optional.Version &&
                extra.Metadata.Name==optional.Name && optional.ArmoryDependencies(extra.Dependencies,
                    library.Metadata.Version,info.Keys) &&
                !extra.Processes.Any() && !extra.Incompatibilities.Any() &&
                CompatibilityInput.Allowed(files[optional.Id],root) &&
                new FileInfo(files[optional.Id]).Length==optional.FileBytes &&
                cache[files[optional.Id]].CacheItems.Count==1)
            {
                selectedArmory=optional;
                paths.Add(files[optional.Id]);
            }
            return paths.ToArray();
        }
        // 1.39.0 introduced an optional companion. Only the exact declaration
        // with the companion absent was reviewed for this read. Keep the
        // ordinary order whenever the companion is installed or metadata drifts.
        private bool ArmoryDependencies(IEnumerable<BepInDependency> dependencies,Version version,IEnumerable<string> installed)
        {
            if(!IsArmory || dependencies==null || version==null || installed==null)return false;
            var deps=dependencies.ToArray();
            if(deps.Length!=(WithCompanion?2:1) || deps.Any(d=>d==null))return false;
            if(deps.Count(d=>d.DependencyGUID==Jotunn && d.Flags==BepInDependency.DependencyFlags.HardDependency &&
                    d.MinimumVersion<=version)!=1)return false;
            if(this==ValheimArmory)return true;
            const string extension="MidnightsFX.ValheimArmoryEvolution";
            return deps.Count(d=>d.DependencyGUID==extension && d.Flags==BepInDependency.DependencyFlags.SoftDependency)==1 &&
                !installed.Contains(extension,StringComparer.OrdinalIgnoreCase);
        }
        private const BindingFlags Hidden=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
        private static object Value(object value,string key)=>value.GetType().GetField(key,Hidden).GetValue(value);
        private string ArmoryName(ModuleDefinition mod)
        {
            var t=mod.GetType("ValheimArmory.ValheimArmory");
            var awake=t?.Methods.SingleOrDefault(m=>m.Name=="Awake");
            var read=t?.Methods.SingleOrDefault(m=>m.Name=="LoadAssets");
            if(awake==null || !awake.HasBody || awake.Body.CodeSize!=(WithCompanion?332:327) ||
               read==null || !read.HasBody || read.Body.CodeSize!=147)return null;
            var ops=awake.Body.Instructions;
            if(ops.Count<10 || ops[8].Operand!=read ||
               ops.Take(9).Any(i=>i.OpCode.FlowControl==Mono.Cecil.Cil.FlowControl.Cond_Branch ||
                    i.OpCode.FlowControl==Mono.Cecil.Cil.FlowControl.Branch))return null;
            var code=read.Body.Instructions;
            if(code.Count(i=>i.Offset==63 && (i.Operand as string)==ArmoryResource)!=1 ||
               code.Count(i=>i.Offset==83 && i.Operand is MethodReference call &&
                    call.DeclaringType.FullName=="Jotunn.Utils.AssetUtils" &&
                    call.Name=="LoadAssetBundleFromResources" && call.Parameters.Count==2)!=1)return null;
            return ArmoryResource;
        }
        private string AnimalName(ModuleDefinition mod)
        {
            var awake=mod.GetType(Name+"."+Name+"Plugin")?.Methods.SingleOrDefault(m=>m.Name=="Awake");
            var source=mod.GetType(Initializer)?.Methods.SingleOrDefault(m=>m.Name==FirstCall);
            if(awake==null || !awake.HasBody || source==null || !source.HasBody || !source.IsStatic ||
               source.Body.CodeSize!=161 || source.Parameters.Count!=1 ||
               source.Parameters[0].ParameterType.FullName!="BepInEx.BaseUnityPlugin")return null;
            var ops=awake.Body.Instructions;
            if(ops.Count<4 || ops[0].OpCode.Code!=Mono.Cecil.Cil.Code.Nop ||
               ops[1].OpCode.Code!=Mono.Cecil.Cil.Code.Ldarg_0 || ops[2].OpCode.Code!=Mono.Cecil.Cil.Code.Call ||
               ops[2].Operand!=source)return null;
            var calls=source.Body.Instructions;
            if(calls.Count(i=>i.Operand is MethodReference mr && mr.Name=="LoadFromStream" &&
               mr.DeclaringType.FullName=="UnityEngine.AssetBundle" && mr.Parameters.Count==1)!=1)return null;
            return mod.Resources.SingleOrDefault(x=>x.Name.StartsWith(Name+".assets.",StringComparison.Ordinal))?.Name;
        }
        // Check method shape and the manifest directory. Read only the four-byte
        // length and the bounded format directory. Unity reads the actual bundle.
        internal long Locate(FileStream file,out string expectedName)
        {
            expectedName=null;
            if(file.CanWrite || !file.CanSeek || !file.CanRead || file.Position!=0 || file.Length!=FileBytes ||
               typeof(ModuleDefinition).Module.ModuleVersionId!=new Guid("6034b380-a22b-41a5-96c9-dc29d282c0a9"))return -1;
            using(var mod=ModuleDefinition.ReadModule(file))
            {
                if(mod.Mvid!=Module || mod.Assembly.Name.Name!=Name || mod.Resources.Count>(WithCompanion?38:this==ValheimArmory?37:4) ||
                    ResourcePolicy.Restricted(Name,Module))return -1;
                string full=IsArmory?ArmoryName(mod):AnimalName(mod);
                if(string.IsNullOrEmpty(full))return -1;
                expectedName=IsArmory?"vabundle":full.Substring((Name+".assets.").Length);
                return string.IsNullOrEmpty(expectedName)?-1:DirectoryOffset(mod,file,full,Bytes);
            }
        }
        internal static long DirectoryOffset(ModuleDefinition mod,FileStream file,string full,int bytes)
        {
            if(bytes<=0 || string.IsNullOrEmpty(full) || ResourcePolicy.Restricted(mod.Assembly.Name.Name,mod.Mvid))return -1;
            var resource=mod.Resources.SingleOrDefault(x=>x.Name==full);
            if(!(resource is EmbeddedResource))return -1;
            var image=Value(mod,"Image");
            var table=Value(image,"Resources");
            uint address=(uint)image.GetType().GetMethod("ResolveVirtualAddress",Hidden).Invoke(image,
                new[]{Value(table,"VirtualAddress")});
            long end=(long)address+(uint)Value(table,"Size");
            long at=(long)address+(uint)Value(resource,"offset");
            if(address==0 || end>file.Length || end<=address || at<address || at+4+bytes>end)return -1;
            var size=new byte[4];
            file.Position=at;
            if(file.Read(size,0,4)!=4 || BitConverter.ToInt32(size,0)!=bytes)return -1;
            if(StreamLayout.Inspect(file,at+4,bytes)!=StreamLayout.Kind.Lzma)return -1;
            return at+4;
        }
    }
}
