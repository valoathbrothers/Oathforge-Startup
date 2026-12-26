using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;

namespace Oathforge
{
    // Assembly membership is fixed for a completed runtime module. Each call
    // still uses the assemblies currently loaded, in the runtime's own order.
    // Never memoize a name, miss, exception, partial list or dynamic assembly.
    internal sealed class StartupTypes
    {
        internal static readonly MethodInfo GetTypes=typeof(Assembly).GetMethod("GetTypes",Type.EmptyTypes);
        private static readonly Type Runtime=typeof(string).Assembly.GetType();
        private const int MaxTypes=98000;
        private readonly Dictionary<Assembly,Type[]> seen=new Dictionary<Assembly,Type[]>();
        private int types,misses,hits,bypassed;
        private long scanTicks,reuseTicks;

        internal Type[] Read(Assembly owner)
        {
            if(owner==null || owner.GetType()!=Runtime || owner.IsDynamic || owner.ReflectionOnly)
            {
                ++bypassed;
                return owner.GetTypes();
            }
            long start=Stopwatch.GetTimestamp();
            if(seen.TryGetValue(owner,out var found))
            {
                var result=(Type[])found.Clone();
                ++hits;
                reuseTicks+=Stopwatch.GetTimestamp()-start;
                return result;
            }
            ++misses;
            // Throw exactly where Harmony normally handles a failed enumeration.
            var complete=owner.GetTypes();
            if(complete.Length<=MaxTypes-types && seen.Count<512 && !seen.ContainsKey(owner) &&
                Array.IndexOf(complete,null)<0)
            {
                seen.Add(owner,(Type[])complete.Clone());
                types+=complete.Length;
            }
            scanTicks+=Stopwatch.GetTimestamp()-start;
            return complete;
        }
        internal void Clear(){seen.Clear();}
        internal string Summary=>"typeReads="+misses+" typeHits="+hits+" bypass="+bypassed+
            " typeCount="+types+" scanMs="+scanTicks*1000/Stopwatch.Frequency+
            " reuseMs="+reuseTicks*1000/Stopwatch.Frequency;
    }
}
