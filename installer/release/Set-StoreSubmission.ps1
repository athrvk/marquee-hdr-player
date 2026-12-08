<#
.SYNOPSIS
    Edits a Microsoft Store submission's JSON for a release, checks its shape, and reads whether a submission is in flight.

.DESCRIPTION
    The release workflow gets the product's submission with "msstore submission get <product id>", runs this script, and sends
    the result back with "msstore submission update". The script never talks to the network. Keys are matched without regard
    to case (the Store CLI prints PascalCase); the output keeps the input's casing and every field it does not touch.

    -Mode Edit   Sets ReleaseNotes on every Listings.<language>.BaseListing (the notes file is read as UTF-8 and set verbatim)
                 and TargetPublishMode to "Immediate". The result is written to -Out as indented UTF-8 without a BOM, depth 100.
                 Prints "store: release notes set on <n> listings; publish mode Immediate". The same shape check as Check runs first.
    -Mode Check  Verifies the fields Edit writes exist: at least one listing, each with a BaseListing, and a TargetPublishMode
                 key. Prints the submission's key paths (never values), one per line, then "store: fields ok".
    -Mode State  Prints exactly one line, by the first rule that applies:
                   1. "state: submit"              the status is an uncommitted draft (PendingCommit or Draft): it is
                                                   always replaced, since "msstore publish" recreates the draft
                   2. "state: submit"              the packages (ApplicationPackages[*].Version) contain <Version>.0 and
                                                   the status is Canceled or any "...Failed"
                   3. "state: already-submitted"   the packages contain <Version>.0 (any other status)
                   4. "state: blocked <version>"   another submission is in flight; <version> is the highest package version
                   5. "state: submit"              otherwise
                 A package without a Version (missing or null) is skipped: that is a package Partner Center has not
                 processed yet, such as the one "msstore publish --noCommit" adds to a draft.
                 -Status is the text "msstore submission status <product id>" printed (or its "Submission Status = <X>"
                 line). "None" is not treated as a failure: the CLI passes Partner Center's status through, and with no
                 submission at all it prints no status line.

    In flight. The status text is split into words (anything that is not a letter or digit separates them) and a word is
    compared whole, ignoring case, with the list $InFlightStatuses below: the Partner Center submission statuses
    CommitStarted, PreProcessing, Certification, Release, plus PendingPublication and Publishing (between Release and
    Published; blocking on them is the safe side of a double submit). NOT in flight: PendingCommit and Draft (an
    uncommitted draft is ours to overwrite), Published, and every "...Failed" status (CommitFailed, PreProcessingFailed,
    CertificationFailed, ReleaseFailed, PublishFailed), because whole words are compared. The owner's preflight run
    confirms the real strings against the product before any release.

    Every failure prints one line starting "store: " that names the missing path or the problem, on stdout, and exits 1.

.PARAMETER Mode
    Edit, Check or State.

.PARAMETER Submission
    The submission JSON file.

.PARAMETER Notes
    Edit: the release notes file (UTF-8).

.PARAMETER Out
    Edit: where to write the edited JSON.

.PARAMETER Status
    State: the status text file.

.PARAMETER Version
    State: the version being released, X.Y.Z.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('Edit', 'Check', 'State')][string]$Mode,
    [Parameter(Mandatory)][string]$Submission,
    [string]$Notes,
    [string]$Out,
    [string]$Status,
    [string]$Version
)

$ErrorActionPreference = 'Stop'

# Statuses that mean a submission is being processed (compared as whole words, case-insensitive).
$InFlightStatuses = @('CommitStarted', 'PreProcessing', 'Certification', 'Release', 'PendingPublication', 'Publishing')
# Statuses of a draft that was never committed (whole words, case-insensitive).
$UncommittedStatuses = @('PendingCommit', 'Draft')
# Statuses that end a submission without it going live, besides every word ending in "Failed".
$EndedStatuses = @('Canceled', 'Cancelled')

function Stop-Store([string]$reason) {
    Write-Output "store: $reason"
    exit 1
}

function ConvertTo-FullPath([string]$path) {
    [IO.Path]::GetFullPath($path, (Get-Location).ProviderPath)
}

function Read-Utf8([string]$path, [string]$what) {
    $full = ConvertTo-FullPath $path
    if (-not (Test-Path -LiteralPath $full -PathType Leaf)) { Stop-Store "cannot read $what" }
    [IO.File]::ReadAllText($full, [Text.UTF8Encoding]::new($false))
}

# The actual key of $obj that equals $name ignoring case, or $null.
function Find-Key($obj, [string]$name) {
    if ($obj -isnot [Text.Json.Nodes.JsonObject]) { return $null }
    foreach ($pair in $obj) {
        if ([string]::Equals($pair.Key, $name, [StringComparison]::OrdinalIgnoreCase)) { return $pair.Key }
    }
    return $null
}

function Read-Json([string]$path, [string]$what) {
    $text = Read-Utf8 $path $what
    $docOptions = [Text.Json.JsonDocumentOptions]::new()
    $docOptions.MaxDepth = 100
    try {
        $node = [Text.Json.Nodes.JsonNode]::Parse($text, $null, $docOptions)
    }
    catch {
        Stop-Store "$what is not valid JSON"
    }
    if ($node -isnot [Text.Json.Nodes.JsonObject]) { Stop-Store "$what is not a JSON object" }
    return , $node   # the comma stops PowerShell from enumerating the object into its pairs
}

# Fails naming the first missing path; returns the listings object's [key, BaseListing] pairs.
function Assert-EditFields($root) {
    $listingsKey = Find-Key $root 'Listings'
    if ($null -eq $listingsKey) { Stop-Store 'missing Listings' }
    $listings = $root[$listingsKey]
    if ($listings -isnot [Text.Json.Nodes.JsonObject]) { Stop-Store "Listings is not an object" }
    $found = [Collections.Generic.List[object]]::new()
    foreach ($pair in $listings) {
        $baseKey = Find-Key $pair.Value 'BaseListing'
        if ($null -eq $baseKey -or $pair.Value[$baseKey] -isnot [Text.Json.Nodes.JsonObject]) {
            Stop-Store "missing $listingsKey.$($pair.Key).BaseListing"
        }
        $found.Add($pair.Value[$baseKey])
    }
    if ($found.Count -eq 0) { Stop-Store "missing $listingsKey.<language> (no listings)" }
    if ($null -eq (Find-Key $root 'TargetPublishMode')) { Stop-Store 'missing TargetPublishMode' }
    return , $found
}

function Get-KeyPaths($node, [string]$prefix, [Collections.Generic.SortedSet[string]]$into) {
    if ($node -is [Text.Json.Nodes.JsonObject]) {
        foreach ($pair in $node) {
            $path = if ($prefix) { "$prefix.$($pair.Key)" } else { $pair.Key }
            [void]$into.Add($path)
            Get-KeyPaths $pair.Value $path $into
        }
    }
    elseif ($node -is [Text.Json.Nodes.JsonArray]) {
        foreach ($item in $node) { Get-KeyPaths $item "$prefix[]" $into }
    }
}

switch ($Mode) {
    'Check' {
        $root = Read-Json $Submission 'submission'
        [void](Assert-EditFields $root)
        $paths = [Collections.Generic.SortedSet[string]]::new([StringComparer]::Ordinal)
        Get-KeyPaths $root '' $paths
        foreach ($p in $paths) { Write-Output $p }
        Write-Output 'store: fields ok'
    }

    'Edit' {
        if (-not $Notes) { Stop-Store 'Edit needs -Notes' }
        if (-not $Out) { Stop-Store 'Edit needs -Out' }
        $notesText = Read-Utf8 $Notes 'notes file'
        $root = Read-Json $Submission 'submission'
        $bases = Assert-EditFields $root

        foreach ($base in $bases) {
            $key = Find-Key $base 'ReleaseNotes'
            if ($null -eq $key) { $key = 'ReleaseNotes' }
            $base[$key] = [Text.Json.Nodes.JsonValue]::Create([string]$notesText)
        }
        $modeKey = Find-Key $root 'TargetPublishMode'
        $root[$modeKey] = [Text.Json.Nodes.JsonValue]::Create([string]'Immediate')

        $options = [Text.Json.JsonSerializerOptions]::new()
        $options.WriteIndented = $true
        $options.MaxDepth = 100
        $options.Encoder = [Text.Encodings.Web.JavaScriptEncoder]::UnsafeRelaxedJsonEscaping
        $json = $root.ToJsonString($options)
        [IO.File]::WriteAllText((ConvertTo-FullPath $Out), $json, [Text.UTF8Encoding]::new($false))
        Write-Output "store: release notes set on $($bases.Count) listings; publish mode Immediate"
    }

    'State' {
        if (-not $Status) { Stop-Store 'State needs -Status' }
        if ($Version -notmatch '\A\d+\.\d+\.\d+\z') { Stop-Store 'State needs -Version X.Y.Z' }
        $root = Read-Json $Submission 'submission'
        $statusText = Read-Utf8 $Status 'status file'

        $packagesKey = Find-Key $root 'ApplicationPackages'
        if ($null -eq $packagesKey) { Stop-Store 'missing ApplicationPackages' }
        $packages = $root[$packagesKey]
        if ($packages -isnot [Text.Json.Nodes.JsonArray]) { Stop-Store 'ApplicationPackages is not an array' }

        # A package with no Version (missing or null) has not been processed yet: it is skipped.
        $versions = [Collections.Generic.List[string]]::new()
        foreach ($package in $packages) {
            $versionKey = Find-Key $package 'Version'
            if ($null -eq $versionKey) { continue }
            $value = $package[$versionKey]
            if ($value -isnot [Text.Json.Nodes.JsonValue]) { continue }
            $text = [string]$value.ToString()
            if ([string]::IsNullOrWhiteSpace($text)) { continue }
            $versions.Add($text)
        }

        $words = @($statusText -split '[^A-Za-z0-9]+' | Where-Object { $_ })   # -contains and -like below ignore case

        if (@($words | Where-Object { $UncommittedStatuses -contains $_ }).Count -gt 0) {
            Write-Output 'state: submit'
            exit 0
        }

        if ($versions -contains "$Version.0") {
            $ended = @($words | Where-Object { $EndedStatuses -contains $_ -or $_ -like '*Failed' }).Count -gt 0
            if ($ended) { Write-Output 'state: submit' } else { Write-Output 'state: already-submitted' }
            exit 0
        }

        $inFlight = $false
        foreach ($word in $words) {
            if ($InFlightStatuses -contains $word) { $inFlight = $true; break }
        }
        # Rule 5: a status in none of the lists reads as "submit", on purpose (fail-open). That is safe: `msstore publish`
        # only ever deletes a pending uncommitted submission before it makes its own; Partner Center refuses to replace a
        # committed one (in flight or not), so the store job then fails red and nothing is lost; and the preflight prints
        # the real status strings, so a missing word is seen and added to a list. Do not make this fail-closed without
        # those facts changing: an unknown word would then block every release until the script is edited.
        if (-not $inFlight) {
            Write-Output 'state: submit'
            exit 0
        }

        # Highest version of what is in flight; versions that do not parse sort below the ones that do.
        $highest = $null
        $highestParsed = $null
        foreach ($v in $versions) {
            $parsed = $null
            if (-not [version]::TryParse($v, [ref]$parsed)) { continue }
            if ($null -eq $highestParsed -or $parsed -gt $highestParsed) { $highest = $v; $highestParsed = $parsed }
        }
        if ($null -eq $highest -and $versions.Count -gt 0) { $highest = $versions[0] }
        if ($null -eq $highest) { $highest = 'unknown' }
        Write-Output "state: blocked $highest"
    }
}
