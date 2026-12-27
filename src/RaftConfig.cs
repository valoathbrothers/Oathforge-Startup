using System;
using System.Diagnostics;
using System.Reflection;
using System.Threading;
using BepInEx.Bootstrap;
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
        private RaftFamily family;
        private Module sharedModule, vehiclesModule;
        internal void Install(Assembly vehicles)
        {
            vehiclesModule=vehicles.ManifestModule;
            family=RaftFamily.For(vehiclesModule.ModuleVersionId);
            if(family==null || !family.Setup(vehiclesModule,StartupHelpers.Unmodified))
                throw new NotSupportedException("Unverified vehicle settings setup.");
            var shared = Assembly.Load("Zolantris.Shared");
            sharedModule=shared.ManifestModule;
            if(sharedModule.ModuleVersionId!=family.Shared)throw new NotSupportedException("Unverified settings helper.");
            descriptions = FindHelper(shared, "ConfigHelpers");
            settings = FindHelper(shared, "BepInExConfigUtils");
            var setup = vehicles.GetType("ValheimVehicles.ValheimVehiclesPlugin", true)
                .GetMethod("CreateConfigFromValheimRAFTPluginConfig", BindingFlags.Public | BindingFlags.Static);
            if(setup == null || setup.ReturnType != typeof(void)) throw new MissingMethodException();
            var args=setup.GetParameters();
            if(setup.MetadataToken!=0x0600004e || args.Length!=2 || args[0].ParameterType.FullName!="ServerSync.ConfigSync" ||
                args[0].ParameterType.Module.ModuleVersionId!=new Guid("57cee5fd-b352-4ae0-a1a9-946f501d4747") ||
                args[1].ParameterType!=typeof(ConfigFile))
                throw new MissingMethodException("Config signature changed.");
            // Close the delegate over the optional plugin's actual ConfigSync type.
            typeof(RaftConfig).GetMethod(nameof(Attach),BindingFlags.NonPublic | BindingFlags.Instance)
                .MakeGenericMethod(args[0].ParameterType).Invoke(this,new object[]{setup});
            Logger.LogInfo("Ready for ValheimRAFT "+family.Release+" configuration checks.");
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

        private bool HostReady(bool requireCleanHost=false)
        {
            // During Awake the loader has registered the plugin but might
            // not have assigned its Instance yet. Never load the host early.
            if(!Chainloader.PluginInfos.TryGetValue(RaftFamily.Key,out var plugin) ||
                Chainloader.PluginInfos.ContainsKey("local.raftstartup"))return false;
            Assembly host=null;
            foreach(var a in AppDomain.CurrentDomain.GetAssemblies())
            {
                if(a.IsDynamic || a.GetName().Name!="ValheimRAFT")continue;
                if(host!=null)return false;
                host=a;
            }
            return host!=null && family.Host(host.ManifestModule,plugin.Metadata.Version.ToString()) &&
                (!requireCleanHost || StartupHelpers.Unmodified(host.ManifestModule.ResolveMethod(0x0600003d))) &&
                family.Setup(vehiclesModule,StartupHelpers.Unmodified);
        }

        private void DuringSetup<T>(Action<T, ConfigFile> original, T sync, ConfigFile file)
        {
            var timer = Stopwatch.StartNew();
            var a = new Memo();
            var b = new Memo();
            Hook first = null, second = null;
            bool reuse=false, batch=false;
            try
            {
                try
                {
                    if(HostReady())
                    {
                        try
                        {
                            batch=family.Writes(sharedModule,StartupHelpers.Unmodified) &&
                                family.Groups(vehiclesModule,StartupHelpers.Unmodified);
                        }
                        catch(Exception ex) { Logger.LogInfo("Keeping RAFT settings writes. "+ex.GetType().Name); }
                        if(family.Lookups(sharedModule,StartupHelpers.Unmodified))
                        {
                            a.Unchanged=()=>StartupHelpers.Unmodified(descriptions);
                            b.Unchanged=()=>StartupHelpers.Unmodified(settings);
                            AppDomain.CurrentDomain.AssemblyLoad += a.Invalidate;
                            AppDomain.CurrentDomain.AssemblyLoad += b.Invalidate;
                            first = new Hook(descriptions, new Lookup(a.Resolve));
                            second = new Hook(settings, new Lookup(b.Resolve));
                            reuse=true;
                        }
                    }
                }
                catch (Exception e)
                {
                    a.Active = b.Active = false;
                    Logger.LogWarning("Bypassing cache. " + e);
                }
                // Never retry a partially completed bind or suppress a RAFT error.
                ConfigBatch window=null;
                if(batch)
                {
                    try { window=ConfigBatch.BeginRaft(file,family,()=>HostReady(true) &&
                        family.Writes(sharedModule,StartupHelpers.Unmodified) &&
                        family.Groups(vehiclesModule,StartupHelpers.Unmodified)); }
                    catch(Exception){Logger.LogInfo("Could not verify grouping. Keeping normal RAFT settings writes.");}
                }
                bool returned=false;
                try { original(sync, file); returned=true; }
                finally { window?.EndRaft(returned); }
            }
            finally
            {
                a.Active = b.Active = false;
                AppDomain.CurrentDomain.AssemblyLoad -= a.Invalidate;
                AppDomain.CurrentDomain.AssemblyLoad -= b.Invalidate;
                Release(second);
                Release(first);
                Logger.LogInfo("RAFT config took " + timer.ElapsedMilliseconds + " ms. Reused "
                    + (a.Hits + b.Hits) + " lookups, ran " + (a.Misses + b.Misses) + " original lookups."
                    + " lookupGuard=" + reuse + " writeGuard=" + batch+" lateFallbacks="+(a.Fallbacks+b.Fallbacks));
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
            internal Func<bool> Unchanged;
            internal int Hits, Misses,Fallbacks;
            internal void Invalidate(object sender, AssemblyLoadEventArgs args) { Interlocked.Increment(ref generation); }
            internal Type Resolve(Func<Type> original)
            {
                if (Thread.CurrentThread != owner) return original();
                if(!Active){++Fallbacks;return original();}
                int current = Volatile.Read(ref generation);
                if (value != null && last == current)
                {
                    bool free=false;
                    try{free=Unchanged!=null && Unchanged();}
                    catch(Exception){ }
                    if(!free)
                    {
                        Active=false;
                        ++Fallbacks;
                        return original();
                    }
                    if(current==Volatile.Read(ref generation))
                    {
                        Hits++;
                        return value;
                    }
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
