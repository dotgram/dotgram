# Fetches VsixPublisher.exe from a pinned Microsoft.VSSDK.BuildTools package and prints its path.
#
# The VsixPublisher that ships with the runner's Visual Studio (18.13.1091) has every upload refused
# with VS30063 after a trusted publishing exchange, and 18.12.1606 fails to load its own
# Microsoft.Identity.Client (VsixPub0031). 18.9.820 is the newest that publishes with a session token;
# the workflow makes the exchange itself, so this one needs no -oidc. The package is checked against
# its SHA-512 before anything in it is run, and the version and hash change only together, by hand.

$ErrorActionPreference = 'Stop'

$version = '18.9.820'
$sha512 = 'R13VOYo+/h05Aycz6O1RRRblxDL9YTI+TMKsCwAOkoj0S8t0oH1E/9mRLtciTmUQlcvReNpjtmDoqJOAJKXU/Q=='

$directory = Join-Path $env:RUNNER_TEMP "vssdk-buildtools-$version"
$package = "$directory.nupkg"
$url = "https://api.nuget.org/v3-flatcontainer/microsoft.vssdk.buildtools/$version/microsoft.vssdk.buildtools.$version.nupkg"

Invoke-WebRequest -Uri $url -OutFile $package

$bytes = [System.IO.File]::ReadAllBytes($package)
$actual = [System.Convert]::ToBase64String([System.Security.Cryptography.SHA512]::HashData($bytes))

if ($actual -ne $sha512) {
	Write-Error "Microsoft.VSSDK.BuildTools $version has SHA-512 $actual, expected $sha512."
	exit 1
}

Expand-Archive -Path $package -DestinationPath $directory -Force

$tool = Join-Path $directory 'tools\vssdk\bin\VsixPublisher.exe'

if (-not (Test-Path $tool)) {
	Write-Error "VsixPublisher.exe is not where Microsoft.VSSDK.BuildTools $version keeps it: $tool"
	exit 1
}

Write-Host "VsixPublisher $((Get-Item $tool).VersionInfo.FileVersion) from Microsoft.VSSDK.BuildTools $version"
"path=$tool" >> $env:GITHUB_OUTPUT
