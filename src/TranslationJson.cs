using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Text.RegularExpressions;
using BepInEx.Bootstrap;
using BepInEx.Logging;
using HarmonyLib;
using Map = System.Collections.Generic.IDictionary<string,object>;

namespace Oathforge
{
    // Keep Jotunn's language selection, validation, user overrides and registration
    // sequence. Only flat string dictionaries, up to the first menu when the
    // shared metadata scope is available, otherwise just during plugin loading.
    internal sealed class TranslationJson
    {
        internal const string EpicId = "randyknapp.mods.epicloot";
        internal const string Pattern = @"^\s*\/\/.*$";
        private const string Owner = "001.oathforge.config";
        private readonly ManualLogSource log;
        private static readonly MethodInfo Replace = typeof(Regex).GetMethod(nameof(Regex.Replace),
            new[]{typeof(string),typeof(string),typeof(string),typeof(RegexOptions)});
        private static MethodInfo deserialize;
        private static Func<string,Map> ordinary;
        private static bool filterFound, readerFound;
        [ThreadStatic] private static TranslationJson active;
        private MethodInfo loader, add, current, standard;
        private string readerOwner;
        private MethodInfo[] serializer;
        internal bool InScene=>active==this && readerOwner!=Owner && readerOwner!=null;
        private string pending;
        private int plain, parsed, keys, fallback, epicParsed;
        private long ticks;
        private bool tried,libraryTried;
        internal TranslationJson(ManualLogSource log) { this.log=log; }

        internal void TryLibrary(Harmony hook)
        {
            if(libraryTried)return;
            try
            {
                if(hook.Id!=Owner || !Chainloader.PluginInfos.TryGetValue("com.jotunn.jotunn",out var library) ||
                    library.Instance==null)return;
                libraryTried=true;
                var module=library.Instance.GetType().Module;
                if(module.ModuleVersionId!=new Guid("7c217502-a8f7-41ac-a39d-27d84de131ac"))return;
                add=AccessTools.DeclaredMethod(module.GetType("Jotunn.Entities.CustomLocalization",true),
                    "AddJsonFile",new[]{typeof(string),typeof(string)});
                Type json=module.GetType("SimpleJson.SimpleJson",true);
                current=json.GetProperty("CurrentJsonSerializerStrategy").GetGetMethod();
                standard=json.GetProperty("PocoJsonSerializerStrategy").GetGetMethod();
                var definition=json.GetMethods().Single(m=>m.IsGenericMethodDefinition && m.Name=="DeserializeObject" &&
                    m.GetParameters().Length==1 && m.GetParameters()[0].ParameterType==typeof(string));
                deserialize=definition.MakeGenericMethod(typeof(Map));
                serializer=json.GetMethods(BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Static);
                if(add==null || add.IsStatic || add.ReturnType!=typeof(void) || current==null || standard==null ||
                    Patched(add) || Patched(deserialize) || serializer.Any(Patched))return;
                ordinary=(Func<string,Map>)Delegate.CreateDelegate(typeof(Func<string,Map>),deserialize);
                readerFound=filterFound=false;
                var reader=StartupMetadata.Active?.Reader(this)??hook;
                readerOwner=reader.Id;
                reader.Patch(add,transpiler:new HarmonyMethod(typeof(TranslationJson),nameof(RewriteReader)));
                if(readerFound)active=this;
            }
            catch(Exception ex){libraryTried=true;log.LogDebug("Using original Jotunn JSON. "+ex.GetBaseException().Message);}
        }

        internal void TryInstall(Harmony hook)
        {
            if(tried || active!=this || hook.Id!=Owner || !readerFound)return;
            tried=true;
            try
            {
                if(!Chainloader.PluginInfos.TryGetValue(EpicId,out var plugin))return;
                var assembly=AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(x=>!x.IsDynamic &&
                    x.GetName().Name=="EpicLoot" && string.Equals(x.Location,plugin.Location,StringComparison.OrdinalIgnoreCase));
                if(assembly==null)return;
                var epic=assembly.ManifestModule.ModuleVersionId;
                if(epic!=new Guid("56d9b7ee-ff22-4e70-83e5-f84c96a431ba") &&
                   epic!=new Guid("b26549c0-7263-4a94-8f6f-46f42be22440"))return;
                loader=AccessTools.DeclaredMethod(assembly.GetType("EpicLoot.EpicLoot",true),"AddLocalizations",Type.EmptyTypes);
                if(loader==null || loader.IsStatic || loader.ReturnType!=typeof(void) || Replace==null ||
                    Patched(loader) || Patched(Replace) || !Own(add,readerOwner))return;
                hook.Patch(loader,transpiler:new HarmonyMethod(typeof(TranslationJson),nameof(RewriteFilter)));
            }
            catch(Exception ex){log.LogDebug("Using normal localization JSON. "+ex.GetBaseException().Message);}
        }

        private static bool Patched(MethodInfo method)=>Harmony.GetPatchInfo(method)?.Owners.Count>0;
        private static bool Own(MethodInfo method,string id=Owner)
        {
            var info=Harmony.GetPatchInfo(method);
            return info!=null && info.Owners.Count==1 && info.Transpilers.Count==1 &&
                info.Transpilers[0].owner==id && info.Prefixes.Count+info.Postfixes.Count+
                info.Finalizers.Count+info.ILManipulators.Count==0;
        }

        private static IEnumerable<CodeInstruction> RewriteFilter(IEnumerable<CodeInstruction> code)
        {
            var list=code.ToList();
            int index=list.FindIndex(x=>x.opcode==OpCodes.Call && Equals(x.operand,Replace));
            filterFound=index>=3 && list.Count(x=>Equals(x.operand,Replace))==1 &&
                list[index-3].opcode==OpCodes.Ldstr && Equals(list[index-3].operand,Pattern) &&
                list[index-2].opcode==OpCodes.Ldstr && Equals(list[index-2].operand,"") &&
                list[index-1].opcode==OpCodes.Ldc_I4_2 && list[index].labels.Count==0 && list[index].blocks.Count==0;
            if(filterFound)list[index].operand=AccessTools.Method(typeof(TranslationJson),nameof(Filter));
            return list;
        }

        private static IEnumerable<CodeInstruction> RewriteReader(IEnumerable<CodeInstruction> code)
        {
            var list=code.ToList();
            int index=list.FindIndex(x=>x.opcode==OpCodes.Call && Equals(x.operand,deserialize));
            readerFound=index>0 && list.Count(x=>Equals(x.operand,deserialize))==1 &&
                list[index-1].opcode==OpCodes.Ldarg_2 && list[index].labels.Count==0 && list[index].blocks.Count==0;
            if(readerFound)list[index].operand=AccessTools.Method(typeof(TranslationJson),nameof(Parse));
            return list;
        }

        internal static bool Plain(string text,string pattern,string replacement,RegexOptions options)
        {
            return text!=null && pattern==Pattern && replacement=="" && options==RegexOptions.Multiline &&
                text.IndexOf("//",StringComparison.Ordinal)<0;
        }

        private static string Filter(string text,string pattern,string replacement,RegexOptions options)
        {
            var run=active;
            if(run!=null)
            {
                run.pending=null;
                try
                {
                    if(Plain(text,pattern,replacement,options) && Own(run.loader) && Own(run.add,run.readerOwner) && !Patched(Replace))
                    {
                        run.pending=text;
                        ++run.plain;
                        return text;
                    }
                }
                catch(Exception){active=null;}
            }
            return Regex.Replace(text,pattern,replacement,options);
        }

        private static Map Parse(string source)
        {
            var run=active;
            if(run==null || source==null)return ordinary(source);
            bool fromEpic=ReferenceEquals(source,run.pending);
            run.pending=null;
            long start=Stopwatch.GetTimestamp();
            try
            {
                if(readerFound && Own(run.add,run.readerOwner) && !Patched(deserialize) && !run.serializer.Any(Patched) &&
                    ReferenceEquals(run.current.Invoke(null,null),run.standard.Invoke(null,null)))
                {
                    var map=TranslationMap.Read(source);
                    if(map!=null)
                    {
                        run.keys+=map.Count;
                        ++run.parsed;
                        if(fromEpic)++run.epicParsed;
                        return map;
                    }
                }
            }
            catch(Exception){active=null;}
            finally{run.ticks+=Stopwatch.GetTimestamp()-start;}
            ++run.fallback;
            return ordinary(source);
        }

        internal void EndPlugin(){pending=null;}
        internal void Release()
        {
            if(active==this)active=null;
            pending=null;
            if(libraryTried)log.LogInfo("Localization JSON plain="+plain+" parsed="+parsed+" keys="+keys+
                " fallback="+fallback+" epicParsed="+epicParsed+" readMs="+(ticks*1000/Stopwatch.Frequency));
            libraryTried=false;
            tried=false;
        }
    }
}
