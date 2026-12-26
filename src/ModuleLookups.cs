using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using MonoMod.Utils;

namespace Oathforge
{
    // Only the input metadata of the supported MonoMod reader. Always let
    // MonoMod import the result into the current method and apply the patch.
    internal sealed class ModuleLookups
    {
        [ThreadStatic] internal static ModuleLookups Active;
        private static readonly Type Runtime=typeof(string).Module.GetType();
        private static readonly string[] Names={"ResolveMethod","ResolveField","ResolveType","ResolveMember"};
        private static readonly Type[] Args={typeof(int),typeof(Type[]),typeof(Type[])};
        private static readonly MethodInfo[] Calls=Array.ConvertAll(Names,n=>typeof(Module).GetMethod(n,Args));
        private readonly Dictionary<Module,Dictionary<long,MemberInfo>> modules=new Dictionary<Module,Dictionary<long,MemberInfo>>();
        private Dictionary<long,MemberInfo> recent;
        private Module last;
        private MethodInfo reader;
        private string owner;
        private bool matched;
        private int hits,stored,bypass;
        internal string Summary=>" resolveHits="+hits+" resolveStored="+stored+" resolveNormal="+bypass;

        private static bool Free(MethodInfo m)=>m!=null && !(Harmony.GetPatchInfo(m)?.Owners.Count>0);
        internal static ModuleLookups Install(Harmony h)
        {
            if(Active!=null || typeof(DynamicMethodDefinition).Module.ModuleVersionId!=
                new Guid("6733e342-b5b5-49bb-a815-373898724469") || !Array.TrueForAll(Calls,Free))return null;
            var context=typeof(DynamicMethodDefinition).GetNestedType("<>c__DisplayClass3_0",BindingFlags.NonPublic);
            if(context==null)return null;
            var method=AccessTools.DeclaredMethod(context,"<_CopyMethodToDefinition>g__ResolveTokenAs|1");
            if(!Free(method) || method.IsStatic || method.ReturnType!=typeof(Mono.Cecil.MemberReference))return null;
            var a=new ModuleLookups {reader=method,owner=h.Id};
            Active=a;
            try
            {
                h.Patch(method,transpiler:new HarmonyMethod(typeof(ModuleLookups),nameof(Rewrite)));
                if(a.matched)return a;
            }
            catch(Exception){a.Stop();throw;}
            a.Stop();
            return null;
        }
        private static IEnumerable<CodeInstruction> Rewrite(IEnumerable<CodeInstruction> source,MethodBase method)
        {
            var a=Active;
            if(a==null || !Equals(method,a.reader))return source;
            a.matched=false;
            var p=Harmony.GetPatchInfo(method);
            if(p!=null)foreach(string id in p.Owners)if(id!=a.owner)return source;
            var code=new List<CodeInstruction>(source);
            var replacements=new CodeInstruction[Calls.Length];
            for(int i=0;i<Calls.Length;i++)
            {
                var sites=code.FindAll(op=>op.opcode==OpCodes.Callvirt && Equals(op.operand,Calls[i]));
                if(sites.Count!=1 || sites[0].blocks.Count>0 || sites[0].labels.Count>0)return code;
                replacements[i]=sites[0];
            }
            for(int i=0;i<Calls.Length;i++)
            {
                replacements[i].opcode=OpCodes.Call;
                replacements[i].operand=AccessTools.DeclaredMethod(typeof(ModuleLookups),Names[i]);
            }
            a.matched=true;
            return code;
        }
        internal void Check()
        {
            if(Active==this && (!matched || !Array.TrueForAll(Calls,Free)))Stop();
        }
        internal void Stop()
        {
            if(Active==this)Active=null;
            last=null;recent=null;modules.Clear();
        }
        internal static MethodBase ResolveMethod(Module m,int t,Type[] a,Type[] b)=>(MethodBase)Read(m,t,a,b,0);
        internal static FieldInfo ResolveField(Module m,int t,Type[] a,Type[] b)=>(FieldInfo)Read(m,t,a,b,1);
        internal static Type ResolveType(Module m,int t,Type[] a,Type[] b)=>(Type)Read(m,t,a,b,2);
        internal static MemberInfo ResolveMember(Module m,int t,Type[] a,Type[] b)=>Read(m,t,a,b,3);

        private static MemberInfo Read(Module m,int token,Type[] type,Type[] method,int kind)
        {
            var s=Active;
            Dictionary<long,MemberInfo> table=null;
            long key=((long)kind<<32)|(uint)token;
            if(s!=null && (type==null || type.Length==0) && (method==null || method.Length==0) &&
               m!=null && m.GetType()==Runtime)
            {
                if(ReferenceEquals(s.last,m))table=s.recent;
                else if(!m.Assembly.IsDynamic && !m.Assembly.ReflectionOnly)
                {
                    if(!s.modules.TryGetValue(m,out table) && s.modules.Count<128)
                        s.modules.Add(m,table=new Dictionary<long,MemberInfo>());
                    s.last=m;s.recent=table;
                }
                if(table!=null && table.TryGetValue(key,out var prior)){s.hits++;return prior;}
            }
            // Keep kind-specific failures. No negative or context-sensitive result is cached.
            MemberInfo answer;
            switch(kind)
            {
                case 0: answer=m.ResolveMethod(token,type,method);break;
                case 1: answer=m.ResolveField(token,type,method);break;
                case 2: answer=m.ResolveType(token,type,method);break;
                default: answer=m.ResolveMember(token,type,method);break;
            }
            if(table!=null && answer!=null && s.stored<32768 && s==Active)
            {
                table[key]=answer;
                ++s.stored;
            }
            else if(s!=null)++s.bypass;
            return answer;
        }
    }
}
