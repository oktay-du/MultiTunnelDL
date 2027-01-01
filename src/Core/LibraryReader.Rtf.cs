using System.Text;

namespace MultiTunnelDL.Core;

internal sealed partial class LibraryReader
{
    private struct RtfState
    {
        internal bool Ignore,Hidden,InFontTable,UnicodePair,PermitUnicode,Star;
        internal int CodePage,UnicodeFallback,Font,PairChild;
    }
    private Chapter[] RtfDocument(CancellationToken token)
    {
        if(file.Length is <6 or >MaxXml)throw new FormatException(I18n.Diagnostic("The RTF document is invalid or too large.", "4d958641255e"));
        byte[] data=new byte[(int)file.Length];file.Position=0;file.ReadExactly(data);
        if(!data.AsSpan().StartsWith("{\\rtf"u8))throw new FormatException("RTF document identifier missing.");
        var stack=new Stack<RtfState>();
        var state=new RtfState{CodePage=1252,UnicodeFallback=1,Font=-1};
        var fonts=new Dictionary<int,int>();
        int defaultFont=-1,defaultCodePage=1252,pendingFallback=0,position=0;
        var text=new StringBuilder();
        using var bytes=new MemoryStream();
        void CheckText()
        {if(text.Length>MaxXml)throw new FormatException(I18n.Diagnostic("The RTF text is too extensive.", "6c96e3f9bb7a"));}
        void Flush()
        {
            if(bytes.Length==0)return;
            Encoding encoding;
            try{encoding=CodePagesEncodingProvider.Instance.GetEncoding(state.CodePage)??Encoding.Latin1;}
            catch(ArgumentException){encoding=Encoding.Latin1;}
            text.Append(encoding.GetString(bytes.GetBuffer(),0,(int)bytes.Length));
            bytes.SetLength(0);CheckText();
        }
        void Literal(byte value)
        {
            if(pendingFallback>0){pendingFallback--;return;}
            if(!state.Ignore&&!state.Hidden)bytes.WriteByte(value);
        }
        void Symbol(char value)
        {
            Flush();
            if(pendingFallback>0){pendingFallback--;return;}
            if(!state.Ignore&&!state.Hidden){text.Append(value);CheckText();}
        }
        while(position<data.Length)
        {
            if((position&2047)==0)token.ThrowIfCancellationRequested();
            byte value=data[position++];
            if(value==(byte)'{')
            {
                Flush();pendingFallback=0;
                if(stack.Count>=128)throw new FormatException(I18n.Diagnostic("RTF groups are nested too deeply.", "5ea86834fb73"));
                bool pair=state.UnicodePair;
                if(pair)state.PairChild++;
                stack.Push(state);
                bool permit=pair&&state.PairChild==2;
                if(pair&&state.PairChild==1)state.Ignore=true;
                state.UnicodePair=false;state.PairChild=0;state.PermitUnicode=permit;state.Star=false;
                continue;
            }
            if(value==(byte)'}')
            {
                Flush();pendingFallback=0;
                if(stack.Count==0)throw new FormatException(I18n.Diagnostic("Invalid RTF group end.", "7d490b450946"));
                state=stack.Pop();
                if(stack.Count==0)break;
                continue;
            }
            if(value is (byte)'\r' or (byte)'\n')continue;
            if(value!=(byte)'\\'){Literal(value);continue;}
            if(position>=data.Length)throw new FormatException(I18n.Diagnostic("RTF control sequence is cut off.", "cee55d429ea2"));
            byte control=data[position++];
            if(control==(byte)'\'')
            {
                if(data.Length-position<2)throw new FormatException(I18n.Diagnostic("RTF witch mark is cut off.", "f07347e56867"));
                int hi=Hex(data[position++]),lo=Hex(data[position++]);
                if(hi<0||lo<0)throw new FormatException(I18n.Diagnostic("Invalid RTF witch mark.", "fd86b63b5443"));
                Literal((byte)(hi*16+lo));continue;
            }
            if(!char.IsAsciiLetter((char)control))
            {
                if(control==(byte)'*')
                {
                    Flush();
                    if(state.PermitUnicode)state.Star=true;
                    else state.Ignore=true;
                    continue;
                }
                switch((char)control)
                {
                    case '\\':case '{':case '}':Literal(control);break;
                    case '~':Symbol('\u00a0');break;
                    case '_':Symbol('\u2011');break;
                    case '-':Symbol('\u00ad');break;
                    case '\r':case '\n':Symbol('\n');break;
                    default:if(pendingFallback>0)pendingFallback--;break;
                }
                continue;
            }
            Flush();
            int wordStart=position-1;
            while(position<data.Length&&char.IsAsciiLetter((char)data[position]))position++;
            if(position-wordStart>64)throw new FormatException(I18n.Diagnostic("RTF control word is too long.", "0c45de989e2d"));
            string word=Encoding.ASCII.GetString(data,wordStart,position-wordStart).ToLowerInvariant();
            bool negative=position<data.Length&&data[position]=='-';
            if(negative)position++;
            long parameter=0;
            int digits=0;
            while(position<data.Length&&data[position] is >=(byte)'0' and <=(byte)'9')
            {
                if(++digits>10)throw new FormatException(I18n.Diagnostic("RTF parameters are too large.", "dd266ce89ee1"));
                parameter=parameter*10+data[position++]-(byte)'0';
            }
            if(negative)parameter=-parameter;
            if(position<data.Length&&data[position]==' ')position++;
            if(word=="bin")
            {
                if(digits==0||parameter<0||parameter>data.Length-position)
                    throw new FormatException(I18n.Diagnostic("Invalid RTF binary block.", "8ef05988ed00"));
                position+=(int)parameter;
                if(pendingFallback>0)pendingFallback--;
                continue;
            }
            if(pendingFallback>0&&word!="u"){pendingFallback--;continue;}
            if(state.Star)
            {
                if(word!="ud")state.Ignore=true;
                state.Star=false;
            }
            if(word is ("fonttbl" or "colortbl" or "stylesheet" or "info" or "pict" or "object" or "objdata" or
                "fldinst" or "generator" or "filetbl" or "listtable" or "listoverridetable" or "datastore" or
                "annotation" or "xmlopen" or "xmlclose" or "themedata" or "colorschememapping"))
            {
                if(word=="fonttbl")state.InFontTable=true;
                state.Ignore=true;continue;
            }
            switch(word)
            {
                case "upr": state.UnicodePair=true;state.PairChild=0;break;
                case "ansi":defaultCodePage=state.CodePage=1252;break;
                case "mac":defaultCodePage=state.CodePage=10000;break;
                case "pc":defaultCodePage=state.CodePage=437;break;
                case "pca":defaultCodePage=state.CodePage=850;break;
                case "ansicpg" when parameter is >0 and <=65535:
                    defaultCodePage=state.CodePage=(int)parameter;break;
                case "deff" when parameter is >=0 and <=65535:defaultFont=(int)parameter;break;
                case "f" when parameter is >=0 and <=65535:
                    state.Font=(int)parameter;
                    if(!state.InFontTable)state.CodePage=fonts.GetValueOrDefault(state.Font,defaultCodePage);
                    break;
                case "fcharset" when state.InFontTable&&state.Font>=0:
                    fonts[state.Font]=RtfCodePage((int)parameter,defaultCodePage);break;
                case "cpg" when parameter is >0 and <=65535:
                    state.CodePage=(int)parameter;
                    if(state.InFontTable&&state.Font>=0)fonts[state.Font]=state.CodePage;
                    break;
                case "uc" when parameter is >=0 and <=16:state.UnicodeFallback=(int)parameter;break;
                case "u" when digits>0&&parameter is >=-32768 and <=65535:
                    pendingFallback=0;
                    if(!state.Ignore&&!state.Hidden){text.Append(unchecked((char)(ushort)parameter));CheckText();}
                    pendingFallback=state.UnicodeFallback;break;
                case "v":case "deleted":state.Hidden=digits==0||parameter!=0;break;
                case "plain":state.Hidden=false;state.Font=defaultFont;state.CodePage=fonts.GetValueOrDefault(defaultFont,defaultCodePage);break;
                case "par":case "line":case "row":case "page":case "sect":Symbol('\n');break;
                case "tab":case "cell":Symbol('\t');break;
                case "emdash":Symbol('—');break;
                case "endash":Symbol('–');break;
                case "bullet":Symbol('•');break;
                case "lquote":Symbol('‘');break;
                case "rquote":Symbol('’');break;
                case "ldblquote":Symbol('“');break;
                case "rdblquote":Symbol('”');break;
                case "enspace":case "emspace":case "qmspace":Symbol(' ');break;
            }
        }
        if(stack.Count!=0)throw new FormatException(I18n.Diagnostic("The RTF document is incomplete.", "671caec29756"));
        Flush();token.ThrowIfCancellationRequested();
        var pages=new List<Chapter>();
        AppendTextPages(pages,text.ToString(),"",token);return pages.ToArray();
    }
    private static int Hex(byte value)=>value switch
    {
        >=(byte)'0' and <=(byte)'9'=>value-'0',
        >=(byte)'a' and <=(byte)'f'=>value-'a'+10,
        >=(byte)'A' and <=(byte)'F'=>value-'A'+10,
        _=>-1
    };
    private static int RtfCodePage(int charset,int fallback)=>charset switch
    {
        0 or 1=>fallback,77=>10000,128=>932,129=>949,130=>1361,134=>936,136=>950,161=>1253,
        162=>1254,163=>1258,177=>1255,178=>1256,186=>1257,204=>1251,222=>874,238=>1250,255=>437,_=>fallback
    };
}
