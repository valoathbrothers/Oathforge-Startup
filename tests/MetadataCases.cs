// Desktop only. Compile together with StartupMetadata.cs and StartupTypes.cs,
// without any BepInEx, Harmony, Unity or game references. No real patch calls.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Oathforge;

internal static class MetadataCases
{
    private const BindingFlags Hidden=BindingFlags.NonPublic|BindingFlags.Instance;
    private const BindingFlags Any=Hidden|BindingFlags.Public;
    private static int passed,calls;
    private static readonly char[] Invalid={'!'};
    private static bool Predicate(char c){++calls;return c==Invalid[0];}
    private static bool Other(char c){return c=='?';}
    private static readonly Func<char,bool> Test=Predicate;
    private static readonly Func<IEnumerable<char>,Func<char,bool>,bool> AnyChar=Enumerable.Any<char>;
    private static MetadataWatch Names(){return MetadataWatch.Validation(AnyChar.Method,Test.Method);}
    private static void Check(bool ok,string name)
    {
        if(!ok)throw new InvalidOperationException(name);
        ++passed;
    }
    private static void Conflict(Func<MetadataWatch> make,MethodBase dependency)
    {
        if(dependency==null)throw new InvalidOperationException("missing required dependency");
        Harmony.Blocked=null;
        var watch=make();
        Check(watch!=null && watch.Clear(),"clear "+dependency);
        Harmony.Blocked=dependency;
        Check(!watch.Clear(),"late conflict "+dependency);
        Check(make()==null,"initial conflict "+dependency);
        Harmony.Blocked=null;
        Check(!watch.Clear(),"permanent rejection "+dependency);
    }
    private static void Coverage()
    {
        var attrKind=Test.Method.GetType();
        var kind=typeof(object).GetType();
        var moduleKind=typeof(object).Module.GetType();
        Func<MetadataWatch> methods=()=>MetadataWatch.Discovery(false,kind);
        Func<MetadataWatch> attrs=()=>MetadataWatch.Discovery(true,attrKind);
        Check(MetadataWatch.Discovery(false,null)==null && MetadataWatch.Discovery(true,null)==null,"null runtime");
        Check(MetadataWatch.Discovery(false,attrKind)==null && MetadataWatch.Discovery(true,kind)==null,"wrong runtime");
        foreach(var site in new[]{typeof(Type),kind}){
            Conflict(methods,site.GetMethod("GetMethods",new[]{typeof(BindingFlags)}));
            Conflict(methods,site.GetMethod("get_Assembly",Type.EmptyTypes));
        }
        foreach(var site in new[]{typeof(MemberInfo),attrKind}){
            Conflict(attrs,site.GetMethod("GetCustomAttributes",new[]{typeof(bool)}));
            Conflict(attrs,site.GetMethod("get_DeclaringType",Type.EmptyTypes));
            Conflict(attrs,site.GetMethod("get_Module",Type.EmptyTypes));
        }
        Conflict(attrs,typeof(ICustomAttributeProvider).GetMethod("GetCustomAttributes",new[]{typeof(bool)}));
        foreach(var site in new[]{typeof(Module),moduleKind})Conflict(attrs,site.GetMethod("get_Assembly",Type.EmptyTypes));
        foreach(var site in new[]{typeof(Assembly),typeof(object).Assembly.GetType()}){
            Conflict(methods,site.GetMethod("get_IsDynamic",Type.EmptyTypes));
            Conflict(attrs,site.GetMethod("get_IsDynamic",Type.EmptyTypes));
        }
        var first=attrs();var second=methods();
        Harmony.Blocked=attrKind.GetMethod("GetCustomAttributes",new[]{typeof(bool)});
        Check(first!=null && !first.Clear() && second!=null && second.Clear(),"attributes retire independently");
        Harmony.Blocked=null;
        first=attrs();second=methods();
        Harmony.Blocked=kind.GetMethod("GetMethods",new[]{typeof(BindingFlags)});
        Check(first!=null && first.Clear() && second!=null && !second.Clear(),"method list retires independently");
        Harmony.Blocked=null;
        var query=new[]{typeof(string),typeof(BindingFlags)};
        var full=new[]{typeof(string),typeof(BindingFlags),typeof(Binder),
            typeof(CallingConventions),typeof(Type[]),typeof(ParameterModifier[])};
        foreach(var t in new[]{typeof(Type),typeof(string).GetType()})
        {
            Conflict(()=>MetadataWatch.Members(true),t.GetMethod("GetField",query));
            Conflict(()=>MetadataWatch.Members(false),t.GetMethod("GetMethod",query));
            Conflict(()=>MetadataWatch.Members(false),t.GetMethod("GetMethodImpl",Any,null,full,null));
            Conflict(()=>MetadataWatch.Members(true),t.GetMethod("get_Assembly",Type.EmptyTypes));
            Conflict(()=>MetadataWatch.Members(false),t.GetMethod("get_ContainsGenericParameters",Type.EmptyTypes));
        }
        foreach(var t in new[]{typeof(Assembly),typeof(string).Assembly.GetType()})
        {
            Conflict(MetadataWatch.Enumeration,t.GetMethod("GetTypes",Type.EmptyTypes));
            Conflict(MetadataWatch.Enumeration,t.GetMethod("get_IsDynamic",Type.EmptyTypes));
            Conflict(MetadataWatch.Enumeration,t.GetMethod("get_ReflectionOnly",Type.EmptyTypes));
            var nested=t.GetMethod("GetTypes",Any,null,new[]{typeof(bool)},null);
            if(nested!=null)Conflict(MetadataWatch.Enumeration,nested);
        }
        Conflict(MetadataWatch.Enumeration,typeof(string).Module.GetType().GetMethod("GetTypes",Type.EmptyTypes));
        Func<IEnumerable<char>,char,bool> contains=Enumerable.Contains<char>;
        Func<IEnumerable<char>,char,IEqualityComparer<char>,bool> compare=Enumerable.Contains<char>;
        foreach(var method in new[]{AnyChar.Method,contains.Method,compare.Method})
        {
            Conflict(Names,method);
            Conflict(Names,method.GetGenericMethodDefinition());
        }
        Conflict(Names,Test.Method);
        var array=typeof(Array).GetMethod("InternalArray__ICollection_Contains",Any);
        if(array!=null){Conflict(Names,array);Conflict(Names,array.MakeGenericMethod(typeof(char)));}
        Conflict(Names,typeof(string).GetMethod("IndexOfAny",new[]{typeof(char[])}));
        Conflict(Names,typeof(string).GetMethod("IndexOfAny",new[]{typeof(char[]),typeof(int),typeof(int)}));
        Check(MetadataWatch.Validation(contains.Method,Test.Method)==null,"unrecognized Any overload");
        Check(MetadataWatch.Validation(AnyChar.Method,null)==null,"missing predicate");
        var live=Names();
        Harmony.Unavailable=true;
        Check(Names()==null && !live.Clear(),"lookup threw");
        Harmony.Unavailable=false;
        Check(!live.Clear(),"lookup never reactivated");
    }

    private static class Example
    {
        public static int Value=42;
        public static int Read(){return Value;}
    }
    private static void Put(string name,object value)
    {
        typeof(StartupMetadata).GetField(name,Hidden).SetValue(StartupMetadata.Active,value);
    }
    private static object Get(string name)
    {
        return typeof(StartupMetadata).GetField(name,Hidden).GetValue(StartupMetadata.Active);
    }
    private static void Exercise()
    {
        using(var subject=new StartupMetadata(null))
        {
            StartupMetadata.Active=subject;
            Put("checkNames",Names());
            Put("predicate",Test.Method);
            Put("readFields",MetadataWatch.Members(true));
            Put("readMethods",MetadataWatch.Members(false));
            Put("readTypes",MetadataWatch.Enumeration());
            var flags=AccessTools.allDeclared;
            var t=typeof(Example);
            var a=t.Assembly;
            var field=StartupMetadata.GetField(t,"Value",flags);
            var method=StartupMetadata.GetMethod(t,"Read",flags);
            Check(field!=null && method!=null,"initial named reads");
            Check(StartupMetadata.GetField(t,"Value",flags)==field && (int)Get("fields")==1,"field hit");
            Check(StartupMetadata.GetMethod(t,"Read",flags)==method && (int)Get("methods")==1,"method hit");
            var copy=StartupMetadata.ReadTypes(a);
            copy[0]=null;
            Check(StartupMetadata.ReadTypes(a)[0]!=null,"fresh type array");
            var cache=(StartupTypes)Get("types");
            Check(cache.Summary.Contains("typeHits=1 "),"type hit");
            Check(StartupMetadata.AnyInvalid("a!",Test,Invalid) && calls==0,"validated shortcut");
            Invalid[0]='?';
            Check(StartupMetadata.AnyInvalid("a?",Test,Invalid) && calls==0,"live array");
            Invalid[0]='!';
            Check(StartupMetadata.AnyInvalid("?",Other,Invalid),"foreign predicate");
            Harmony.Blocked=AnyChar.Method.GetGenericMethodDefinition();
            Check(StartupMetadata.AnyInvalid("ab!",Test,Invalid) && calls==3,"real predicate order");
            Harmony.Blocked=null;
            Check(!StartupMetadata.AnyInvalid("xx",Test,Invalid) && calls==5,"retired validator");
            Harmony.Blocked=typeof(string).GetType().GetMethod("GetField",new[]{typeof(string),typeof(BindingFlags)});
            Check(StartupMetadata.GetField(t,"Value",flags)==field && (int)Get("fields")==1,"late field");
            Check(StartupMetadata.GetMethod(t,"Read",flags)==method && (int)Get("methods")==2,"independent method");
            Harmony.Blocked=typeof(string).Assembly.GetType().GetMethod("GetTypes",Type.EmptyTypes);
            var before=cache.Summary;
            Check(StartupMetadata.ReadTypes(a).SequenceEqual(a.GetTypes()) && cache.Summary==before,"late enumeration");
            Harmony.Blocked=null;
            Check(StartupMetadata.GetField(t,"Value",flags)==field && (int)Get("fields")==1,"retired field");
            Check(StartupMetadata.ReadTypes(a).Length>0 && cache.Summary==before,"retired enumeration");
            Harmony.Unavailable=true;
            Check(StartupMetadata.GetMethod(t,"Read",flags)==method && (int)Get("methods")==2,"method check failed");
            Harmony.Unavailable=false;
            Check(StartupMetadata.GetMethod(t,"Read",flags)==method && (int)Get("methods")==2,"retired method");
            bool threw=false;
            try{StartupMetadata.GetMethod(t,null,flags);}
            catch(ArgumentNullException){threw=true;}
            Check(threw,"preserve original exception");
        }
        Check(StartupMetadata.Active==null,"disposed");
    }
    public static int Main()
    {
        try{Coverage();Exercise();Console.WriteLine("Metadata checks passed "+passed);return 0;}
        catch(Exception e){Console.Error.WriteLine(e);return 1;}
    }
}

// An empty retained record represents even the least restrictive conflict.
// The offline harness has no patch engine or executable game integration.
namespace HarmonyLib
{
    internal sealed class Record {internal readonly List<string> Owners=new List<string>();}
    internal sealed class Harmony
    {
        internal static MethodBase Blocked;
        internal static bool Unavailable;
        internal static Record GetPatchInfo(MethodBase method)
        {
            if(Unavailable)throw new InvalidOperationException("patch table unavailable");
            return Equals(method,Blocked)?new Record():null;
        }
        internal Harmony(string id){throw new NotSupportedException();}
        internal void Patch(MethodBase m,HarmonyMethod transpiler){throw new NotSupportedException();}
        internal void UnpatchSelf(){throw new NotSupportedException();}
    }
    internal sealed class HarmonyMethod {internal HarmonyMethod(Type t,string name){}}
    internal static class AccessTools
    {
        internal const BindingFlags allDeclared=BindingFlags.Public|BindingFlags.NonPublic|
            BindingFlags.Static|BindingFlags.Instance|BindingFlags.DeclaredOnly;
        internal static FieldInfo DeclaredField(Type t,string name){return t.GetField(name,allDeclared);}
        internal static MethodInfo DeclaredMethod(Type t,string name,Type[] args=null)
        {return args==null?t.GetMethod(name,allDeclared):t.GetMethod(name,allDeclared,null,args,null);}
    }
    internal sealed class CodeInstruction
    {
        internal OpCode opcode;
        internal object operand;
        internal readonly List<Label> labels=new List<Label>();
        internal readonly List<object> blocks=new List<object>();
        internal CodeInstruction(OpCode op,object value){opcode=op;operand=value;}
        internal bool Calls(MethodInfo method){return Equals(operand,method);}
    }
}
namespace BepInEx.Configuration {internal sealed class ConfigDefinition{} internal sealed class ConfigDescription{}}
namespace BepInEx.Logging
{
    internal sealed class ManualLogSource {internal void LogInfo(string s){} internal void LogWarning(string s){}}
}
namespace UnityEngine {internal sealed class WaitForSecondsRealtime {internal WaitForSecondsRealtime(float s){}}}
namespace Oathforge
{
    internal sealed class PatchEmission
    {
        internal static PatchEmission Install(Harmony h){throw new NotSupportedException();}
        internal void Recheck(){}
        internal void Stop(){}
        internal string Summary=>"";
    }
    internal sealed class TranslationJson {internal void Release(){}}
    internal static class StartupHelpers {internal static void CheckEmitter(){}}
}
