namespace MultiTunnelDL.Core;

// Native FLAC metadata is confined to the header; audio bytes are always passed through.
internal sealed class FlacRadioTitles(Action<long,string> publish)
{
    private readonly byte[] header=new byte[4];
    private int headerUsed,remaining,commentUsed,blocks;
    private long offset,blockOffset;
    private bool signature=true,stopped,last;
    private byte[]? comment;
    internal void Append(ReadOnlySpan<byte> data)
    {
        while(!stopped&&data.Length>0)
        {
            if(remaining>0)
            {
                int take=Math.Min(remaining,data.Length);
                if(comment!=null)
                {
                    data[..take].CopyTo(comment.AsSpan(commentUsed));
                    commentUsed+=take;
                }
                remaining-=take;offset+=take;data=data[take..];
                if(remaining>0)continue;
                if(comment!=null)
                {
                    if(OggRadioTitles.CommentTitle(comment,false) is {Length:>0} title)publish(blockOffset,title);
                    comment=null;
                }
                if(last){stopped=true;return;}
                continue;
            }
            int count=Math.Min(header.Length-headerUsed,data.Length);
            data[..count].CopyTo(header.AsSpan(headerUsed));headerUsed+=count;offset+=count;data=data[count..];
            if(headerUsed!=header.Length)continue;
            headerUsed=0;
            if(signature)
            {
                signature=false;
                if(!header.AsSpan().SequenceEqual("fLaC"u8))stopped=true;
                continue;
            }
            blockOffset=offset-4;
            byte kind=(byte)(header[0]&127);
            last=(header[0]&128)!=0;
            remaining=(header[1]<<16)|(header[2]<<8)|header[3];
            if(++blocks>128||offset>16L*1024*1024||kind==127||
                blocks==1&&(kind!=0||remaining!=34))
            {stopped=true;return;}
            if(kind==4&&remaining is >0 and <=1024*1024)
            {
                comment=new byte[remaining];commentUsed=0;
            }
            if(remaining==0&&last)stopped=true;
        }
    }
}
