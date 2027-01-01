using System.Buffers.Binary;
using System.Text;
using static MultiTunnelDL.Core.NearbyWire;

namespace MultiTunnelDL.Core;

// The UniversalClipboard MIME numbers are wire identifiers, not a sorted list.
// Their ordering is documented in HyperClix (MIT), see licenses/hyperclix.txt.
internal static class XiaomiClipboardWire
{
    internal const byte TextCode=236,HtmlCode=237,BothCode=239;
    private static readonly string[] MimeTypes=
    [
        "application/octet-stream","application/andrew-inset","application/dsptype","application/futuresplash",
        "application/hta","application/mac-binhex40","application/mac-compactpro","application/mathematica",
        "application/msaccess","application/oda","application/ogg","application/pdf",
        "application/pgp-keys","application/pgp-signature","application/pics-rules","application/rar",
        "application/rdf+xml","application/rss+xml","application/zip","application/vnd.android.package-archive",
        "application/vnd.cinderella","application/vnd.ms-pki.stl","application/vnd.oasis.opendocument.database","application/vnd.oasis.opendocument.formula",
        "application/vnd.oasis.opendocument.graphics","application/vnd.oasis.opendocument.graphics-template","application/vnd.oasis.opendocument.image","application/vnd.oasis.opendocument.spreadsheet",
        "application/vnd.oasis.opendocument.spreadsheet-template","application/vnd.oasis.opendocument.text","application/vnd.oasis.opendocument.text-master","application/vnd.oasis.opendocument.text-template",
        "application/vnd.oasis.opendocument.text-web","application/vnd.google-earth.kml+xml","application/vnd.google-earth.kmz","application/msword",
        "application/vnd.openxmlformats-officedocument.wordprocessingml.document","application/vnd.openxmlformats-officedocument.wordprocessingml.template","application/vnd.ms-excel","application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        "application/vnd.openxmlformats-officedocument.spreadsheetml.template","application/vnd.ms-powerpoint","application/vnd.openxmlformats-officedocument.presentationml.presentation","application/vnd.openxmlformats-officedocument.presentationml.template",
        "application/vnd.openxmlformats-officedocument.presentationml.slideshow","application/vnd.rim.cod","application/vnd.smaf","application/vnd.stardivision.calc",
        "application/vnd.stardivision.draw","application/vnd.stardivision.impress","application/vnd.stardivision.math","application/vnd.stardivision.writer",
        "application/vnd.stardivision.writer-global","application/vnd.sun.xml.calc","application/vnd.sun.xml.calc.template","application/vnd.sun.xml.draw",
        "application/vnd.sun.xml.draw.template","application/vnd.sun.xml.impress","application/vnd.sun.xml.impress.template","application/vnd.sun.xml.math",
        "application/vnd.sun.xml.writer","application/vnd.sun.xml.writer.global","application/vnd.sun.xml.writer.template","application/vnd.visio",
        "application/x-abiword","application/x-apple-diskimage","application/x-bcpio","application/x-bittorrent",
        "application/x-cdf","application/x-cdlink","application/x-chess-pgn","application/x-cpio",
        "application/x-debian-package","application/x-director","application/x-dms","application/x-doom",
        "application/x-dvi","application/x-flac","application/x-font","application/x-freemind",
        "application/x-futuresplash","application/x-gnumeric","application/x-go-sgf","application/x-graphing-calculator",
        "application/x-gtar","application/x-hdf","application/x-ica","application/x-internet-signup",
        "application/x-iphone","application/x-iso9660-image","application/x-jmol","application/x-kchart",
        "application/x-killustrator","application/x-koan","application/x-kpresenter","application/x-kspread",
        "application/x-kword","application/x-latex","application/x-lha","application/x-lzh",
        "application/x-lzx","application/x-maker","application/x-mif","application/x-ms-wmd",
        "application/x-ms-wmz","application/x-msi","application/x-ns-proxy-autoconfig","application/x-nwc",
        "application/x-object","application/x-oz-application","application/x-pkcs12","application/x-pkcs7-certreqresp",
        "application/x-pkcs7-crl","application/x-quicktimeplayer","application/x-shar","application/x-shockwave-flash",
        "application/x-stuffit","application/x-sv4cpio","application/x-sv4crc","application/x-tar",
        "application/x-texinfo","application/x-troff","application/x-troff-man","application/x-ustar",
        "application/x-wais-source","application/x-wingz","application/x-webarchive","application/x-webarchive-xml",
        "application/x-x509-ca-cert","application/x-x509-user-cert","application/x-xcf","application/x-xfig",
        "application/xhtml+xml","audio/3gpp","audio/amr","audio/basic",
        "audio/midi","audio/mobile-xmf","audio/mpeg","audio/mpegurl",
        "audio/prs.sid","audio/x-aiff","audio/x-gsm","audio/x-mpegurl",
        "audio/x-ms-wma","audio/x-ms-wax","audio/x-pn-realaudio","audio/x-realaudio",
        "audio/x-scpls","audio/x-sd2","audio/x-wav","image/bmp",
        "image/gif","image/ico","image/ief","image/jpeg",
        "image/pcx","image/png","image/svg+xml","image/tiff",
        "image/vnd.djvu","image/vnd.wap.wbmp","image/x-cmu-raster","image/x-coreldraw",
        "image/x-coreldrawpattern","image/x-coreldrawtemplate","image/x-corelphotopaint","image/x-icon",
        "image/x-jg","image/x-jng","image/x-ms-bmp","image/x-photoshop",
        "image/x-portable-anymap","image/x-portable-bitmap","image/x-portable-graymap","image/x-portable-pixmap",
        "image/x-rgb","image/x-xbitmap","image/x-xpixmap","image/x-xwindowdump",
        "model/iges","model/mesh","text/calendar","text/comma-separated-values",
        "text/css","text/html","text/h323","text/iuls",
        "text/mathml","text/plain","text/richtext","text/rtf",
        "text/texmacs","text/text","text/tab-separated-values","text/xml",
        "text/x-bibtex","text/x-boo","text/x-c++hdr","text/x-c++src",
        "text/x-chdr","text/x-component","text/x-csh","text/x-csrc",
        "text/x-dsrc","text/x-haskell","text/x-java","text/x-literate-haskell",
        "text/x-moc","text/x-pascal","text/x-pcs-gcd","text/x-setext",
        "text/x-tcl","text/x-tex","text/x-vcalendar","text/x-vcard",
        "video/3gpp","video/dl","video/dv","video/fli",
        "video/m4v","video/mpeg","video/mp4","video/quicktime",
        "video/vnd.mpegurl","video/x-la-asf","video/x-mng","video/x-ms-asf",
        "video/x-ms-wm","video/x-ms-wmv","video/x-ms-wmx","video/x-ms-wvx",
        "video/x-msvideo","video/x-sgi-movie","x-conference/x-cooltalk","x-epoc/x-sisx-app",
        "text/universal","text/universal-html","image/universal-bmp","text/universal-both-text-html",
        "image/*","image/heic","image/heif",
    ];
    internal static string Mime(byte code)=>code<MimeTypes.Length?MimeTypes[code]:MimeTypes[0];
    internal static byte Mime(string type)
    {
        int number=Array.IndexOf(MimeTypes,type.ToLowerInvariant());
        return number<0?(byte)0:(byte)number;
    }
    internal static bool IsText(byte code)=>code is TextCode or HtmlCode or BothCode;
    internal sealed record Advertisement(byte Sequence,bool Advanced,byte[] Mimes,byte[] Extended);
    internal static byte[] Encode(Advertisement advertisement)
    {
        if(advertisement.Sequence>=127||advertisement.Mimes.Length is <1 or >7||advertisement.Extended.Length>=16384)
            throw new FormatException(I18n.Diagnostic("Invalid Xiaomi clipboard announcement.", "0da91e7926b7"));
        int count=advertisement.Extended.Length;
        byte[] length=count<127?[(byte)count]:[(byte)(128|(count&127)),(byte)(count>>7)];
        byte[] raw=[0,2,(byte)(((advertisement.Mimes.Length+1)<<4)|(advertisement.Sequence&15)),
            (byte)((advertisement.Sequence<<1)|(advertisement.Advanced?1:0)),..advertisement.Mimes,..length,..advertisement.Extended];
        return Write(Integer(1,4),Data(8,Write(Data(1,raw))));
    }
    internal static Advertisement[] Decode(byte[] message)
    {
        var frame=Read(message,32768);
        if(frame.Number(1,false)!=4||!frame.Has(8))return [];
        byte[] raw=frame.Message(8).Bytes(1,false);
        if(raw.Length==0||raw[0]!=0)return [];
        var result=new List<Advertisement>();bool dynamicClipboard=false;
        for(int offset=1;offset<raw.Length;)
        {
            if(raw.Length-offset<3)throw new IOException(I18n.Diagnostic("Incomplete Xiaomi MessageCenter message.", "a9e37cf09e20"));
            int id=raw[offset++],size=raw[offset++]>>4;
            if(size>raw.Length-offset-1)throw new IOException(I18n.Diagnostic("Incomplete Xiaomi MessageCenter value.", "d88f6a188d45"));
            byte[] basis=raw.AsSpan(offset,size).ToArray();offset+=size;
            int length=raw[offset++];
            if((length&128)!=0)
            {
                if(offset==raw.Length)throw new IOException(I18n.Diagnostic("Incomplete Xiaomi MessageCenter length.", "da5cbe29c43d"));
                length=(length&127)|(raw[offset++]<<7);
            }
            if(length>raw.Length-offset||length>=16384)throw new IOException(I18n.Diagnostic("Invalid Xiaomi MessageCenter length.", "d1ef2b2a546f"));
            byte[] extended=raw.AsSpan(offset,length).ToArray();offset+=length;
            if(id==255)
            {
                dynamicClipboard=extended.Length>=3&&extended[0]==0&&extended[1]==2&&extended[2]<=extended.Length-3&&
                    extended.AsSpan(3,extended[2]).SequenceEqual("topic.name:universalClipboard"u8);
                continue;
            }
            if((id==2||id==254&&dynamicClipboard)&&basis.Length is >=2 and <=8)
            {
                byte sequence=(byte)(basis[0]>>1);
                if(sequence>=127)continue;
                result.Add(new(sequence,(basis[0]&1)!=0,basis[1..],extended));
            }
        }
        return result.ToArray();
    }
    internal static string? Inline(Advertisement item,byte code)
    {
        if(item.Advanced||item.Mimes.Length!=1||item.Mimes[0]!=code||code is not (TextCode or HtmlCode)||
            item.Extended.Length is 0 or >=2048)return null;
        try{return Clean(new UTF8Encoding(false,true).GetString(item.Extended));}
        catch(DecoderFallbackException){return null;}
    }
    internal static string Clean(string text)
    {
        if(Encoding.UTF8.GetByteCount(text)>1024*1024||text.Contains('\0'))
            throw new FormatException(I18n.Diagnostic("Xiaomi clipboard text is too large or contains invalid characters.", "841ceda4afcb"));
        return text;
    }
    internal static byte[] Message(int kind,params Field[] fields)=>Write(Integer(1,kind),Data(kind+2,Write(fields)));
    internal static NearbyWire Body(byte[] data,int expected)
    {
        var envelope=Read(data,2*1024*1024);
        if(envelope.Number(1,false)!=expected||!envelope.Has(expected+2))throw new IOException(I18n.Diagnostic("Unexpected Xiaomi clipboard response.", "e7981588ea34"));
        return envelope.Message(expected+2,limit:2*1024*1024);
    }
    internal static byte[] TextRequest(byte sequence,int index,byte code)=>Message(0,Integer(1,sequence),Integer(2,index),Integer(3,code));
    internal static byte[] TextResponse(byte sequence,int index,byte code,string? text)=>text==null?
        Message(2,Integer(1,sequence),Integer(2,index),Integer(3,code),Integer(4,1)):
        Message(2,Integer(1,sequence),Integer(2,index),Integer(3,code),Text(5,text));
    internal static string? ReadText(byte[] bytes,byte sequence,int index,byte code)
    {
        var reply=Body(bytes,2);
        if(reply.Number(1,false)!=sequence||reply.Number(2,false)!=index||reply.Has(3)&&reply.Number(3)!=code)
            throw new IOException(I18n.Diagnostic("Xiaomi clipboard text is not part of the confirmed offer.", "e1c55ad445b1"));
        return reply.Number(4,false) switch{0=>Clean(reply.String(5,false)),1=>null,_=>throw new IOException(I18n.Diagnostic("Xiaomi clipboard text is not available.", "2b23ef9d3894"))};
    }
    internal static byte[] InfoRequest(byte sequence)=>Message(1,Integer(1,sequence));
    internal static byte[] FileRequest(byte sequence,int index)=>Message(4,Integer(1,sequence),Integer(2,index));
    internal static byte[] FileFailure(byte sequence,int index)=>Message(5,Integer(1,sequence),Integer(2,index),Integer(3,1));
    internal static byte[] InfoResponse(byte sequence,IEnumerable<XiaomiClipboardFile> items)
    {
        var fields=new List<Field>{Integer(1,sequence)};
        foreach(var file in items)fields.Add(Data(3,Write(Integer(1,file.Index),Data(2,Write(Text(1,file.Name),Integer(2,file.Bytes))))));
        if(fields.Count==1)fields.Add(Integer(2,1));
        return Message(3,fields.ToArray());
    }
    internal static XiaomiClipboardFile[] ReadInfo(byte[] data,Advertisement ad,long maximum)
    {
        var body=Body(data,3);
        if(body.Number(1,false)!=ad.Sequence||body.Number(2,false)!=0)throw new IOException(I18n.Diagnostic("Xiaomi clipboard files have been changed.", "9fbfd2cdb5ee"));
        var files=new List<XiaomiClipboardFile>();long count=0;
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(byte[] raw in body.Repeated(3))
        {
            var row=Read(raw);long index=row.Number(1,false);
            if(index<0||index>=ad.Mimes.Length||IsText(ad.Mimes[(int)index])||files.Any(file=>file.Index==index))
                throw new IOException(I18n.Diagnostic("Invalid Xiaomi clipboard file identifier.", "3526e546fd6f"));
            var file=row.Message(2);string name=LocalSendProtocol.FileName(file.String(1));
            long bytes=file.Number(2,false);
            if(bytes<0||bytes>maximum-count||!names.Add(name))throw new IOException(I18n.Diagnostic("Xiaomi clipboard file exceeds the confirmed limit.", "c67cb4ea0ff0"));
            files.Add(new((int)index,name,bytes,Mime(ad.Mimes[(int)index])));count+=bytes;
        }
        if(files.Count!=ad.Mimes.Count(code=>!IsText(code)))throw new IOException(I18n.Diagnostic("Xiaomi clipboard file list is incomplete.", "612b5254587e"));
        return files.OrderBy(file=>file.Index).ToArray();
    }
}
