using System;

namespace Oathforge
{
    // Only used inside Jotunn's verified single-threaded registration loop.
    // The game updates these structs in place using already assigned indices.
    // Keep the very first insertion ordinary for lazy initialization.
    internal sealed class BundleSlots
    {
        private readonly int maximum;
        private Array expected, reserved;
        private int used;
        private bool initial=true,closed;
        internal int Grouped {get;private set;}
        internal BundleSlots(Array rows,int count)
        {
            if(rows==null || rows.Rank!=1 || rows.GetLowerBound(0)!=0 ||
                rows.Length>100000 || count<3 || count>8192)throw new ArgumentOutOfRangeException();
            expected=rows;
            used=rows.Length;
            maximum=checked(used+count);
        }
        internal int Length(Array rows)
        {
            return rows!=null && ReferenceEquals(reserved,rows) && !closed ? used : rows.Length;
        }
        internal bool TryAppend<T>(T[] rows,T value,out T[] result)
        {
            result=null;
            if(closed)return false;
            if(!ReferenceEquals(expected,rows) || used>=maximum || !typeof(T).IsValueType ||
                rows.GetType()!=typeof(T[])){closed=true;return false;}
            if(initial)
            {
                result=new T[used+1];
                Array.Copy(rows,result,used);
                initial=false;
            }
            else
            {
                if(reserved==null)
                {
                    result=new T[maximum];
                    Array.Copy(rows,result,used);
                    reserved=result;
                }
                else result=rows;
                ++Grouped;
            }
            result[used++]=value;
            expected=result;
            return true;
        }
        internal Array Finish(Array rows)
        {
            closed=true;
            if(rows==null || !ReferenceEquals(rows,reserved) || used==rows.Length)return rows;
            var final=Array.CreateInstance(rows.GetType().GetElementType(),used);
            Array.Copy(rows,final,used);
            return final;
        }
    }
}
