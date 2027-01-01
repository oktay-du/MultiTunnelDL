namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    public AirDropIdentityView? AirDropIdentityStatus()
    {TvLibrary.Require();lock(gate)return state.AirDropAppleIdentity?.View(state.AirDropContacts.Count);}
    public static AirDropIdentityView? SavedAirDropIdentityStatus()
    {TvLibrary.Require();var state=Storage.Read();return state.AirDropAppleIdentity?.View(state.AirDropContacts.Count);}
    public AirDropContactView[] AirDropContacts()
    {TvLibrary.Require();lock(gate)return state.AirDropContacts.Select(contact=>contact.View).ToArray();}
    public static AirDropContactView[] SavedAirDropContacts()
    {TvLibrary.Require();return Storage.Read().AirDropContacts.Select(contact=>contact.View).ToArray();}
    private void CheckAirDropIdle()
    {
        if(airDropOperation!=null||airDropReceiver?.Active==true)
            throw new IOException(I18n.Diagnostic("End AirDrop transmissions and reception before changing your identity or contacts.", "1ad518a99ed2"));
    }
    public AirDropIdentityView ImportAirDropIdentity(AirDropIdentityImport request)
    {
        TvLibrary.Require();
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm your own Apple AirDrop identity.", "633b007a2dfe"));
        string profile=Storage.Root;
        lock(gate)CheckAirDropIdle();
        var identity=AirDropAppleIdentity.Import(request);
        lock(gate)
        {
            TvLibrary.Require(profile);CheckAirDropIdle();
            var previous=state.AirDropAppleIdentity;state.AirDropAppleIdentity=identity;
            try{Storage.Save(state);}catch{state.AirDropAppleIdentity=previous;throw;}
            return identity.View(state.AirDropContacts.Count);
        }
    }
    public bool ForgetAirDropIdentity(AirDropIdentityForget request)
    {
        TvLibrary.Require();
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Remove Apple AirDrop identity from profile.", "f7612c32e015"));
        lock(gate)
        {
            CheckAirDropIdle();var previous=state.AirDropAppleIdentity;
            if(previous==null)return false;
            state.AirDropAppleIdentity=null;try{Storage.Save(state);return true;}catch{state.AirDropAppleIdentity=previous;throw;}
        }
    }
    public AirDropContactView SaveAirDropContact(AirDropContactRequest request)
    {
        TvLibrary.Require();
        if(!request.Confirm||request.Identifiers is not {Length:>=1 and <=16})throw new FormatException(I18n.Diagnostic("Confirm contact and identifiers.", "3521f42ceddb"));
        string name=AirDropProtocol.DisplayName(request.Name,100);
        string[] hashes=request.Identifiers.Select(AirDropContact.Hash).Distinct(StringComparer.Ordinal).ToArray();
        lock(gate)
        {
            CheckAirDropIdle();var previous=state.AirDropContacts;
            var existing=request.Id==null?null:previous.FirstOrDefault(contact=>contact.Id==request.Id);
            if(request.Id!=null&&existing==null||existing==null&&previous.Count>=512)throw new FormatException(I18n.Diagnostic("AirDrop contact is missing or the list is full.", "0fd650c9040c"));
            if(previous.Any(contact=>contact.Id!=existing?.Id&&contact.Hashes.Intersect(hashes,StringComparer.Ordinal).Any()))
                throw new FormatException(I18n.Diagnostic("A contact identifier already belongs to another AirDrop contact.", "28c6311ba3ef"));
            var contact=new AirDropContact(existing?.Id??Guid.NewGuid().ToString("N"),name,hashes);
            state.AirDropContacts=previous.Where(item=>item.Id!=contact.Id).Append(contact).ToList();
            try{Storage.Save(state);return contact.View;}catch{state.AirDropContacts=previous;throw;}
        }
    }
    public bool ForgetAirDropContact(AirDropContactForget request)
    {
        TvLibrary.Require();
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Remove AirDrop contact.", "304b1b48f54d"));
        lock(gate)
        {
            CheckAirDropIdle();var previous=state.AirDropContacts;
            if(!previous.Any(contact=>contact.Id==request.Id))return false;
            state.AirDropContacts=previous.Where(contact=>contact.Id!=request.Id).ToList();
            try{Storage.Save(state);return true;}catch{state.AirDropContacts=previous;throw;}
        }
    }
    private static AirDropAppleIdentity? AirDropIdentity(State state,bool enabled)
    {
        if(!enabled)return null;
        var identity=state.AirDropAppleIdentity??throw new FormatException(I18n.Diagnostic("Import your own Apple AirDrop identity first.", "901359e49c28"));
        if(identity.Expires<=DateTimeOffset.UtcNow)throw new FormatException(I18n.Diagnostic("Apple AirDrop identity has expired.", "d75d71564e0a"));
        return identity;
    }
    private bool AirDropIdentityCurrent(AirDropAppleIdentity? identity)
    {
        if(identity==null)return true;
        lock(gate)return ReferenceEquals(identity,state.AirDropAppleIdentity)&&identity.Expires>DateTimeOffset.UtcNow;
    }
}
