namespace MultiTunnelDL.Core;

public sealed record TranscriptQuery(string Format,string Text,string Query,int DelayMs=0,bool Question=false);
public sealed record TranscriptHit(int Track,int Cue,long StartMs,long EndMs);
public sealed record TranscriptResult(TranscriptHit[] Hits,int Total,bool Truncated,bool Plays=false);

public static class MediaTranscript
{
    // Machine callers supply only the track contents. They get references, never captions or a player handle.
    public static TranscriptResult Lookup(TranscriptQuery request,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(request?.Format is not ("lrc" or "srt" or "vtt") || request.Text is not {Length:>0 and <=LocalReading.Limit} ||
            request.Query is not {Length:>0 and <=160} || string.IsNullOrWhiteSpace(request.Query))
            throw new FormatException(I18n.Diagnostic("LRC, SRT or VTT as text and a search term.", "16423310ca65"));
        if(request.Question)AiPreferences.RequireLocal();
        var track=MediaTimeline.Parse(request.Text,"."+request.Format);
        var hits=Find(track,null,request.DelayMs,request.Query,request.Question,token);
        return new(hits.Take(100).ToArray(),hits.Length,hits.Length>100);
    }

    public static TranscriptHit[] Find(MediaTimeline? first,MediaTimeline? second,int delay,string term,bool question,CancellationToken token)
    {
        if(delay is < -600000 or >600000 || term.Length>160 || term.Contains('\0'))throw new FormatException("Search term or text offset invalid.");
        token.ThrowIfCancellationRequested();
        if(question)AiPreferences.RequireLocal();
        string query=term.Trim();
        var hits=new List<TranscriptHit>();
        var input=question?new System.Text.StringBuilder():null;
        void Examine(MediaTimeline? track,int number)
        {
            if(track==null)return;
            for(int i=0;i<track.Lines.Count;i++){
                token.ThrowIfCancellationRequested();
                var line=track.Lines[i];
                if(string.IsNullOrWhiteSpace(line.Text))continue;
                if(question){
                    if(hits.Count==8192 || input!.Length+line.Text.Length+1>LocalReading.Limit)
                        throw new FormatException(I18n.Diagnostic("Text track too long for a question. The normal search remains available.", "46b9f9845d47"));
                    input.Append(line.Text.ReplaceLineEndings(" ")).Append('\n');
                }
                else if(query.Length!=0 && !line.Text.Contains(query,StringComparison.OrdinalIgnoreCase))continue;
                hits.Add(new(number,i+1,line.StartMs+delay,line.EndMs+delay));
            }
        }
        Examine(first,1);
        Examine(second,2);
        if(question){
            var answer=LocalReading.Analyze(new("ask",input!.ToString(),query),token);
            return answer.Matches.Select(x=>hits[x.Line-1]).ToArray();
        }
        return hits.OrderBy(x=>x.StartMs).ThenBy(x=>x.Track).ToArray();
    }
}
