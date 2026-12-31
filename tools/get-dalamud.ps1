# Downloads the one Dalamud that CI builds against, checks its SHA-256 and unpacks it. Runs under Windows PowerShell 5.1
# and pwsh. A failure stops before anything is unpacked.
#
# To move to a newer Dalamud: take the commit of https://github.com/goatcorp/dalamud-distrib that last changed latest.zip,
# and set both values below. The workflows then check that its API level is the one in Hebe/Hebe.csproj.
#
#   & ./tools/get-dalamud.ps1 -Folder dalamud_dist
param(
    [Parameter(Mandatory = $true)][string]$Folder,
    [string]$Url = 'https://raw.githubusercontent.com/goatcorp/dalamud-distrib/ab5a79e4759de309924415f2c11ebb7a3f870793/latest.zip',
    [string]$Sha256 = '180f92091ce4860db43f8033e3a33c614d6bf57bd1cb6a9f8d1de1b5ee6a114b'
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'   # Windows PowerShell's progress bar makes a download many times slower

$zip = "$Folder.zip"
Invoke-WebRequest $Url -OutFile $zip -UseBasicParsing
$found = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash
if ($found -ne $Sha256) {
    Remove-Item -LiteralPath $zip
    [Console]::Error.WriteLine("get-dalamud: hash - $Url has SHA-256 $found, expected $Sha256")
    exit 1
}
Expand-Archive -LiteralPath $zip -DestinationPath $Folder
Remove-Item -LiteralPath $zip
Write-Host "get-dalamud: OK - $Folder"
