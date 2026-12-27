using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace OathforgeAdaptive
{
    // Private to one component in one profile. Files never supply paths, code or
    // a positive capability. Every positive decision still requires the live guard.
    internal sealed class RecoveryStore
    {
        const string Header="Oathforge recovery 1 ";
        const int MaxBytes=73728;
        const int ChangeLength=195;
        internal const int Limit=512;
        readonly string directory;
        bool retainRevision;
        FileStream revision;
        internal readonly string FileName;
        internal RecoveryStore(string directory,string component)
        {
            if(component!="Performance" && component!="Startup")throw new ArgumentException("component");
            this.directory=directory;
            FileName=Path.Combine(directory,"Oathforge-"+component+".state");
        }
        static bool LocalName(string directory)
        {
            return !string.IsNullOrEmpty(directory) && directory.Length<=185 &&
                Path.IsPathRooted(directory) && !directory.StartsWith(@"\\",StringComparison.Ordinal) &&
                !directory.StartsWith("//",StringComparison.Ordinal) &&
                string.Equals(Path.GetFullPath(directory),directory,StringComparison.OrdinalIgnoreCase) &&
                new DriveInfo(Path.GetPathRoot(directory)).DriveType==DriveType.Fixed;
        }
        static bool Local(string directory)
        {
            if(!LocalName(directory))return false;
            for(var dir=new DirectoryInfo(directory);dir!=null;dir=dir.Parent)
                if(!dir.Exists || (dir.Attributes&FileAttributes.ReparsePoint)!=0)return false;
            return true;
        }
        internal static RecoveryStore InProfile(string root,string component)
        {
            if(string.IsNullOrEmpty(root))throw new ArgumentException("Missing loader root");
            var directory=Path.Combine(root,"cache");
            var store=new RecoveryStore(directory,component);
            // Windows enforces deny-write and deny-delete sharing for the
            // lifetime of this handle. Elsewhere re-read the exact contents.
            store.retainRevision=Environment.OSVersion.Platform==PlatformID.Win32NT;
            if(!LocalName(directory))throw new IOException("Unsupported cache path");
            if(!Directory.Exists(directory))
            {
                // BepInEx can skip creating the cache when its assembly cache is off.
                // Only create the fixed child of a pre-existing, plain local root.
                if(!Local(root))throw new IOException("Unsupported loader directory");
                Directory.CreateDirectory(directory);
            }
            return store;
        }
        bool Plain()
        {
            if(!Local(directory))return false;
            try{return (File.GetAttributes(FileName)&(FileAttributes.Directory|FileAttributes.ReparsePoint))==0;}
            catch(FileNotFoundException){return true;}
        }
        internal static bool Hex(string token)
        {
            if(token==null || token.Length!=64)return false;
            return HexAt(token,0);
        }
        static bool HexAt(string text,int offset)
        {
            for(int i=offset;i<offset+64;++i)
            {
                char c=text[i];
                if(!(c>='0' && c<='9' || c>='A' && c<='F'))return false;
            }
            return true;
        }
        static string ReadBounded(FileStream input)
        {
            if(input.Length>MaxBytes)return null;
            var data=new byte[(int)input.Length];int pos=0;
            while(pos<data.Length)
            {
                int n=input.Read(data,pos,data.Length-pos);
                if(n<=0)return null;
                pos+=n;
            }
            return Encoding.ASCII.GetString(data);
        }
        static string ReadBounded(string path)
        {
            using(var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read))
                return ReadBounded(input);
        }
        internal void EndReview()
        {
            retainRevision=false;
            ReleaseRevision();
        }
        void ReleaseRevision()
        {
            var prior=revision;
            revision=null;
            prior?.Dispose();
        }
        string last,tail;
        byte[] buffer;
        internal bool HasChanges {get;private set;}
        internal bool CanAppend=>tail!=null && last!=null && last.Length<=MaxBytes-ChangeLength;
        internal int Writes {get;private set;}
        bool Matches(FileStream stream)
        {
            if(last==null || stream.Length!=last.Length)return false;
            if(buffer==null)buffer=new byte[4096];
            int pos=0;
            while(pos<last.Length)
            {
                int n=stream.Read(buffer,0,Math.Min(buffer.Length,last.Length-pos));
                if(n<=0)return false;
                for(int i=0;i<n;i++)if(buffer[i]!=last[pos++])return false;
            }
            return true;
        }
        internal bool Intact(bool review=false)
        {
            if(revision!=null)return true;
            FileStream stream=null;
            try
            {
                if(last==null || !Plain())return false;
                stream=new FileStream(FileName,FileMode.Open,FileAccess.Read,FileShare.Read);
                if(!Matches(stream))return false;
                if(review && retainRevision){revision=stream;stream=null;}
                return true;
            }
            catch(Exception){return false;}
            finally{stream?.Dispose();}
        }
        internal bool Read(Dictionary<string,string> target)
        {
            ReleaseRevision();
            last=tail=null;HasChanges=false;
            if(!Plain())throw new IOException("Unsupported cache directory");
            if(!File.Exists(FileName))return false;
            var input=new FileStream(FileName,FileMode.Open,FileAccess.Read,FileShare.Read);
            try
            {
                bool ok=Parse(last=ReadBounded(input),target);
                if(ok && retainRevision && target.Values.Any(value=>value[0]=='O'))
                {
                    revision=input;
                    input=null;
                }
                return ok;
            }
            finally{input?.Dispose();}
        }
        bool Parse(string data,Dictionary<string,string> target)
        {
            if(data==null || (data.StartsWith("Oathforge recovery ",StringComparison.Ordinal) &&
                !data.StartsWith(Header,StringComparison.Ordinal)))
                throw new InvalidDataException("Unsupported state format");
            int split=Header.Length+64;
            if(data.Length<=split || data[split]!='\n')return false;
            // Find the end by the snapshot's fixed row boundary, even if the
            // very first '+' was damaged. The snapshot must still verify.
            int end=split+1;
            while(data.Length-end>=130 && data[end]!='+' && data[end+129]=='\n')end+=130;
            var body=data.Substring(split+1,end-split-1);
            var digest=RecoveryBook.Token(body);
            if(body.Length%130!=0 || body.Length/130>Limit || data.Substring(0,split)!=Header+digest)return false;
            var parsed=new Dictionary<string,string>(body.Length/130,StringComparer.Ordinal);
            for(int i=0;i<body.Length;i+=130)
            {
                if(body[i+129]!='\n' || "IAFOPND".IndexOf(body[i+64])<0 ||
                    !HexAt(body,i) || !HexAt(body,i+65))return false;
                var key=body.Substring(i,64);
                if(parsed.ContainsKey(key))return false;
                parsed.Add(key,body.Substring(i+64,65));
            }
            // A failed final write must not erase the earlier in-flight marker.
            // Only complete, ordered A (begin), O (success) and F (failure)
            // changes may extend the ordinary snapshot. Never trust a partial
            // record as a success, a restart request or a new permission.
            HasChanges=end<data.Length;
            while(end<data.Length)
            {
                if(data.Length-end<ChangeLength || data[end]!='+' || data[end+194]!='\n' ||
                   "AOF".IndexOf(data[end+65])<0 || !HexAt(data,end+1) || !HexAt(data,end+66))break;
                var key=data.Substring(end+1,64);
                var value=data.Substring(end+65,65);
                string expected=RecoveryBook.Token(digest+key+value);
                if(data.Substring(end+130,64)!=expected || (!parsed.ContainsKey(key) && parsed.Count>=Limit))break;
                parsed[key]=value;
                digest=expected;end+=ChangeLength;
            }
            foreach(var row in parsed)target.Add(row.Key,row.Value);
            if(end!=data.Length)return false;
            tail=digest;
            return true;
        }
        // A single verified change is much smaller than a mod inventory.
        // Hold exclusive access through the durable write and its readback.
        // The final Seal folds all changes back into a replacement snapshot.
        internal bool Append(string id,string value)
        {
            ReleaseRevision();
            if(!CanAppend || !Plain() || !Hex(id) || value.Length!=65 ||
                "AOF".IndexOf(value[0])<0 || !HexAt(value,1))return false;
            string digest=RecoveryBook.Token(tail+id+value);
            string change="+"+id+value+digest+"\n";
            var bytes=Encoding.ASCII.GetBytes(change);
            using(var stream=new FileStream(FileName,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
            {
                if(File.Exists(FileName+".lock") || !Matches(stream))return false;
                stream.Write(bytes,0,bytes.Length);
                stream.Flush(true);
                if(stream.Length!=last.Length+ChangeLength)return false;
                stream.Position=last.Length;
                int pos=0;
                while(pos<bytes.Length)
                {
                    int n=stream.Read(buffer,0,bytes.Length-pos);
                    if(n<=0)return false;
                    for(int i=0;i<n;i++)if(buffer[i]!=bytes[pos++])return false;
                }
            }
            last+=change;tail=digest;HasChanges=true;Writes++;
            return true;
        }
        internal bool Save(Dictionary<string,string> rows)
        {
            ReleaseRevision();
            if(rows.Count>Limit)return false;
            var text=new StringBuilder(rows.Count*130);
            foreach(var item in rows.OrderBy(x=>x.Key,StringComparer.Ordinal))
                text.Append(item.Key).Append(item.Value).Append('\n');
            string body=text.ToString(), digest=RecoveryBook.Token(body), data=Header+digest+"\n"+body;
            if(data.Length>MaxBytes || !Plain())return false;
            if(data==last)return Intact();
            string tmp=FileName+"."+Guid.NewGuid().ToString("N")+".tmp";
            bool created=false;
            try
            {
                // Only the first writer may replace the revision it read. A competing
                // instance keeps the ordinary path. Never open or delete its lock.
                using(var lease=new FileStream(FileName+".lock",FileMode.CreateNew,FileAccess.Write,FileShare.None,
                    1,FileOptions.DeleteOnClose))
                {
                    if(last==null ? File.Exists(FileName) : !Intact())return false;
                    using(var stream=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                    {
                        created=true;
                        var bytes=Encoding.ASCII.GetBytes(data);
                        stream.Write(bytes,0,bytes.Length);stream.Flush(true);
                    }
                    if(!Plain())return false;
                    if(last!=null)File.Replace(tmp,FileName,null);
                    else File.Move(tmp,FileName);
                    created=false;
                    if(!Plain() || ReadBounded(FileName)!=data)return false;
                    Writes++;last=data;tail=digest;HasChanges=false;return true;
                }
            }
            finally{if(created && File.Exists(tmp))File.Delete(tmp);}
        }
    }

    internal sealed class RecoveryBook
    {
        // A begun, F failed, O installed, P scheduled, N notified, D declined,
        // I inventory. An installed marker never authorizes a future installation.
        internal static string Token(string value)
        {
            using(var sha=SHA256.Create())return Token(value,sha);
        }
        internal static string Token(string value,SHA256 sha)
        {
            const string alphabet="0123456789ABCDEF";
            var bytes=sha.ComputeHash(Encoding.UTF8.GetBytes(value));
            var result=new char[64];
            for(int i=0;i<32;i++)
            {
                result[i*2]=alphabet[bytes[i]>>4];
                result[i*2+1]=alphabet[bytes[i]&15];
            }
            return new string(result);
        }
        readonly RecoveryStore store;
        readonly Dictionary<string,string> rows=new Dictionary<string,string>(StringComparer.Ordinal);
        readonly Dictionary<string,string> inventory=new Dictionary<string,string>(StringComparer.Ordinal);
        readonly HashSet<string> seen=new HashSet<string>(StringComparer.Ordinal);
        readonly Dictionary<string,string> pending=new Dictionary<string,string>(StringComparer.Ordinal);
        readonly Dictionary<string,Func<bool>> validators=new Dictionary<string,Func<bool>>(StringComparer.Ordinal);
        readonly Dictionary<string,string> labels=new Dictionary<string,string>(StringComparer.Ordinal);
        readonly Dictionary<string,string> states=new Dictionary<string,string>(StringComparer.Ordinal);
        readonly HashSet<string> active=new HashSet<string>(StringComparer.Ordinal);
        readonly Dictionary<string,string> keys=new Dictionary<string,string>(StringComparer.Ordinal);
        readonly bool previous;
        bool sealedInventory,dirty,replaceSnapshot;
        Dictionary<string,string> displaced;
        internal bool Enabled {get;private set;}
        internal int Commits {get;private set;}
        internal int Writes=>store.Writes;
        internal int Changed {get;private set;}
        internal int Reconsidered {get;private set;}
        internal int Overflow {get;private set;}
        internal int Added {get;private set;}
        internal int Removed {get;private set;}
        internal long WriteTicks {get;private set;}
        internal RecoveryBook(RecoveryStore store,bool enabled)
        {
            this.store=store;
            if(!enabled)return;
            try{previous=store.Read(rows);dirty=!previous;Enabled=true;}catch{Enabled=false;}
        }
        void Put(string id,string value)
        {
            if(rows.TryGetValue(id,out var prior) && prior==value)return;
            rows[id]=value;dirty=true;
        }
        bool Commit(string operation=null)
        {
            if(!Enabled)return false;
            long start=Stopwatch.GetTimestamp();
            try
            {
                if(operation!=null && !replaceSnapshot && !sealedInventory && store.CanAppend)
                {
                    if(store.Append(operation,rows[operation])){Commits++;return true;}
                }
                else if((!dirty && !store.HasChanges) || store.Save(rows))
                {dirty=false;replaceSnapshot=false;Commits++;return true;}
            }
            catch(Exception){}
            finally{WriteTicks+=Stopwatch.GetTimestamp()-start;}
            pending.Clear();validators.Clear();Enabled=false;return false;
        }
        internal void Inventory(string name,string hash,SHA256 sha=null)
        {
            if(!Enabled || sealedInventory || !RecoveryStore.Hex(hash))return;
            string key=sha==null?Token("module/"+name):Token("module/"+name,sha);
            if(inventory.Count>=RecoveryStore.Limit-96 && !inventory.ContainsKey(key)){++Overflow;return;}
            inventory[key]="I"+hash;
        }
        string Key(string key)
        {
            if(string.IsNullOrEmpty(key) || key.Length>60)return null;
            if(keys.TryGetValue(key,out var id))return id;
            if(keys.Count>=96)return null;
            foreach(var c in key)if(!char.IsLetterOrDigit(c) && c!='-' && c!='.' && c!='_')return null;
            return keys[key]=Token("operation/"+key);
        }
        string Visit(string key,string label,string fp)
        {
            if(!Enabled || !RecoveryStore.Hex(fp))return null;
            var id=Key(key);
            if(id==null || active.Contains(id))return null;
            if(rows.Count>=RecoveryStore.Limit && !rows.ContainsKey(id))
            {
                // A changing pack can fill every slot before old feature IDs
                // expire at Seal. Borrow one inventory hint, never a failure or
                // an activation marker. Store the whole bounded snapshot.
                var hint=rows.FirstOrDefault(item=>item.Value[0]=='I');
                if(hint.Key==null || sealedInventory){++Overflow;return null;}
                if(displaced==null)displaced=new Dictionary<string,string>(StringComparer.Ordinal);
                displaced[hint.Key]=hint.Value;
                rows.Remove(hint.Key);dirty=replaceSnapshot=true;
            }
            if(!seen.Contains(id) && rows.TryGetValue(id,out var prior) && prior.Substring(1)!=fp)Reconsidered++;
            seen.Add(id);
            labels[id]=string.IsNullOrEmpty(label)?"Oathforge":label;
            return id;
        }
        internal bool WasPending(string key,string fp)
        {
            var id=Key(key);
            return Enabled && previous && id!=null && rows.TryGetValue(id,out var prior) && (prior=="P"+fp || prior=="N"+fp);
        }
        internal bool Begin(string key,string label,string fp)
        {
            string id=Visit(key,label,fp);
            if(id==null)return false;
            pending.Remove(id);validators.Remove(id);
            rows.TryGetValue(id,out var old);
            if(old=="A"+fp || old=="F"+fp)
            {
                states[id]=old[0]=='A'?"previous attempt interrupted":"failed validation";
                Put(id,"F"+fp);
                return false;
            }
            active.Add(id);
            states[id]="checking";
            if(old=="O"+fp)
            {
                // A different launch can have recorded a new failure after
                // we read the snapshot. Verify it without any new writes.
                long start=Stopwatch.GetTimestamp();
                bool same=store.Intact(true);
                WriteTicks+=Stopwatch.GetTimestamp()-start;
                if(same)return true; // a known operation must still pass its live check
                pending.Clear();validators.Clear();active.Remove(id);
                states[id]="state changed during review";Enabled=false;
                return false;
            }
            Put(id,"A"+fp);
            if(Commit(id))return true;
            active.Remove(id);
            states[id]="storage unavailable";return false;
        }
        internal void Finish(string key,bool success)
        {
            var id=Key(key);
            if(id==null || !active.Remove(id) || !rows.TryGetValue(id,out var previousRow))return;
            string next=(success?"O":"F")+previousRow.Substring(1);
            states[id]=success?"installed, awaiting use":"failed validation";
            if(previousRow!=next){Put(id,next);Commit(id);}
        }
        internal void Record(string key,long eligible,long hits)
        {
            var id=Key(key);
            if(id==null || !labels.ContainsKey(id) || !rows.TryGetValue(id,out var state) || state[0]!='O')return;
            states[id]=eligible<0 || hits<0 || hits>eligible?"inconsistent counts":
                eligible==0?"idle":hits==0?"eligible but no reuse":"reuse "+hits+"/"+eligible;
        }
        internal void Observed(string key,long calls)
        {
            var id=Key(key);
            if(id==null || !labels.ContainsKey(id) || !rows.TryGetValue(id,out var state) || state[0]!='O')return;
            states[id]=calls<0?"inconsistent counts":calls==0?"idle":"optimized calls "+calls;
        }
        internal void Decline(string key,string label,string fp,string reason)
        {
            var id=Visit(key,label,fp);if(id==null)return;
            pending.Remove(id);validators.Remove(id);
            states[id]=reason;
            if(!rows.TryGetValue(id,out var prev) || (prev!="F"+fp && prev!="A"+fp))
            {
                Put(id,"D"+fp);
                if(sealedInventory || prev=="N"+fp || prev=="P"+fp)Commit();
            }
        }
        internal void Late(string key,string label,string fp,Func<bool> stillValid=null)
        {
            if(sealedInventory)return;
            string id=Visit(key,label,fp);
            if(id==null)return;
            rows.TryGetValue(id,out var old);
            if(old=="P"+fp || old=="N"+fp || old=="F"+fp || old=="A"+fp || old=="O"+fp)return;
            Put(id,"P"+fp);pending.Remove(id);validators.Remove(id);
            if(!Commit())return;
            states[id]="next launch";
            if(previous)
            {
                pending[id]=labels[id];
                if(stillValid!=null)validators[id]=stillValid;
            }
        }
        internal bool HasPending => Enabled && pending.Count!=0;
        internal string[] Pending()
        {
            if(!HasPending)return new string[0];
            if(!store.Intact()){pending.Clear();validators.Clear();Enabled=false;return new string[0];}
            bool expired=false;
            foreach(var item in validators.ToArray())
            {
                if(!pending.ContainsKey(item.Key))continue;
                try { if(item.Value())continue; } catch(Exception){}
                if(!validators.TryGetValue(item.Key,out var current) || current!=item.Value)continue;
                pending.Remove(item.Key);
                validators.Remove(item.Key);
                states[item.Key]="restart benefit expired";
                Put(item.Key,"D"+rows[item.Key].Substring(1));
                expired=true;
            }
            if(expired && !Commit())return new string[0];
            return pending.Values.Distinct().OrderBy(s=>s,StringComparer.Ordinal).ToArray();
        }
        internal string[] Status() => states.OrderBy(x=>x.Key,StringComparer.Ordinal).Select(x=>labels[x.Key]+" - "+x.Value).ToArray();
        internal void MarkShown()
        {
            if(!Enabled || pending.Count==0)return;
            foreach(var id in pending.Keys)if(rows[id][0]=='P')Put(id,"N"+rows[id].Substring(1));
            pending.Clear();validators.Clear();Commit();
        }
        internal void Seal(bool inventoryComplete=true)
        {
            EndReview();
            if(!Enabled || sealedInventory)return;
            sealedInventory=true;
            if(!inventoryComplete)
            {
                // Only retire claims we scheduled in this launch. An older
                // confirmed claim should survive an unrelated partial load.
                foreach(var id in states.Keys.ToArray())
                {
                    if(rows[id][0]!='P')continue;
                    Put(id,"D"+rows[id].Substring(1));
                    states[id]="loader incomplete";
                }
                pending.Clear();validators.Clear();
            }
            foreach(var id in rows.Keys.ToArray())
            {
                if(!inventoryComplete || seen.Contains(id) || inventory.ContainsKey(id))continue;
                if(rows[id][0]=='I')Removed++;
                rows.Remove(id);dirty=true;
            }
            if(displaced!=null)
            {
                foreach(var hint in displaced)
                {
                    if(inventoryComplete && !inventory.ContainsKey(hint.Key)){++Removed;continue;}
                    if(rows.Count<RecoveryStore.Limit)Put(hint.Key,hint.Value);
                    else ++Overflow;
                }
                displaced=null;
            }
            foreach(var item in inventory)
            {
                if(rows.TryGetValue(item.Key,out var old))
                {
                    if(item.Value==old)continue;
                    ++Changed;
                }
                else
                {
                    if(rows.Count>=RecoveryStore.Limit){++Overflow;continue;}
                    ++Added;
                }
                Put(item.Key,item.Value);
            }
            inventory.Clear();
            Commit();
        }
        internal void EndReview()=>store.EndReview();
    }
}
