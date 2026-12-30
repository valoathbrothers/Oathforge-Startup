using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Oathforge;

// Read method bodies only. No mod entry point or Unity call is run offline.
internal static class LayoutTests
{
    static void Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve+=(s,e)=>{
            var name=new AssemblyName(e.Name).Name+".dll";
            foreach(string root in new[]{args[1],args[2]})
            {
                string file=Path.Combine(root,name);
                if(File.Exists(file))return Assembly.LoadFrom(file);
            }
            return null;
        };
        Run(Assembly.LoadFrom(args[0]),args[3],args.Length==5 && args[4]=="Therzie");
    }
    const BindingFlags Any=BindingFlags.Instance|BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic;
    static int checks;
    static void Check(bool ok,string text)
    {
        if(!ok)throw new InvalidDataException(text);
        ++checks;
    }
    static void Batches()
    {
        int writes=0;
        LayoutBatch Warm(Action write,Func<bool> ready)
        {
            var b=new LayoutBatch(write,ready);
            Check(!b.Bind(true,1) && !b.Join(),"Closed");
            b.Begin();
            Check(!b.Bind(true,1) && !b.Bind(true,2) && !b.Join(),"Two proven normal registrations");
            return b;
        }
        var a=Warm(()=>++writes,()=>true);
        Check(a.Bind(true,3) && a.Join() && a.Bind(true,4),"Growing file");
        a.End();
        Check(writes==1 && !a.Pending && !a.Open && a.Binds==2 && a.Defaults==1 && a.Flushes==1,"Finish group");
        a.Begin();
        Check(a.Bind(true,5) && !a.Bind(false,5) && !a.Join(),"Explicit save covers the batch");
        a.End();
        Check(writes==1 && a.Covered==1,"No double write");
        a.Begin();
        Check(a.Bind(true,6),"Third group");
        a.Stop();
        a.Begin();
        Check(writes==2 && !a.Pending && !a.Open && !a.Bind(true,7),"Reload drains and retires");
        var bad=Warm(()=>++writes,()=>false);
        Check(!bad.Bind(true,3) && !bad.Open && !bad.Pending,"Header change");
        bad=Warm(()=>++writes,()=>true);
        Check(!bad.Bind(true,2) && !bad.Open,"Duplicate entry");
        bad=Warm(()=>++writes,()=>true);
        Check(bad.Bind(true,3),"Owner before conflict");
        bad.Cancel();
        bad.End();
        Check(!bad.Pending && writes==2,"Immediate same-file fallback");
        var fault=Warm(()=>{++writes;throw new IOException();},()=>true);
        Check(fault.Bind(true,3),"Before write failure");
        try {fault.End();throw new Exception("Exception was lost");}catch(IOException){++checks;}
        fault.Stop();
        Check(writes==3 && !fault.Pending && !fault.Open,"No stale retry");
        var recursive=Warm(()=>++writes,()=>true);
        Check(recursive.Bind(true,3),"Before nested entry");
        recursive.Begin();
        Check(!recursive.Open && !recursive.Pending && writes==4,"Nested call retires");
    }
    static void Ownership(Type scope)
    {
        bool Owned(Patches info)=>(bool)scope.GetMethod("Owned",Any).Invoke(null,new object[]{info});
        Patch Make(string method,string id="001.oathforge.config",int priority=400) =>
            new Patch(scope.GetMethod(method,Any),0,id,priority,Array.Empty<string>(),Array.Empty<string>(),false,false,null);
        var empty=Array.Empty<Patch>();
        var t=new[]{Make("Rewrite")};
        var f=new[]{Make("Finish")};
        Check(Owned(new Patches(empty,empty,t,f,empty)),"Owned ordered pair");
        Check(!Owned(new Patches(empty,empty,empty,f,empty)) && !Owned(new Patches(empty,empty,t,empty,empty)),"Partial hook");
        foreach(var patch in new[]{Make("Finish"),Make("Rewrite","changed"),Make("Rewrite",priority:800)})
        {
            var extra=new[]{patch};
            Check(!Owned(new Patches(empty,empty,extra,f,empty)) && !Owned(new Patches(extra,empty,t,f,empty)) &&
                  !Owned(new Patches(empty,extra,t,f,empty)) && !Owned(new Patches(empty,empty,t,f,extra)),"Conflicting hook");
        }
    }
    // The .NET Framework cannot materialize the current game's default
    // interface implementations. On .NET 8 use the raw CLR body for these
    // methods. No detour, mod class initializer or emitted method invocation.
    static List<CodeInstruction> Instructions(MethodInfo method)
    {
        var body=method.GetMethodBody();
        var bytes=body.GetILAsByteArray();
        var ops=typeof(OpCodes).GetFields(BindingFlags.Public|BindingFlags.Static)
            .Where(f=>f.FieldType==typeof(OpCode)).Select(f=>(OpCode)f.GetValue(null))
            .ToDictionary(op=>(ushort)op.Value);
        var labels=new Dictionary<int,Label>();
        var gen=new DynamicMethod("Labels",typeof(void),Type.EmptyTypes).GetILGenerator();
        Label At(int offset)
        {
            if(!labels.TryGetValue(offset,out var lab))labels.Add(offset,lab=gen.DefineLabel());
            return lab;
        }
        var offsets=new Dictionary<int,CodeInstruction>();
        var code=new List<CodeInstruction>();
        using(var reader=new BinaryReader(new MemoryStream(bytes)))
        {
            int Pos()=>(int)reader.BaseStream.Position;
            while(Pos()<bytes.Length)
            {
                int offset=Pos();
                int b=reader.ReadByte();
                var op=ops[(ushort)(b==254?0xfe00+reader.ReadByte():b)];
                object value=null;
                switch(op.OperandType)
                {
                    case OperandType.InlineNone:break;
                    case OperandType.ShortInlineI:
                    case OperandType.ShortInlineVar:value=reader.ReadByte();break;
                    case OperandType.InlineVar:value=reader.ReadUInt16();break;
                    case OperandType.InlineI8:
                    case OperandType.InlineR:value=reader.ReadInt64();break;
                    case OperandType.InlineField:
                    case OperandType.InlineI:
                    case OperandType.InlineSig:
                    case OperandType.InlineString:
                    case OperandType.InlineTok:
                    case OperandType.InlineType:
                    case OperandType.ShortInlineR:value=reader.ReadInt32();break;
                    case OperandType.InlineMethod:value=method.Module.ResolveMethod(reader.ReadInt32());break;
                    case OperandType.ShortInlineBrTarget:value=At(reader.ReadSByte()+Pos());break;
                    case OperandType.InlineBrTarget:value=At(reader.ReadInt32()+Pos());break;
                    case OperandType.InlineSwitch:
                        int n=reader.ReadInt32(),end=Pos()+4*n;
                        value=Enumerable.Range(0,n).Select(k=>At(reader.ReadInt32()+end)).ToArray();
                        break;
                    default:throw new InvalidDataException("Unreviewed operand "+op.OperandType);
                }
                var ins=new CodeInstruction(op,value);
                code.Add(ins);
                offsets.Add(offset,ins);
            }
        }
        foreach(var target in labels)offsets[target.Key].labels.Add(target.Value);
        foreach(var clause in body.ExceptionHandlingClauses)
        {
            offsets[clause.TryOffset].blocks.Add(new ExceptionBlock(ExceptionBlockType.BeginExceptionBlock));
            offsets[clause.HandlerOffset].blocks.Add(new ExceptionBlock(ExceptionBlockType.EndExceptionBlock));
        }
        return code;
    }
    // The only branches allowed in a grouping region stay inside it. No
    // jump into or past a marker, no leave, throw, return or handler edge.
    private static bool Closed(List<CodeInstruction> code,int first,int last)
    {
        if(first<0 || last<first || last>=code.Count || code[first].labels.Count!=0)return false;
        var labels=new HashSet<Label>();
        for(int i=first;i<=last;i++)
        {
            var op=code[i];
            if(op.blocks.Count!=0 || op.opcode.FlowControl==FlowControl.Throw || op.opcode.FlowControl==FlowControl.Return ||
               op.opcode==OpCodes.Leave || op.opcode==OpCodes.Leave_S || op.opcode==OpCodes.Jmp)return false;
            foreach(var label in op.labels)if(!labels.Add(label))return false;
        }
        for(int i=0;i<code.Count;i++)
        {
            var op=code[i];
            bool inside=i>=first && i<=last;
            if(op.operand is Label target && labels.Contains(target)!=inside)return false;
            if(op.operand is Label[] targets && Array.Exists(targets,t=>labels.Contains(t)!=inside))return false;
            if(inside && (op.opcode.FlowControl==FlowControl.Cond_Branch || op.opcode.FlowControl==FlowControl.Branch) &&
               !(op.operand is Label) && !(op.operand is Label[]))return false;
        }
        return true;
    }
    private static bool Calls(CodeInstruction op,MethodInfo expected)
    {
        if(!(op.operand is MethodInfo m) || (op.opcode!=OpCodes.Call && op.opcode!=OpCodes.Callvirt))return false;
        return (m.IsGenericMethod?m.GetGenericMethodDefinition():m)==expected && (Harmony.GetPatchInfo(m)?.Owners.Count??0)==0;
    }
    private static bool Bounds(string name,MethodInfo[] set,List<CodeInstruction> code,out int first,out int last,out int watch)
    {
        first=last=watch=-1;
        var fence=set[9]; // ScytheKit.Init, ResetOldConfig or SpawnConfig
        if(name=="Warfare")
        {
            int reset=code.FindIndex(c=>Calls(c,fence));
            int init=code.FindIndex(c=>Calls(c,set[14]));
            first=code.FindIndex(c=>Calls(c,set[5]));
            last=code.FindIndex(c=>Calls(c,set[12]));
            watch=code.FindIndex(c=>Calls(c,set[6]));
            if(reset<0 || init<=reset || first<=init || last<=first || watch<=last+1 || !Calls(code[last+1],set[13]) ||
               code.FindLastIndex(c=>Calls(c,set[6]))!=watch || code[watch].labels.Count!=0 || code[watch].blocks.Count!=0 ||
               code.FindIndex(c=>c.opcode==OpCodes.Ret)<=watch || code.FindLastIndex(c=>c.opcode==OpCodes.Ret)!=code.Count-1)
                return false;
            first=init;
        }
        else
        {
            first=code.FindIndex(c=>Calls(c,fence));
            last=code.FindLastIndex(c=>Calls(c,fence));
            if(code.FindAll(c=>Calls(c,fence)).Count!=(name=="TherzieLibrary"?1:8))return false;
        }
        return Closed(code,first,last);
    }
    static void Therzie(Type plan,Type scope,string root)
    {
        var names=new[]{"TherzieLibrary","Warfare","Monstrum"};
        var modules=names.Select(n=>Assembly.LoadFrom(Path.Combine(root,"Therzie-"+n,n+".dll")).ManifestModule).ToArray();
        var languages=plan.Assembly.GetType("Oathforge.TranslationFiles",true);
        foreach(var method in new[]{"SetupLanguagePostfix","LoadFor"})
        {
            var m=modules[0].GetType("TherzieLibrary.Localizer",true).GetMethod(method,Any);
            // Standalone Mono can expose its cached IL buffer. Keep every
            // negative case on a private copy, including the tests below.
            var data=(byte[])m.GetMethodBody().GetILAsByteArray().Clone();
            bool Valid(string name)=>(bool)languages.GetMethod("Library105",Any).Invoke(null,new object[]{name,data});
            Check(Valid(method) && !Valid("Bind") && !Valid("LoadFor2"),"Localization contract "+method);
            Check((bool)languages.GetMethod("KnownLibraryCode",Any).Invoke(null,new object[]{m}),"Real language method");
            if(method=="LoadFor")
            {
                var calls=Instructions(m).Select(x=>x.operand).OfType<MethodInfo>().ToList();
                Check(calls.Count(x=>x.DeclaringType==typeof(Directory) && x.Name=="GetFiles")==1 &&
                    calls.Count(x=>x.DeclaringType==typeof(File) && x.Name=="ReadAllText")==2 &&
                    !calls.Any(x=>x.Name=="GetExecutingAssembly" || x.Name=="GetCallingAssembly"),"Search shape and direct reads");
            }
            data[0]^=1;
            Check(!Valid(method),"Changed language method");
        }
        var shared=(string[])plan.GetField("bodies",Any).GetValue(null);
        var tokens=(int[])plan.GetField("shared",Any).GetValue(null);
        for(int index=0;index<tokens.Length;index++)
        {
            var bytes=(byte[])modules[0].ResolveMethod(tokens[index]).GetMethodBody().GetILAsByteArray().Clone();
            bool Digest()=>(bool)plan.GetMethod("Digest",Any).Invoke(null,new object[]{shared[index],bytes});
            Check(Digest(),"Library method");
            bytes[bytes.Length-1]^=1;
            Check(!Digest(),"Changed library body");
        }
        for(int i=0;i<names.Length;i++)
        {
            var name=names[i];
            var id="Therzie."+(i==0?"Library":name);
            var version=new[]{"1.0.5","2.0.4","1.7.4"}[i];
            var prior=new[]{"1.0.2","2.0.1","1.7.1"}[i];
            object Select(string versionText)=>plan.GetMethod("Select",Any).Invoke(null,
                new object[]{"Loading ["+name+" "+versionText+"] ("+id+")"});
            var p=Select(version);
            Check(p!=null && Select(prior)==null && Select(version+".1")==null,"Exact announcement "+name);
            bool Header(string versionText,string key)=>(bool)plan.GetMethod("Header",Any).Invoke(p,
                new object[]{"## Settings file was created by plugin "+name+" v"+versionText,"## Plugin GUID: "+key});
            Check(Header(version,id) && Header(prior,id) && !Header("1.0.0",id) &&
                !Header(version+" ",id) && !Header(prior,id+".other"),"Header "+name);
            MethodInfo[] Resolve(Module src,Module lib,Func<MethodBase,bool> free) =>
                (MethodInfo[])plan.GetMethod("Resolve",Any).Invoke(p,new object[]{src,free,lib});
            var methods=Resolve(modules[i],modules[0],x=>true);
            Check(methods!=null && Resolve(modules[i],modules[1],x=>true)==null &&
                Resolve(modules[(i+1)%3],modules[0],x=>true)==null,"Exact pair "+name);
            foreach(var m in methods)
                Check(Resolve(modules[i],modules[0],x=>!Equals(x,m))==null,"Competing owner "+m.Name);
            var code=Instructions(methods[0]);
            var orig=code.ToArray();
            Check(!(bool)scope.GetMethod("Mark",Any).Invoke(null,new object[]{p,methods,code}) &&
                code.SequenceEqual(orig),"No Awake rewrite for "+name);
            var helpers=(Array)scope.GetMethod("SelectHelpers",Any).Invoke(null,new[]{p});
            var indexes=helpers.Cast<object>().Select(h=>(int)h.GetType().GetField("Index",Any).GetValue(h)).ToArray();
            Check(indexes.SequenceEqual(i==1?new[]{6,13,14}:new[]{9}),"Only helper methods, in safe order");
            foreach(int index in indexes)
            {
                var helper=methods[index];
                Check(helper!=methods[0] && helper.Name!="Awake" && !helper.IsGenericMethod &&
                    helper.ReturnType==typeof(void),"Safe helper shape");
                var calls=Instructions(helper).Select(ins=>ins.operand).OfType<MethodBase>();
                Check(!calls.Any(m=>m.Name=="RegisterAssetBundle" || m.Name=="PatchAll" ||
                    m.Name=="GetCallingAssembly" || m.Name=="GetExecutingAssembly"),"Caller identity remains live");
            }
            bool Mark(List<CodeInstruction> body)=>Bounds(name,methods,body,out _,out _,out _);
            Check(Bounds(name,methods,code,out int first,out int last,out int watch),"Therzie boundaries "+name);
            Check(first>0 && last>=first && (i==1?watch>last:watch<0),"Bounds "+name);
            if(i==1)
                Check(code[watch].Calls(methods[6]) && code[last+1].Calls(methods[13]) &&
                    code[first].Calls(methods[14]) && code.FindIndex(x=>x.Calls(methods[9]))<first,
                    "After migration, before Hook and WatchFile");
            var changed=orig.ToList();
            changed[first]=new CodeInstruction(OpCodes.Nop);
            Check(!Mark(changed) && changed.Count==orig.Length,"Missing start");
            if(i==1)
            {
                var external=orig.Skip(last).SelectMany(x=>x.labels).First();
                foreach(var op in new[]{new CodeInstruction(OpCodes.Ret),new CodeInstruction(OpCodes.Throw),
                    new CodeInstruction(OpCodes.Br,external)})
                {
                    changed=orig.ToList();
                    changed[first+1]=op;
                    Check(!Mark(changed) && changed.Count==orig.Length,"Invalid exit "+op.opcode);
                }
                changed=orig.ToList();
                changed[watch]=new CodeInstruction(OpCodes.Nop);
                Check(!Mark(changed),"Missing watcher");
            }
        }
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Run(Assembly dll,string root,bool therzieOnly)
    {
        var plan=dll.GetType("Oathforge.LayoutPlan",true);
        var scope=dll.GetType("Oathforge.LayoutScope",true);
        if(therzieOnly)
        {
            Therzie(plan,scope,root);
            Console.WriteLine("Therzie layout checks passed "+checks);
            return;
        }
        Batches();
        Ownership(scope);
        LayoutSettings.Check(dll,Check);
        var names=new[]{"WeatherOverhaul","FarLands"};
        var modules=names.Select(n=>Assembly.LoadFrom(Path.Combine(root,"Ivvty-"+n,n+".dll")).ManifestModule).ToArray();
        for(int i=0;i<names.Length;i++)
        {
            var m=modules[i];
            var name=names[i];
            var id="ru.ivest."+name.ToLowerInvariant();
            var version=i==0?"1.5.4":"1.8.3";
            var p=plan.GetMethod("Select",Any).Invoke(null,new object[]{"Loading ["+name+" "+version+"] ("+id+")"});
            Check(p!=null,"Selected "+name);
            bool Call(string method,params object[] a)=>(bool)plan.GetMethod(method,Any).Invoke(p,a);
            MethodInfo[] Resolve(Module src,Func<MethodBase,bool> free)=>
                (MethodInfo[])plan.GetMethod("Resolve",Any).Invoke(p,new object[]{src,free,null});
            string owner=name+"."+name+"Plugin";
            Check(Call("Matches",id,name,version,owner,m.ModuleVersionId),"Owner "+name);
            Check(!Call("Matches",id+"2",name,version,owner,m.ModuleVersionId) &&
                !Call("Matches",id,name,version,owner,Guid.NewGuid()) &&
                !Call("Matches",id,name,version+".1",owner,m.ModuleVersionId) &&
                !Call("Matches",id,name,version,owner+"2",m.ModuleVersionId),"Wrong identity");
            string title="## Settings file was created by plugin "+name+" v"+version,guid="## Plugin GUID: "+id;
            Check(Call("Header",title,guid) && !Call("Header",title+"x",guid) && !Call("Header",title,guid+"x"),"Header");
            var methods=Resolve(m,x=>true);
            Check(methods?.Length==5 && Resolve(modules[1-i],x=>true)==null,"Verified method family "+name);
            for(int j=0;j<methods.Length;++j)
            {
                var met=methods[j];
                Check(Resolve(m,x=>!Equals(x,met))==null,"Foreign hook "+j);
                var body=(byte[])met.GetMethodBody().GetILAsByteArray().Clone();
                Check(Call("Proof",j,body),"Original proof");
                body[body.Length/2]^=1;
                Check(!Call("Proof",j,body),"Mutated proof");
            }
            bool Mark(List<CodeInstruction> body)=>(bool)scope.GetMethod("Mark",Any).Invoke(null,new object[]{p,methods,body});
            var code=PatchProcessor.GetOriginalInstructions(methods[0]);
            var orig=code.ToArray();
            Check(Mark(code),"Unmodified boundaries "+name);
            int count=i==0?10:1;
            Check(code.Count==orig.Length+count*3 && code.Where(orig.Contains).SequenceEqual(orig),"Original instructions retained");
            Check(code.Count(x=>x.Calls(scope.GetMethod("Enter",Any)))==count &&
                code.Count(x=>x.Calls(scope.GetMethod("Exit",Any)))==count,"Balanced calls");
            var first=Array.IndexOf(orig,code[code.FindIndex(x=>x.Calls(scope.GetMethod("Enter",Any)))+1]);
            Check(first>=0,"Original call");
            var changed=orig.ToList();
            changed[first]=new CodeInstruction(OpCodes.Nop);
            Check(!Mark(changed) && changed.Count==orig.Length,"Missing boundary");
            changed=orig.ToList();
            changed[first]=new CodeInstruction(orig[first]);
            changed[first].labels.Add(default(Label));
            Check(!Mark(changed) && changed.Count==orig.Length,"Jump into boundary");
        }
        Console.WriteLine("Shared layout checks passed "+checks);
    }
}
