using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Collections;
using System.Diagnostics;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace Oathforge
{
    // Only submit native reads when a known manager deliberately asks Unity
    // for the already open bundle before its ordinary fallback. No insertion
    // into its dictionaries and no changes to its registration callbacks.
    internal sealed class RegistryWindow
    {
        [ThreadStatic] private static RegistryWindow enabled;
        private readonly ManualLogSource logger;
        private RegistrySet group;
        private ReadPredecessors proof;
        private string[] windows,order;
        private int cursor,started,done,claimed;
        private bool handed;
        private long waiting;
        private FileStream file;
        private AssetBundleCreateRequest[] requests;
        private AssetBundle[] loaded;
        private RegistryWindow(ManualLogSource log){logger=log;}
        internal static void Start(ManualLogSource log)
        {
            if(SystemInfo.systemMemorySize<24000 || Environment.ProcessorCount<8)return;
            var s=enabled=new RegistryWindow(log);
            // Use the rest of our own initialization when PlantEasily is next.
            // The first real announcement must still agree with the plan.
            try
            {
                s.Prepare(RegistrySet.Magic,false);
                if(s.group==RegistrySet.Magic)s.cursor=-1;
            }
            catch(Exception e){s.Close("initial-"+e.GetBaseException().GetType().Name);}
        }
        internal static void End()
        {
            var s=enabled;
            enabled=null;
            if(s?.group!=null)s.Close("end");
        }
        private static bool Free(MethodInfo method)=>method!=null && StartupHelpers.Unmodified(method);
        private static bool Clear()
        {
            var find=typeof(Resources).GetMethods().Single(m=>m.Name=="FindObjectsOfTypeAll" && m.IsGenericMethodDefinition);
            return StreamSuite.Clear() && Free(find) && Free(find.MakeGenericMethod(typeof(AssetBundle))) &&
                Free(typeof(Resources).GetMethod("FindObjectsOfTypeAll",new[]{typeof(Type)})) &&
                Free(typeof(UnityEngine.Object).GetProperty("name").GetGetMethod()) &&
                Free(typeof(Assembly).GetMethod("GetManifestResourceStream",new[]{typeof(string)}));
        }
        internal static void DuringItems(Assembly owner)
        {
            var s=enabled;
            if(s==null || s.group!=null)return;
            try {s.Prepare(RegistrySet.Equipment,true,owner);}
            catch(Exception e){s.Close("plan-"+e.GetBaseException().GetType().Name);}
        }
        internal static void Enter(string window)
        {
            var s=enabled;
            if(s==null)return;
            try
            {
                if(s.group!=null)
                {
                    if(s.handed){s.Close("complete");return;}
                    int next=++s.cursor;
                    if(next>=s.windows.Length || window!=s.windows[next] || Chainloader.DependencyErrors.Count!=0 ||
                       !Clear() || s.proof==null || !s.proof.Arrived(next) ||
                       !Chainloader.PluginInfos.Keys.SequenceEqual(s.order.Take(s.order.Length-s.windows.Length+next)))
                    {s.Close("order");return;}
                    if(next==s.windows.Length-1)s.Deliver();
                    return;
                }
                if(window=="[PlantEasily 2.3.1] (advize.PlantEasily)")s.Prepare(RegistrySet.Magic,false);
            }
            catch(Exception e){s.Close("plan-"+e.GetBaseException().GetType().Name);}
        }
        private void Prepare(RegistrySet next,bool inside,Assembly owner=null)
        {
            if(Chainloader.DependencyErrors.Count!=0 || !Clear())return;
            var root=Paths.PluginPath+Path.DirectorySeparatorChar;
            var plan=ReadSchedule.Create(TypeLoader.LoadAssemblyCache<PluginInfo>("chainloader"),root,Paths.ProcessName);
            if(plan==null)return;
            // A version chooses a candidate only. The exact module, loader order,
            // managers, original resource directory and live claims are still required.
            if(inside && next==RegistrySet.Equipment && plan.Info.TryGetValue(next.Id,out var equipment) &&
               equipment.Metadata.Version.ToString()=="1.5.2")next=RegistrySet.Equipment152;
            var prefix=Chainloader.PluginInfos.Keys.ToArray();
            if(inside)
            {
                if(prefix.Length==0 || prefix[prefix.Length-1]!=next.Ids[0])return;
                prefix=prefix.Take(prefix.Length-1).ToArray();
            }
            if(!plan.Before(prefix,next.Ids,next.Versions))return;
            var path=plan.Files[next.Id];
            if(!CompatibilityInput.Allowed(path,root) || plan.Files.Count(x=>x.Value==path)!=1 ||
               AppDomain.CurrentDomain.GetAssemblies().Any(a=>!a.IsDynamic && a.GetName().Name==next.Name))return;
            if(Resources.FindObjectsOfTypeAll<AssetBundle>().Any(b=>b!=null &&
                next.Labels.Contains(b.name,StringComparer.OrdinalIgnoreCase)))return;
            var verified=ReadPredecessors.Check(plan,root,next.Ids);
            if(verified==null || (inside && !verified.Initializing(owner)))return;
            proof=verified;
            group=next;
            cursor=started=done=claimed=0;
            waiting=0;
            handed=false;
            order=prefix.Concat(next.Ids).ToArray();
            windows=next.Ids.Select(id=>"["+plan.Info[id].Metadata.Name+" "+plan.Info[id].Metadata.Version+"] ("+id+")").ToArray();
            file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,4096,FileOptions.RandomAccess);
            var offsets=next.Locate(file);
            if(offsets==null){Close("resource");return;}
            requests=new AssetBundleCreateRequest[offsets.Length];
            loaded=new AssetBundle[offsets.Length];
            for(int i=0;i<offsets.Length;i++)
            {
                requests[i]=AssetBundle.LoadFromFileAsync(path,0,(ulong)offsets[i]);
                if(requests[i]==null){Close("declined");return;}
                ++started;
            }
        }
        private void Wait(int i)
        {
            if(requests[i]==null)return;
            long start=Stopwatch.GetTimestamp();
            try
            {
                loaded[i]=requests[i].assetBundle;
                requests[i]=null;
                if(loaded[i]!=null)++done;
            }
            finally{waiting+=Stopwatch.GetTimestamp()-start;}
        }
        private void Deliver()
        {
            if(!Clear()){Close("conflict");return;}
            for(int i=0;i<started;i++)Wait(i);
            var open=Resources.FindObjectsOfTypeAll<AssetBundle>();
            for(int i=0;i<started;i++)
            {
                string label=group.Labels[i];
                if(loaded[i]==null || loaded[i].name!=label ||
                   open.SingleOrDefault(b=>b!=null && b.name==label)!=loaded[i]){Close("identity");return;}
            }
            handed=true;
        }
        private void Observe(RegistrySet owner)
        {
            if(!Chainloader.PluginInfos.TryGetValue(owner.Id,out var plugin) || plugin.Instance==null)return;
            var module=plugin.Instance.GetType().Module;
            if(module.ModuleVersionId!=owner.Module ||
               !string.Equals(file.Name,module.Assembly.Location,StringComparison.OrdinalIgnoreCase))return;
            for(int i=0;i<started;i++)
            {
                string manager=i==0?RegistrySet.Item:RegistrySet.Piece;
                var type=module.GetType(manager,true);
                var field=type.GetField("bundleCache",BindingFlags.NonPublic|BindingFlags.Static|BindingFlags.Public);
                if(field==null || !(field.GetValue(null) is IDictionary cache))return;
                if(loaded[i]!=null && cache.Values.Cast<AssetBundle>().Count(b=>b==loaded[i])==1)++claimed;
            }
        }
        private void Close(string reason)
        {
            var target=group;
            if(target==null)return;
            group=null;proof=null;
            // Never unload a resource once the owner may have obtained it.
            if(handed)
            {
                try {Observe(target);}
                catch(Exception){reason="unconfirmed";}
                if(claimed!=started)reason="unconfirmed";
            }
            else for(int i=0;i<started;i++)
            {
                try {Wait(i);if(loaded[i]!=null)loaded[i].Unload(false);}
                catch(Exception){reason="cleanup";}
            }
            try{file?.Dispose();}catch(Exception){reason="cleanup";}
            file=null;requests=null;loaded=null;order=windows=null;
            string message="Manager requests group="+target.Name+" started="+started+" finished="+done+
                " claimed="+claimed+" waitMs="+waiting*1000/Stopwatch.Frequency+" status="+reason;
            if(reason=="unconfirmed" || reason=="cleanup")logger.LogWarning(message);
            else logger.LogInfo(message);
        }
    }
}
