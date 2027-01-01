using System.Text.RegularExpressions;

namespace MultiTunnelDL.Core;

// Phi chooses the main passage. Facts are copied from the source and never
// converted to floating point or re-formatted using the current culture.
internal sealed class PhiExtract
{
    private static readonly Regex Anchor=new(
        @"\p{Nd}|\b(?:noon|midnight|midday|morning|evening|tonight|today|tomorrow|yesterday|monday|tuesday|wednesday|thursday|friday|saturday|sunday|january|february|march|april|may|june|july|august|september|october|november|december|uhr|heute|gestern|morgen|übermorgen|mittag(?:s)?|mitternacht|vormittag|nachmittag|abend|montag|dienstag|mittwoch|donnerstag|freitag|samstag|sonntag|januar|februar|märz|mai|juni|juli|oktober|dezember|hours?|minutes?|seconds?|stunden?|minuten?|sekunden?|percent|prozent)\b",
        RegexOptions.CultureInvariant|RegexOptions.IgnoreCase,TimeSpan.FromMilliseconds(300));
    private readonly string[] lines;
    internal readonly string Prompt;
    internal int Choices=>lines.Length;
    internal PhiExtract(string source)
    {
        // Group unusually long lists so the answer still fits one letter.
        var parts=Regex.Split(source.Trim(),@"(?<=[!?])\s+|[\r\n]+|(?<!\bDr\.)(?<!\bProf\.)(?<!\bNr\.)(?<!\bMr\.)(?<!\bMrs\.)(?<!\bMs\.)(?<!\b[A-Za-z]\.)(?<=\.)(?!(?<=\d\.)\s+(?:Januar|Februar|März|April|Mai|Juni|Juli|August|September|Oktober|November|Dezember)\b)(?=\s+[A-ZÄÖÜ0-9])\s+",
            RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(300))
            .Select(x=>x.Trim()).Where(x=>x.Length>0).ToArray();
        if(parts.Length==0)throw new FormatException(I18n.Diagnostic("Text is missing.", "e86712351ee6"));
        lines=parts.Chunk((parts.Length+25)/26).Select(x=>string.Join(" ",x)).ToArray();
        Prompt=lines.Length==1?
            "Give a short title in three words. No numbers or dates.\n\n"+lines[0]:
            "Choose the sentence that best summarizes the text. Answer with only its letter, "+
            string.Join(" or ",Enumerable.Range(0,lines.Length).Select(i=>(char)('A'+i)))+".\n"+
            string.Join("\n",lines.Select((s,i)=>$"{(char)('A'+i)}) {s}"));
    }
    internal string Render(string answer)
    {
        if(lines.Length==1){
            if(!Anchor.IsMatch(lines[0]))return answer;
            string facts=Extract(lines[0]);
            return Anchor.IsMatch(answer)||facts==lines[0]?facts:answer+"\n"+facts;
        }
        var m=Regex.Match(answer.Trim(),@"^(?:answer\s*:\s*)?[\s*""'(\[]*([A-Z])(?:\b|[.)])",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
        int chosen=m.Success?char.ToUpperInvariant(m.Groups[1].Value[0])-'A':-1;
        if(chosen<0||chosen>=lines.Length)throw new NotSupportedException(I18n.Diagnostic("Phi Silica did not choose a clear passage.", "d029dd789ce7"));
        return Passages(chosen);
    }
    internal string SourceExcerpt()=>Passages(0);
    private string Passages(int chosen)
    {
        // Keep events in document order, including the subject of a pronoun
        // or the unit following a value.
        var result=new List<string>();
        for(int i=0;i<lines.Length;i++){
            if(i!=chosen&&!Anchor.IsMatch(lines[i]))continue;
            string detail=i==chosen?lines[i]:Extract(lines[i]);
            if(!result.Contains(detail))result.Add(detail);
        }
        return string.Join("\n",result);
    }
    private static string Extract(string line)
    {
        string[] words=Regex.Split(line,@"\s+");
        var kept=new bool[words.Length];
        for(int i=0;i<words.Length;i++){
            if(!Anchor.IsMatch(words[i]))continue;
            // Keep neighboring verbs, signs, units, month names and AM/PM.
            for(int j=Math.Max(0,i-5);j<=Math.Min(i+2,words.Length-1);j++)kept[j]=true;
        }
        if(kept.Count(k=>!k)<=2)return line;
        var pieces=new List<string>();
        for(int i=0;i<words.Length;i++){
            if(kept[i])pieces.Add(words[i]);
            else if(i==0||kept[i-1])pieces.Add("…");
        }
        return string.Join(" ",pieces);
    }
}
