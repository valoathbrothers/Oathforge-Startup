using System;

namespace Oathforge
{
    // One file, one startup call, bounded groups. Let two growing registrations
    // finish normally before attempting any grouping, including on a fresh file.
    internal sealed class LayoutBatch
    {
        private readonly Action write;
        private readonly Func<bool> ready;
        private int previous,observed;
        private bool stopped,writing;
        internal bool Open {get;private set;}
        internal bool Pending {get;private set;}
        internal int Binds,Defaults,Flushes,Covered,Groups;
        internal LayoutBatch(Action write,Func<bool> ready)
        {
            this.write=write; this.ready=ready;
        }
        internal void Begin()
        {
            if(stopped || writing)return;
            if(Open){Stop();return;}
            Open=true;
            ++Groups;
        }
        // Return true only to omit this particular automatic Save. An ordinary
        // Save of the same object already includes every pending registration.
        internal bool Bind(bool eligible,int count)
        {
            if(!Open || writing)return false;
            if(!eligible)
            {
                if(Pending)++Covered;
                Pending=false;
                return false;
            }
            if(count<=previous){Cancel();return false;}
            previous=count;
            if(observed++<2)return false;
            if(observed==3 && !ready()){Cancel();return false;}
            ++Binds;
            Pending=true;
            return true;
        }
        internal bool Join()
        {
            if(!Open || !Pending || writing)return false;
            ++Defaults;
            return true;
        }
        // Used only when the same file will now be saved synchronously.
        internal void Cancel()
        {
            Bind(false,0);
            stopped=true;
            Open=false;
        }
        internal void Stop()
        {
            stopped=true;
            End();
        }
        internal void End()
        {
            Open=false;
            if(!Pending)return;
            Pending=false;
            writing=true;
            try { write(); ++Flushes; }
            catch { stopped=true;throw; }
            finally { writing=false; }
        }
    }
}
