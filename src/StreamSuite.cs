using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace Oathforge
{
    // A client-only batch of loader requests, never a batch of plugin startups.
    // Keep all plugin code and registration on their normal thread and in order.
    internal sealed class StreamSuite
    {
        [ThreadStatic] private static StreamSuite active;
        private static readonly Type Resource=typeof(object).Assembly.GetType("System.Reflection.RuntimeAssembly+UnmanagedMemoryStreamForModule");
        private static readonly FieldInfo Owner=Resource?.GetField("module",BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance);
        private readonly ManualLogSource log;
        private readonly SuiteEntry[] entries=SuiteEntry.Members.Concat(new[]{SuiteEntry.ValheimArmory}).ToArray();
        private readonly Ticket[] pending=new Ticket[SuiteEntry.Members.Length+1];
        private int count=SuiteEntry.Members.Length;
        private MethodInfo jotunn;
        private int slot=-1,submitted,claimed,discarded,finished;
        private long waiting;
        private bool tried,earlier;
        private bool expectingLanguageOwner,advanced;
        private ReadPredecessors dragon;
        private string[] prefix,files;
        private string reason;
        private sealed class Ticket
        {
            internal FileStream lease;
            internal string path,name;
            internal long offset;
            internal AssetBundleCreateRequest request;
            internal AssetBundle ready;
        }
        private StreamSuite(ManualLogSource logger){log=logger;}
        internal static void Start(ManualLogSource logger)
        {
            if(active!=null || Owner==null || !BundleReads.CanRequest || Application.isBatchMode ||
               SystemInfo.systemMemorySize<15000 || Environment.ProcessorCount<6 ||
               typeof(TypeLoader).Module.ModuleVersionId!=new Guid("fca32019-e8e4-4f4f-9f48-9fcb90a6b753") ||
               typeof(Mono.Cecil.ModuleDefinition).Module.ModuleVersionId!=new Guid("6034b380-a22b-41a5-96c9-dc29d282c0a9"))return;
            active=new StreamSuite(logger);
            Upcoming.Start(logger);
            RegistryWindow.Start(logger);
            MemoryRequest.Start(logger);
        }
        internal static void Enter(string window)
        {
            Upcoming.Enter(window);
            RegistryWindow.Enter(window);
            var s=active;
            bool handed=s!=null && s.earlier && s.slot<0 && window==s.entries[0].Window &&
                MemoryRequest.Committed(s.advanced);
            MemoryRequest.Enter(window);
            if(s==null)return;
            if(s.slot<0)
            {
                if(s.expectingLanguageOwner)
                {
                    if(MemoryRequest.Waiting)return;
                    s.expectingLanguageOwner=false;
                    if(window!=SuiteEntry.Earlier || !MemoryRequest.Arrived || Chainloader.DependencyErrors.Count!=0)
                        s.Stop("changed predecessor");
                    return;
                }
                if(window==s.entries[0].Window)
                {
                    if(s.earlier && (!handed || !s.Prefix(0))){s.Stop("unconfirmed predecessor");return;}
                    s.slot=0;
                    return;
                }
                if(s.earlier){s.Stop("order");return;}
                var order=MemoryRequest.NextOrder;
                if((window==SuiteEntry.Earlier || order!=null) && SystemInfo.systemMemorySize>=24000 && Environment.ProcessorCount>=8)
                {
                    try {if(Clear())s.Open(true,order);}
                    catch(Exception e){s.Stop("early-"+e.GetBaseException().GetType().Name);}
                }
                return;
            }
            if((s.slot>0 || s.earlier) && s.pending[s.slot]!=null){s.Stop("unused");return;}
            if(++s.slot==s.count){s.Stop("complete");return;}
            if(window!=s.entries[s.slot].Window || !s.Prefix(s.slot))s.Stop("order");
        }
        internal static void End(){active?.Stop("end");Upcoming.End();RegistryWindow.End();MemoryRequest.End();}
        private static bool Free(MethodBase m)=>m!=null && StartupHelpers.Unmodified(m);
        internal static bool Clear()
        {
            if(!BundleReads.CanRequest)return false;
            foreach(var m in typeof(AssetBundle).GetMethods(BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Static))
                if(m.Name.StartsWith("LoadFromFile",StringComparison.Ordinal) && !Free(m))return false;
            return Free(typeof(AssetBundleCreateRequest).GetProperty("assetBundle").GetGetMethod());
        }
        internal static Module Source(Stream stream)
        {
            if(stream==null || stream.GetType()!=Resource || stream.CanWrite ||
               !stream.CanRead || !stream.CanSeek || stream.Position!=0)return null;
            return Owner.GetValue(stream) as Module;
        }
        // Prefix at a Loading event excludes the newly announced plugin.
        // Inside its real load callback BepInEx has added that one extra key.
        internal static bool Ordered(string[] expected,IEnumerable<string> actual,int completed,int length)
        {
            return expected!=null && actual!=null && length>=MembersMinimum && length<=MembersMinimum+1 &&
                expected.Length>=length && completed>=0 && completed<=length &&
                actual.SequenceEqual(expected.Take(expected.Length-length+completed));
        }
        private static int MembersMinimum=>SuiteEntry.Members.Length;
        private bool Prefix(int completed)
        {
            try
            {
                if(!Ordered(prefix,Chainloader.PluginInfos.Keys,completed,count) ||
                   Chainloader.DependencyErrors.Count!=0 || !Clear() || (earlier && (dragon==null || !dragon.Arrived(1))))return false;
                if(count>MembersMinimum && !Free(jotunn))return false;
                for(int i=0;i<completed;++i){
                    var e=entries[i];
                    if(!Chainloader.PluginInfos.TryGetValue(e.Id,out var p) || p.Instance==null ||
                       p.Metadata.GUID!=e.Id || p.Metadata.Name!=e.Name || p.Metadata.Version.ToString()!=e.Version ||
                       !string.Equals(files[i],p.Location,StringComparison.OrdinalIgnoreCase))return false;
                    var module=p.Instance.GetType().Module;
                    if(module.Assembly.IsDynamic || module.Assembly.ManifestModule!=module ||
                       module.ModuleVersionId!=e.Module || ResourcePolicy.Restricted(module) ||
                       !string.Equals(files[i],module.Assembly.Location,StringComparison.OrdinalIgnoreCase))return false;
                }
                return true;
            }
            catch(Exception){return false;}
        }
        private bool Actual(Stream stream)
        {
            var e=entries[slot];
            if(stream==null || stream.GetType()!=Resource || stream.CanWrite || !stream.CanRead ||
                !stream.CanSeek || stream.Length!=e.Bytes || stream.Position!=0 ||
                !(Owner.GetValue(stream) is Module module) || module.ModuleVersionId!=e.Module ||
                module.Assembly.IsDynamic || module.Assembly.GetName().Name!=e.Name ||
                !Chainloader.PluginInfos.TryGetValue(e.Id,out var current) ||
                !string.Equals(current.Location,module.Assembly.Location,StringComparison.OrdinalIgnoreCase) ||
                ((slot!=0 || earlier) && !string.Equals(pending[slot].path,current.Location,StringComparison.OrdinalIgnoreCase)) ||
                current.Metadata.GUID!=e.Id || current.Metadata.Name!=e.Name ||
                current.Metadata.Version.ToString()!=e.Version || Chainloader.DependencyErrors.Count!=0 ||
                (prefix!=null && !Ordered(prefix,Chainloader.PluginInfos.Keys,slot+1,count)) ||
                module.Assembly.ManifestModule!=module || ResourcePolicy.Restricted(module) ||
                !Clear() || StreamLayout.Inspect(stream)!=StreamLayout.Kind.Lzma)return false;
            bool armory=e.IsArmory;
            var caller=armory?module.GetType("ValheimArmory.ValheimArmory",true).GetMethod("LoadAssets",
                BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic):
                module.GetType(SuiteEntry.Initializer,true).GetMethod(SuiteEntry.FirstCall,
                    BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic);
            if(!Free(caller))return false;
            bool helper=!armory;
            foreach(var frame in new StackTrace(false).GetFrames()??Array.Empty<StackFrame>())
            {
                if(armory && Equals(frame.GetMethod(),jotunn) && Free(jotunn))helper=true;
                if(Equals(frame.GetMethod(),caller))return helper;
            }
            return false;
        }
        internal static bool ReadyForLibrary(Assembly[] loaded,out MethodInfo jotunn)
        {
            jotunn=null;
            if(!Chainloader.PluginInfos.TryGetValue(SuiteEntry.Jotunn,out var library) ||
               library.Instance==null || library.Metadata.Version!=new Version("2.30.3"))return false;
            var a=loaded.SingleOrDefault(x=>!x.IsDynamic && x.GetName().Name=="Jotunn");
            if(a==null || a.ManifestModule.ModuleVersionId!=new Guid("7c217502-a8f7-41ac-a39d-27d84de131ac") ||
               !string.Equals(a.Location,library.Location,StringComparison.OrdinalIgnoreCase))return false;
            jotunn=a.GetType("Jotunn.Utils.AssetUtils",true).GetMethod("LoadAssetBundleFromResources",
                new[]{typeof(string),typeof(Assembly)});
            return Free(jotunn) && jotunn.GetMethodBody().GetILAsByteArray().Length==124;
        }
        private void Open(bool advance,string[] nextOrder=null)
        {
            if(Chainloader.DependencyErrors.Count>0){Stop("dependency");return;}
            var cache=TypeLoader.LoadAssemblyCache<PluginInfo>("chainloader");
            IEnumerable<string> live=nextOrder;
            if(live==null)live=Chainloader.PluginInfos.Keys.ToArray();
            var paths=SuiteEntry.PathsFor(cache,live,
                Paths.PluginPath+Path.DirectorySeparatorChar,Paths.ProcessName,advance,out dragon,out var selectedArmory);
            if(advance && paths==null)return; // ordinary four-plugin check at AirAnimals
            if(paths==null || (!advance && !string.Equals(paths[0],Chainloader.PluginInfos[entries[0].Id].Location,
                   StringComparison.OrdinalIgnoreCase))){Stop("plan");return;}
            earlier=advance;
            if(selectedArmory!=null)entries[MembersMinimum]=selectedArmory;
            expectingLanguageOwner=advanced=nextOrder!=null;
            tried=true;
            var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var bundle in Resources.FindObjectsOfTypeAll<AssetBundle>())
                if(bundle!=null)names.Add(bundle.name);
            var loaded=AppDomain.CurrentDomain.GetAssemblies();
            for(int i=0;i<paths.Length;++i)
            {
                if(i==count && !ReadyForLibrary(loaded,out jotunn))break;
                if((i!=0 || advance) && loaded.Any(a=>!a.IsDynamic && a.GetName().Name==entries[i].Name)){Stop("loaded");return;}
                var t=new Ticket{path=paths[i]};
                pending[i]=t;
                t.lease=new FileStream(t.path,FileMode.Open,FileAccess.Read,FileShare.Read,4096,FileOptions.RandomAccess);
                t.offset=entries[i].Locate(t.lease,out t.name);
                if(t.offset<=0 || !names.Add(t.name)){Stop("resource");return;}
                if(i==count)++count;
            }
            files=paths;
            prefix=(advance ? live.Concat(new[]{MemorySource.Id}) : live.Take(live.Count()-1))
                .Concat(entries.Take(count).Select(e=>e.Id)).ToArray();
            if(!advance){pending[0].lease.Dispose();pending[0]=null;}
            for(int i=advance?0:1;i<SuiteEntry.Members.Length;++i)
            {
                if(!Submit(pending[i])){Stop("declined");return;}
            }
        }
        private bool Submit(Ticket t)
        {
            t.request=AssetBundle.LoadFromFileAsync(t.path,0,(ulong)t.offset);
            if(t.request==null)return false;
            ++submitted;
            return true;
        }
        private void Extend()
        {
            if(slot!=1 || count==SuiteEntry.Members.Length)return;
            try
            {
                if(Free(jotunn) && Submit(pending[count-1]))return;
            }
            catch(Exception){}
            Stop("extension");
        }
        private AssetBundle Wait(Ticket t)
        {
            long start=Stopwatch.GetTimestamp();
            try
            {
                var loaded=t.ready=t.request.assetBundle;
                t.request=null;
                if(loaded!=null)++finished;
                return loaded;
            }
            finally{waiting+=Stopwatch.GetTimestamp()-start;}
        }
        private void Stop(string why)
        {
            active=null;
            reason=why;
            foreach(var t in pending)
            {
                if(t==null)continue;
                try
                {
                    var unused=t.request==null?t.ready:Wait(t);
                    if(unused!=null){unused.Unload(false);++discarded;}
                }
                catch(Exception){reason="cleanup";}
                finally{try{t.lease?.Dispose();}catch(Exception){reason="cleanup";}}
            }
            if(tried)log.LogInfo("Suite requests started="+submitted+" finished="+finished+
                " claimed="+claimed+" unused="+discarded+" waitMs="+(waiting*1000/Stopwatch.Frequency)+" status="+reason+" early="+earlier+" withLanguage="+advanced);
        }
        internal static bool Take(Stream input,out long stamp,out AssetBundle result)
        {
            if(Upcoming.Take(input,out stamp,out result))return true;
            var s=active;
            if(s==null || s.slot<0 || (s.slot==0 && !s.earlier ? s.tried : s.pending[s.slot]==null))return false;
            try
            {
                s.tried=true;
                if(!s.Actual(input)){s.Stop("caller"+s.slot);return false;}
                if(s.slot==0 && !s.earlier){s.Open(false);return false;}
                var t=s.pending[s.slot];
                var start=Stopwatch.GetTimestamp();
                var loaded=s.Wait(t);
                if(loaded==null || !string.Equals(loaded.name,t.name,StringComparison.OrdinalIgnoreCase))
                {
                    s.Stop("identity");return false;
                }
                t.lease.Dispose();s.pending[s.slot]=null;
                ++s.claimed;
                BundleReads.RecordPrepared(s.entries[s.slot].Bytes);
                stamp=start;result=loaded;
                s.Extend();
                return true;
            }
            catch(Exception e){s.Stop("fallback-"+e.GetBaseException().GetType().Name);return result!=null;}
        }
    }
}
