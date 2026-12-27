using System;
using System.IO;
using System.Reflection;

namespace Oathforge
{
    // A filename by itself never opts a mod into delayed saves.
    internal sealed class BindingTarget
    {
        internal readonly string FileName, Loading;
        internal bool NeedsParent => FileName=="shudnal.TradersExtended.cfg" || FileName==RaftFamily.Key+".cfg";
        private readonly Guid module;
        internal readonly FirstPieces Fresh;
        internal BindingTarget(BindingTarget original,FirstPieces fresh)
        {
            if(original.Loading!=FirstPieces.Load || fresh==null)throw new ArgumentException();
            FileName=original.FileName; Loading=original.Loading; module=original.module; Fresh=fresh;
        }
        private BindingTarget(string id, string titleAndVersion, string mvid)
        {
            FileName = id + ".cfg";
            Loading = "Loading [" + titleAndVersion + "] (" + id + ")";
            module = new Guid(mvid);
        }

        internal static readonly BindingTarget[] Known =
        {
            new BindingTarget("Raelaziel.OdinArchitect","OdinArchitect 1.9.6","49f3e069-ed67-45b9-8071-b75eecd57515"),
            new BindingTarget("Therzie.Library","TherzieLibrary 1.0.0","2e26dc12-7e3f-4821-b786-3841bab06706"),
            new BindingTarget("Therzie.Warfare","Warfare 2.0.0","b3e58d0e-1f6e-412c-b864-f5da61480617"),
            new BindingTarget("Therzie.Monstrum","Monstrum 1.7.0","04fb4363-eb91-4681-8989-4922509c3288"),
            new BindingTarget("Therzie.Library","TherzieLibrary 1.0.2",TherzieBindings.Library),
            new BindingTarget("Therzie.Warfare","Warfare 2.0.1",TherzieBindings.Warfare),
            new BindingTarget("Therzie.Monstrum","Monstrum 1.7.1",TherzieBindings.Monstrum),
            new BindingTarget("soloredis.rtdlegends", "RtDLegends 1.4.5", "6bd5c2b0-5f32-4c2e-acad-e8e5239cc706"),
            new BindingTarget("soloredis.rtdocean", "RtDOcean 2.3.5", "90271200-2c83-4bf3-981e-ca3bc4d5a224"),
            new BindingTarget("soloredis.rtdbiomes", "RtDBiomes 3.2.8", "18418abe-4d00-4345-8ce5-322d34b9a934"),
            new BindingTarget(BindingScope.Fuel, "AutomaticFuel 1.6.5", "a73d52a8-47b5-4f99-85ed-5b5dfdcee562"),
            new BindingTarget("Therzie.Warfare", "Warfare 1.9.6", "97a3817c-e115-436e-8291-382457c46117"),
            new BindingTarget("Therzie.Armory", "Armory 1.5.0","f1036390-0b10-4fbc-af15-901a45814f13"),
            new BindingTarget("randyknapp.mods.epicloot","Epic Loot 0.16.4","b26549c0-7263-4a94-8f6f-46f42be22440"),
            new BindingTarget("Therzie.Armory", "Armory 1.4.3", "f1036390-0b10-4fbc-af15-901a45814f13"),
            new BindingTarget("blacks7ar.MagicPlugin", "MagicPlugin 2.2.2", "54162f35-ce8b-4fc7-9051-df9e944991b0"),
            new BindingTarget("randyknapp.mods.epicloot", "Epic Loot 0.16.3", "56d9b7ee-ff22-4e70-83e5-f84c96a431ba"),
            new BindingTarget(RaftFamily.Key, "ValheimRAFT 5.1.4", RaftFamily.V5),
            new BindingTarget(RaftFamily.Key, "ValheimRAFT 6.0.4", RaftFamily.V6),
            new BindingTarget("net.mtnewton.itemstacks", "ItemStacks 1.2.0", "fbc45e4a-8e75-45a2-8185-94dd8720b5b5"),
            new BindingTarget("vapok.mods.adventurebackpacks", "Adventure Backpacks 2.4.12", "b564285b-f97a-48ae-9e19-7f1ecc86165d"),
            new BindingTarget("Therzie.Monstrum", "Monstrum 1.6.1", "70e6aab1-5931-4101-b681-3d1a85403a06"),
            new BindingTarget("RustyMods.Seasonality","Seasonality 3.8.7","d36925aa-6665-489d-8477-a7bf469ab3f5"),
            new BindingTarget("ishid4.mods.betterarchery","Better Archery 2.0.5","9597fda4-c7b4-4262-9d1b-abce6260b6af"),
            new BindingTarget("aedenthorn.CraftFromContainers","Craft From Containers 4.1.0","b1b5a5e0-4229-46f5-b083-2bc89618513a"),
            new BindingTarget("mkz.itemdrawers","Item Drawers 0.5.7","c692db2d-b233-4aa4-9af0-85ea1a0f87b1"),
            new BindingTarget("randyknapp.mods.equipmentandquickslots","Equipment and Quick Slots 3.2.3","920a3d29-3863-4b92-bdd0-88a86dfb1ce5"),
            new BindingTarget("shudnal.TradersExtended","Traders Extended 2.0.6","5bbeeaa4-770f-4833-8cf6-e58d173bdb43")
        };

        internal bool Matches(string path, string configRoot, Guid caller)
        {
            return caller == module && string.Equals(path, Path.Combine(configRoot, FileName), StringComparison.OrdinalIgnoreCase);
        }

        internal bool MatchesCaller(string path, string root, MethodBase caller, bool inRaft,MethodBase parent=null)
        {
            if (caller == null) return false;
            if(Fresh!=null)return Matches(path,root,caller.Module.ModuleVersionId) && Fresh.Binder(caller);
            // Do not fall through to the broad direct-module test on mixed installations.
            if (TherzieBindings.Current(module)) return TherzieBindings.Allows(module,path,root,caller);
            if (FileName==RaftFamily.Key+".cfg")
            {
                if(!inRaft || !Matches(path,root,module))return false;
                if(caller.Module.ModuleVersionId==module)return RaftFamily.For(module)?.RecipeCaller(caller)==true;
                return RaftFamily.For(module)?.SharedCaller(caller,parent)==true;
            }
            if(StartupHelpers.Library(this,path,root,caller))return true;
            var id = caller.Module.ModuleVersionId;
            if (Matches(path, root, id)) return true;
            if(NeedsParent && parent!=null &&
               id==new Guid("10e6f0ef-f4f1-46ff-b513-05b9326041e8") &&
               caller.DeclaringType?.FullName=="ConditionalConfigSync.ConditionalConfigSync" &&
               caller.Name=="AddConfigEntry" && !caller.IsStatic &&
               parent.DeclaringType?.FullName=="TradersExtended.TradersExtended" &&
               parent.Name=="config" && !parent.IsStatic && Matches(path,root,parent.Module.ModuleVersionId))
            {
                var helper=caller.GetParameters();
                var owner=parent.GetParameters();
                return helper.Length==7 && owner.Length==5 &&
                    helper[4].ParameterType==typeof(BepInEx.Configuration.ConfigDescription) &&
                    owner[3].ParameterType==helper[4].ParameterType;
            }
            return false;
        }

        internal static bool IsKnown(string filename)
        {
            return Array.Exists(Known, x => string.Equals(filename, x.FileName, StringComparison.OrdinalIgnoreCase));
        }

        internal static BindingTarget ForLoad(string message)
        {
            foreach (var target in Known)
                if (message == target.Loading) return target;
            return null;
        }
        internal static bool KnownOtherVersion(string message)
        {
            if(string.IsNullOrEmpty(message) || !message.StartsWith("Loading [",StringComparison.Ordinal))return false;
            int i=message.LastIndexOf("] (",StringComparison.Ordinal);
            if(i<0 || !message.EndsWith(")",StringComparison.Ordinal))return false;
            var name=message.Substring(i+3,message.Length-i-4)+".cfg";
            return IsKnown(name) && ForLoad(message)==null;
        }
    }
}
