using System;
using System.Reflection;
using HarmonyLib;

namespace Oathforge
{
    // Plain lists have no graph to resolve. Keep the patch objects themselves
    // and give Harmony a fresh array, just as its sorter does. Never delay
    // patching, skip factories or keep results between calls.
    internal sealed class PatchOrder
    {
        [ThreadStatic] private static PatchOrder current;
        private readonly MethodInfo target;
        private readonly MethodBase[] guards;
        private readonly string owner;
        private int empty, single, ordered, other;
        private PatchOrder(MethodInfo target,MethodBase[] guards,string owner)
        {
            this.target=target;
            this.guards=guards;
            this.owner=owner;
        }
        private static bool Free(MethodBase m)=>m!=null && !(Harmony.GetPatchInfo(m)?.Owners.Count>0);
        internal static PatchOrder Install(Harmony h)
        {
            if(current!=null || typeof(Patch).Module.ModuleVersionId!=new Guid("474744d6-5d8e-460f-a08c-d5fd82b5d65f"))
                return null;
            var asm=typeof(Patch).Assembly;
            var method=AccessTools.DeclaredMethod(asm.GetType("HarmonyLib.PatchFunctions",true),
                "GetSortedPatchMethodsAsPatches",new[]{typeof(MethodBase),typeof(Patch[]),typeof(bool)});
            if(!Free(method) || method.ReturnType!=typeof(Patch[]) || !method.IsStatic)return null;
            var sorter=asm.GetType("HarmonyLib.PatchSorter",true);
            var guards=new MethodBase[]{
                AccessTools.DeclaredConstructor(sorter,new[]{typeof(Patch[]),typeof(bool)}),
                AccessTools.DeclaredMethod(sorter,"SortAsPatches",new[]{typeof(MethodBase)}),
                AccessTools.DeclaredMethod(asm.GetType("HarmonyLib.PatchInfoSerialization",true),"PriorityComparer"),
                AccessTools.DeclaredMethod(asm.GetType("HarmonyLib.PatchSorter+PatchSortingWrapper",true),"CompareTo"),
                typeof(Patch).GetProperty("PatchMethod").GetGetMethod(),
            };
            if(!Array.TrueForAll(guards,Free))return null;
            var state=new PatchOrder(method,guards,h.Id);
            h.Patch(method,prefix:new HarmonyMethod(typeof(PatchOrder),nameof(Before)));
            current=state;
            state.Check();
            return state;
        }
        internal void Check()
        {
            if(current!=this)return;
            try
            {
                var p=Harmony.GetPatchInfo(target);
                if(p!=null && p.Owners.Count==1 && p.Owners[0]==owner && p.Prefixes.Count==1 &&
                    p.Prefixes[0].PatchMethod.DeclaringType==typeof(PatchOrder) &&
                    p.Postfixes.Count+p.Transpilers.Count+p.Finalizers.Count+p.ILManipulators.Count==0 &&
                    Array.TrueForAll(guards,Free))return;
            }catch(Exception){}
            Stop();
        }
        internal void Stop(){if(current==this)current=null;}
        internal string Summary=>" orderEmpty="+empty+" orderOne="+single+" orderMany="+ordered+" orderOriginal="+other;
        private static bool Before(Patch[] __1,bool __2,ref Patch[] __result)
        {
            var c=current;
            if(c==null)return true;
            if(!__2 && TryOrder(__1,out var result))
            {
                if(result.Length==0)++c.empty;
                else if(result.Length==1)++c.single;
                else ++c.ordered;
                __result=result;
                return false;
            }
            ++c.other;
            return true;
        }
        internal static bool TryOrder(Patch[] source,out Patch[] destination)
        {
            destination=null;
            if(source==null || source.Length>64)return false;
            if(source.Length==0){destination=Array.Empty<Patch>();return true;}
            for(int n=0;n<source.Length;n++)
            {
                var p=source[n];
                if(p==null || p.GetType()!=typeof(Patch) || p.before==null || p.before.Length!=0 ||
                    p.after==null || p.after.Length!=0 || p.debug || p.PatchMethod==null)return false;
            }
            var list=new Patch[source.Length];
            for(int n=0;n<source.Length;n++)
            {
                var p=source[n];
                int at=n;
                while(at>0)
                {
                    var prev=list[at-1];
                    if(prev.priority>p.priority)break;
                    if(prev.priority==p.priority)
                    {
                        if(prev.index==p.index)return false;
                        if(prev.index<p.index)break;
                    }
                    list[at--]=prev;
                }
                list[at]=p;
            }
            destination=list;
            return true;
        }
    }
}
