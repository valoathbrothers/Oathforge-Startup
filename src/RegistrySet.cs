using System;
using System.IO;
using System.Linq;
using Mono.Cecil;

namespace Oathforge
{
    // These managers explicitly reuse an already open Unity bundle by name.
    // Require the lookup, its predicate, the original fallback and cache write.
    internal sealed class RegistrySet
    {
        internal const string Item="ItemManager.PrefabManager";
        internal const string Piece="PieceManager.PiecePrefabManager";
        internal static readonly RegistrySet Magic=new RegistrySet(
            new[]{"advize.PlantEasily","advize.PlantEverything","aedenthorn.CraftFromContainers","blacks7ar.MagicPlugin"},
            new[]{"2.3.1","1.21.4","4.1.0","2.2.2"},
            "MagicPlugin","54162f35-ce8b-4fc7-9051-df9e944991b0",26761216,
            new[]{"magicbundle"},new[]{26199490});
        internal static readonly RegistrySet Equipment=new RegistrySet(
            new[]{"southsil.SouthsilArmor","Therzie.Armory"},new[]{"3.2.3","1.5.0"},
            "Armory","f1036390-0b10-4fbc-af15-901a45814f13",46139904,
            new[]{"armory","armorystation"},new[]{26865129,18659209});
        internal const string Armory152="7c2d9e41-3a6b-4f15-8d27-1e9b0c4a5f62";
        internal static readonly RegistrySet Equipment152=new RegistrySet(
            Equipment.Ids,new[]{"3.2.3","1.5.2"},"Armory",Armory152,46147584,Equipment.Labels,Equipment.sizes);
        internal readonly Guid Module;
        internal readonly string Name;
        internal readonly string[] Ids,Versions,Labels;
        private readonly int[] sizes;
        private readonly int bytes;
        internal string Id=>Ids[Ids.Length-1];
        private RegistrySet(string[] ids,string[] versions,string name,string guid,int size,string[] labels,int[] lengths)
        {
            Ids=ids;Versions=versions;Name=name;Module=new Guid(guid);bytes=size;Labels=labels;sizes=lengths;
        }
        private static bool Call(MethodDefinition method,int offset,string name)
        {
            return method.Body.Instructions.Any(i=>i.Offset==offset && i.Operand is MethodReference mr && mr.Name==name);
        }
        private static bool Key(MethodDefinition method,int offset,string label)
        {
            return method.Body.Instructions.Any(i=>i.Offset==offset && (i.Operand as string)==label);
        }
        private bool Manager(ModuleDefinition mod,string name)
        {
            var type=mod.GetType(name);
            var f=type?.Methods.SingleOrDefault(x=>x.Name=="RegisterAssetBundle");
            if(f==null || !f.HasBody || f.Body.CodeSize!=(this==Magic?177:194) || !f.IsStatic ||
               f.Parameters.Count!=2 || f.ReturnType.FullName!="UnityEngine.AssetBundle" ||
               !type.Fields.Any(x=>x.Name=="bundleCache" && x.IsStatic))return false;
            int pos=this==Magic?65:74;
            var predicate=type.NestedTypes.SelectMany(x=>x.Methods).SingleOrDefault(x=>x.Name=="<RegisterAssetBundle>b__0");
            return predicate!=null && predicate.HasBody && predicate.Body.CodeSize==18 && Call(predicate,1,"get_name") &&
                Call(predicate,12,"op_Equality") && Call(f,pos,"FindObjectsOfTypeAll") && Call(f,pos+17,"FirstOrDefault") &&
                Call(f,pos+89,"GetManifestResourceStream") && Call(f,pos+94,"LoadFromStream") && Call(f,pos+102,"set_Item");
        }
        private bool Shape(ModuleDefinition mod)
        {
            if(!Manager(mod,Item))return false;
            if(this==Magic)
            {
                var entry=mod.GetType("MagicPlugin.Plugin")?.Methods.SingleOrDefault(x=>x.Name=="Awake");
                var init=mod.GetType("MagicPlugin.Functions.PrefabsSetup")?.Methods.SingleOrDefault(x=>x.Name=="Init");
                return entry!=null && entry.HasBody && entry.Body.CodeSize==744 && init!=null && init.HasBody &&
                    init.Body.CodeSize==311 && entry.Body.Instructions.Any(i=>i.Offset==693 && i.Operand==init) &&
                    Key(init,0,Labels[0]) && Key(init,5,"assets") && Call(init,10,"RegisterAssetBundle");
            }
            if(!Manager(mod,Piece))return false;
            var awake=mod.GetType("Armory.ArmoryPlugin")?.Methods.SingleOrDefault(x=>x.Name=="Awake");
            var piece=mod.GetType("PieceManager.BuildPiece")?.Methods.SingleOrDefault(x=>x.IsConstructor && x.Parameters.Count==3);
            return awake!=null && awake.HasBody && awake.Body.CodeSize==25228 && piece!=null && piece.HasBody &&
                Key(awake,85,Labels[1]) && awake.Body.Instructions.Any(i=>i.Offset==100 && i.Operand==piece) &&
                Call(piece,3,"RegisterAssetBundle") && Key(awake,234,Labels[0]) &&
                Key(awake,239,"assets") && Call(awake,244,"RegisterAssetBundle");
        }
        internal long[] Locate(FileStream f)
        {
            if(f.CanWrite || !f.CanRead || !f.CanSeek || f.Position!=0 || f.Length!=bytes ||
               typeof(ModuleDefinition).Module.ModuleVersionId!=new Guid("6034b380-a22b-41a5-96c9-dc29d282c0a9"))return null;
            using(var mod=ModuleDefinition.ReadModule(f))
            {
                if(mod.Mvid!=Module || mod.Assembly.Name.Name!=Name || mod.Resources.Count>4 ||
                   ResourcePolicy.Restricted(Name,Module) || !Shape(mod))return null;
                var offsets=new long[Labels.Length];
                for(int i=0;i<Labels.Length;i++)
                {
                    offsets[i]=SuiteEntry.DirectoryOffset(mod,f,Name+".assets."+Labels[i],sizes[i]);
                    if(offsets[i]<=0 || offsets[i]+sizes[i]>bytes)return null;
                }
                return offsets;
            }
        }
    }
}
