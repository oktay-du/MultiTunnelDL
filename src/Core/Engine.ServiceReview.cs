using System.Security.Cryptography;
using System.Text.Json;

namespace MultiTunnelDL.Core;

public sealed record ServiceChangeRequest(string Name,string Kind,string Url,string? CredentialFile=null,string Username="",
    string? Revision=null,bool Confirm=false,string? DlnaInfoKind=null,string? DlnaInfoUrl=null,bool ClearDlnaInfo=false,
    LocalTheaterBinding? TheaterBinding=null,bool ClearTheaterBinding=false);
public sealed record ServiceChangeReview(string Revision,string Name,string Kind,string Endpoint,bool HasCredential,bool HasUsername,
    bool Existing,bool LocalTheater,string[] DependentIndexers,DlnaCapabilitySource? DlnaInfo=null,LocalTheaterBinding? TheaterBinding=null);
public sealed record ServiceRemovalRequest(string Name,string Revision,bool Confirm);
public sealed record ServiceRemovalReview(string Revision,string Name,string Kind,string[] DependentIndexers);

public sealed partial class Engine
{
    private sealed record ServiceReviewTicket(string Root,string Name,string? ExistingStamp,string? CandidateStamp,string[] Dependencies,DateTimeOffset Until);
    private readonly Dictionary<string,ServiceReviewTicket> serviceReviewTickets=[];
    private readonly byte[] serviceReviewKey=RandomNumberGenerator.GetBytes(32);

    private Service? ExistingService(string name)=>state.Services.FirstOrDefault(service=>
        service.Name.Equals(name,StringComparison.OrdinalIgnoreCase));

    private string[] ServiceDependencies(string name)=>state.Services.Where(item=>item.Prowlarr?.Parent.Equals(name,StringComparison.OrdinalIgnoreCase)==true)
        .Select(item=>item.Name).Order(StringComparer.Ordinal).ToArray();
    private Service PrepareReviewedService(ServiceChangeRequest request,string credential)
    {
        DlnaCapabilitySource? info=null;
        if(request.DlnaInfoKind!=null || request.DlnaInfoUrl!=null)
        {
            if(string.IsNullOrWhiteSpace(request.DlnaInfoKind) || string.IsNullOrWhiteSpace(request.DlnaInfoUrl))
                throw new FormatException(I18n.Diagnostic("Specify the type and address of the DLNA format query.", "346442ecf2ff"));
            info=new(request.DlnaInfoKind,request.DlnaInfoUrl);
        }
        return PrepareService(request.Name??"",request.Kind??"",request.Url??"",credential,request.Username??"",info,request.ClearDlnaInfo,
            request.TheaterBinding,request.ClearTheaterBinding);
    }

    private string? ServiceReviewStamp(Service? service)
    {
        if(service==null)return null;
        byte[] data=JsonSerializer.SerializeToUtf8Bytes(service,Storage.Json);
        try{return Convert.ToHexString(HMACSHA256.HashData(serviceReviewKey,data));}
        finally{CryptographicOperations.ZeroMemory(data);}
    }

    private string RememberServiceReview(Service? existing,Service? candidate,string[] dependencies)
    {
        var now=DateTimeOffset.UtcNow;
        foreach(string key in serviceReviewTickets.Where(pair=>pair.Value.Until<=now).Select(pair=>pair.Key).ToArray())
            serviceReviewTickets.Remove(key);
        if(serviceReviewTickets.Count>=24)serviceReviewTickets.Remove(serviceReviewTickets.MinBy(pair=>pair.Value.Until).Key);
        string revision=Guid.NewGuid().ToString("N");
        serviceReviewTickets[revision]=new(Storage.Root,(candidate??existing)!.Name,ServiceReviewStamp(existing),
            ServiceReviewStamp(candidate),dependencies,now.AddMinutes(5));
        return revision;
    }

    public ServiceChangeReview PreviewServiceChange(ServiceChangeRequest request,string credential)
    {
        TvLibrary.Require();
        lock(gate)
        {
            var candidate=PrepareReviewedService(request,credential);
            var existing=ExistingService(candidate.Name);
            var children=ServiceDependencies(candidate.Name);
            string revision=RememberServiceReview(existing,candidate,children);
            return new(revision,candidate.Name,candidate.Kind,candidate.Kind=="stremio"?
                new Uri(candidate.Url).GetLeftPart(UriPartial.Authority):candidate.Url,candidate.Secret.Length>0,
                candidate.User.Length>0,existing!=null,candidate.LocalTheater,children,candidate.DlnaInfo,candidate.TheaterBinding);
        }
    }

    public ServiceView ApplyServiceChange(ServiceChangeRequest request,string credential)
    {
        TvLibrary.Require();
        lock(gate)
        {
            var candidate=PrepareReviewedService(request,credential);
            if(!request.Confirm || request.Revision==null || !serviceReviewTickets.TryGetValue(request.Revision,out var ticket) ||
                ticket.Root!=Storage.Root || ticket.Until<=DateTimeOffset.UtcNow || ticket.CandidateStamp!=ServiceReviewStamp(candidate) ||
                ticket.ExistingStamp!=ServiceReviewStamp(ExistingService(candidate.Name)) ||
                !ticket.Dependencies.SequenceEqual(ServiceDependencies(candidate.Name),StringComparer.Ordinal))
                throw new FormatException(I18n.Diagnostic("Re-check and confirm the current service address and access data.", "2270a0d66b2f"));
            serviceReviewTickets.Remove(request.Revision);
            return CommitService(candidate);
        }
    }

    public ServiceRemovalReview PreviewServiceRemoval(string name)
    {
        TvLibrary.Require();
        lock(gate)
        {
            var service=ExistingService(name)??throw new FormatException(I18n.Diagnostic("Select the saved service.", "3bf17d4dd505"));
            var children=ServiceDependencies(service.Name);
            string revision=RememberServiceReview(service,null,children);
            return new(revision,service.Name,service.Kind,children);
        }
    }

    public object ApplyServiceRemoval(ServiceRemovalRequest request)
    {
        TvLibrary.Require();
        lock(gate)
        {
            if(!request.Confirm || string.IsNullOrWhiteSpace(request.Revision) || !serviceReviewTickets.TryGetValue(request.Revision,out var ticket) ||
                ticket.Root!=Storage.Root || ticket.Until<=DateTimeOffset.UtcNow || ticket.CandidateStamp!=null ||
                ticket.ExistingStamp==null || ticket.ExistingStamp!=ServiceReviewStamp(ExistingService(request.Name)) ||
                !ticket.Dependencies.SequenceEqual(ServiceDependencies(request.Name),StringComparer.Ordinal))
                throw new FormatException(I18n.Diagnostic("Re-confirm the currently saved service and the removal.", "bc7f74b03527"));
            serviceReviewTickets.Remove(request.Revision);
            return RemoveService(ticket.Name,removeDependents:true);
        }
    }
}
