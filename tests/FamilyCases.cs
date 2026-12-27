// Desktop fixture. Only compile alongside the replacement ResourcePolicy.cs.
// All candidate names and paths are synthetic. No mod, game or file loading.
using System;
using System.IO;
using Oathforge;

namespace BepInEx
{
    internal static class Paths { internal static string PluginPath {get;set;} }
}

internal static class FamilyCases
{
    private const string Root=@"C:\Fixtures\RtDUser\Dreanegade-Backup\Magic.Supremacy\BepInEx\plugins";
    private static readonly Guid NewModule=new Guid("80136be0-bc84-44af-b1f9-0618a293f0d8");
    private static int passed;
    private static void Check(bool result,string name)
    {
        if(!result)throw new InvalidOperationException(name);
        ++passed;
    }
    private static void Package(string relative,bool restricted)
    {
        var path=Root+@"\"+relative;
        Check(ResourcePolicy.RestrictedPackage(path,Root)==restricted,relative);
        Check(ResourcePolicy.RestrictedPackage(path.Replace('\\','/'),Root.ToLowerInvariant()+@"\")==restricted,
            "mixed separators and root casing "+relative);
    }
    private static void Cases()
    {
        foreach(var id in new[]{"79ef876c-1c29-45a4-9299-2b4cf413a1a5","879ee7bf-9935-42cb-b737-0ed4e8a5c259",
            "f2211700-14bd-4a60-a35e-1dca55a2b3d0"})
            Check(ResourcePolicy.Restricted("DifferentName",new Guid(id)),id);
        Check(ResourcePolicy.Restricted("OrdinaryPlugin",Guid.Empty),"missing MVID");
        Check(ResourcePolicy.Restricted(null,NewModule),"missing assembly name");
        Check(ResourcePolicy.Restricted("  --._  ",NewModule),"empty normalized identity");
        foreach(var name in new[]{"Dreanegade","Dre.an_egade.Tools","RTD","r.t-d.Rebuilt","SoloRedis",
            "Vendor-Solo_Redis.Extensions","ArtisanMastery.Core","artIsan Mastery2","HunterLegacy2",
            "Vendor.Hunter_Legacy.Shared","Magic.Supremacy","Magic-Supremacy-Update","Company-Magic_Supremacy"})
        {
            Check(ResourcePolicy.Restricted(name,NewModule),"new module "+name);
            Package(name+".dll",true);
            Package(name+@"\Neutral.dll",true);
            Package(@"OrdinaryVendor\Nested\"+name+@"\Another\Neutral.dll",true);
        }
        foreach(var name in new[]{"Utility","ValheimArmory","MagicPlugin","HunterSkills","ArtisanTools",
            "CartData","SmartDocuments","SomeoneElse.Legacy","Company-More_World_Locations_AIO"})
        {
            Check(!ResourcePolicy.Restricted(name,NewModule),"allowed assembly "+name);
            Package(name+".DLL",false);
            Package(name+@"\lib\Shared.Helper.dll",false);
        }
        Package(@"Creator-Tools\New.Magic.Plugin.dll",false);
        Package(@"Creator-Tools\lib\Artisan_Mastery_Helper.dll",true);
        foreach(var bad in new[]{@"..\External.dll",@".\Local.dll",@"Ordinary\\Local.dll",@"Company.\Local.dll",
            @"Company \Local.dll",@".dll",@"Company\NoExtension",@"Other.dll:ADS.dll",@"Company\*.dll"})
            Package(bad,true);
        Check(ResourcePolicy.RestrictedPackage(Root+@"-old\Local.dll",Root),"sibling root");
        Check(ResourcePolicy.RestrictedPackage(@"D:\Plugins\Local.dll",Root),"another drive");
        Check(ResourcePolicy.RestrictedPackage(@"Plugins\Local.dll","Plugins"),"relative path");
        Check(ResourcePolicy.RestrictedPackage("",Root),"missing in-memory location");
        Check(ResourcePolicy.RestrictedPackage(Root+@"\Local.dll",null),"missing root");
        Check(ResourcePolicy.RestrictedPackage(null,Root),"no path");
        Check(ResourcePolicy.Restricted(null),"no module");

        // Already-loaded desktop runtime metadata only. No assembly is loaded here.
        var core=typeof(object).Module;
        BepInEx.Paths.PluginPath=Path.GetDirectoryName(core.Assembly.Location);
        Check(!ResourcePolicy.Restricted(core),"ordinary module in its declared root");
        BepInEx.Paths.PluginPath=Root;
        Check(ResourcePolicy.Restricted(core),"module outside declared plugin root");
        BepInEx.Paths.PluginPath=null;
        Check(ResourcePolicy.Restricted(core),"module with no declared root");
    }
    public static int Main()
    {
        try{Cases();Console.WriteLine("Resource policy checks passed "+passed);return 0;}
        catch(Exception e){Console.Error.WriteLine(e);return 1;}
    }
}
