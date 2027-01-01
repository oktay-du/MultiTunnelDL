param([string]$Destination = (Join-Path $PSScriptRoot 'Windows/tunnel-bootstrap.json'))
$ErrorActionPreference = 'Stop'
$feeds = [ordered]@{
    'MahsaNet · Iran MCI' = 'https://raw.githubusercontent.com/mahsanet/MahsaFreeConfig/main/mci/sub_1.txt'
    'MahsaNet · Iran MTN' = 'https://raw.githubusercontent.com/mahsanet/MahsaFreeConfig/main/mtn/sub_1.txt'
    'IRV2ray · Iran' = 'https://raw.githubusercontent.com/Mohammadgb0078/IRV2ray/main/vless.txt'
    'RaMiNZer0 · Iran' = 'https://raw.githubusercontent.com/RaMiNZer0/free-v2ray-configs-iran/main/sub.txt'
    'igareck · Russia' = 'https://raw.githubusercontent.com/igareck/vpn-configs-for-russia/main/BLACK_VLESS_RUS.txt'
    'Pawdroid · China' = 'https://raw.githubusercontent.com/Pawdroid/Free-servers/main/sub'
    'ProxyScrape · Public' = 'https://raw.githubusercontent.com/ProxyScrape/free-proxy-list/main/proxies/all/data.txt'
    'Proxifly · Public' = 'https://raw.githubusercontent.com/proxifly/free-proxy-list/main/proxies/all/data.txt'
}

$client = [Net.Http.HttpClient]::new()
$target = [IO.Path]::GetFullPath($Destination)
try {
    $client.Timeout = [TimeSpan]::FromSeconds(20)
    $samples = foreach ($feed in $feeds.GetEnumerator()) {
        try {
            $stream = $client.GetStreamAsync($feed.Value).GetAwaiter().GetResult()
            try {
                $buffer = [byte[]]::new(65536)
                $length = $stream.ReadAtLeast($buffer, $buffer.Length, $false)
                $plain = [Text.Encoding]::UTF8.GetString($buffer, 0, $length).Trim([char]0xfeff).Trim()
                if ($plain -match '^[A-Za-z0-9+/=\s]+$') {
                    $encoded = $plain -replace '\s',''
                    $aligned = $encoded.Length - ($encoded.Length % 4)
                    $plain = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($encoded.Substring(0, $aligned)))
                }
                $lines = $plain -split '\r?\n'
                if ($length -eq $buffer.Length) { $lines = $lines | Select-Object -SkipLast 1 }
                $nodes = @($lines | ForEach-Object Trim | Where-Object {
                    $_.Length -le 3000 -and $_ -match '^(vless|vmess|ss|trojan|hy2|hysteria2|tuic|anytls|https?|socks4a?|socks5)://\S+$'
                } | Select-Object -Unique -First 16)
                if ($nodes.Count -eq 0) { throw 'No supported list format.' }
                $audience = switch -Wildcard ($feed.Key) { '*Iran*' { 'ir' }; '*Russia*' { 'ru' }; '*China*' { 'cn' } }
                [ordered]@{ Name = $feed.Key; Landing = $feed.Value; Nodes = $nodes; Audience = $audience }
                Write-Host "$($feed.Key) · $($nodes.Count) profiles"
            } finally { $stream.Dispose() }
        } catch {
            # Never use a previous file as a source for release credentials.
            Write-Warning "$($feed.Key) · Source temporarily unavailable."
        }
    }
    if (@($samples).Count -eq 0) { throw 'No release profiles found.' }
    New-Item -ItemType Directory -Path ([IO.Path]::GetDirectoryName($target)) -Force | Out-Null
    $temporary = "$target.$([Guid]::NewGuid().ToString('N')).tmp"
    try {
        ConvertTo-Json -InputObject @($samples) -Depth 4 | Set-Content -LiteralPath $temporary -Encoding utf8
        [IO.File]::Move($temporary, $target, $true)
    }
    finally { [IO.File]::Delete($temporary) }
} finally { $client.Dispose() }
