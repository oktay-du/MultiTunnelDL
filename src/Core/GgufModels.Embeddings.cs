using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MultiTunnelDL.Core;

public sealed record ActionRanking(string Model,string Language,DesktopAction[] Actions);

public sealed partial class Engine
{
    // Only immutable command descriptions are indexed. Session state and paths are never exported.
    internal static DesktopAction[] SearchableActions()=>ActionsForDesktop.ToArray();
}

public static partial class GgufModels
{
    internal const string BilgeEmbedding="bilge-embedding-tr",QwenEmbedding="qwen-embedding-multi";
    public static ModelEdition[] SearchEditions()=>[
        new(BilgeEmbedding,"Bilge Embedding 1B · TR","embed-mean",
            "UlkuTuncerKucuktas/Bilge-embedding-1B-GGUF","92b72c47afb3ef3c205a67fb0c120c3227daa93f",
            [new("Bilge-embedding-1B-Q4_K_M.gguf",831922240L,"142936E99B134592028C7EBC6267CA044C96614A73A4ADACF69AE83C5ED8085A")]),
        new(QwenEmbedding,"Qwen3 Embedding 0,6B · DE/EN","embed-last",
            "Qwen/Qwen3-Embedding-0.6B-GGUF","370f27d7550e0def9b39c1f16d3fbaa13aa67728",
            [new("Qwen3-Embedding-0.6B-Q8_0.gguf",639150592L,"06507C7B42688469C4E7298B0A1E16DEFF06CAF291CF0A5B278C308249C3E439")])
    ];

    internal static string SearchLanguage(string text,string language)
    {
        if(language is "de" or "en" or "tr")return language;
        if(language!="auto")throw new FormatException(I18n.Diagnostic("Unknown search language.", "7c3ab0c23d50"));
        string q=text.ToLowerInvariant();
        if(q.IndexOfAny("İıĞğŞşÇç".ToCharArray())>=0 ||
           Regex.IsMatch(q,@"\b(nasil|nerede|indirme\w*|indir|bana|hizini|hizi|dosya\w*|metni|hesap\w*|ayarla\w*|klavye|arsiv\w*|resim\w*|altyazi\w*|ozet\w*|ara|nedir|acmak|kapat|sinirla|turkce)\b",RegexOptions.CultureInvariant))return "tr";
        if(Regex.IsMatch(q,@"\b(the|can|how|where|do|please|set|limit|show|find|open|image|file|files|download speed|unpack|extract|subtitles|keyboard|text recognition|read|photo|change|speed|uploads|translate|summarize|settings|help)\b",RegexOptions.CultureInvariant))return "en";
        return "de";
    }

    internal static string Passage(DesktopAction action,string language)
    {
        if(language=="de")return action.Id switch
        {
            "help"=>"Show keyboard shortcuts, keyboard shortcuts and keyboard commands from the app. Which keys can I press?",
            "bandwidth"=>"Limiting the speed of my downloads and uploads, distributing speed and bandwidth",
            "archive"=>"Unpack archive. Extract compressed files from ZIP, 7z and RAR",
            "vision"=>"Recognize writing on an image or photo, read text from images, OCR and image enhancement",
            "notes"=>"Search and summarize text and documents. Create a short version",
            "library"=>"Watch movies and listen to music, choose subtitles, play media in the library",
            "queue"=>"Stop, cancel or continue downloads, queue and resolve conflicts of objectives",
            _=>action.Label+". "+action.Keywords
        };
        // Bilge is Turkish-first. Give it Turkish documents as well as a Turkish query.
        (string tr,string en)=action.Id switch
        {
            "new"=>("İndirme bağlantısı ekle, linkleri yapıştır ve paket oluştur","Add download links, paste URLs, collect files in a package"),
            "queue"=>("İndirmeleri duraklat, sürdür, iptal et, kuyruk ve dosya çakışmalarını yönet","Pause, resume or cancel downloads, manage queue and file conflicts"),
            "search"=>("Torrent, Usenet, NZB ve diğer kaynaklarda dosya ara","Search multiple sources for files, Torrents, Usenet and NZB"),
            "library"=>("Kütüphaneyi aç, film izle, müzik çal, altyazıları ayarla","Play videos and music in the media library and adjust subtitles"),
            "bridge"=>("Sonarr Radarr Prowlarr ve medya hizmetlerini bağla","Connect Sonarr Radarr Prowlarr and media services"),
            "bandwidth"=>("İndirme ve yükleme hızını sınırla, bant genişliğini ayarla","Limit download and upload speed, set bandwidth and priorities"),
            "notices"=>("Hata geçmişini gör, e-posta bildirimlerini ayarla","View errors and event history, configure email notifications"),
            "chat"=>("Sohbet odasında mesaj gönder ve dosya paylaş","Send messages and share files in chat rooms"),
            "tunnels"=>("VPN tüneli ve bağlantı rotası seç, WARP profilini değiştir","Select a VPN tunnel or network route, change WARP profile"),
            "archive"=>("ZIP veya RAR arşivini aç, sıkıştırılmış dosyaları çıkar","Unpack a ZIP or RAR archive, extract compressed files"),
            "import"=>("Magnet bağlantısını, torrent veya NZB dosyasını içe aktar","Import a magnet link, torrent or NZB file"),
            "create"=>("Yeni torrent dosyası oluştur","Create a new torrent file"),
            "help"=>("Klavye kısayollarını ve tuş kombinasyonlarını göster","Show keyboard shortcuts and hotkeys"),
            "cover"=>("Albüm kapağı veya film posteri tasarla","Design an album cover or movie poster"),
            "notes"=>("Metni özetle ve metin içinde ara, kısa özet oluştur","Search text and summarize a document or notes"),
            "ai-guide"=>("Yapay zeka özellikleri ve gizlilik hakkında yardım","Help on AI features and privacy"),
            "vision"=>("Resimdeki yazıyı oku ve metne dönüştür, OCR ve görüntü iyileştirme","Read text from an image using OCR, improve a picture"),
            "accessibility"=>("Erişilebilirlik, ekran okuyucu, yazı boyutu ve kontrastı ayarla","Accessibility, screen reader, change font size and contrast"),
            "settings"=>("Genel ayarlar, tema, parola, kullanıcı ve ekran kilidi","Settings, theme, user password and screen lock"),
            "plugins"=>("Eklentileri yükle ve yönet","Install and manage plugins and extensions"),
            "accounts"=>("Hesap ve oturum bilgilerini yönet","Manage accounts and logins"),
            _=>(action.Label+" "+action.Keywords,action.Label+" "+action.Keywords)
        };
        return language=="tr"?tr:en;
    }

    public static Task<ActionRanking> RankActions(string query,string language,CancellationToken token)
    {
        if(string.IsNullOrWhiteSpace(query) || query.Length>160 || query.Any(char.IsControl))
            throw new FormatException(I18n.Diagnostic("Enter 1 to 160 characters for the search.", "df976ac4c18a"));
        AiPreferences.RequireLocal();
        if(OfflineTestGuard.IsSealed || LocalUsers.Locked)throw new NotSupportedException(I18n.Diagnostic("Local search blocked.", "62ed09a26dba"));
        string lang=SearchLanguage(query,language);
        var edition=SearchEditions().Single(e=>e.Id==(lang=="tr"?BilgeEmbedding:QwenEmbedding));
        if(!Present(edition))throw new FormatException(edition.Name+(" " + I18n.Diagnostic("Download under \"Search Models\".", "d6665ef5e4f4")));
        var root=Storage.Root;
        return PlaybackPriority.Run(token,async ct=>
        {
            using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(75));
            var stop=limit.Token;
            var cli=Path.Combine(AppContext.BaseDirectory,"multitunneldl-cli.exe");
            if(!File.Exists(cli) || (File.GetAttributes(cli)&FileAttributes.ReparsePoint)!=0)
                throw new FormatException(I18n.Diagnostic("The local search component is missing in the program folder.", "b169b7e46830"));
            var start=new ProcessStartInfo(cli)
            {
                WorkingDirectory=AppContext.BaseDirectory,CreateNoWindow=true,UseShellExecute=false,
                RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,
                StandardInputEncoding=new UTF8Encoding(false),StandardOutputEncoding=Encoding.UTF8
            };
            start.ArgumentList.Add("--local-action-embedding");
            start.ArgumentList.Add(lang);
            start.Environment.Clear();
            foreach(var key in new[]{"SystemRoot","TEMP","TMP","LOCALAPPDATA","USERPROFILE","WINDIR","ProgramFiles","DOTNET_ROOT"})
                if(Environment.GetEnvironmentVariable(key) is string v)start.Environment[key]=v;
            start.Environment["PATH"]=Environment.SystemDirectory;
            start.Environment["MULTITUNNELDL_DATA"]=root;
            start.Environment["LLAMA_OFFLINE"]="1";
            OfflineTestGuard.RequireLive();
            using var worker=Process.Start(start)??throw new IOException(I18n.Diagnostic("Search could not start.", "2c9eefdb9424"));
            try
            {
                var reply=worker.StandardOutput.ReadToEndAsync(stop);
                var errors=worker.StandardError.BaseStream.CopyToAsync(Stream.Null,stop);
                await worker.StandardInput.WriteAsync(query.AsMemory(),stop).ConfigureAwait(false);
                worker.StandardInput.Close();
                await worker.WaitForExitAsync(stop).ConfigureAwait(false);
                await errors.ConfigureAwait(false);
                var output=await reply.ConfigureAwait(false);
                if(worker.ExitCode!=0 || output.Length>4096)throw new FormatException(
                    "Check under ‘Search Models’ package and runtime.");
                var ids=JsonSerializer.Deserialize<string[]>(output)??[];
                var actions=Engine.SearchableActions();
                if(ids.Length!=actions.Length || ids.Distinct().Count()!=ids.Length || ids.Any(id=>!actions.Any(a=>a.Id==id)))
                    throw new InvalidDataException();
                AiPreferences.RequireLocal();
                if(LocalUsers.Locked || root!=Storage.Root)throw new OperationCanceledException();
                return new ActionRanking(edition.Name,lang,ids.Select(id=>actions.Single(a=>a.Id==id)).ToArray());
            }
            finally
            {
                if(!worker.HasExited)
                {
                    try{worker.Kill();}catch(InvalidOperationException){}
                    await worker.WaitForExitAsync().ConfigureAwait(false);
                }
            }
        });
    }

    // This small stdio-only process is terminated on playback or cancellation. Never starts Engine.
    public static async Task<int> LocalActionEmbedding(string lang)
    {
        if(lang is not ("de" or "en" or "tr") || !Console.IsInputRedirected || !Console.IsOutputRedirected ||
           OfflineTestGuard.IsSealed || LocalUsers.Locked || AiPreferences.Load().LocalDisabled ||
           RuntimeInformation.ProcessArchitecture!=Architecture.X64)return 2;
        try
        {
            using var cts=new CancellationTokenSource(TimeSpan.FromSeconds(70));
            char[] input=new char[161];
            int count=await Console.In.ReadBlockAsync(input.AsMemory(),cts.Token);
            var query=new string(input,0,count);
            if(count>160 || string.IsNullOrWhiteSpace(query) || query.Any(char.IsControl))return 2;
            var edition=SearchEditions().Single(e=>e.Id==(lang=="tr"?BilgeEmbedding:QwenEmbedding));
            using var held=new Files();
            await RuntimeFiles(held,cts.Token);
            var part=edition.Parts.Single();
            var path=PathFor(edition,part);
            await Verify(held.Hold(path),part,cts.Token);
            var ids=await PlaybackPriority.Run(cts.Token,ct=>Task.Run(()=>RankLocal(path,lang,query,ct),ct));
            Console.WriteLine(JsonSerializer.Serialize(ids));
            return 0;
        }
        catch(Exception ex) when(ex is not OutOfMemoryException){return 3;}
    }
}
