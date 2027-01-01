using System.Net;
using System.Text;

namespace MultiTunnelDL.Core;

internal sealed partial class LibraryReader
{
    private Chapter[] HtmlDocument(string html,CancellationToken token)
    {
        var sections=new TextSections(token);
        var text=new StringBuilder();
        string title="",creator="",description="",language="",subject="";
        bool head=false,heading=false,preformatted=false;
        int position=0;
        void Flush()
        {
            sections.Add(text.ToString(),heading);
            text.Clear();
        }
        void Append(string value)
        {
            if(head||value.Length==0)return;
            string decoded=WebUtility.HtmlDecode(value);
            foreach(char c in decoded)
            {
                if(preformatted)
                {
                    if(!char.IsControl(c)||c is '\r' or '\n' or '\t')text.Append(c);
                }
                else if(char.IsWhiteSpace(c))
                {
                    if(text.Length>0&&text[^1]!=' ')text.Append(' ');
                }
                else if(!char.IsControl(c))text.Append(c);
                if(text.Length>MaxXml)throw new FormatException(I18n.Diagnostic("An HTML text section is too extensive.", "cb4199c887a2"));
            }
        }
        while(position<html.Length)
        {
            token.ThrowIfCancellationRequested();
            int open=html.IndexOf('<',position);
            if(open<0){Append(html[position..]);break;}
            Append(html[position..open]);
            if(html.AsSpan(open).StartsWith("<!--",StringComparison.Ordinal))
            {
                int endComment=html.IndexOf("-->",open+4,StringComparison.Ordinal);
                position=endComment<0?html.Length:endComment+3;
                continue;
            }
            if(!HtmlTag(html,open,out int end,out string name,out bool closing,out string attributes))
            {
                Append("<");position=open+1;continue;
            }
            position=end+1;
            if(name=="head"){head=!closing;continue;}
            if(name=="body"){head=false;continue;}
            if(!closing&&name=="html")
            {
                language=TitleAttribute(attributes,"lang",30);
                continue;
            }
            if(!closing&&name=="meta")
            {
                string field=TitleAttribute(attributes,"name",80).ToLowerInvariant();
                string value=TitleAttribute(attributes,"content",1800);
                if(field=="author"&&creator.Length==0)creator=value;
                if(field=="description"&&description.Length==0)description=value;
                if(field=="keywords"&&subject.Length==0)subject=TvLibrary.Title(value,180);
                continue;
            }
            if(!closing&&name is ("script" or "style" or "iframe" or "object" or "template" or "noscript" or "form" or "svg" or "title"))
            {
                int close=FindClosingTag(html,position,name,token);
                if(name=="title"&&close>=0&&title.Length==0&&close-position<4096)
                    title=TvLibrary.Title(WebUtility.HtmlDecode(html[position..close]),180);
                if(close<0){position=html.Length;continue;}
                if(HtmlTag(html,close,out int after,out _,out _,out _))position=after+1;
                else position=close+2;
                continue;
            }
            if(head)continue;
            bool isHeading=name is "h1" or "h2" or "h3" or "h4" or "h5" or "h6";
            if(isHeading)
            {
                Flush();heading=!closing;
                continue;
            }
            if(name=="pre")
            {
                Flush();preformatted=!closing;continue;
            }
            if(name=="img"&&!closing)
            {
                string alt=TitleAttribute(attributes,"alt",300);
                if(alt!="")Append(" ["+alt+"] ");
                continue;
            }
            if(name is "td" or "th")
            {
                if(text.Length>0&&text[^1]!=' ')text.Append(" | ");
                continue;
            }
            if(name is ("p" or "div" or "section" or "article" or "main" or "aside" or "blockquote" or "li" or "tr" or
                "br" or "hr" or "mbp:pagebreak" or "table" or "dl" or "dt" or "dd"))
            {
                if(heading){if(text.Length>0&&text[^1]!=' ')text.Append(' ');}
                else Flush();
                if(name=="li"&&!closing)text.Append("• ");
            }
        }
        Flush();
        Metadata=Metadata with
        {
            Title=Metadata.Title.Length==0?title:Metadata.Title,
            Creator=Metadata.Creator.Length==0?creator:Metadata.Creator,
            Description=Metadata.Description.Length==0?description:Metadata.Description,
            Language=Metadata.Language.Length==0?language:Metadata.Language,
            Subject=Metadata.Subject.Length==0?subject:Metadata.Subject
        };
        return sections.Finish();
    }

    private static bool HtmlTag(string html,int open,out int end,out string name,out bool closing,out string attributes)
    {
        end=open;name="";closing=false;attributes="";
        int index=open+1;
        if(index>=html.Length)return false;
        if(html[index]=='/'){closing=true;index++;}
        if(index>=html.Length)return false;
        int start=index;
        if(html[index] is '!' or '?')index++;
        else
        {
            if(!char.IsAsciiLetter(html[index]))return false;
            while(index<html.Length&&(char.IsAsciiLetterOrDigit(html[index])||html[index] is ':' or '-' or '_'))index++;
        }
        if(index-start>64)return false;
        name=html[start..index].ToLowerInvariant();
        int attrStart=index;
        char quote='\0';
        for(;index<html.Length&&index-open<=16384;index++)
        {
            char c=html[index];
            if(quote!='\0'){if(c==quote)quote='\0';continue;}
            if(c is '\'' or '"'){quote=c;continue;}
            if(c=='>')
            {
                end=index;attributes=html[attrStart..index];return true;
            }
            if(c=='<')return false;
        }
        return false;
    }
    private static int FindClosingTag(string html,int start,string name,CancellationToken token)
    {
        string prefix="</"+name;
        for(int index=start;index<html.Length;)
        {
            token.ThrowIfCancellationRequested();
            int close=html.IndexOf(prefix,index,StringComparison.OrdinalIgnoreCase);
            if(close<0)return -1;
            int after=close+prefix.Length;
            if(after<html.Length&&(char.IsWhiteSpace(html[after])||html[after]=='>'))return close;
            index=after;
        }
        return -1;
    }
    private static string TitleAttribute(string attributes,string wanted,int limit)
    {
        for(int i=0;i<attributes.Length;)
        {
            while(i<attributes.Length&&(char.IsWhiteSpace(attributes[i])||attributes[i]=='/'))i++;
            int start=i;
            while(i<attributes.Length&&!char.IsWhiteSpace(attributes[i])&&attributes[i] is not ('=' or '/' or '\'' or '"'))i++;
            if(i==start){i++;continue;}
            string name=attributes[start..i];
            while(i<attributes.Length&&char.IsWhiteSpace(attributes[i]))i++;
            if(i>=attributes.Length||attributes[i]!='=')continue;
            i++;
            while(i<attributes.Length&&char.IsWhiteSpace(attributes[i]))i++;
            if(i>=attributes.Length)return "";
            char quote=attributes[i] is '\'' or '"'?attributes[i++]:'\0';
            start=i;
            while(i<attributes.Length&&(quote=='\0'?!char.IsWhiteSpace(attributes[i]):attributes[i]!=quote))i++;
            string value=attributes[start..i];
            if(quote!='\0'&&i<attributes.Length)i++;
            if(name.Equals(wanted,StringComparison.OrdinalIgnoreCase))
                return TvLibrary.Title(WebUtility.HtmlDecode(value),limit);
        }
        return "";
    }
}
