using System;
using System.Diagnostics;
using System.Reflection;
using System.Threading;
using BepInEx.Configuration;
using BepInEx.Logging;
using MonoMod.RuntimeDetour;
namespace Oathforge
{
    // Adapted from our standalone RaftStartup experiment. No RAFT references at assembly load.
    internal sealed class RaftConfig : IDisposable
    {
        private readonly ManualLogSource Logger;
        internal RaftConfig(ManualLogSource log) { Logger=log; }
        private Hook setupHook;
        private MethodInfo descriptions, settings;
        private delegate void Bind<T>(Action<T, ConfigFile> original, T sync, ConfigFile file);
        private delegate Type Lookup(Func<Type> original);
        private static readonly Guid VehiclesId = new Guid("a97e7d60-1119-4204-b2c4-4f74185d14a8");
        private static void Verify(Assembly vehicles)
        {
            if(vehicles.ManifestModule.ModuleVersionId!=VehiclesId) throw new NotSupportedException("Unknown ValheimVehicles build.");
        }
        internal void Install(Assembly vehicles)
        {
            Verify(vehicles); var shared = Assembly.Load("Zolantris.Shared");
            if (shared.ManifestModule.ModuleVersionId != new Guid("9c616410-1a39-4865-a683-7a2e3743a904"))
                throw new NotSupportedException("Unknown Zolantris.Shared build.");
            descriptions = FindHelper(shared, "ConfigHelpers");
            settings = FindHelper(shared, "BepInExConfigUtils");
            var setup = vehicles.GetType("ValheimVehicles.ValheimVehiclesPlugin", true)
                .GetMethod("CreateConfigFromValheimRAFTPluginConfig", BindingFlags.Public | BindingFlags.Static);
            if(setup == null || setup.ReturnType != typeof(void)) throw new MissingMethodException();
            var args=setup.GetParameters();
            if(args.Length!=2 || args[0].ParameterType.FullName!="ServerSync.ConfigSync" || args[1].ParameterType!=typeof(ConfigFile))
                throw new MissingMethodException("Config signature changed.");
            // Close the delegate over the optional plugin's actual ConfigSync type.
            typeof(RaftConfig).GetMethod(nameof(Attach),BindingFlags.NonPublic | BindingFlags.Instance)
                .MakeGenericMethod(args[0].ParameterType).Invoke(this,new object[]{setup});
            Logger.LogInfo("Ready for ValheimRAFT 5.1.4 configuration.");
        }
        private void Attach<T>(MethodInfo setup)
        {
            setupHook = new Hook(setup, new Bind<T>(DuringSetup<T>));
        }
        private static MethodInfo FindHelper(Assembly assembly, string name)
        {
            var method = assembly.GetType("Zolantris.Shared." + name, true)
                .GetMethod("FindConfigurationManagerAttributesType", BindingFlags.Static | BindingFlags.NonPublic,
                    null, Type.EmptyTypes, null);
            if (method == null || method.ReturnType != typeof(Type)) throw new MissingMethodException(name);
            return method;
        }

        private void DuringSetup<T>(Action<T, ConfigFile> original, T sync, ConfigFile file)
        {
            var timer = Stopwatch.StartNew();
            var a = new Memo();
            var b = new Memo();
            Hook first = null, second = null;
            try
            {
                try
                {
                    AppDomain.CurrentDomain.AssemblyLoad += a.Invalidate;
                    AppDomain.CurrentDomain.AssemblyLoad += b.Invalidate;
                    first = new Hook(descriptions, new Lookup(a.Resolve));
                    second = new Hook(settings, new Lookup(b.Resolve));
                }
                catch (Exception e)
                {
                    a.Active = b.Active = false;
                    Logger.LogWarning("Bypassing cache. " + e);
                }
                // Never retry a partially completed bind or suppress a RAFT error.
                var window = ConfigBatch.BeginRaft(file);
                try { original(sync, file); }
                finally { window?.EndRaft(); }
            }
            finally
            {
                a.Active = b.Active = false;
                AppDomain.CurrentDomain.AssemblyLoad -= a.Invalidate;
                AppDomain.CurrentDomain.AssemblyLoad -= b.Invalidate;
                Release(second);
                Release(first);
                Logger.LogInfo("RAFT config took " + timer.ElapsedMilliseconds + " ms. Reused "
                    + (a.Hits + b.Hits) + " lookups, ran " + (a.Misses + b.Misses) + " original lookups.");
            }
        }

        // Each helper has different type selection rules. Only memoize a successful
        // resolution on the setup thread while the loaded assembly set is stable.
        private sealed class Memo
        {
            private readonly Thread owner = Thread.CurrentThread;
            private int generation, last;
            private Type value;
            internal bool Active = true;
            internal int Hits, Misses;
            internal void Invalidate(object sender, AssemblyLoadEventArgs args) { Interlocked.Increment(ref generation); }
            internal Type Resolve(Func<Type> original)
            {
                if (Thread.CurrentThread != owner || !Active) return original();
                int current = Volatile.Read(ref generation);
                if (value != null && last == current)
                {
                    Hits++;
                    return value;
                }
                Misses++;
                value = original();
                last = current;
                return value;
            }
        }

        private void Release(Hook hook)
        {
            try { hook?.Dispose(); }
            catch (Exception e) { Logger.LogWarning("Hook cleanup failed. " + e); }
        }
        public void Dispose() { Release(setupHook); setupHook = null; }
    }
}
