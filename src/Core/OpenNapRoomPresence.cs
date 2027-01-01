namespace MultiTunnelDL.Core;

public sealed record OpenNapRoomMember(string Name, int Shares, int LinkSpeed);
public sealed record OpenNapRoomPresence(string Room, bool Joined, bool ListComplete, string? Topic, OpenNapRoomMember[] Members);

internal sealed class OpenNapRoomTracker(string room)
{
    private readonly Dictionary<string, OpenNapRoomMember> members = new(StringComparer.OrdinalIgnoreCase);
    private string? topic;
    internal bool Joined { get; private set; }
    internal bool ListComplete { get; private set; }
    internal bool HasTopic => topic is not null;

    internal bool Apply(OpenNapWire.Frame frame)
    {
        if (frame.Code is < 405 or > 410) return false;
        var fields = frame.Body.Split(' ', 4, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length == 0 || !fields[0].Equals(room, StringComparison.OrdinalIgnoreCase)) return false;
        switch (frame.Code)
        {
            case 405:
                Joined = true;
                break;
            case 406 or 408 when fields.Length >= 2 && OpenNapWire.Atom(fields[1]):
                if (members.Count >= 512 && !members.ContainsKey(fields[1])) return false;
                members[fields[1]] = new(fields[1], OpenNapWire.MediaValue(fields, 2), OpenNapWire.MediaValue(fields, 3));
                break;
            case 407 when fields.Length >= 2:
                return members.Remove(fields[1]);
            case 409:
                ListComplete = true;
                break;
            case 410:
                var text = frame.Body.TrimStart()[fields[0].Length..].Trim();
                topic = string.Concat(text.Where(character => !char.IsControl(character)).Take(512));
                break;
            default:
                return false;
        }
        return true;
    }

    internal OpenNapRoomPresence Snapshot() => new(room, Joined, ListComplete, topic,
        members.Values.OrderBy(member => member.Name, StringComparer.OrdinalIgnoreCase).ToArray());
}
