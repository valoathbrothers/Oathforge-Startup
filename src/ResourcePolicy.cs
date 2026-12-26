using System;using System.Reflection;
namespace Oathforge { internal static class ResourcePolicy {
internal static bool Restricted(string name,Guid id)
        {
            if(string.IsNullOrEmpty(name) || id==Guid.Empty)return true;
            string normalized=name.Replace("_","").Replace(" ","").Replace("-","").ToLowerInvariant();
            return normalized.StartsWith("dreanegade",StringComparison.Ordinal) ||
                normalized.StartsWith("rtd",StringComparison.Ordinal) ||
                normalized.StartsWith("soloredis",StringComparison.Ordinal) ||
                normalized=="artisanmastery" || normalized=="hunterlegacy" || normalized=="magicsupremacy" ||
                id==new Guid("79ef876c-1c29-45a4-9299-2b4cf413a1a5") ||
                id==new Guid("879ee7bf-9935-42cb-b737-0ed4e8a5c259") ||
                id==new Guid("f2211700-14bd-4a60-a35e-1dca55a2b3d0");
        }
        internal static bool Restricted(Module module)
        {
            try { return module==null || Restricted(module.Assembly.GetName().Name,module.ModuleVersionId); }
            catch(Exception){return true;}
        }
        }}
