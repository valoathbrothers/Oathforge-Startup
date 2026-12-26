using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Logging;
using HarmonyLib;

namespace Oathforge
{
    // In the supported Jotunn build each scan reads PluginInfo.TypeName
    // through GetProperty(...).GetValue(...). Resolve the getter once.
    // Keep scanning the live dictionary and never remember a plugin or a miss.
    internal sealed class PluginNames
    {
        private bool attempted;
        private static MethodInfo helper;
        private static Func<object,string,string> original;
        private static Func<PluginInfo,string> getter;
        [ThreadStatic] internal static PluginNames Active;
        internal static bool Matched;
        internal int Reads;

        internal void TryInstall(Harmony hook, ManualLogSource log)
        {
            if (attempted || !Chainloader.PluginInfos.TryGetValue("com.jotunn.jotunn", out var info) ||
                info.Instance == null) return;
            attempted = true;
            try
            {
                var module = info.Instance.GetType().Module;
                if (module.ModuleVersionId != new Guid("7c217502-a8f7-41ac-a39d-27d84de131ac") ||
                    typeof(PluginInfo).Module.ModuleVersionId != new Guid("fca32019-e8e4-4f4f-9f48-9fcb90a6b753")) return;
                var method = AccessTools.DeclaredMethod(module.GetType("Jotunn.Utils.BepInExUtils", true),
                    "GetPluginInfoFromType", new[]{typeof(Type)});
                var read = AccessTools.DeclaredMethod(module.GetType("Jotunn.Utils.ReflectionHelper", true),
                    "GetPrivateProperty", new[]{typeof(object),typeof(string)});
                if (Enable(hook, method, read)) log.LogInfo("Shared plugin name getter enabled.");
            }
            catch (Exception ex)
            {
                log.LogWarning("Keeping normal plugin identification. " + ex.GetBaseException().Message);
            }
        }

        internal bool Enable(Harmony hook, MethodInfo lookup, MethodInfo read)
        {
            var property = typeof(PluginInfo).GetProperty("TypeName", BindingFlags.Instance | BindingFlags.NonPublic);
            var get = property?.GetGetMethod(true);
            if (get == null || lookup == null || !lookup.IsStatic || lookup.ReturnType != typeof(PluginInfo) ||
                read == null || !read.IsStatic || !read.IsGenericMethodDefinition ||
                Harmony.GetPatchInfo(lookup)?.Owners.Count > 0 || Harmony.GetPatchInfo(read)?.Owners.Count > 0 ||
                Harmony.GetPatchInfo(get)?.Owners.Count > 0) return false;
            helper = read.MakeGenericMethod(typeof(string));
            if (Harmony.GetPatchInfo(helper)?.Owners.Count > 0) return false;
            original = (Func<object,string,string>)Delegate.CreateDelegate(typeof(Func<object,string,string>), helper);
            getter = (Func<PluginInfo,string>)Delegate.CreateDelegate(typeof(Func<PluginInfo,string>), get);
            hook.Patch(lookup, transpiler:new HarmonyMethod(typeof(PluginNames),nameof(Rewrite)));
            if (!Matched) return false;
            Active = this;
            return true;
        }

        private static IEnumerable<CodeInstruction> Rewrite(IEnumerable<CodeInstruction> source)
        {
            var body = new List<CodeInstruction>(source);
            var calls = body.FindAll(x => x.opcode == OpCodes.Call && Equals(x.operand, helper));
            int index = calls.Count == 1 ? body.IndexOf(calls[0]) : -1;
            Matched = index > 0 && body[index - 1].opcode == OpCodes.Ldstr &&
                Equals(body[index - 1].operand,"TypeName") && body[index].labels.Count == 0 &&
                body[index].blocks.Count == 0;
            if (Matched) body[index].operand = AccessTools.Method(typeof(PluginNames),nameof(Read));
            return body;
        }

        private static string Read(object instance, string name)
        {
            var current = Active;
            if (current == null || instance == null || instance.GetType() != typeof(PluginInfo) || name != "TypeName")
                return original(instance, name);
            ++current.Reads;
            return getter((PluginInfo)instance);
        }
    }
}
