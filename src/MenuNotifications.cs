using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using HarmonyLib;
using Handler=System.EventHandler<BepInEx.Configuration.SettingChangedEventArgs>;

namespace Oathforge
{
    // Iterate the original invocation-list snapshot directly. Keep the cast
    // lazy, so a malformed element fails at the same position as Enumerable.Cast.
    internal sealed class NotificationCursor : IEnumerator<Handler>
    {
        private readonly Delegate[] list;
        private readonly MenuNotifications owner;
        private int index;
        public Handler Current{get;private set;}
        object IEnumerator.Current=>Current;
        internal NotificationCursor(Delegate[] list, MenuNotifications owner=null)
        {
            this.list=list;
            this.owner=owner;
        }
        public bool MoveNext()
        {
            if(index>=list.Length)return false;
            Current=(Handler)list[index++];
            return true;
        }
        public void Dispose(){index=list.Length;owner?.End(this);}
        public void Reset(){throw new NotSupportedException();}
    }

    // Limited to the constructor-save hook's verified menu interval. BepInEx
    // still reads its event, snapshots the delegates, invokes each one, logs
    // exceptions per listener and disposes the iterator in its original finally.
    internal sealed class MenuNotifications
    {
        [ThreadStatic] private static MenuNotifications active;
        private readonly List<ConfigFile> files=new List<ConfigFile>(4);
        private bool attempted,matched,enabled;
        private NotificationCursor running;
        private Func<bool> castUnchanged;
        private int events;
        private long handlers;

        internal static bool Supported(string id,Version version,Guid module)
        {
            switch(id)
            {
                case "southsil.SouthsilArmor":
                    return version==new Version("3.2.3") && module==new Guid("c5f0e9ab-5438-4fd2-9d7f-ac8e2f189ecf");
                case "Therzie.Warfare":
                    return version==new Version("2.0.0") && module==new Guid("b3e58d0e-1f6e-412c-b864-f5da61480617") ||
                        version==new Version("2.0.1") && module==new Guid("e7da2730-8720-47e5-af4e-cf036bb50840");
                case "MidnightsFX.ValheimArmory":
                    return version==new Version("1.38.1") && module==new Guid("4e348304-4e74-4705-be94-88c5a2565ff5") ||
                        version==new Version("1.39.0") && module==new Guid("6f939046-48d9-4986-89a7-bad7d4aa2630");
                case "blacks7ar.MagicPlugin":
                    return version==new Version("2.2.2") && module==new Guid("54162f35-ce8b-4fc7-9051-df9e944991b0");
                default:return false;
            }
        }
        private void Add(string id)
        {
            if(!Chainloader.PluginInfos.TryGetValue(id,out var plugin) || plugin.Metadata?.GUID!=id ||
               plugin.Instance==null || !Supported(id,plugin.Metadata.Version,plugin.Instance.GetType().Module.ModuleVersionId))return;
            var file=plugin.Instance.Config;
            if(file==null || file.GetType()!=typeof(ConfigFile) ||
               !string.Equals(file.ConfigFilePath,Path.Combine(Paths.ConfigPath,id+".cfg"),StringComparison.Ordinal))return;
            files.Add(file);
        }
        private static bool Free(MethodInfo m)
        {
            if(m==null)return false;
            var hooks=Harmony.GetPatchInfo(m);
            return hooks==null || (hooks.Prefixes.Count==0 && hooks.Postfixes.Count==0 &&
                hooks.Transpilers.Count==0 && hooks.Finalizers.Count==0 && hooks.ILManipulators.Count==0);
        }
        private static Func<bool> WatchCast()
        {
            var cast=typeof(Enumerable).GetMethod(nameof(Enumerable.Cast));
            var specialized=cast.MakeGenericMethod(typeof(Handler));
            return ()=>Free(cast) && Free(specialized);
        }
        private static bool Clear(Func<bool> checkCast)
        {
            return checkCast() && Free(typeof(Delegate).GetMethod("GetInvocationList",Type.EmptyTypes)) &&
                Free(typeof(MulticastDelegate).GetMethod("GetInvocationList",Type.EmptyTypes));
        }
        internal static void Prepare()
        {
            try
            {
                if(active!=null || typeof(ConfigFile).Module.ModuleVersionId!=new Guid("fca32019-e8e4-4f4f-9f48-9fcb90a6b753") ||
                   typeof(Harmony).Module.ModuleVersionId!=new Guid("474744d6-5d8e-460f-a08c-d5fd82b5d65f") ||
                   typeof(Delegate).Module.ModuleVersionId!=new Guid("b614edc3-7372-4a61-a1d1-a1bf528f0724") ||
                   typeof(Enumerable).Module.ModuleVersionId!=new Guid("c12759fc-9eab-4b08-b9c1-12adb65af1ca") ||
                   !Free(typeof(ConfigFile).GetProperty(nameof(ConfigFile.ConfigFilePath))?.GetMethod) ||
                   !Free(typeof(BaseUnityPlugin).GetProperty(nameof(BaseUnityPlugin.Config))?.GetMethod))return;
                var check=WatchCast();
                if(!Clear(check))return;
                var m=AccessTools.DeclaredMethod(typeof(ConfigFile),"OnSettingChanged",new[]{typeof(object),typeof(ConfigEntryBase)});
                if(!Free(m) || m.GetMethodBody()?.GetILAsByteArray().Length!=115)return;
                var state=new MenuNotifications{castUnchanged=check};
                state.Add("southsil.SouthsilArmor");
                state.Add("Therzie.Warfare");
                state.Add("MidnightsFX.ValheimArmory");
                state.Add("blacks7ar.MagicPlugin");
                if(state.files.Count>0)active=state;
            }
            catch(Exception){active=null;}
        }
        // Run after the constructor-save transpiler's single ldarg.2 insertion.
        // A later rewrite by any other patch owner retires the shortcut.
        internal static void Rewrite(List<CodeInstruction> body)
        {
            var c=active;
            if(c==null)return;
            if(c.attempted){active=null;return;}
            c.attempted=true;
            try
            {
                if(body.Count!=49 || !body[21].Calls(typeof(Delegate).GetMethod("GetInvocationList",Type.EmptyTypes)) ||
                   body[22].opcode!=OpCodes.Call || !(body[22].operand is MethodInfo cast) ||
                   cast.DeclaringType!=typeof(Enumerable) || cast.Name!="Cast" || !cast.IsGenericMethod ||
                   !cast.GetGenericArguments().SequenceEqual(new[]{typeof(Handler)}) ||
                   !Free(cast) || !Free(cast.GetGenericMethodDefinition()) ||
                   !body[23].Calls(typeof(IEnumerable<Handler>).GetMethod("GetEnumerator")) ||
                   body[24].opcode!=OpCodes.Stloc_2 || body[26].opcode!=OpCodes.Ldloc_2 ||
                   !body[32].Calls(typeof(Handler).GetMethod("Invoke")) ||
                   body[39].opcode!=OpCodes.Ldloc_2 || !body[40].Calls(typeof(IEnumerator).GetMethod("MoveNext")) ||
                   body[45].opcode!=OpCodes.Ldloc_2 || !body[46].Calls(typeof(IDisposable).GetMethod("Dispose")) ||
                   body[47].opcode!=OpCodes.Endfinally ||
                   new[]{22,23}.Any(i=>body[i].labels.Count!=0 || body[i].blocks.Count!=0))return;
                var select=typeof(MenuNotifications).GetMethod(nameof(Select),BindingFlags.Static|BindingFlags.NonPublic);
                if(select==null)return;
                var file=new CodeInstruction(OpCodes.Ldarg_0);
                var iterator=new CodeInstruction(OpCodes.Call,select);
                body[22]=file;
                body[23]=iterator;
                c.matched=true;
            }
            catch(Exception){active=null;}
        }
        internal static void Enable()
        {
            try
            {
                if(active==null || !active.matched)return;
                if(active.castUnchanged==null)active.castUnchanged=WatchCast();
                if(Clear(active.castUnchanged))active.enabled=true;
            }
            catch(Exception){active=null;}
        }
        internal static void DropUnused(){if(active!=null && !active.enabled)active=null;}
        internal static string Stop()
        {
            var c=active;
            active=null;
            return c==null || !c.enabled ? "" : " notifications="+c.events+" listeners="+c.handlers;
        }
        internal void End(NotificationCursor cursor)
        {
            if(ReferenceEquals(running,cursor))running=null;
        }
        private static IEnumerator<Handler> Select(Delegate[] items,ConfigFile file)
        {
            var c=active;
            if(c!=null && c.enabled && c.running==null && items!=null && items.Length>=64 &&
               items.GetType()==typeof(Delegate[]) && file!=null)
                foreach(var known in c.files)
                    if(ReferenceEquals(file,known))
                    {
                        // A later Cast hook need not rebuild OnSettingChanged. Probe
                        // once for this snapshot, never inside the listener loop.
                        bool safe=false;
                        try{safe=c.castUnchanged!=null && c.castUnchanged();}
                        catch(Exception){}
                        if(!safe){active=null;break;}
                        ++c.events;
                        c.handlers+=items.Length;
                        return c.running=new NotificationCursor(items,c);
                    }
            return items.Cast<Handler>().GetEnumerator();
        }
    }
}
