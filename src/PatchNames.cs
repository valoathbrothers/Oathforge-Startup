using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Reflection.Emit;
using System.Threading;
using HarmonyLib;
using Mono.Cecil;
using MM=MonoMod.Utils.ReflectionHelper;
using Helpers=MonoMod.Utils.Extensions;
using Op=System.Reflection.Emit.OpCodes;

namespace Oathforge
{
    internal static partial class StartupHelpers
    {
        // Only plain Cecil references on the loading thread qualify. Keep MonoMod's
        // own assembly selection, cache, resolution and patch-generation code.
        private static string[] fieldNames;
        private static int fieldsFound,fieldsTried;
        private static MethodInfo[] accessors;
        internal static void VerifyFieldNames()
        {
            try
            {
                if(fieldNames!=null && Array.Exists(accessors,m=>!Unmodified(m)))fieldNames=null;
            }
            catch(Exception){fieldNames=null;}
        }
        private static void BeginFieldNames()
        {
            try
            {
                accessors=new[]{
                    typeof(FieldReference).GetProperty("FullName").GetMethod,
                    typeof(FieldReference).GetProperty("FieldType").GetMethod,
                    typeof(FieldReference).GetProperty("Name").GetMethod,
                    typeof(FieldReference).GetProperty("DeclaringType").GetMethod,
                    typeof(TypeReference).GetProperty("FullName").GetMethod,
                    typeof(Mono.Cecil.MemberReference).GetProperty("FullName").GetMethod
                };
                fieldNames=new string[4096*4];
                VerifyFieldNames();
            }
            catch(Exception){fieldNames=null;}
        }
        // Keep the original field formatter on misses. Restrict reuse to the
        // pinned Cecil data type, never definitions, custom types or generic combinations.
        internal static string FieldText(Mono.Cecil.MemberReference reference)
        {
            if(fieldNames==null || loader!=Thread.CurrentThread || reference.GetType()!=typeof(FieldReference))
                return reference.FullName;
            var f=(FieldReference)reference;
            string owner=Plain(f.DeclaringType), type=Plain(f.FieldType);
            string name=f.Name;
            if(owner==null || type==null || name==null)return reference.FullName;
            int slot=((owner.GetHashCode()^name.GetHashCode())&4095)*4;
            var list=fieldNames;
            if(list[slot]==name && list[slot+1]==type && list[slot+2]==owner)
            {
                ++fieldsFound;
                return list[slot+3];
            }
            ++fieldsTried;
            string result=reference.FullName;
            list[slot]=name;
            list[slot+1]=type;
            list[slot+2]=owner;
            list[slot+3]=result;
            return result;
        }
        private static Thread loader;
        private static MethodInfo idCall,assemblyCall;
        private static int nameHits,asmHits,misses,keyHits;
        private static bool recognized;
        private static string[] names,assemblies,keys,spareKey;
        private static int bufferHits;
        private static int[] identities;
        private static int[] recentSlots;
        private static int recentHits;
        private static string neg;
        private static bool Unmodified(MethodInfo method) =>
            method!=null && !(Harmony.GetPatchInfo(method)?.Owners.Count>0);

        internal static void StartNames(Harmony hook)
        {
            if(loader!=null || typeof(MM).Module.ModuleVersionId!=new Guid("6733e342-b5b5-49bb-a815-373898724469") ||
                typeof(MethodReference).Module.ModuleVersionId!=new Guid("6034b380-a22b-41a5-96c9-dc29d282c0a9"))return;
            try
            {
                var resolver=AccessTools.DeclaredMethod(typeof(MM),"_ResolveReflection",new[]{typeof(Mono.Cecil.MemberReference),typeof(System.Reflection.Module[])});
                assemblyCall=AccessTools.DeclaredMethod(typeof(MM),"GetRuntimeHashedFullName",new[]{typeof(AssemblyNameReference)});
                idCall=AccessTools.DeclaredMethod(typeof(Helpers),"GetID",new[]{typeof(MethodReference),typeof(string),typeof(string),typeof(bool),typeof(bool)});
                if(!Unmodified(resolver) || !Unmodified(assemblyCall) || !Unmodified(idCall) ||
                   !Unmodified(AccessTools.DeclaredMethod(typeof(Helpers),"GetPatchFullName",new[]{typeof(Mono.Cecil.MemberReference)})))return;
                recognized=false;
                hook.Patch(resolver,transpiler:new HarmonyMethod(typeof(StartupHelpers),"ReplaceNameCalls"));
                if(!recognized)return;
                names=new string[4096*8];assemblies=new string[1024*2];identities=new int[1024];keys=new string[16384*4];
                recentSlots=new int[1024];
                BeginFieldNames();
                neg=CultureInfo.CurrentCulture.NumberFormat.NegativeSign;
                loader=Thread.CurrentThread;
                InstallDiscovery(hook);
                InstallEmitter(hook);
            }
            catch(Exception){EndNames();}
        }
        internal static string WithStats(string summary) =>
            summary+" signatureHits="+nameHits+" assemblyHits="+asmHits+" learned="+misses+" lookupKeyHits="+keyHits+
            " methodLists="+methodHits+" emptyAttributes="+emptyHits+" discovery="+discoveryState+" buffers="+bufferHits+
            " typedEmits="+typedEmits+" recentKeyHits="+recentHits+" fieldKeys="+fieldsFound+" fieldMisses="+fieldsTried;
        internal static void EndNames()
        {
            fieldNames=null;accessors=null;
            loader=null;names=null;assemblies=null;identities=null;keys=null;spareKey=null;recentSlots=null;
            ForgetDiscovery();
        }
        private static IEnumerable<CodeInstruction> ReplaceNameCalls(IEnumerable<CodeInstruction> instructions)
        {
            var code=new List<CodeInstruction>(instructions);
            int ids=0,asm=0,joins=0;
            var concat=typeof(string).GetMethod("Concat",new[]{typeof(string[])});
            foreach(var ins in code){
                if(ins.opcode!=Op.Call)continue;
                if(Equals(ins.operand,idCall))ids++;
                if(Equals(ins.operand,assemblyCall))asm++;
                if(Equals(ins.operand,concat))joins++;
            }
            var full=typeof(Mono.Cecil.MemberReference).GetProperty("FullName").GetMethod;
            var fieldSite=code.FindIndex(op=>op.opcode==Op.Callvirt && Equals(op.operand,full));
            if(fieldSite==37 && code[fieldSite-1].opcode==Op.Ldfld && code[fieldSite-1].operand is FieldInfo source &&
               source.Name=="mref" && source.FieldType==typeof(Mono.Cecil.MemberReference) && code[fieldSite].blocks.Count==0)
            {
                code[fieldSite].opcode=Op.Call;
                code[fieldSite].operand=AccessTools.DeclaredMethod(typeof(StartupHelpers),nameof(FieldText));
            }
            // The second ID lookup omits the declaring type and stays on the original path.
            recognized=ids==2 && asm==3 && joins==1;
            if(!recognized){EndNames();return code;}
            var id=AccessTools.DeclaredMethod(typeof(StartupHelpers),"MethodText");
            var name=AccessTools.DeclaredMethod(typeof(StartupHelpers),"AssemblyText");
            var join=AccessTools.DeclaredMethod(typeof(StartupHelpers),"JoinKey");
            // Pinned resolver uses a fresh, non-escaping five-element array.
            // Require exactly five writes and an immediate Concat consumer.
            for(int i=1;i<code.Count;i++){
                if(code[i].opcode!=Op.Newarr || !Equals(code[i].operand,typeof(string)) ||
                   code[i-1].opcode!=Op.Ldc_I4_5)continue;
                int writes=0;
                for(int j=i+1;j<code.Count && j<=i+40;j++){
                    var step=code[j];
                    if(step.opcode==Op.Call && Equals(step.operand,concat)){
                        if(writes==5){
                            code[i].opcode=Op.Call;
                            code[i].operand=AccessTools.DeclaredMethod(typeof(StartupHelpers),"TakeKey");
                            join=AccessTools.DeclaredMethod(typeof(StartupHelpers),"UseKey");
                        }
                        break;
                    }
                    if(step.opcode==Op.Stelem_Ref){writes++;continue;}
                    var op=step.opcode;
                    if(op!=Op.Dup && op!=Op.Pop && op!=Op.Ldstr && op!=Op.Ldloc_0 && op!=Op.Ldloc_2 &&
                       op!=Op.Ldfld && op!=Op.Brtrue && op!=Op.Brtrue_S && op!=Op.Ldc_I4_0 && op!=Op.Ldc_I4_1 &&
                       op!=Op.Ldc_I4_2 && op!=Op.Ldc_I4_3 && op!=Op.Ldc_I4_4)break;
                }
                break;
            }
            foreach(var ins in code){
                if(ins.opcode!=Op.Call)continue;
                if(Equals(ins.operand,idCall))ins.operand=id;
                else if(Equals(ins.operand,assemblyCall))ins.operand=name;
                else if(Equals(ins.operand,concat))ins.operand=join;
            }
            return code;
        }
        internal static string[] TakeKey(int size)
        {
            if(size!=5 || loader!=Thread.CurrentThread || spareKey==null)return new string[size];
            var parts=spareKey;spareKey=null;bufferHits++;return parts;
        }
        internal static string UseKey(string[] parts)
        {
            var result=JoinKey(parts);
            if(loader==Thread.CurrentThread && parts.Length==5)spareKey=parts;
            return result;
        }
        internal static string JoinKey(string[] parts)
        {
            if(loader==null || loader!=Thread.CurrentThread || parts==null || parts.Length!=5 ||
               parts[1]!=" | " || parts[3]!=", " || string.IsNullOrEmpty(parts[0]))return string.Concat(parts);
            // Use a short hint to avoid hashing long repeated signatures. A hint
            // carries no data and all three live components must match exactly.
            string member=parts[0];
            int slot=(member.Length*31 ^ member[member.Length>>1] ^ member[member.Length-1]<<3)&1023;
            int last=recentSlots[slot];
            if(ReferenceEquals(keys[last],member) && keys[last+1]==parts[2] && keys[last+2]==parts[4]){
                recentHits++;keyHits++;
                return keys[last+3];
            }
            // Check a second slot on collisions. An assembly or module change must
            // never be hidden by a matching member name.
            int hash=parts[0].GetHashCode();
            int i=(hash&16383)*4;
            if(keys[i]==parts[0] && keys[i+1]==parts[2] && keys[i+2]==parts[4]){
                recentSlots[slot]=i;
                keyHits++;
                return keys[i+3];
            }
            if(keys[i]!=null){
                i=((hash>>14 ^ (parts[2]?.GetHashCode()??0))&16383)*4;
                if(keys[i]==parts[0] && keys[i+1]==parts[2] && keys[i+2]==parts[4]){
                    recentSlots[slot]=i;
                    keyHits++;
                    return keys[i+3];
                }
            }
            var result=string.Concat(parts);
            recentSlots[slot]=i;
            keys[i]=parts[0];keys[i+1]=parts[2];keys[i+2]=parts[4];keys[i+3]=result;
            return result;
        }
        internal static string AssemblyText(AssemblyNameReference a)
        {
            if(loader==null || loader!=Thread.CurrentThread || a==null ||
               (int)a.HashAlgorithm!=-1 || (a.GetType()!=typeof(AssemblyNameReference) && a.GetType()!=typeof(AssemblyNameDefinition)))
                return MM.GetRuntimeHashedFullName(a);
            var hash=a.Hash;var prefix=MM.AssemblyHashPrefix;
            if(hash==null || hash.Length!=prefix.Length+4)return MM.GetRuntimeHashedFullName(a);
            for(int i=0;i<prefix.Length;i++)if(hash[i]!=prefix[i])return MM.GetRuntimeHashedFullName(a);
            int id=BitConverter.ToInt32(hash,prefix.Length);
            if(id<0 && CultureInfo.CurrentCulture.NumberFormat.NegativeSign!=neg)return MM.GetRuntimeHashedFullName(a);
            string full=a.FullName;
            int slot=(id^(id>>12))&1023;
            if(identities[slot]==id && assemblies[2*slot]==full && assemblies[2*slot+1]!=null){
                asmHits++;return assemblies[2*slot+1];
            }
            string result=MM.GetRuntimeHashedFullName(a);
            identities[slot]=id;assemblies[2*slot]=full;assemblies[2*slot+1]=result;
            return result;
        }
        private static string Plain(TypeReference t)
        {
            return t!=null && t.GetType()==typeof(TypeReference) ? t.FullName : null;
        }
        internal static string MethodText(MethodReference m,string name,string type,bool withType,bool simple)
        {
            if(loader==null || loader!=Thread.CurrentThread || name!=null || type!=null || !withType ||
               simple || m==null || m.GetType()!=typeof(MethodReference) || m.HasGenericParameters)
                return Helpers.GetID(m,name,type,withType,simple);
            var ownerName=Plain(m.DeclaringType);
            var ret=Plain(m.ReturnType);
            int n=m.HasParameters?m.Parameters.Count:0;
            if(n>4 || ownerName==null || ret==null || m.Name==null)
                return Helpers.GetID(m,name,type,withType,simple);
            string a=n>0?Plain(m.Parameters[0].ParameterType):"";
            string b=n>1?Plain(m.Parameters[1].ParameterType):"";
            string c=n>2?Plain(m.Parameters[2].ParameterType):"";
            string d=n>3?Plain(m.Parameters[3].ParameterType):"";
            if((n>0 && string.IsNullOrEmpty(a)) || (n>1 && string.IsNullOrEmpty(b)) ||
               (n>2 && string.IsNullOrEmpty(c)) || (n>3 && string.IsNullOrEmpty(d)))
                return Helpers.GetID(m,name,type,withType,simple);
            int i=((ownerName.GetHashCode()^m.Name.GetHashCode()^n)&4095)*8;
            if(names[i]==m.Name && names[i+1]==ownerName && names[i+2]==ret &&
               names[i+3]==a && names[i+4]==b && names[i+5]==c && names[i+6]==d){
                nameHits++;return names[i+7];
            }
            if(names[i]!=null){
                // Prefer a separate slot for overloads with equal arity.
                i=((i/8 ^ a.GetHashCode() ^ (b.GetHashCode()<<1) ^ ret.GetHashCode())&4095)*8;
                if(names[i]==m.Name && names[i+1]==ownerName && names[i+2]==ret &&
                   names[i+3]==a && names[i+4]==b && names[i+5]==c && names[i+6]==d){
                    nameHits++;return names[i+7];
                }
            }
            var text=Helpers.GetID(m,name,type,withType,simple);
            names[i]=m.Name;names[i+1]=ownerName;names[i+2]=ret;
            names[i+3]=a;names[i+4]=b;names[i+5]=c;names[i+6]=d;names[i+7]=text;
            misses++;
            return text;
        }
    }
}
