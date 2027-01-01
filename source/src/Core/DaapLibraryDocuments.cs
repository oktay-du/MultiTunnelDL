using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace MultiTunnelDL.Core;

public sealed record DaapLibraryTrack(uint Id,string Title,string Format,string Mime,long Bytes,
    string? Artist=null,string? Album=null,string? AlbumArtist=null,string? Genre=null,int? Year=null,
    int? DurationMs=null,int? Track=null,int? Disc=null,int? SampleRate=null,int? BitrateKbps=null,bool HasArtwork=false,string? Composer=null,string? Codec=null,
    bool EmbeddedTagsRead=false,int? Channels=null,int? BitDepth=null,string? AudioProfile=null);
public sealed record DaapLibraryPlaylist(uint Id,string Name,uint[] Tracks,bool Manual=false);

// DMAP's fixed-width big-endian values and nested tagged containers.
internal static class DaapLibraryDocuments
{
    private const byte Byte=1,Short=3,Int=5,Long=7,Text=9,Version=11,Container=12;
    private sealed record Code(string Tag,string Name,int Type);
    private static readonly Code[] Codes=
    [
        new("mstt","dmap.status",Int),new("mpro","dmap.protocolversion",Version),new("apro","daap.protocolversion",Version),
        new("msrv","dmap.serverinforesponse",Container),new("minm","dmap.itemname",Text),new("mslr","dmap.loginrequired",Byte),
        new("msau","dmap.authenticationmethod",Byte),new("mstm","dmap.timeoutinterval",Int),new("msal","dmap.supportsautologout",Byte),
        new("msup","dmap.supportsupdate",Byte),new("mspi","dmap.supportspersistentids",Byte),new("msix","dmap.supportsindex",Byte),
        new("msqy","dmap.supportsquery",Byte),new("msdc","dmap.databasescount",Int),new("msbr","dmap.supportsbrowse",Byte),
        new("msed","dmap.supportsedit",Byte),new("mccr","dmap.contentcodesresponse",Container),new("mdcl","dmap.dictionary",Container),
        new("mcnm","dmap.contentcodesnumber",Int),new("mcna","dmap.contentcodesname",Text),new("mcty","dmap.contentcodestype",Short),
        new("mlog","dmap.loginresponse",Container),new("mlid","dmap.sessionid",Int),new("mupd","dmap.updateresponse",Container),
        new("musr","dmap.serverrevision",Int),new("avdb","daap.serverdatabases",Container),new("adbs","daap.databasesongs",Container),
        new("aply","daap.databaseplaylists",Container),new("apso","daap.playlistsongs",Container),new("muty","dmap.updatetype",Byte),
        new("mtco","dmap.specifiedtotalcount",Int),new("mrco","dmap.returnedcount",Int),new("mlcl","dmap.listing",Container),
        new("mlit","dmap.listingitem",Container),new("miid","dmap.itemid",Int),new("mper","dmap.persistentid",Long),
        new("mikd","dmap.itemkind",Byte),new("mimc","dmap.itemcount",Int),new("mctc","dmap.containercount",Int),
        new("mcti","dmap.containeritemid",Int),new("mpco","dmap.parentcontainerid",Int),new("abpl","daap.baseplaylist",Byte),
        new("asfm","daap.songformat",Text),new("assz","daap.songsize",Int),new("asls","daap.songlongsize",Long),
        new("asar","daap.songartist",Text),new("asal","daap.songalbum",Text),new("asaa","daap.songalbumartist",Text),
        new("asgn","daap.songgenre",Text),new("asyr","daap.songyear",Short),new("astm","daap.songtime",Int),
        new("astn","daap.songtracknumber",Short),new("asdn","daap.songdiscnumber",Short),new("assr","daap.songsamplerate",Int),
        new("asbr","daap.songbitrate",Short),new("asdk","daap.songdatakind",Byte),new("asac","daap.songartworkcount",Short),
        new("ascp","daap.songcomposer",Text),new("abro","daap.databasebrowse",Container),
        new("abar","daap.browseartistlisting",Container),new("abal","daap.browsealbumlisting",Container),
        new("abgn","daap.browsegenrelisting",Container),new("abcp","daap.browsecomposerlisting",Container),
        new("aeSP","com.apple.itunes.smart-playlist",Byte),new("aeSV","com.apple.itunes.music-sharing-version",Int)
    ];
    private static byte[] Tag(string code,ReadOnlySpan<byte> data)
    {
        byte[] result=new byte[8+data.Length];
        Encoding.ASCII.GetBytes(code,result.AsSpan(0,4));
        BinaryPrimitives.WriteInt32BigEndian(result.AsSpan(4,4),data.Length);
        data.CopyTo(result.AsSpan(8));return result;
    }
    private static byte[] U8(string code,int value)=>Tag(code,[(byte)value]);
    private static byte[] U16(string code,int value)
    {Span<byte> data=stackalloc byte[2];BinaryPrimitives.WriteUInt16BigEndian(data,(ushort)Math.Clamp(value,0,ushort.MaxValue));return Tag(code,data);}
    private static byte[] U32(string code,long value)
    {Span<byte> data=stackalloc byte[4];BinaryPrimitives.WriteUInt32BigEndian(data,(uint)Math.Clamp(value,0,uint.MaxValue));return Tag(code,data);}
    private static byte[] U64(string code,ulong value)
    {Span<byte> data=stackalloc byte[8];BinaryPrimitives.WriteUInt64BigEndian(data,value);return Tag(code,data);}
    private static byte[] String(string code,string? value)=>Tag(code,Encoding.UTF8.GetBytes(value??""));
    private static byte[] Group(string code,IEnumerable<byte[]> elements)
    {
        using var data=new MemoryStream();
        foreach(var item in elements)data.Write(item);
        return Tag(code,data.ToArray());
    }
    private static byte[] Group(string code,params byte[][] elements)=>Group(code,(IEnumerable<byte[]>)elements);
    internal static byte[] ServerInfo(string name,bool password,string? version)
    {
        int dmap=version is "1.0" or "2.0"?1<<16:2<<16;
        int daap=version=="1.0"?1<<16:version=="2.0"?2<<16:3<<16;
        return Group("msrv",U32("mstt",200),U32("mpro",dmap),U32("apro",daap),U32("aeSV",daap),String("minm",name),
            U8("mslr",1),U8("msau",password?2:0),U32("mstm",1800),U8("msal",1),U8("msup",1),U8("mspi",1),
            U8("msix",1),U8("msqy",1),U8("msbr",1),U8("msed",0),U32("msdc",1));
    }
    internal static byte[] ContentCodes()=>Group("mccr",new[]{U32("mstt",200)}.Concat(Codes.Select(code=>
        Group("mdcl",Tag("mcnm",Encoding.ASCII.GetBytes(code.Tag)),String("mcna",code.Name),U16("mcty",code.Type)))));
    internal static byte[] Login(uint id)=>Group("mlog",U32("mstt",200),U32("mlid",id));
    internal static byte[] Update(uint revision)=>Group("mupd",U32("mstt",200),U32("musr",revision));
    private static byte[] Listing(string kind,int total,byte[][] rows)=>
        Group(kind,U32("mstt",200),U8("muty",0),U32("mtco",total),U32("mrco",rows.Length),Group("mlcl",rows));
    internal static byte[] Databases(string name,int tracks,int playlists,ulong persistent)=>
        Listing("avdb",1,[Group("mlit",U32("miid",1),U64("mper",persistent),String("minm",name),U32("mimc",tracks),U32("mctc",playlists))]);
    internal static byte[] Playlists(DaapLibraryPlaylist[] playlists,Func<uint,ulong> persistent)=>
        Listing("aply",playlists.Length,playlists.Select(item=>Group("mlit",U32("miid",item.Id),U64("mper",persistent(item.Id)),
            String("minm",item.Name),U32("mimc",item.Tracks.Length),U32("mpco",0),U8("abpl",item.Id==1?1:0),
            U8("aeSP",item.Id==1||item.Manual?0:1))).ToArray());
    internal static byte[] Tracks(DaapLibraryTrack[] tracks,bool playlist,string? query,string? index,string? metadata,Func<uint,ulong> persistent)
    {
        var filter=DaapQuery.Parse(query);
        var matches=tracks.Where(filter).ToArray();
        (int start,int count)=Page(index,matches.Length);
        HashSet<string>? selected=null;
        if(!string.IsNullOrEmpty(metadata) && metadata!="all")
        {
            if(metadata.Length>4096)throw new FormatException(I18n.Diagnostic("DAAP metadata list too long.", "1ff969fdaf4a"));
            var names=metadata.Split(',').ToHashSet(StringComparer.OrdinalIgnoreCase);
            selected=Codes.Where(code=>names.Contains(code.Name)||names.Contains(code.Tag)).Select(code=>code.Tag).ToHashSet(StringComparer.Ordinal);
            selected.Add("miid");selected.Add("minm");selected.Add("asfm");
            if(playlist)selected.Add("mcti");
        }
        byte[] Item(DaapLibraryTrack item)
        {
            var fields=new List<byte[]>();
            void Add(string code,Func<byte[]> create){if(selected==null||selected.Contains(code))fields.Add(create());}
            Add("miid",()=>U32("miid",item.Id));Add("mper",()=>U64("mper",persistent(item.Id)));
            Add("minm",()=>String("minm",item.Title));Add("mikd",()=>U8("mikd",2));Add("asdk",()=>U8("asdk",0));
            if(playlist)Add("mcti",()=>U32("mcti",item.Id));
            Add("asfm",()=>String("asfm",item.Format));Add("assz",()=>U32("assz",item.Bytes));Add("asls",()=>U64("asls",(ulong)item.Bytes));
            Add("asar",()=>String("asar",item.Artist));Add("asal",()=>String("asal",item.Album));Add("asaa",()=>String("asaa",item.AlbumArtist));
            Add("asgn",()=>String("asgn",item.Genre));Add("asyr",()=>U16("asyr",item.Year??0));Add("astm",()=>U32("astm",item.DurationMs??0));
            Add("ascp",()=>String("ascp",item.Composer));
            Add("astn",()=>U16("astn",item.Track??0));Add("asdn",()=>U16("asdn",item.Disc??0));
            Add("assr",()=>U32("assr",item.SampleRate??0));Add("asbr",()=>U16("asbr",item.BitrateKbps??0));
            Add("asac",()=>U16("asac",item.HasArtwork?1:0));return Group("mlit",fields);
        }
        return Listing(playlist?"apso":"adbs",matches.Length,matches.Skip(start).Take(count).Select(Item).ToArray());
    }
    internal static byte[] Browse(DaapLibraryTrack[] tracks,string category,string? query,string? index)
    {
        (string tag,Func<DaapLibraryTrack,string?> read) selector=category switch
        {
            "artists"=>("abar",track=>track.Artist),"albums"=>("abal",track=>track.Album),
            "genres"=>("abgn",track=>track.Genre),"composers"=>("abcp",track=>track.Composer),
            _=>throw new FormatException(I18n.Diagnostic("This DAAP category is not supported.", "16383cd8a899"))
        };
        var (tag,read)=selector;
        var values=tracks.Where(DaapQuery.Parse(query)).Select(read).Where(value=>!string.IsNullOrWhiteSpace(value))
            .Select(value=>value!).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(value=>value,StringComparer.CurrentCultureIgnoreCase).ToArray();
        (int start,int count)=Page(index,values.Length);
        var selected=values.Skip(start).Take(count).Select(value=>String("mlit",value)).ToArray();
        return Group("abro",U32("mstt",200),U32("mtco",values.Length),U32("mrco",selected.Length),Group(tag,selected));
    }
    private static (int Start,int Count) Page(string? index,int total)
    {
        if(string.IsNullOrEmpty(index))return (0,total);
        string[] parts=index.Split('-');
        if(parts.Length!=2 || !int.TryParse(parts[0],NumberStyles.None,CultureInfo.InvariantCulture,out int start) || start<0)
            throw new FormatException(I18n.Diagnostic("Invalid DAAP page information.", "3486382bf7e5"));
        if(parts[1]=="")return (Math.Min(total,start),Math.Max(0,total-start));
        if(!int.TryParse(parts[1],NumberStyles.None,CultureInfo.InvariantCulture,out int end) || end<start)
            throw new FormatException(I18n.Diagnostic("Invalid DAAP page information.", "3486382bf7e5"));
        return (Math.Min(total,start),(int)Math.Min(total,(long)end-start+1));
    }
}

// Bounded parser for DAAP's quoted field predicates, AND (+), OR (,), and
// parentheses. No expression is translated into SQL or evaluated as code.
internal sealed class DaapQuery(string query)
{
    private int position;
    internal static Func<DaapLibraryTrack,bool> Parse(string? value)
    {
        if(string.IsNullOrWhiteSpace(value))return _=>true;
        if(value.Length>2048)throw new FormatException(I18n.Diagnostic("DAAP searches too long.", "f46248c66fa6"));
        var parser=new DaapQuery(value);
        var result=parser.Or(0);parser.Space();
        if(parser.position!=value.Length)throw new FormatException(I18n.Diagnostic("Invalid DAAP search query.", "69db784fd19e"));
        return result;
    }
    private void Space(){while(position<query.Length && char.IsWhiteSpace(query[position]))position++;}
    private bool Consume(char character){Space();if(position>=query.Length||query[position]!=character)return false;position++;return true;}
    private Func<DaapLibraryTrack,bool> Or(int depth)
    {
        var terms=new List<Func<DaapLibraryTrack,bool>>{And(depth)};
        while(Consume(','))terms.Add(And(depth));
        return track=>terms.Any(term=>term(track));
    }
    private Func<DaapLibraryTrack,bool> And(int depth)
    {
        var terms=new List<Func<DaapLibraryTrack,bool>>{Term(depth)};
        while(Consume('+'))terms.Add(Term(depth));
        return track=>terms.All(term=>term(track));
    }
    private Func<DaapLibraryTrack,bool> Term(int depth)
    {
        if(depth>8)throw new FormatException(I18n.Diagnostic("DAAP search query is too deeply nested.", "e10a7a17c5bb"));
        if(Consume('('))
        {
            var nested=Or(depth+1);
            if(!Consume(')'))throw new FormatException(I18n.Diagnostic("DAAP search group is incomplete.", "9de91083b4bf"));
            return nested;
        }
        if(!Consume('\''))throw new FormatException(I18n.Diagnostic("DAAP search field is missing.", "a608602d9bcd"));
        var text=new StringBuilder();bool closed=false;
        while(position<query.Length)
        {
            char character=query[position++];
            if(character=='\''){closed=true;break;}
            if(character=='\\')
            {
                if(position>=query.Length)break;
                character=query[position++];
            }
            text.Append(character);
        }
        string predicate=text.ToString();int colon=predicate.IndexOf(':');
        if(!closed||colon<=0||colon==predicate.Length-1)throw new FormatException(I18n.Diagnostic("Invalid DAAP search field.", "ed3b42791972"));
        string field=predicate[..colon].ToLowerInvariant(),value=predicate[(colon+1)..];
        Func<DaapLibraryTrack,string?> select=field switch
        {
            "dmap.itemname"=>track=>track.Title,"daap.songartist"=>track=>track.Artist,"daap.songalbum"=>track=>track.Album,
            "daap.songalbumartist"=>track=>track.AlbumArtist,"daap.songgenre"=>track=>track.Genre,
            "daap.songcomposer"=>track=>track.Composer,
            "daap.songyear"=>track=>track.Year?.ToString(CultureInfo.InvariantCulture),
            "dmap.itemid"=>track=>track.Id.ToString(CultureInfo.InvariantCulture),
            _=>throw new FormatException(I18n.Diagnostic("This DAAP search field is not supported.", "3de66314e5e2"))
        };
        if(!value.Contains('*'))return track=>string.Equals(select(track),value,StringComparison.OrdinalIgnoreCase);
        var regex=new Regex("^"+Regex.Escape(value).Replace("\\*",".*",StringComparison.Ordinal)+"$",
            RegexOptions.IgnoreCase|RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
        return track=>regex.IsMatch(select(track)??"");
    }
}
