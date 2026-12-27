using System;
using System.IO;
using System.Reflection;

// Open only the three reviewed DLLs as input streams. No mod code executes.
static class ExpandedBundles
{
    const BindingFlags All=BindingFlags.Static|BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
    static void Check(bool value,string detail){if(!value)throw new InvalidOperationException(detail);}
    static void Inspect(object entry,string path,bool expected,string label)
    {
        using(var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read))
        {
            var method=entry.GetType().GetMethod("Locate",All);
            bool suite=method.GetParameters().Length==2;
            var args=suite?new object[]{stream,null}:new object[]{stream};
            long offset=(long)method.Invoke(entry,args);
            Check(expected?offset>0:offset==-1,label+" resource identity: "+offset);
            if(!expected)return;
            if(suite)Check((string)args[1]==label,label+" name");
            int bytes=(int)entry.GetType().GetField(suite?"Bytes":"Size",All).GetValue(entry);
            Check(offset+bytes<=stream.Length,label+" range");
            stream.Position=offset;
            using(var bin=new BinaryReader(stream,System.Text.Encoding.UTF8,true))
                Check(new string(bin.ReadChars(7))=="UnityFS",label+" Unity header");
            stream.Position=1;
            Check((long)method.Invoke(entry,args)==-1,label+" wrong starting position");
            Console.WriteLine(label+" checked "+bytes+" bytes at "+offset);
        }
    }
    static void Main(string[] args)
    {
        var cecil=Assembly.LoadFrom(Path.Combine(args[1],"Mono.Cecil.dll"));
        var loader=Assembly.LoadFrom(Path.Combine(args[1],"BepInEx.dll"));
        AppDomain.CurrentDomain.AssemblyResolve+=(s,e)=>e.Name==cecil.FullName?cecil:e.Name==loader.FullName?loader:null;
        var lib=Assembly.LoadFrom(args[0]);
        var entries=lib.GetType("Oathforge.SuiteEntry",true);
        var old=entries.GetField("ValheimArmory",All).GetValue(null);
        var current=entries.GetField("Armory139",All).GetValue(null);
        Inspect(current,args[2],true,"vabundle");
        Inspect(old,args[2],false,"older armory");
        var plans=lib.GetType("Oathforge.ReadGroup",true);
        var chosen=plans.GetField("Vessels604",All).GetValue(null);
        var reads=(Array)plans.GetField("Reads",All).GetValue(chosen);
        var rejected=(Array)plans.GetField("Reads",All).GetValue(plans.GetField("Boats",All).GetValue(null));
        Check(reads.Length==2,"one vendor and one vessel");
        Inspect(reads.GetValue(0),args[3],true,"vendornpc");
        Inspect(reads.GetValue(1),args[4],true,"valheim-vehicles");
        Inspect(reads.GetValue(1),args[2],false,"wrong file");
        Inspect(rejected.GetValue(1),args[4],false,"older loader");
        Check((bool)reads.GetValue(1).GetType().GetProperty("RetainedVehicle",All).GetValue(reads.GetValue(1)),"retained stream");
    }
}
