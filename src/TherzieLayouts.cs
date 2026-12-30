using System;
using System.Reflection;
using BepInEx.Bootstrap;

namespace Oathforge
{
    internal sealed partial class LayoutPlan
    {
        // Keep this pass separate from the older next-plugin flush policy.
        // No fresh file, edited header, migration or unreviewed library pair.
        private readonly string Prior;
        private readonly int[] extra;
        internal bool Therzie=>Prior!=null;
        private LayoutPlan(string id,string name,string version,string prior,string module,int[] tokens,string[] proofs)
        {
            Id=id; Name=name; Version=version; Prior=prior; ModuleId=new Guid(module);
            extra=tokens; hashes=proofs;
        }
        internal static readonly LayoutPlan Library=new LayoutPlan("Therzie.Library","TherzieLibrary","1.0.5","1.0.2",
            "c627bec7-24ab-475e-80f0-d1f03a9d6c47",new[]{0x060002a5,0x06000584,0x060002a3,0x060002a4},new[]{
            "7BB68C74DCF7BBBEDD70B0724FAF2FE141E7FD89BD05E257AB4F5AD5C6951A89",
            "894B9567AF6AB83ABB9BA3E9EF58CA7CA43395E1BAF850CA987F6F48634E7AC8",
            "0153F90F85B4B9F45A8FDD312B51214830E7826F1D55A6E0AC94486FDE4D92DF",
            "11CD518B1BA48C167B5BF0EF9AF4A744E22A76D452780F9DAC66E654A12598A3"
        });
        internal static readonly LayoutPlan War=new LayoutPlan("Therzie.Warfare","Warfare","2.0.4","2.0.1",
            "a679d15d-c97d-43a7-9708-ec695eae5b26",new[]{0x06000625,0x060001f8,0x0600063d,0x0600063e,0x06000d79,0x06000d7a,0x060001f2},new[]{
            "A11C9689A5189B786500F52B33DD73B47EEDCD86BCB62FD09D547854CC4CC008",
            "B472791AC83CEC584C6FE86F0B761E0A8410556DFD53175D57443557F8E2826C",
            "844296E96F942E638A0A80C1A8E97944AFDF2C4299A9A6429EA793DABD86B5FB",
            "A916A584111B3A4334ADC38DD2A582802E22D965E39531B4FE82B44F6103B4A8",
            "BFB5E0E8524F3E5C824A98805E7F8F9D5EE59CA84BC44B1A6247C7FD7D000B99",
            "31288724D807435189EF738ED13BFB25734E1BB7FB6C1C2D32006D2351414B3D",
            "F196E522EFF699B14BCD3D61084A6F801E50919C49D11B90F522030D7A196A58"
        });
        internal static readonly LayoutPlan Monsters=new LayoutPlan("Therzie.Monstrum","Monstrum","1.7.4","1.7.1",
            "614526f7-9cda-4c9b-a5ec-324c820cdef5",new[]{0x060000e7,0x060000eb,0x060000ea,0x060000ec},new[]{
            "4C48460317434506DA331CCB2F5C161030D4224292F7B51CA26B2F0C029A3BD5",
            "BAB1F5FFA5BA991556D25B99358027A0338122F9A0D3ADD5FA27AE35D1FC05EE",
            "B1859123CFA15D12631C9983DADF3B89EBF0801EAF4BE2FF41249181F74C420B",
            "EF1B213A43BCC1E9525540E9566418432CB51883878566DD65B0AF6ED30C63A6"
        });
        private static readonly int[] shared={0x06000210,0x06000214,0x060002f1,0x060002f2,0x060002f3,0x060002f4,0x06000215,0x06000216};
        private static readonly string[] bodies={
            "5D0B311B92FE30B3564636220DA3755DA7B44EC566EB4CCC152146CA8F5723A5",
            "2A15DDC2D638E28B1FD3A391FED6B00FB56FC0E2E6A5188929D37BC3CED77C5B",
            "F40A4CA41890AC9F17B3D2E11CCFA9A3D35E4A08CEF3E285D9A372153E970035",
            "4B014F2E97D6E31AB0A5501058FB59D3E1BAA7E20E653A40532DAB1B7136B19A",
            "CB1F34E4B3C96070EC8E2E41BD6356714D49851D22BA8F5BE81576BCDCE4F034",
            "D85C1B198A6D5BE8716DA32C10592895692B59C87DD32E438B021DC0C99EBD0E",
            "0B89897BB8FAC79C4F885B369B2A9ABA609DDFBBCA7CE0E34B1B074C067D8472",
            "DD63D6587834DDFB30BCD8DCD34345AB710DDA752ADA522E7835A0CFBA273A53"
        };
        internal Module LibraryModule(Module source)
        {
            if(!Therzie || this==Library)return source;
            return CurrentLibrary();
        }
        internal static bool LoadedLibrary(Module source) => source!=null && source==CurrentLibrary();
        private static Module CurrentLibrary()
        {
            if(Chainloader.DependencyErrors.Count!=0 || !Chainloader.PluginInfos.TryGetValue(Library.Id,out var info) ||
               info?.Instance==null || info.Metadata==null || !ReferenceEquals(info,info.Instance.Info))return null;
            var type=info.Instance.GetType();
            var m=type.Module;
            if(!Library.Matches(info.Metadata.GUID,info.Metadata.Name,info.Metadata.Version?.ToString(),type.FullName,m.ModuleVersionId) ||
               ResourcePolicy.Restricted(m) || !string.Equals(info.Location,m.Assembly.Location,StringComparison.OrdinalIgnoreCase) ||
               !IndexSafety.IsPlain(info.Location) || !IndexSafety.LocalDirectory(System.IO.Path.GetDirectoryName(info.Location)))return null;
            return m;
        }
        private MethodInfo[] ResolveTherzie(Module module,Module lib,Func<MethodBase,bool> free)
        {
            if(lib==null || lib.ModuleVersionId!=Library.ModuleId || lib.Assembly.IsDynamic ||
               lib!=lib.Assembly.ManifestModule || lib.Assembly.GetName().Name!=Library.Name ||
               (this==Library)!=(lib==module))return null;
            var set=new MethodInfo[extra.Length+shared.Length];
            for(int i=0;i<extra.Length;i++)
            {
                var m=module.ResolveMethod(extra[i]) as MethodInfo;
                if(m==null || m.Module!=module || !free(m) || !Proof(i,m.GetMethodBody()?.GetILAsByteArray()))return null;
                set[i==0?0:i+shared.Length]=m;
            }
            for(int i=0;i<shared.Length;i++)
            {
                var m=lib.ResolveMethod(shared[i]) as MethodInfo;
                if(m==null || m.Module!=lib || !free(m) || !Digest(bodies[i],m.GetMethodBody()?.GetILAsByteArray()))return null;
                set[i+1]=m;
            }
            if(set[0].DeclaringType?.FullName!=Owner || set[0].Name!="Awake" || set[0].IsStatic ||
               set[0].IsGenericMethod || set[0].ReturnType!=typeof(void) || set[0].GetParameters().Length!=0 ||
               set[1].DeclaringType?.FullName!="TherzieLibrary.ConfigLayoutEngine" || set[2].DeclaringType!=set[1].DeclaringType ||
               set[1].Name!="Bind" || set[2].Name!="BindHere" || !set[1].IsStatic || set[2].IsStatic ||
               !set[1].IsGenericMethodDefinition || !set[2].IsGenericMethodDefinition ||
               set[6].Name!="WatchFile" || set[6].DeclaringType?.FullName!="TherzieLibrary.ModConfig")return null;
            // The library binds directly. Warfare and Monstrum use BindHere.
            if(this!=Library){var first=set[1];set[1]=set[2];set[2]=first;}
            if(this==War && (set[14].DeclaringType?.FullName!="Warfare.ConfigLayout" || set[14].Name!="Init" ||
               !set[14].IsStatic || set[13].DeclaringType?.FullName!="Warfare.DualKnifeShadowstab" || set[13].Name!="Hook"))return null;
            if(this==Library && (set[9].DeclaringType?.FullName!="TherzieLibrary.Scythes.ScytheKit" ||
               !set[9].IsStatic || set[9].Name!="Init"))return null;
            if(this==Monsters && (set[9].DeclaringType!=set[0].DeclaringType ||
               set[9].IsStatic || set[9].Name!="SpawnConfig"))return null;
            return set;
        }
    }
}
