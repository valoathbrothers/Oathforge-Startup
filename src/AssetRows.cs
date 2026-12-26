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
        private bool matched;
        private int pairs,appends,empty,search;
        private long started,elapsed,lookupTicks,bundleTicks;
        [ThreadStatic] internal static AssetRows Active;
        internal AssetRows(ManualLogSource log){this.log=log;}

        private static bool Free(MethodBase m)
        {
            return m!=null && !(Harmony.GetPatchInfo(m)?.Owners.Count>0);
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
                if(!Free(add) || !add.IsStatic || add.ReturnType!=typeof(void) ||
                   !Free(AccessTools.DeclaredMethod(closure,"<AddAssetToBundleLoader>b__0",new[]{asset})) ||
                   !Free(AccessTools.DeclaredMethod(identity,"get_IsValid")) ||
                   !Free(AccessTools.DeclaredMethod(identity,"op_Equality",new[]{identity,identity})) ||
                   !Free(AccessTools.DeclaredMethod(identity,"Equals",new[]{identity})))return false;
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
            if(info!=null && info.Owners.Any(o=>o!=Id))return src;
            var result=c.Transform(src);
            return c.matched ? StartupHelpers.PrefabNames(result,generator) : result;
        }
        internal List<CodeInstruction> Transform(List<CodeInstruction> src)
        {
            int b=FindAppend(src,bundle,"m_bundleLoaders"),a=FindAppend(src,asset,"m_assetLoaders");
            int f=FindSearch(src,asset,identity);
            if(b<0 || a<=f || f<=b)return src;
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
            // Re-evaluate the same four field-reading instructions on the local closure.
            result.InsertRange(f,src.Skip(f+3).Take(4).Select(x=>new CodeInstruction(x.opcode,x.operand)));
            matched=true;
            return result;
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
