# Fetches VsixPublisher.exe from a pinned Microsoft.VSSDK.BuildTools package and prints its path.
#
# The VsixPublisher that ships with the runner's Visual Studio is not used: 18.13.1091 exchanges the
# OIDC token and then has every upload refused with VS30063 ("not authorized"), while 18.12.1606
# uploads with the same trusted publishing policy. The package is checked against its SHA-512 before
# anything in it is run, and the version and hash change only together, by hand.

$ErrorActionPreference = 'Stop'

$version = '18.12.1606'
$sha512 = 'USqvVK+43nKAtT9xx5FCH00xUPudLreGa4GMc886MnUwj98avOvhWgdQPSxZrxaFK75Ubj5q8J69Wa3sYAG2DA=='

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
