using System;using System.IO; namespace Oathforge { internal static class IndexSafety {
internal static bool Hex(string value)
        {
            if(value.Length!=64)return false;
            foreach(char c in value)if(!(c>='0' && c<='9' || c>='A' && c<='F'))return false;
            return true;
        }
        internal static bool IsPlain(string file)
        {
            return (File.GetAttributes(file)&(FileAttributes.Directory|FileAttributes.ReparsePoint))==0;
        }
        internal static bool LocalDirectory(string path)
        {
            if(path.Length<3 || path.Length>170 || !char.IsLetter(path[0]) || path[1]!=':' || path[2]!='\\' ||
                path.IndexOf(':',2)>=0 || !string.Equals(Path.GetFullPath(path),path,StringComparison.Ordinal))return false;
            if(new DriveInfo(path.Substring(0,3)).DriveType!=DriveType.Fixed)return false;
            for(var d=new DirectoryInfo(path); d!=null; d=d.Parent)
                if(!d.Exists || (d.Attributes&FileAttributes.ReparsePoint)!=0)return false;
            return true;
        }
        }}
