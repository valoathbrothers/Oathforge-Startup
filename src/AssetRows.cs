using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx.Bootstrap;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace Oathforge
{
    internal static class AssetGuard
    {
        internal static bool Own(Patches info,string id,MethodInfo rewrite,bool installing)
        {
            if(info==null)return installing;
            if(info.Prefixes.Count!=0 || info.Postfixes.Count!=0 || info.Finalizers.Count!=0 ||
               info.ILManipulators.Count!=0)return false;
            if(info.Transpilers.Count==0)return installing;
            if(info.Transpilers.Count!=1 || rewrite==null)return false;
            var p=info.Transpilers[0];
            return p!=null && p.owner==id && p.PatchMethod==rewrite && p.priority==400 &&
                !p.wrapTryCatch && p.before?.Length==0 && p.after?.Length==0;
        }
        internal static MethodBase[] Inputs(IEnumerable<MethodBase> source)
        {
            var methods=new HashSet<MethodBase>();
            foreach(var m in source)
            {
                if(m==null)return null;
                methods.Add(m);
                if(m is MethodInfo f && f.IsGenericMethod)methods.Add(f.GetGenericMethodDefinition());
            }
            return methods.ToArray();
        }
        internal static bool Clear(MethodBase[] methods,Func<MethodBase,bool> free)
        {
            if(methods==null || methods.Length==0 || free==null)return false;
            try
            {
                foreach(var m in methods)if(m==null || !free(m))return false;
                return true;
            }
            catch(Exception){return false;}
        }

        // Keep the exact original path, including name reads and the timing of
        // IsValid, for every inactive or rejected call. Only clone a complete,
        // exception-free body with all branch destinations inside the method.
        internal static List<CodeInstruction> CopyBody(List<CodeInstruction> src,ILGenerator il)
        {
            if(il==null || src.Count==0 || src[src.Count-1].opcode!=OpCodes.Ret)return null;
            var labels=new Dictionary<Label,Label>();
            foreach(var op in src)
            {
                if(op.blocks.Count!=0)return null;
                foreach(var label in op.labels)
                {
                    if(labels.ContainsKey(label))return null;
                    labels.Add(label,il.DefineLabel());
                }
            }
            var result=new List<CodeInstruction>(src.Count);
            foreach(var op in src)
            {
                object operand=op.operand;
                if(operand is Label branch)
                {
                    if(!labels.TryGetValue(branch,out var mapped))return null;
                    operand=mapped;
                }
                else if(operand is Label[] targets)
                {
                    var mappedTargets=new Label[targets.Length];
                    for(int i=0;i<targets.Length;i++)
                        if(!labels.TryGetValue(targets[i],out mappedTargets[i]))return null;
                    operand=mappedTargets;
                }
                var copy=new CodeInstruction(op.opcode,operand);
                foreach(var label in op.labels)copy.labels.Add(labels[label]);
                result.Add(copy);
            }
            return result;
        }
        internal static List<CodeInstruction> Either(List<CodeInstruction> original,
            List<CodeInstruction> fast,ILGenerator il,MethodInfo guard)
        {
            var fallback=il.DefineLabel();
            var entry=new CodeInstruction(OpCodes.Nop);
            entry.labels.Add(fallback);
            var result=new List<CodeInstruction>(original.Count+fast.Count+3){
                new CodeInstruction(OpCodes.Call,guard),new CodeInstruction(OpCodes.Brfalse,fallback)};
            result.AddRange(fast);
            result.Add(entry);
            result.AddRange(original);
            return result;
        }
    }

    // Jotunn 2.30.3 appends a pair of structs for each mod asset. Keep every
    // registration, observing the same arrays, order, indices and dependency lists.
    internal sealed partial class AssetRows : IDisposable
    {
        private const string Id="oathforge.startup.assets";
        private readonly ManualLogSource log;
        private readonly Stopwatch watch=new Stopwatch();
        private FieldInfo menu;
        private Harmony hook;
        private MethodInfo add;
        private Type bundle,asset,identity;
        private bool matched,retired;
        private MethodBase[] rowInputs,predicateInputs;
        private static readonly MethodInfo rowRewrite=typeof(AssetRows).GetMethod(nameof(Rewrite),BindingFlags.NonPublic|BindingFlags.Static);
        private static readonly MethodInfo groupRewrite=typeof(AssetRows).GetMethod(nameof(RewriteGroup),BindingFlags.NonPublic|BindingFlags.Static);
        private int pairs,appends,empty,search;
        private long started,elapsed,lookupTicks,bundleTicks;
        [ThreadStatic] internal static AssetRows Active;
        internal AssetRows(ManualLogSource log){this.log=log;}

        private static bool Free(MethodBase m)
        {
            return StartupHelpers.Unmodified(m);
        }
        private bool RowClear(bool grouped)
        {
            return !retired && matched && AssetGuard.Own(Harmony.GetPatchInfo(add),Id,rowRewrite,false) &&
                (!grouped || (matchedLoop && supportLoop &&
                    AssetGuard.Own(Harmony.GetPatchInfo(loop),Id,groupRewrite,false))) &&
                AssetGuard.Clear(grouped ? iterationInputs : rowInputs,Free);
        }
        private static bool UseRow()
        {
            var c=Active;
            if(c==null)return false;
            try {if(c.RowClear(c.batch!=null))return true;}
            catch(Exception){}
            // No instruction from the new row has executed. Publish the prior
            // completed prefix before exposing it to the original call.
            c.retired=true;
            if(c.batch!=null)EndGroup();
            return false;
        }
        private static Assembly Known(Assembly[] loaded,string name,string version)
        {
            return loaded.SingleOrDefault(x=>!x.IsDynamic && x.GetName().Name==name &&
                x.ManifestModule.ModuleVersionId==new Guid(version));
        }
        internal bool Install()
        {
            try
            {
                if(Active!=null || !Chainloader.PluginInfos.TryGetValue("com.jotunn.jotunn",out var plugin) ||
                   typeof(Harmony).Module.ModuleVersionId!=new Guid("474744d6-5d8e-460f-a08c-d5fd82b5d65f"))return false;
                var module=plugin.Instance.GetType().Module;
                if(module.ModuleVersionId!=new Guid("7c217502-a8f7-41ac-a39d-27d84de131ac"))return false;
                var loaded=AppDomain.CurrentDomain.GetAssemblies();
                var game=Known(loaded,"assembly_valheim","b3cf4adf-0876-4019-8324-77f50fd4f5af");
                var soft=Known(loaded,"SoftReferenceableAssets","2fe88dd4-c34a-43fa-a630-97eafc55f5a9");
                if(game==null || soft==null)return false;
                var startup=game.GetType("FejdStartup",true);
                menu=AccessTools.DeclaredField(startup,"m_instance");
                if(menu==null || !menu.IsStatic || menu.FieldType!=startup || menu.GetValue(null)!=null)return false;
                var manager=module.GetType("Jotunn.Managers.AssetManager",true);
                var loader=soft.GetType("SoftReferenceableAssets.AssetBundleLoader",true);
                identity=soft.GetType("SoftReferenceableAssets.AssetID",true);
                asset=soft.GetType("SoftReferenceableAssets.AssetLoader",true);
                bundle=soft.GetType("SoftReferenceableAssets.BundleLoader",true);
                var record=module.GetType("Jotunn.Managers.AssetManager+AssetRef",true);
                var closure=module.GetType("Jotunn.Managers.AssetManager+<>c__DisplayClass23_0",true);
                add=AccessTools.DeclaredMethod(manager,"AddAssetToBundleLoader",new[]{loader,identity,record});
                predicateInputs=new MethodBase[]{
                    AccessTools.DeclaredMethod(closure,"<AddAssetToBundleLoader>b__0",new[]{asset}),
                    AccessTools.DeclaredMethod(identity,"get_IsValid"),
                    AccessTools.DeclaredMethod(identity,"op_Equality",new[]{identity,identity}),
                    AccessTools.DeclaredMethod(identity,"Equals",new[]{identity})};
                if(!Free(add) || !add.IsStatic || add.ReturnType!=typeof(void) ||
                   !AssetGuard.Clear(predicateInputs,Free))return false;
                try {supportLoop=PrepareLoop(manager,loader);}
                catch(Exception){supportLoop=false;}
                Active=this;
                watch.Start();
                hook=new Harmony(Id);
                hook.Patch(add,transpiler:new HarmonyMethod(typeof(AssetRows),nameof(Rewrite)));
                if(!matched){Dispose();return false;}
                if(supportLoop)
                    hook.Patch(loop,transpiler:new HarmonyMethod(typeof(AssetRows),nameof(RewriteGroup)));
                log.LogInfo("Asset registration shortcut enabled. Initial loop="+matchedLoop);
                return true;
            }
            catch(Exception ex)
            {
                Dispose();
                log.LogInfo("Keeping original asset registration. "+ex.GetBaseException().Message);
                return false;
            }
        }

        // The input is an actual array. The original null sequence denotes empty.
        internal static T[] Append<T>(T[] source,T value)
        {
            var c=Active;
            if(c==null || !c.matched)return HarmonyLib.CollectionExtensions.AddItem(source,value).ToArray();
            long start=Stopwatch.GetTimestamp();
            if(typeof(T)==c.asset && c.batch!=null && c.batch.Defer(source,value))
            {
                c.appends++;
                c.pairs++;
                return source;
            }
            T[] next;
            if(typeof(T)!=c.bundle || c.slots==null || !c.slots.TryAppend(source,value,out next))
                next=Copy(source,value);
            c.appends++;
            if(typeof(T)==c.asset)c.pairs++;
            long delta=Stopwatch.GetTimestamp()-start;
            c.elapsed+=delta;
            if(typeof(T)==c.bundle)c.bundleTicks+=delta;
            if(c.started==0)c.started=c.watch.ElapsedMilliseconds;
            return next;
        }

        private static T[] Copy<T>(T[] source,T value)
        {
            int n=source==null ? 0 : source.Length;
            var next=new T[checked(n+1)];
            if(n!=0)Array.Copy(source,next,n);
            next[n]=value;
            return next;
        }

        private void SetAppends(List<CodeInstruction> result,int b,int a,string method)
        {
            var append=AccessTools.DeclaredMethod(typeof(AssetRows),method);
            foreach(int i in new[]{b,a})
            {
                result[i]=new CodeInstruction(OpCodes.Call,append.MakeGenericMethod(i==b?bundle:asset));
                result[i+1]=new CodeInstruction(OpCodes.Nop);
            }
        }

        internal static T Find<T>(T[] source,Func<T,bool> test,bool hasOriginal)
        {
            var c=Active;
            if(c==null || !c.matched || source==null || test==null)return source.FirstOrDefault(test);
            // The verified predicate is pure equality. Jotunn immediately discards
            // the result for an empty original ID. All real lookups still run.
            if(!hasOriginal){c.empty++;return default(T);}
            c.search++;
            long start=Stopwatch.GetTimestamp();
            var result=c.batch==null ? AssetBatch.Scan(source,test) : c.batch.Lookup(source,test);
            c.lookupTicks+=Stopwatch.GetTimestamp()-start;
            return result;
        }

        private static bool Call(CodeInstruction op,Type owner,string name,Type argument,int count)
        {
            if(op.opcode!=OpCodes.Call || !(op.operand is MethodInfo m) || m.DeclaringType!=owner ||
                m.Name!=name || !m.IsGenericMethod || !m.GetGenericArguments().SequenceEqual(new[]{argument}) ||
                m.GetParameters().Length!=count)return false;
            return Free(m) && Free(m.GetGenericMethodDefinition());
        }
        private static bool Field(CodeInstruction op,OpCode code,string name,Type type)
        {
            return op.opcode==code && op.operand is FieldInfo f && f.Name==name && f.FieldType==type;
        }
        private static bool Plain(List<CodeInstruction> src,int a,int n)
        {
            return a>=0 && a+n<=src.Count && src.Skip(a).Take(n).All(x=>x.labels.Count==0 && x.blocks.Count==0);
        }
        private static int FindAppend(List<CodeInstruction> src,Type type,string field)
        {
            int found=-1;
            for(int i=2;i<src.Count-2;++i)
            {
                if(!Call(src[i],typeof(HarmonyLib.CollectionExtensions),"AddItem",type,2))continue;
                if(found!=-1 || !Plain(src,i-2,5) ||
                   !Field(src[i-2],OpCodes.Ldfld,field,type.MakeArrayType()) ||
                   !src[i-1].IsLdloc() || !Call(src[i+1],typeof(Enumerable),"ToArray",type,1) ||
                   !Field(src[i+2],OpCodes.Stfld,field,type.MakeArrayType()) ||
                   !Equals(src[i-2].operand,src[i+2].operand))return -1;
                found=i;
            }
            return found;
        }
        private static int FindSearch(List<CodeInstruction> src,Type type,Type key)
        {
            int at=-1;
            for(int i=4;i<src.Count-11;++i)
            {
                if(!Call(src[i],typeof(Enumerable),"FirstOrDefault",type,2))continue;
                if(at!=-1 || !Plain(src,i-4,16) ||
                    !Field(src[i-4],OpCodes.Ldfld,"m_assetLoaders",type.MakeArrayType()) ||
                    src[i-3].opcode!=OpCodes.Ldloc_0 || src[i-2].opcode!=OpCodes.Ldftn ||
                    !(src[i-2].operand is MethodInfo pred) || pred.Name!="<AddAssetToBundleLoader>b__0" ||
                    src[i-1].opcode!=OpCodes.Newobj ||
                    !Field(src[i+1],OpCodes.Ldfld,"m_bundleLoaderIndex",typeof(int)) ||
                    !Field(src[i+2],OpCodes.Stfld,"originalBundleLoaderIndex",typeof(int)) ||
                    src[i+3].opcode!=OpCodes.Ldloc_0 || src[i+4].opcode!=OpCodes.Ldflda ||
                    !(src[i+4].operand is FieldInfo field) || field.Name!="assetRef" ||
                    !Field(src[i+5],OpCodes.Ldflda,"originalID",key) ||
                    !src[i+6].Calls(AccessTools.DeclaredMethod(key,"get_IsValid")) ||
                    (src[i+7].opcode!=OpCodes.Brfalse_S && src[i+7].opcode!=OpCodes.Brfalse) ||
                    src[i+8].opcode!=OpCodes.Ldloc_0 || src[i+9].opcode!=OpCodes.Ldfld ||
                    !Equals(src[i+9].operand,src[i+2].operand) || src[i+10].opcode!=OpCodes.Ldc_I4_0 ||
                    (src[i+11].opcode!=OpCodes.Ble_S && src[i+11].opcode!=OpCodes.Ble) ||
                    !(src[i+7].operand is Label invalid) || !(src[i+11].operand is Label missing) ||
                    !src.Skip(i+12).Any(ins=>ins.labels.Contains(invalid) && ins.labels.Contains(missing)))return -1;
                at=i;
            }
            return at;
        }

        internal static IEnumerable<CodeInstruction> Rewrite(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
        {
            var src=instructions.ToList();
            var c=Active;
            if(c==null)return src;
            c.matched=false;
            var info=Harmony.GetPatchInfo(c.add);
            if(!AssetGuard.Own(info,Id,rowRewrite,true) || c.retired)return src;
            var copy=AssetGuard.CopyBody(src,generator);
            if(copy==null || c.predicateInputs==null)return src;
            c.rowInputs=AssetGuard.Inputs(src.Select(x=>x.operand).OfType<MethodBase>().Concat(c.predicateInputs));
            if(!AssetGuard.Clear(c.rowInputs,Free))return src;
            var result=c.Transform(copy,generator);
            if(!c.matched)return src;
            result=StartupHelpers.PrefabNames(result,generator);
            return AssetGuard.Either(src,result,generator,AccessTools.DeclaredMethod(typeof(AssetRows),nameof(UseRow)));
        }
        internal List<CodeInstruction> Transform(List<CodeInstruction> src,ILGenerator generator)
        {
            int b=FindAppend(src,bundle,"m_bundleLoaders"),a=FindAppend(src,asset,"m_assetLoaders");
            int f=FindSearch(src,asset,identity);
            if(generator==null || b<0 || a<=f || f<=b)return src;
            var result=new List<CodeInstruction>(src);
            if(supportLoop)
            {
                int write=FindIndexWrite(src);
                if(write<0 || write<=f || write>=a)supportLoop=false;
                else result[write]=new CodeInstruction(OpCodes.Call,
                    AccessTools.DeclaredMethod(typeof(AssetRows),nameof(AddIndex)).MakeGenericMethod(identity));
            }
            allowSlots=supportLoop && ReplaceBundleLength(result,b);
            SetAppends(result,b,a,nameof(Append));
            result[f]=new CodeInstruction(OpCodes.Call,AccessTools.DeclaredMethod(typeof(AssetRows),nameof(Find)).MakeGenericMethod(asset));
            // In the verified pure branch move the getter once, retaining its
            // result for the original condition. The fallback is unmodified.
            MoveValidity(result,f,generator);
            matched=true;
            return result;
        }
        internal static void MoveValidity(List<CodeInstruction> result,int f,ILGenerator generator)
        {
            var valid=generator.DeclareLocal(typeof(bool));
            var read=result.GetRange(f+3,4);
            result.RemoveRange(f+3,4);
            result.Insert(f+3,new CodeInstruction(OpCodes.Ldloc,valid));
            read.Add(new CodeInstruction(OpCodes.Dup));
            read.Add(new CodeInstruction(OpCodes.Stloc,valid));
            result.InsertRange(f,read);
        }

        internal IEnumerator UntilMenu()
        {
            var wait=new WaitForSecondsRealtime(.2f);
            while(Active==this && watch.Elapsed.TotalSeconds<55)
            {
                try {if(menu.GetValue(null)!=null)break;}
                catch(Exception){break;}
                yield return wait;
            }
            Dispose();
        }
        public void Dispose()
        {
            if(Active==this){EndGroup();Active=null;}
            matched=false;
            if(hook==null)return;
            try {hook.UnpatchSelf();}
            catch(Exception ex){log?.LogWarning("Asset registration cleanup failed. "+ex.Message);}
            hook=null;
            log?.LogInfo("Asset rows pairs="+pairs+" appends="+appends+" emptyIDs="+empty+
                " searches="+search+" firstMs="+started+" copyMs="+(elapsed*1000/Stopwatch.Frequency)+
                " grouped="+staged+" publishMs="+commitMs+" bundleCopyMs="+(bundleTicks*1000/Stopwatch.Frequency)+
                " searchMs="+(lookupTicks*1000/Stopwatch.Frequency)+" groupedBundles="+groupedBundles);
        }
    }
}
