using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace Oathforge
{
    // Shared BepInEx and Harmony operations only. No plugin instances, setting
    // values, constructed generic methods, failed resolutions or patch plans.
    internal sealed class StartupMetadata : IDisposable
    {
        private const string Id="oathforge.startup.metadata";
        [ThreadStatic] internal static StartupMetadata Active;
        private readonly Dictionary<Type,Dictionary<string,MemberInfo>> fieldNames =
            new Dictionary<Type,Dictionary<string,MemberInfo>>();
        private readonly Dictionary<Type,Dictionary<string,MemberInfo>> methodNames =
            new Dictionary<Type,Dictionary<string,MemberInfo>>();
        private static readonly Type Runtime = typeof(string).GetType();
        private static readonly MethodInfo Field = typeof(Type).GetMethod("GetField", new[]{typeof(string),typeof(BindingFlags)});
        private static readonly MethodInfo Method = typeof(Type).GetMethod("GetMethod", new[]{typeof(string),typeof(BindingFlags)});
        private readonly Stopwatch timer = new Stopwatch();
        private readonly ManualLogSource log;
        private readonly StartupTypes types = new StartupTypes();
        private PatchEmission emitter;
        private TranslationJson language;
        internal Harmony Reader(TranslationJson reader)
        {
            if(Active!=this || hook==null || language!=null && !ReferenceEquals(language,reader))return null;
            language=reader;
            return hook;
        }
        internal PatchEmission PrepareEmitter()
        {
            if(Active!=this || hook==null || emitter!=null)return null;
            return emitter=PatchEmission.Install(hook);
        }
        private Harmony hook;
        private FieldInfo menu;
        private MethodInfo validator, predicate, enumeration;
        private Func<char,bool> expected;
        private MethodBase installing;
        private BindingFlags flags=AccessTools.allDeclared;
        private int stored,fields,methods,settings,tagFields;
        internal StartupMetadata(ManualLogSource log) { this.log=log; }

        internal MemberInfo Resolve(Type type,string name,BindingFlags binding,bool field)
        {
            var members=field?fieldNames:methodNames;
            if(members.TryGetValue(type,out var map) && map.TryGetValue(name,out var prior))
            {
                if(field) { ++fields; if(type==typeof(ConfigDescription))++tagFields; }
                else ++methods;
                return prior;
            }
            MemberInfo result=field ? (MemberInfo)type.GetField(name,binding) : type.GetMethod(name,binding);
            if(result!=null && stored<4096)
            {
                if(map==null) members[type]=map=new Dictionary<string,MemberInfo>(StringComparer.Ordinal);
                map[name]=result;
                ++stored;
            }
            return result;
        }

        internal static FieldInfo GetField(Type type,string name,BindingFlags binding)
        {
            var self=Active;
            if(self==null || !self.CanRead(type,name,binding))return type.GetField(name,binding);
            return (FieldInfo)self.Resolve(type,name,binding,true);
        }
        internal static MethodInfo GetMethod(Type type,string name,BindingFlags binding)
        {
            var self=Active;
            if(self==null || !self.CanRead(type,name,binding))return type.GetMethod(name,binding);
            return (MethodInfo)self.Resolve(type,name,binding,false);
        }
        internal bool CanRead(Type type,string name,BindingFlags binding)
        {
            return binding==flags && name!=null && name.Length<=192 && type!=null && type.GetType()==Runtime &&
                !type.Assembly.IsDynamic && !type.ContainsGenericParameters;
        }

        // Leave nulls, trimming and both original exception branches to the loader.
        internal static bool AnyInvalid(IEnumerable<char> chars,Func<char,bool> test,char[] invalid)
        {
            var self=Active;
            if(self!=null && chars is string text && invalid!=null && test!=null)
            {
                if(self.expected==null && test.Method==self.predicate && test.GetInvocationList().Length==1)
                    self.expected=test;
                if(ReferenceEquals(test,self.expected))
                {
                    ++self.settings;
                    return text.IndexOfAny(invalid)>=0;
                }
            }
            return chars.Any(test);
        }

        private static bool Free(MethodBase m)=>m!=null && !(Harmony.GetPatchInfo(m)?.Owners.Count>0);
        internal bool Install(bool config,bool common)
        {
            if(Active!=null || (!config && !common) ||
               typeof(Harmony).Module.ModuleVersionId!=new Guid("474744d6-5d8e-460f-a08c-d5fd82b5d65f") ||
               typeof(ConfigDefinition).Module.ModuleVersionId!=new Guid("fca32019-e8e4-4f4f-9f48-9fcb90a6b753"))return false;
            var game=AppDomain.CurrentDomain.GetAssemblies().SingleOrDefault(a=>!a.IsDynamic &&
                a.GetName().Name=="assembly_valheim" &&
                a.ManifestModule.ModuleVersionId==new Guid("b3cf4adf-0876-4019-8324-77f50fd4f5af"));
            if(game==null)return false;
            var type=game.GetType("FejdStartup",true);
            menu=AccessTools.DeclaredField(type,"m_instance");
            if(menu==null || !menu.IsStatic || menu.FieldType!=type)return false;
            flags=AccessTools.allDeclared;
            validator=AccessTools.DeclaredMethod(typeof(ConfigDefinition),"CheckInvalidConfigChars",new[]{typeof(string),typeof(string)});
            var field=typeof(AccessTools).GetMethod("DeclaredField",new[]{typeof(Type),typeof(string)});
            var method=typeof(AccessTools).GetMethod("DeclaredMethod",new[]{typeof(Type),typeof(string),typeof(Type[]),typeof(Type[])});
            hook=new Harmony(Id);
            timer.Start();
            Active=this;
            if(config)Attach(validator);
            if(common && Free(Field) && Free(Method)){ Attach(field); Attach(method); }
            if(common && Free(StartupTypes.GetTypes))
            {
                enumeration=typeof(AccessTools).GetMethod("GetTypesFromAssembly",new[]{typeof(Assembly)});
                if(enumeration!=null && enumeration.ReturnType==typeof(Type[]))Attach(enumeration);
            }
            return true;
        }

        private void Attach(MethodBase m)
        {
            if(!Free(m))return;
            installing=m;
            try { hook.Patch(m,transpiler:new HarmonyMethod(typeof(StartupMetadata),nameof(Rewrite))); }
            finally { installing=null; }
        }
        private static IEnumerable<CodeInstruction> Rewrite(IEnumerable<CodeInstruction> original,MethodBase method)
        {
            var self=Active;
            if(self==null || !Equals(method,self.installing))return original;
            var body=original.ToList();
            if(method==self.enumeration)
            {
                // Leave the original catch, warning, partial result and all
                // assembly ordering decisions in Harmony's implementation.
                var calls=body.FindAll(x=>x.opcode==OpCodes.Callvirt && Equals(x.operand,StartupTypes.GetTypes));
                if(calls.Count!=1 || calls[0].labels.Count!=0)return body;
                calls[0].opcode=OpCodes.Call;
                calls[0].operand=typeof(StartupMetadata).GetMethod(nameof(ReadTypes),BindingFlags.Static|BindingFlags.NonPublic);
            }
            else if(method==self.validator)
            {
                var invalid=AccessTools.DeclaredField(typeof(ConfigDefinition),"_invalidConfigChars");
                int i=body.FindIndex(x=>x.operand is MethodInfo m && m.DeclaringType==typeof(Enumerable) &&
                    m.Name=="Any" && m.IsGenericMethod && m.GetGenericArguments()[0]==typeof(char) && m.GetParameters().Length==2);
                var target=body.SingleOrDefault(x=>x.opcode==OpCodes.Ldftn)?.operand as MethodInfo;
                if(i<1 || body[i].blocks.Count!=0 || invalid==null || invalid.FieldType!=typeof(char[]) ||
                   !invalid.IsStatic || !Free(target) || target.DeclaringType.DeclaringType!=typeof(ConfigDefinition) ||
                   target.Name!="<CheckInvalidConfigChars>b__8_0" || !Free((MethodInfo)body[i].operand))return body;
                self.predicate=target;
                var load=new CodeInstruction(OpCodes.Ldsfld,invalid);
                load.labels.AddRange(body[i].labels);
                body[i].labels.Clear();
                body[i].operand=AccessTools.DeclaredMethod(typeof(StartupMetadata),nameof(AnyInvalid));
                body.Insert(i,load);
            }
            else
            {
                bool field=method.Name=="DeclaredField";
                var call=body.SingleOrDefault(x=>x.Calls(field?Field:Method));
                if(call==null || call.opcode!=OpCodes.Callvirt)return body;
                call.opcode=OpCodes.Call;
                call.operand=typeof(StartupMetadata).GetMethod(field?nameof(GetField):nameof(GetMethod),
                    BindingFlags.NonPublic|BindingFlags.Static);
            }
            return body;
        }

        internal static Type[] ReadTypes(Assembly assembly)
        {
            var current=Active;
            return current==null ? assembly.GetTypes() : current.types.Read(assembly);
        }

        internal IEnumerator UntilMenu()
        {
            var wait=new WaitForSecondsRealtime(.2f);
            while(Active==this && timer.Elapsed.TotalSeconds<180)
            {
                try { if(menu.GetValue(null)!=null)break; }
                catch(Exception){break;}
                if(emitter!=null){emitter.Recheck();StartupHelpers.CheckEmitter();}
                yield return wait;
            }
            Dispose();
        }
        public void Dispose()
        {
            if(emitter!=null)
            {
                emitter.Stop();
                log?.LogInfo("Through scene "+emitter.Summary);
                emitter=null;
            }
            if(Active==this)Active=null;
            language?.Release();
            language=null;
            fieldNames.Clear();
            methodNames.Clear();
            types.Clear();
            if(hook==null)return;
            try {hook.UnpatchSelf();}
            catch(Exception e){log?.LogWarning("Metadata cleanup failed. "+e.Message);}
            hook=null;
            log?.LogInfo("Shared metadata stored="+stored+" fieldHits="+fields+" methodHits="+methods+
                " configFields="+tagFields+" validatedNames="+settings+" "+types.Summary);
        }
    }
}
