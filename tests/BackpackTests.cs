// Synthetic metadata only. No plugin, profile, Unity runtime or native hooks.
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Reflection.Emit;

internal static class BackpackTests
{
    private const BindingFlags All=BindingFlags.Static|BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    private const string Namespace="AdventureBackpacks.Assets.Effects.";
    private static readonly string[] BuiltIns={"ColdResistance","Demister","FeatherFall","FrostResistance","TrollArmor","Waterproof"};
    private static int checks;
    private static Type effects;
    private static void Check(bool condition,string what)
    {
        if(!condition)throw new InvalidOperationException(what);
        ++checks;
    }
    private static bool Invoke(string name,object instance,params object[] args)
    {
        return (bool)effects.GetMethod(name,All).Invoke(instance,args);
    }
    private static void Method(TypeBuilder t,string name,int size,MethodAttributes flags,bool generic,params Type[] args)
    {
        var m=t.DefineMethod(name,flags,typeof(void),args);
        if(generic)m.DefineGenericParameters("T");
        var il=m.GetILGenerator();
        for(int i=1;i<size;i++)il.Emit(OpCodes.Nop);
        il.Emit(OpCodes.Ret);
    }
    private static object Make(int size,int count,out Module module,out FieldInfo external)
    {
        var name=new AssemblyName("Synthetic"+Guid.NewGuid().ToString("N"));
        var asm=AppDomain.CurrentDomain.DefineDynamicAssembly(name,AssemblyBuilderAccess.Run);
        var m=asm.DefineDynamicModule(name.Name);
        var e=m.DefineEnum("AdventureBackpacks.API.BackpackBiomes",TypeAttributes.Public,typeof(int));
        for(int i=0;i<count;i++)e.DefineLiteral("B"+i,i);
        var b=e.CreateType();
        var t=m.DefineType(Namespace+"EffectsBase",TypeAttributes.Public);
        Method(t,"FillBiomeSettings",size,MethodAttributes.Private,false);
        Method(t,"RegisterEffectBiomeQuality",232,MethodAttributes.Public,false,b,typeof(int));
        var root=t.CreateType();
        foreach(string n in BuiltIns)m.DefineType(Namespace+n,TypeAttributes.Public,root).CreateType();
        m.DefineType(Namespace+"ExternalEffect",TypeAttributes.Public,root).CreateType();
        var f=m.DefineType("AdventureBackpacks.Assets.Factories.EffectsFactory",TypeAttributes.Public);
        f.DefineField("_externalEffects",typeof(HashSet<>).MakeGenericType(root),FieldAttributes.Private|FieldAttributes.Static);
        external=f.CreateType().GetField("_externalEffects",All);
        var c=m.DefineType("Sync",TypeAttributes.Public);
        Method(c,"SyncedConfig",40,MethodAttributes.Public|MethodAttributes.Static,true);
        Method(c,"AddConfig",1,MethodAttributes.Private|MethodAttributes.Static,true);
        var binder=c.CreateType().GetMethod("AddConfig",All);
        module=root.Module;
        return Activator.CreateInstance(effects,All,null,new object[]{module,binder},null);
    }
    private static void Reject(int bytes,int types)
    {
        try { Make(bytes,types,out _,out _); }
        catch(TargetInvocationException ex) when(ex.InnerException is NotSupportedException){++checks;return;}
        throw new InvalidOperationException("Changed helper must not be eligible.");
    }
    private static void GroupScope(object synthetic)
    {
        var type=effects.Assembly.GetType("Oathforge.MenuComments",true);
        var owner=System.Runtime.Serialization.FormatterServices.GetUninitializedObject(type);
        var check=type.GetMethod("InGroup",All);
        bool Open()=>(bool)check.Invoke(owner,null);
        void Set(string name,object value)=>type.GetField(name,All).SetValue(owner,value);
        Check(!Open(),"Outside a verified batch");
        Set("grouping",true);
        Check(Open(),"Factory scope");
        Set("suspended",true);
        Check(!Open(),"Suspended scope");
        Set("suspended",false);
        Set("publishing",true);
        Check(!Open(),"Final write");
        Set("publishing",false);
        Set("effect",true);
        Check(!Open(),"Missing effect guard");
        Set("effects",synthetic);
        Check(!Open(),"Effect loop without its verified prefix and finalizer");
        Set("grouping",false);
        Check(!Open(),"Rejected effects must not re-enter a constructor batch");
    }
    private static void Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve+=(sender,a)=>{
            var file=Path.Combine(args[1],new AssemblyName(a.Name).Name+".dll");
            return File.Exists(file)?Assembly.LoadFrom(file):null;
        };
        effects=Assembly.LoadFrom(args[0]).GetType("Oathforge.BackpackEffects",true);
        var exact=new Version(2,4,12);
        var id=new Guid("b564285b-f97a-48ae-9e19-7f1ecc86165d");
        Check(Invoke("Supported",null,exact,id),"Supported build");
        foreach(var v in new[]{null,new Version(2,4,11),new Version(2,4,13),new Version(2,4,12,1),new Version(3,0)})
            Check(!Invoke("Supported",null,v,id),"Different version");
        Check(!Invoke("Supported",null,exact,Guid.NewGuid()),"Rebuilt module");
        Check(!Invoke("Supported",null,exact,Guid.Empty),"Missing module");
        Check(!Invoke("Middle",null,0,0),"First save");
        for(int i=0;i<11;i++)Check(Invoke("Middle",null,1,i),"Middle binding");
        Check(!Invoke("Middle",null,1,11),"Last save");
        Check(!Invoke("Middle",null,2,0),"Extra writes");
        Check(!Invoke("Middle",null,1,-1),"Invalid pending count");
        var instance=Make(71,14,out var module,out var extras);
        GroupScope(instance);
        Check(!Invoke("Unchanged",instance),"Missing effects collection");
        var set=Activator.CreateInstance(extras.FieldType);
        extras.SetValue(null,set);
        Check(Invoke("Unchanged",instance),"Empty external registry");
        var extra=Activator.CreateInstance(module.GetType(Namespace+"ExternalEffect",true));
        Check(!Invoke("First",instance,extra),"External effect");
        extras.FieldType.GetMethod("Add").Invoke(set,new[]{extra});
        Check(!Invoke("Unchanged",instance),"External registry populated");
        foreach(var name in BuiltIns)
        {
            var t=module.GetType(Namespace+name,true);
            Check(Invoke("First",instance,Activator.CreateInstance(t)),"First built-in call");
            Check(!Invoke("First",instance,Activator.CreateInstance(t)),"Second built-in call");
        }
        Reject(72,14);
        Reject(71,15);
        Console.WriteLine("Compiled backpack effect checks passed "+checks);
    }
}
