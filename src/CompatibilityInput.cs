using System;
using System.IO;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Logging;
using HarmonyLib;
using Reader=Mono.Cecil.ReaderParameters;
using ModuleReader=Mono.Cecil.ModuleDefinition;

namespace Oathforge
{
    // On a compatibility-cache miss HarmonyXInterop normally reads a whole
    // DLL for a reference check. For verified, modern inputs stream from the
    // same locked file. Leave dependency traversal, decisions and cache writes
    // to the loader. Any possible legacy rewrite needs the original byte array.
    internal sealed class CompatibilityInput
    {
        [ThreadStatic] private static CompatibilityInput current;
        private static readonly MethodInfo ReadAll=typeof(File).GetMethod("ReadAllBytes",new[]{typeof(string)});
        private static readonly ConstructorInfo Bytes=typeof(MemoryStream).GetConstructor(new[]{typeof(byte[])});
        private static readonly MethodInfo rewriteMethod=typeof(CompatibilityInput).GetMethod(nameof(Rewrite),
            BindingFlags.Static|BindingFlags.NonPublic);
        private static readonly Version Maximum=new Version(2,0,0,0);
        private readonly MethodInfo target;
        private readonly Reader expected;
        private readonly string root;
        private int streamed,normal;
        private long avoided;
        private bool matched;
        private CompatibilityInput(MethodInfo target,Reader expected,string folder)
        {
            this.target=target;
            this.expected=expected;
            root=folder+Path.DirectorySeparatorChar;
        }
        private static bool Free(MethodBase m)=>m!=null && Harmony.GetPatchInfo(m)==null;
        internal static void Install(Harmony hook,ManualLogSource log)
        {
            if(current!=null || hook.Id!="001.oathforge.config" || Environment.OSVersion.Platform!=PlatformID.Win32NT ||
               typeof(ModuleReader).Module.ModuleVersionId!=new Guid("6034b380-a22b-41a5-96c9-dc29d282c0a9") ||
               typeof(Harmony).Module.ModuleVersionId!=new Guid("474744d6-5d8e-460f-a08c-d5fd82b5d65f") ||
               typeof(TypeLoader).Module.ModuleVersionId!=new Guid("fca32019-e8e4-4f4f-9f48-9fcb90a6b753") ||
               !Free(ReadAll) || !Free(Bytes) || !IndexSafety.LocalDirectory(Paths.PluginPath))
            {
                log.LogInfo("Keeping normal compatibility input. Platform, filesystem or dependency guard.");
                return;
            }
            foreach(var a in AppDomain.CurrentDomain.GetAssemblies())
            {
                if(a.IsDynamic || a.GetName().Name!="HarmonyXInterop" ||
                   a.ManifestModule.ModuleVersionId!=new Guid("81f08ef1-cea9-4311-8daa-f2303fc9e291"))continue;
                var t=a.GetType("HarmonyXInterop.HarmonyInterop",true);
                var max=AccessTools.DeclaredField(t,"maxAvailableShimVersion")?.GetValue(null) as Version;
                var parameters=AccessTools.DeclaredField(typeof(TypeLoader),"ReaderParameters")?.GetValue(null) as Reader;
                var m=AccessTools.DeclaredMethod(t,"TryShimInternal",new[]{typeof(string),typeof(string),
                    typeof(Action<string>),typeof(Reader),typeof(List<string>).MakeByRefType()});
                if(!Free(m) || !m.IsStatic || m.ReturnType!=typeof(byte[]) || parameters==null ||
                   max==null || max>Maximum || !Safe(parameters))
                {
                    log.LogInfo("Keeping normal compatibility input. Signature free="+Free(m)+
                        " max="+max+" defaultReader="+Safe(parameters));
                    return;
                }
                var instance=new CompatibilityInput(m,parameters,Paths.PluginPath);
                current=instance;
                try
                {
                    hook.Patch(m,transpiler:new HarmonyMethod(typeof(CompatibilityInput),nameof(Rewrite)));
                    if(instance.matched)log.LogInfo("Read-only compatibility streaming enabled.");
                    else log.LogInfo("Keeping normal compatibility input. Unrecognized instruction layout.");
                }
                finally{if(!instance.matched)current=null;}
                return;
            }
            log.LogInfo("Keeping normal compatibility input. Unknown interop module.");
        }
        private static bool Safe(Reader p)=>p!=null && !p.ReadWrite && !p.InMemory && !p.ReadSymbols &&
            p.SymbolStream==null && p.ReadingMode==Mono.Cecil.ReadingMode.Deferred;

        // Public reference metadata only. Deliberately exclude even ambiguous
        // aliases or unsupported files. Never read resources or method bodies.
        internal static bool Modern(Stream s)
        {
            using(var mod=ModuleReader.ReadModule(s,new Reader()))
            {
                if(mod.Assembly==null || ResourcePolicy.Restricted(mod.Assembly.Name.Name,mod.Mvid))return false;
                foreach(var reference in mod.AssemblyReferences)
                    if(reference.Name.StartsWith("0Harmony",StringComparison.OrdinalIgnoreCase) &&
                       (reference.Version==null || reference.Version<=Maximum))return false;
            }
            return true;
        }
        internal static bool Allowed(string path,string root)
        {
            if(string.IsNullOrEmpty(path) || string.IsNullOrEmpty(root) || !path.StartsWith(root,StringComparison.OrdinalIgnoreCase) ||
               !path.EndsWith(".dll",StringComparison.OrdinalIgnoreCase) || path.Length>240 ||
               ResourcePolicy.RestrictedPackage(path,root) ||
               !string.Equals(Path.GetFullPath(path),path,StringComparison.Ordinal))return false;
            return IndexSafety.IsPlain(path) && IndexSafety.LocalDirectory(Path.GetDirectoryName(path));
        }
        private static byte[] Input(string path,Reader parameters,out Stream source)
        {
            source=null;
            var c=current;
            if(c!=null && c.matched && ReferenceEquals(parameters,c.expected))
            {
                FileStream file=null;
                try
                {
                    if(Free(ReadAll) && Free(Bytes) && Safe(parameters) &&
                       AssetGuard.Own(Harmony.GetPatchInfo(c.target),"001.oathforge.config",rewriteMethod,false) &&
                       Allowed(path,c.root) && new FileInfo(path).Length>=1024*1024)
                    {
                        file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,16384,FileOptions.RandomAccess);
                        if(file.Length<int.MaxValue && Modern(file))
                        {
                            file.Position=0;
                            c.avoided+=file.Length;
                            ++c.streamed;
                            source=file;
                            file=null;
                            return null;
                        }
                    }
                }
                catch(Exception){ /* The original file reader handles this case. */ }
                finally{file?.Dispose();}
                ++c.normal;
            }
            return File.ReadAllBytes(path);
        }
        private static Stream Open(byte[] bytes,Stream source)=>source??new MemoryStream(bytes);

        private static bool Slot(CodeInstruction i,int index)
        {
            return (i.IsLdloc() || i.IsStloc()) && i.operand is LocalBuilder local && local.LocalIndex==index;
        }
        private static IEnumerable<CodeInstruction> Rewrite(IEnumerable<CodeInstruction> original,ILGenerator generator,MethodBase method)
        {
            var c=current;
            if(c==null || !Equals(method,c.target))return original;
            c.matched=false;
            var prior=Harmony.GetPatchInfo(method);
            if(prior!=null)
            {
                foreach(string id in prior.Owners)if(id!="001.oathforge.config")return original;
                if(prior.Prefixes.Count+prior.Postfixes.Count+prior.Finalizers.Count+prior.ILManipulators.Count>0 ||
                   prior.Transpilers.Count>1)return original;
            }
            var body=new List<CodeInstruction>(original);
            int read=body.FindIndex(i=>i.Calls(ReadAll));
            int ctor=body.FindIndex(i=>i.opcode==OpCodes.Newobj && Equals(i.operand,Bytes));
            if(read<1 || ctor<=read+1 || ctor+3>=body.Count ||
                body.FindAll(i=>i.Calls(ReadAll)).Count!=1 ||
                body.FindAll(i=>i.opcode==OpCodes.Newobj && Equals(i.operand,Bytes)).Count!=1 ||
                body[read-1].opcode!=OpCodes.Ldarg_0 || !Slot(body[read+1],4) || !body[read+1].IsStloc() ||
                !Slot(body[ctor-1],4) || !body[ctor-1].IsLdloc() || !Slot(body[ctor+1],5) || !body[ctor+1].IsStloc() ||
                !Slot(body[ctor+2],5) || body[ctor+3].opcode!=OpCodes.Ldarg_3 ||
                body.FindAll(i=>Slot(i,5)).Count!=4 || body.FindAll(i=>Slot(i,4)).Count!=3 ||
                body[ctor].labels.Count!=0 || body[ctor].blocks.Count!=0 ||
                body[read].labels.Count!=0 || body[read].blocks.Count!=0)return body;
            var stream=generator.DeclareLocal(typeof(Stream));
            foreach(var op in body)
                if(Slot(op,5))
                {
                    op.opcode=op.IsStloc()?OpCodes.Stloc:OpCodes.Ldloc;
                    op.operand=stream;
                }
            body[ctor].opcode=OpCodes.Call;
            body[ctor].operand=AccessTools.DeclaredMethod(typeof(CompatibilityInput),nameof(Open));
            body.Insert(ctor,new CodeInstruction(OpCodes.Ldloc,stream));
            body[read].operand=AccessTools.DeclaredMethod(typeof(CompatibilityInput),nameof(Input));
            body.Insert(read,new CodeInstruction(OpCodes.Ldloca,stream));
            body.Insert(read,new CodeInstruction(OpCodes.Ldarg_3));
            c.matched=true;
            return body;
        }
        internal static void Stop(ManualLogSource log)
        {
            var c=current;
            current=null;
            if(c!=null)log.LogInfo("Compatibility reads streamed="+c.streamed+" normal="+c.normal+
                " wholeBufferMiB="+(c.avoided/1048576));
        }
    }
}
