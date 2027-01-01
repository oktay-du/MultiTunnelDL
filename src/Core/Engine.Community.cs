namespace MultiTunnelDL.Core;

public sealed record CommunityNetwork(string Id, string Mode, int Rooms, int Sending, int Receiving,
    string? Phase = null, int? Participants = null);
public sealed record CommunityStatus(bool Running, string? HomeRoom, string[] PublicTargets,
    CommunityNetwork[] Networks, int LocalEntries, bool EncryptedRelayAllowed = false);
public sealed record CommunityHomeChange(string? Room);

public sealed partial class Engine
{
    // No names, endpoints, contents, participant IDs or account data in the automation summary.
    public string? CommunityHome => delivery.HomeRoom;

    public CommunityStatus Community()
    {
        var rooms = delivery.Views().Where(t => !DeliveryHub.FileTargets.Contains(t.Kind)).ToArray();
        var linked = rooms.Where(t => t.Public).ToArray();
        CommunityNetwork Standard(string name)
        {
            var rows = rooms.Where(t => t.Kind == name).ToArray();
            return new(name, rows.Length == 0 ? "not-configured" : "configured", rows.Length,
                rows.Count(t => t.Send), rows.Count(t => t.Receive));
        }
        static CommunityNetwork Legacy(string name, LegacyRoomSnapshot state)
        {
            bool joined = state.Phase == "joined";
            return new(name, "separate", joined ? 1 : 0, joined ? 1 : 0, joined ? 1 : 0,
                state.Phase, joined ? state.Participants.Length : null);
        }
        return new(delivery.Running, delivery.HomeRoom, linked.Select(t => t.Id).ToArray(),
            [Standard("IRC"), Standard("OpenNap"), Standard("Matrix"), Legacy("WinMX",WinMxChatStatus(0,1)),
             Legacy("Ares", AresChatStatus(0,1)), new("BiglyBT", "handoff",0,0,0),
             new("MultiTunnelDL","local-only",1,0,0)],
             delivery.Messages().Count(m => m.Kind == "local-note"));
    }

    public CommunityStatus SelectCommunityHome(string? id)
    {
        delivery.ChooseHome(id);
        return Community();
    }

    public void SaveLocalCommunityNote(string text) => delivery.LocalNote(text);

    // A typed room reference can only select an external Matrix room. Never dispatch arbitrary
    // URLs, app arguments, links with actions, credentials, paths or text from another room.
    public static string PrivateMatrixLink(string room)
    {
        string value = room.Trim();
        int separator = value.IndexOf(':');
        if (value.Length is < 4 or > 255 || value[0] != '!' || separator is < 2 ||
            value[1..separator].Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_' or '.')) ||
            Uri.CheckHostName(value[(separator + 1)..]) != UriHostNameType.Dns ||
            value[(separator + 1)..].Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '.')))
            throw new FormatException(I18n.Diagnostic("Enter a matrix room ID like !room:example.org. Links and commands are locked.", "a1f4e3f0541b"));
        return "matrix:roomid/" + value[1..];
    }
}
