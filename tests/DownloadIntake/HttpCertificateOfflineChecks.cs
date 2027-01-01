using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using MultiTunnelDL.Core;

internal static class HttpCertificateOfflineChecks
{
    internal static async Task Run()
    {
        void Require(bool ok, string message)
        {
            if (!ok) throw new InvalidDataException(message);
        }
        var url = new Uri("https://files.example.org:8443/one.txt");
        var item = new DownloadItem("1",url.AbsoluteUri,url.Host);
        var targets = HttpCertificateExceptions.Normalize("https://FILES.example.org:8443/\nhttps://files.example.org:8443");
        bool Applies(Uri address, bool account=false) => HttpCertificateExceptions.Applies(targets, item, address, account);
        Require(targets=="https://files.example.org:8443" && Applies(url) &&
            !HttpCertificateExceptions.Applies(new Settings().HttpCertificateExceptionOrigins,item,url,false) &&
            !Applies(url,true) && !Applies(new Uri(url,"?private=1")) && !Applies(new Uri("https://files.example.org/one.txt")) &&
            !Applies(new Uri("https://sub.files.example.org:8443/one.txt")) && !Applies(new Uri("http://files.example.org:8443/one.txt")),
            "TLS scope or default");
        foreach (var bad in new[]{"http://a.example.org","https://*.example.org","https://user@files.example.org",
            "https://files.example.org/a","https://files.example.org?a","https://127.0.0.1","https://localhost"})
        {
            try { HttpCertificateExceptions.Normalize(bad); throw new InvalidDataException("Accepted bad origin"); }
            catch (FormatException) { }
        }
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(14));
        var token = stop.Token;
        using var rsa = RSA.Create(2048);
        var csr = new CertificateRequest("CN=unrelated.invalid",rsa,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
        using var transient = csr.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-3),DateTimeOffset.UtcNow.AddHours(1));
        using var cert = X509CertificateLoader.LoadPkcs12(transient.Export(X509ContentType.Pkcs12),null,X509KeyStorageFlags.UserKeySet);
        var context = SslStreamCertificateContext.Create(cert,null,offline:true);
        foreach(var redirect in new[]{false,true})
        {
            using var streams = new MemoryDuplex();
            int calls = 0;
            using var client = HttpCertificateExceptions.Client(url, (h,p,_) =>
            {
                Require(h==url.Host && p==url.Port && ++calls==1,"TLS unexpected dial");
                return Task.FromResult(streams.Client);
            });
            using var request = new HttpRequestMessage(HttpMethod.Get,url);
            request.Headers.TryAddWithoutValidation("Cookie","x=fixture");
            foreach(var test in new[]{request,new HttpRequestMessage(HttpMethod.Get,new Uri(url,"/other"))})
            {
                try { using var rejected = await client.SendAsync(test,token); throw new InvalidOperationException("Expected rejection"); }
                catch(IOException) { }
            }
            Require(calls==0,"TLS guard ran after transport");
            using var server = new SslStream(streams.Server);
            async Task Respond()
            {
                await server.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                    { ServerCertificateContext=context, AllowTlsResume=false },token);
                using var reader = new StreamReader(server,Encoding.ASCII,false,1024,true);
                Require(await reader.ReadLineAsync(token)=="GET /one.txt HTTP/1.1","TLS path");
                while (await reader.ReadLineAsync(token) is { Length: >0 }) {}
                string status=redirect?"302 Found\r\nLocation: https://other.example.org/next":"200 OK";
                await server.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Length: 4\r\nConnection: close\r\n\r\nDATA"),token);
            }
            var response = Respond();
            try { Require(await client.GetStringAsync(url,token)=="DATA" && !redirect, "TLS response"); }
            catch(IOException e) when (redirect && e.Message.Contains("Redirects are blocked", StringComparison.Ordinal)) {}
            await response;
            Require(calls==1,"TLS redirect followed");
        }
        Require(Transport.TlsOptions().RemoteCertificateValidationCallback==null,"Shared validation changed");
        Console.WriteLine("OK isolated TLS over memory streams, host, port, credentials, redirect, strict default");
    }
}
