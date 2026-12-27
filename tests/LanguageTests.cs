using System;
using System.Linq;
using System.Reflection;
using System.Text;
using Oathforge;
using UnityEngine;

// Minimal doubles for an ordinary offline compiler run. No Unity process or DLLs.
// The production source is compiled without modifications. Only the private
// constructor is used for these tests, since the fake engine's module must fail.
namespace Oathforge
{
    internal static class StartupHelpers
    {
        internal static bool Unmodified(MethodBase m)=>m is MethodInfo method && HarmonyLib.Harmony.GetPatchInfo(method)==null;
    }
}
namespace HarmonyLib
{
    internal sealed class Patches { internal readonly System.Collections.Generic.List<string> Owners=new System.Collections.Generic.List<string>{"other"}; }
    internal static class Harmony
    {
        internal static bool changed;
        internal static Patches GetPatchInfo(MethodInfo m)=>changed?new Patches():null;
    }
}
namespace UnityEngine
{
    internal class Object
    {
        internal int id;
        public int GetInstanceID()=>id;
    }
    internal readonly struct TestView
    {
        internal readonly string data;
        internal readonly bool IsCreated;
        internal TestView(string data,bool valid){this.data=data;IsCreated=valid;}
        internal int Length=>Encoding.UTF8.GetByteCount(data);
    }
    // Use exact content equality to isolate the cache behavior. The actual
    // Unity digest and its cost are checked separately by in-game shadow runs.
    internal readonly struct Hash128
    {
        private readonly string data;
        private Hash128(string value){data=value;}
        internal static Hash128 Compute(TestView v)=>new Hash128(v.data);
        public static bool operator ==(Hash128 a,Hash128 b)=>a.data==b.data;
        public static bool operator !=(Hash128 a,Hash128 b)=>a.data!=b.data;
        public override bool Equals(object o)=>o is Hash128 v && this==v;
        public override int GetHashCode()=>data?.GetHashCode()??0;
    }
    internal sealed class TextAsset : Object
    {
        internal bool valid=true,throwRead,throwView;
        internal string content="Test";
        internal long? overrideLength;
        internal long dataSize=>overrideLength??Encoding.UTF8.GetByteCount(content);
        internal int reads;
        internal TestView GetData<T>()
        {
            if(throwView)throw new InvalidOperationException("view");
            return new TestView(content,valid);
        }
        public string text
        {
            get
            {
                ++reads;
                if(throwRead)throw new FormatException("decode");
                return new string(content.ToCharArray());
            }
        }
    }
}
internal static class TestText
{
    private static int n;
    private static void Check(bool ok)
    {
        if(!ok)throw new Exception("Text check "+(n+1));
        ++n;
    }
    private static TranslationSource Start()
    {
        var methods=new[]{typeof(TextAsset).GetProperty("text").GetGetMethod()};
        return (TranslationSource)Activator.CreateInstance(typeof(TranslationSource),
            BindingFlags.NonPublic|BindingFlags.Instance,null,new object[]{methods},null);
    }
    private static TextAsset New(int id=3)=>new TextAsset{id=id};
    static void Main()
    {
        Check(TranslationSource.Create()==null);
        var c=Start();
        var one=New();
        var hit=c.Read(one);
        Check(hit=="Test" && one.reads==1);
        Check(ReferenceEquals(hit,c.Read(one)) && one.reads==1);
        one.content="Edit";
        var edit=c.Read(one);
        Check(edit=="Edit" && one.reads==2);
        Check(ReferenceEquals(edit,c.Read(one)) && one.reads==2);
        one.content="Runes \u16a0\u16a2\u16a6";
        Check(c.Read(one)==one.content && one.reads==3);
        var two=New();
        two.content=one.content;
        var same=c.Read(two);
        Check(same==one.content && two.reads==1);
        Check(ReferenceEquals(same,c.Read(two)) && two.reads==1);
        c.End();
        Check(c.Read(two)==same && two.reads==2);
        var x=New();
        c=Start();
        c.Read(x);
        HarmonyLib.Harmony.changed=true;
        Check(c.Read(x)==x.content && x.reads==2);
        HarmonyLib.Harmony.changed=false;
        Check(c.Read(x)==x.content && x.reads==3);
        foreach(var length in new long?[]{0,-1,24L*1024*1024+1,6})
        {
            c=Start();
            x=New();
            x.overrideLength=length;
            c.Read(x);c.Read(x);
            Check(x.reads==2);
        }
        x=New(0);c=Start();
        c.Read(x);c.Read(x);Check(x.reads==2);
        x=New();x.valid=false;
        c.Read(x);c.Read(x);Check(x.reads==2);
        x=New();x.throwView=true;
        Check(c.Read(x)==x.content && x.reads==1);
        x.throwView=false;
        c.Read(x);c.Read(x);Check(x.reads==3);
        x=New();c=Start();x.throwRead=true;
        try{c.Read(x);throw new Exception("Swallowed decoder failure");}
        catch(FormatException e){Check(e.Message=="decode" && x.reads==1);}
        try{c.Read(null);throw new Exception("Null dereference missing");}
        catch(NullReferenceException){Check(true);}
        c=Start();
        var live=Enumerable.Range(1,33).Select(New).ToArray();
        var strings=live.Select(t=>c.Read(t)).ToArray();
        for(int i=0;i<33;++i)
        {
            Check(c.Read(live[i])==strings[i]);
            Check(live[i].reads==(i<32?1:2));
        }
        GC.KeepAlive(strings);
        Console.WriteLine("Language reader checks passed "+n);
    }
}
