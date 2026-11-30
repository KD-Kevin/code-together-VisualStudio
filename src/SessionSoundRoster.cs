using System;
using System.Collections.Generic;

namespace CodeTogether.VisualStudio
{
    [Flags]
    internal enum SessionSound { None = 0, Join = 1, Disconnect = 2 }

    internal sealed class SessionSoundRoster
    {
        private HashSet<int> previous = new HashSet<int>(), incoming = new HashSet<int>();
        private bool initialized, sharesLocalIdentity, reconnecting;

        internal SessionSound Observe(int localAdapterCount, IReadOnlyList<int> peers)
        {
            if (localAdapterCount == 0) return SessionSound.None;
            sharesLocalIdentity = localAdapterCount > 1;
            incoming.Clear();
            for (int i = 0; i < peers.Count; i++) incoming.Add(peers[i]);
            SessionSound sound = SessionSound.None;
            if (!initialized)
            {
                initialized = true;
                if (!sharesLocalIdentity && !reconnecting) sound = SessionSound.Join;
                reconnecting = false;
            }
            else
            {
                if (!previous.IsSupersetOf(incoming)) sound |= SessionSound.Join;
                if (!incoming.IsSupersetOf(previous)) sound |= SessionSound.Disconnect;
            }
            var prior = previous;
            previous = incoming;
            incoming = prior;
            return sound;
        }

        internal SessionSound Leave(bool reconnecting)
        {
            SessionSound sound = initialized && !sharesLocalIdentity && !reconnecting ? SessionSound.Disconnect : SessionSound.None;
            this.reconnecting = reconnecting;
            initialized = false;
            previous.Clear();
            return sound;
        }
    }
}
