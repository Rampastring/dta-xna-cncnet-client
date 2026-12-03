using System;

namespace DTAClient.Domain.Multiplayer.CnCNet
{
    public class MapSharingHashEventArgs : EventArgs
    {
        public MapSharingHashEventArgs(string sha1) : this(sha1, false)
        {
        }

        internal MapSharingHashEventArgs(string sha1, bool mapNotFound)
        {
            SHA1 = sha1;
            MapNotFound = mapNotFound;
        }

        public string SHA1 { get; private set; }

        public bool MapNotFound { get; }
    }
}
