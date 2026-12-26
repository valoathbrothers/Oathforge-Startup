using System;
using System.Collections.Generic;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Oathforge
{
    // Only metadata for one reviewed, straight-line set of public ItemManager
    // constructor calls. No resource content accessor or persisted schedule.
    internal sealed class ItemSequence
    {
        internal static readonly Guid Id=new Guid("c5f0e9ab-5438-4fd2-9d7f-ac8e2f189ecf");
        internal const string TypeName="Southsil.Armor.SouthsilArmor";
        internal const int Count=124;
        internal readonly string Name,Folder,Resource;
        private ItemSequence(string name,string folder,string resource)
        {
            Name=name;Folder=folder;Resource=resource;
        }
        internal static ItemSequence[] Read(ModuleDefinition module)
        {
            if(module==null || module.Mvid!=Id || module.Assembly.Name.Name!="SouthsilArmor" ||
               module.Resources.Count!=126)return null;
            var awake=module.GetType(TypeName)?.Methods.SingleOrDefault(x=>x.Name=="Awake");
            if(awake==null || awake.IsStatic || awake.HasParameters || !awake.HasBody ||
               awake.Body.CodeSize!=25637 || awake.Body.HasExceptionHandlers)return null;
            var requested=new List<ItemSequence>(Count);
            var unique=new HashSet<string>(StringComparer.Ordinal);
            var resources=new HashSet<string>(module.Resources.OfType<EmbeddedResource>().Select(x=>x.Name),StringComparer.Ordinal);
            var operations=awake.Body.Instructions;
            for(int i=0;i<operations.Count;++i)
            {
                var op=operations[i];
                if(op.OpCode.FlowControl==FlowControl.Branch || op.OpCode.FlowControl==FlowControl.Cond_Branch ||
                    op.OpCode.FlowControl==FlowControl.Throw || (op.OpCode.FlowControl==FlowControl.Return && i+1<operations.Count))return null;
                if(op.OpCode!=OpCodes.Newobj || !(op.Operand is MethodReference ctor) ||
                    ctor.DeclaringType.FullName!="ItemManager.Item")continue;
                if(i<3 || ctor.Name!=".ctor" || ctor.Parameters.Count!=3 ||
                   ctor.Parameters.Any(x=>x.ParameterType.FullName!="System.String") ||
                   operations[i-3].OpCode!=OpCodes.Ldstr || operations[i-2].OpCode!=OpCodes.Ldstr ||
                   operations[i-1].OpCode!=OpCodes.Ldstr)return null;
                string name=(string)operations[i-3].Operand,folder=(string)operations[i-1].Operand;
                string resource=module.Assembly.Name.Name+"."+folder+"."+name;
                if(string.IsNullOrEmpty(name) || string.IsNullOrEmpty(folder) || !unique.Add(name) ||
                   !resources.Contains(resource) || requested.Count>=Count)return null;
                requested.Add(new ItemSequence(name,folder,resource));
            }
            return requested.Count==Count ? requested.ToArray() : null;
        }
    }
}
