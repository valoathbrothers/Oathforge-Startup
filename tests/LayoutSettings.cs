using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using BepInEx;
using BepInEx.Configuration;
using Oathforge;

// Exercise the stock BepInEx writer in an isolated test process. No plugins
// are instantiated, patched or launched. Use invented settings and values.
internal static class LayoutSettings
{
    const BindingFlags Any=BindingFlags.NonPublic|BindingFlags.Public|BindingFlags.Instance|BindingFlags.Static;

    internal static void Check(Assembly dll,Action<bool,string> expect)
    {
        var root=Path.Combine(Path.GetDirectoryName(dll.Location),"layout-"+Guid.NewGuid().ToString("N"));
        if(Directory.Exists(root))throw new IOException(root);
        Directory.CreateDirectory(root);
        try
        {
            void Set(string key,string value)=>typeof(Paths).GetProperty(key,Any).GetSetMethod(true).Invoke(null,new object[]{value});
            Set("BepInExConfigPath",Path.Combine(root,"core.cfg"));
            Set("ConfigPath",root);
            Switches(dll,root,expect);
            foreach(string key in new[]{"Weather","Far","War","Library","Monsters"})Files(dll,root,key,expect);
        }
        finally
        {
            // The only files created here are synthetic configs.
            foreach(string file in Directory.GetFiles(root,"*.cfg",SearchOption.TopDirectoryOnly))File.Delete(file);
            Directory.Delete(root);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Switches(Assembly dll,string root,Action<bool,string> expect)
    {
        var config=new ConfigFile(Path.Combine(root,"test.cfg"),false){SaveOnConfigSet=false};
        var type=dll.GetType("Oathforge.ConfigBatch",true);
        // A state object only. Do not run a MonoBehaviour constructor or Awake.
        var state=FormatterServices.GetUninitializedObject(type);
        void Set(string key,object value)=>type.GetField(key,Any).SetValue(state,value);
        bool Enabled()=>(bool)type.GetMethod("LayoutEnabled",Any).Invoke(state,null);
        var flags=new[]{"active","batch","groupDefaults","defaultHook"};
        foreach(string field in flags)Set(field,true);
        string initial="Therzie.Warfare.cfg, Therzie.Monstrum.cfg";
        var names=config.Bind("Startup","Files",initial,"");
        Set("selectedFiles",names);
        Set("startupFiles",initial);
        var keys=new[]{"GroupSharedLayouts","BatchBindings","GroupInitialDefaults","Enabled"};
        var controls=keys.Select(k=>config.Bind(k=="Enabled"?"Adaptive":"Startup",k,true,"")).ToArray();
        for(int i=0;i<keys.Length;i++)Set(new[]{"layoutOption","batchOption","defaultOption","adaptiveOption"}[i],controls[i]);
        expect(Enabled(),"Opt-in with verified loader and initial options");
        for(int i=0;i<keys.Length;i++)
        {
            controls[i].Value=false;
            expect(!Enabled(),"Live opt-out "+keys[i]);
            controls[i].Value=true;
        }
        foreach(string field in flags)
        {
            Set(field,false);
            expect(!Enabled(),"Disabled state "+field);
            Set(field,true);
        }
        Set("saveConflict",true);
        expect(!Enabled(),"A late write hook cancels layout grouping");
        Set("saveConflict",false);
        Set("pending",config);
        expect(!Enabled(),"Do not overlap another file");
        Set("pending",null);
        names.Value="Therzie.Monstrum.cfg";
        expect(!Enabled(),"Files edited during initialization");
        names.Value=initial;
        expect(Enabled(),"Original options");
        Set("layoutOption",null);
        expect(!Enabled(),"Opt-in unavailable");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Files(Assembly dll,string root,string key,Action<bool,string> expect)
    {
        var type=dll.GetType("Oathforge.LayoutPlan",true);
        var plan=type.GetField(key,Any).GetValue(null);
        string Get(string name)=>(string)type.GetField(name,Any).GetValue(plan);
        string id=Get("Id"),name=Get("Name"),version=Get("Version");
        var owner=new BepInPlugin(id,name,version);
        string path=Path.Combine(root,id+".cfg");
        bool Valid(string file,bool first)=>(bool)type.GetMethod("ValidFile",Any).Invoke(plan,new object[]{file,first});
        if(key=="Weather" || key=="Far")expect(Valid(path,true),"Allowed fresh file "+key);
        else
        {
            // Therzie requires an existing file in ConfigBatch.allowed before
            // Arm runs. A race deleting it must fail the read inside Arm's
            // guarded block, never give the same permission as a fresh file.
            try
            {
                Valid(path,true);
                throw new InvalidDataException("Expected missing-file error for "+key);
            }
            catch(TargetInvocationException fault) when(fault.InnerException is FileNotFoundException)
            {
                expect(!File.Exists(path) && ((FileNotFoundException)fault.InnerException).FileName==path,
                    "Required file remains absent "+key);
            }
        }
        string header="## Settings file was created by plugin "+name+" v"+version+"\r\n## Plugin GUID: "+id+"\r\n";
        string original=header+"\r\n[General]\r\nKeep = 71\r\nScale = 3.25\r\nEnabled = false\r\n\r\n[Legacy]\r\nOther = preserve\r\n";
        foreach(var invalid in new[]{"",header.Replace(id,id+".other"),header.Replace(version,"99.99.99"),"# preamble\r\n"+header})
        {
            File.WriteAllText(path,invalid);
            expect(!Valid(path,true) && !Valid(path,false) && File.ReadAllText(path)==invalid,"Reject modified header "+key);
        }
        File.WriteAllText(path,original);
        expect(Valid(path,true) && Valid(path,false) && !Valid(path+".cfg",true),"Matching file only "+key);
        byte[] Capture(bool group)
        {
            File.WriteAllText(path,original);
            var file=new ConfigFile(path,false,owner);
            var batch=new LayoutBatch(file.Save,()=>Valid(path,false));
            batch.Begin();
            // The first two registrations run normally. Model grouping by
            // withholding only automatic saves for subsequent Bind calls.
            var keep=file.Bind("General","Keep",4,"first");
            expect(!batch.Bind(true,file.Count),"First write "+key);
            var scale=file.Bind("General","Scale",1.5f,"second");
            expect(!batch.Bind(true,file.Count),"Second write "+key);
            file.SaveOnConfigSet=!group;
            var toggle=file.Bind("General","Enabled",true,"custom boolean");
            if(group)expect(batch.Bind(true,file.Count),"Custom registration "+key);
            var added=file.Bind("General","New",13,"added setting");
            if(group)expect(batch.Bind(true,file.Count),"Fresh registration "+key);
            file.SaveOnConfigSet=true;
            batch.End();
            expect(keep.Value==71 && !toggle.Value && scale.Value==3.25f && added.Value==13,"Preserve custom values "+key);
            expect(!batch.Pending && batch.Flushes==(group?1:0),"One completed batch "+key);
            file.Reload();
            expect(!toggle.Value && keep.Value==71 && scale.Value==3.25f && added.Value==13 &&
                File.ReadAllText(path).Contains("Other = preserve"),"Reload and orphaned key "+key);
            return File.ReadAllBytes(path);
        }
        expect(Capture(false).SequenceEqual(Capture(true)),"Byte identical stock writer "+key);
    }
}
