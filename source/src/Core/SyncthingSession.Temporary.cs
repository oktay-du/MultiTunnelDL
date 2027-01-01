using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

internal sealed partial class SyncthingSession
{
    private sealed class PartialAnnouncements
    {
        internal SyncthingSharedFolder.TemporaryFile? Offer;
        internal readonly HashSet<int> Indexes=[];
    }

    private bool TemporarySourceAllowed(BepFile file)
    {
        if(!review.SharePartial||!Allowed()||continuous==null||!continuous.MayTransfer(file.Name))return false;
        lock(gate)return connectionStop!=null&&remote.GetValueOrDefault(file.Name)?.Revision==file.Revision;
    }

    private bool TemporaryAllowed(SyncthingSharedFolder.TemporaryFile offer)
    {
        try
        {
            return review.SharePartial&&review.Mode=="send-receive"&&Allowed()&&continuous!=null&&
                continuous.MayTransfer(offer.File.Name)&&offer.Partial.Opened&&offer.Permitted()&&
                ReferenceEquals(shared?.Temporary,offer);
        }
        catch(Exception error)when(error is IOException or UnauthorizedAccessException or ObjectDisposedException){return false;}
    }

    private byte[] ProgressMessage(BepFile file,bool forget,IEnumerable<int> indexes)
    {
        var update=new List<NearbyWire.Field>
        {
            NearbyWire.Integer(1,forget?1:0),NearbyWire.Text(2,file.Name),NearbyWire.Data(3,file.Version)
        };
        if(!forget)
        {
            update.Add(NearbyWire.Integer(5,file.BlockSize));
            update.AddRange(indexes.Select(index=>NearbyWire.Integer(4,index)));
        }
        return NearbyWire.Write(NearbyWire.Text(1,review.Folder),NearbyWire.Data(2,NearbyWire.Write(update.ToArray())));
    }

    private async Task AnnounceTemporary(PartialAnnouncements previous,CancellationToken token)
    {
        var offer=shared?.Temporary;
        if(offer!=null&&!TemporaryAllowed(offer))offer=null;
        int[] current=offer?.Partial.AvailableBlocks()??[];
        bool reset=!ReferenceEquals(offer,previous.Offer)||!previous.Indexes.IsSubsetOf(current);
        if(reset&&previous.Offer!=null&&previous.Indexes.Count>0)
            await Write(SyncthingBep.Progress,ProgressMessage(previous.Offer.File,true,[]),token).ConfigureAwait(false);
        if(reset)
        {
            previous.Offer=offer;previous.Indexes.Clear();
        }
        if(offer!=null)
        {
            foreach(var batch in current.Where(index=>!previous.Indexes.Contains(index)).Chunk(2048))
            {
                if(!TemporaryAllowed(offer))break;
                await Write(SyncthingBep.Progress,ProgressMessage(offer.File,false,batch),token).ConfigureAwait(false);
                previous.Indexes.UnionWith(batch);
            }
        }
        Update(old=>old with{PublishedTemporaryBlocks=previous.Indexes.Count});
    }

    private async Task<byte[]?> ReadSharedTemporary(string name,long offset,long length,byte[] expected,long? number,CancellationToken token)
    {
        var offer=shared?.Temporary;
        if(offer==null||offer.File.Name!=name||!TemporaryAllowed(offer)||offset<0||
            length<0||length>SyncthingBep.MaximumBlock||offer.File.BlockSize<=0)return null;
        long index=offset/offer.File.BlockSize;
        if(index>=offer.File.Blocks.Length||number.HasValue&&number.Value!=index)return null;
        var block=offer.File.Blocks[(int)index];
        if(block.Offset!=offset||block.Size!=length||!CryptographicOperations.FixedTimeEquals(block.Hash,expected))return null;
        try
        {
            var data=await offer.Partial.ReadVerified((int)index,token).ConfigureAwait(false);
            if(data==null||!TemporaryAllowed(offer))return null;
            return data;
        }
        catch(IOException){return null;}
    }
}