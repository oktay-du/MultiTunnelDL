namespace MultiTunnelDL.Core;

internal static class TheaterMediaPlanning
{
    internal sealed record Output(string Id,string Mime,string Extension,string? VideoCodec,string? AudioCodec,bool TextSubtitles);
    private static readonly Output[] profiles=[
        new("mp4","video/mp4",".mp4","h264","aac",true),
        new("ts","video/mp2t",".ts","h264","aac",false),
        new("mpeg2","video/mpeg",".mpg","mpeg2video","mp2",false),
        new("m4a","audio/mp4",".m4a",null,"aac",false),
        new("mp3","audio/mpeg",".mp3",null,"mp3",false)
    ];
    internal static Output Resolve(string id)=>profiles.FirstOrDefault(profile=>profile.Id==id)??
        throw new FormatException(I18n.Diagnostic("Unknown media output profile.", "0db42f266221"));
    internal static int VideoRate(string profile,int height)=>profile=="mpeg2"?4000000:height switch
    {
        <=480=>1500000,<=720=>3000000,<=1080=>5000000,<=2160=>12000000,_=>22000000
    };
    internal const int AudioRate=192000;
    internal static bool AirPlayAudioMode(string mode)=>AirPlaySendAudioFormat.Find(mode)!=null||RaopLegacyCodec.Supported(mode);

    internal static TheaterMediaPlan Plan(string serviceKind,TheaterReceiverCapabilities? capabilities,string mime,long bytes,
        TheaterMediaInspection? inspection,string? requestedMode,string? requestedProfile,int? videoIndex,int? audioIndex,int? subtitleIndex,
        int maximumHeight,string? encoder,bool airPlayAudio=false,long? airPlayFormats=null,long? airPlayBufferedFormats=null,bool airPlayPtp=false)
    {
        string mode=string.IsNullOrWhiteSpace(requestedMode)?"direct":requestedMode;
        string output=string.IsNullOrWhiteSpace(requestedProfile)?"auto":requestedProfile;
        string acceleration=string.IsNullOrWhiteSpace(encoder)?"auto":encoder;
        if(mode is not ("direct" or "auto" or "remux" or "transcode")&&!AirPlayAudioMode(mode) ||
            output!="auto" && !profiles.Any(p=>p.Id==output) ||
            acceleration is not ("auto" or "software" or "nvenc" or "qsv" or "amf") || maximumHeight is <144 or >4320)
            throw new FormatException(I18n.Diagnostic("Check media file, output profile and quality.", "6a17b58b018e"));
        var streams=inspection?.Streams??[];
        TheaterMediaStream? Select(string kind,int? index)
        {
            var options=streams.Where(s=>s.Kind==kind && !s.AttachedPicture).ToArray();
            if(index.HasValue)return options.FirstOrDefault(s=>s.Index==index.Value)??
                throw new FormatException(I18n.Diagnostic("The selected media track is not in the tested file.", "69bd36f24228"));
            return options.OrderByDescending(s=>s.Default).ThenBy(s=>s.Index).FirstOrDefault();
        }
        var video=Select("video",videoIndex);
        var audio=Select("audio",audioIndex);
        var subtitle=subtitleIndex.HasValue?Select("subtitle",subtitleIndex):null;
        bool? direct=TheaterCapabilities.AcceptsMedia(capabilities,mime,video?.Codec,audio?.Codec);
        bool? container=TheaterCapabilities.AcceptsHttp(capabilities,mime);
        string? evidence=capabilities?.Evidence;
        if(serviceKind=="raop"&&!RaopLegacyCodec.Supported(mode))
            return new(mode,"original",mime,mime,false,null,"For older RAOP devices, select an AirPlay-1 audio mode.",evidence);
        if(AirPlayAudioMode(mode))
        {
            if(output!="auto" || videoIndex.HasValue || subtitleIndex.HasValue || acceleration is not ("auto" or "software"))
                throw new FormatException(I18n.Diagnostic("For AirPlay audio, only the soundtrack can be selected.", "b8243b72a773"));
            if(RaopLegacyCodec.Supported(mode))
            {
                bool legacyReady=serviceKind=="raop"&&audio!=null&&inspection is {Probed:true,CanConvert:true};
                string profile=mode=="raop1-pcm"?"pcm":"alac";
                return new(mode,profile,mime,mode=="raop1-pcm"?"audio/L16":"audio/alac",legacyReady,null,legacyReady?
                    (mode=="raop1-rsa"?"AirPlay-1 ALAC with legacy RSA/AES to the confirmed recipient.":
                        "AirPlay-1 "+profile.ToUpperInvariant()+" The confirmed unencrypted home network."):
                    "A tested soundtrack, local FFmpeg and an older RAOP device are required.",evidence,AudioStream:audio?.Index,Encoder:"software");
            }
            var format=AirPlaySendAudioFormat.Find(mode)??throw new FormatException(I18n.Diagnostic("Unknown AirPlay audio format.", "16511d2263be"));
            bool ready=serviceKind=="airplay"&&airPlayAudio&&format.Available(airPlayFormats,airPlayBufferedFormats,airPlayPtp)&&audio!=null&&inspection is {Probed:true,CanConvert:true};
            return new(mode,format.Alac?"alac":format.Aac?"aac":"pcm",mime,format.Mime,ready,null,ready?
                "The selected soundtrack is locally as "+format.Label+" processed and encrypted sent to the coupled receiver.":
                "A paired AirPlay 2 device with reported audio format, tested soundtrack and FFmpeg are required.",
                evidence,AudioStream:audio?.Index,Encoder:"software");
        }
        bool explicitSpur=videoIndex.HasValue || audioIndex.HasValue || subtitleIndex.HasValue;
        if(mode=="direct" && (explicitSpur || output!="auto"))
            throw new FormatException(I18n.Diagnostic("Tracks and output profile are selected when changing containers or converting them.", "f02ed00130a8"));
        if(mode=="direct" || mode=="auto" && direct!=false && !explicitSpur && output=="auto")
        {
            if(serviceKind=="airplay" && TheaterMediaFiles.IsImage(mime))
                return new("direct","original",mime,mime,mime=="image/jpeg" && bytes is >0 and <=16*1024*1024,null,
                    mime=="image/jpeg" && bytes is >0 and <=16*1024*1024?
                        "JPEG is sent directly to the device via the AirPlay photo command.":
                        "For direct AirPlay photo transfer, select a JPEG file up to 16 MiB.",evidence);
            string message=direct switch
            {
                false=>"The recipient does not report a suitable reception format for this file.",
                true=>"The format of the reception has been reported, and the actual reproduction also depends on the codec.",
                _=>container==true?"The receiver reports the container. Codec and resolution are not yet fully occupied.":
                    "The original file is transferred and the format suitability of the recipient has not yet been fully used."
            };
            return new("direct","original",mime,mime,direct!=false,direct,message,evidence,ContainerAccepted:container);
        }
        if(inspection?.Probed!=true || inspection.CanConvert!=true)
            return new(mode,output,mime,mime,false,direct,"Check the file first with FFprobe and set up FFmpeg for output.",evidence);
        if(TheaterMediaFiles.IsImage(mime))
            return new(mode,output,mime,mime,false,direct,"Direct transfer of photos is provided for images.",evidence);
        if(video==null && audio==null)
            return new(mode,output,mime,mime,false,direct,"No playable image or sound track was found in the file.",evidence);
        bool Copy(Output target)=>(target.VideoCodec==null?video==null:video?.Codec==target.VideoCodec) &&
            (audio==null?target.VideoCodec!=null:audio.Codec==target.AudioCodec) &&
            (subtitle==null || target.TextSubtitles && TextSubtitle(subtitle.Codec));
        var candidates=profiles.Where(target=>(output=="auto" || target.Id==output) &&
            (video!=null)==(target.VideoCodec!=null) && (subtitle==null || target.TextSubtitles && TextSubtitle(subtitle.Codec)) &&
            TheaterCapabilities.AcceptsMedia(capabilities,target.Mime,target.VideoCodec,audio==null?null:target.AudioCodec)!=false).ToArray();
        if(mode=="remux")candidates=candidates.Where(Copy).ToArray();
        bool Rescale(Output target)=>video?.Height is int pixels && pixels>
            (target.Id=="mpeg2"?Math.Min(maximumHeight,576):maximumHeight);
        var chosen=mode=="auto"?candidates.OrderByDescending(target=>Copy(target) && !Rescale(target)).FirstOrDefault():candidates.FirstOrDefault();
        if(chosen==null)
            return new(mode,output,mime,mime,false,false,"No suitable output profile with the selected media tracks found.",evidence);
        string resolved=mode=="auto"?Copy(chosen) && !Rescale(chosen)?"remux":"transcode":mode;
        if(resolved=="remux" && !Copy(chosen))
            return new(resolved,chosen.Id,mime,chosen.Mime,false,false,"The existing codecs require a conversion.",evidence);
        int? height=null;
        if(video!=null && resolved=="transcode")
        {
            int limit=chosen.Id=="mpeg2"?Math.Min(maximumHeight,576):maximumHeight;
            height=Math.Max(2,Math.Min(limit,video.Height??limit)&~1);
        }
        string? selectedEncoder=resolved=="transcode" && chosen.VideoCodec=="h264"?acceleration:
            resolved=="transcode"?"software":null;
        bool toneMap=resolved=="transcode" && (video?.ColorTransfer is "smpte2084" or "arib-std-b67");
        long? estimate;
        if(resolved=="remux")estimate=bytes+Math.Min(long.MaxValue-bytes,Math.Max(16L*1024*1024,bytes/20));
        else if(inspection.Seconds is double duration && double.IsFinite(duration) && duration>0)
        {
            double projected=duration*((video==null?0:VideoRate(chosen.Id,height!.Value)*1.45)+(audio==null?0:AudioRate*1.1))/8*1.1+16*1024*1024;
            estimate=double.IsFinite(projected) && projected<long.MaxValue?(long)Math.Ceiling(projected):null;
        }
        else estimate=null;
        bool? accept=TheaterCapabilities.AcceptsMedia(capabilities,chosen.Mime,chosen.VideoCodec,audio==null?null:chosen.AudioCodec);
        string reason=resolved=="remux"?"Image and sound are transferred into a suitable container without re-coding.":
            "A temporary compatible version is created with the selected tracks.";
        if(toneMap)reason+=" HDR is adjusted for SDR output.";
        if(streams.Count(s=>s.Kind=="audio")>(audio==null?0:1) || streams.Count(s=>s.Kind=="subtitle")>(subtitle==null?0:1))
            reason+=" Further traces remain in the original file.";
        if(estimate==null)reason="The duration could not be checked, and the storage requirement cannot be reliably limited.";
        return new(resolved,chosen.Id,mime,chosen.Mime,estimate.HasValue,accept,reason,evidence,video?.Index,audio?.Index,subtitle?.Index,
            height,selectedEncoder,estimate,toneMap,TheaterCapabilities.AcceptsHttp(capabilities,chosen.Mime));
    }
    internal static bool TextSubtitle(string codec)=>codec is "subrip" or "ass" or "ssa" or "webvtt" or "mov_text" or "text";
}
