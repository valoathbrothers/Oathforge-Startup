using System;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using BepInEx;
using BepInEx.Configuration;

namespace Oathforge
{
    // A shared settings helper is a clue, never sufficient permission to
    // delay a write. Independently pin each caller and its closing boundary.
    internal sealed partial class LayoutPlan
    {
        internal readonly string Id,Name,Version;
        internal readonly Guid ModuleId;
        private readonly int method,bind,listed;
        private readonly string[] hashes;
        internal readonly string[] Constructors;

        private LayoutPlan(string id,string name,string version,string module,int method,int bind,int listed,
            string[] hashes,string[] constructors=null)
        {
            Id=id; Name=name; Version=version; ModuleId=new Guid(module);
            this.method=method; this.bind=bind; this.listed=listed; this.hashes=hashes; Constructors=constructors;
        }
        internal static readonly LayoutPlan Weather=new LayoutPlan("ru.ivest.weatheroverhaul","WeatherOverhaul","1.5.4",
            "b4651b88-8e3c-45e3-9898-af488e43f6b0",0x06000821,0x060000b6,0x06000831,new[]{
            "B8F72E0A5E7CB569FE0E04A2B8998E60024B717941DC7D5854BF43028BF4E4B5",
            "5EB20F4A417267D5600DC57E99C5D0CA8629C80C13D0690D9E8CDA2DB76E08CF",
            "B4E4EF3A6F08E32E19E75A40B5EB1DDE2891972215EB2789E78003410AFF106D",
            "9E00D43F22D0D6DF6BEAEE45CEB97389C64B84B1DF389DA59ABB3BAC7BC1AD2F",
            "28D4F19A5DCCFB9A8F4EA64E4E91A1951A6DACE954A633210E888CDDFCC9DF77"
        },new[]{"CoreConfig","LightningConfig","SkyConfig","AirConfig","PuddlesConfig","PrecipitationConfig",
            "WetSurfacesConfig","SnowCoverConfig","FirefliesConfig","WeatherTuningConfig"});
        internal static readonly LayoutPlan Far=new LayoutPlan("ru.ivest.farlands","FarLands","1.8.3",
            "8d1b4873-5c67-4249-873b-8a839b5364b0",0x0600094c,0x0600006c,0x0600032a,new[]{
            "E9113A412986789A5522247FA8F4902C384ECF4F2CA87606F4AC04EEB947860C",
            "A87A2A129C9DFDD00F75597F8E3AF3DBE34B990F4AD7BC6AB1341263DE39391E",
            "395247E97A07AF10B5D27EB865B0F03D4C8E4E538B028D28E43B15CDB551D739",
            "45835F1FF174A891101B056C0C7F9748C40A8C38C303EA156C4EB02DB78B8F65",
            "632DA7E6EBA41758317F9E10EAD0A2A4F6BFB190392B04D5FCD643E2D6CD6BF8"
        });
        internal string Announcement=>"Loading ["+Name+" "+Version+"] ("+Id+")";
        internal string Owner=>Name+"."+Name+"Plugin";
        internal static LayoutPlan Select(string message) =>
            message==Weather.Announcement?Weather:message==Far.Announcement?Far:
            message==Library.Announcement?Library:message==War.Announcement?War:message==Monsters.Announcement?Monsters:null;
        internal bool Matches(string id,string title,string version,string owner,Guid module) =>
            id==Id && title==Name && version==Version && owner==Owner && module==ModuleId;
        internal bool Header(string title,string id) =>
            id=="## Plugin GUID: "+Id && (title=="## Settings file was created by plugin "+Name+" v"+Version ||
            (Prior!=null && title=="## Settings file was created by plugin "+Name+" v"+Prior));
        internal bool ValidFile(string path,bool fresh)
        {
            if(!string.Equals(path,Path.Combine(Paths.ConfigPath,Id+".cfg"),StringComparison.Ordinal) ||
               !IndexSafety.LocalDirectory(Paths.ConfigPath))return false;
            if(fresh && !Therzie && FirstPieces.Missing(path))return true;
            if(!IndexSafety.IsPlain(path))return false;
            using(var stream=new StreamReader(path))
                return Header(stream.ReadLine(),stream.ReadLine());
        }
        internal bool Proof(int index,byte[] body)
        {
            return index>=0 && index<hashes.Length && Digest(hashes[index],body);
        }
        internal static bool Digest(string expected,byte[] body)
        {
            if(body==null || body.Length==0)return false;
            using(var digest=SHA256.Create())
                return BitConverter.ToString(digest.ComputeHash(body)).Replace("-","")==expected;
        }
        internal MethodInfo[] Resolve(Module module,Func<MethodBase,bool> free,Module library)
        {
            if(module==null || module.ModuleVersionId!=ModuleId || module.Assembly.IsDynamic ||
               module.Assembly.ManifestModule!=module || module.Assembly.GetName().Name!=Name)return null;
            if(Therzie)return ResolveTherzie(module,library,free);
            var tokens=new[]{method,bind,bind+1,listed,listed+1};
            var methods=new MethodInfo[tokens.Length];
            for(int i=0;i<tokens.Length;i++)
            {
                var m=module.ResolveMethod(tokens[i]) as MethodInfo;
                if(m==null || m.Module!=module || !free(m) || !Proof(i,m.GetMethodBody()?.GetILAsByteArray()))return null;
                if(i==0)
                {
                    if(m.DeclaringType?.FullName!=Owner || m.Name!=(this==Weather?"Awake":"BindSettings") ||
                       m.IsStatic || m.IsGenericMethod || m.ReturnType!=typeof(void) || m.GetParameters().Length!=0)return null;
                }
                else
                {
                    var p=m.GetParameters();
                    if(m.IsStatic!=(i>=3) || !m.IsGenericMethodDefinition || m.GetGenericArguments().Length!=1 ||
                       m.Name!=(i<=2 ? "Bind":"BindListed") ||
                       m.DeclaringType?.FullName!=(i<=2?"ValheimMods.Shared.SettingsLayout":Name+".ConfigLayout") ||
                       p.Length!=5 || p[0].ParameterType!=typeof(ConfigFile) ||
                       p[1].ParameterType!=typeof(string) || p[2].ParameterType!=typeof(string) ||
                       p[3].ParameterType!=m.GetGenericArguments()[0] ||
                       p[4].ParameterType!=(i==1 || i==4?typeof(ConfigDescription):typeof(string)) ||
                       m.ReturnType!=typeof(ConfigEntry<>).MakeGenericType(p[3].ParameterType))return null;
                }
                methods[i]=m;
            }
            return methods;
        }
    }
}
