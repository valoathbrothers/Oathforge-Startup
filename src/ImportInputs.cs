using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using MonoMod.Utils;

namespace Oathforge
{
    // Only read-only uses inside the pinned importers. New Cecil references are
    // still created by the importer for the actual method being patched.
    internal sealed class ImportInputs
    {
        [ThreadStatic] internal static ImportInputs Active;
        private readonly Dictionary<MethodBase,ParameterInfo[]> parameters=new Dictionary<MethodBase,ParameterInfo[]>();
        private readonly Dictionary<Assembly,AssemblyName> names=new Dictionary<Assembly,AssemblyName>();
        private static readonly Type RuntimeMethod=typeof(string).GetMethod("ToString",Type.EmptyTypes).GetType();
        private static readonly Type RuntimeAssembly=typeof(string).Assembly.GetType();
        private static readonly MethodInfo GetName=typeof(Assembly).GetMethod("GetName",Type.EmptyTypes);
        private static readonly MethodInfo GetParameters=typeof(MethodBase).GetMethod("GetParameters",Type.EmptyTypes);
        private readonly Dictionary<MethodBase,int> sites=new Dictionary<MethodBase,int>();
        private int arguments,identities;
        private string owner;
        internal string Summary=>" importArgs="+arguments+" importNames="+identities;
        internal static ParameterInfo[] Arguments(MethodBase m)
        {
            var c=Active;
            if(c==null || m==null || m.GetType()!=RuntimeMethod)return m.GetParameters();
            if(c.parameters.TryGetValue(m,out var items)){++c.arguments;return items;}
            var original=m.GetParameters();
            if(c.parameters.Count<16384 && !m.IsGenericMethod && m.DeclaringType!=null &&
               !m.DeclaringType.IsGenericType && !m.Module.Assembly.IsDynamic)
                c.parameters[m]=original;
            return original;
        }
        internal static AssemblyName Identity(Assembly a)
        {
            var c=Active;
            if(c==null || a==null || a.GetType()!=RuntimeAssembly)return a.GetName();
            if(!c.names.TryGetValue(a,out var item))
            {
                if(a.IsDynamic || a.ReflectionOnly || c.names.Count>=512)return a.GetName();
                item=a.GetName();
                c.names[a]=item;
            }
            else ++c.identities;
            // Never share a mutable AssemblyName or token with an emitted module.
            try
            {
                var copy=(AssemblyName)item.Clone();
                var token=item.GetPublicKeyToken();
                if(token!=null && token.Length>0 && ReferenceEquals(copy.GetPublicKeyToken(),token))
                    copy.SetPublicKeyToken((byte[])token.Clone());
                return copy;
            }
            catch(Exception){return a.GetName();}
        }
        internal void Stop(){if(Active==this)Active=null;parameters.Clear();names.Clear();}
        private static bool Free(MethodBase m)=>m!=null && !(Harmony.GetPatchInfo(m)?.Owners.Count>0);
        private void Add(Type t,string name,int bytes,int calls)
        {
            var m=AccessTools.GetDeclaredMethods(t).SingleOrDefault(x=>x.Name==name &&
                x.GetMethodBody()?.GetILAsByteArray().Length==bytes);
            if(Free(m))sites.Add(m,calls);
        }
        private static bool Clear()=>Free(GetName) && Free(GetParameters) &&
            Free(RuntimeMethod.GetMethod("GetParameters",Type.EmptyTypes)) &&
            Free(RuntimeAssembly.GetMethod("GetName",Type.EmptyTypes));
        internal static ImportInputs Install(Harmony h)
        {
            if(Active!=null || !Clear() ||
                typeof(MMReflectionImporter).Module.ModuleVersionId!=new Guid("6733e342-b5b5-49bb-a815-373898724469") ||
                typeof(Harmony).Module.ModuleVersionId!=new Guid("474744d6-5d8e-460f-a08c-d5fd82b5d65f"))return null;
            var state=new ImportInputs{owner=h.Id};
            var hm=typeof(Harmony).Assembly.GetType("HarmonyLib.Public.Patching.HarmonyManipulator",true);
            state.Add(hm,"EmitCallParameter",2639,2);
            state.Add(hm,"WriteImpl",890,1);
            state.Add(typeof(MMReflectionImporter),"_ImportReference",588,1);
            state.Add(typeof(MMReflectionImporter),"ImportReference",60,-1);
            Active=state;
            try
            {
                foreach(var method in state.sites.Keys)
                    h.Patch(method,transpiler:new HarmonyMethod(typeof(ImportInputs),nameof(Rewrite)));
                return state;
            }
            catch(Exception){state.Stop();throw;}
        }
        internal void Check()
        {
            if(Active!=this)return;
            try
            {
                if(Clear() && sites.Keys.All(k=>{
                    var p=Harmony.GetPatchInfo(k);
                    return p!=null && p.Owners.Count==1 && p.Owners[0]==owner && p.Transpilers.Count==1 &&
                        p.Prefixes.Count+p.Postfixes.Count+p.ILManipulators.Count+p.Finalizers.Count==0;
                }))return;
            }catch(Exception){}
            Stop();
        }
        private static IEnumerable<CodeInstruction> Rewrite(IEnumerable<CodeInstruction> instructions,MethodBase method)
        {
            var s=Active;
            if(s==null || !s.sites.TryGetValue(method,out int count))return instructions;
            var p=Harmony.GetPatchInfo(method);
            if(p!=null && p.Owners.Any(x=>x!=s.owner))return instructions;
            var body=instructions.ToList();
            var call=count<0?GetName:GetParameters;
            var sites=body.FindAll(i=>i.opcode==OpCodes.Callvirt && Equals(i.operand,call));
            if(sites.Count!=Math.Abs(count) || sites.Any(i=>i.labels.Count!=0 || i.blocks.Count!=0))return body;
            foreach(var i in sites)
            {
                i.opcode=OpCodes.Call;
                i.operand=AccessTools.DeclaredMethod(typeof(ImportInputs),count<0?nameof(Identity):nameof(Arguments));
            }
            return body;
        }
    }
}
