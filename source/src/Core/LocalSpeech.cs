using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;

namespace MultiTunnelDL.Core;

// One explicitly requested reading. Never retain a recording or pass text to the shell.
public sealed class LocalSpeech
{
    public const int Limit=32000;
    private volatile bool paused;
    public bool Paused {get=>paused;set=>paused=value;}
    [UnmanagedFunctionPointer(CallingConvention.StdCall,CharSet=CharSet.Unicode)]
    private delegate int VoiceList([Out]StringBuilder names,int capacity);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    internal delegate int State();
    [UnmanagedFunctionPointer(CallingConvention.StdCall,CharSet=CharSet.Unicode)]
    private delegate int Synth(string text,string voice,int speed,State check,[Out]byte[] wave,int capacity,out int size);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int Play(IntPtr samples,int bytes,int rate,State check);

    public static string[] Voices()
    {
        AiPreferences.RequireLocal();
        var names=new StringBuilder(32768);
        int hr=LocalVision.Function<VoiceList>("InstalledSpeechVoices")(names,names.Capacity);
        AiPreferences.RequireLocal();
        if(hr<0)throw new NotSupportedException(I18n.Diagnostic("The local Windows voices could not be loaded.", "30bda438fbe0"));
        return names.ToString().Split('\n',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.Ordinal).ToArray();
    }

    internal static IEnumerable<string> Parts(string text)
    {
        if(string.IsNullOrWhiteSpace(text))throw new FormatException(I18n.Diagnostic("Please select text for reading.", "7f0c8ee55a93"));
        if(text.Length>Limit)throw new FormatException(I18n.Diagnostic("Please mark a maximum of 32,000 characters for reading.", "91ecf413bbf7"));
        if(text.Contains('\0'))throw new FormatException("The marked section contains binary data.");
        for(int start=0;start<text.Length;)
        {
            int stop=Math.Min(text.Length,start+260);
            if(stop<text.Length)
            {
                int cut=text.LastIndexOfAny(['.','!','?','\n'],stop-1,stop-start);
                if(cut<start+75)cut=text.LastIndexOfAny([' ','\t','\n'],stop-1,stop-start);
                if(cut>=start)stop=cut+1;
                if(char.IsHighSurrogate(text[stop-1]))stop--;
            }
            var part=text[start..stop];
            if(!string.IsNullOrWhiteSpace(part))yield return part;
            start=stop;
        }
    }

    // System speech is PCM16 mono. Skip extra RIFF chunks instead of assuming a 44-byte header.
    internal static (int Offset,int Bytes,int Rate) Samples(ReadOnlySpan<byte> wave)
    {
        static FormatException Bad()=>new("Windows did not provide a supported language format.");
        if(wave.Length<44 || !wave[..4].SequenceEqual("RIFF"u8) || !wave[8..12].SequenceEqual("WAVE"u8))throw Bad();
        long end=8L+BinaryPrimitives.ReadUInt32LittleEndian(wave[4..]);
        if(end>wave.Length)throw Bad();
        int rate=0;
        for(int i=12;i<=end-8;){
            int bytes=BinaryPrimitives.ReadInt32LittleEndian(wave[(i+4)..]);
            if(bytes<0 || bytes>end-i-8)throw Bad();
            var body=wave.Slice(i+8,bytes);
            var tag=wave.Slice(i,4);
            if(tag.SequenceEqual("fmt "u8)){
                if(bytes<16 || rate!=0 || BinaryPrimitives.ReadUInt16LittleEndian(body)!=1 ||
                    BinaryPrimitives.ReadUInt16LittleEndian(body[2..])!=1 ||
                    BinaryPrimitives.ReadUInt16LittleEndian(body[12..])!=2 ||
                    BinaryPrimitives.ReadUInt16LittleEndian(body[14..])!=16)throw Bad();
                rate=BinaryPrimitives.ReadInt32LittleEndian(body[4..]);
                if(rate is <8000 or >96000 || BinaryPrimitives.ReadInt32LittleEndian(body[8..])!=2*rate)throw Bad();
            }
            if(tag.SequenceEqual("data"u8)){
                if(rate==0 || bytes<2 || bytes%2!=0)throw Bad();
                return (i+8,bytes,rate);
            }
            i+=8+bytes+(bytes&1);
        }
        throw Bad();
    }

    public void Read(string text,string voice,int speed,CancellationToken token)
        =>Render(text,voice,speed,token,Output);

    internal static void Output(byte[] wave,int offset,int bytes,int rate,State check)
    {
        if(offset<0 || bytes<2 || offset>wave.Length-bytes)throw new ArgumentOutOfRangeException(nameof(bytes));
        var pin=GCHandle.Alloc(wave,GCHandleType.Pinned);
        try{
            int hr=LocalVision.Function<Play>("PlaySpeechPcm")(pin.AddrOfPinnedObject()+offset,bytes,rate,check);
            if(hr<0 && check()!=2)throw new NotSupportedException(I18n.Diagnostic("No usable audio output. The text remains readable.", "1c1523f1fb69"));
        }finally{pin.Free();}
    }

    internal void Render(string text,string voice,int speed,CancellationToken token,Action<byte[],int,int,int,State> sink)
    {
        token.ThrowIfCancellationRequested();
        AiPreferences.RequireLocal();
        if(string.IsNullOrWhiteSpace(voice) || voice.Contains('\0') || voice.Length>256 || speed is <75 or >150)
            throw new FormatException(I18n.Diagnostic("Please choose a local voice and a suitable pace.", "51b9077d8f11"));
        var parts=Parts(text).ToArray();
        var synth=LocalVision.Function<Synth>("SpeakPlainText");
        bool revoked=false;
        long next=0;
        int Check(){
            if(token.IsCancellationRequested || revoked)return 2;
            // Never let an exception cross the native callback boundary.
            try{
                long now=Environment.TickCount64;
                if(now>=next){next=now+200;revoked=AiPreferences.Load().LocalDisabled;}
                return revoked?2:paused?1:0;
            }catch{revoked=true;return 2;}
        }
        void Ready(){
            while(Check()==1)token.WaitHandle.WaitOne(35);
            token.ThrowIfCancellationRequested();
            if(revoked)throw new FormatException(I18n.Diagnostic("Local AI is disabled. Reading aloud is over.", "45805edbe056"));
            AiPreferences.RequireLocal();
        }
        var wave=new byte[8388608];
        try{
            foreach(var part in parts){
                Ready();
                int hr=synth(part,voice,speed,Check,wave,wave.Length,out int size);
                Ready();
                if(hr<0)throw new NotSupportedException(I18n.Diagnostic("The Windows Voice could not read this section aloud.", "0b73d7ec6793"));
                var pcm=Samples(wave.AsSpan(0,size));
                sink(wave,pcm.Offset,pcm.Bytes,pcm.Rate,Check);
                Ready();
                Array.Clear(wave,0,size);
            }
        }finally{Array.Clear(wave);}
    }
}
