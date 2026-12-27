using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx;
using HarmonyLib;

namespace Oathforge
{
    // Validate the operation, not just a helper name or a byte count. This can
    // recognize a recompiled copy of the shared helper without trusting other
    // methods in that DLL. The request, path and file contents stay live.
    internal static class TranslationCallsite
    {
        private const BindingFlags Local=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Static|BindingFlags.DeclaredOnly;
        internal static bool RecognizedSize(int bytes) =>
            bytes==690 || bytes==692 || bytes==701 || bytes==785 || bytes==795 || bytes==797 || bytes==271;

        internal static bool Exact(List<CodeInstruction> code,int at,MethodInfo owner)
        {
            try
            {
                if(code==null || at<9 || at>=code.Count || owner==null || !owner.IsStatic ||
                    owner.IsGenericMethod || owner.ContainsGenericParameters || owner.ReturnType==null ||
                    owner.DeclaringType==null || owner.DeclaringType.IsGenericType ||
                    owner.DeclaringType.FullName!="LocalizationManager.Localizer")return false;
                if(owner.Name=="LoadLocalization")
                {
                    var args=owner.GetParameters();
                    if(owner.ReturnType!=typeof(void) || args.Length!=2 || args[0].ParameterType.FullName!="Localization" ||
                        args[1].ParameterType!=typeof(string))return false;
                }
                else if(owner.Name!="FindExternalTranslations" || owner.GetParameters().Length!=0 ||
                    owner.ReturnType!=typeof(Dictionary<string,string>))return false;
                var plugin=owner.DeclaringType.GetMethod("get_plugin",Local,null,Type.EmptyTypes,null);
                if(plugin==null || plugin.ReturnType!=typeof(BaseUnityPlugin) || plugin.Module!=owner.Module ||
                    plugin.IsGenericMethod || !plugin.IsSpecialName)return false;
                var pattern=code[at-3];
                var option=code[at-1];
                if(pattern?.opcode!=OpCodes.Ldstr || !Equals(pattern.operand,".*") ||
                    option?.opcode!=OpCodes.Ldc_I4_1)return false;
                for(int i=at-8;i<=at;++i)
                    if(code[i]==null || code[i].labels.Count!=0 || code[i].blocks.Count!=0)return false;
                return Call(code[at-9],OpCodes.Call,typeof(Paths).GetProperty(nameof(Paths.PluginPath))?.GetGetMethod(true)) &&
                    Call(code[at-8],OpCodes.Call,typeof(Path).GetMethod(nameof(Path.GetDirectoryName),new[]{typeof(string)})) &&
                    Call(code[at-7],OpCodes.Call,plugin) &&
                    Call(code[at-6],OpCodes.Callvirt,typeof(BaseUnityPlugin).GetProperty(nameof(BaseUnityPlugin.Info))?.GetGetMethod(true)) &&
                    Call(code[at-5],OpCodes.Callvirt,typeof(PluginInfo).GetProperty(nameof(PluginInfo.Metadata))?.GetGetMethod(true)) &&
                    Call(code[at-4],OpCodes.Callvirt,typeof(BepInPlugin).GetProperty(nameof(BepInPlugin.Name))?.GetGetMethod(true)) &&
                    Call(code[at-2],OpCodes.Call,typeof(string).GetMethod(nameof(string.Concat),new[]{typeof(string),typeof(string)})) &&
                    Call(code[at],OpCodes.Call,typeof(Directory).GetMethod(nameof(Directory.GetFiles),new[]{typeof(string),typeof(string),typeof(SearchOption)}));
            }
            catch(Exception){return false;}
        }
        static bool Call(CodeInstruction instruction,OpCode op,MethodInfo method)
        {
            return instruction!=null && instruction.opcode==op && method!=null && Equals(method,instruction.operand);
        }
    }
}
