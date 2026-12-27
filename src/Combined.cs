using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Reflection.Emit;
using System.Threading;
using HarmonyLib;

namespace Oathforge
{
    internal static partial class StartupHelpers
    {
        private static int methodHits,emptyHits;
        private static Type lastClass;
        private static BindingFlags lastFlags;
        private static MethodInfo[] lastMethods;
        private static bool stableOrder,unstableOrder;
        private static HashSet<MethodInfo> emptyMethods;
        private static MetadataWatch methodDiscovery,attributeDiscovery;
        private static Type attributeRuntime;
        [ThreadStatic] private static MethodBase installingDiscovery;
        [ThreadStatic] private static string registeringId;
        private static int discoveryState;
        private static bool DiscoveryOwner(MethodBase original,string owner,bool installing)
        {
            try
            {
                if(original==null || string.IsNullOrEmpty(owner))return false;
                var edit=AccessTools.DeclaredMethod(typeof(StartupHelpers),nameof(UseDiscovery));
                return edit!=null && AssetGuard.Own(Harmony.GetPatchInfo(original),owner,edit,installing);
            }
            catch(Exception){return false;}
        }
        private static void ForgetDiscovery()
        {
            lastClass=null;lastMethods=null;emptyMethods=null;
            methodDiscovery=null;attributeDiscovery=null;attributeRuntime=null;
            stableOrder=unstableOrder=false;
        }

        // The three-argument MonoMod wrapper just boxes an opcode into a two-slot
        // array before invoking the emitter we already validated. Use that same
        // implementation before packing, only for the original generator.
        private static int typedEmits;
        private static void InstallEmitter(Harmony hook)
        {
            var emitter=PatchEmission.Current;
            if(emitter==null)return;
            try
            {
                var shim=typeof(MonoMod.Utils.ReflectionHelper).Module.GetType("MonoMod.Utils.Cil.ILGeneratorShimExt",true);
                var target=AccessTools.DeclaredMethod(shim,"DynEmit",new[]{typeof(ILGenerator),typeof(OpCode),typeof(object)});
                if(!Unmodified(target) || target.ReturnType!=typeof(object) ||
                   target.GetMethodBody().GetILAsByteArray().Length!=26)return;
                var prefix=AccessTools.DeclaredMethod(typeof(StartupHelpers),nameof(EmitTyped));
                hook.Patch(target,prefix:new HarmonyMethod(prefix));
                emitter.AttachOuter(target,prefix);
            }
            catch(Exception){emitter.RetireDispatch();}
        }
        private static bool EmitTyped(ILGenerator __0,OpCode __1,object __2,ref object __result)
        {
            var state=PatchEmission.Current;
            if(state==null || loader!=Thread.CurrentThread || !state.TryTyped(__0,__1,__2))return true;
            ++typedEmits;__result=null;return false;
        }

        // In Jotunn's initial registration, the same asset's name is read twice
        // separated only by string concatenation and a simple GUID field read.
        // Keep one local per call, never retain prefab identity across callbacks.
        private static bool prefabNames;
        internal static string PrefabStats(string text){return text+" reusePrefabName="+prefabNames;}
        internal static List<CodeInstruction> PrefabNames(List<CodeInstruction> code,ILGenerator generator)
        {
            prefabNames=false;
            if(generator==null || code.Count<23 || !Equals(code[5].operand,"JVL_BundleWrapper_") ||
               !Equals(code[16].operand,"/Prefabs/") || code[9].opcode!=OpCodes.Callvirt ||
               code[20].opcode!=OpCodes.Callvirt || !Equals(code[9].operand,code[20].operand) ||
               !(code[9].operand is MethodInfo name) || name.Name!="get_name" ||
               name.DeclaringType.FullName!="UnityEngine.Object" || !Unmodified(name) ||
               !(code[7].operand is FieldInfo asset) || asset.Module.ModuleVersionId!=new Guid("7c217502-a8f7-41ac-a39d-27d84de131ac") ||
               !(code[15].operand is MethodInfo guid) || guid.Name!="get_GUID" ||
               guid.Module.ModuleVersionId!=new Guid("fca32019-e8e4-4f4f-9f48-9fcb90a6b753") || !Unmodified(guid) ||
               !Equals(code[10].operand,typeof(string).GetMethod("Concat",new[]{typeof(string),typeof(string)})))return code;
            for(int i=6;i<=8;i++)if(code[i].opcode!=code[i+11].opcode || !Equals(code[i].operand,code[i+11].operand))return code;
            for(int i=9;i<=20;i++)if(code[i].labels.Count!=0 || code[i].blocks.Count!=0)return code;
            var local=generator.DeclareLocal(typeof(string));
            code[20]=new CodeInstruction(OpCodes.Pop);
            code.Insert(21,new CodeInstruction(OpCodes.Ldloc,local));
            code.Insert(10,new CodeInstruction(OpCodes.Stloc,local));
            code.Insert(10,new CodeInstruction(OpCodes.Dup));
            prefabNames=true;
            return code;
        }

        // Harmony looks for several optional methods on each patch class.
        // Reuse the method array only inside the reviewed read-only query.
        // Never cache a positive attribute result or a patch decision.
        private static void InstallDiscovery(Harmony hook)
        {
            try{
                var module=typeof(Harmony).Module;
                if(module.ModuleVersionId!=new Guid("474744d6-5d8e-460f-a08c-d5fd82b5d65f"))return;
                var scan=AccessTools.DeclaredMethod(module.GetType("HarmonyLib.PatchTools",true),
                    "GetPatchMethod",new[]{typeof(Type),typeof(string)});
                var check=AccessTools.DeclaredMethod(module.GetType("HarmonyLib.PatchTools+<>c__DisplayClass2_0",true),
                    "<GetPatchMethod>b__0",new[]{typeof(MethodInfo)});
                if(!Unmodified(scan) || !Unmodified(check) || scan.ReturnType!=typeof(MethodInfo) ||
                   check.ReturnType!=typeof(bool))return;
                ForgetDiscovery();
                methodDiscovery=MetadataWatch.Discovery(false,typeof(object).GetType());
                attributeRuntime=check.GetType();
                attributeDiscovery=MetadataWatch.Discovery(true,attributeRuntime);
                discoveryState=(methodDiscovery!=null?1:0)|(attributeDiscovery!=null?2:0);
                registeringId=hook.Id;
                var patch=new HarmonyMethod(typeof(StartupHelpers),"UseDiscovery");
                if(methodDiscovery!=null){
                    installingDiscovery=scan;
                    hook.Patch(scan,transpiler:patch);
                    installingDiscovery=null;
                    if(!DiscoveryOwner(scan,hook.Id,false))methodDiscovery=null;
                    else discoveryState|=4;
                }
                if(attributeDiscovery!=null && Unmodified(check)){
                    emptyMethods=new HashSet<MethodInfo>();
                    installingDiscovery=check;
                    hook.Patch(check,transpiler:patch);
                    installingDiscovery=null;
                    if(!DiscoveryOwner(check,hook.Id,false))attributeDiscovery=null;
                    else discoveryState|=8;
                }
            }catch(Exception){ForgetDiscovery();discoveryState|=64;}
            finally{installingDiscovery=null;registeringId=null;}
        }
        private static IEnumerable<CodeInstruction> UseDiscovery(IEnumerable<CodeInstruction> instructions,MethodBase original)
        {
            // Only the initial verified wrapper may reuse a shared array. A
            // later regeneration, even after a removal, gets the native read.
            if(installingDiscovery==null || !Equals(installingDiscovery,original) ||
               loader!=Thread.CurrentThread || !DiscoveryOwner(original,registeringId,true))return instructions;
            var code=new List<CodeInstruction>(instructions);
            var methods=typeof(Type).GetMethod("GetMethods",new[]{typeof(BindingFlags)});
            var attrs=typeof(MemberInfo).GetMethod("GetCustomAttributes",new[]{typeof(bool)});
            int hit=-1;
            for(int i=0;i<code.Count;i++){
                if(code[i].opcode!=OpCodes.Callvirt || !(Equals(code[i].operand,methods)||Equals(code[i].operand,attrs)))continue;
                if(hit!=-1)return code;
                hit=i;
            }
            if(hit>=0){
                discoveryState|=Equals(code[hit].operand,methods)?16:32;
                code[hit].opcode=OpCodes.Call;
                code[hit].operand=AccessTools.DeclaredMethod(typeof(StartupHelpers),
                    Equals(code[hit].operand,methods)?"ClassMethods":"AttributesOf");
            }
            return code;
        }
        internal static MethodInfo[] ClassMethods(Type type,BindingFlags flags)
        {
            var guard=methodDiscovery;
            if(loader!=Thread.CurrentThread || guard==null || type==null ||
               type.GetType()!=typeof(object).GetType() || !guard.Clear() ||
               type.Assembly.IsDynamic)return type.GetMethods(flags);
            if(ReferenceEquals(lastClass,type) && flags==lastFlags && lastMethods!=null){
                if(stableOrder){++methodHits;return lastMethods;}
                var second=type.GetMethods(flags);
                if(!unstableOrder){
                    stableOrder=SameOrder(lastMethods,second);
                    unstableOrder=!stableOrder;
                }
                return second;
            }
            var found=type.GetMethods(flags);
            if(found==null || guard!=methodDiscovery || !guard.Clear())return found;
            stableOrder=unstableOrder=false;
            lastClass=type;lastFlags=flags;lastMethods=found;
            return found;
        }
        internal static bool SameOrder(MethodInfo[] first,MethodInfo[] second)
        {
            if(first.Length!=second.Length)return false;
            for(int i=0;i<first.Length;i++)if(!ReferenceEquals(first[i],second[i]))return false;
            return true;
        }
        internal static object[] AttributesOf(MemberInfo member,bool inherit)
        {
            var method=member as MethodInfo;
            var guard=attributeDiscovery;
            if(!inherit || method==null || emptyMethods==null || loader!=Thread.CurrentThread ||
               guard==null || method.GetType()!=attributeRuntime || !guard.Clear() ||
               method.DeclaringType==null || method.Module.Assembly.IsDynamic)
                return member.GetCustomAttributes(inherit);
            if(emptyMethods.Contains(method)){++emptyHits;return Array.Empty<object>();}
            var found=method.GetCustomAttributes(true);
            if(found!=null && found.Length==0 && guard==attributeDiscovery && guard.Clear() &&
               emptyMethods!=null && emptyMethods.Count<8192)emptyMethods.Add(method);
            return found;
        }

        } }
