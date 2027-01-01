using System.Buffers.Binary;

namespace MultiTunnelDL.Core;

internal static partial class Torrent
{
    // Only connected, observed bitfields and HAVE frames count. Tracker totals,
    // search-result counts and file names alone are not evidence of a source.
    internal sealed class PieceAvailability(int pieceCount)
    {
        private readonly object gate = new();
        private readonly HashSet<Session> peers = [];

        internal Session Join()
        {
            var peer = new Session(this);
            lock (gate) peers.Add(peer);
            return peer;
        }

        internal int? Sources(int index, bool local = false)
        {
            if ((uint)index >= (uint)pieceCount) return null;
            lock (gate)
            {
                int count = 0;
                bool known = false;
                foreach (var peer in peers)
                {
                    if (peer.Has(index) is not {} has) continue;
                    known = true;
                    if (has) count++;
                }
                if (known && local) count++;
                return count > 0 ? count : null;
            }
        }

        private int Count => pieceCount;
        internal sealed class Session(PieceAvailability owner) : IDisposable
        {
            private byte[]? bits;
            private bool complete;
            internal void Frame(ReadOnlySpan<byte> message)
            {
                if (message.IsEmpty || message[0] is not (4 or 5)) return;
                lock (owner.gate)
                {
                    int length = (owner.Count + 7) / 8;
                    if (message[0] == 5 && message.Length == length + 1 && bits == null && length > 0)
                    {
                        bits = message[1..].ToArray();
                        complete = true;
                    }
                    else if (message[0] == 4 && message.Length == 5)
                    {
                        int piece = BinaryPrimitives.ReadInt32BigEndian(message[1..]);
                        if ((uint)piece >= (uint)owner.Count) return;
                        bits ??= new byte[length];
                        bits[piece / 8] |= (byte)(128 >> (piece % 8));
                    }
                }
            }

            internal bool? Has(int piece) => bits != null && (bits[piece / 8] & (128 >> piece % 8)) != 0
                ? true : complete ? false : null;

            public void Dispose() { lock (owner.gate) owner.peers.Remove(this); }
        }
    }
}
