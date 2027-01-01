using System.Globalization;
using System.Text;

namespace MultiTunnelDL.Core;

internal static class TvDescriptionMetadataFilter
{
    internal sealed record Filter(string Graph,bool MetadataApplied);
    private sealed record Levels(double Main,double Front,double Centre,double Surround,double Left,double Right);
    private static string Number(double value)=>value.ToString("0.######",CultureInfo.InvariantCulture);
    private static string[] ChannelNames(string? layout,int channels)
    {
        string[] names=layout switch
        {
            "mono"=>["FC"],"stereo"=>["FL","FR"],"2.1"=>["FL","FR","LFE"],
            "3.0"=>["FL","FR","FC"],"3.0(back)"=>["FL","FR","BC"],
            "4.0"=>["FL","FR","FC","BC"],"quad"=>["FL","FR","BL","BR"],"quad(side)"=>["FL","FR","SL","SR"],
            "5.0"=>["FL","FR","FC","BL","BR"],"5.0(side)"=>["FL","FR","FC","SL","SR"],
            "5.1"=>["FL","FR","FC","LFE","BL","BR"],"5.1(side)"=>["FL","FR","FC","LFE","SL","SR"],
            "6.1"=>["FL","FR","FC","LFE","BC","SL","SR"],
            "7.1"=>["FL","FR","FC","LFE","BL","BR","SL","SR"],
            _=>[]
        };
        return names.Length==channels?names:[];
    }

    internal static Filter Build(TransportStreamSignal.DescriptionTimeline timeline,int mainIndex,int descriptionIndex,int mainChannels,
        double? startSeconds,TvDescriptionMixSettings settings,int ordinal,string? mainLayout=null)
    {
        string main="0:"+mainIndex.ToString(CultureInfo.InvariantCulture),description="0:"+descriptionIndex.ToString(CultureInfo.InvariantCulture);
        string id=ordinal.ToString(CultureInfo.InvariantCulture),output="ad"+id;
        Filter SignalMix()=>new(TvDescriptionMix.Graph(main,description,output,settings,resetTimestamps:false,ordinal:ordinal,alignToZero:true),false);
        if(!timeline.Continuous||timeline.DescriptorPackets==0||timeline.MainFirstPts==null||timeline.DescriptionFirstPts==null||
            startSeconds is not double start||!double.IsFinite(start)||Math.Abs(start)>100000000||timeline.Cues.Length>25000)return SignalMix();
        long origin=checked((long)Math.Round(start*90000))&(TransportStreamSignal.PtsWrap-1);
        double offset=TransportStreamSignal.DescriptionPtsDelta(origin,timeline.DescriptionFirstPts.Value)/90000d;
        double mainOffset=TransportStreamSignal.DescriptionPtsDelta(origin,timeline.MainFirstPts.Value)/90000d;
        if(offset< -1||offset>604800||mainOffset< -1||mainOffset>30)return SignalMix();

        // Commands are expressed on the same rebased input PTS as the
        // original video and both audio components. No wall-clock estimates.
        var points=new SortedDictionary<double,Levels>{[0]=Compute(null,settings)};
        foreach(var cue in timeline.Cues)
        {
            double at=Math.Max(0,offset+cue.RelativePts/90000d);
            if(at>604800)return SignalMix();
            points[at]=Compute(cue.Control,settings);
        }
        string Gain(string name,Func<Levels,double> value)
        {
            double current=value(points[0]);string initial=Number(current);
            var commands=new StringBuilder();
            foreach(var point in points)
            {
                double next=value(point.Value);
                if(Math.Abs(next-current)<0.000001)continue;
                if(commands.Length>0)commands.Append(';');
                commands.Append(Number(point.Key)).Append(" volume@").Append(name).Append(" volume ").Append(Number(next));
                current=next;
            }
            string volume="volume@"+name+"="+initial;
            return commands.Length==0?volume:"asendcmd=c='"+commands+"',"+volume;
        }
        const string resample="aresample=48000:async=1:first_pts=0";
        const string baseFilter=resample+",aformat=sample_fmts=fltp:channel_layouts=stereo";
        string mainLabel="dvbMain"+id,leftLabel="dvbLeft"+id,rightLabel="dvbRight"+id,voiceLabel="dvbVoice"+id;
        string graph;
        string[] channelNames=ChannelNames(mainLayout,mainChannels);
        if(channelNames.Length>2)
        {
            // Apply the broadcaster's gain groups before the downmix. The
            // actual coded channel layout must be known rather than inferred
            // merely from the number of channels.
            string[] raw=channelNames.Select((_,index)=>"dvbRaw"+id+"c"+index).ToArray();
            string[] gain=channelNames.Select((_,index)=>"dvbGain"+id+"c"+index).ToArray();
            string Labels(string[] names)=>string.Concat(names.Select(name=>"["+name+"]"));
            graph=$"[{main}]{resample},aformat=sample_fmts=fltp:channel_layouts={mainLayout},channelsplit=channel_layout={mainLayout}"+
                Labels(raw)+";";
            for(int i=0;i<channelNames.Length;i++)
            {
                Func<Levels,double> target=channelNames[i] switch
                {
                    "FL" or "FR"=>level=>level.Front,"FC"=>level=>level.Centre,
                    "BL" or "BR" or "BC" or "SL" or "SR"=>level=>level.Surround,_=>level=>level.Main
                };
                graph+=$"[{raw[i]}]{Gain(gain[i],target)}[{gain[i]}];";
            }
            string map=string.Join('|',channelNames.Select((name,index)=>index.ToString(CultureInfo.InvariantCulture)+".0-"+name));
            graph+=Labels(gain)+$"join=inputs={channelNames.Length}:channel_layout={mainLayout}:map={map},aformat=channel_layouts=stereo[{mainLabel}];";
        }
        else
        {
            Func<Levels,double> target=mainChannels switch{1=>level=>level.Centre,2=>level=>level.Front,_=>level=>level.Main};
            graph=$"[{main}]{baseFilter},{Gain(mainLabel,target)}[{mainLabel}];";
        }
        graph+=$"[{description}]{baseFilter},channelsplit=channel_layout=stereo[rawL{id}][rawR{id}];"+
            $"[rawL{id}]{Gain(leftLabel,level=>level.Left)}[{leftLabel}];"+
            $"[rawR{id}]{Gain(rightLabel,level=>level.Right)}[{rightLabel}];"+
            $"[{leftLabel}][{rightLabel}]amerge=inputs=2,aformat=channel_layouts=stereo[{voiceLabel}]";
        string mixMain=mainLabel,mixDescription=voiceLabel;
        if(settings.DuckPercent>0)
        {
            string trigger="dvbTrigger"+id,voice="dvbMixedVoice"+id,ducked="dvbDucked"+id;
            graph+=$";[{voiceLabel}]asplit=2[{trigger}][{voice}];[{mainLabel}][{trigger}]sidechaincompress=threshold=0.025:ratio=8:attack=35:release=350:link=maximum:detection=rms:mix="+
                Number(settings.DuckPercent/100d)+$"[{ducked}]";
            mixMain=ducked;mixDescription=voice;
        }
        graph+=$";[{mixMain}][{mixDescription}]amix=inputs=2:duration=first:dropout_transition=0:normalize=0,alimiter=limit=0.95:latency=1[{output}]";
        return graph.Length<=1024*1024?new(graph,true):SignalMix();
    }

    private static Levels Compute(TransportStreamSignal.DescriptionControl? control,TvDescriptionMixSettings settings)
    {
        double main=settings.MainPercent/100d;
        if(control==null)return new(main,main,main,main,0,0);
        main*=control.Fade==255?0:Math.Pow(10,-control.Fade*0.3/20);
        double Adjust(sbyte? gain)=>Math.Min(4,main*(gain==sbyte.MinValue?0:Math.Pow(10,(gain??0)*0.6/20)));
        // ETSI limits the stereo sound stage to about +/- 30 degrees.
        // Rear-hemisphere values are clipped to the corresponding side.
        int signed=control.Pan<128?control.Pan:control.Pan-256;
        double direction=Math.Clamp(signed/21d,-1,1);
        double balance=Math.Clamp(direction+settings.DescriptionPan/100d,-1,1);
        double angle=(balance+1)*Math.PI/4,description=settings.DescriptionPercent/100d*Math.Sqrt(2);
        return new(Math.Min(4,main),Adjust(control.Front),Adjust(control.Centre),Adjust(control.Surround),
            description*Math.Cos(angle),description*Math.Sin(angle));
    }
}
