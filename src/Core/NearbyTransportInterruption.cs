using System.Net.Sockets;

namespace MultiTunnelDL.Core;

internal abstract class NearbyTransportInterruption(string message,Exception error):IOException(message,error)
{
    internal static bool Recoverable(Exception error)=>error is NearbyTransportInterruption or SocketException or
        EndOfStreamException or OperationCanceledException or TimeoutException or RfcommTransportException ||
        error is IOException && error.InnerException!=null && Recoverable(error.InnerException);
}
