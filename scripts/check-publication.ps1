$ErrorActionPreference = 'Stop'
# A managed executable's #US heap contains length-prefixed UTF-16 strings at
# both even and odd offsets. Reading those bytes as ASCII can invent drive
# paths between adjacent characters, and a single UTF-16 pass misses strings.
function Get-PublicationExecutableText([byte[]]$Bytes) {
    $ascii = [Text.Encoding]::ASCII.GetString($Bytes)
    $utf16 = [Text.Encoding]::Unicode.GetString($Bytes)
    if (-not ('System.Reflection.PortableExecutable.PEReader' -as [type])) {
        return $ascii + "`n" + $utf16
    }
    $stream = [IO.MemoryStream]::new($Bytes, $false)
    $pe = [System.Reflection.PortableExecutable.PEReader]::new($stream)
    try {
        if (-not $pe.HasMetadata) { return $ascii + "`n" + $utf16 }
        $reader = [System.Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($pe)
        $ext = [System.Reflection.Metadata.Ecma335.MetadataReaderExtensions]
        $heap = [System.Reflection.Metadata.Ecma335.HeapIndex]::UserString
        $start = $pe.PEHeaders.MetadataStartOffset + $ext::GetHeapMetadataOffset($reader, $heap)
        $size = $ext::GetHeapSize($reader, $heap)
        $handle = [System.Reflection.Metadata.Ecma335.MetadataTokens]::UserStringHandle(0)
        $strings = [Text.StringBuilder]::new()
        while (-not ($handle = $ext::GetNextHandle($reader, $handle)).IsNil) {
            [void]$strings.AppendLine($reader.GetUserString($handle))
        }
        return $ascii.Remove($start, $size).Insert($start, "`n") + "`n" + $utf16 + "`n" + $strings.ToString()
    } catch [BadImageFormatException] {
        return $ascii + "`n" + $utf16
    } finally {
        $pe.Dispose()
        $stream.Dispose()
    }
}
$publicationRoot = Split-Path -Parent $PSScriptRoot
$publicationPatterns = [ordered]@{
    'hardcoded_drive_path' = '(?<![A-Za-z0-9])[A-Za-z]:(?:\\|/(?!/))'
    'api_or_github_key' = '\b(?:sk-[A-Za-z0-9_-]{20,}|gh[pousr]_[A-Za-z0-9]{20,}|github_pat_[A-Za-z0-9_]{20,})\b'
    'jwt' = '\beyJ[A-Za-z0-9_-]{30,}\.[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+\b'
    'private_key' = '-----BEGIN (?:RSA |EC |OPENSSH )?PRIVATE KEY-----'
    'email' = '[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}'
}
$publicationFindings = @()
$publicationFiles = @(Get-ChildItem -LiteralPath $publicationRoot -Recurse -File -Force | Where-Object {
    $_.FullName -notmatch '[\\/]\.git[\\/]|[\\/]test-results[\\/]'
})
foreach ($publicationFile in $publicationFiles) {
    $publicationRelative = $publicationFile.FullName.Substring($publicationRoot.Length + 1).Replace('\', '/')
    if ($publicationFile.Name -match '^(?:auth|status|follower-status|rate-preferences)\.json$|^-?\.env(?:\.|$)|-live|verification\.json$|^quota-startup-' -or
        $publicationFile.Extension -in '.jsonl', '.log', '.zip', '.pdb') {
        $publicationFindings += [pscustomobject]@{file=$publicationRelative; kind='private_runtime_or_unreviewed_archive'}
    }
    if ($publicationFile.Extension -eq '.exe') {
        $publicationContents = Get-PublicationExecutableText ([IO.File]::ReadAllBytes($publicationFile.FullName))
    } elseif ($publicationFile.Extension -eq '.png') {
        $publicationBytes = [IO.File]::ReadAllBytes($publicationFile.FullName)
        $publicationContents = [Text.Encoding]::ASCII.GetString($publicationBytes) + "`n" + [Text.Encoding]::Unicode.GetString($publicationBytes)
    } else {
        $publicationContents = [IO.File]::ReadAllText($publicationFile.FullName)
    }
    foreach ($publicationPattern in $publicationPatterns.Keys) {
        if ([regex]::IsMatch($publicationContents, $publicationPatterns[$publicationPattern])) {
            # Do not print the matching credential or other private value.
            $publicationFindings += [pscustomobject]@{file=$publicationRelative; kind=$publicationPattern}
        }
    }
}
[pscustomobject]@{passed=($publicationFindings.Count -eq 0);filesChecked=$publicationFiles.Count;findings=$publicationFindings} | ConvertTo-Json -Depth 4
if ($publicationFindings.Count -gt 0) { exit 1 }
