using System.Text;

namespace MultiTunnelDL.Core;

public sealed record CollectionRequest(string[] Texts,string Query,bool Question=false);
public sealed record CollectionMatch(int Document,int Line,int Offset,int Length);
public sealed record CollectionResult(CollectionMatch[] Matches,int Total,bool Truncated,bool Executes=false);

public sealed class ReadingCollection
{
    public const int Maximum=12;
    private readonly List<(int Offset,int FirstLine)> starts=[];
    public string Text{get;}
    public int Count=>starts.Count;

    // Blank lines prevent matching across documents. Names stay exclusively in the desktop view.
    public ReadingCollection(IReadOnlyList<string> texts)
    {
        AiPreferences.RequireLocal();
        if(texts==null || texts.Count is <1 or >Maximum)throw new FormatException(I18n.Diagnostic("Choose from one to twelve text files.", "428ae3a537fb"));
        var merged=new StringBuilder();
        int line=1;
        foreach(string value in texts){
            if(string.IsNullOrWhiteSpace(value) || value.Length>LocalReading.Limit-merged.Length || value.Contains('\0'))
                throw new FormatException(I18n.Diagnostic("Select only non-empty texts with a maximum of 131,072 characters.", "3364737cc9cd"));
            if(merged.Length>0){
                if(merged[^1]=='\r')merged.Append('\n');
                merged.Append("\n\n");
                line+=2;
            }
            starts.Add((merged.Length,line));
            merged.Append(value);
            for(int i=0;i<value.Length;i++){
                if(value[i]=='\r'){
                    ++line;
                    if(i+1<value.Length && value[i+1]=='\n')++i;
                }else if(value[i]=='\n')++line;
            }
            if(merged.Length>LocalReading.Limit || line>8192)
                throw new FormatException(I18n.Diagnostic("Select a maximum of 8,192 lines and 131,072 characters.", "b96fe2f7be05"));
        }
        Text=merged.ToString();
        AiPreferences.RequireLocal();
    }

    public CollectionMatch Resolve(TextPassage row)
    {
        int index=starts.FindLastIndex(part=>part.Offset<=row.Offset);
        if(index<0)throw new FormatException(I18n.Diagnostic("Invalid reference.", "0a98a894c38f"));
        var source=starts[index];
        return new(index+1,row.Line-source.FirstLine+1,row.Offset-source.Offset,row.Length);
    }

    public static CollectionResult Find(CollectionRequest request,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(request?.Texts==null)throw new FormatException(I18n.Diagnostic("Text list missing.", "caeb6c907957"));
        var collection=new ReadingCollection(request.Texts);
        var result=LocalReading.Analyze(new(request.Question?"ask":"find",collection.Text,request.Query),token);
        return new(result.Matches.Select(collection.Resolve).ToArray(),result.Total,result.Truncated);
    }
}
