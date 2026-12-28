# Shared path identity for worktree lifecycle and creation guards.
function Get-NormalizedFilesystemPath {
    [CmdletBinding()]
    param([Parameter(Mandatory)][string]$Path)

    $fullPath = [IO.Path]::GetFullPath($Path)
    $parent = [IO.Path]::GetDirectoryName([IO.Path]::TrimEndingDirectorySeparator($fullPath))
    if (-not $parent) { return $fullPath }

    # Resolve each ancestor: Resolve-Path leaves directory symlinks such as macOS
    # /var -> /private/var intact. Targets not created yet still need canonical parents.
    $canonicalParent = Get-NormalizedFilesystemPath -Path $parent
    $candidate = Join-Path $canonicalParent ([IO.Path]::GetFileName([IO.Path]::TrimEndingDirectorySeparator($fullPath)))
    $entry = [IO.DirectoryInfo]::new($candidate)
    if ($entry.LinkTarget) {
        $resolved = $entry.ResolveLinkTarget($true)
        if (-not $resolved -or -not $resolved.Exists) { throw "Cannot resolve filesystem path: $Path" }
        return Get-NormalizedFilesystemPath -Path $resolved.FullName
    }
    return $candidate
}

function Test-SameFilesystemPath {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$Left,
        [Parameter(Mandatory)][string]$Right
    )

    $leftPath = Get-NormalizedFilesystemPath -Path $Left
    $rightPath = Get-NormalizedFilesystemPath -Path $Right
    $comparison = if ($IsWindows) {
        [StringComparison]::OrdinalIgnoreCase
    } else {
        [StringComparison]::Ordinal
    }
    return [string]::Equals($leftPath, $rightPath, $comparison)
}
