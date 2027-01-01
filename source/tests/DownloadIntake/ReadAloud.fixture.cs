using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MultiTunnelDL.Core;

// Runs only in the disconnected guest. Speech samples stay in RAM. The audio device
// receives zeroes only, even if the user has enabled sound on the sandbox desktop.
internal static class SpeakerFixture
{
    static void Require(bool condition,string name){if(!condition)throw new Exception(name);}
    static int Main(){
        try{
            Require(Environment.GetEnvironmentVariable("MTDL_UIA_ISOLATED")=="1" &&
                Environment.CurrentDirectory.Equals(@"C:\mt\dist\Windows",StringComparison.OrdinalIgnoreCase) &&
                Environment.GetEnvironmentVariable("MULTITUNNELDL_DATA")==@"C:\mt\UiData","sandbox");
            OfflineTestGuard.Seal();
            using var ticket=Storage.TryOwn();
            LocalUsers.InitializeStandard();
            new AiPreferences(true,false).Save();
            var voices=LocalSpeech.Voices();
            Console.WriteLine($"voices={voices.Length} ocr={LocalVision.InstalledLanguages().Length}");
            var input=new string('a',259)+"😀 Text "+new string('z',540);
            var parts=LocalSpeech.Parts(input).ToArray();
            Require(string.Concat(parts)==input && parts.All(x=>x.Length<=260 && !char.IsHighSurrogate(x[^1])),"chunk boundary");
            foreach(var s in new[]{"  ","\0",new string('x',32001)}){
                try{LocalSpeech.Parts(s).ToArray();throw new Exception("invalid input");}catch(FormatException){}
            }
            try{LocalSpeech.Samples(new byte[80]);throw new Exception("invalid wave");}catch(FormatException){}
            var speaker=new LocalSpeech();
            int count=0;
            foreach(var voice in voices.Take(4)){
                byte[] captured=null;
                speaker.Render("The download is complete.",voice,new[]{75,100,125,150}[count],CancellationToken.None,(data,offset,bytes,rate,state)=>{
                    Require(bytes>1000 && data.AsSpan(offset,bytes).ContainsAnyExcept((byte)0),"silent speech");
                    Console.WriteLine($"OK nonempty PCM {rate} Hz bytes={bytes}");
                    captured=data;count++;
                });
                Require(captured!=null && !captured.AsSpan().ContainsAnyExcept((byte)0),"clear memory");
            }
            if(count>0){
                using var cancel=new CancellationTokenSource();
                speaker.Paused=true;
                var t=Task.Run(()=>speaker.Read("Abort.",voices[0],100,cancel.Token));
                Thread.Sleep(100);cancel.Cancel();
                try{t.GetAwaiter().GetResult();throw new Exception("not cancelled");}catch(OperationCanceledException){}
                speaker.Paused=false;
                var samples=new byte[44100];
                int calls=0;
                LocalSpeech.Output(samples,0,samples.Length,22050,()=>++calls<3?1:calls<6?0:2);
                Require(calls>=6,"pause, resume, cancel device");
                LocalSpeech.Output(samples,0,4410,22050,()=>0);
                Console.WriteLine("OK virtual device silence, pause, resume, cancellation and completion");
                try{
                    speaker.Render("Just one section.",voices[0],100,CancellationToken.None,(data,offset,bytes,rate,state)=>new AiPreferences(true,true).Save());
                    throw new Exception("late opt-out");
                }catch(FormatException){}
            }
            new AiPreferences(true,true).Save();
            try{LocalSpeech.Voices();throw new Exception("policy bypass");}catch(FormatException){}
            try{speaker.Read("Locked","offline",100,CancellationToken.None);throw new Exception("policy bypass");}catch(FormatException){}
            new AiPreferences(true,false).Save();
            OfflineTestGuard.Verify();
            Console.WriteLine("OK offline guard, boundaries and policy");
            return 0;
        }catch(Exception e){Console.WriteLine(e);return 1;}
    }
}
