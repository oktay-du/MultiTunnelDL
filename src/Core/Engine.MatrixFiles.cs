using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;

namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    private Task DeliverMatrixFile(RelayTarget target, RelayMessage transfer, CancellationToken token) =>
        WithRelayTransport(target.Route, token, async transport =>
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromMinutes(30));
            var http = transport.Client;
            string room = Uri.EscapeDataString(target.Room);
            string filename = Path.GetFileName(transfer.Content);
            using var encryption = await Execute(HttpMethod.Get, $"/_matrix/client/v3/rooms/{room}/state/m.room.encryption");
            if (encryption.StatusCode != HttpStatusCode.NotFound || await Field(encryption, "errcode") != "M_NOT_FOUND")
                throw new IOException(I18n.Diagnostic("Matrix file sharing requires an unencrypted space.", "2214dbbe8813"));
            using var identity = await Execute(HttpMethod.Get, "/_matrix/client/v3/account/whoami");
            string user = await Field(identity, "user_id");
            if (!identity.IsSuccessStatusCode || user.Length == 0 || (target.User.Length > 0 && user != target.User))
                throw new IOException(I18n.Diagnostic("The matrix access belongs to another user ID.", "4b9770e57ef1"));
            if (target.Public)
            {
                using var policy = await Execute(HttpMethod.Get, $"/_matrix/client/v3/rooms/{room}/state/m.room.join_rules");
                if (!policy.IsSuccessStatusCode || await Field(policy, "join_rule") != "public")
                    throw new IOException(I18n.Diagnostic("This Matrix space is not public.", "956286162b6e"));
            }

            await using var file = new FileStream(transfer.Content, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, true);
            if (Convert.ToHexString(await SHA256.HashDataAsync(file, deadline.Token)) != transfer.AssetHash)
                throw new IOException(I18n.Diagnostic("The file has been modified since the release.", "4880e116b92c"));
            if (!delivery.IsCurrent(target.Id, transfer.Id)) return;
            file.Position = 0;
            long length = file.Length;
            string? allocated = delivery.Media(target.Id, transfer.Id);
            if (allocated is null)
            {
                using var create = await Execute(HttpMethod.Post, "/_matrix/media/v1/create");
                if (!create.IsSuccessStatusCode) throw new IOException($"{I18n.Diagnostic("Matrix media reservation failed (", "6d9f8b866253")}{(int)create.StatusCode}).");
                allocated = await Field(create, "content_uri");
                if (!Uri.TryCreate(allocated, UriKind.Absolute, out var uri) || uri.Scheme != "mxc" || uri.Host.Length == 0)
                    throw new IOException(I18n.Diagnostic("The Matrix server did not return a media ID.", "bf23a07ce375"));
                delivery.Media(target.Id, transfer.Id, allocated);
            }
            if (!Uri.TryCreate(allocated, UriKind.Absolute, out var media) || media.Scheme != "mxc" ||
                media.Authority.Length == 0 || media.AbsolutePath.Length < 2)
                throw new IOException(I18n.Diagnostic("Invalid stored matrix media ID.", "cbf6c3138571"));
            string mediaPath = Uri.EscapeDataString(media.Authority) + "/" + Uri.EscapeDataString(media.AbsolutePath.TrimStart('/'));
            using var body = new StreamContent(file);
            body.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            body.Headers.ContentLength = length;
            using var upload = await Execute(HttpMethod.Put, "/_matrix/media/v3/upload/" + mediaPath + "?filename=" + Uri.EscapeDataString(filename), body);
            if (upload.StatusCode == HttpStatusCode.NotFound)
            {
                delivery.Media(target.Id, transfer.Id, null);
                throw new IOException(I18n.Diagnostic("The matrix media ID has expired, and a new one is reserved at the next attempt.", "7a295d1e64f6"));
            }
            if (!upload.IsSuccessStatusCode && (upload.StatusCode != HttpStatusCode.Conflict || await Field(upload, "errcode") != "M_CANNOT_OVERWRITE_MEDIA"))
                throw new IOException($"{I18n.Diagnostic("Matrix file upload failed (", "8b1082b1d5c4")}{(int)upload.StatusCode}).");
            if (!delivery.IsCurrent(target.Id, transfer.Id)) return;
            using var message = JsonContent.Create(new { msgtype = "m.file", body = filename, filename, url = allocated,
                info = new { size = length, mimetype = "application/octet-stream" } });
            using var post = await Execute(HttpMethod.Put, $"/_matrix/client/v3/rooms/{room}/send/m.room.message/{transfer.Id}", message);
            string receipt = await Field(post, "event_id");
            if (!post.IsSuccessStatusCode || receipt.Length == 0)
                throw new IOException($"{I18n.Diagnostic("Matrix file post failed (", "59fe03ce5bf8")}{(int)post.StatusCode}).");
            delivery.Delivered(target.Id, transfer.Id, receipt);

            async Task<HttpResponseMessage> Execute(HttpMethod method, string path, HttpContent? content = null)
            {
                using var request = new HttpRequestMessage(method, target.Address.TrimEnd('/') + path);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", target.Secret);
                request.Options.Set(Transport.NoRedirect, true);
                request.Content = content;
                return await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            }

            async Task<string> Field(HttpResponseMessage response, string name)
            {
                await using var stream = await response.Content.ReadAsStreamAsync(deadline.Token);
                using var json = JsonDocument.Parse(await Torrent.ReadBounded(stream, 1024 * 1024, deadline.Token));
                return json.RootElement.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
                    ? value.GetString() ?? "" : "";
            }
        });
}
