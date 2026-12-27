using System;
using System.IO;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx;
using HarmonyLib;
using Oathforge;

// No plugin, game object or real localization data is created.
internal class Localization { }
namespace LocalizationManager
{
    internal static class Localizer
    {
        internal static BaseUnityPlugin plugin {get {throw new InvalidOperationException();}}
        internal static void LoadLocalization(Localization instance,string language) { }
        internal static void LoadLocalization(string bad,string language) { }
        internal static Dictionary<string,string> FindExternalTranslations() {return null;}
        internal static Dictionary<string,string> FindExternalTranslations<T>() {return null;}
    }
}
internal static class TranslationCallTests
{
    static int count;
    static void Check(bool ok,string reason)
    {
        count++;
        if(!ok)throw new InvalidOperationException(reason);
    }
    static string PluginPath=>null;
    static string GetDirectoryName(string a)=>a;
    static void Test()
    {
        var local=typeof(LocalizationManager.Localizer);
        const BindingFlags opts=BindingFlags.Static|BindingFlags.NonPublic;
        var load=local.GetMethod("LoadLocalization",opts,null,new[]{typeof(Localization),typeof(string)},null);
        var different=local.GetMethod("LoadLocalization",opts,null,new[]{typeof(string),typeof(string)},null);
        var csv=Array.Find(local.GetMethods(opts),m=>m.Name=="FindExternalTranslations" && !m.IsGenericMethod);
        var generic=Array.Find(local.GetMethods(opts),m=>m.Name=="FindExternalTranslations" && m.IsGenericMethod);
        var code=new List<CodeInstruction>{
            new CodeInstruction(OpCodes.Call,typeof(Paths).GetProperty("PluginPath").GetGetMethod()),
            new CodeInstruction(OpCodes.Call,typeof(Path).GetMethod("GetDirectoryName",new[]{typeof(string)})),
            new CodeInstruction(OpCodes.Call,local.GetMethod("get_plugin",opts)),
            new CodeInstruction(OpCodes.Callvirt,typeof(BaseUnityPlugin).GetProperty("Info").GetGetMethod()),
            new CodeInstruction(OpCodes.Callvirt,typeof(PluginInfo).GetProperty("Metadata").GetGetMethod()),
            new CodeInstruction(OpCodes.Callvirt,typeof(BepInPlugin).GetProperty("Name").GetGetMethod()),
            new CodeInstruction(OpCodes.Ldstr,".*"),
            new CodeInstruction(OpCodes.Call,typeof(string).GetMethod("Concat",new[]{typeof(string),typeof(string)})),
            new CodeInstruction(OpCodes.Ldc_I4_1),
            new CodeInstruction(OpCodes.Call,typeof(Directory).GetMethod("GetFiles",new[]{typeof(string),typeof(string),typeof(SearchOption)}))
        };
        foreach(var bytes in new[]{690,692,701,785,795,797,271})Check(TranslationCallsite.RecognizedSize(bytes),"known shape");
        foreach(var bytes in new[]{0,270,272,691,693,700,794,800,int.MaxValue})
            Check(!TranslationCallsite.RecognizedSize(bytes),"unexpected layout");
        foreach(var owner in new[]{load,csv})
        {
            Check(TranslationCallsite.Exact(code,9,owner),"reviewed owner");
            Check(!TranslationCallsite.Exact(null,9,owner),"null body");
            Check(!TranslationCallsite.Exact(code,10,owner) && !TranslationCallsite.Exact(code,8,owner),"invalid index");
            for(int i=0;i<code.Count;i++)
            {
                var previous=code[i];
                code[i]=null;
                Check(!TranslationCallsite.Exact(code,9,owner),"missing instruction");
                code[i]=new CodeInstruction(OpCodes.Nop,previous.operand);
                Check(!TranslationCallsite.Exact(code,9,owner),"changed opcode");
                if(i!=8)
                {
                    code[i]=new CodeInstruction(previous.opcode,i==6?(object)"*.yaml":typeof(TranslationCallTests).GetMethod(i==0?"get_PluginPath":"GetDirectoryName",opts));
                    Check(!TranslationCallsite.Exact(code,9,owner),"changed API or pattern");
                }
                code[i]=previous;
                if(i==0)continue;
                previous.labels.Add(default(Label));
                Check(!TranslationCallsite.Exact(code,9,owner),"branch into sequence");
                previous.labels.Clear();
                previous.blocks.Add(new ExceptionBlock(ExceptionBlockType.BeginExceptionBlock));
                Check(!TranslationCallsite.Exact(code,9,owner),"exception region change");
                previous.blocks.Clear();
            }
            Check(TranslationCallsite.Exact(code,9,owner),"restored");
        }
        Check(!TranslationCallsite.Exact(code,9,different),"changed helper arguments");
        Check(!TranslationCallsite.Exact(code,9,generic),"open generic helper");
        Check(!TranslationCallsite.Exact(code,9,generic.MakeGenericMethod(typeof(int))),"closed generic helper");
        Check(!TranslationCallsite.Exact(code,9,null),"null owner");
        Check(!TranslationCallsite.Exact(code,9,typeof(TranslationCallTests).GetMethod("GetDirectoryName",opts)),"unrecognized owner");
        Console.WriteLine("Localization helper compatibility checks passed "+count);
    }
    static void Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve+=(sender,e)=>{
            string name=new AssemblyName(e.Name).Name+".dll";
            foreach(var dir in args){var f=Path.Combine(dir,name);if(File.Exists(f))return Assembly.LoadFrom(f);}
            return null;
        };
        Test();
    }
}
