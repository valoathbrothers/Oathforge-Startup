// A self-contained, unlisted plugin. No game references or real plugin required.
using System;
using System.Collections.Generic;
using System.IO;
using BepInEx;

public class Localization { }
[BepInPlugin("example.language.fixture","Fixture","1.0.0")]
public sealed class ExamplePlugin : BaseUnityPlugin { }

namespace LocalizationManager
{
    public static class Localizer
    {
        private static BaseUnityPlugin plugin=>throw new InvalidOperationException("Do not instantiate");
        public static string Translate(string[] files)
        {
            return string.Join("|",Array.ConvertAll(files,File.ReadAllText));
        }
        public static void LoadLocalization(Localization instance,string language)
        {
#if SPLIT
            Console.WriteLine(FindExternalTranslations().Count);
        }
        public static Dictionary<string,string> FindExternalTranslations()
        {
#endif
#if BADORDER
            string mask=plugin.Info.Metadata.Name+".*";
            var names=Directory.GetFiles(Path.GetDirectoryName(Paths.PluginPath),mask,SearchOption.AllDirectories);
#elif BADROOT
            var names=Directory.GetFiles(Paths.PluginPath,plugin.Info.Metadata.Name+".*",SearchOption.AllDirectories);
#elif BADMASK
            var names=Directory.GetFiles(Path.GetDirectoryName(Paths.PluginPath),plugin.Info.Metadata.Name+"_*",SearchOption.AllDirectories);
#else
            var names=Directory.GetFiles(Path.GetDirectoryName(Paths.PluginPath),plugin.Info.Metadata.Name+".*",SearchOption.AllDirectories);
#endif
#if DUPLICATE
            if(names.Length==0)names=Directory.GetFiles(Paths.PluginPath,"*.*",SearchOption.AllDirectories);
#endif
#if SPLIT
            return new Dictionary<string,string>{{"test",Translate(names)}};
#else
            Console.WriteLine(Translate(names));
#endif
        }
    }
}
