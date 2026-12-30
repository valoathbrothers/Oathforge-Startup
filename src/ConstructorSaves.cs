using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using BepInEx.Configuration;
using HarmonyLib;

namespace Oathforge
{
    // Only the automatic Save in ConfigFile.OnSettingChanged is routed here.
    // Do not intercept delegate notifications, manual saves or the registration itself.
    internal static class ConstructorSaves
    {
        internal static bool Matched;
        [ThreadStatic] internal static Func<ConfigFile,ConfigEntryBase,bool> CanJoin;

        internal static IEnumerable<CodeInstruction> Rewrite(IEnumerable<CodeInstruction> code)
        {
            var body=new List<CodeInstruction>(code);
            var save=typeof(ConfigFile).GetMethod(nameof(ConfigFile.Save), Type.EmptyTypes);
            var calls=body.FindAll(x=>(x.opcode==OpCodes.Call || x.opcode==OpCodes.Callvirt) && Equals(x.operand,save));
            Matched=false;
            if(calls.Count!=1) return body;
            var call=calls[0];
            int index=body.IndexOf(call);
            if(index<1 || body[index-1].opcode!=OpCodes.Ldarg_0 ||
               call.labels.Count!=0 || call.blocks.Count!=0)return body;
            // The original stack already contains the file. Pass the changing entry too.
            body.Insert(index,new CodeInstruction(OpCodes.Ldarg_2));
            call.opcode=OpCodes.Call;
            call.operand=typeof(ConstructorSaves).GetMethod(nameof(Write),BindingFlags.NonPublic|BindingFlags.Static);
            Matched=true;
            MenuNotifications.Rewrite(body);
            return body;
        }

        internal static void Write(ConfigFile file,ConfigEntryBase entry)
        {
            // The verified backpack helper saves again at the end of the
            // current Bind. Its file is independent of the ItemStacks writer.
            if(entry!=null && MenuComments.CanJoin(file,entry))return;
            var check=CanJoin;
            if(check!=null && entry!=null && ReferenceEquals(entry.ConfigFile,file))
            {
                try { if(check(file,entry))return; }
                catch(Exception) { CanJoin=null; }
            }
            // Real I/O errors must propagate through the original caller.
            file.Save();
        }

        // The constructor can notify the loader before Bind has put the new entry
        // into the dictionary. A detached old entry must never qualify by absence alone.
        internal static bool IsNewBinding(ConfigFile file,ConfigEntryBase entry,ConfigFile pending)
        {
            return ReferenceEquals(file,pending) && ReferenceEquals(file,entry.ConfigFile) &&
                   file.SaveOnConfigSet && !file.ContainsKey(entry.Definition);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static bool FromOwner(BindingTarget target,string path,string root,bool inRaft=false,MethodBase only=null,bool checkClosed=false)
        {
            bool bind=false;
            for(int i=1;i<=24;i++)
            {
                var method=new StackFrame(i,false).GetMethod();
                if(method==null)return false;
                if(method.DeclaringType==typeof(ConfigFile) && method.Name=="Bind")
                {
                    bind=true;
                    continue;
                }
                if(bind && only is MethodInfo generic && generic.IsGenericMethodDefinition)
                    return method is MethodInfo m && m.IsGenericMethod && Equals(m.GetGenericMethodDefinition(),generic) &&
                        (!checkClosed || StartupHelpers.Unmodified(m));
                if(bind)return only!=null ? Equals(method,only) : target.MatchesCaller(path,root,method,inRaft,
                    target.NeedsParent ? new StackFrame(i+1,false).GetMethod() : null);
                // Skip loader internals and generated wrappers only. A mod callback
                // before reaching Bind is a different operation, even for the owner.
                var type=method.DeclaringType;
                if(type==typeof(ConfigBatch) || type==typeof(LayoutScope) || type==typeof(ConstructorSaves) || type==typeof(RegistrationWrites) || type==typeof(MenuComments))continue;
                if(type==null && method.Name.Contains("OnSettingChanged"))continue;
                if(type!=null && type.Namespace=="BepInEx.Configuration" &&
                    method.Module==typeof(ConfigFile).Module)continue;
                if(method.Name.Contains("DMD") && method.Name.Contains("OnSettingChanged"))continue;
                return false;
            }
            return false;
        }
    }
}
