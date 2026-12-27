using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using HarmonyLib;
using OathforgeAdaptive;

namespace Oathforge
{
    internal sealed partial class TranslationFiles
    {
        private sealed class Adaptation
        {
            internal string Key,Label,Fingerprint;
            internal readonly HashSet<string> Masks=new HashSet<string>(StringComparer.Ordinal);
            internal MethodInfo Loader,Callback,Search;
            internal Patch Registration;
            internal int Calls,Hits,Eligible;
            internal bool Retired,FailedRead;
        }
        private readonly HashSet<MethodBase> reviewed=new HashSet<MethodBase>();
        private readonly Dictionary<MethodBase,Adaptation> adapted=new Dictionary<MethodBase,Adaptation>();
        private long checkTicks;

        private static bool Registered(Adaptation entry) =>
            SameOwner(Harmony.GetPatchInfo(entry.Loader),entry.Callback,entry.Registration);
        private static bool SameOwner(Patches info,MethodInfo callback,Patch original)
        {
            if(original==null || !MatchesOwner(info,callback))return false;
            foreach(var p in info.Postfixes)
                if(p.PatchMethod==callback)return ReferenceEquals(original,p);
            return false;
        }
        private static bool MatchesOwner(Patches info,MethodInfo callback)
        {
            if(info==null || info.ILManipulators.Count!=0)return false;
            foreach(var p in info.Prefixes)if(p.PatchMethod==callback)return false;
            int count=0;
            foreach(var p in info.Postfixes)
            {
                if(p.PatchMethod!=callback)continue;
                if(++count!=1 || !TranslationCallsite.Registration(p.owner,p.priority,true,
                    p.before?.Length??0,p.after?.Length??0))return false;
            }
            return count==1;
        }

        private static bool Live(Adaptation entry)
        {
            return Recovery.Enabled && !entry.Retired && Registered(entry) &&
                (entry.Search==entry.Callback || Compatible(entry.Callback,false)) &&
                !ResourcePolicy.Restricted(entry.Callback.Module);
        }
        // Invoked only at a loader boundary. Keep the proof, transaction and
        // rollback confined to one new module. Never replay a translation.
        private void Consider(MethodInfo loader,Patch p,MethodInfo callback)
        {
            if(!Recovery.Enabled || reviewed.Count>=48 || !reviewed.Add(callback))return;
            long start=Stopwatch.GetTimestamp();
            try
            {
                var module=callback.Module;
                var name=module.Assembly.GetName();
                string id="language."+UpdateIndex.Token(name.Name).Substring(0,24);
                foreach(var active in adapted.Values)if(active.Key==id)return;
                string title=name.Name+" language lookup";
                string stamp=Recovery.Fingerprint("shared-language-1",name.FullName,module.ModuleVersionId.ToString("N"),
                    loader.Module.ModuleVersionId.ToString("N"),loader.Name,callback.MetadataToken.ToString(),
                    p.owner??"",p.priority.ToString(),(p.before?.Length??0).ToString(),(p.after?.Length??0).ToString(),
                    "SharedLocalization=true","ReuseTranslationRows=true");
                var entry=new Adaptation{Key=id,Label=title,Fingerprint=stamp,Loader=loader,Callback=callback,Registration=p};
                if(!Registered(entry))
                {
                    Recovery.Decline(id,title,stamp,"Unexpected localization registration, order or owner");
                    return;
                }
                var target=TranslationCallsite.Probe(callback,loader.DeclaringType);
                entry.Search=target;
                if(target==null || !Live(entry) || !Compatible(target,false) ||
                    candidates.Count>=96 || candidates.Contains(target) || disabled || !Free(GetFiles))
                {
                    Recovery.Decline(id,title,stamp,"Unverified search operation or conflicting hook");
                    return;
                }
                if(!Recovery.Begin(id,title,stamp))return;
                bool kept=false;
                try
                {
                    adapted.Add(target,entry);
                    candidates.Add(target);
                    TryAttach(target,()=>ApplyEdit(target),
                        ()=>OurEdit(target) && Live(entry) && Free(GetFiles),()=>RemoveEdit(target));
                    kept=installed.Contains(target);
                }
                finally
                {
                    if(!kept)adapted.Remove(target);
                    Recovery.Finish(id,kept);
                }
            }
            catch(Exception e){log?.LogDebug("Language adaptation skipped. "+e.GetType().Name);}
            finally{checkTicks+=Stopwatch.GetTimestamp()-start;}
        }
        // Recheck the current owner at use. A late conflict retires just this
        // entry. Do not edit the Harmony chain while its method is running.
        private bool Verify(Adaptation entry,bool compatible)
        {
            long start=Stopwatch.GetTimestamp();
            ++entry.Calls;
            try
            {
                if(compatible && Live(entry))return true;
            }
            catch(Exception){ }
            finally{checkTicks+=Stopwatch.GetTimestamp()-start;}
            entry.Retired=true;
            return false;
        }
        private void ReportAdaptations()
        {
            try
            {
                int eligible=0,calls=0,reused=0,retired=0;
                foreach(var e in adapted.Values)
                {
                    calls+=e.Calls;
                    eligible+=e.Eligible;
                    reused+=e.Hits;
                    if(e.Retired)
                    {
                        ++retired;
                        Recovery.Decline(e.Key,e.Label,e.Fingerprint,e.FailedRead?"Original file query failed":"Localization registration or hook changed");
                    }
                    Recovery.Record(e.Key,e.Eligible,e.Hits);
                }
                if(reviewed.Count>0)
                    log?.LogInfo("Language adaptations reviewed="+reviewed.Count+" installed="+adapted.Count+
                        " retired="+retired+" calls="+calls+" eligible="+eligible+" reused="+reused+" original="+(calls-reused)+
                        " checkMs="+(checkTicks*1000.0/Stopwatch.Frequency).ToString("F2"));
            }
            catch(Exception){ }
            adapted.Clear();
        }
    }
}
