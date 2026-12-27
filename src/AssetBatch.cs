using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;

namespace Oathforge
{
    // A private queue for the one synchronous loop inside Jotunn's OnInitCompleted
    // handler. The engine sees only complete asset arrays. The first entry always
    // goes through immediately so Jotunn can build its lazy path map. Subsequent
    // keys and rows are published together in original order before SafeInvoke.
    internal sealed class AssetBatch
    {
        private readonly object owner;
        private readonly FieldInfo field;
        private readonly IDictionary index;
        private readonly HashSet<object> distinct=new HashSet<object>();
        internal readonly List<object> keys=new List<object>();
        private Array original;
        private IList tail;
        private bool first=true,finished;
        internal int Capacity;
        internal int Count=>tail?.Count??0;

        internal AssetBatch(object owner,FieldInfo field,IDictionary index)
        {
            this.owner=owner;
            this.field=field;
            this.index=index;
        }

        internal void Index<TKey>(Dictionary<TKey,int> map,TKey key,int position)
        {
            if(first || finished)
            {
                first=false;
                map.Add(key,position);
                return;
            }
            if(original==null)original=(Array)field.GetValue(owner);
            if(!ReferenceEquals(index,map) || position!=original.Length || map.Count!=position ||
                map.Comparer!=EqualityComparer<TKey>.Default || keys.Count!=Count ||
                keys.Count>=8192 || map.ContainsKey(key) || !distinct.Add(key))
            {
                // Conflicting or unusual keys retain Dictionary.Add behavior.
                int delta=ReferenceEquals(index,map) ? Count : 0;
                Commit();
                map.Add(key,checked(position+delta));
                return;
            }
            keys.Add(key);
        }
        internal bool Defer<T>(T[] source,T item)
        {
            if(finished || keys.Count==0 || keys.Count!=Count+1 || !ReferenceEquals(original,source))return false;
            if(tail==null)tail=new List<T>(Capacity);
            ((List<T>)tail).Add(item);
            return true;
        }
        internal T Lookup<T>(T[] source,Func<T,bool> predicate)
        {
            return Scan(source,predicate,!finished && ReferenceEquals(source,original) ? tail as List<T> : null);
        }
        internal static T Scan<T>(T[] source,Func<T,bool> predicate,List<T> pending=null)
        {
            // Keep the original first-match order and predicate. Empty keys are
            // dealt with separately. An existing ID can also refer to a pending row.
            for(int i=0;i<source.Length;++i)
            {
                T row=source[i];
                if(predicate(row))return row;
            }
            if(pending!=null)
                for(int i=0;i<pending.Count;++i)
                {
                    T row=pending[i];
                    if(predicate(row))return row;
                }
            return default(T);
        }
        internal int Commit()
        {
            if(finished)return 0;
            finished=true;
            int n=Count;
            if(n==0)return 0;
            int last=original.Length;
            var result=Array.CreateInstance(original.GetType().GetElementType(),checked(last+n));
            Array.Copy(original,result,last);
            tail.CopyTo(result,last);
            field.SetValue(owner,result);
            for(int j=0;j<n;++j)index.Add(keys[j],last+j);
            return n;
        }
    }

    internal sealed partial class AssetRows
    {
        private AssetBatch batch;
        private BundleSlots slots;
        private object slotOwner;
        private FieldInfo bundles;
        private bool allowSlots;
        private int groupedBundles;
        private MethodInfo[] slotCalls;
        private MethodBase[] groupInputs,iterationInputs;
        private FieldInfo managerInstance, registrations, loaderInstance, loaderRows, loaderMap;
        private MethodInfo loop;
        private bool supportLoop, matchedLoop, usedLoop;
        private int staged;
        private long commitMs;

        private bool PrepareLoop(Type manager,Type loader)
        {
            var dispatcher=manager.GetNestedType("Patches",BindingFlags.NonPublic|BindingFlags.Public);
            if(dispatcher==null)return false;
            loop=AccessTools.DeclaredMethod(dispatcher,"AssetBundleLoader_Load",new[]{loader});
            if(!Free(loop) || !loop.IsStatic || loop.ReturnType!=typeof(void))return false;
            var inputs=new List<MethodBase>{
                AccessTools.DeclaredMethod(manager,"get_MapNameToAssetID"),
                AccessTools.DeclaredMethod(manager,"get_Instance"),
                AccessTools.DeclaredMethod(loader,"get_Instance"),
                AccessTools.DeclaredMethod(identity,"GetHashCode",Type.EmptyTypes)};
            foreach(var type in new[]{bundle,asset})
            {
                inputs.AddRange(AccessTools.GetDeclaredConstructors(type));
                inputs.Add(AccessTools.DeclaredMethod(type,"HoldReference"));
            }
            // Reject any existing modifications of the private call path. The
            // allowed loop contains no observer calls before its finally block.
            foreach(var op in PatchProcessor.GetOriginalInstructions(add))
                if(op.operand is MethodBase called)inputs.Add(called);
            managerInstance=AccessTools.DeclaredField(manager,"instance");
            registrations=AccessTools.DeclaredField(manager,"assets");
            loaderInstance=AccessTools.DeclaredField(loader,"<Instance>k__BackingField");
            loaderRows=AccessTools.DeclaredField(loader,"m_assetLoaders");
            loaderMap=AccessTools.DeclaredField(loader,"m_assetIDToLoaderIndex");
            bundles=AccessTools.DeclaredField(loader,"m_bundleLoaders");
            slotCalls=new[]{
                AccessTools.DeclaredMethod(bundle,"SetDependencies",new[]{typeof(string[])}),
                AccessTools.DeclaredMethod(bundle,"get_BundleLoaderIndices"),
                AccessTools.DeclaredMethod(bundle,"HoldReference"),
                AccessTools.DeclaredMethod(asset,"HoldReference"),
                AccessTools.DeclaredMethod(loader,"get_Instance"),
                AccessTools.DeclaredMethod(manager,"get_MapNameToAssetID")
            };
            inputs.AddRange(slotCalls);
            groupInputs=AssetGuard.Inputs(inputs);
            if(!AssetGuard.Clear(groupInputs,Free))return false;
            return managerInstance!=null && managerInstance.IsStatic && registrations!=null &&
                loaderInstance!=null && loaderInstance.IsStatic && loaderInstance.FieldType==loader &&
                loaderRows!=null && loaderRows.FieldType==asset.MakeArrayType() && !loaderRows.IsInitOnly &&
                loaderMap!=null && loaderMap.FieldType==typeof(Dictionary<,>).MakeGenericType(identity,typeof(int));
        }
        private static void BeginGroup(object loader)
        {
            var c=Active;
            if(c==null || c.retired || !c.matched || !c.matchedLoop || c.usedLoop || !c.supportLoop)return;
            c.usedLoop=true;
            try
            {
                // An observer added after installation can see partial state even
                // if only asset rows (and no bundle slots) are deferred.
                if(!c.RowClear(true))
                {c.retired=true;return;}
                if(!ReferenceEquals(c.loaderInstance.GetValue(null),loader))return;
                var manager=c.managerInstance.GetValue(null);
                var queued=(IDictionary)c.registrations.GetValue(manager);
                var rows=(Array)c.loaderRows.GetValue(loader);
                var map=(IDictionary)c.loaderMap.GetValue(loader);
                if(queued.Count<3 || queued.Count>8192 || rows.Length!=map.Count || rows.Length>100000)return;
                var batch=new AssetBatch(loader,c.loaderRows,map);
                batch.Capacity=queued.Count;
                batch.keys.Capacity=queued.Count;
                c.batch=batch;
                if(c.allowSlots)
                {
                    var b=(Array)c.bundles.GetValue(loader);
                    if(b!=null && b.Length<=100000)
                    {
                        c.slotOwner=loader;
                        c.slots=new BundleSlots(b,queued.Count);
                    }
                }
            }
            catch(Exception){c.retired=true;c.batch=null;c.slotOwner=null;c.slots=null;}
        }
        private static int BundleLength(Array rows)
        {
            var slots=Active?.slots;
            return slots==null ? rows.Length : slots.Length(rows);
        }
        private bool ReplaceBundleLength(List<CodeInstruction> code,int append)
        {
            if(bundles==null || bundles.FieldType!=bundle.MakeArrayType() || bundles.IsInitOnly ||
               append<11 || !Plain(code,append-11,11) || !slotCalls.All(Free) ||
               code.Count(x=>Equals(x.operand,bundles))!=5 ||
               !Field(code[append-11],OpCodes.Ldfld,"m_bundleNameToLoaderIndex",typeof(Dictionary<string,int>)) ||
               !code[append-10].IsLdloc() || code[append-9].opcode!=OpCodes.Ldarg_0 ||
               code[append-8].opcode!=OpCodes.Ldfld || !Equals(code[append-8].operand,bundles) ||
               code[append-7].opcode!=OpCodes.Ldlen || code[append-6].opcode!=OpCodes.Conv_I4 ||
               !code[append-5].Calls(typeof(Dictionary<string,int>).GetMethod("Add")) ||
               code[append-4].opcode!=OpCodes.Ldarg_0 || code[append-3].opcode!=OpCodes.Ldarg_0 ||
               !Equals(code[append-2].operand,bundles))return false;
            // Other reads are direct indexed reads and writes only. No array
            // traversal or length checks can observe vacant slots on this path.
            var late=Enumerable.Range(append+3,code.Count-append-3).Where(i=>Equals(code[i].operand,bundles)).ToArray();
            if(late.Length!=2 || late[1]+6>=code.Count || late.Any(i=>code[i].opcode!=OpCodes.Ldfld) ||
               code[late[0]+3].opcode!=OpCodes.Ldelem || !Equals(code[late[0]+3].operand,bundle) ||
               code[late[1]+6].opcode!=OpCodes.Stelem || !Equals(code[late[1]+6].operand,bundle))return false;
            code[append-7]=new CodeInstruction(OpCodes.Call,AccessTools.DeclaredMethod(typeof(AssetRows),nameof(BundleLength)));
            return true;
        }
        private static void AddIndex<TKey>(Dictionary<TKey,int> map,TKey key,int position)
        {
            var current=Active?.batch;
            if(current==null)map.Add(key,position);
            else current.Index(map,key,position);
        }
        private static void EndGroup()
        {
            var c=Active;
            if(c==null || c.batch==null)return;
            var group=c.batch;
            c.batch=null;
            long start=Stopwatch.GetTimestamp();
            if(c.slots!=null)
            {
                var current=(Array)c.bundles.GetValue(c.slotOwner);
                var exact=c.slots.Finish(current);
                if(!ReferenceEquals(current,exact))c.bundles.SetValue(c.slotOwner,exact);
                c.groupedBundles+=c.slots.Grouped;
                c.slots=null;
                c.slotOwner=null;
            }
            c.staged+=group.Commit();
            c.commitMs+=(Stopwatch.GetTimestamp()-start)*1000/Stopwatch.Frequency;
        }
        internal static IEnumerable<CodeInstruction> RewriteGroup(IEnumerable<CodeInstruction> instructions)
        {
            var input=instructions.ToList();
            var c=Active;
            if(c==null)return input;
            c.matchedLoop=false;
            var info=Harmony.GetPatchInfo(c.loop);
            if(!AssetGuard.Own(info,Id,groupRewrite,true) || c.retired)return input;
            return c.TransformGroup(input);
        }
        internal List<CodeInstruction> TransformGroup(List<CodeInstruction> src)
        {
            // Begin right after the dictionary enumerator is assigned. Insert
            // publication in its existing finally so early termination also commits
            // the complete prefix before propagation of the original exception.
            int enter=src.FindIndex(x=>x.opcode==OpCodes.Stloc_0);
            int exit=src.FindIndex(x=>x.opcode==OpCodes.Endfinally);
            if(enter<0 || exit<=enter+5 || exit+1>=src.Count ||
                !src[enter+1].blocks.Any(b=>b.blockType==ExceptionBlockType.BeginExceptionBlock) ||
                !src[exit].blocks.Any(b=>b.blockType==ExceptionBlockType.EndExceptionBlock) ||
                !src[exit-1].Calls(AccessTools.DeclaredMethod(typeof(IDisposable),"Dispose")) ||
                src[exit+1].opcode!=OpCodes.Ldsfld || !(src[exit+1].operand is FieldInfo handler) ||
                handler.Name!="OnSoftReferenceableAssetsReady" || src.Count(x=>x.Calls(add))!=1 ||
                src.FindIndex(x=>x.Calls(add))<=enter || src.FindIndex(x=>x.Calls(add))>=exit ||
                src.Count(x=>x.opcode==OpCodes.Endfinally)!=1)return src;
            if(rowInputs==null || groupInputs==null)return src;
            iterationInputs=AssetGuard.Inputs(src.Skip(enter+1).Take(exit-enter-1)
                .Select(x=>x.operand).OfType<MethodBase>().Where(m=>!Equals(m,add))
                .Concat(groupInputs).Concat(rowInputs));
            if(!AssetGuard.Clear(iterationInputs,Free))return src;
            var output=new List<CodeInstruction>(src);
            output.Insert(exit,new CodeInstruction(OpCodes.Call,AccessTools.DeclaredMethod(typeof(AssetRows),nameof(EndGroup))));
            output.Insert(enter+1,new CodeInstruction(OpCodes.Call,AccessTools.DeclaredMethod(typeof(AssetRows),nameof(BeginGroup))));
            output.Insert(enter+1,new CodeInstruction(OpCodes.Ldarg_0));
            matchedLoop=true;
            return output;
        }
        internal int FindIndexWrite(List<CodeInstruction> src)
        {
            int i=src.FindIndex(x=>x.opcode==OpCodes.Ldfld && Equals(x.operand,loaderMap));
            if(i<0 || !Plain(src,i,7) || src[i+1].opcode!=OpCodes.Ldarg_1 || src[i+2].opcode!=OpCodes.Ldarg_0 ||
               !Field(src[i+3],OpCodes.Ldfld,"m_assetLoaders",asset.MakeArrayType()) ||
               src[i+4].opcode!=OpCodes.Ldlen || src[i+5].opcode!=OpCodes.Conv_I4 ||
               src[i+6].opcode!=OpCodes.Callvirt || !(src[i+6].operand is MethodInfo write) ||
               write.DeclaringType!=loaderMap.FieldType || write.Name!="Add" || write.GetParameters().Length!=2)return -1;
            return i+6;
        }
    }
}
