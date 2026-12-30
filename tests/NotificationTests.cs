using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using BepInEx.Configuration;
using HarmonyLib;
using Oathforge;
using Handler=System.EventHandler<BepInEx.Configuration.SettingChangedEventArgs>;

internal static class NotificationTests
{
    static void Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve+=(sender,a)=>{
            var file=Path.Combine(args[0],new AssemblyName(a.Name).Name+".dll");
            return File.Exists(file)?Assembly.LoadFrom(file):null;
        };
        TestBody.Run(Assembly.LoadFrom(args[1]));
    }
}
internal static class TestBody
{
    private static int checks;
    private const BindingFlags Hidden=BindingFlags.NonPublic|BindingFlags.Static|BindingFlags.Instance;
    private static void Check(bool ok,string label)
    {
        if(!ok)throw new Exception(label);
        ++checks;
    }
    private static string Exercise(bool optimized)
    {
        var trace=new List<string>();
        var sender=new object();
        var args=new SettingChangedEventArgs(null);
        var nesting=0;
        Handler listeners=null;
        Action<Delegate[]> run=items=>{
            using(var iterator=optimized?(IEnumerator<Handler>)new NotificationCursor(items):items.Cast<Handler>().GetEnumerator())
            {
                while(iterator.MoveNext())
                {
                    var handler=iterator.Current;
                    try {handler(sender,args);}
                    catch(ArithmeticException){trace.Add("caught");}
                }
            }
        };
        Handler last=(s,a)=>{trace.Add("last");};
        Handler late=(s,a)=>{trace.Add("new");};
        listeners+=(s,a)=>{
            Check(ReferenceEquals(s,sender) && ReferenceEquals(a,args),"Argument identity");
            trace.Add("first");
            if(nesting!=0)return;
            ++nesting;
            listeners-=last;
            listeners+=late;
            run(listeners.GetInvocationList());
            --nesting;
        };
        listeners+=(s,a)=>{trace.Add("throws");throw new ArithmeticException();};
        listeners+=last;
        listeners+=last;
        run(listeners.GetInvocationList());
        return string.Join("-",trace);
    }
    private static void Shape()
    {
        var field=typeof(MenuNotifications).GetField("active",Hidden);
        var body=Enumerable.Range(0,49).Select(i=>new CodeInstruction(OpCodes.Nop)).ToList();
        body[21]=new CodeInstruction(OpCodes.Callvirt,typeof(Delegate).GetMethod("GetInvocationList"));
        body[22]=new CodeInstruction(OpCodes.Call,typeof(Enumerable).GetMethod("Cast").MakeGenericMethod(typeof(Handler)));
        body[23]=new CodeInstruction(OpCodes.Callvirt,typeof(IEnumerable<Handler>).GetMethod("GetEnumerator"));
        body[24]=new CodeInstruction(OpCodes.Stloc_2);
        body[26]=new CodeInstruction(OpCodes.Ldloc_2);
        body[32]=new CodeInstruction(OpCodes.Callvirt,typeof(Handler).GetMethod("Invoke"));
        body[39]=new CodeInstruction(OpCodes.Ldloc_2);
        body[40]=new CodeInstruction(OpCodes.Callvirt,typeof(IEnumerator).GetMethod("MoveNext"));
        body[45]=new CodeInstruction(OpCodes.Ldloc_2);
        body[46]=new CodeInstruction(OpCodes.Callvirt,typeof(IDisposable).GetMethod("Dispose"));
        body[47]=new CodeInstruction(OpCodes.Endfinally);
        foreach(int i in new[]{21,22,23,24,26,32,39,40,45,46,47})
        {
            var changed=new List<CodeInstruction>(body);
            changed[i]=new CodeInstruction(OpCodes.Nop);
            field.SetValue(null,new MenuNotifications());
            var original=changed.ToArray();
            MenuNotifications.Rewrite(changed);
            Check(changed.SequenceEqual(original),"Changed shape "+i);
        }
        var before=body.ToArray();
        field.SetValue(null,new MenuNotifications());
        MenuNotifications.Rewrite(body);
        Check(body.Count==49 && body[22].opcode==OpCodes.Ldarg_0 && body[23].opcode==OpCodes.Call,"Pinned call sites");
        for(int i=0;i<49;i++)if(i!=22 && i!=23)
            Check(ReferenceEquals(before[i],body[i]),"Original instructions "+i);
        var later=before.ToList();
        MenuNotifications.Rewrite(later);
        Check(later.SequenceEqual(before) && field.GetValue(null)==null,"Later transpiler");
    }
    private static void Audit(Assembly lab)
    {
        var m=typeof(ConfigFile).GetMethod("OnSettingChanged",Hidden);
        var original=PatchProcessor.GetOriginalInstructions(m);
        var control=lab.GetType("Oathforge.MenuNotifications",true);
        var state=Activator.CreateInstance(control,true);
        control.GetField("active",Hidden).SetValue(null,state);
        var rewrite=lab.GetType("Oathforge.ConstructorSaves",true).GetMethod("Rewrite",Hidden);
        var result=((IEnumerable<CodeInstruction>)rewrite.Invoke(null,new object[]{original})).ToList();
        Check(original.Count==48 && result.Count==49 && (bool)control.GetField("matched",Hidden).GetValue(state),
            "Matched BepInEx event body");
        Check(result[21].Calls(typeof(Delegate).GetMethod("GetInvocationList")) &&
              result[22].opcode==OpCodes.Ldarg_0 && result[23].Calls(control.GetMethod("Select",Hidden)) &&
              result[32].Calls(typeof(Handler).GetMethod("Invoke")) && ((MethodBase)result[37].operand).Name=="Log" &&
              result[46].Calls(typeof(IDisposable).GetMethod("Dispose")) && result[47].opcode==OpCodes.Endfinally,
              "Original snapshot, handler call, log and finally");
        control.GetField("active",Hidden).SetValue(null,null);
    }
    private static void Owners()
    {
        Action<string,string,string> verify=(id,ver,guid)=>{
            var module=new Guid(guid);
            var version=new Version(ver);
            Check(MenuNotifications.Supported(id,version,module),"Supported "+id);
            Check(!MenuNotifications.Supported(id+"X",version,module),"Foreign plugin "+id);
            Check(!MenuNotifications.Supported(id,version,Guid.Empty),"Rebuilt "+id);
            Check(!MenuNotifications.Supported(id,new Version(version.Major,version.Minor,version.Build+1),module),"New version "+id);
            Check(!MenuNotifications.Supported(id,null,module),"Missing metadata "+id);
        };
        verify("southsil.SouthsilArmor","3.2.3","c5f0e9ab-5438-4fd2-9d7f-ac8e2f189ecf");
        verify("Therzie.Warfare","2.0.0","b3e58d0e-1f6e-412c-b864-f5da61480617");
        verify("Therzie.Warfare","2.0.1","e7da2730-8720-47e5-af4e-cf036bb50840");
        verify("Therzie.Warfare","2.0.4","a679d15d-c97d-43a7-9708-ec695eae5b26");
        verify("MidnightsFX.ValheimArmory","1.39.1","6bf896db-f4ae-4380-a577-ceeb9ac7a80f");
        verify("MidnightsFX.ValheimArmory","1.39.0","6f939046-48d9-4986-89a7-bad7d4aa2630");
        verify("MidnightsFX.ValheimArmory","1.38.1","4e348304-4e74-4705-be94-88c5a2565ff5");
        verify("blacks7ar.MagicPlugin","2.2.2","54162f35-ce8b-4fc7-9051-df9e944991b0");
    }
    private static void Discovery()
    {
        const string id="Example.Unlisted",root=@"C:\game\config",plugins=@"C:\game\plugins";
        const string cfg=@"C:\game\config\Example.Unlisted.cfg",dll=@"C:\game\plugins\Team\Plugin.dll";
        var module=Guid.NewGuid();
        bool Accept(string owner=id,string path=cfg,string location=dll,string binary=dll) =>
            MenuNotifications.SameOwner(id,owner,new Version(4,1,2),module,root,path,location,binary,plugins);
        Check(Accept(),"Unlisted owner");
        Check(!Accept(owner:id+".Compat") && !Accept(path:cfg+".old"),"Unrelated owner or file");
        Check(!Accept(location:dll+".other") && !Accept(binary:@"C:\game\other\Plugin.dll"),"Wrong module");
        Check(!Accept(location:@"C:\game\plugins\..\Plugin.dll",binary:@"C:\game\plugins\..\Plugin.dll"),"Traversal");
        Check(!MenuNotifications.SameOwner(id,id,null,module,root,cfg,dll,dll,plugins) &&
              !MenuNotifications.SameOwner(id,id,new Version(4,1),Guid.Empty,root,cfg,dll,dll,plugins),"Missing identity");
        Check(!MenuNotifications.SameOwner("RtDFamily","RtDFamily",new Version(4,1),module,root,
            Path.Combine(root,"RtDFamily.cfg"),dll,dll,plugins),"Restricted family");

        var t=typeof(MenuNotifications);
        var state=new MenuNotifications();
        var file=(ConfigFile)FormatterServices.GetUninitializedObject(typeof(ConfigFile));
        var other=(ConfigFile)FormatterServices.GetUninitializedObject(typeof(ConfigFile));
        var pick=(Func<Delegate[],ConfigFile,IEnumerator<Handler>>)Delegate.CreateDelegate(
            typeof(Func<Delegate[],ConfigFile,IEnumerator<Handler>>),t.GetMethod("Select",Hidden));
        int probes=0;
        Handler h=(s,a)=>{};
        var items=Enumerable.Repeat((Delegate)h,64).ToArray();
        t.GetField("active",Hidden).SetValue(null,state);
        t.GetField("matched",Hidden).SetValue(state,true);
        MenuNotifications.Enable();
        t.GetField("discover",Hidden).SetValue(state,(Func<ConfigFile,bool>)(f=>{
            ++probes;
            if(!ReferenceEquals(f,file))throw new IOException();
            return true;
        }));
        Check(!(pick(items.Take(63).ToArray(),file) is NotificationCursor) && probes==0,"Threshold before lookup");
        for(int i=0;i<2;i++)
        {
            using(var iter=pick(items,file))Check(iter is NotificationCursor,"New plugin recognized");
            using(var iter=pick(items,other))Check(!(iter is NotificationCursor),"Lookup failed safely");
        }
        Check(probes==2 && MenuNotifications.Stop()==" notifications=2 listeners=128 recognizedFiles=1 recognizedEvents=2",
            "Single lookup per file and correct counts");
        using(var iter=pick(items,file))Check(!(iter is NotificationCursor),"No discovery beyond menu");
        state=new MenuNotifications();
        t.GetField("active",Hidden).SetValue(null,state);
        t.GetField("matched",Hidden).SetValue(state,true);
        MenuNotifications.Enable();
        using(var iter=pick(items,file))Check(!(iter is NotificationCursor),"Adaptive disabled");
        probes=0;
        t.GetField("discover",Hidden).SetValue(state,(Func<ConfigFile,bool>)(f=>{
            ++probes;
            return ReferenceEquals(f,file);
        }));
        bool ordinary=false;
        var worker=new System.Threading.Thread(()=>{
            using(var iter=pick(items,file))ordinary=!(iter is NotificationCursor);
        });
        worker.Start();
        Check(worker.Join(5000) && ordinary && probes==0,"Discovery belongs to the original thread");
        using(var outer=pick(items,file))
        using(var inner=pick(items,other))
            Check(outer is NotificationCursor && !(inner is NotificationCursor) && probes==1,"No nested discovery");
        for(int i=0;i<128;++i)
        {
            var unknown=(ConfigFile)FormatterServices.GetUninitializedObject(typeof(ConfigFile));
            using(var iter=pick(items,unknown))Check(!(iter is NotificationCursor),"Unrelated file "+i);
        }
        using(var iter=pick(items,file))Check(iter is NotificationCursor,"Original file after saturation");
        Check(probes==128 && MenuNotifications.Stop()==" notifications=2 listeners=128 recognizedFiles=1 recognizedEvents=2",
            "One bounded discovery set for both accepted and declined owners");
    }
    private static void Scope()
    {
        var t=typeof(MenuNotifications);
        var active=t.GetField("active",Hidden);
        var state=new MenuNotifications();
        var file=(ConfigFile)FormatterServices.GetUninitializedObject(typeof(ConfigFile));
        var other=(ConfigFile)FormatterServices.GetUninitializedObject(typeof(ConfigFile));
        ((List<ConfigFile>)t.GetField("files",Hidden).GetValue(state)).Add(file);
        var pick=(Func<Delegate[],ConfigFile,IEnumerator<Handler>>)Delegate.CreateDelegate(
            typeof(Func<Delegate[],ConfigFile,IEnumerator<Handler>>),t.GetMethod("Select",Hidden));
        int calls=0;
        Handler listener=(s,a)=>{calls++;};
        var items=Enumerable.Repeat((Delegate)listener,64).ToArray();
        active.SetValue(null,state);
        Check(!(pick(items,file) is NotificationCursor),"Not enabled");
        t.GetField("matched",Hidden).SetValue(state,true);
        MenuNotifications.Enable();
        var guard=t.GetField("castUnchanged",Hidden);
        int probes=0;
        guard.SetValue(state,(Func<bool>)(()=>{++probes;return true;}));
        Check(!(pick(items,other) is NotificationCursor),"Second instance");
        Check(!(pick(items.Take(63).ToArray(),file) is NotificationCursor),"Small snapshot");
        Check(!(pick(items.Cast<Handler>().ToArray(),file) is NotificationCursor),"Typed array");
        using(var cursor=pick(items,file))
        {
            Check(cursor is NotificationCursor,"Original file");
            Check(!(pick(items,file) is NotificationCursor),"Nested event");
            while(cursor.MoveNext())cursor.Current(null,null);
        }
        Check(calls==items.Length && probes==1,"Exactly one check per eligible snapshot");
        using(var cursor=pick(items,file))Check(cursor is NotificationCursor,"Release on dispose");
        Check(probes==2,"No checks per listener or nested event");
        Check(MenuNotifications.Stop()==" notifications=2 listeners=128","Counts");
        Check(!(pick(items,file) is NotificationCursor),"After release");
        foreach(bool throws in new[]{false,true})
        {
            active.SetValue(null,state);
            int seen=0;
            guard.SetValue(state,(Func<bool>)(()=>{
                if(++seen==1)return true;
                if(throws)throw new NotSupportedException();
                return false;
            }));
            using(var first=pick(items,file))Check(first is NotificationCursor,"Before a late Cast patch");
            using(var fallback=pick(items,file))
            {
                Check(!(fallback is NotificationCursor),"Conflict or ownership query failure");
                int count=0;
                while(fallback.MoveNext()){++count;Check(fallback.Current==listener,"Fallback order");}
                Check(count==items.Length,"Complete fallback snapshot");
            }
            using(var later=pick(items,file))
                Check(!(later is NotificationCursor) && active.GetValue(null)==null && seen==2,"Permanent retirement");
        }
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void Run(Assembly lab)
    {
        Audit(lab);
        Shape();
        Owners();
        Discovery();
        Scope();
        string normal=Exercise(false),cursor=Exercise(true);
        Check(normal==cursor && cursor=="first-first-throws-caught-last-new-throws-caught-last-last","Snapshot order");
        Handler listener=(s,a)=>{};
        using(var invalid=new NotificationCursor(new Delegate[]{listener,(Action)(()=>{})}))
        {
            Check(invalid.MoveNext() && ReferenceEquals(invalid.Current,listener),"Valid prefix");
            try {invalid.MoveNext();throw new Exception("Invalid input");}
            catch(InvalidCastException){++checks;}
        }
        Console.WriteLine("Notification checks passed "+checks);
    }
}
