using System;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using HarmonyLib;

namespace OathforgeAdaptive
{
    // Compiled independently into either mod. All decisions belong to the
    // calling plugin's main thread. The menu only receives display strings.
    internal static class Recovery
    {
        static RecoveryBook book;
        static UnityEngine.MonoBehaviour presenter;
        static Action<string> output;
        static string name, platform;
        static int thread;
        static bool sealedOnce,includeRoster;
        static long cost;
        internal static bool Enabled => book!=null && book.Enabled && Thread.CurrentThread.ManagedThreadId==thread;
        static void Log(string message)
        {
            try { output?.Invoke("Adaptive "+name+" | "+message); } catch(Exception) {}
        }
        static string HostIdentity()
        {
            var s=new StringBuilder("review.1");
            foreach(var m in new[]{typeof(Recovery).Module,typeof(Paths).Module,
                typeof(Harmony).Module,typeof(UnityEngine.MonoBehaviour).Module})
                s.Append('|').Append(m.ModuleVersionId.ToString("N"));
            foreach(var a in AppDomain.CurrentDomain.GetAssemblies())
            {
                if(a.IsDynamic)continue;
                var id=a.GetName().Name;
                if(id=="assembly_valheim" || id=="assembly_valheim_publicized" || id=="Assembly-CSharp")
                    s.Append('|').Append(id).Append('/').Append(a.ManifestModule.ModuleVersionId.ToString("N"));
            }
            return RecoveryBook.Token(s.ToString());
        }
        internal static string Fingerprint(params string[] items)
        {
            var s=new StringBuilder(platform);
            foreach(string item in items)s.Append('|').Append(item?.Length??-1).Append('/').Append(item);
            return RecoveryBook.Token(s.ToString());
        }
        internal static void Start(UnityEngine.MonoBehaviour host,string component,ConfigFile config,Action<string> log,bool inventory=true)
        {
            if(book!=null)return;
            var start=Stopwatch.GetTimestamp();
            name=component; output=log; thread=Thread.CurrentThread.ManagedThreadId; sealedOnce=false; cost=0;
            try
            {
                if(!config.Bind("Adaptive","Enabled",true,
                    "Allow reviewed update recovery and restart notices. Set false before launch to bypass adaptive paths.").Value)
                { Log("disabled by settings");return; }
                platform=HostIdentity();
                includeRoster=inventory;
                book=new RecoveryBook(RecoveryStore.InProfile(Paths.BepInExRootPath,component),true);
                if(!Enabled){Log("state unavailable, adaptive paths disabled");return;}
                presenter=host;
            }
            catch(Exception){book=null;Log("could not start, adaptive paths disabled");}
            finally{cost=Stopwatch.GetTimestamp()-start;}
        }
        internal static bool Begin(string key,string label,string fp)
        {
            if(!Enabled)return false;
            try{return book.Begin(key,label,fp);}catch(Exception){return false;}
        }
        internal static void Finish(string key,bool ok)
        {
            try{if(Enabled)book.Finish(key,ok);}catch(Exception){Log("could not record validation");}
        }
        internal static void Record(string key,long eligible,long hits)
        {
            try{if(Enabled)book.Record(key,eligible,hits);}catch(Exception){}
        }
        internal static void Observed(string key,long calls)
        {
            try{if(Enabled)book.Observed(key,calls);}catch(Exception){}
        }
        internal static void Decline(string key,string label,string fp,string reason)
        {
            try{if(Enabled)book.Decline(key,label,fp,reason);}catch(Exception){}
        }
        internal static bool WasPending(string key,string fp)
        {
            try{return Enabled && book.WasPending(key,fp);}catch(Exception){return false;}
        }
        internal static void Late(string key,string label,string fp,Func<bool> stillValid=null)
        {
            try{if(Enabled && !sealedOnce)book.Late(key,label,fp,stillValid);}catch(Exception){Log("could not schedule a restart benefit");}
        }
        static string[] Pending()=>Enabled && sealedOnce?book.Pending():new string[0];
        static string[] Status()=>book!=null?book.Status():new string[0];
        static void Shown(){if(Enabled)book.MarkShown();}
        static void Summary()
        {
            if(book==null)return;
            Log(string.Format("added {0}, changed {1}, removed {2}, inventory {3:F2} ms, state I/O {4:F2} ms, writes {5}, storage {6}, changed operations {7}, over limit {8}",
                book.Added,book.Changed,book.Removed,cost*1000.0/Stopwatch.Frequency,
                book.WriteTicks*1000.0/Stopwatch.Frequency,book.Writes,book.Enabled?"ok":"unavailable",book.Reconsidered,book.Overflow));
            foreach(var line in Status())Log(line);
        }
        internal static void Seal()
        {
            if(book==null || sealedOnce || thread!=Thread.CurrentThread.ManagedThreadId)return;
            var start=Stopwatch.GetTimestamp();
            bool complete=true;
            try
            {
                if(includeRoster)using(var sha=SHA256.Create())
                {
                    book.Inventory("platform",HostIdentity(),sha);
                    foreach(var pair in Chainloader.PluginInfos)
                    {
                        var p=pair.Value;
                        if(p?.Metadata?.Version==null || ReferenceEquals(p.Instance,null)){complete=false;continue;}
                        book.Inventory("plugin/"+pair.Key,RecoveryBook.Token(p.Metadata.Version+"|"+
                            p.Instance.GetType().Module.ModuleVersionId.ToString("N"),sha),sha);
                    }
                }
                else foreach(var p in Chainloader.PluginInfos.Values)
                    if(p?.Metadata?.Version==null || ReferenceEquals(p.Instance,null)){complete=false;break;}
            }
            catch(Exception){complete=false;}
            cost+=Stopwatch.GetTimestamp()-start;
            try
            {
                book.Seal(complete);
                sealedOnce=true;
                // Avoid starting UI coroutines or reflecting on the menu when
                // there is no confirmed restart benefit for this component.
                if(complete && book.HasPending)
                {
                    try { Notice.Register(presenter,name,Pending,Status,Shown,Log); }
                    catch(Exception){Log("menu unavailable");}
                }
                presenter=null;
                Summary();
            }
            catch(Exception){Log("inventory incomplete");}
        }
        internal static void EndReview()
        {
            try{book?.EndReview();}catch(Exception){}
        }
        internal static void Stop()
        {
            try{if(name!=null)Notice.Unregister(name);}catch(Exception){}
            EndReview();
            try{Summary();}catch(Exception){}
            book=null;output=null;name=null;platform=null;presenter=null;sealedOnce=false;
        }
    }
}
