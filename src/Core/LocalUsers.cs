using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MultiTunnelDL.Core;

public sealed record LocalUser(string Id,string Name,bool Default)
{
    public override string ToString()=>Default?Name+" · Standard":Name;
}
internal sealed record LocalUserIndex(int Version,LocalUser[] Entries)
{
    public Dictionary<string,UserKeySlot> Keys {get;init;}=new();
}

public static partial class LocalUsers
{
    private static readonly object Sync=new();
    private static string? selectedId,bound;
    private static UserKeySlot? selectedSlot;
    private static byte[]? dataKey;
    public static bool PasswordProfile=>selectedSlot?.RequiresPassword==true;
    public static bool Locked=>PasswordProfile && dataKey==null;

    public static bool LegacyPassword=>selectedSlot is {Version:1,RequiresPassword:true};

    private static UserKeySlot FreshSlot(LocalUserIndex index,string id)
    {
        if(!index.Keys.TryGetValue(id,out var current) || selectedSlot==null ||
           !CryptographicOperations.FixedTimeEquals(JsonSerializer.SerializeToUtf8Bytes(current,Storage.Json),
               JsonSerializer.SerializeToUtf8Bytes(selectedSlot,Storage.Json)))
            throw new IOException(I18n.Diagnostic("The access has changed. Please reopen the app.", "a62c2c39d79c"));
        return current;
    }

    public static void Unlock(ReadOnlySpan<char> password,bool upgrade=false,nint window=0)
        =>UnlockWith(password,upgrade,new WindowsProfileAuthenticator(window));

    internal static void UnlockWith(ReadOnlySpan<char> password,bool upgrade,IProfileAuthenticator auth)
    {
        lock(Sync)
        {
            if(!Locked || selectedId==null || selectedSlot==null)throw new InvalidOperationException(I18n.Diagnostic("Not a blocked user.", "884c31aa8390"));
            byte[]? candidate=null;
            try
            {
                using var owner=new FileStream(Path.Combine(Home,"engine.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
                var catalog=ReadCatalog();
                var current=FreshSlot(catalog,selectedId);
                candidate=OpenProfile(current,selectedId,password,auth);
                if(upgrade && current.Version==1)
                {
                    var next=UserKeySlot.Wrap(selectedId,password,candidate,current.Rescue);
                    byte[] check=next.Open(selectedId,password);
                    try
                    {
                        if(!CryptographicOperations.FixedTimeEquals(check,candidate))throw new CryptographicException();
                    }
                    finally{CryptographicOperations.ZeroMemory(check);}
                    catalog.Keys[selectedId]=next;
                    Storage.WriteProtected(Catalog,catalog);
                    selectedSlot=next;
                }
                dataKey=candidate;
                candidate=null;
            }
            catch(CryptographicException)
            { throw new UnauthorizedAccessException(RequiresFido?I18n.Diagnostic("Password, FIDO2 key or profile data is invalid.", "bf67d7e9fde9"):I18n.Diagnostic("Password incorrect or profile key damaged.", "2309e3d4358b")); }
            finally{if(candidate!=null)CryptographicOperations.ZeroMemory(candidate);}
        }
    }

    public static void ChangePassword(ReadOnlySpan<char> previous,ReadOnlySpan<char> replacement,nint window=0)
        =>ChangePasswordWith(previous,replacement,new WindowsProfileAuthenticator(window));

    internal static void ChangePasswordWith(ReadOnlySpan<char> previous,ReadOnlySpan<char> replacement,IProfileAuthenticator auth)
    {
        lock(Sync)
        {
            if(!PasswordProfile || selectedId==null || dataKey==null)
                throw new UnauthorizedAccessException(I18n.Diagnostic("Only possible with an open password profile.", "24942bac6510"));
            var catalog=ReadCatalog();
            var current=FreshSlot(catalog,selectedId);
            byte[] old=VerifiedGate(current,selectedId,dataKey,previous,auth);
            try
            {
                if(previous.SequenceEqual(replacement))throw new FormatException(I18n.Diagnostic("Choose another password.", "40a674150d37"));
                var changed=UserKeySlot.Wrap(selectedId,replacement,old,bindings:current.Keys);
                catalog.Keys[selectedId]=changed;
                Storage.WriteProtected(Catalog,catalog);
                selectedSlot=changed;
            }
            finally{CryptographicOperations.ZeroMemory(old);}
        }
    }

    // Only after every background worker has stopped and saved pending changes.
    public static void EndSession()
    {
        lock(Sync)
        {
            if(dataKey!=null)CryptographicOperations.ZeroMemory(dataKey);
            dataKey=null;
        }
    }

    internal static byte[] Protect(byte[] data,bool encrypt,string purpose)
    {
        lock(Sync)
        {
            if(Standard)return Storage.PlatformProtect(data,encrypt);
            if(dataKey==null)throw new UnauthorizedAccessException(I18n.Diagnostic("User profile blocked.", "4b0c86f03e11"));
            return UserKeySlot.Transform(dataKey,selectedId!,purpose,data,encrypt);
        }
    }

    internal static readonly string Home=Path.GetFullPath(Environment.GetEnvironmentVariable("MULTITUNNELDL_DATA")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"MultiTunnelDL"));
    internal static string Catalog=>Path.Combine(Home,"benutzer-v1.bin");
    public static bool Standard=>selectedId==null;
    public static string? SelectedId=>selectedId;
    internal static string Root
    {
        get
        {
            lock(Sync)
            {
                if(Locked)throw new UnauthorizedAccessException(I18n.Diagnostic("User profile blocked.", "4b0c86f03e11"));
                return bound??=selectedId==null?Home:Area(Home,selectedId);
            }
        }
    }

    internal static string Area(string home,string id)
    {
        if(!Guid.TryParseExact(id,"N",out var parsed) || parsed==Guid.Empty || parsed.ToString("N")!=id)
            throw new FormatException(I18n.Diagnostic("Invalid user identification.", "1a22fbec8113"));
        var path=Path.Combine(home,"user-"+id);
        if(File.Exists(path)||Directory.Exists(path)&&(File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)
            throw new IOException(I18n.Diagnostic("The user folder is occupied or redirected.", "30cda47ef8b1"));
        return path;
    }

    internal static string CleanName(string input)
    {
        var value=input.Trim().Normalize(NormalizationForm.FormC);
        if(value.Length is 0 or >48 || value.Any(c=>char.IsControl(c) ||
            char.GetUnicodeCategory(c) is UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator))
            throw new FormatException(I18n.Diagnostic("Enter a display name with 1 to 48 visible characters.", "4699d9aacc8e"));
        return value;
    }

    private static LocalUser[] ReadIndex()=>ReadCatalog().Entries;

    private static LocalUserIndex ReadCatalog()
    {
        try
        {
            if(!File.Exists(Catalog))return new(1,[]);
            var info=new FileInfo(Catalog);
            if(info.Length is <16 or >524288 || info.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new IOException(I18n.Diagnostic("Unauthorized user catalogue.", "d42581986be4"));
            var index=Storage.ReadProtected<LocalUserIndex>(Catalog);
            if(index is not {Version:1,Entries.Length:>0 and <=32} ||
                index.Entries.Any(e=>e==null||string.IsNullOrEmpty(e.Name)||CleanName(e.Name)!=e.Name||
                    !Guid.TryParseExact(e.Id,"N",out var parsed)||parsed==Guid.Empty||parsed.ToString("N")!=e.Id) ||
                index.Entries.Count(e=>e.Default)!=1 ||
                index.Keys==null || index.Keys.Count!=index.Entries.Length-1 ||
                index.Entries.Any(e=>!e.Default && (!index.Keys.TryGetValue(e.Id,out var slot)||slot is not {Valid:true})) ||
                index.Entries.DistinctBy(e=>e.Id).Count()!=index.Entries.Length ||
                index.Entries.DistinctBy(e=>e.Name,StringComparer.OrdinalIgnoreCase).Count()!=index.Entries.Length)
                throw new IOException(I18n.Diagnostic("The local user catalog is invalid.", "5c34791b948d"));
            return index;
        }
        catch(Exception e)when(e is FormatException or ArgumentException or JsonException or System.Security.Cryptography.CryptographicException)
        {throw new IOException(I18n.Diagnostic("User catalogue could not be read. The existing data is retained.", "586dd8ff358f"),e);}
    }

    public static LocalUser[] List()
    {
        lock(Sync)return ReadIndex();
    }

    public static object Status()
    {
        lock(Sync)return ReadIndex().Select(user=>new {user.Id,user.Default,
            Active=selectedId==null?user.Default:user.Id==selectedId}).ToArray();
    }

    public static LocalUser Current()
    {
        lock(Sync)return ReadIndex().SingleOrDefault(u=>selectedId==null?u.Default:u.Id==selectedId)
            ??throw new IOException(I18n.Diagnostic("Local user is missing.", "af0fcb6f5163"));
    }

    // Called after the application lock is acquired. No translation or writeback of state.bin.
    public static void InitializeStandard()
    {
        lock(Sync)
        {
            var users=ReadIndex();
            if(users.Length==0)
            {
                if(!Standard)throw new IOException(I18n.Diagnostic("User catalogue is missing.", "04ebd6c07437"));
                Storage.WriteProtected(Catalog,new LocalUserIndex(1,[new(Guid.NewGuid().ToString("N"),"Standard",true)]));
            }
            if(selectedId!=null)_=FreshSlot(ReadCatalog(),selectedId);
            _=Current();
        }
    }

    public static LocalUser Create(string name)=>Create(name,ReadOnlySpan<char>.Empty);

    public static LocalUser Create(string name,ReadOnlySpan<char> password)
    {
        lock(Sync)
        {
            var catalog=ReadCatalog();
            var users=catalog.Entries;
            if(users.Length==0||users.Length>=32)throw new FormatException(I18n.Diagnostic("The user catalog is missing or already contains 32 users.", "2db25ef6593c"));
            string cleaned=CleanName(name);
            if(users.Any(u=>u.Name.Equals(cleaned,StringComparison.OrdinalIgnoreCase)))
                throw new FormatException(I18n.Diagnostic("The display name has already been assigned.", "76e9569f332c"));
            var user=new LocalUser(Guid.NewGuid().ToString("N"),cleaned,false);
            if(Directory.Exists(Area(Home,user.Id)))throw new IOException(I18n.Diagnostic("User area already occupied.", "5b90fbdb148f"));
            catalog.Keys.Add(user.Id,UserKeySlot.Generate(user.Id,password));
            Storage.WriteProtected(Catalog,catalog with {Entries=[..users,user]});
            return user;
        }
    }

    public static LocalUser Rename(string name)
    {
        lock(Sync)
        {
            var catalog=ReadCatalog();
            var users=catalog.Entries;
            var current=Current();
            var rename=current with {Name=CleanName(name)};
            if(users.Any(u=>u.Id!=rename.Id && u.Name.Equals(rename.Name,StringComparison.OrdinalIgnoreCase)))
                throw new FormatException(I18n.Diagnostic("The display name has already been assigned.", "76e9569f332c"));
            Storage.WriteProtected(Catalog,catalog with {Entries=users.Select(u=>u.Id==rename.Id?rename:u).ToArray()});
            return rename;
        }
    }

    public static void Select(string id)
    {
        lock(Sync)
        {
            if(bound!=null)throw new InvalidOperationException(I18n.Diagnostic("The user is already set for this process.", "d0cc37e8e706"));
            var catalog=ReadCatalog();
            var selected=catalog.Entries.SingleOrDefault(u=>u.Id==id)??throw new FormatException(I18n.Diagnostic("Unknown local user identification.", "a9271ff75f6b"));
            var area=selected.Default?Home:Area(Home,id);
            var slot=selected.Default?null:catalog.Keys[id];
            dataKey=slot is {RequiresPassword:false}?slot.Open(id,[]):null;
            selectedSlot=slot;
            selectedId=selected.Default?null:selected.Id;
            bound=area;
        }
    }

    public static string[] SelectFromArguments(string[] args,bool interactive=false)
    {
        if(args.Length==0||args[0]!="--local-user")return args;
        if(args.Length<2)throw new FormatException(I18n.Diagnostic("After --local-user, an identifier is required.", "c01b15d71989"));
        Select(args[1]);
        if(Locked&&!interactive)throw new UnauthorizedAccessException(I18n.Diagnostic("Password protected profiles are only available in the desktop.", "93fb133208a6"));
        return args[2..];
    }

    internal static string PipeFor(string root,string sid)=>"multitunneldl-"+Convert.ToHexString(
        System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(sid+root.ToUpperInvariant())))[..24];

    internal static State EmptyState()
    {
        var state=new State();
        if(!Standard)state.Settings.Folder=Path.Combine(Root,"Downloads");
        return state;
    }

    public static void CheckApiFile(string path)
    {
        var full=Path.GetFullPath(path);
        if(!Standard)
        {
            if(!string.Equals(Path.GetDirectoryName(full),Root,StringComparison.OrdinalIgnoreCase) ||
                (File.GetAttributes(full)&FileAttributes.ReparsePoint)!=0)
                throw new FormatException(I18n.Diagnostic("For this user, the API file must be directly in his own data folder.", "67ece685cc03"));
        }
        else
        {
            var child=Path.GetRelativePath(Home,full).Split(Path.DirectorySeparatorChar,2)[0];
            if(child.StartsWith("user-",StringComparison.OrdinalIgnoreCase) && Guid.TryParseExact(child.AsSpan(5),"N",out _))
                throw new FormatException(I18n.Diagnostic("The file belongs to a different user area.", "6751493a40c5"));
        }
    }
}
