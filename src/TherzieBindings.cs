using System;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using BepInEx.Bootstrap;

namespace Oathforge
{
    // Only affects the startup Bind save window. A changed plugin need not
    // disqualify an independent helper (for example, localization).
    internal static class TherzieBindings
    {
        internal const string Library="87623822-90bb-450f-949c-870623541030";
        internal const string Warfare="e7da2730-8720-47e5-af4e-cf036bb50840";
        internal const string Monstrum="3c0a90c4-4772-4351-b8f9-5bedf190c960";
        internal static readonly Guid LibraryId=new Guid(Library);
        private static readonly Guid War=new Guid(Warfare),Mon=new Guid(Monstrum);
        private const string LibKey="Therzie.Library";
        private static Guid window;
        private static Module helper;
        private static MethodInfo bind,here;
        internal static bool Current(Guid id) => id==War || id==Mon || id==LibraryId;
        private static string Key(Guid id) => id==War?"Therzie.Warfare":id==Mon?"Therzie.Monstrum":LibKey;
        private static string Name(Guid id) => id==War?"Warfare":id==Mon?"Monstrum":"TherzieLibrary";
        private static string Release(Guid id) => id==War?"2.0.1":id==Mon?"1.7.1":"1.0.2";
        private static string Prior(Guid id) => id==War?"2.0.0":id==Mon?"1.7.0":"1.0.0";

        // Leave fresh, edited-header and v1 migration files entirely to the mod.
        internal static bool Header(Guid id,string line,string guid)
        {
            if(!Current(id) || guid!="## Plugin GUID: "+Key(id))return false;
            var prefix="## Settings file was created by plugin "+Name(id)+" v";
            return line==prefix+Release(id) || line==prefix+Prior(id);
        }
        internal static bool Begin(string message,string root)
        {
            window=Guid.Empty; helper=null; bind=here=null;
            foreach(var id in new[]{LibraryId,War,Mon})
            {
                if(message!="Loading ["+Name(id)+" "+Release(id)+"] ("+Key(id)+")")continue;
                try
                {
                    var path=Path.Combine(root,Key(id)+".cfg");
                    if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)return false;
                    using(var reader=new StreamReader(path))
                        if(!Header(id,reader.ReadLine(),reader.ReadLine()))return false;
                    window=id;
                }
                catch(Exception){return false;}
                break;
            }
            return true;
        }
        internal static bool Proof(string name,byte[] body)
        {
            if(body==null || body.Length==0)return false;
            string expected;
            switch(name)
            {
                case "Bind": expected="415C3541D538D12B0C3BDB88E8217B926CBEF7FEA3DFFFF269FD843257C45DAE";break;
                case "BindHere": expected="ECC1464FAC94C447CDB2DE3CA98531ADDDF8536A60A5144F4262A7ABF2EE9C22";break;
                case "SetupLanguagePostfix": expected="FFE1DE900A864515390C7C97F2F69CBFF8CCAFC1CE4DECEC7FD1A08EB54F7D11";break;
                case "LoadFor": expected="8C9ED4F32827933134D8DD5DFCBAC59E7A0371E1308E7001AE9B15C499B06701";break;
                default:return false;
            }
            using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(body)).Replace("-","")==expected;
        }
        internal static bool Owner(Guid id,string name,string guid,string version,Guid actual,Guid library)
            => Current(id) && actual==id && library==LibraryId && Name(id)==name &&
                Key(id)==guid && Release(id)==version;
        private static bool Check(Module module,Guid id)
        {
            if(module==null || module.Assembly.IsDynamic || module.Assembly.ManifestModule!=module ||
               !Chainloader.PluginInfos.TryGetValue(Key(id),out var p) || p?.Metadata==null ||
               !string.Equals(p.Location,module.Assembly.Location,StringComparison.OrdinalIgnoreCase) ||
               string.IsNullOrEmpty(p.Location))return false;
            return Owner(id,module.Assembly.GetName().Name,p.Metadata.GUID,p.Metadata.Version.ToString(),
                         module.ModuleVersionId,LibraryId) && p.Metadata.Name==Name(id);
        }
        private static bool Verified(MethodInfo m,bool isStatic)
            => m!=null && m.IsStatic==isStatic && m.IsGenericMethodDefinition &&
               m.GetParameters().Length==5 && StartupHelpers.Unmodified(m) &&
               Proof(m.Name,m.GetMethodBody()?.GetILAsByteArray());
        internal static bool Allows(Guid id,string path,string root,MethodBase caller)
        {
            if(id!=window || !Current(id) || !(caller is MethodInfo m) ||
               m.Module.ModuleVersionId!=LibraryId || m.DeclaringType?.FullName!="TherzieLibrary.ConfigLayoutEngine" ||
               !m.IsGenericMethod || !string.Equals(path,Path.Combine(root,Key(id)+".cfg"),StringComparison.OrdinalIgnoreCase))
                return false;
            if(helper==null)
            {
                if(!Check(m.Module,LibraryId))return false;
                if(id!=LibraryId)
                {
                    bool found=false;
                    foreach(var asm in AppDomain.CurrentDomain.GetAssemblies())
                    {
                        if(asm.IsDynamic || asm.GetName().Name!=Name(id))continue;
                        if(found || !Check(asm.ManifestModule,id))return false;
                        found=true;
                    }
                    if(!found)return false;
                }
                const BindingFlags flags=BindingFlags.DeclaredOnly|BindingFlags.NonPublic|BindingFlags.Public;
                var a=m.DeclaringType.GetMethod("Bind",flags|BindingFlags.Static);
                var b=m.DeclaringType.GetMethod("BindHere",flags|BindingFlags.Instance);
                if(!Verified(a,true) || !Verified(b,false))return false;
                bind=a;here=b;helper=m.Module;
            }
            var definition=m.GetGenericMethodDefinition();
            return m.Module==helper && (definition==bind || definition==here) &&
                StartupHelpers.Unmodified(definition) && (m==definition || StartupHelpers.Unmodified(m));
        }
    }
}
