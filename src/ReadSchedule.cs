using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BepInEx;
using BepInEx.Bootstrap;

namespace Oathforge
{
    // A snapshot of BepInEx's discovery input, never a saved prediction.
    internal sealed class ReadSchedule
    {
        internal readonly Dictionary<string,PluginInfo> Info;
        internal readonly Dictionary<string,string> Files;
        internal readonly string[] Sorted;
        private ReadSchedule(Dictionary<string,PluginInfo> info,Dictionary<string,string> files,string[] sorted)
        {
            Info=info;
            Files=files;
            Sorted=sorted;
        }
        internal static ReadSchedule Create(Dictionary<string,CachedAssembly<PluginInfo>> cache,string root,string process)
        {
            // A damaged or partially rebuilt loader cache must not drive early
            // reads. Do not repair another plugin's metadata or persist a plan.
            if(cache==null || cache.Count>1024 || cache.Count==0 ||
               string.IsNullOrEmpty(root) || root[root.Length-1]!=Path.DirectorySeparatorChar ||
               string.IsNullOrEmpty(process))return null;
            try{return Build(cache,root,process);}
            catch(Exception){return null;}
        }
        private static ReadSchedule Build(Dictionary<string,CachedAssembly<PluginInfo>> cache,string root,string process)
        {
            if(!IndexSafety.LocalDirectory(root.Substring(0,root.Length-1)))return null;
            var directories=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var order=new SortedDictionary<string,IEnumerable<string>>(StringComparer.InvariantCultureIgnoreCase);
            var info=new Dictionary<string,PluginInfo>();
            var files=new Dictionary<string,string>();
            foreach(var pair in cache)
            {
                string path=pair.Key;
                if(!path.StartsWith(root,StringComparison.OrdinalIgnoreCase) || path.Length>240 ||
                   !paths.Add(path) || path.IndexOf(':',2)>=0 || pair.Value?.CacheItems==null ||
                   !string.Equals(Path.GetFullPath(path),path,StringComparison.Ordinal) ||
                   !IndexSafety.IsPlain(path) || File.GetLastWriteTimeUtc(path).Ticks!=pair.Value.Timestamp)return null;
                for(var dir=Path.GetDirectoryName(path);dir.Length>=root.Length;dir=Path.GetDirectoryName(dir))
                {
                    if(!directories.Add(dir))break;
                    if((File.GetAttributes(dir)&FileAttributes.ReparsePoint)!=0)return null;
                }
                foreach(var plugin in pair.Value.CacheItems)
                {
                    if(plugin?.Metadata?.Version==null || string.IsNullOrEmpty(plugin.Metadata.Name))return null;
                    string id=plugin.Metadata.GUID;
                    if(string.IsNullOrEmpty(id) || order.ContainsKey(id) || info.Count>=1024 ||
                       (plugin.Processes.Any() && !plugin.Processes.Any(p=>string.Equals(
                           p.ProcessName.Replace(".exe",""),process,StringComparison.InvariantCultureIgnoreCase))))return null;
                    info.Add(id,plugin);
                    files.Add(id,path);
                    order.Add(id,plugin.Dependencies.Select(d=>d.DependencyGUID).ToArray());
                }
            }
            foreach(var plugin in info.Values)
                if(plugin.Incompatibilities.Any(x=>info.ContainsKey(x.IncompatibilityGUID)))return null;
            var sorted=Utility.TopologicalSort(order.Keys,id=>order.TryGetValue(id,out var deps)?deps:Array.Empty<string>())
                .Where(info.ContainsKey).ToArray();
            return new ReadSchedule(info,files,sorted);
        }
        // The early translation lookup can expose a wait on the following
        // asset. Only overlap the existing read with the reviewed predecessor.
        internal bool BeforeDragonlands(IEnumerable<string> live)
        {
            const string first="ishid4.mods.betterarchery",second="M2Valheim.Dragonlands";
            return Before(live,new[]{first,second},new[]{"2.0.5","1.1.2"}) &&
                Info[first].Metadata.Name=="Better Archery" && Info[second].Metadata.Name=="Dragonlands" &&
                !Info[second].Dependencies.Any();
        }
        // BepInEx emits Loading before it creates or inserts the next plugin.
        internal bool Before(IEnumerable<string> live,string[] ids,string[] versions)
        {
            if(live==null || ids==null || versions==null || ids.Length==0 || ids.Length!=versions.Length)return false;
            int at=Array.IndexOf(Sorted,ids[0]);
            if(at<0 || at+ids.Length>Sorted.Length || !live.SequenceEqual(Sorted.Take(at)))return false;
            for(int i=0;i<ids.Length;i++)
            {
                if(Sorted[at+i]!=ids[i])return false;
                var p=Info[ids[i]];
                if(p.Metadata.Version.ToString()!=versions[i] || p.Processes.Any())return false;
                foreach(var dep in p.Dependencies)
                {
                    if(!Info.TryGetValue(dep.DependencyGUID,out var other))
                    {
                        if(dep.Flags==BepInDependency.DependencyFlags.SoftDependency)continue;
                        return false;
                    }
                    if(dep.MinimumVersion>other.Metadata.Version || Array.IndexOf(Sorted,dep.DependencyGUID)>=at+i)return false;
                }
            }
            return true;
        }
    }
}
