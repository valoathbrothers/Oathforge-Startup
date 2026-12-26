using System;

namespace Oathforge
{
    internal sealed class NameStats
    {
        internal long sourceHits, candidateHits, fresh, checks, writes, nonmatches;
        internal bool stopped;
    }

    // The caller always reads the current asset reference. Only the name is reused.
    // All arrays and references belong to one invocation of one menu callback.
    internal sealed class MenuAssetNames<T> where T : class
    {
        private readonly NameStats stats;
        private readonly Func<T,string> read;
        private T[] assets;
        private string[] names;
        private T source;
        private string current;
        private bool refresh;
        private int sample;

        internal MenuAssetNames(NameStats stats, Func<T,string> read)
        {
            this.stats = stats;
            this.read = read;
        }

        internal void Begin(T[] items, bool reuse)
        {
            source = null;
            current = null;
            if (stats.stopped) return;
            if (items == null || items.Length == 0 ||
                (assets != null && assets.Length != items.Length) ||
                (reuse && !ReferenceEquals(assets, items)))
            {
                stats.stopped = true;
                return;
            }
            if (names == null) names = new string[items.Length];
            assets = items;
            refresh = !reuse;
            sample = (sample + 1) & 63;
        }

        internal void Assigned()
        {
            // The setter may select a different object even for an equal name.
            source = null;
            current = null;
            stats.writes++;
        }

        // There is no write, callback or yield between consecutive misses.
        // Compare those managed strings here. Hand every match and every live
        // sample back to the original loop. After a write current is null.
        internal int Advance(int index)
        {
            int next=index+1;
            if(refresh || stats.stopped || current==null || names==null)return next;
            while(next<names.Length && (next & 63)!=sample)
            {
                string name=names[next];
                if(name==null || string.Equals(current,name,StringComparison.Ordinal))break;
                ++next;
            }
            stats.nonmatches+=next-index-1;
            return next;
        }

        private string Fresh(T value, string expected)
        {
            stats.fresh++;
            string actual = read(value);
            if (expected != null)
            {
                stats.checks++;
                if (!string.Equals(actual, expected, StringComparison.Ordinal)) stats.stopped = true;
            }
            return actual;
        }

        internal string Source(T value, int index)
        {
            if (stats.stopped || ReferenceEquals(value, null)) return read(value);
            bool same = ReferenceEquals(value, source) && current != null;
            if (same && !refresh && (index & 63) != sample)
            {
                stats.sourceHits++;
                return current;
            }
            source = value;
            current = Fresh(value, same ? current : null);
            return current;
        }

        internal string Candidate(T value, int index)
        {
            if (stats.stopped) return read(value);
            if (assets == null || (uint)index >= (uint)assets.Length ||
                ReferenceEquals(value, null) || !ReferenceEquals(value, assets[index]))
            {
                stats.stopped = true;
                return read(value);
            }
            string known = names[index];
            if (!refresh && known != null && (index & 63) != sample)
            {
                stats.candidateHits++;
                return known;
            }
            return names[index] = Fresh(value, known);
        }
    }
}
