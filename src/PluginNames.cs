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
        private MethodInfo helper,target;
        private MethodBase[] guards;
        private Func<PluginInfo,string> getter;
        [ThreadStatic] internal static PluginNames Active;
        [ThreadStatic] private static PluginNames installing;
        private bool matched,retired,checking;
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


        private static MethodInfo Step()=>typeof(PluginNames).GetMethod(nameof(Rewrite),BindingFlags.NonPublic|BindingFlags.Static);
        private bool Safe()
        {
            if(retired || checking || guards==null)return false;
            checking=true;
            try
            {
                foreach(var method in guards)if(method==null || Harmony.GetPatchInfo(method)!=null)
                {
                    retired=true;
                    return false;
                }
                return true;
            }
            catch(Exception){retired=true;return false;}
            finally{checking=false;}
        }

        private static MethodBase[] Inputs(MethodInfo read,MethodInfo call,PropertyInfo property,MethodInfo get)
        {
            const BindingFlags flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
            var sites=new List<MethodBase>{read,call,get,typeof(PropertyInfo).GetMethod("op_Equality",
                BindingFlags.Public|BindingFlags.Static,null,new[]{typeof(PropertyInfo),typeof(PropertyInfo)},null)};
            foreach(var type in new[]{typeof(Type),typeof(PluginInfo).GetType()})
            {
                sites.Add(type.GetMethod("GetProperty",flags,null,new[]{typeof(string),typeof(BindingFlags)},null));
                sites.Add(type.GetMethod("GetPropertyImpl",flags,null,new[]{typeof(string),typeof(BindingFlags),
                    typeof(Binder),typeof(Type),typeof(Type[]),typeof(ParameterModifier[])},null));
            }
            foreach(var type in new[]{typeof(PropertyInfo),property.GetType()})
            {
                sites.Add(type.GetMethod("GetValue",flags,null,new[]{typeof(object)},null));
                sites.Add(type.GetMethod("GetValue",flags,null,new[]{typeof(object),typeof(object[])},null));
                sites.Add(type.GetMethod("GetValue",flags,null,new[]{typeof(object),typeof(BindingFlags),typeof(Binder),
                    typeof(object[]),typeof(System.Globalization.CultureInfo)},null));
            }
            return AssetGuard.Inputs(sites);
        }

        internal bool Enable(Harmony hook, MethodInfo lookup, MethodInfo read)
        {
            var property=typeof(PluginInfo).GetProperty("TypeName",BindingFlags.Instance|BindingFlags.NonPublic);
            var get=property?.GetGetMethod(true);
            if(hook==null || hook.Id!="001.oathforge.config" || installing!=null || Active!=null ||
               get==null || lookup==null || !lookup.IsStatic || lookup.ReturnType!=typeof(PluginInfo) ||
               read==null || !read.IsStatic || !read.IsGenericMethodDefinition || Harmony.GetPatchInfo(lookup)!=null)return false;
            helper=read.MakeGenericMethod(typeof(string));
            guards=Inputs(read,helper,property,get);
            if(!Safe())return false;
            getter=(Func<PluginInfo,string>)Delegate.CreateDelegate(typeof(Func<PluginInfo,string>),get);
            target=lookup;
            installing=this;
            try
            {
                hook.Patch(lookup,transpiler:new HarmonyMethod(Step()));
                if(!matched || !Safe() || !AssetGuard.Own(Harmony.GetPatchInfo(lookup),hook.Id,Step(),false))return false;
                Active=this;
                return true;
            }
            finally{installing=null;}
        }

        // Install once. Any later wrapper rebuild receives the original instructions.
        // The fallback is the original generic call, not a delegate bound to old code.
        private static IEnumerable<CodeInstruction> Rewrite(IEnumerable<CodeInstruction> source,ILGenerator generator, MethodBase __originalMethod)
        {
            var instance=installing;
            if(instance==null || instance.target!=__originalMethod || instance.matched || !instance.Safe() ||
               !AssetGuard.Own(Harmony.GetPatchInfo(__originalMethod),"001.oathforge.config",Step(),false))return source;
            var body=new List<CodeInstruction>(source);
            int idx=body.FindIndex(i=>i.opcode==OpCodes.Call && Equals(i.operand,instance.helper));
            if(idx<1 || idx+1>=body.Count ||
               body.FindAll(i=>i.opcode==OpCodes.Call && Equals(i.operand,instance.helper)).Count!=1 ||
               body[idx-1].opcode!=OpCodes.Ldstr || !Equals(body[idx-1].operand,"TypeName"))return body;
            for(int i=idx-1;i<=idx+1;i++)if(body[i].labels.Count!=0 || body[i].blocks.Count!=0)return body;
            var value=generator.DeclareLocal(typeof(string));
            var fallback=generator.DefineLabel(); var resume=generator.DefineLabel();
            body[idx-1].labels.Add(fallback);
            body[idx+1].labels.Add(resume);
            body.InsertRange(idx-1,new[]{
                new CodeInstruction(OpCodes.Dup),new CodeInstruction(OpCodes.Ldloca,value),
                new CodeInstruction(OpCodes.Call,AccessTools.Method(typeof(PluginNames),nameof(TryName))),
                new CodeInstruction(OpCodes.Brfalse,fallback),new CodeInstruction(OpCodes.Pop),
                new CodeInstruction(OpCodes.Ldloc,value),new CodeInstruction(OpCodes.Br,resume)
            });
            instance.matched=true;
            return body;
        }

        private static bool TryName(object instance,out string value)
        {
            value=null;
            var current=Active;
            if(current==null || instance==null || instance.GetType()!=typeof(PluginInfo) || !current.Safe())return false;
            value=current.getter((PluginInfo)instance);
            ++current.Reads;
            return true;
        }
    }
}
