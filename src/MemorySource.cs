using System;
using System.IO;
using System.Linq;
using Mono.Cecil;

namespace Oathforge
{
    // The verified helper reads one resource in full and hands the unchanged
    // bytes to Unity. For this shape Unity can open the same file in place.
    internal static class MemorySource
    {
        internal const string Id="M2Valheim.Dragonlands";
        internal const string AssemblyName="Dragonlands";
        internal const string Entry="Dragonlands.Dragon.DragonCreature";
        internal const string Reader="M2Core.Assets.EmbeddedResources";
        internal const string Label="m2dragon";
        internal const string Resource="Dragonlands.Assets."+Label;
        internal static readonly Guid Version=new Guid("783be135-6145-4f06-9ca5-320cc93934df");
        private static MethodDefinition Find(ModuleDefinition mod,string type,string name,int size)
        {
            var m=mod.GetType(type)?.Methods.SingleOrDefault(x=>x.Name==name);
            if(m==null || !m.HasBody || m.Body.CodeSize!=size)return null;
            return m;
        }
        private static bool Call(MethodDefinition m,int offset,string type,string name)
        {
            return m!=null && m.Body.Instructions.Any(i=>i.Offset==offset && i.Operand is MethodReference mr &&
                mr.DeclaringType.FullName==type && mr.Name==name);
        }
        internal static long Locate(FileStream f)
        {
            if(f.CanWrite || !f.CanRead || !f.CanSeek || f.Position!=0 || f.Length!=30640640 ||
               typeof(ModuleDefinition).Module.ModuleVersionId!=new Guid("6034b380-a22b-41a5-96c9-dc29d282c0a9"))return -1;
            using(var mod=ModuleDefinition.ReadModule(f))
            {
                if(mod.Mvid!=Version || mod.Assembly.Name.Name!=AssemblyName || mod.Resources.Count!=8 ||
                   ResourcePolicy.Restricted(AssemblyName,Version) ||
                   mod.Resources.Count(x=>x.Name.EndsWith(Label,StringComparison.OrdinalIgnoreCase))!=1)return -1;
                var awake=Find(mod,"Dragonlands.Plugin","Awake",41);
                var entry=Find(mod,Entry,"Register",283);
                var load=Find(mod,Reader,"LoadBundle",20);
                var read=Find(mod,Reader,"Read",70);
                if(!Call(awake,34,Entry,"Register") || !Call(entry,17,Reader,"LoadBundle") ||
                   !entry.Body.Instructions.Any(i=>i.Offset==12 && (i.Operand as string)==Label) ||
                   !Call(load,2,Reader,"Read") || !Call(load,12,"UnityEngine.AssetBundle","LoadFromMemory") ||
                   !Call(read,7,Reader,"FindName") || !Call(read,20,"System.Reflection.Assembly","GetManifestResourceStream") ||
                   !Call(read,34,"System.IO.Stream","CopyTo") || !Call(read,40,"System.IO.MemoryStream","ToArray") ||
                   Find(mod,Reader,"FindName",49)==null)return -1;
                return SuiteEntry.DirectoryOffset(mod,f,Resource,30069092);
            }
        }
    }
}
