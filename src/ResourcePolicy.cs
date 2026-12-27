using System;
using System.Reflection;

namespace Oathforge
{
    internal static class ResourcePolicy
    {
        private static readonly Guid First=new Guid("79ef876c-1c29-45a4-9299-2b4cf413a1a5");
        private static readonly Guid Second=new Guid("879ee7bf-9935-42cb-b737-0ed4e8a5c259");
        private static readonly Guid Third=new Guid("f2211700-14bd-4a60-a35e-1dca55a2b3d0");
        private static readonly char[] Invalid={'\0',':','*','?','"','<','>','|'};

        // A rebuilt module can change both its MVID and its suffix. Match
        // family beginnings at word boundaries, ignoring punctuation inside.
        private static bool Prefix(string text,int at,string family)
        {
            int n=0;
            for(int i=at;i<text.Length;++i)
            {
                char c=text[i];
                if(!char.IsLetterOrDigit(c))continue;
                if(char.ToLowerInvariant(c)!=family[n++])return false;
                if(n==family.Length)return true;
            }
            return false;
        }
        private static bool RestrictedName(string text)
        {
            if(string.IsNullOrEmpty(text))return true;
            bool any=false;
            for(int i=0;i<text.Length;++i)
            {
                if(!char.IsLetterOrDigit(text[i]) || (i>0 && char.IsLetterOrDigit(text[i-1])))continue;
                any=true;
                switch(char.ToLowerInvariant(text[i]))
                {
                    case 'd': if(Prefix(text,i,"dreanegade"))return true;break;
                    case 'r': if(Prefix(text,i,"rtd"))return true;break;
                    case 's': if(Prefix(text,i,"soloredis"))return true;break;
                    case 'a': if(Prefix(text,i,"artisanmastery"))return true;break;
                    case 'h': if(Prefix(text,i,"hunterlegacy"))return true;break;
                    case 'm': if(Prefix(text,i,"magicsupremacy"))return true;break;
                }
            }
            return !any;
        }
        internal static bool Restricted(string name,Guid id)
        {
            return id==Guid.Empty || id==First || id==Second || id==Third || RestrictedName(name);
        }

        // Pure path check. Do not inspect the player name, profile name or
        // directories above the trusted plugin root. No directory walk or I/O.
        internal static bool RestrictedPackage(string path,string root)
        {
            if(string.IsNullOrEmpty(path) || string.IsNullOrEmpty(root))return true;
            root=root.Replace('\\','/').TrimEnd('/');
            path=path.Replace('\\','/');
            bool drive=root.Length>=3 && root[1]==':' && root[2]=='/' &&
                ((root[0]>='A' && root[0]<='Z') || (root[0]>='a' && root[0]<='z'));
            if(!drive && (!root.StartsWith("/",StringComparison.Ordinal) ||
               root.StartsWith("//",StringComparison.Ordinal)))return true;
            int start=root.Length+1;
            if(path.Length<=start+4 || path[root.Length]!='/' ||
               !path.StartsWith(root,drive?StringComparison.OrdinalIgnoreCase:StringComparison.Ordinal) ||
               !path.EndsWith(".dll",StringComparison.OrdinalIgnoreCase) ||
               path.IndexOfAny(Invalid,start)>=0)return true;
            for(;;)
            {
                int end=path.IndexOf('/',start);
                bool last=end<0;
                if(last)end=path.Length-4;
                if(end<=start || path[end-1]=='.' || char.IsWhiteSpace(path[end-1]) ||
                   RestrictedName(path.Substring(start,end-start)))return true;
                if(last)return false;
                start=end+1;
            }
        }
        internal static bool Restricted(Module module)
        {
            try
            {
                if(module==null || module.GetType()!=typeof(ResourcePolicy).Module.GetType())return true;
                var assembly=module.Assembly;
                return assembly==null || assembly.GetType()!=typeof(ResourcePolicy).Assembly.GetType() ||
                    assembly.IsDynamic || assembly.ManifestModule!=module ||
                    Restricted(assembly.GetName().Name,module.ModuleVersionId) ||
                    RestrictedPackage(assembly.Location,BepInEx.Paths.PluginPath);
            }
            catch(Exception){return true;}
        }
    }
}
