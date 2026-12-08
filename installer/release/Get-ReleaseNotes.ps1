<#
.SYNOPSIS
    Reads the release notes from an annotated tag's message, checks them, and writes them to a file.

.DESCRIPTION
    The release workflow runs this once per tag; the GitHub Release body, the Store listing's release notes and the winget
    pull request all take the file it writes.

    - The tag must be annotated (git's object type "tag"). A lightweight tag has no message and fails.
    - A signature block at the end of the message (a line equal to -----BEGIN <PGP|SSH|X509|...> SIGNATURE----- and everything
      after it) is removed first, so it never reaches the notes.
    - Line endings become LF, then the text is trimmed. What is left must not be empty and must be at most 1500 characters.
      The count is the .NET string Length (UTF-16 units), so an emoji counts as 2.
    - The file is written as UTF-8 without a BOM. On any failure no file is written.
    - Output on success: exactly one line, "notes: <n> characters", exit 0.
      On failure: exactly one line starting "notes: " that names the reason, on stdout, exit 1. The reasons are
      "tag not found", "not an annotated tag", "empty", "longer than 1500 characters (<n>)" and "could not read the tag".
    - -MessageFile skips git and reads the message from a file instead. Tests use it; the workflow does not.

.PARAMETER Tag
    The tag name, vX.Y.Z.

.PARAMETER RepoPath
    The repository to read the tag from. Default: the current directory.

.PARAMETER MessageFile
    A UTF-8 file holding the message (replaces -Tag and -RepoPath).

.PARAMETER Out
    Where to write the notes.
#>
[CmdletBinding(DefaultParameterSetName = 'Tag')]
param(
    [Parameter(Mandatory, ParameterSetName = 'Tag')][string]$Tag,
    [Parameter(ParameterSetName = 'Tag')][string]$RepoPath = '.',
    [Parameter(Mandatory, ParameterSetName = 'File')][string]$MessageFile,
    [Parameter(Mandatory)][string]$Out
)

$ErrorActionPreference = 'Stop'

$MaxCharacters = 1500

function Stop-Notes([string]$reason) {
    Write-Output "notes: $reason"
    exit 1
}

if ($PSCmdlet.ParameterSetName -eq 'File') {
    if (-not (Test-Path -LiteralPath $MessageFile -PathType Leaf)) { Stop-Notes 'could not read the tag' }
    $message = [IO.File]::ReadAllText($MessageFile, [Text.UTF8Encoding]::new($false))
}
else {
    # Decode git's UTF-8 output as UTF-8 whatever the console code page is.
    [Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
    $ref = "refs/tags/$Tag"

    & git -C $RepoPath show-ref --verify --quiet -- $ref 2>$null
    if ($LASTEXITCODE -ne 0) { Stop-Notes 'tag not found' }

    $type = (& git -C $RepoPath for-each-ref $ref '--format=%(objecttype)' 2>$null | Select-Object -First 1)
    if ($LASTEXITCODE -ne 0) { Stop-Notes 'could not read the tag' }
    if ($type -ne 'tag') { Stop-Notes 'not an annotated tag' }

    $lines = @(& git -C $RepoPath for-each-ref $ref '--format=%(contents)' 2>$null)
    if ($LASTEXITCODE -ne 0) { Stop-Notes 'could not read the tag' }
    $message = $lines -join "`n"
}

# Line endings first, so the signature marker is found whatever the source used.
$text = $message -replace "`r`n", "`n" -replace "`r", "`n"

# Drop a signature block: from its first marker line to the end.
$kept = [Collections.Generic.List[string]]::new()
foreach ($line in $text.Split("`n")) {
    if ($line -cmatch '\A-----BEGIN [A-Z0-9 ]*SIGNATURE-----\z') { break }
    $kept.Add($line)
}
$text = ($kept -join "`n").Trim()

if ($text.Length -eq 0) { Stop-Notes 'empty' }
if ($text.Length -gt $MaxCharacters) { Stop-Notes "longer than $MaxCharacters characters ($($text.Length))" }

[IO.File]::WriteAllText([IO.Path]::GetFullPath($Out, (Get-Location).ProviderPath), $text, [Text.UTF8Encoding]::new($false))
Write-Output "notes: $($text.Length) characters"
