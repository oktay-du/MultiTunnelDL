namespace MultiTunnelDL.Core;

internal sealed record AirPlaySendAudioFormat(string Mode,int Compression,int Rate,int Bits,int Frames,long Mask,string Label,string Mime,bool Buffered=false)
{
    internal int FrameBytes=>2*(Bits/8);
    internal int PacketBytes=>Frames*FrameBytes;
    internal bool Aac=>Compression is 4 or 8;
    internal bool Eld=>Compression==8;
    internal bool Alac=>Compression==2;
    internal bool Available(long? formats,long? bufferedFormats=null,bool ptp=false)=>Buffered?
        ptp&&bufferedFormats.HasValue&&(bufferedFormats.Value&Mask)!=0:formats.HasValue?(formats.Value&Mask)!=0:Mode=="raop";
    internal static readonly AirPlaySendAudioFormat[] Modes=
    [
        new("raop",1,44100,16,352,0x800,"PCM · 44,1 kHz · 16 Bit","audio/L16"),
        new("raop-pcm48",1,48000,16,352,0x8000,"PCM · 48 kHz · 16 Bit","audio/L16"),
        new("raop-alac",2,44100,16,352,0x40000,"ALAC · 44,1 kHz · 16 Bit","audio/alac"),
        new("raop-alac24",2,44100,24,352,0x80000,"ALAC · 44,1 kHz · 24 Bit","audio/alac"),
        new("raop-alac48",2,48000,16,352,0x100000,"ALAC · 48 kHz · 16 Bit","audio/alac"),
        new("raop-alac48-24",2,48000,24,352,0x200000,"ALAC · 48 kHz · 24 Bit","audio/alac"),
        new("raop-aac",4,44100,16,1024,0x400000,"AAC-LC · 44,1 kHz","audio/aac"),
        new("raop-aac48",4,48000,16,1024,0x800000,"AAC-LC · 48 kHz","audio/aac"),
        new("raop-eld",8,44100,16,512,0x1000000,"AAC-ELD · 44,1 kHz · FDK-AAC","audio/aac"),
        new("raop-eld48",8,48000,16,512,0x2000000,"AAC-ELD · 48 kHz · FDK-AAC","audio/aac"),
        new("raop-buffered-pcm",1,44100,16,352,0x800,"Buffered · PCM · 44.1 kHz","audio/L16",true),
        new("raop-buffered-pcm48",1,48000,16,352,0x8000,"Buffered · PCM · 48 kHz","audio/L16",true),
        new("raop-buffered-alac",2,44100,16,352,0x40000,"Buffered · ALAC · 44.1 kHz · 16 bits","audio/alac",true),
        new("raop-buffered-alac24",2,44100,24,352,0x80000,"Buffered · ALAC · 44.1 kHz · 24 bits","audio/alac",true),
        new("raop-buffered-alac48",2,48000,16,352,0x100000,"Buffered · ALAC · 48 kHz · 16 bits","audio/alac",true),
        new("raop-buffered-alac48-24",2,48000,24,352,0x200000,"Buffered · ALAC · 48 kHz · 24 bits","audio/alac",true),
        new("raop-buffered-aac",4,44100,16,1024,0x400000,"Buffered · AAC-LC · 44.1 kHz","audio/aac",true),
        new("raop-buffered-aac48",4,48000,16,1024,0x800000,"Buffered · AAC-LC · 48 kHz","audio/aac",true)
    ];
    internal static AirPlaySendAudioFormat Pcm=>Modes[0];
    internal static AirPlaySendAudioFormat? Find(string mode)=>Modes.FirstOrDefault(item=>item.Mode==mode);

    internal bool ValidEldConfig(byte[] config)
    {
        if(!Eld||config.Length<4||config.Length>64)return false;
        int prefix=(config[0]<<16)|(config[1]<<8)|config[2];
        int expected=(31<<19)|(7<<13)|((Rate==44100?4:3)<<9)|(2<<5)|(Frames==480?16:0);
        // ELD with two channels, resilience and spectral-band replication off.
        return prefix==expected;
    }

    internal string[] EncoderOptions()=>Eld?
        ["-c:a","libfdk_aac","-profile:a","aac_eld","-frame_length",Frames.ToString(System.Globalization.CultureInfo.InvariantCulture),
         "-eld_sbr","0","-b:a","160k","-f","matroska","-cluster_time_limit","100","-flush_packets","1","pipe:1"]:
        ["-c:a","aac","-profile:a","aac_low","-b:a","192k","-f","adts","pipe:1"];

    internal Func<CancellationToken,Task<byte[]?>> AacReader(Stream input)
    {
        if(!Eld)return token=>ReadAac(input,token);
        var reader=new WebRtcEncodedMatroska(input,false,true,eld:this);
        return async token=>(await reader.ReadNext(token).ConfigureAwait(false))?.Data;
    }

    // The encoder emits ADTS on stdout. Only the single AAC-LC access unit
    // belongs in the encrypted AirPlay RTP payload.
    internal async Task<byte[]?> ReadAac(Stream input,CancellationToken token)
    {
        byte[] header=new byte[7];
        int first=await input.ReadAsync(header.AsMemory(0,1),token).ConfigureAwait(false);
        if(first==0)return null;
        await input.ReadExactlyAsync(header.AsMemory(1),token).ConfigureAwait(false);
        int sampleIndex=(header[2]>>2)&15,channels=((header[2]&1)<<2)|(header[3]>>6);
        int length=((header[3]&3)<<11)|(header[4]<<3)|(header[5]>>5);
        bool crc=(header[1]&1)==0;
        int headerLength=crc?9:7;
        if(header[0]!=0xff||(header[1]&0xf6)!=0xf0||(header[2]>>6)!=1||
            sampleIndex!=(Rate==44100?4:3)||channels!=2||(header[6]&3)!=0||length<=headerLength||length>8191)
            throw new FormatException(I18n.Diagnostic("FFmpeg does not provide a suitable single AAC-LC package.", "a3b0ac2f6dcc"));
        if(crc)
        {
            byte[] checksum=new byte[2];await input.ReadExactlyAsync(checksum,token).ConfigureAwait(false);
        }
        byte[] payload=new byte[length-headerLength];
        await input.ReadExactlyAsync(payload,token).ConfigureAwait(false);
        return payload;
    }
}