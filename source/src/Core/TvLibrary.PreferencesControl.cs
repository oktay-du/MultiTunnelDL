using System.Text.Json;

namespace MultiTunnelDL.Core;

public sealed record TvPreferencesView(string[] Languages,string[] Countries,string[] SubtitleLanguages,bool FollowAudio,string Revision,
    bool PreferAudioDescription=false,bool PreferHearingImpairedCaptions=false,bool PreferEnhancedSpeech=false,TvDescriptionMixSettings? DescriptionMix=null);
public sealed record TvPreferencesChange(string[]? Languages=null,string[]? Countries=null,string[]? SubtitleLanguages=null,
    bool FollowAudio=false,string? Revision=null,bool Confirm=false,bool? PreferAudioDescription=null,
    bool? PreferHearingImpairedCaptions=null,bool? PreferEnhancedSpeech=null,TvDescriptionMixSettings? DescriptionMix=null);

public static partial class TvLibrary
{
    private static TvPreferencesView PreferenceView(TvPolicy policy)=>new(policy.Languages.ToArray(),policy.Countries.ToArray(),
        (policy.SubtitleLanguages??policy.Languages).ToArray(),policy.SubtitleLanguages==null,
        Hash(JsonSerializer.Serialize(new{Profile=Storage.Root,Policy=policy},Storage.Json)),
        policy.PreferAudioDescription,policy.PreferHearingImpairedCaptions,policy.PreferEnhancedSpeech,policy.EffectiveDescriptionMix);

    public static TvPreferencesView ReadPreferences()
    {
        lock(Gate)return PreferenceView(Read().Policy??TvPolicy.Default);
    }

    internal static TvPreferencesView ApplyPreferences(TvPreferencesChange change)
    {
        lock(Gate)
        {
            var current=Read().Policy??TvPolicy.Default;
            if(!change.Confirm || change.Revision!=PreferenceView(current).Revision)
                throw new FormatException(I18n.Diagnostic("Re-examine and confirm current language and country preferences.", "e9ae207fb324"));
            if(change.FollowAudio && change.SubtitleLanguages!=null)
                throw new FormatException(I18n.Diagnostic("Adopt subtitle language from the tone order or select your own list.", "81db7da28db8"));
            static string[] Languages(string[] values)
            {
                if(values.Length>64)throw new FormatException(I18n.Diagnostic("Select a maximum of 64 languages.", "16b5b27e3c24"));
                var codes=values.Select(Code).ToArray();
                if(codes.Any(code=>code=="") || codes.Distinct(StringComparer.Ordinal).Count()!=codes.Length)
                    throw new FormatException(I18n.Diagnostic("Choose unique language abbreviations.", "090c71b61d86"));
                return codes;
            }
            var languages=change.Languages==null?current.Languages:Languages(change.Languages);
            var countries=change.Countries==null?current.Countries:change.Countries.Select(value=>(value??"").Trim().ToUpperInvariant()).ToArray();
            if(countries.Distinct(StringComparer.Ordinal).Count()!=countries.Length)
                throw new FormatException(I18n.Diagnostic("Choose unique country codes.", "f4ac966e3cbe"));
            var captions=change.FollowAudio?null:change.SubtitleLanguages==null?current.SubtitleLanguages:Languages(change.SubtitleLanguages);
            var next=new TvPolicy(languages,countries,captions,change.PreferAudioDescription??current.PreferAudioDescription,
                change.PreferHearingImpairedCaptions??current.PreferHearingImpairedCaptions,
                change.PreferEnhancedSpeech??current.PreferEnhancedSpeech,change.DescriptionMix?.Validate()??current.DescriptionMix);
            SetOrder(next);
            return PreferenceView(next);
        }
    }
}
