using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace MultiTunnelDL.Core;

internal sealed record BroadcastCaptionTrack(int Id,string Name,string? Language,bool Default,bool Forced,bool HearingImpaired,bool Bitmap=false);
internal sealed record BroadcastCaptionStatus(BroadcastCaptionTrack[] Tracks,int Selected,string State,int Segments,int Gaps);
internal sealed record BroadcastCaptionCue(long Start,long End,string Text,CaptionBitmap? Image=null,CaptionTextStyle? Layout=null);

// The provider never gets a renderer URI. Each playback has its own bounded
// text buffer; only the selected track is fetched by the protected transport.
internal sealed class BroadcastCaptions
{
    private readonly object gate=new();
    private BroadcastCaptionTrack[] tracks=[];
    private readonly bool recording;
    private readonly HashSet<BroadcastCaptionCue> unique=[];
    private readonly List<BroadcastCaptionCue> cues=[];
    private readonly List<long> discontinuities=[];
    private int selected,segments,gaps,characters;
    private long imageCharacters;
    private bool selectionMade;
    private long generation,viewPosition;
    private string state="unavailable";
    private TaskCompletionSource changed=new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal BroadcastCaptions(bool recording=false)=>this.recording=recording;

    internal void Configure(BroadcastCaptionTrack[] available,int initial)
    {
        lock(gate)
        {
            tracks=available.ToArray();
            discontinuities.Clear();
            selectionMade=false;
            SelectCore(tracks.Any(t=>t.Id==initial)?initial:0);
        }
    }
    internal void Select(int id)
    {
        lock(gate)
        {
            if(recording || id!=0 && !tracks.Any(t=>t.Id==id))
                throw new FormatException(I18n.Diagnostic("Select an available subtitle track.", "e4910ecd8c6e"));
            selectionMade=true;
            if(id!=selected)SelectCore(id);
        }
    }
    internal void Restore(int id)
    {
        lock(gate)
        {
            if(recording)return;
            int next=tracks.Any(track=>track.Id==id)?id:0;
            if(next!=selected)SelectCore(next);
            selectionMade=false;
        }
    }
    private void SelectCore(int id)
    {
        selected=id;generation++;
        cues.Clear();unique.Clear();characters=segments=gaps=0;imageCharacters=0;
        state=tracks.Length==0?"unavailable":id==0?"off":"waiting";
        changed.TrySetResult();
        changed=new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
    internal (int Id,long Generation,Task Changed) Selection
    {
        get{lock(gate)return(selected,generation,changed.Task);}
    }
    internal BroadcastCaptionStatus Status
    {
        get{lock(gate)return new(tracks.ToArray(),selected,state,segments,gaps);}
    }
    internal bool UserSelected{get{lock(gate)return selectionMade;}}
    internal bool IsCurrent(long version)
    {
        lock(gate)return version==generation;
    }
    internal void MarkDiscontinuity(long position)
    {
        lock(gate)
        {
            if(position<=0 || discontinuities.Count>0 && position<=discontinuities[^1])return;
            if(discontinuities.Count>=512)discontinuities.RemoveAt(0);
            discontinuities.Add(position);
        }
    }
    internal long? ConfirmedReset(long previous,long after)
    {
        lock(gate)return discontinuities.Where(position=>position>after && Math.Abs(position-previous)<=2000)
            .OrderBy(position=>Math.Abs(position-previous)).Select(position=>(long?)position).FirstOrDefault();
    }
    internal void Progress(long version,string status,int addedSegments=0,int missing=0)
    {
        lock(gate)
        {
            if(version!=generation)return;
            state=status;segments+=addedSegments;gaps+=missing;
        }
    }
    internal bool Publish(long version,IEnumerable<BroadcastCaptionCue> incoming)
    {
        lock(gate)
        {
            if(version!=generation)return false;
            foreach(var cue in incoming)
            {
                if(cue.End<=0 || cue.Start>=cue.End || cue.Text.Length>8192 || cue.Image==null&&cue.Text.Length==0 || (cue.Image?.Png.Length??0)>6*1024*1024)continue;
                if(unique.Contains(cue))continue;
                int imageSize=cue.Image?.Png.Length??0;
                if(recording && (cues.Count>=100000 || characters+cue.Text.Length>12*1024*1024||imageCharacters+imageSize>48*1024*1024))
                {state="limit";return false;}
                if(!recording&&imageSize>0&&imageCharacters+imageSize>8*1024*1024)
                {
                    cues.Sort((a,b)=>a.Start.CompareTo(b.Start));
                    int remove=0;
                    while(remove<cues.Count&&imageCharacters+imageSize>8*1024*1024)
                    {
                        var old=cues[remove++];characters-=old.Text.Length;imageCharacters-=old.Image?.Png.Length??0;unique.Remove(old);
                    }
                    cues.RemoveRange(0,remove);
                }
                unique.Add(cue);
                cues.Add(cue);characters+=cue.Text.Length;imageCharacters+=imageSize;
            }
            if(!recording)
            {
                // Retain a few minutes behind the decoder even after a short
                // pause. Cap memory independently of playlist duration.
                RemoveBefore(Math.Max(0,viewPosition-180000));
                if(cues.Count>12000 || characters>2*1024*1024||imageCharacters>8*1024*1024)
                {
                    cues.Sort((a,b)=>a.Start.CompareTo(b.Start));
                    int remove=0;
                    while(remove<cues.Count && (cues.Count-remove>10000 || characters>1536*1024||imageCharacters>6*1024*1024))
                    {
                        var cue=cues[remove++];characters-=cue.Text.Length;imageCharacters-=cue.Image?.Png.Length??0;unique.Remove(cue);
                    }
                    cues.RemoveRange(0,remove);
                }
            }
            if(cues.Count!=0)state="ready";
            return true;
        }
    }
    private void RemoveBefore(long before)
    {
        cues.RemoveAll(cue=>{
            if(cue.End>=before)return false;
            characters-=cue.Text.Length;imageCharacters-=cue.Image?.Png.Length??0;unique.Remove(cue);return true;
        });
    }
    internal string At(long position,int delay)
    {
        long at=Math.Max(0,position)-Math.Clamp(delay,-600000,600000);
        lock(gate)
        {
            viewPosition=position;
            if(selected==0 || at<0)return "";
            return string.Join(Environment.NewLine,cues.Where(c=>c.Start<=at && c.End>at&&c.Image==null)
                .OrderBy(c=>c.Start).Select(c=>c.Text).Distinct(StringComparer.Ordinal).Take(4));
        }
    }
    internal BroadcastCaptionCue[] TextCuesAt(long position,int delay)
    {
        long at=Math.Max(0,position)-Math.Clamp(delay,-600000,600000);
        lock(gate)
        {
            viewPosition=position;
            if(selected==0||at<0)return [];
            return cues.Where(cue=>cue.Image==null&&cue.Start<=at&&cue.End>at).OrderBy(cue=>cue.Start).Take(4).ToArray();
        }
    }
    internal BroadcastCaptionCue[] ImagesAt(long position,int delay)
    {
        long at=Math.Max(0,position)-Math.Clamp(delay,-600000,600000);
        lock(gate)
        {
            viewPosition=position;
            if(selected==0||at<0)return [];
            return cues.Where(cue=>cue.Image!=null&&cue.Start<=at&&cue.End>at).OrderBy(cue=>cue.Start).Take(8).ToArray();
        }
    }
    internal BroadcastCaptionCue[] RecordingImages(long mediaEnd)
    {
        lock(gate)
        {
            if(!recording||selected==0||mediaEnd<=0)return [];
            return cues.Where(cue=>cue.Image!=null&&cue.Start<mediaEnd&&cue.End>0)
                .Select(cue=>cue with{Start=Math.Max(0,cue.Start),End=Math.Min(mediaEnd,cue.End)}).ToArray();
        }
    }
    internal string? RecordingText(long mediaEnd)
    {
        lock(gate)
        {
            if(!recording || selected==0 || mediaEnd<=0)return null;
            var output=new StringBuilder(); CaptionTextVtt.Header(output,cues);
            foreach(var cue in cues.Where(c=>c.Start<mediaEnd && c.End>0&&c.Image==null).OrderBy(c=>c.Start).ThenBy(c=>c.End))
            {
                long start=Math.Max(0,cue.Start),end=Math.Min(mediaEnd,cue.End);
                if(end<=start)continue;
                output.Append(Stamp(start)).Append(" --> ").Append(Stamp(end));
                CaptionTextVtt.Write(output,cue);
                if(output.Length>24*1024*1024)throw new IOException(I18n.Diagnostic("The subtitle record is too large.", "2c5198b4afb2"));
            }
            return cues.Any(cue=>cue.Image==null&&cue.Start<mediaEnd&&cue.End>0&&cue.Start<cue.End)?output.ToString():null;
        }
    }
    private static string Stamp(long ms)=>FormattableString.Invariant($"{ms/3600000:00}:{ms/60000%60:00}:{ms/1000%60:00}.{ms%1000:000}");
    private static readonly Regex Tags=new("<[^>]{1,200}>",RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
    private static readonly Regex Voice=new(@"<v\s+([^>]{1,120})>",RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
    internal static string PlainText(string value)
    {
        value=Voice.Replace(value,match=>match.Groups[1].Value+": ");
        value=WebUtility.HtmlDecode(Tags.Replace(value,""));
        // Use ordinary text in the overlay, not ASS, HTML or markup supplied
        // by the stream. Preserve actual line breaks and useful bidi text.
        value=new string(value.Where(c=>!char.IsControl(c) || c is '\n' or '\r' or '\t').Take(8192).ToArray());
        return string.Join('\n',value.ReplaceLineEndings("\n").Split('\n',StringSplitOptions.RemoveEmptyEntries)
            .Select(line=>line.Trim()).Where(line=>line.Length!=0)).Trim();
    }
}
