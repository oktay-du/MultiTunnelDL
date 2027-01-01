using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace MultiTunnelDL.Core;

public sealed record TextAnalysisRequest(string Operation,string Text,string? Query=null);
// No text or paths in machine-readable results. Positions are UTF-16 offsets in the submitted text.
public sealed record TextPassage(int Line,int Offset,int Length);
public sealed record TextAnalysis(string Method,TextPassage[] Matches,int Total,bool Truncated,bool Executes=false);

public static class LocalReading
{
    public const int Limit=131072;
    public const string Example="Installing the audiobook collection\r\n\r\nInstallation requires 2 GB of free disk space.\r\n"+
        "The archive contains five chapters and cover art.\r\nBefore extracting the archive, compare its SHA-256 checksum with the listed value.\r\n"+
        "Warning, back up your current collection first.\r\nThe new version includes updated chapter markers.\r\n"+
        "Further information is available in the manual.";
    private static readonly Regex Words=new(@"[\p{L}\p{Nd}]+",RegexOptions.NonBacktracking|RegexOptions.CultureInvariant);
    private static readonly HashSet<string> Ignore=new(StringComparer.Ordinal){
        "ist","ein","eine","einer","einem","einen","eines","der","die","das","dass","und","oder","mit","bei","von","zum","zur",
        "dem","den","des","wie","wir","sie","aus","nach","auf","vor","fur","fuer","wird","sind","auch","sich","ich","and","from","the","with","this","for"
    };
    private static string Canonical(string word)=>word switch{
        "sha" or "sha256" or "sha512" or "sha1" or "md5" or "checksum" or "hash" or "hashes" or "pruefsummen" or "prufsumme" or "prufsummen"=>"pruefsumme",
        "installation" or "install" or "installieren" or "setup"=>"installation",
        "systemanforderungen" or "voraussetzung" or "voraussetzungen" or "requirements" or "speicherbedarf"=>"anforderung",
        "fehlgeschlagen" or "error" or "errors" or "failed" or "failure" or "fehlercode"=>"fehler",
        "achtung" or "wichtiger" or "wichtig" or "warning" or "warnung"=>"warnung",
        "version" or "update" or "aktualisierung" or "anderungen"=>"update",
        "backup" or "sichern" or "sicherung" or "kopie"=>"sicherung",
        "subtitle" or "subtitles" or "srt" or "vtt" or "untertitel"=>"untertitel",
        "lyrics" or "liedtext" or "songtext" or "lrc"=>"liedtext",
        "lizenz" or "license" or "licence"=>"lizenz",
        "download" or "herunterladen" or "heruntergeladen"=>"download",
        "archive" or "zip" or "rar" or "7z"=>"archiv",
        _=>word
    };
    private static string[] Terms(string text,bool question=false)
    {
        string folded;
        try{folded=text.ToLowerInvariant().Normalize(NormalizationForm.FormD);}
        catch(ArgumentException){throw new FormatException(I18n.Diagnostic("The text contains invalid Unicode characters.", "475a9ccb5211"));}
        var b=new StringBuilder(folded.Length);
        foreach(char c in folded)
            if(CharUnicodeInfo.GetUnicodeCategory(c)!=UnicodeCategory.NonSpacingMark)b.Append(c);
        return Words.Matches(b.ToString()).Select(x=>x.Value)
            .Where(w=>w.Length<=80 && (w.Length>=2 || char.IsDigit(w[0])) && !Ignore.Contains(w))
            .Select(w=>question?QuestionTerm(Canonical(w)):Canonical(w))
            .Distinct(StringComparer.Ordinal).ToArray();
    }

    // An answer is always a reference to a complete line. Keep numbers and negation:
    // a question about version 3 must not silently turn into one about every version.
    private static readonly HashSet<string> QuestionWords=new(StringComparer.Ordinal){
        "wer","wo","wozu","welche","welcher","welchen","welchem","welches","was","wann","wieso","wieviel","viel",
        "wieviele","viele","mochte","braucht","brauche","benotigt","benotige","man","muss","soll","kann","konnen",
        "habe","hat","da","dort","hier","steht","stehen","finde","gibt","es","zu","im","am","an","in","etwas",
        "when","what","how","many","much","where","is","does","do","need","to","my","me","it","on","are"
    };
    private static string QuestionTerm(string w)=>w switch{
        "speicherplatz" or "festplattenspeicher" or "platz" or "plattenspeicher" or "speicherbedarf" or "space" or "storage" or "disk"=>"speicherplatz",
        "prufen" or "pruefen" or "uberprufen" or "ueberpruefen" or "integritat" or "verify"=>"pruefsumme",
        "geandert" or "geaendert" or "neu" or "neues" or "changes" or "changelog"=>"update",
        "gesichert" or "speichern" or "sicherheitskopie"=>"sicherung",
        "beachten" or "hinweise" or "warnungen"=>"warnung",
        "kapitelzahl" or "kapiteln" or "chapter" or "chapters"=>"kapitel",
        "lizenzen" or "nutzungsrechte"=>"lizenz",
        "dateien" or "datei" or "file" or "files"=>"datei",
        _=>w
    };

    public static TextAnalysis Analyze(TextAnalysisRequest request,CancellationToken cancel=default)
    {
        AiPreferences.RequireLocal();
        cancel.ThrowIfCancellationRequested();
        if(request?.Operation is not ("find" or "summary" or "ask"))throw new FormatException(I18n.Diagnostic("Select search, question or short version.", "4d9650ac8af5"));
        if(request.Text is not {Length:>0 and <=Limit} text || text.Contains('\0') || string.IsNullOrWhiteSpace(text))
            throw new FormatException(I18n.Diagnostic("Enter a text sample with a maximum of 131.072 characters.", "bc274520d1bf"));
        if(request.Query?.Length>160)throw new FormatException(I18n.Diagnostic("Enter a maximum of 160 search characters.", "dedbf503efb1"));
        var rows=new List<(TextPassage Span,string[] Terms)>();
        var frequencies=new Dictionary<string,int>(StringComparer.Ordinal);
        var unique=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool question=request.Operation=="ask",search=request.Operation!="summary";
        string method=question?"local-line-answers":search?"local-keywords":"extractive-lines";
        var query=search?Terms(request.Query??"",question):[];
        if(question)query=query.Where(q=>!QuestionWords.Contains(q)).ToArray();
        if(search && query.Length==0)throw new FormatException(I18n.Diagnostic("Enter at least one meaningful search term.", "168a19085718"));
        int line=0;
        for(int i=0;i<text.Length;)
        {
            cancel.ThrowIfCancellationRequested();
            if(++line>8192)throw new FormatException(I18n.Diagnostic("Select at most 8,192 lines.", "8c66c6b80e95"));
            int start=i;
            while(i<text.Length && text[i] is not ('\n' or '\r'))i++;
            int end=i;
            if(i<text.Length && text[i]=='\r')i++;
            if(i<text.Length && text[i]=='\n')i++;
            while(start<end && char.IsWhiteSpace(text[start]))start++;
            while(start<end && char.IsWhiteSpace(text[end-1]))end--;
            if(start==end)continue;
            string value=text[start..end];
            if(!search && !unique.Add(value))continue;
            var terms=Terms(value,question);
            if(terms.Length==0)continue;
            foreach(string term in terms)frequencies[term]=frequencies.GetValueOrDefault(term)+1;
            rows.Add((new(line,start,end-start),terms));
        }
        if(rows.Count==0)return new(method,[],0,false);
        var ranked=new List<(TextPassage Span,double Score)>();
        foreach(var r in rows)
        {
            cancel.ThrowIfCancellationRequested();
            double score=0;
            if(search)
            {
                foreach(var q in query)
                {
                    if(r.Terms.Contains(q)){
                        score+=question?2+Math.Log((rows.Count+1d)/(frequencies[q]+1)):2;
                    }
                    else if(q.Length>=4 && q.All(char.IsLetter) && r.Terms.Any(w=>w.StartsWith(q,StringComparison.Ordinal)))score++;
                    else {score=0;break;}
                }
                if(score==0)continue;
                if(question)score/=Math.Log2(3+r.Terms.Length);
            }
            else
            {
                score=r.Terms.Sum(t=>Math.Log(frequencies[t]+1))/Math.Sqrt(r.Terms.Length);
                if(r.Terms.Any(t=>t is "anforderung" or "warnung" or "fehler" or "pruefsumme" or "sicherung"))score+=6;
                if(r.Span==rows[0].Span)score+=1;
                if(r.Span.Length>400)score*=.25;
            }
            ranked.Add((r.Span,score));
        }
        var results=ranked.OrderByDescending(x=>x.Score).ThenBy(x=>x.Span.Line)
            .Take(question?3:search?50:Math.Clamp((ranked.Count+1)/2,1,5)).Select(x=>x.Span);
        var selected=search?results.ToArray():results.OrderBy(x=>x.Line).ToArray();
        AiPreferences.RequireLocal();
        return new(method,selected,ranked.Count,ranked.Count>selected.Length);
    }

    public static string ReadDocument(string path)
    {
        AiPreferences.RequireLocal();
        if(Path.GetExtension(path).ToLowerInvariant() is not (".txt" or ".md" or ".nfo" or ".srt" or ".vtt" or ".lrc"))
            throw new FormatException(I18n.Diagnostic("Select a TXT, Markdown, NFO, SRT, VTT or LRC file.", "adf5b076fca4"));
        using var file=LocalShareFiles.Open(path);
        if(file.Length is <1 or >524288)throw new FormatException(I18n.Diagnostic("Text file must be between 1 byte and 512 KiB in size.", "443fa2686ae3"));
        var bytes=new byte[(int)file.Length];
        file.ReadExactly(bytes);
        string data;
        try{
            data=bytes.AsSpan().StartsWith(new byte[]{255,254})?new UnicodeEncoding(false,false,true).GetString(bytes,2,bytes.Length-2):
                bytes.AsSpan().StartsWith(new byte[]{254,255})?new UnicodeEncoding(true,false,true).GetString(bytes,2,bytes.Length-2):
                new UTF8Encoding(false,true).GetString(bytes).TrimStart('\uFEFF');
        }
        catch(DecoderFallbackException){throw new FormatException(I18n.Diagnostic("Please save the text file as UTF-8 or UTF-16 with byte order marking.", "9d96d2d833ec"));}
        if(data.Length is 0 or >Limit || data.Contains('\0'))throw new FormatException("Blank, binary or too long file. Select maximum 131.072 characters.");
        AiPreferences.RequireLocal();
        return data;
    }
}
