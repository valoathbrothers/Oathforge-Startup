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
    internal sealed class Upcoming
    {
        [ThreadStatic] private static Upcoming active;
        private readonly ManualLogSource log;
        private ReadGroup group;
        private string[] windows,prefix;
        private MethodInfo library;
        private ReadPredecessors proof;
        private int position,submitted,finished,claimed,discarded;
        private long waiting;
        private readonly List<Ticket> pending=new List<Ticket>();
        private sealed class Ticket
        {
            internal OriginalRead read;
            internal FileStream lease;
            internal long offset;
            internal AssetBundleCreateRequest request;
            internal AssetBundle ready;
        }
        private Upcoming(ManualLogSource logger){log=logger;}
        internal static void Start(ManualLogSource logger){active=new Upcoming(logger);}
        internal static void End()
        {
            var s=active;
            active=null;
            if(s?.group!=null)s.Close("end");
        }
        private static bool Free(MethodBase method)=>StartupHelpers.Unmodified(method);
        internal static void Enter(string window)
        {
            var s=active;
            if(s==null)return;
            try
            {
                if(s.group!=null)
                {
                    if(s.pending.Any(t=>t.read.Index==s.position)){s.Close("unused");return;}
                    s.position++;
                    if(s.position==s.windows.Length){s.Close("complete");return;}
                    if(window!=s.windows[s.position] || !s.PrefixMatches(0) || s.proof==null ||
                       !s.proof.Arrived(s.position) || !StreamSuite.Clear())s.Close("order");
                    return;
                }
                if(ReadGroup.IsStart(window))s.Open(window);
            }
            catch(Exception e){s.Close("plan-"+e.GetBaseException().GetType().Name);}
        }
        private bool PrefixMatches(int extra)
        {
            return Chainloader.DependencyErrors.Count==0 &&
                Chainloader.PluginInfos.Keys.SequenceEqual(prefix.Take(prefix.Length-group.Ids.Length+position+extra));
        }
        private void Open(string window)
        {
            if(!StreamSuite.Clear() || Chainloader.DependencyErrors.Count!=0)return;
            submitted=finished=claimed=discarded=position=0;
            waiting=0;
            var root=Paths.PluginPath+Path.DirectorySeparatorChar;
            var plan=ReadSchedule.Create(TypeLoader.LoadAssemblyCache<PluginInfo>("chainloader"),root,Paths.ProcessName);
            var next=ReadGroup.Select(window,plan,Chainloader.PluginInfos.Keys,root,out windows);
            if(next==null)return;
            if(next.Ids[0]=="Therzie.Armory" && (SystemInfo.systemMemorySize<24000 || Environment.ProcessorCount<8))return;
            var verified=ReadPredecessors.Check(plan,root,next.Ids);
            if(verified==null)return;
            proof=verified;
            group=next;
            prefix=Chainloader.PluginInfos.Keys.Concat(group.Ids).ToArray();
            var loaded=AppDomain.CurrentDomain.GetAssemblies();
            if(!group.LoadsLibrary && !StreamSuite.ReadyForLibrary(loaded,out library)){Close("library");return;}
            var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var b in Resources.FindObjectsOfTypeAll<AssetBundle>())if(b!=null)names.Add(b.name);
            foreach(var spec in next.Reads)
            {
                string id=spec.Vehicles?ReadGroup.Vehicles:next.Ids[spec.Index];
                string path=plan.Files[id];
                var a=loaded.SingleOrDefault(x=>!x.IsDynamic && x.GetName().Name==spec.Name);
                if(spec.Vehicles ? (a==null || a.ManifestModule.ModuleVersionId!=spec.Module ||
                    !string.Equals(a.Location,path,StringComparison.OrdinalIgnoreCase)) : a!=null)
                {Close("assembly");return;}
                if(!names.Add(spec.Label)){Close("existing");return;}
                var ticket=new Ticket{read=spec};
                pending.Add(ticket);
                ticket.lease=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,4096,FileOptions.RandomAccess);
                ticket.offset=spec.Locate(ticket.lease);
                if(ticket.offset<=0){Close("resource");return;}
            }
            foreach(var t in pending)
            {
                t.request=AssetBundle.LoadFromFileAsync(t.lease.Name,0,(ulong)t.offset);
                if(t.request==null){Close("declined");return;}
                ++submitted;
            }
        }
        private void Wait(Ticket t)
        {
            long start=Stopwatch.GetTimestamp();
            try
            {
                if(t.request==null)return;
                t.ready=t.request.assetBundle;
                t.request=null;
                if(t.ready!=null)++finished;
            }
            finally{waiting+=Stopwatch.GetTimestamp()-start;}
        }
        private void Close(string reason)
        {
            var closing=group;
            group=null;proof=null;
            if(closing==null)return;
            foreach(var t in pending)
            {
                try
                {
                    Wait(t);
                    if(t.ready!=null){t.ready.Unload(false);++discarded;}
                }
                catch(Exception){reason="cleanup";}
                finally{try{t.lease?.Dispose();}catch(Exception){reason="cleanup";}}
            }
            pending.Clear();
            prefix=windows=null;library=null;
            log.LogInfo("Adjacent requests group="+closing.Reads[0].Name+" started="+submitted+
                " finished="+finished+" claimed="+claimed+" unused="+discarded+" waitMs="+
                (waiting*1000/Stopwatch.Frequency)+" status="+reason+" trigger="+closing.Ids[0]);
        }
        private bool Caller(Module module,Ticket t)
        {
            if(module.ModuleVersionId!=t.read.Module || module.Assembly.IsDynamic ||
               module.Assembly.GetName().Name!=t.read.Name || !string.Equals(t.lease.Name,
               module.Assembly.Location,StringComparison.OrdinalIgnoreCase) || !PrefixMatches(1) ||
               !StreamSuite.Clear())return false;
            var caller=module.GetType(t.read.Type,true).GetMethod(t.read.Method,
                BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.Static);
            if(!Free(caller))return false;
            if(t.read.RetainedVehicle)
            {
                const BindingFlags flags=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.Static;
                var host=caller.DeclaringType;
                var source=host.GetMethod("LoadAssetBundleFromResources",flags);
                var init=host.GetMethod("InitValheimVehiclesAssetBundle",flags);
                if(source==null || init==null || !Free(source) || !Free(init))return false;
                // Do not infer identity from byte count. Require the same three
                // frames that own the reviewed primary stream. A different helper,
                // a changed method or an inlined frame takes the normal path.
                var order=new MethodBase[]{caller,source,init};
                int index=0;
                foreach(var frame in new StackTrace(false).GetFrames()??Array.Empty<StackFrame>())
                {
                    var method=frame.GetMethod();
                    if(method?.DeclaringType!=host)continue;
                    if(!Equals(method,order[index]))return false;
                    if(++index==order.Length)return true;
                }
                return false;
            }
            if(group.LoadsLibrary && !StreamSuite.ReadyForLibrary(
                AppDomain.CurrentDomain.GetAssemblies(),out library))return false;
            bool helper=!t.read.Library;
            foreach(var frame in new StackTrace(false).GetFrames()??Array.Empty<StackFrame>())
            {
                var m=frame.GetMethod();
                if(t.read.Library && Equals(m,library) && Free(library))helper=true;
                if(Equals(m,caller))return helper;
            }
            return false;
        }
        internal static bool Take(Stream input,out long stamp,out AssetBundle result)
        {
            result=null;stamp=0;
            var s=active;
            if(s?.group==null || s.pending.Count==0 || s.pending[0].read.Index!=s.position)return false;
            var ticket=s.pending[0];
            try
            {
                if((ticket.read.Locations || ticket.read.RetainedVehicle) && input.Length!=ticket.read.Size)return false;
                var module=StreamSuite.Source(input);
                if(module==null || input.Length!=ticket.read.Size || !s.Caller(module,ticket) ||
                    StreamLayout.Inspect(input)!=StreamLayout.Kind.Lzma)
                {s.Close("caller");return false;}
                var start=Stopwatch.GetTimestamp();
                s.Wait(ticket);
                if(ticket.ready==null || ticket.ready.name!=ticket.read.Label)
                {s.Close("identity");return false;}
                ticket.lease.Dispose();
                s.pending.RemoveAt(0);
                ++s.claimed;
                result=ticket.ready;stamp=start;
                BundleReads.RecordPrepared(ticket.read.Size);
                return true;
            }
            catch(Exception e){s.Close("fallback-"+e.GetBaseException().GetType().Name);return result!=null;}
        }
    }
}
