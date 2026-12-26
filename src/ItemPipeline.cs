using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace Oathforge
{
    // Native Unity requests on the loader thread. Keep the stock ItemManager
    // call intact, including its lookup of bundles already opened by Unity.
    internal sealed class ItemPipeline
    {
        internal const string Window="[SouthsilArmor 3.2.3] (southsil.SouthsilArmor)";
        private const string Id="001.oathforge.config";
        [ThreadStatic] private static ItemPipeline current;
        private Assembly assembly;
        private ItemSequence[] sequence;
        private MethodInfo register;
        private MethodBase constructor;
        private MethodBase[] guards;
        private FieldInfo bundles,prefabs;
        private bool matched;
        private string stop;
        private int cursor,started,completed,claimed;
        private long blocked;
        private sealed class Ticket
        {
            internal AssetBundleCreateRequest request;
            internal Stream stream;
            internal int index;
            internal long size;
        }
        private const long MaxPendingBytes=12*1024*1024;
        private int limit=1,peak;
        private long pendingBytes,peakBytes;
        private readonly Queue<Ticket> queue=new Queue<Ticket>(10);
        private AssetBundle prepared;
        private static bool Free(MethodBase m)=>m!=null && !(Harmony.GetPatchInfo(m)?.Owners.Count>0);
        private bool Eligible()
        {
            var p=Harmony.GetPatchInfo(constructor);
            return matched && p!=null && p.Owners.Count==1 && p.Transpilers.Count==1 && p.Transpilers[0].owner==Id &&
                p.Prefixes.Count+p.Postfixes.Count+p.ILManipulators.Count+p.Finalizers.Count==0 &&
                BundleReads.CanRequest && guards.All(Free);
        }
        internal static void TryBegin(Harmony hook,ManualLogSource log)
        {
            try
            {
                if(Application.isBatchMode || current!=null || hook.Id!=Id || !BundleReads.CanRequest ||
                   typeof(Resources).Module.ModuleVersionId!=new Guid("f3cbccc0-a7a6-4989-ab38-1135c726b330") ||
                   typeof(Mono.Cecil.ModuleDefinition).Module.ModuleVersionId!=new Guid("6034b380-a22b-41a5-96c9-dc29d282c0a9") ||
                   !Chainloader.PluginInfos.TryGetValue("southsil.SouthsilArmor",out var plugin) ||
                   plugin.Metadata.Version!=new Version("3.2.3") ||
                   !CompatibilityInput.Allowed(plugin.Location,Paths.PluginPath+Path.DirectorySeparatorChar))return;
                var assembly=AppDomain.CurrentDomain.GetAssemblies().SingleOrDefault(a=>!a.IsDynamic &&
                    a.GetName().Name=="SouthsilArmor" && a.ManifestModule.ModuleVersionId==ItemSequence.Id &&
                    string.Equals(a.Location,plugin.Location,StringComparison.OrdinalIgnoreCase));
                if(assembly==null || ResourcePolicy.Restricted(assembly.ManifestModule))return;
                ItemSequence[] list;
                using(var f=new FileStream(plugin.Location,FileMode.Open,FileAccess.Read,FileShare.Read))
                using(var module=Mono.Cecil.ModuleDefinition.ReadModule(f))list=ItemSequence.Read(module);
                if(list==null)return;
                var manifest=new HashSet<string>(assembly.GetManifestResourceNames(),StringComparer.Ordinal);
                if(list.Any(x=>!manifest.Contains(x.Resource)))return;
                var manager=assembly.GetType("ItemManager.PrefabManager",true);
                var item=assembly.GetType("ItemManager.Item",true);
                var run=new ItemPipeline{
                    assembly=assembly,sequence=list,
                    limit=SystemInfo.systemMemorySize>=24000 && Environment.ProcessorCount>=8 ? 10 :
                        (SystemInfo.systemMemorySize>=12000 && Environment.ProcessorCount>=6 ? 6 : 1),
                    constructor=AccessTools.DeclaredConstructor(item,new[]{typeof(string),typeof(string),typeof(string)}),
                    register=AccessTools.DeclaredMethod(manager,"RegisterAssetBundle",new[]{typeof(string),typeof(string)}),
                    bundles=AccessTools.DeclaredField(manager,"bundleCache"),
                    prefabs=AccessTools.DeclaredField(manager,"prefabs")
                };
                var find=typeof(Resources).GetMethods().Single(m=>m.Name=="FindObjectsOfTypeAll" && m.IsGenericMethodDefinition);
                run.guards=new MethodBase[]{
                    AccessTools.DeclaredMethod(assembly.GetType(ItemSequence.TypeName,true),"Awake",Type.EmptyTypes),
                    run.register,find,find.MakeGenericMethod(typeof(AssetBundle)),
                    AccessTools.DeclaredMethod(typeof(Resources),"FindObjectsOfTypeAll",new[]{typeof(Type)}),
                    typeof(Assembly).GetMethod("GetManifestResourceStream",new[]{typeof(string)}),
                    AccessTools.DeclaredConstructor(item,new[]{typeof(AssetBundle),typeof(string)}),
                    AccessTools.DeclaredMethod(manager,"RegisterPrefab",new[]{typeof(AssetBundle),typeof(string),typeof(bool)}),
                    typeof(AssetBundleCreateRequest).GetProperty("assetBundle").GetGetMethod()
                };
                if(!Free(run.constructor) || run.constructor.GetMethodBody().GetILAsByteArray().Length!=17 ||
                    !run.guards.All(Free) || run.register.GetMethodBody().GetILAsByteArray().Length!=194 ||
                    run.register.ReturnType!=typeof(AssetBundle) || !run.register.IsStatic || run.bundles==null ||
                    !run.bundles.IsStatic || run.prefabs==null || !run.prefabs.IsStatic)
                {
                    log.LogInfo("Using ordinary item requests. Checks="+string.Join(",",run.guards.Select(Free)));
                    return;
                }
                current=run;
                hook.Patch(run.constructor,transpiler:new HarmonyMethod(typeof(ItemPipeline),nameof(Rewrite)));
                log.LogInfo("Item request sequence verified. Active="+run.Eligible());
            }
            catch(Exception ex){current=null;log.LogInfo("Original item requests retained. "+ex.GetBaseException().GetType().Name);}
        }
        private static IEnumerable<CodeInstruction> Rewrite(IEnumerable<CodeInstruction> src,MethodBase method)
        {
            var a=current;
            if(a==null || !Equals(method,a.constructor))return src;
            a.matched=false;
            var body=src.ToList();
            if(body.Count<8 || body[0].opcode!=OpCodes.Ldarg_0 || body[1].opcode!=OpCodes.Ldarg_1 ||
               body[2].opcode!=OpCodes.Ldarg_3 || !body[3].Calls(a.register) ||
               body[4].opcode!=OpCodes.Ldarg_2 || body[5].opcode!=OpCodes.Call ||
               body.Any(x=>x.labels.Count!=0 || x.blocks.Count!=0))return body;
            body.InsertRange(4,new[]{
                new CodeInstruction(OpCodes.Dup),
                new CodeInstruction(OpCodes.Call,AccessTools.DeclaredMethod(typeof(ItemPipeline),nameof(After)))
            });
            body.InsertRange(0,new[]{
                new CodeInstruction(OpCodes.Ldarg_1),new CodeInstruction(OpCodes.Ldarg_3),
                new CodeInstruction(OpCodes.Call,AccessTools.DeclaredMethod(typeof(ItemPipeline),nameof(Before)))
            });
            a.matched=true;
            return body;
        }
        private static AssetBundle Find(string name)
        {
            foreach(var bundle in Resources.FindObjectsOfTypeAll<AssetBundle>())
                if(bundle!=null && bundle.name==name)return bundle;
            return null;
        }
        private AssetBundle Wait()
        {
            var ticket=queue.Dequeue();
            pendingBytes-=ticket.size;
            long begin=Stopwatch.GetTimestamp();
            try
            {
                var loaded=ticket.request.assetBundle;
                if(loaded!=null)++completed;
                return loaded;
            }
            finally
            {
                GC.KeepAlive(ticket.stream);
                blocked+=Stopwatch.GetTimestamp()-begin;
            }
        }
        private void Cancel(string reason)
        {
            if(stop==null)stop=reason;
            if(prepared!=null)
            {
                try { prepared.Unload(false); }
                catch(Exception){stop="cleanup";}
            }
            prepared=null;
            while(queue.Count!=0)
            {
                try
                {
                    var unused=Wait();
                    if(unused!=null)unused.Unload(false);
                }
                catch(Exception){stop="cleanup";}
            }
        }
        private static void Before(string name,string folder)
        {
            var s=current;
            if(s==null || s.stop!=null)return;
            try
            {
                if(s.cursor>=s.sequence.Length || s.sequence[s.cursor].Name!=name ||
                    s.sequence[s.cursor].Folder!=folder || !s.Eligible()){s.Cancel("sequence");return;}
                if(s.queue.Count==0)return;
                if(s.queue.Peek().index!=s.cursor){s.Cancel("position");return;}
                s.prepared=s.Wait();
                if(s.prepared==null || s.prepared.name!=name || Find(name)!=s.prepared)s.Cancel("identity");
            }
            catch(Exception){s.Cancel("wait");}
        }
        private static void After(AssetBundle observed)
        {
            var s=current;
            if(s==null || s.stop!=null)return;
            try
            {
                if(observed==null || observed.name!=s.sequence[s.cursor].Name){s.Cancel("name");return;}
                if(s.prepared!=null)
                {
                    if(observed!=s.prepared){s.Cancel("result");return;}
                    ++s.claimed;
                    s.prepared=null;
                }
                if(++s.cursor==s.sequence.Length)return;
                // Let the first group of immediate requests enter Unity first.
                while(s.queue.Count<s.limit && s.cursor+s.queue.Count<s.sequence.Length)
                {
                    int index=s.cursor+s.queue.Count;
                    var upcoming=s.sequence[index];
                    if(Find(upcoming.Name)!=null){s.Cancel("existing");return;}
                    var stream=s.assembly.GetManifestResourceStream(upcoming.Resource);
                    if(!(stream is UnmanagedMemoryStream) || stream.Length>MaxPendingBytes ||
                       StreamLayout.Inspect(stream)!=StreamLayout.Kind.Lzma)
                    {
                        stream?.Dispose();
                        s.Cancel("format");
                        return;
                    }
                    if(stream.Length>MaxPendingBytes-s.pendingBytes){stream.Dispose();break;}
                    var ticket=new Ticket{stream=stream,index=index,size=stream.Length};
                    ticket.request=StartupStreams.Begin(stream);
                    if(ticket.request==null){stream.Dispose();s.Cancel("declined");return;}
                    s.queue.Enqueue(ticket);
                    s.pendingBytes+=ticket.size;
                    s.peakBytes=Math.Max(s.peakBytes,s.pendingBytes);
                    s.peak=Math.Max(s.peak,s.queue.Count);
                    ++s.started;
                }
                if(s.cursor==24)RegistryWindow.DuringItems();
            }
            catch(Exception){s.Cancel("begin");}
        }
        internal static void End(ManualLogSource log)
        {
            var s=current;
            if(s==null)return;
            current=null;
            if(s.queue.Count!=0 || s.prepared!=null)s.Cancel("incomplete");
            int cached=-1,registered=-1,valid=-1;
            try
            {
                cached=((IDictionary)s.bundles.GetValue(null)).Count;
                var list=(IList)s.prefabs.GetValue(null);
                registered=list.Count;
                valid=list.Cast<GameObject>().Count(x=>x!=null);
            }
            catch(Exception){}
            log.LogInfo("Item pipeline seen="+s.cursor+" started="+s.started+" completed="+s.completed+
                " claimed="+s.claimed+" waitMs="+s.blocked*1000/Stopwatch.Frequency+" cache="+cached+
                " prefabs="+registered+" valid="+valid+" stop="+(s.stop??"none")+" peak="+s.peak+" scheduledBytes="+s.peakBytes);
        }
    }
}
