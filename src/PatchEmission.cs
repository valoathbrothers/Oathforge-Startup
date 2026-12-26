using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using MonoMod.Utils.Cil;
using CilOp=Mono.Cecil.Cil.OpCode;
using CilCodes=Mono.Cecil.Cil.OpCodes;
using Helpers=MonoMod.Utils.Extensions;

namespace Oathforge
{
    // Short-lived helpers for the staged MonoMod version. No caching of methods,
    // operands, dynamic code, patch lists or decisions about callback order.
    internal sealed class PatchEmission
    {
        [ThreadStatic] private static PatchEmission active;
        private readonly Type generator;
        private readonly MethodInfo emit,fix,wide,small;
        private readonly CilOp[] longs=new CilOp[256],shorts=new CilOp[256];
        private readonly bool[] paired=new bool[256];
        private readonly string owner;
        internal int Direct,Regular,Branches;
        private PatchOrder order;
        private ModuleLookups lookups;
        private OriginalMethods originals;
        private ImportInputs imports;
        internal string Summary=>StartupHelpers.WithStats("Patch helpers direct="+Direct+" regular="+Regular+" branches="+Branches)+order?.Summary+lookups?.Summary+originals?.Summary+imports?.Summary;

        private PatchEmission(string id)
        {
            owner=id;
            var d=new DynamicMethod("OathforgeEmitCheck",typeof(void),Type.EmptyTypes);
            generator=d.GetILGenerator().GetType();
            emit=AccessTools.DeclaredMethod(typeof(ILGeneratorShimExt),"DynEmit",new[]{typeof(ILGenerator),typeof(object[])});
            fix=AccessTools.DeclaredMethod(typeof(Helpers),"FixShortLongOps",new[]{typeof(Mono.Cecil.MethodDefinition)});
            wide=AccessTools.DeclaredMethod(typeof(Helpers),"ToLongOp",new[]{typeof(CilOp)});
            small=AccessTools.DeclaredMethod(typeof(Helpers),"ToShortOp",new[]{typeof(CilOp)});
        }
        private static bool Free(MethodInfo method)=>method!=null && !(Harmony.GetPatchInfo(method)?.Owners.Count>0);

        private bool Check()
        {
            if(generator.Assembly!=typeof(ILGenerator).Assembly ||
                generator.GetField("Target",BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic)!=null ||
                !Free(emit) || !Free(fix) || !Free(wide) || !Free(small))return false;
            var table=AccessTools.DeclaredField(typeof(ILGeneratorShimExt),"_Emitters")?.GetValue(null)
                as Dictionary<Type,MethodInfo>;
            if(table==null)return false;
            foreach(Type t in new[]{typeof(MethodInfo),typeof(ConstructorInfo),typeof(FieldInfo),typeof(Type),
                typeof(LocalBuilder),typeof(Label),typeof(Label[]),typeof(string),typeof(int),typeof(long),
                typeof(float),typeof(double),typeof(byte),typeof(sbyte),typeof(short)})
            {
                if(!table.TryGetValue(t,out var method) || method.ReturnType!=typeof(void) ||
                   !Equals(method,typeof(ILGenerator).GetMethod("Emit",new[]{typeof(OpCode),t})))return false;
            }
            // Use the library itself to learn its branch pairs. No assumptions
            // about which instruction widths the original algorithm will pick.
            int pairs=0;
            foreach(var field in typeof(CilCodes).GetFields(BindingFlags.Public|BindingFlags.Static))
            {
                if(field.FieldType!=typeof(CilOp))continue;
                var op=(CilOp)field.GetValue(null);
                if(op.OperandType!=Mono.Cecil.Cil.OperandType.InlineBrTarget &&
                   op.OperandType!=Mono.Cecil.Cil.OperandType.ShortInlineBrTarget)continue;
                var l=Helpers.ToLongOp(op);
                var s=Helpers.ToShortOp(op);
                if(l.OperandType!=Mono.Cecil.Cil.OperandType.InlineBrTarget ||
                   s.OperandType!=Mono.Cecil.Cil.OperandType.ShortInlineBrTarget ||
                   Helpers.ToLongOp(s)!=l || Helpers.ToShortOp(l)!=s)return false;
                int key=(byte)op.Code;
                if(paired[key])return false;
                longs[key]=l;
                shorts[key]=s;
                paired[key]=true;
                pairs++;
            }
            return pairs==28;
        }

        internal static PatchEmission Install(Harmony hook)
        {
            if(active!=null ||
               typeof(Harmony).Module.ModuleVersionId!=new Guid("474744d6-5d8e-460f-a08c-d5fd82b5d65f") ||
               typeof(ILGeneratorShimExt).Module.ModuleVersionId!=new Guid("6733e342-b5b5-49bb-a815-373898724469") ||
               typeof(CilOp).Module.ModuleVersionId!=new Guid("6034b380-a22b-41a5-96c9-dc29d282c0a9") ||
               typeof(MonoMod.RuntimeDetour.ILHook).Module.ModuleVersionId!=new Guid("4e2760c7-517c-4ea7-9c63-3d67e84b319f"))return null;
            var state=new PatchEmission(hook.Id);
            if(!state.Check())return null;
            // Keep the native path for installation and removal.
            hook.Patch(state.emit,prefix:new HarmonyMethod(typeof(PatchEmission),nameof(BeforeEmit)));
            hook.Patch(state.fix,transpiler:new HarmonyMethod(typeof(PatchEmission),nameof(Rewrite)));
            active=state;
            StartupHelpers.StartNames(hook);
            try {state.order=PatchOrder.Install(hook);}
            catch(Exception){state.order=null;}
            try {state.lookups=ModuleLookups.Install(hook);}
            catch(Exception){state.lookups=null;}
            try {state.originals=OriginalMethods.Install(hook);}
            catch(Exception){state.originals=null;}
            try {state.imports=ImportInputs.Install(hook);}
            catch(Exception){state.imports=null;}
            state.Recheck();
            return state;
        }
        private bool Owned(MethodInfo method)
        {
            var info=Harmony.GetPatchInfo(method);
            return info!=null && info.Owners.Count==1 && info.Owners.Contains(owner);
        }
        internal void Recheck()
        {
            if(active!=this)return;
            try { order?.Check(); lookups?.Check(); originals?.Check(); imports?.Check(); if(Owned(emit) && Owned(fix) && Free(wide) && Free(small))return; }
            catch(Exception){}
            Stop();
        }
        internal void Stop(){if(active==this){imports?.Stop();originals?.Stop();lookups?.Stop();order?.Stop();StartupHelpers.EndNames();active=null;}}

        // Match only the ordinary runtime generator and exact two-argument
        // shapes used by MonoMod. Proxy generators and unfamiliar cases stay
        // with its original overload selection and reflection invocation.
        private static bool BeforeEmit(ILGenerator __0,object[] __1,ref object __result)
        {
            var a=active;
            if(a==null)return true;
            if(__0==null || __0.GetType()!=a.generator || __1==null || __1.Length!=2 ||
               !(__1[0] is OpCode op) || !a.Emit(__0,op,__1[1])){++a.Regular;return true;}
            ++a.Direct;
            __result=null;
            return false;
        }
        private bool Emit(ILGenerator g,OpCode op,object value)
        {
            try
            {
                if(value is MethodInfo m)g.Emit(op,m);
                else if(value is FieldInfo f)g.Emit(op,f);
                else if(value is Type type)g.Emit(op,type);
                else if(value is ConstructorInfo ctor)g.Emit(op,ctor);
                else if(value is Label label)g.Emit(op,label);
                else if(value is Label[] labels)g.Emit(op,labels);
                else if(value is LocalBuilder local)g.Emit(op,local);
                else if(value is string str)g.Emit(op,str);
                else if(value is int i)g.Emit(op,i);
                else if(value is long l)g.Emit(op,l);
                else if(value is float single)g.Emit(op,single);
                else if(value is double dbl)g.Emit(op,dbl);
                else if(value is byte b)g.Emit(op,b);
                else if(value is sbyte sb)g.Emit(op,sb);
                else if(value is short sh)g.Emit(op,sh);
                else return false;
                return true;
            }
            // Match MethodBase.Invoke. Never emit a second time on failure.
            catch(Exception e){throw new TargetInvocationException(e);}
        }

        internal static CilOp Long(CilOp op)
        {
            var a=active;
            int key=(byte)op.Code;
            if(a!=null && a.paired[key]){++a.Branches;return a.longs[key];}
            return Helpers.ToLongOp(op);
        }
        internal static CilOp Short(CilOp op)
        {
            var a=active;
            int key=(byte)op.Code;
            if(a!=null && a.paired[key]){++a.Branches;return a.shorts[key];}
            return Helpers.ToShortOp(op);
        }
        private static IEnumerable<CodeInstruction> Rewrite(IEnumerable<CodeInstruction> instructions)
        {
            var body=new List<CodeInstruction>(instructions);
            var toLong=AccessTools.DeclaredMethod(typeof(Helpers),"ToLongOp",new[]{typeof(CilOp)});
            var toShort=AccessTools.DeclaredMethod(typeof(Helpers),"ToShortOp",new[]{typeof(CilOp)});
            var l=body.FindAll(x=>x.Calls(toLong));
            var s=body.FindAll(x=>x.Calls(toShort));
            if(l.Count==1 && s.Count==1)
            {
                l[0].operand=AccessTools.DeclaredMethod(typeof(PatchEmission),nameof(Long));
                s[0].operand=AccessTools.DeclaredMethod(typeof(PatchEmission),nameof(Short));
            }
            return body;
        }
    }
}
