using MultiTunnelDL.Core;

internal sealed partial class TheaterPlayer
{
    internal string AudioContext{get;}
    private MediaAudioEffects activeAudioEffects=new();
    internal MediaAudioEffects CurrentAudioEffects=>activeAudioEffects with{Bands=activeAudioEffects.BandValues()};
    internal string AudioEffectsStatus{get;private set;}="";
    private void InitializeAudioEffects()
    {
        try
        {
            var preferred=Engine.MediaAudioPreferences(AudioContext).Options;
            if(preferred.Enabled)SetAudioEffects(preferred);
        }
        catch(Exception error)when(error is not OutOfMemoryException)
        {AudioEffectsStatus=I18n.Get("The stored sound profile could not be used.", "8c57096bc46b");}
    }
    internal void SetAudioEffects(MediaAudioEffects value)
    {
        var previous=activeAudioEffects;
        try
        {
            Apply("af",value.Graph());
            Apply("replaygain",value.Enabled?value.ReplayGain:"no");
            activeAudioEffects=value with{Bands=value.BandValues()};
            AudioEffectsStatus=value.Enabled?I18n.Get("Sound profile set", "61b73b04af3a"):I18n.Get("Original sound", "26f8746b78a4");
        }
        catch
        {
            // Restore the last known accepted filter graph after a rejected option.
            if(handle!=0)
            {
                _=set(handle,"af",previous.Graph());
                _=set(handle,"replaygain",previous.Enabled?previous.ReplayGain:"no");
            }
            AudioEffectsStatus=I18n.Get("Sound profile rejected by the player.", "bd904392c46a");
            throw;
        }
    }
}
