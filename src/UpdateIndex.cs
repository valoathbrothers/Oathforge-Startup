using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Oathforge
{
    // Diagnostic hints only. No path or permission is ever obtained from this file.
    internal sealed class UpdateIndex
    {
        internal const string Name="OathforgePublic-plugins.v1";
        const string Header="Oathforge plugin inventory 1";
        const int Maximum=4096;
        readonly SortedDictionary<string,string> rows = new SortedDictionary<string,string>(StringComparer.Ordinal);
        readonly string root;
        bool complete=true;
        internal int Added, Updated, Removed, Unchanged, Unknown;
        internal bool Complete=>complete;
        internal UpdateIndex(string path){root=path;}
        internal void Incomplete(){complete=false;}
        internal static string Token(string value)
        {
            using(var hash=SHA256.Create())
                return BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(value))).Replace("-","");
        }

        internal void Record(string path,long length,long ticks,Guid id)
        {
            if(rows.Count>=Maximum || !path.StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
            {complete=false;return;}
            string slot=Token(path.Substring(root.Length+1).ToUpperInvariant());
            if(rows.ContainsKey(slot)){complete=false;return;}
            if(id==Guid.Empty)Unknown++;
            rows.Add(slot,Token(id.ToString("N")+"|"+length+"|"+ticks));
        }

        static SortedDictionary<string,string> Read(string path)
        {
            var prior=new SortedDictionary<string,string>(StringComparer.Ordinal);
            if(!IndexSafety.IsPlain(path))throw new IOException();
            using(var f=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read))
            using(var reader=new StreamReader(f,Encoding.ASCII,false))
            {
                if(f.Length>Maximum*132+128 || reader.ReadLine()!=Header)throw new InvalidDataException();
                string line;
                while((line=reader.ReadLine())!=null)
                {
                    if(line.Length!=129 || line[64]!=' ' || prior.Count>=Maximum ||
                       !IndexSafety.Hex(line.Substring(0,64)) || !IndexSafety.Hex(line.Substring(65)))
                        throw new InvalidDataException();
                    prior.Add(line.Substring(0,64),line.Substring(65));
                }
            }
            return prior;
        }

        internal string Snapshot(string parent)
        {
            try
            {
                var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach(var pair in BepInEx.Bootstrap.Chainloader.PluginInfos)
                {
                    var p=pair.Value;
                    if(p==null || string.IsNullOrEmpty(p.Location) || p.Instance==null) continue;
                    var file=new FileInfo(p.Location);
                    if(!seen.Add(file.FullName))continue;
                    if(!IndexSafety.IsPlain(file.FullName)){Incomplete();break;}
                    Record(file.FullName,file.Length,file.LastWriteTimeUtc.Ticks,p.Instance.GetType().Module.ModuleVersionId);
                }
                if(seen.Count==0)Incomplete();
                return Commit(parent);
            }
            catch(Exception){return "Plugin inventory unavailable. Normal checks retained.";}
        }

        internal string Commit(string parent)
        {
            try
            {
                if(!complete || !IndexSafety.LocalDirectory(parent))
                    return "Plugin inventory incomplete. Prior snapshot retained.";
                string path=Path.Combine(parent,Name);
                bool exists=File.Exists(path);
                var previous=exists?Read(path):new SortedDictionary<string,string>(StringComparer.Ordinal);
                Added=Updated=Removed=Unchanged=0;
                foreach(var row in rows)
                {
                    if(!previous.TryGetValue(row.Key,out string old))Added++;
                    else if(old!=row.Value)Updated++;
                    else Unchanged++;
                    previous.Remove(row.Key);
                }
                Removed=previous.Count;
                if(!exists || Added+Updated+Removed>0)
                {
                    string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
                    bool created=false;
                    try
                    {
                        using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                        {
                            created=true;
                            using(var writer=new StreamWriter(output,Encoding.ASCII))
                            {
                                writer.WriteLine(Header);
                                foreach(var row in rows)writer.WriteLine(row.Key+" "+row.Value);
                            }
                        }
                        if(!exists)File.Move(temp,path);
                        else if(IndexSafety.IsPlain(path))File.Replace(temp,path,null);
                        else throw new IOException();
                    }
                    finally{if(created && File.Exists(temp) && IndexSafety.IsPlain(temp))File.Delete(temp);}
                }
                return "Plugin inventory added="+Added+" updated="+Updated+" removed="+Removed+
                    " unchanged="+Unchanged+" unrecognized="+Unknown;
            }
            catch(Exception e){return "Plugin inventory unavailable ("+e.GetType().Name+"). Normal checks retained.";}
        }
    }
}
