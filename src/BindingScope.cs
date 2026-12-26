using System;
using System.Reflection;
using HarmonyLib;

namespace Oathforge
{
    // Some plugins read their own file directly during Awake. These plugins
    // must not use the general "until the next plugin" write window.
    internal sealed class BindingScope
    {
        internal const string Fuel = "TastyChickenLegs.AutomaticFuel";
        [ThreadStatic] private static BindingScope installed;
        private readonly Action close;
        private int depth;
        private bool tried;
        private readonly string owner;
        internal bool Open => installed == this && depth > 0;

        internal BindingScope(string id, Action close)
        {
            owner = id;
            this.close = close;
        }

        // The two preliminary config calls in this build run before Generate.
        // Seeing a later call first leaves those saves on the original path.
        internal void Arm(Harmony hook, BindingTarget target, string path, string root, string location)
        {
            if (tried || target == null || target.FileName != Fuel + ".cfg") return;
            tried = true;
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (assembly.IsDynamic || !string.Equals(assembly.Location, location, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!target.Matches(path, root, assembly.ManifestModule.ModuleVersionId)) return;
                var type = assembly.GetType("AutomaticFuel.Patches.Configs", false);
                if (type == null) return;
                var generate = type.GetMethod("Generate", BindingFlags.DeclaredOnly | BindingFlags.Static |
                    BindingFlags.NonPublic, null, Type.EmptyTypes, null);
                Attach(hook, generate);
                return;
            }
        }

        internal bool Attach(Harmony hook, MethodInfo method)
        {
            if (installed != null || close == null || hook == null || hook.Id != owner || method == null ||
                !method.IsStatic || method.IsGenericMethod || method.ReturnType != typeof(void) ||
                method.GetParameters().Length != 0 || Harmony.GetPatchInfo(method)?.Owners.Count > 0)
                return false;
            hook.Patch(method, prefix: new HarmonyMethod(typeof(BindingScope), nameof(Begin)),
                finalizer: new HarmonyMethod(typeof(BindingScope), nameof(End)));
            installed = this;
            return true;
        }

        private static void Begin(MethodBase __originalMethod, out BindingScope __state)
        {
            __state = null;
            var scope = installed;
            if (scope == null) return;
            try
            {
                var info = Harmony.GetPatchInfo(__originalMethod);
                if (info == null || info.Owners.Count != 1 || !info.Owners.Contains(scope.owner)) return;
            }
            catch (Exception) { return; }
            ++scope.depth;
            __state = scope;
        }

        // A void finalizer preserves an exception from the original method.
        private static void End(BindingScope __state)
        {
            if (__state != null && __state.depth > 0 && --__state.depth == 0)
                __state.close();
        }

        internal void Release()
        {
            if (installed == this) installed = null;
            depth = 0;
        }
    }
}
