// Standalone, offline. Synthetic Harmony metadata and synthetic method bodies
// only. Never patch a method or invoke a game or mod callback.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;

internal static class AssetGuardTests
{
    static int Main(string[] args)
    {
        if(args.Length!=3){Console.Error.WriteLine("Expected startup DLL, core directory, managed directory");return 2;}
        AppDomain.CurrentDomain.AssemblyResolve+=(sender,ev)=>{
            string name=new AssemblyName(ev.Name).Name+".dll";
            foreach(string root in new[]{args[1],args[2]}){
                string path=Path.Combine(root,name);
                if(File.Exists(path))return Assembly.LoadFrom(path);
            }
            return null;
        };
        try{AssetGuardCases.Run(Assembly.LoadFrom(args[0]));return 0;}
        catch(Exception e){Console.Error.WriteLine(e);return 1;}
    }
}

internal static class AssetGuardCases
{
    private const BindingFlags Static=BindingFlags.NonPublic|BindingFlags.Static;
    private const BindingFlags Instance=BindingFlags.NonPublic|BindingFlags.Instance;
    private static int checks;
    private static Type guard,rows,menu;
    private static void Check(bool value,string name)
    {
        ++checks;
        if(!value)throw new InvalidOperationException(name);
    }
    private static object Invoke(string method,params object[] values)
    {
        return guard.GetMethod(method,Static).Invoke(null,values);
    }
    private static MethodInfo Local(string name){return typeof(AssetGuardCases).GetMethod(name,Static);}
    private static void SimulatedSelector(){}
    private static void SimulatedRead(){}
    private static void SimulatedHoldReference(){}
    private static T SyntheticGeneric<T>(T value){return value;}
    private static bool Clean(MethodBase m){return true;}
    private static bool Broken(MethodBase m){throw new InvalidOperationException("unavailable patch table");}

    private static void Owners(Type owner,string id,string method)
    {
        MethodInfo expected=owner.GetMethod(method,Static);
        var empty=new Patch[0];
        Patch Hook(MethodInfo call,string name,int priority=400,bool wrap=false,string[] before=null,string[] after=null)
            => new Patch(call,0,name,priority,before??new string[0],after??new string[0],false,wrap,null);
        bool Own(Patches info,bool installing=false)=>(bool)Invoke("Own",info,id,expected,installing);
        var one=Hook(expected,id);
        var other=Hook(Local(nameof(SimulatedSelector)),id);
        var valid=new Patches(empty,empty,new[]{one},empty,empty);
        var clear=new Patches(empty,empty,empty,empty,empty);
        Check(Own(null,true) && Own(clear,true) && !Own(null) && !Own(clear),method+" install versus use");
        Check(Own(valid,true) && Own(valid),method+" sole verified owner");
        foreach(var bad in new[]{
            new Patches(new[]{other},empty,new[]{one},empty,empty),
            new Patches(empty,new[]{other},new[]{one},empty,empty),
            new Patches(empty,empty,new[]{one},new[]{other},empty),
            new Patches(empty,empty,new[]{one},empty,new[]{other}),
            new Patches(empty,empty,empty,empty,new[]{other}),
            new Patches(empty,empty,new[]{one,other},empty,empty),
            new Patches(empty,empty,new[]{other},empty,empty),
            new Patches(empty,empty,new[]{Hook(expected,"foreign")},empty,empty),
            new Patches(empty,empty,new[]{Hook(expected,id,500)},empty,empty),
            new Patches(empty,empty,new[]{Hook(expected,id,400,true)},empty,empty),
            new Patches(empty,empty,new[]{Hook(expected,id,400,false,new[]{"other"})},empty,empty),
            new Patches(empty,empty,new[]{Hook(expected,id,400,false,null,new[]{"other"})},empty,empty)
        })Check(!Own(bad) && !Own(bad,true),method+" extra or substituted owner");
    }

    private sealed class Holder { internal Captured captured; }
    private struct Captured { internal Key originalID; }
    private struct Key
    {
        internal bool valid;
        internal bool IsValid { get { trace+="V";return valid; } }
    }
    private static readonly MethodInfo getter=typeof(Key).GetProperty("IsValid",Instance).GetGetMethod(true);
    private static bool throwLookup;
    private static string trace;
    private static MethodBase[] inputs;
    private static Func<MethodBase,bool> clear;
    private static bool Eligible(){return (bool)Invoke("Clear",inputs,clear);}
    private static void Lookup()
    {
        trace+="L";
        if(throwLookup)throw new ApplicationException("synthetic lookup failure");
    }
    private static void Find(bool hasID){if(hasID)Lookup();}
    private static void Emit(ILGenerator il,CodeInstruction op)
    {
        foreach(var label in op.labels)il.MarkLabel(label);
        if(op.operand==null)il.Emit(op.opcode);
        else if(op.operand is MethodInfo m)il.Emit(op.opcode,m);
        else if(op.operand is FieldInfo f)il.Emit(op.opcode,f);
        else if(op.operand is LocalBuilder local)il.Emit(op.opcode,local);
        else if(op.operand is Label target)il.Emit(op.opcode,target);
        else throw new InvalidOperationException("unexpected operand");
    }
    private static Func<Holder,bool> Generate()
    {
        var method=new DynamicMethod("synthetic",typeof(bool),new[]{typeof(Holder)},typeof(AssetGuardCases),true);
        var il=method.GetILGenerator();
        il.DeclareLocal(typeof(Holder));
        var invalid=il.DefineLabel();
        var zero=new CodeInstruction(OpCodes.Ldc_I4_0);
        zero.labels.Add(invalid);
        var body=new List<CodeInstruction>{
            new CodeInstruction(OpCodes.Ldarg_0),new CodeInstruction(OpCodes.Stloc_0),
            new CodeInstruction(OpCodes.Call,Local(nameof(Lookup))),
            new CodeInstruction(OpCodes.Nop),new CodeInstruction(OpCodes.Nop),
            new CodeInstruction(OpCodes.Ldloc_0),
            new CodeInstruction(OpCodes.Ldflda,typeof(Holder).GetField("captured",Instance)),
            new CodeInstruction(OpCodes.Ldflda,typeof(Captured).GetField("originalID",Instance)),
            new CodeInstruction(OpCodes.Call,getter),new CodeInstruction(OpCodes.Brfalse,invalid),
            new CodeInstruction(OpCodes.Ldc_I4_1),new CodeInstruction(OpCodes.Ret),zero,new CodeInstruction(OpCodes.Ret)};
        var fast=(List<CodeInstruction>)Invoke("CopyBody",body,il);
        Check(fast!=null && fast[12].labels.Count==1 && !fast[12].labels[0].Equals(invalid) &&
            Equals(fast[9].operand,fast[12].labels[0]),"independent branch labels");
        fast[2]=new CodeInstruction(OpCodes.Call,Local(nameof(Find)));
        rows.GetMethod("MoveValidity",Static).Invoke(null,new object[]{fast,2,il});
        Check(fast.Count(x=>Equals(x.operand,getter))==1 && body.Count(x=>Equals(x.operand,getter))==1 &&
              Equals(body[8].operand,getter) && Equals(body[2].operand,Local(nameof(Lookup))),
              "one getter per route and original instruction order");
        var combined=(List<CodeInstruction>)Invoke("Either",body,fast,il,Local(nameof(Eligible)));
        foreach(var op in combined)Emit(il,op);
        var result=(Func<Holder,bool>)method.CreateDelegate(typeof(Func<Holder,bool>));
        var other=new DynamicMethod("reject",typeof(void),Type.EmptyTypes,typeof(AssetGuardCases),true).GetILGenerator();
        var invalidBody=new List<CodeInstruction>{new CodeInstruction(OpCodes.Br,other.DefineLabel()),new CodeInstruction(OpCodes.Ret)};
        Check(Invoke("CopyBody",invalidBody,other)==null,"external branch rejected");
        invalidBody[0]=new CodeInstruction(OpCodes.Nop);
        invalidBody[0].blocks.Add(new ExceptionBlock(ExceptionBlockType.BeginExceptionBlock));
        Check(Invoke("CopyBody",invalidBody,other)==null,"unknown exception region rejected");
        Check(Invoke("CopyBody",new List<CodeInstruction>{new CodeInstruction(OpCodes.Nop)},other)==null,
              "incomplete body rejected");
        return result;
    }
    private static void Rows()
    {
        var generic=Local(nameof(SyntheticGeneric));
        var closed=generic.MakeGenericMethod(typeof(int));
        var watched=new MethodBase[]{getter,closed,Local(nameof(SimulatedSelector)),Local(nameof(SimulatedHoldReference)),getter};
        inputs=(MethodBase[])Invoke("Inputs",(object)watched);
        Check(inputs.Length==5 && inputs.Contains(generic) && inputs.Contains(closed),"watch open and closed generic");
        Check(Invoke("Inputs",(object)new MethodBase[]{getter,null})==null,"unresolved dependency");
        var run=Generate();
        var holder=new Holder();
        foreach(bool valid in new[]{false,true})
        {
            holder.captured=new Captured{originalID=new Key{valid=valid}};
            clear=Clean;
            trace="";
            Check(run(holder)==valid && trace==(valid?"VL":"V"),"verified predicate and result");
            foreach(var blocked in inputs)
            {
                clear=m=>!Equals(m,blocked);
                trace="";
                Check(run(holder)==valid && trace=="LV","late dependency uses original getter order");
            }
            clear=Broken;
            trace="";
            Check(run(holder)==valid && trace=="LV","inspection failure uses original");
        }
        clear=m=>!Equals(m,getter);
        throwLookup=true;
        trace="";
        bool threw=false;
        try {run(holder);}catch(ApplicationException){threw=true;}finally{throwLookup=false;}
        Check(threw && trace=="L","original error precedes getter");
    }
    private static void Menu()
    {
        var observed=new MethodBase[]{Local(nameof(SimulatedSelector)),Local(nameof(SimulatedRead))};
        var allowed=menu.GetMethod("AllowRead",Instance);
        foreach(var blocked in observed)
        {
            var state=Activator.CreateInstance(menu,Instance,null,new object[]{null,true,true,true},null);
            menu.GetField("readInputs",Instance).SetValue(state,observed);
            bool Accept(Func<MethodBase,bool> test)=>(bool)allowed.Invoke(state,new object[]{test});
            Check(Accept(Clean),"initial menu surface");
            Check(!Accept(m=>!Equals(m,blocked)) && !Accept(Clean),"retire after a late hook");
            var stats=menu.GetField("stats",Instance).GetValue(state);
            Check((bool)stats.GetType().GetField("stopped",Instance).GetValue(stats),"name reuse stopped too");
        }
    }
    private sealed class FakeLoader
    {
        internal int[] assets=new int[0];
        internal int[] bundles=new[]{1};
    }
    private static void PublishPrefix(Assembly startup)
    {
        var loader=new FakeLoader();
        var index=new Dictionary<int,int>();
        var batchType=startup.GetType("Oathforge.AssetBatch",true);
        var slotType=startup.GetType("Oathforge.BundleSlots",true);
        var batch=Activator.CreateInstance(batchType,Instance,null,new object[]{
            loader,typeof(FakeLoader).GetField("assets",Instance),index},null);
        var add=batchType.GetMethod("Index",Instance).MakeGenericMethod(typeof(int));
        var defer=batchType.GetMethod("Defer",Instance).MakeGenericMethod(typeof(int));
        add.Invoke(batch,new object[]{index,10,0});
        loader.assets=new[]{7};
        add.Invoke(batch,new object[]{index,20,1});
        Check((bool)defer.Invoke(batch,new object[]{loader.assets,8}) && index.Count==1,"one completed pending row");
        var slots=Activator.CreateInstance(slotType,Instance,null,new object[]{loader.bundles,3},null);
        var append=slotType.GetMethod("TryAppend",Instance).MakeGenericMethod(typeof(int));
        foreach(int n in new[]{2,3}){
            var a=new object[]{loader.bundles,n,null};
            Check((bool)append.Invoke(slots,a),"synthetic bundle");
            loader.bundles=(int[])a[2];
        }
        Check(loader.bundles.Length==4,"reserved slot");
        var owner=Activator.CreateInstance(rows,Instance,null,new object[]{null},null);
        rows.GetField("batch",Instance).SetValue(owner,batch);
        rows.GetField("slots",Instance).SetValue(owner,slots);
        rows.GetField("slotOwner",Instance).SetValue(owner,loader);
        rows.GetField("bundles",Instance).SetValue(owner,typeof(FakeLoader).GetField("bundles",Instance));
        // A lost match fails before inspecting any live Harmony metadata.
        var active=rows.GetField("Active",Static);
        active.SetValue(null,owner);
        try{
            Check(!(bool)rows.GetMethod("UseRow",Static).Invoke(null,null),"lost eligibility");
            Check(loader.assets.SequenceEqual(new[]{7,8}) && index.Count==2 && index[10]==0 && index[20]==1,
                  "prior asset prefix published");
            Check(loader.bundles.SequenceEqual(new[]{1,2,3}),"prior bundle prefix trimmed");
            var published=loader.assets;
            rows.GetMethod("EndGroup",Static).Invoke(null,null);
            Check(ReferenceEquals(loader.assets,published) && index.Count==2,"finally does not double-publish");
        }
        finally {active.SetValue(null,null);}
    }
    internal static void Run(Assembly startup)
    {
        guard=startup.GetType("Oathforge.AssetGuard",true);
        rows=startup.GetType("Oathforge.AssetRows",true);
        menu=startup.GetType("Oathforge.MenuAssetLookup",true);
        Owners(rows,"oathforge.startup.assets","Rewrite");
        Owners(rows,"oathforge.startup.assets","RewriteGroup");
        Owners(menu,"oathforge.startup.menulookup","Rewrite");
        Rows();
        PublishPrefix(startup);
        Menu();
        Console.WriteLine("Asset guard checks passed "+checks);
    }
}
