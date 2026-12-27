using System;
using System.IO;
using System.Reflection;
using System.Reflection.Emit;
using System.Diagnostics;
using System.Globalization;
using System.Collections.Generic;
using BepInEx.Logging;
using HarmonyLib;

namespace Oathforge
{
    // Tune the optional buffer at Unity's validated call site. Only a reviewed
    // sequence can claim a completed engine request for this exact stream.
    internal sealed class BundleReads
    {
        [ThreadStatic] internal static BundleReads Active;
        private static readonly Type Resource=typeof(object).Assembly.GetType("System.Reflection.RuntimeAssembly+UnmanagedMemoryStreamForModule");
        internal static MethodInfo Outer,Inner,AsyncOuter,AsyncInner;
        private long Bytes,Ticks,priorBytes,priorTicks;
        private int Started,Completed,reported,normal,chunked,lzma,tuned,asyncRequests,fileRequests;
        private static bool syncReady,asyncReady;
        internal static bool CanRequest=>Active!=null && asyncReady && syncReady &&
            Clear(AsyncOuter,AsyncInner) && Clear(Outer,Inner);
        private static readonly MethodInfo reader=typeof(BundleReads).GetMethod(nameof(Rewrite),
            BindingFlags.NonPublic|BindingFlags.Static|BindingFlags.DeclaredOnly);
        private static bool Clear(MethodInfo outer,MethodInfo inner)
        {
            if(!Free(inner) || outer==null)return false;
            return AssetGuard.Own(Harmony.GetPatchInfo(outer),"001.oathforge.config",reader,false);
        }
        private static bool Free(MethodInfo m)=>m!=null && m.IsStatic && StartupHelpers.Unmodified(m);
        private static void Attach(Harmony hook,Type bundle,string name,out MethodInfo outer,out MethodInfo inner)
        {
            outer=AccessTools.DeclaredMethod(bundle,name,new[]{typeof(Stream)});
            inner=AccessTools.DeclaredMethod(bundle,name+"Internal",new[]{typeof(Stream),typeof(uint),typeof(uint)});
            if(!Free(outer)||!Free(inner)||outer.ReturnType!=inner.ReturnType)return;
            hook.Patch(outer,transpiler:new HarmonyMethod(typeof(BundleReads),nameof(Rewrite)));
        }
        internal static BundleReads Install(Harmony hook,ManualLogSource log,bool allowAsync)
        {
            try {
                var engine=Assembly.Load("UnityEngine.AssetBundleModule");
                if(Resource==null || engine.ManifestModule.ModuleVersionId!=new Guid("7a0dd91d-37ee-4dda-9fc7-2b486cdba1d6"))return null;
                var bundle=engine.GetType("UnityEngine.AssetBundle",true);
                syncReady=asyncReady=false;AsyncOuter=AsyncInner=null;
                Attach(hook,bundle,"LoadFromStream",out Outer,out Inner);
                if(allowAsync)Attach(hook,bundle,"LoadFromStreamAsync",out AsyncOuter,out AsyncInner);
                log.LogInfo("Native stream tuning sync="+syncReady+" async="+asyncReady+" assetStore=off");
                Active=new BundleReads();
                if(allowAsync && syncReady && asyncReady)
                {
                    try { StreamSuite.Start(log); }
                    catch(Exception e){log.LogInfo("Keeping standard stream order. "+e.GetBaseException().GetType().Name);}
                }
                return Active;
            }catch(Exception e){log.LogInfo("Keeping original Unity requests: "+e.GetType().Name);return null;}
        }
        internal static IEnumerable<CodeInstruction> Rewrite(IEnumerable<CodeInstruction> instructions,ILGenerator generator,MethodBase original)
        {
            bool async=Equals(original,AsyncOuter);
            var inside=async?AsyncInner:Inner;
            var body=new List<CodeInstruction>(instructions);
            int ix=body.FindIndex(i=>i.opcode==OpCodes.Call && Equals(i.operand,inside));
            if(ix<3 || (!async && !Equals(original,Outer)) ||
                body.FindLastIndex(i=>i.opcode==OpCodes.Call && Equals(i.operand,inside))!=ix ||
                body[ix-3].opcode!=OpCodes.Ldarg_0 || body[ix-2].opcode!=OpCodes.Ldc_I4_0 ||
                body[ix-1].opcode!=OpCodes.Ldc_I4_0 || body.GetRange(ix-3,4).Exists(i=>i.labels.Count>0 || i.blocks.Count>0))return body;
            var stamp=generator.DeclareLocal(typeof(long));
            body.InsertRange(ix+1,new[]{
                new CodeInstruction(OpCodes.Ldloc,stamp),
                new CodeInstruction(OpCodes.Call,AccessTools.Method(typeof(BundleReads),nameof(Finish)))
            });
            body[ix-1]=new CodeInstruction(OpCodes.Ldarg_0);
            body.InsertRange(ix,new[]{
                new CodeInstruction(async?OpCodes.Ldc_I4_1:OpCodes.Ldc_I4_0),
                new CodeInstruction(OpCodes.Ldloca,stamp),
                new CodeInstruction(OpCodes.Call,AccessTools.Method(typeof(BundleReads),nameof(Choose)))
            });
            if(async)asyncReady=true;
            else
            {
                var ordinary=generator.DefineLabel();
                var finish=generator.DefineLabel();
                var value=generator.DeclareLocal(typeof(UnityEngine.AssetBundle));
                body[ix-3].labels.Add(ordinary);
                body[ix+4].labels.Add(finish);
                body.InsertRange(ix-3,new[]{
                    new CodeInstruction(OpCodes.Ldarg_0),
                    new CodeInstruction(OpCodes.Ldloca,stamp),
                    new CodeInstruction(OpCodes.Ldloca,value),
                    new CodeInstruction(OpCodes.Call,AccessTools.DeclaredMethod(typeof(StreamSuite),nameof(StreamSuite.Take))),
                    new CodeInstruction(OpCodes.Brfalse,ordinary),
                    new CodeInstruction(OpCodes.Ldloc,value),
                    new CodeInstruction(OpCodes.Br,finish)
                });
                syncReady=true;
            }
            return body;
        }
        internal static void RecordPrepared(long size)
        {
            var c=Active;
            if(c==null)return;
            c.Bytes+=size;
            ++c.Started;
            ++c.lzma;
            ++c.fileRequests;
        }
        private static uint Choose(Stream stream,bool async,out long stamp)
        {
            var c=Active;stamp=0;
            if(c==null)return 0;
            try{
                var patch=Harmony.GetPatchInfo(async?AsyncOuter:Outer);
                if(stream==null || stream.GetType()!=Resource || c.Started>=1024 ||
                    !Free(async?AsyncInner:Inner) || patch==null || patch.Transpilers.Count!=1 ||
                    patch.Transpilers[0].owner!="001.oathforge.config" || patch.Prefixes.Count+patch.Postfixes.Count+
                    patch.Finalizers.Count+patch.ILManipulators.Count!=0){c.normal++;return 0;}
                var size=stream.Length;
                var kind=StreamLayout.Inspect(stream);
                if(kind==StreamLayout.Kind.Unknown){c.normal++;return 0;}
                if(kind==StreamLayout.Kind.Chunked)c.chunked++;else c.lzma++;
                uint buffer=StreamLayout.Buffer(kind,size);
                if(buffer!=0)c.tuned++;
                if(async)c.asyncRequests++;
                c.Bytes+=size;c.Started++;stamp=Stopwatch.GetTimestamp();
                return buffer;
            }catch(Exception){c.normal++;return 0;}
        }
        private static void Finish(long stamp)
        {
            if(stamp==0 || Active==null)return;
            Active.Ticks+=Stopwatch.GetTimestamp()-stamp;Active.Completed++;
        }
        private static string Ms(long t)=>(t*1000.0/Stopwatch.Frequency).ToString("F2",CultureInfo.InvariantCulture);
        internal void Window(ManualLogSource log,string loading)
        {
            if(Started==reported)return;
            log.LogInfo("Embedded window "+loading+" calls="+(Started-reported)+" bytes="+(Bytes-priorBytes)+" ms="+Ms(Ticks-priorTicks));
            reported=Started;priorBytes=Bytes;priorTicks=Ticks;
        }
        internal void Report(ManualLogSource log,bool clean)
        {
            log.LogInfo("Public streams calls="+Started+" returned="+Completed+" lzma="+lzma+" chunked="+chunked+
                " tuned="+tuned+" asyncRequests="+asyncRequests+" original="+normal+" ms="+Ms(Ticks)+" asyncFiles="+fileRequests);
        }
    }
}
