using System;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;

namespace Oathforge
{
    // These identities qualify configuration only. They do not opt in any
    // asset, shader, prefab, scene or stream optimization.
    internal sealed class RaftFamily
    {
        internal const string Key="zolantris.ValheimRAFT";
        internal const string V5="a97e7d60-1119-4204-b2c4-4f74185d14a8";
        internal const string V6="ee6dc9d2-94f1-44de-aa25-158972b51f2f";
        internal static readonly RaftFamily Previous=new RaftFamily("5.1.4",V5,
            "994c85b1-031c-4e68-b1f2-4b4a18faa9b5","9c616410-1a39-4865-a683-7a2e3743a904",
            "6BB333F6EE37914F845D56C4C2071EA4730282F34D1BED8DDD567887F5392BE0",
            "288ABEF2013A11901F2C495C53FD2D64E749B7EF8DCCA260E4BB72820FA84DFF",
            "166E28A7EB13C8B7FEAC13F3A4FD4C3D6F1C00BF73EC404B622097F83117D74B",
            "D6097FA85030DDB7B3EF41565852853CDC57CABC3706D24EF87B80ED221D0308",
            "A876CEE10B85AD2787EC9981E19507BC7E2F8B596DA8C4BF411D1B8090BD43C5",237,372,386);
        internal static readonly RaftFamily Current=new RaftFamily("6.0.4",V6,
            "c3533e4c-90e3-4869-97f5-d9d3560c7f9c","adb0aa57-1b8d-4b48-8130-e64bd5960400",
            "3EF80C201F6CEACA806F5C33C824ABA6164F747843B539CB15CDBE22088C8D4A",
            "A182A9865F43860255C2E4B5ED2AD1C279842B046888FD9EEDB5C11D033B049A",
            "B50A0F8C77394C9AA60FF73FDE215630E579E784ACD2DDF2D7F1C183AF07965E",
            "ED0015674E6607AC6B43F6AEA4AAF69983D86A3B505BA80ABC61327EBA92F167",
            "8D69D63ED6E54E16A052F25C6226A7E12B89B2C330244AA34A65E34316665B83",259,2102,2118);

        internal readonly string Release;
        internal readonly Guid Vehicles, Shared;
        private readonly Guid host;
        private readonly string awake, setup, late, lookup, writes;
        private readonly int selector, final, outer;
        private RaftFamily(string release,string vehicles,string plugin,string shared,string awake,string setup,
            string late,string lookup,string writes,int selector,int final,int outer)
        {
            Release=release; Vehicles=new Guid(vehicles); host=new Guid(plugin); Shared=new Guid(shared);
            this.awake=awake; this.setup=setup; this.late=late; this.lookup=lookup; this.writes=writes;
            this.selector=selector; this.final=final; this.outer=outer;
        }
        internal static RaftFamily For(Guid id) => id==Current.Vehicles ? Current :
            id==Previous.Vehicles ? Previous : null;

        // Hash the loaded code, not megabytes of assets on disk. Exact MVIDs
        // select the reviewed metadata tables. Check the individual functions
        // too, so a rewritten method retaining its module ID can still decline.
        private static bool Bodies(Module module,Guid id,string name,string expected,
            Func<MethodBase,bool> free,params int[] rows)
        {
            if(module==null || module.Assembly.IsDynamic || module.ModuleVersionId!=id ||
                module.Assembly.GetName().Name!=name)return false;
            using(var data=new MemoryStream())
            using(var writer=new BinaryWriter(data))
            using(var hash=SHA256.Create())
            {
                foreach(int row in rows)
                {
                    var method=module.ResolveMethod(0x06000000|row);
                    if(method==null || method.Module!=module || (free!=null && !free(method)))return false;
                    var code=method.GetMethodBody()?.GetILAsByteArray();
                    if(code==null || code.Length==0 || code.Length>8192)return false;
                    writer.Write(row); writer.Write(code.Length); writer.Write(code);
                }
                writer.Flush();
                return BitConverter.ToString(hash.ComputeHash(data.ToArray())).Replace("-","")==expected;
            }
        }

        internal bool Host(Module module,string release) => release==Release &&
            Bodies(module,host,"ValheimRAFT",awake,null,61);
        internal bool Setup(Module module,Func<MethodBase,bool> free) =>
            Bodies(module,Vehicles,"ValheimVehicles",setup,free,78);
        internal bool Lookups(Module shared,Func<MethodBase,bool> free) =>
            Bodies(shared,Shared,"Zolantris.Shared",lookup,free,60,65,215,selector);
        internal bool Writes(Module shared,Func<MethodBase,bool> free) =>
            Bodies(shared,Shared,"Zolantris.Shared",writes,free,44,48,52,53,54,55,56,57,58,59);
        // All groups actually called by setup, plus the direct hull recipe binder.
        // A change here must not disable an independently verified type lookup.
        internal bool Groups(Module module,Func<MethodBase,bool> free) => this==Current ?
            Bodies(module,Vehicles,"ValheimVehicles","3534AF6EC0BC461DF58FCAD4AAD6E5595C770496D9CAA0AC71F85CFB50AF5017",
                free,5992,6001,6004,6046,6051,6053,6056,6062,6064,6070,6074,6091,
                6099,6114,6189,6202,6203,6264,6270,6364,6368,6374,6402,6461) &&
            Bodies(module,Vehicles,"ValheimVehicles","11BD1A0EB648E666DA7B118EAF293917622E39FEB53DD223D0AEC05254228197",
                free,6057) :
            Bodies(module,Vehicles,"ValheimVehicles","8CC5FA375A82F1F137D590B1F338456CA9E509FC35528F7F25FCC4DF026DEFB5",
                free,3231,3240,3243,3247,3249,3254,3260,3264,3281,3289,3302,3335,3341,3342,3402,3497,3501,3507,3535,3562);

        // A different plugin can call the very same shared BindUnique during a
        // RAFT callback. Require a reviewed immediate owner. These rows exclude
        // empty groups, the separate hammer binder, and the eight-argument API.
        private static readonly int[] LegacyOwners={3231,3240,3243,3249,3254,3260,3264,3281,3289,3302,3335,3402,3497,3501,3535,3562};
        private static readonly int[] CurrentOwners={5992,6001,6004,6046,6053,6056,6057,6062,6064,6070,6074,6091,
            6099,6114,6189,6264,6270,6364,6368,6402,6461};
        internal bool SharedCaller(MethodBase method,MethodBase parent)
        {
            if(parent==null || parent.Module.ModuleVersionId!=Vehicles || method.Module.ModuleVersionId!=Shared ||
               method.MetadataToken<0x06000034 || method.MetadataToken>0x06000038 ||
               !method.IsStatic || method.Name!="BindUnique" ||
               method.DeclaringType?.FullName!="Zolantris.Shared.BepInExConfigUtils")return false;
            int row=parent.MetadataToken-0x06000000;
            return Array.BinarySearch(this==Current ? CurrentOwners : LegacyOwners,row)>=0 &&
                parent.Name==(row==6057 ? "BindPanelInputSetting" : "OnBindConfig");
        }
        internal bool RecipeCaller(MethodBase method)
        {
            int first=0x06000000+(this==Current?6202:3341);
            return method.Module.ModuleVersionId==Vehicles &&
                method.DeclaringType?.FullName=="ValheimVehicles.BepInExConfig.PrefabRecipeConfig" &&
                ((method.MetadataToken==first && method.Name=="AddHullRecipeModifierConfig") ||
                 (method.MetadataToken==first+1 && method.Name=="OnBindConfig"));
        }
        internal bool Registration(Module module) =>
            Bodies(module,Vehicles,"ValheimVehicles",late,null,final,outer);
        internal bool RegistrationUnmodified(Module module,Func<MethodBase,bool> free) =>
            free!=null && Bodies(module,Vehicles,"ValheimVehicles",late,free,final,outer) &&
            (this==Current ?
             Bodies(module,Vehicles,"ValheimVehicles","EB261DB31749260A67D1164B6BA0CFD969AC7A9AA0E4309FBCEE1597BE583FD8",free,2088) :
             Bodies(module,Vehicles,"ValheimVehicles","9A47E2A11CDD21C6D1182CE500627B156173245926771DECB4373831EBA27311",free,358));
    }
}
