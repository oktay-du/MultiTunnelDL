param(
    [string]$Destination = (Join-Path $PSScriptRoot 'Windows/dns-filters.zip'),
    [switch]$IncludeLocalOnly,
    [string]$LocalFilterDirectory = $env:MTDL_LOCAL_FILTERS
)
$ErrorActionPreference = 'Stop'
if ($IncludeLocalOnly) {
    if ([string]::IsNullOrWhiteSpace($LocalFilterDirectory)) {
        $LocalFilterDirectory = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'MultiTunnelDL/LocalFilters'
    }
    $LocalFilterDirectory = [IO.Path]::GetFullPath($LocalFilterDirectory)
    $sourceRoot = [IO.Path]::GetFullPath($PSScriptRoot) + [IO.Path]::DirectorySeparatorChar
    foreach ($localPath in @($LocalFilterDirectory, [IO.Path]::GetFullPath($Destination))) {
        if ($localPath.StartsWith($sourceRoot, [StringComparison]::OrdinalIgnoreCase)) {
            throw 'Use a private directory and an external -Destination for local-only filters.'
        }
    }
    $homePath = Join-Path $LocalFilterDirectory 'home-dns-rules.txt'
    $browserSources = Join-Path $LocalFilterDirectory 'browser-github-sources.txt'
}
$catalogUrl = 'https://raw.githubusercontent.com/AdguardTeam/HostlistsRegistry/main/assets/filters.json'
$registry = (Invoke-RestMethod $catalogUrl -TimeoutSec 30).filters
$licenseUrls = @{
    adguard = 'https://raw.githubusercontent.com/AdguardTeam/AdGuardSDNSFilter/master/LICENSE'
    'adguard-regional' = 'https://raw.githubusercontent.com/AdguardTeam/AdguardFilters/master/LICENSE'
    hagezi = 'https://raw.githubusercontent.com/hagezi/dns-blocklists/main/LICENSE'
    persian = 'https://raw.githubusercontent.com/PersianBlocker/PersianBlocker/main/LICENSE'
    turkish = 'https://raw.githubusercontent.com/symbuzzer/Turkish-Ad-Hosts/main/LICENSE'
    'turk-adlist' = 'https://raw.githubusercontent.com/bkrucarci/turk-adlist/master/license'
    adrules = 'https://raw.githubusercontent.com/Cats-Team/AdRules/script/LICENSE'
    abpindo = 'https://raw.githubusercontent.com/ABPindo/indonesianadblockrules/master/LICENSE'
    stevenblack = 'https://raw.githubusercontent.com/StevenBlack/hosts/master/license.txt'
    smarttv = 'https://raw.githubusercontent.com/Perflyst/PiHoleBlocklist/master/LICENSE'
    nocoin = 'https://raw.githubusercontent.com/hoshsadiq/adblock-nocoin-list/master/LICENSE'
    scam = 'https://raw.githubusercontent.com/durablenapkin/scamblocklist/master/LICENSE'
    ublock = 'https://raw.githubusercontent.com/uBlockOrigin/uAssets/master/LICENSE'
    hacked = 'https://raw.githubusercontent.com/mitchellkrogza/The-Big-List-of-Hacked-Malware-Web-Sites/master/LICENSE.md'
}
# The source catalog is shared, but each data file has its own distribution terms.
$sources = @(
    '1::adguard', '2::local', '5::local', '7::smarttv', '8::nocoin', '9::hacked', '10::scam',
    '11::local', '12::local', '19:ir:persian', '22:id:abpindo', '26:tr:turk-adlist',
    '29:cn:adrules', '30::local', '31::local', '33::stevenblack', '34::hagezi',
    '39::local', '40:tr:turkish', '44::hagezi', '47::hagezi', '50::ublock',
    '55::hagezi', '56::hagezi', '60::hagezi', '61::hagezi', '63::hagezi',
    '65::hagezi', '66::hagezi', '67::hagezi', '70::local', '72::hagezi', '73::hagezi'
)
$regionCodes = @{
    NOR = 'no'; POL = 'pl'; KOR = 'kr'; VNM = 'vn'; SWE = 'se'; IRN = 'ir'
    MKD = 'mk'; CHN = 'cn'; IDN = 'id'; TUR = 'tr'; HUN = 'hu'; LIT = 'lt'; LTU = 'lt'; ISR = 'il'
}
$defaultRegions = @('ir', 'ru', 'tr', 'en', 'cn', 'de')
foreach ($entry in $registry | Where-Object { $_.tags -contains 3 }) {
    if ($entry.downloadUrl -notmatch '/filter_(\d+)\.txt$') { throw "Unexpected registry address: $($entry.downloadUrl)" }
    $number = $Matches[1]
    if ($sources -match "^${number}:") { continue }
    $region = $regionCodes[($entry.filterKey -split '_', 2)[0]]
    if (!$region) { throw "The registry region is missing a country code: $($entry.filterKey)" }
    $sources += "${number}:${region}:local"
}
$adguardSections = @(
    'en:Englisch:BaseFilter/sections/adservers.txt',
    'ru:Russland:CyrillicFilters/RussianFilter/sections/adservers_firstparty.txt',
    'de:Deutschland:GermanFilter/sections/adservers.txt',
    'fr:Frankreich:FrenchFilter/sections/adservers.txt',
    'nl:Niederlande:DutchFilter/sections/adservers.txt',
    'it:Italien:ItalianFilter/sections/adservers.txt',
    'jp:Japan:JapaneseFilter/sections/adservers.txt',
    'pl:Polen:PolishFilter/sections/adservers.txt',
    'es-pt:Spanish and Portuguese:SpanishFilter/sections/adservers.txt',
    'ua:Ukraine:CyrillicFilters/UkrainianFilter/sections/adservers_firstparty.txt'
)
$target = [IO.Path]::GetFullPath($Destination)
$folder = [IO.Path]::GetDirectoryName($target)
[IO.Directory]::CreateDirectory($folder) | Out-Null
$staged = Join-Path $folder ('.dns-filters-' + [guid]::NewGuid().ToString('N') + '.zip')
$archive = [IO.Compression.ZipFile]::Open($staged, [IO.Compression.ZipArchiveMode]::Create)
$manifest = [Collections.Generic.List[object]]::new()
$writtenLicenses = [Collections.Generic.HashSet[string]]::new()
$http = [System.Net.Http.HttpClient]::new()
$http.Timeout = [TimeSpan]::FromSeconds(60)
$http.MaxResponseContentBufferSize = 64MB
function Write-Entry([string]$Name, [byte[]]$Data) {
    $stream = $archive.CreateEntry($Name, [IO.Compression.CompressionLevel]::Optimal).Open()
    try { $stream.Write($Data, 0, $Data.Length) } finally { $stream.Dispose() }
}
function Add-Filter([string]$Id, [string]$Name, [string]$Region, [string]$License, [string]$Url, [string]$Homepage) {
    $bytes = $http.GetByteArrayAsync($Url).GetAwaiter().GetResult()
    if ($bytes.Length -lt 100 -or [Text.Encoding]::UTF8.GetString($bytes, 0, 100) -match '<(?:html|!doctype)') {
        throw "Unexpected response for filter $Name."
    }
    Write-Entry "$Id.txt" $bytes
    $manifest.Add([ordered]@{
        Id = $Id; Name = $Name; Region = $Region; DefaultEnabled = !$Region -or $Region -in $defaultRegions
        Source = $Url; Homepage = $Homepage
        License = $(if ($License -eq 'local') { 'Local package only' } else { "licenses/$License.txt" })
        Sha256 = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes)).ToLowerInvariant()
    })
    if ($License -ne 'local' -and $writtenLicenses.Add($License)) {
        Write-Entry "licenses/$License.txt" $http.GetByteArrayAsync($licenseUrls[$License]).GetAwaiter().GetResult()
    }
}
try {
    if ($IncludeLocalOnly -and [IO.File]::Exists($homePath)) {
        $homeRules = [IO.File]::ReadAllBytes($homePath)
        Write-Entry 'home.txt' $homeRules
        $manifest.Add([ordered]@{
            Id = 'home'; Name = 'Own AdGuard rules'; Region = ''; DefaultEnabled = $true
            Source = 'MultiTunnelDL'; Homepage = ''; License = 'Benutzerregeln'
            Sha256 = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($homeRules)).ToLowerInvariant()
        })
    }
    if ($IncludeLocalOnly -and [IO.File]::Exists($browserSources)) {
        Write-Entry 'browser/github-sources.txt' ([IO.File]::ReadAllBytes($browserSources))
    }
    foreach ($spec in $sources) {
        $number, $region, $license = $spec.Split(':')
        if ($license -eq 'local' -and !$IncludeLocalOnly) { continue }
        $url = "https://adguardteam.github.io/HostlistsRegistry/assets/filter_$number.txt"
        $entry = @($registry | Where-Object downloadUrl -EQ $url)
        if ($entry.Count -ne 1) { throw "Filter source $number is missing or ambiguous." }
        Add-Filter "list-$number" $entry[0].name $region $license $url $entry[0].homepage
    }
    foreach ($spec in $adguardSections) {
        $region, $name, $path = $spec.Split(':')
        Add-Filter "adguard-$region" "AdGuard · $name" $region 'adguard-regional' `
            "https://adguardteam.github.io/AdguardFilters/$path" 'https://github.com/AdguardTeam/AdGuardSDNSFilter'
    }
    Write-Entry 'manifest.json' ([Text.Encoding]::UTF8.GetBytes((ConvertTo-Json -InputObject $manifest.ToArray() -Depth 4)))
    $archive.Dispose()
    [IO.File]::Move($staged, $target, $true)
    Write-Host "$($manifest.Count) DNS-Filterlisten: $target"
}
finally {
    $archive.Dispose()
    $http.Dispose()
    if ([IO.File]::Exists($staged)) { [IO.File]::Delete($staged) }
}
