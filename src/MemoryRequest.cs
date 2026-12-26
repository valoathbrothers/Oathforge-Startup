using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Diagnostics;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace Oathforge
{
    // Activate only after the plugin has actually loaded, before its one
    // unconditional call. No byte-array interception or modification.
    internal sealed class MemoryRequest
    {
        [ThreadStatic] private static MemoryRequest current;
        private const string HookId="001.oathforge.config";
        private readonly ManualLogSource log;
        private Assembly assembly;
        private MethodInfo target,caller;
        private MethodInfo[] guards;
        private FileStream file;
        private AssetBundleCreateRequest request;
        private AssetBundle ready;
        private long wait;
        private bool armed,attempted,started,claimed;
        private MemoryRequest(ManualLogSource log){this.log=log;}
        internal static void Start(ManualLogSource logger)
        {
            if(SystemInfo.systemMemorySize>=24000 && Environment.ProcessorCount>=8)current=new MemoryRequest(logger);
        }
        internal static void Enter(string window)
        {
            var s=current;
            if(s==null)return;
            if(s.armed){End();return;}
            s.armed=window==SuiteEntry.Earlier;
        }
        internal static void End(){current?.Close("end");}
        private static bool Free(MethodBase m)=>m!=null && !(Harmony.GetPatchInfo(m)?.Owners.Count>0);
        private bool Clear()
        {
            if(!StreamSuite.Clear() || !guards.All(Free))return false;
            return typeof(AssetBundle).GetMethods(BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Static)
                .Where(m=>m.Name.StartsWith("LoadFromMemory",StringComparison.Ordinal)).All(Free);
        }
        internal static void OnConfiguration(Harmony hook)
        {
            var s=current;
            if(s==null || !s.armed || s.attempted || hook?.Id!=HookId)return;
            s.attempted=true;
            try{s.Open(hook);}
            catch(Exception e){s.Close("plan-"+e.GetBaseException().GetType().Name);}
        }
        private void Open(Harmony hook)
        {
            if(!Chainloader.PluginInfos.TryGetValue(MemorySource.Id,out var p) ||
               p.Metadata.Version!=new Version(1,1,2) || Chainloader.DependencyErrors.Count!=0 ||
               !CompatibilityInput.Allowed(p.Location,Paths.PluginPath+Path.DirectorySeparatorChar))return;
            assembly=AppDomain.CurrentDomain.GetAssemblies().SingleOrDefault(a=>!a.IsDynamic &&
                a.GetName().Name==MemorySource.AssemblyName &&
                string.Equals(a.Location,p.Location,StringComparison.OrdinalIgnoreCase));
            if(assembly==null || assembly.ManifestModule.ModuleVersionId!=MemorySource.Version ||
               ResourcePolicy.Restricted(assembly.ManifestModule))return;
            file=new FileStream(p.Location,FileMode.Open,FileAccess.Read,FileShare.Read,4096,FileOptions.RandomAccess);
            long at=MemorySource.Locate(file);
            if(at<=0){Close("resource");return;}
            var t=assembly.GetType(MemorySource.Reader,true);
            caller=AccessTools.DeclaredMethod(assembly.GetType(MemorySource.Entry,true),"Register");
            target=AccessTools.DeclaredMethod(t,"LoadBundle",new[]{typeof(Assembly),typeof(string)});
            guards=new[]{
                caller,AccessTools.DeclaredMethod(t,"Read"),AccessTools.DeclaredMethod(t,"FindName"),
                AccessTools.DeclaredMethod(assembly.GetType("Dragonlands.Plugin",true),"Awake"),
                typeof(Assembly).GetMethod("GetManifestResourceStream",new[]{typeof(string)}),
                typeof(Assembly).GetMethod("GetManifestResourceNames",Type.EmptyTypes),
                typeof(Stream).GetMethod("CopyTo",new[]{typeof(Stream)}),
                typeof(MemoryStream).GetMethod("ToArray",Type.EmptyTypes)
            };
            if(!Free(target) || !target.IsStatic || target.ReturnType!=typeof(AssetBundle) || !Clear() ||
               Resources.FindObjectsOfTypeAll<AssetBundle>().Any(b=>b!=null && b.name==MemorySource.Label))
            {Close("conflict");return;}
            hook.Patch(target,prefix:new HarmonyMethod(typeof(MemoryRequest),nameof(Before)));
            if(!Own()){Close("hook");return;}
            request=AssetBundle.LoadFromFileAsync(file.Name,0,(ulong)at);
            started=request!=null;
            if(!started)Close("declined");
        }
        private bool Own()
        {
            var p=Harmony.GetPatchInfo(target);
            return p!=null && p.Prefixes.Count==1 && p.Prefixes[0].owner==HookId &&
                p.Postfixes.Count+p.Transpilers.Count+p.Finalizers.Count+p.ILManipulators.Count==0;
        }
        private void Join()
        {
            if(request==null)return;
            long t=Stopwatch.GetTimestamp();
            try{ready=request.assetBundle;request=null;}
            finally{wait+=Stopwatch.GetTimestamp()-t;}
        }
        private static bool Before(Assembly __0,string __1,ref AssetBundle __result)
        {
            var s=current;
            if(s==null || !s.started || s.claimed)return true;
            try
            {
                if(!ReferenceEquals(__0,s.assembly) || __1!=MemorySource.Label || !s.Clear() || !s.Own() ||
                   !(new StackTrace(false).GetFrames()??Array.Empty<StackFrame>()).Any(f=>Equals(f.GetMethod(),s.caller)))
                {s.Close("caller");return true;}
                s.Join();
                if(s.ready==null || s.ready.name!=MemorySource.Label){s.Close("identity");return true;}
                __result=s.ready;
                s.claimed=true;
                return false;
            }
            catch(Exception e){s.Close("fallback-"+e.GetBaseException().GetType().Name);return true;}
        }
        private void Close(string reason)
        {
            current=null;
            if(!claimed)
            {
                try{Join();if(ready!=null)ready.Unload(false);}
                catch(Exception){reason="cleanup";}
            }
            try{file?.Dispose();}catch(Exception){reason="cleanup";}
            if(attempted)log.LogInfo("Original memory source started="+started+" claimed="+claimed+" waitMs="+
                wait*1000/Stopwatch.Frequency+" status="+(claimed?"complete":reason));
        }
    }
}
