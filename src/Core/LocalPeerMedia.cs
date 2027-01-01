using System.Net;
using System.Net.Http.Headers;

namespace MultiTunnelDL.Core;

// Used by local rendering protocols. Every manifest, redirect, byte range and
// media URL stays on the exact reviewed source address and port.
internal static class LocalPeerMedia
{
    internal static Uri Address(LocalLink link,IPAddress peer,string value)
    {
        if(value.Length is <1 or >8192 || value.Any(c=>char.IsControl(c) || c=='\\') ||
            !Uri.TryCreate(value,UriKind.Absolute,out var address) || address.Scheme is not ("http" or "https") ||
            address.UserInfo.Length>0 || address.Fragment.Length>0 || address.Port is <1 or >65535 ||
            !IPAddress.TryParse(address.DnsSafeHost.Replace("%25","%",StringComparison.Ordinal),out var source) || !link.IsPeer(source,peer))
            throw new FormatException(I18n.Diagnostic("The media address offered does not belong to the confirmed local counterpart.", "f13180034b6a"));
        return address;
    }
    private sealed class Restrict(LocalLink link,IPAddress peer,Uri root,Func<bool> allowed):DelegatingHandler(new SocketsHttpHandler
    {
        UseProxy=false,AllowAutoRedirect=false,UseCookies=false,ConnectTimeout=TimeSpan.FromSeconds(5),
        AutomaticDecompression=DecompressionMethods.None,
        ConnectCallback=async (context,token)=>
        {
            if(!allowed() || context.DnsEndPoint.Port!=root.Port || !IPAddress.TryParse(context.DnsEndPoint.Host.Replace("%25","%",StringComparison.Ordinal),out var address) ||
                !link.IsPeer(address,peer))throw new IOException(I18n.Diagnostic("The media endpoint has been changed.", "c0e13c2bce47"));
            return await link.Connect(peer,root.Port,token).ConfigureAwait(false);
        }
    })
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            if(request.Method!=HttpMethod.Get || request.RequestUri is not {} address ||
                address.Scheme!=root.Scheme || address.Authority!=root.Authority || !allowed())
                throw new IOException(I18n.Diagnostic("The local media reference has been changed or revoked.", "02c70739b8d6"));
            _=Address(link,peer,address.AbsoluteUri);
            request.Headers.AcceptEncoding.Clear();request.Headers.AcceptEncoding.Add(new StringWithQualityHeaderValue("identity"));
            var response=await base.SendAsync(request,token).ConfigureAwait(false);
            if((int)response.StatusCode is >=300 and <400)
            {response.Dispose();throw new IOException(I18n.Diagnostic("The media device refers to another retrieval.", "f0bc4070052f"));}
            return response;
        }
    }
    internal static async Task<byte[]> ReadPhoto(LocalLink link,IPAddress peer,Uri address,Func<bool> allowed,CancellationToken owner)
    {
        OfflineTestGuard.RequireLive("Local photo reception");
        using var client=new HttpClient(new Restrict(link,peer,address,allowed)){Timeout=Timeout.InfiniteTimeSpan};
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(owner);timeout.CancelAfter(TimeSpan.FromSeconds(20));
        using var response=await client.GetAsync(address,HttpCompletionOption.ResponseHeadersRead,timeout.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if(response.Content.Headers.ContentLength>16*1024*1024)throw new IOException(I18n.Diagnostic("The photo exceeds the reception limit.", "b510fa889539"));
        await using var stream=await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
        byte[] bytes=await Torrent.ReadBounded(stream,16*1024*1024,timeout.Token).ConfigureAwait(false);
        if(!bytes.AsSpan().StartsWith(new byte[]{0xff,0xd8,0xff}) &&
            !bytes.AsSpan().StartsWith(new byte[]{0x89,0x50,0x4e,0x47,0x0d,0x0a,0x1a,0x0a}))
            throw new IOException(I18n.Diagnostic("The confirmed photo source does not provide JPEG or PNG.", "70860bbf41a2"));
        if(!allowed())throw new IOException(I18n.Diagnostic("The photo release was revoked.", "766807390ae6"));return bytes;
    }
    internal static async Task Play(LocalLink link,IPAddress peer,Uri address,BroadcastSink sink,Func<bool> allowed,
        CancellationToken token)
    {
        try{await PlayCore(link,peer,address,sink,allowed,token).ConfigureAwait(false);}
        finally{sink.Video.Dispose();sink.Audio.Dispose();}
    }
    private static async Task PlayCore(LocalLink link,IPAddress peer,Uri address,BroadcastSink sink,Func<bool> allowed,
        CancellationToken token)
    {
        OfflineTestGuard.RequireLive("Local media playback");
        using var client=new HttpClient(new Restrict(link,peer,address,allowed)){Timeout=Timeout.InfiniteTimeSpan};
        void Validate(){if(!allowed())throw new IOException(I18n.Diagnostic("Revoked local media release.", "a69137f298b1"));link.RequireAvailable();}
        Validate();var preferences=TvLibrary.Preferences();
        bool dash=address.AbsolutePath.EndsWith(".mpd",StringComparison.OrdinalIgnoreCase);
        bool hls=address.AbsolutePath.EndsWith(".m3u8",StringComparison.OrdinalIgnoreCase);
        if(!dash && !hls)
        {
            using var direct=await ProtectedMediaStream.Open(client,address,Validate,token).ConfigureAwait(false);
            if(direct!=null)
            {
                sink.Ready(direct);await direct.Completion.WaitAsync(token).ConfigureAwait(false);return;
            }
            using var limit=CancellationTokenSource.CreateLinkedTokenSource(token);limit.CancelAfter(TimeSpan.FromSeconds(25));
            using var response=await client.GetAsync(address,HttpCompletionOption.ResponseHeadersRead,limit.Token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            string type=response.Content.Headers.ContentType?.MediaType?.ToLowerInvariant()??"";
            dash=type=="application/dash+xml";hls=type is "application/vnd.apple.mpegurl" or "application/x-mpegurl" or "audio/mpegurl" or "audio/x-mpegurl";
            if(!dash && !hls)
            {
                if(!type.StartsWith("audio/",StringComparison.Ordinal) && !type.StartsWith("video/",StringComparison.Ordinal) && type!="application/octet-stream")
                    throw new IOException(I18n.Diagnostic("The counterpart does not provide an audio or video version.", "06cb579f4cb4"));
                sink.Ready(false);
                await using var input=await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
                long nextCheck=0;
                await IcyStream.Copy(input,IcyStream.Interval(response),bytes=>
                {
                    if(Environment.TickCount64>=nextCheck){Validate();nextCheck=Environment.TickCount64+1500;}
                    return sink.Video.WriteAsync(bytes,token);
                },(position,title)=>sink.SetRadioTitle(title,position),token).ConfigureAwait(false);
                return;
            }
        }
        if(dash)
            await Dash.PlayBroadcast(client,address,1080,null,sink,token,preferAudioDescription:preferences.PreferAudioDescription,
                preferEnhancedSpeech:preferences.PreferEnhancedSpeech,preferredSubtitles:preferences.SubtitleLanguages??preferences.Languages,ffmpeg:Storage.Read().Settings.HlsFfmpegPath).ConfigureAwait(false);
        else
            await Hls.Save(client,address.AbsoluteUri,"",(_,_)=>{},token,maximumHeight:1080,segmentRetries:2,
                liveDuration:TimeSpan.FromHours(4),playback:sink,preferredSubtitles:preferences.SubtitleLanguages??preferences.Languages,
                preferAudioDescription:preferences.PreferAudioDescription,preferEnhancedSpeech:preferences.PreferEnhancedSpeech).ConfigureAwait(false);
    }
}
