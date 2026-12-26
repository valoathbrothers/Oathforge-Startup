using System;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Security.Cryptography;
using System.Text;
using HarmonyLib;

namespace Oathforge
{
    // Permit an unlisted assembly only for the same compiled helper, including
    // its eight selectors. Normalize the plugin namespace and metadata tokens,
    // never the loop, call signatures, branch destinations or captured fields.
    internal static class MenuPattern
    {
        private static string TypeName(Type type,Type owner)
        {
            if(type==owner)return "owner";
            if(type.IsArray)return TypeName(type.GetElementType(),owner)+"[]";
            if(type.IsByRef)return TypeName(type.GetElementType(),owner)+"&";
            if(type.IsGenericType)return type.GetGenericTypeDefinition().FullName+"<"+
                string.Join(",",type.GetGenericArguments().Select(x=>TypeName(x,owner)))+">";
            if(type.DeclaringType==owner)return "owner+"+type.Name;
            return type.FullName ?? type.Name;
        }
        private static void Append(StringBuilder text,MethodInfo method,Type owner,bool selectors)
        {
            if(Harmony.GetPatchInfo(method)?.Owners.Count>0)throw new NotSupportedException();
            var ops=PatchProcessor.GetOriginalInstructions(method);
            int count=0;
            foreach(var op in ops)
            {
                text.Append(op.opcode.Name).Append(':');
                if(op.operand is MemberInfo m)
                {
                    text.Append(TypeName(m.DeclaringType,owner)).Append('.').Append(m.Name);
                    if(m is FieldInfo field)text.Append(TypeName(field.FieldType,owner));
                    if(m is MethodBase call)
                    {
                        foreach(var p in call.GetParameters())text.Append('/').Append(TypeName(p.ParameterType,owner));
                        if(call is MethodInfo f)text.Append("=>").Append(TypeName(f.ReturnType,owner));
                    }
                    if(op.opcode==OpCodes.Ldftn)
                    {
                        if(!selectors || m.DeclaringType.DeclaringType!=owner)throw new NotSupportedException();
                        Append(text,(MethodInfo)m,owner,false);
                        count++;
                    }
                }
                else if(op.operand is Label label)
                    text.Append(ops.FindIndex(x=>x.labels.Contains(label)));
                else if(op.operand is LocalBuilder slot)text.Append(slot.LocalIndex);
                else if(op.operand!=null)throw new NotSupportedException();
                text.Append(';');
            }
            if(selectors && count!=8)throw new NotSupportedException();
        }
        internal static string Fingerprint(MethodInfo method)
        {
            var text=new StringBuilder();
            Append(text,method,method.DeclaringType,true);
            using(var hash=SHA256.Create())
                return BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(text.ToString()))).Replace("-","");
        }
        internal static bool Matches(MethodInfo method)
        {
            try
            {
                var key=Fingerprint(method);
                return key=="4E8D0008C6CE19E5E789B5F70F4EB18ABABE7D4D99BF63CC0C23952745CE1CFB" ||
                       key=="3A7180AE8622F32667A8F3EA5B013C6014B3B6F800C9C911410B5AB05256901D";
            }
            catch(Exception){ return false; }
        }
    }
}
