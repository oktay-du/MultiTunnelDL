using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;

namespace MultiTunnelDL.Core;

public sealed record RelayTarget(string Id, string Name, string Kind, string Address, string Room, string User,
    string Secret, string TlsName, string Route, bool Public, bool Receive, bool Send, bool Pseudonym = false);

public sealed record RelayTargetView(string Id, string Name, string Kind, string Address, string Room, string User,
    bool HasSecret, string TlsName, string Route, bool Public, bool Receive, bool Send, string Status, bool Pseudonym = false);

public sealed record RelayDelivery(string Target, string State = "Waiting", string? Receipt = null);
public sealed record RelayMessage(string Id, DateTimeOffset When, string Sender, string Network, string? Origin,
    string Content, string Kind, bool Public, bool CatchUp, RelayDelivery[] Delivery, string? AssetHash = null, string? RelayAlias = null);

internal sealed record OpenNapListenerPlan(string Address, int IndexPort, int DataPort, string Secret, OpenNapUploadOptions? Upload = null);

internal sealed record RelayJournal(RelayTarget[] Targets, RelayMessage[] Messages, bool Running = false, Dictionary<string, string>? Cursors = null, string? AliasKey = null, OpenNapListenerPlan? Listener = null)
{
    public string? HomeRoom { get; init; }
    internal static RelayJournal Empty { get; } = new([], []);
}

internal sealed class DeliveryHub
{
    private readonly object gate = new();
    private readonly string path;
    private RelayJournal journal;
    private readonly ConcurrentDictionary<string, string> status = new();
    private const int HistoryLimit = 1200;
    private const int WorkLimit = 2000;
    private readonly TimeProvider clock;
    internal static readonly string[] FileTargets = ["file-opennap", "file-torrent", "file-matrix"];

    internal DeliveryHub(string path, TimeProvider? clock = null)
    {
        this.path = path;
        this.clock = clock ?? TimeProvider.System;
        journal = Storage.ReadProtected<RelayJournal>(path) ?? RelayJournal.Empty;
    }

    internal OpenNapListenerPlan? Listener { get { lock (gate) return journal.Listener; } }

    internal void ConfigureListener(OpenNapListenerPlan? plan)
    {
        lock (gate) if (journal.Listener != plan) Commit(journal with { Listener = plan });
    }

    internal string? HomeRoom { get { lock (gate) return journal.HomeRoom; } }

    internal string? ChooseHome(string? id)
    {
        lock (gate)
        {
            if (id != null && !journal.Targets.Any(t => t.Id == id && t.Public && !FileTargets.Contains(t.Kind)))
                throw new FormatException(I18n.Diagnostic("Only a publicly linked chat room can serve as a starting room.", "0c87fa7f946e"));
            if (id != journal.HomeRoom) Commit(journal with { HomeRoom = id });
            return id;
        }
    }

    internal RelayMessage LocalNote(string text)
    {
        text = text.Trim();
        if (!RelayText.Compatible(text)) throw new FormatException(I18n.Diagnostic("Invalid local message.", "0ea9bb4747fe"));
        lock (gate)
        {
            // Local-only notes are never eligible for network delivery, even after adding targets.
            var note = new RelayMessage(Guid.NewGuid().ToString("N"), clock.GetUtcNow(), "Meas", "MTDL",
                null, text, "local-note", false, false, []);
            Commit(journal with { Messages = Trim([.. journal.Messages, note]) });
            return note;
        }
    }

    internal bool Running { get { lock (gate) return journal.Running; } }
    internal RelayTarget[] Targets() { lock (gate) return [.. journal.Targets]; }
    internal RelayTargetView[] Views()
    {
        lock (gate) return journal.Targets.Select(t => new RelayTargetView(t.Id, t.Name, t.Kind, t.Address, t.Room, t.User,
            t.Secret.Length > 0, t.TlsName, t.Route, t.Public, t.Receive, t.Send, status.GetValueOrDefault(t.Id, "Waiting"), t.Pseudonym)).ToArray();
    }

    internal void SetRunning(bool running)
    {
        lock (gate) if (journal.Running != running) Commit(journal with { Running = running });
    }

    internal string Cursor(string target)
    {
        lock (gate) return journal.Cursors?.GetValueOrDefault(target) ?? "";
    }

    internal void Cursor(RelayTarget target, string cursor)
    {
        lock (gate)
        {
            if (!journal.Running || !journal.Targets.Contains(target) ||
                journal.Cursors?.GetValueOrDefault(target.Id) == cursor) return;
            var values = new Dictionary<string, string>(journal.Cursors ?? []) { [target.Id] = cursor };
            Commit(journal with { Cursors = values });
        }
    }

    internal void ResetFiles()
    {
        lock (gate)
        {
            var values = journal.Messages.Select(m => m.Kind == "file" ? m with
            {
                Delivery = m.Delivery.Select(d => d.State == "Active" ? new RelayDelivery(d.Target) : d).ToArray()
            } : m).ToArray();
            if (values.Any(m => m.Kind == "file")) Commit(journal with { Messages = values });
        }
    }

    internal RelayMessage[] Messages()
    {
        lock (gate) return journal.Messages.Select(m => m with { Delivery = [.. m.Delivery] }).ToArray();
    }

    internal void Status(string target, string value) => status[target] = value;

    internal string Save(RelayTarget target)
    {
        lock (gate)
        {
            var original = journal.Targets.FirstOrDefault(t => t.Id == target.Id);
            if (!FileTargets.Contains(target.Kind) && journal.Targets.Any(t => t.Id != target.Id &&
                t.Kind == target.Kind && t.Address.Equals(target.Address, StringComparison.OrdinalIgnoreCase) &&
                t.Room.Equals(target.Room, StringComparison.OrdinalIgnoreCase)))
                throw new IOException(I18n.Diagnostic("This network and this space are already connected.", "0861e47eae66"));
            if (original is null && journal.Targets.Length >= 24) throw new IOException(I18n.Diagnostic("A maximum of 24 delivery destinations are possible.", "d400a07457ef"));
            if (original is not null && (original.Kind != target.Kind || original.Address != target.Address ||
                original.Room != target.Room || original.User != target.User || original.Public != target.Public))
                throw new IOException(I18n.Diagnostic("Create a new destination for another room or account.", "382dadd0d593"));
            if (target.Secret.Length == 0 && original is not null) target = target with { Secret = original.Secret };
            RelayTarget[] targets = [.. journal.Targets.Where(t => t.Id != target.Id), target];
            var messages = journal.Messages.Select(m =>
                target.Send && Eligible(m, target) && m.CatchUp && !m.Delivery.Any(d => d.Target == target.Id)
                    ? m with { Delivery = [.. m.Delivery, new(target.Id)] } : m).ToArray();
            Commit(journal with { Targets = targets, Messages = messages });
            return target.Id;
        }
    }

    internal void Remove(string id)
    {
        lock (gate)
        {
            if (journal.Messages.Any(m => m.Kind == "file" && m.Delivery.Any(d => d.Target == id)))
                throw new IOException(I18n.Diagnostic("First, end the releases associated with this goal.", "c18c13c0e62d"));
            var cursors = new Dictionary<string, string>(journal.Cursors ?? []);
            cursors.Remove(id);
            Commit(journal with { Targets = journal.Targets.Where(t => t.Id != id).ToArray(),
                Messages = journal.Messages.Select(m => m with
                {
                    Delivery = m.Delivery.Where(d => d.Target != id).ToArray()
                }).ToArray(), Cursors = cursors, HomeRoom = journal.HomeRoom == id ? null : journal.HomeRoom });
            status.TryRemove(id, out _);
        }
    }

    internal RelayMessage Enqueue(string body, string kind, string? only, string[]? selected, string? hash = null)
    {
        lock (gate)
        {
            if (ActiveCount(journal.Messages) >= WorkLimit) throw new IOException(I18n.Diagnostic("Too many still active delivery.", "837be933b394"));
            if (kind is not ("chat" or "file")) throw new FormatException(I18n.Diagnostic("Unknown delivery type.", "d3013d99f5ab"));
            bool file = kind == "file";
            var targets = journal.Targets.Where(t => t.Send && (file ? FileTargets.Contains(t.Kind) : !FileTargets.Contains(t.Kind)) &&
                (only is not null ? t.Id == only : file || t.Public) &&
                (selected is null || selected.Contains(t.Id, StringComparer.Ordinal))).ToArray();
            if (only is not null && targets.Length != 1) throw new IOException(I18n.Diagnostic("For this room, sending is deactivated.", "9c13e6b4c9a0"));
            if (file && journal.Messages.Any(m => m.Kind == "file" && m.Content.Equals(body, StringComparison.OrdinalIgnoreCase)))
                throw new IOException(I18n.Diagnostic("This file is already in the release queue.", "d3262b916119"));
            if (!file && targets.Length == 0) throw new IOException(I18n.Diagnostic("Activate at least one chat destination.", "686a623d92db"));
            var message = new RelayMessage(Guid.NewGuid().ToString("N"), clock.GetUtcNow(), "Meas", "MTDL", only, body, kind,
                !file && only is null, file && selected is null, targets.Select(t => new RelayDelivery(t.Id)).ToArray(), hash);
            Commit(journal with { Messages = Trim([.. journal.Messages, message]) });
            return message;
        }
    }

    internal RelayMessage? Pending(string target, Func<RelayMessage, bool>? eligible = null, bool includeUnconfirmed = false)
    {
        lock (gate) return journal.Messages.FirstOrDefault(m => m.Delivery.Any(d => d.Target == target && (d.State == "Waiting" || includeUnconfirmed && d.State == "Unconfirmed")) && (eligible?.Invoke(m) ?? true));
    }

    internal bool IsCurrent(string target, string message)
    {
        lock (gate) return journal.Messages.Any(m => m.Id == message && m.Delivery.Any(d => d.Target == target));
    }

    internal void Delivered(string target, string id, string receipt, bool activeFile = false)
    {
        lock (gate)
        {
            var entry = journal.Messages.FirstOrDefault(m => m.Id == id);
            var delivery = entry?.Delivery.FirstOrDefault(d => d.Target == target);
            if (entry is null || delivery is null || delivery.State is not ("Waiting" or "Unconfirmed")) return;
            var current = delivery with { State = activeFile ? "Active" : "Confirmed", Receipt = receipt };
            Update(entry with { Delivery = entry.Delivery.Select(d => d.Target == target ? current : d).ToArray() });
        }
    }

    internal void Unconfirmed(string target, string id)
    {
        lock (gate)
        {
            var entry = journal.Messages.FirstOrDefault(m => m.Id == id);
            if (entry is null || !entry.Delivery.Any(d => d.Target == target && d.State == "Waiting")) return;
            Update(entry with { Delivery = entry.Delivery.Select(d => d.Target == target
                ? d with { State = "Unconfirmed" } : d).ToArray() });
        }
    }

    internal string? Media(string target, string id)
    {
        lock (gate) return journal.Messages.FirstOrDefault(m => m.Id == id)?.Delivery.SingleOrDefault(d => d.Target == target)?.Receipt;
    }

    internal void Media(string target, string id, string? receipt)
    {
        lock (gate)
        {
            var entry = journal.Messages.FirstOrDefault(m => m.Id == id);
            if (entry is null) throw new OperationCanceledException(I18n.Diagnostic("Release was terminated.", "d77c6b9efa11"));
            Update(entry with { Delivery = entry.Delivery.Select(d => d.Target == target && d.State == "Waiting"
                ? d with { Receipt = receipt } : d).ToArray() });
        }
    }

    internal void ReopenFile(string target, string id)
    {
        lock (gate)
        {
            var entry = journal.Messages.FirstOrDefault(m => m.Id == id && m.Kind == "file");
            if (entry is null || !entry.Delivery.Any(d => d.Target == target && d.State == "Active")) return;
            Update(entry with { Delivery = entry.Delivery.Select(d => d.Target == target ? new RelayDelivery(target) : d).ToArray() });
        }
    }

    internal RelayMessage? RemoveFile(string id)
    {
        lock (gate)
        {
            var entry = journal.Messages.FirstOrDefault(m => m.Id == id && m.Kind == "file");
            if (entry is null) return null;
            Commit(journal with { Messages = journal.Messages.Where(m => m.Id != id).ToArray() });
            return entry;
        }
    }

    internal void Incoming(RelayTarget source, string sender, string networkId, string visible, string? transaction, bool own)
    {
        if (visible.Length == 0 || visible.Length > 2000 || visible.Any(char.IsControl)) return;
        lock (gate)
        {
            if (!journal.Targets.Contains(source)) return;
            if (transaction is not null && own)
            {
                var match = journal.Messages.FirstOrDefault(m => RelayText.Key(m.Id) == transaction &&
                    m.Delivery.Any(d => d.Target == source.Id) && RelayText.For(m, source.Kind) == visible);
                if (match is not null)
                {
                    Delivered(source.Id, match.Id, networkId);
                    return;
                }
            }
            if (!journal.Running || !source.Receive) return;
            string id = source.Id + ":" + networkId;
            if (journal.Messages.Any(m => m.Id == id || m.Delivery.Any(d => d.Target == source.Id && d.Receipt == networkId))) return;
            string? aliasKey = journal.AliasKey;
            string? alias = null;
            if (source.Pseudonym)
            {
                aliasKey ??= Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
                byte[] digest = System.Security.Cryptography.HMACSHA256.HashData(Convert.FromHexString(aliasKey),
                    Encoding.UTF8.GetBytes(source.Id + "\n" + sender));
                alias = "Guest" + Convert.ToHexString(digest)[..10];
            }
            var message = new RelayMessage(id, clock.GetUtcNow(), sender, source.Kind, source.Id, visible,
                "incoming", source.Public, false, [], RelayAlias: alias);
            // Tagged lines may have crossed a bridge already. Display them with their real source and avoid replay loops.
            if (source.Public && !own && transaction is null && RelayText.Compatible(visible) && ActiveCount(journal.Messages) < WorkLimit)
            {
                var targets = journal.Targets.Where(t => t.Send && t.Public && t.Id != source.Id && !FileTargets.Contains(t.Kind)).ToArray();
                if (targets.Length > 0)
                    message = message with { Delivery = targets.Select(t => new RelayDelivery(t.Id)).ToArray() };
            }
            Commit(journal with { Messages = Trim([.. journal.Messages, message]), AliasKey = aliasKey });
        }
    }

    private void Update(RelayMessage message) =>
        Commit(journal with { Messages = journal.Messages.Select(m => m.Id == message.Id ? message : m).ToArray() });

    private static bool Eligible(RelayMessage message, RelayTarget target) => message.Kind == "file" && FileTargets.Contains(target.Kind);
    private static bool Active(RelayMessage message) => message.Kind == "file" || message.Delivery.Any(d => d.State is "Waiting" or "Unconfirmed");
    private static int ActiveCount(IEnumerable<RelayMessage> messages) => messages.Count(Active);
    private static RelayMessage[] Trim(RelayMessage[] messages) => messages.Where(Active)
        .Concat(messages.Where(m => !Active(m)).TakeLast(HistoryLimit)).OrderBy(m => m.When).ToArray();

    private void Commit(RelayJournal value)
    {
        Storage.WriteProtected(path, value);
        journal = value;
    }
}

internal static class RelayText
{
    private const string Marker = " [MTDL:";
    internal static bool Compatible(string text) => text.Length is > 0 and <= 280 &&
        text.All(c => c is >= ' ' and <= 'ÿ' && !char.IsControl(c)) && !text.Contains(Marker, StringComparison.Ordinal);

    internal static string Tag(RelayMessage message, string kind) => For(message, kind) + Marker + Key(message.Id) + "]";
    internal static string For(RelayMessage message, string kind)
    {
        string text = message.Kind == "incoming" ? $"[{message.Network} {CleanSender(message.RelayAlias ?? message.Sender)}] {message.Content}" : message.Content;
        return kind == "OpenNap" ? string.Concat(text.Select(c => c <= 'ÿ' ? c.ToString() : $"\\u{(int)c:x4}")) : text;
    }
    internal static string Key(string id) => id.Length == 32 && Guid.TryParseExact(id, "N", out _) ? id :
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(id)))[..32].ToLowerInvariant();

    internal static (string Text, string? Id) Split(string text)
    {
        int offset = text.LastIndexOf(Marker, StringComparison.Ordinal);
        if (offset <= 0 || text.Length != offset + Marker.Length + 33 || text[^1] != ']') return (text, null);
        string id = text.Substring(offset + Marker.Length, 32);
        return Guid.TryParseExact(id, "N", out _) ? (text[..offset], id.ToLowerInvariant()) : (text, null);
    }

    private static string CleanSender(string sender) => new(sender.Where(c => c is > ' ' and <= 'ÿ' && c != ']' &&
        !char.IsControl(c)).Take(32).ToArray());
}
