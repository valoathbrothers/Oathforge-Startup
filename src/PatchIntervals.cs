using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using MonoMod.Cil;
using MonoMod.RuntimeDetour;

namespace Oathforge
{
    // Private trial only. Count paired notifications from the existing patch
    // framework. Never request, veto or postpone a patch. Ignore unmatched events.
    internal sealed class PatchIntervals : IDisposable
    {
        private readonly Thread owner=Thread.CurrentThread;
        private MethodBase method;
        private long started,ticks;
        private int calls,overlaps;
        private volatile bool recording;
        private sealed class Sample { internal long Ticks; internal int Count, Window; }
        private int window=1,within;
        private long withinTicks;
        private readonly Dictionary<MethodBase,Sample> totals=new Dictionary<MethodBase,Sample>();
        internal int Count=>calls;
        internal long Milliseconds=>ticks*1000/Stopwatch.Frequency;
        internal int Incomplete=>overlaps+(method==null?0:1);

        internal static PatchIntervals Listen()
        {
            if(typeof(ILHook).Module.ModuleVersionId!=new Guid("4e2760c7-517c-4ea7-9c63-3d67e84b319f") ||
                typeof(ILContext).Module.ModuleVersionId!=new Guid("6733e342-b5b5-49bb-a815-373898724469"))return null;
            var sample=new PatchIntervals();
            if(Interlocked.CompareExchange(ref ILHook.OnDetour,sample.Begin,null)!=null)return null;
            if(Interlocked.CompareExchange(ref Detour.OnDetour,sample.End,null)!=null)
            {
                sample.Dispose();
                return null;
            }
            sample.recording=true;
            return sample;
        }
        internal bool Begin(ILHook unused,MethodBase source,ILContext.Manipulator callback)
        {
            if(recording && Thread.CurrentThread==owner && source!=null)
            {
                if(method!=null)++overlaps;
                method=source;
                started=Stopwatch.GetTimestamp();
            }
            return true;
        }
        internal bool End(Detour unused,MethodBase source,MethodBase target)
        {
            if(recording && Thread.CurrentThread==owner && method!=null && ReferenceEquals(method,source))
            {
                long delta=Stopwatch.GetTimestamp()-started;
                ticks+=delta;
                ++calls;
                method=null;
                try
                {
                    if(!totals.TryGetValue(source,out var sample) && totals.Count<4096)
                        totals.Add(source,sample=new Sample());
                    if(sample!=null)
                    {
                        if(sample.Window==window){++within;withinTicks+=delta;}
                        sample.Window=window;
                        ++sample.Count;
                        sample.Ticks+=delta;
                    }
                }
                catch(Exception) { /* Do not let a timing failure obstruct a real patch. */ }
            }
            return true;
        }
        internal void Reset(){method=null;started=ticks=0;calls=overlaps=0;++window;}
        internal string Summary()
        {
            long all=totals.Values.Sum(x=>x.Ticks);
            long repeated=totals.Values.Where(x=>x.Count>1).Sum(x=>x.Ticks);
            return "targets="+totals.Count+" repeatTargets="+totals.Values.Count(x=>x.Count>1)+
                " allMs="+(all*1000/Stopwatch.Frequency)+" repeatTargetsMs="+(repeated*1000/Stopwatch.Frequency)+
                " laterInPlugin="+within+" laterInPluginMs="+(withinTicks*1000/Stopwatch.Frequency)+
                " top="+string.Join(" ",totals.OrderByDescending(x=>x.Value.Ticks).Take(15).Select(x=>
                    x.Key.DeclaringType?.Name+"."+x.Key.Name+"("+x.Value.Count+")="+
                    (x.Value.Ticks*1000/Stopwatch.Frequency)));
        }
        private static void Remove<T>(ref T field,T listener) where T:Delegate
        {
            T before,after;
            do
            {
                before=Volatile.Read(ref field);
                after=(T)Delegate.Remove(before,listener);
            }
            while(!ReferenceEquals(before,Interlocked.CompareExchange(ref field,after,before)));
        }
        public void Dispose()
        {
            recording=false;
            Remove(ref ILHook.OnDetour,Begin);
            Remove(ref Detour.OnDetour,End);
            Reset();
            totals.Clear();
        }
    }
}
