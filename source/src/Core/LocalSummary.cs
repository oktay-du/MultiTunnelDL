namespace MultiTunnelDL.Core;

// An optional summarizer gets only the text supplied for this request. There is intentionally
// no method here to acquire a model, contact a service, edit the document or run a command.
public interface ILocalSummarizer
{
    bool IsReady();
    Task<string?> Summarize(string text,CancellationToken token);
}

public static class LocalSummary
{
    public const int Limit=6000;
    public static async Task<string> Create(ILocalSummarizer provider,string text,CancellationToken token)
    {
        AiPreferences.RequireLocal();
        token.ThrowIfCancellationRequested();
        if(string.IsNullOrWhiteSpace(text) || text.Length>Limit || text.Contains('\0'))
            throw new FormatException(I18n.Diagnostic("For the model summary, choose 1 to 6,000 characters.", "eada69fc5004"));
        string? result;
        try{
            if(!provider.IsReady())throw new NotSupportedException();
            AiPreferences.RequireLocal();
            token.ThrowIfCancellationRequested();
            result=await PlaybackPriority.Run(token,ct=>provider.Summarize(text,ct)).ConfigureAwait(false);
        }
        catch(OperationCanceledException) when(token.IsCancellationRequested){throw;}
        catch(FormatException e) when(e.Message==PlaybackPriority.Hint){throw;}
        catch(Exception e) when(e is not OutOfMemoryException){
            // The operating system or a provider can include input fragments in exception messages.
            throw new NotSupportedException(I18n.Diagnostic("Local language model not ready. The short version of original lines remains available.", "77d0265a29b4"));
        }
        token.ThrowIfCancellationRequested();
        AiPreferences.RequireLocal();
        if(string.IsNullOrWhiteSpace(result) || result.Length>16000 || result.Contains('\0'))
            throw new NotSupportedException(I18n.Diagnostic("No complete model answer. Source unchanged.", "768fe57eeaf2"));
        return result.Trim();
    }
}
