# Shared helpers for mutation lanes that are split into parts (#592). Dot-source this file; it runs nothing itself.
# A part owns the Stryker "mutate" patterns of one slice of the production project. Stryker gets them unchanged and leaves
# the mutants of unselected files out of its report, so a pattern that Stryker reads differently would hide untested files.
# Only three forms are therefore allowed, each optionally excluded with one leading '!': every file '**/*.cs', one folder
# 'Folder/Sub/**' and one file 'Folder/File.cs'. Paths are relative to the production project and case-sensitive.

# Returns the validated parts of a registry lane: objects with Name and Patterns. A lane without parts gives an empty list.
function Get-MutationLaneParts([object] $Lane) {
    $partsProperty = $Lane.PSObject.Properties['parts']
    if ($null -eq $partsProperty) { return @() }
    $names = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $parts = foreach ($part in @($partsProperty.Value)) {
        $nameProperty = $part.PSObject.Properties['name']
        if ($null -eq $nameProperty -or [string]::IsNullOrWhiteSpace([string] $nameProperty.Value)) {
            throw "A mutation part of lane '$($Lane.name)' has no name."
        }
        $name = ([string] $nameProperty.Value).Trim()
        if (-not $names.Add($name)) { throw "Duplicate mutation part '$name' in lane '$($Lane.name)'." }
        $mutateProperty = $part.PSObject.Properties['mutate']
        $patterns = @(if ($null -ne $mutateProperty) { $mutateProperty.Value | ForEach-Object { [string] $_ } })
        if ($patterns.Count -eq 0 -or @($patterns | Where-Object { [string]::IsNullOrWhiteSpace($_) }).Count -gt 0) {
            throw "Mutation part '$name' of lane '$($Lane.name)' has no mutate patterns or a blank one."
        }
        $sawExclusion = $false
        $compiled = foreach ($pattern in $patterns) {
            $exclude = $pattern.StartsWith('!')
            $glob = if ($exclude) { $pattern.Substring(1) } else { $pattern }
            $literal = $glob -creplace '/\*\*\z', ''
            if ($glob -cne '**/*.cs' -and ($literal -cnotmatch '\A[A-Za-z0-9_-][A-Za-z0-9_.-]*(/[A-Za-z0-9_-][A-Za-z0-9_.-]*)*\z' -or
                ($literal -ceq $glob -and -not $glob.EndsWith('.cs', [StringComparison]::Ordinal)))) {
                throw "Mutation part '$name' of lane '$($Lane.name)' has an unsupported mutate pattern '$pattern'; use '**/*.cs', 'Folder/**' or 'Folder/File.cs'."
            }
            if ($exclude) { $sawExclusion = $true }
            elseif ($sawExclusion) {
                throw "Mutation part '$name' of lane '$($Lane.name)': exclusions must come after all inclusions, but '$pattern' follows an exclusion."
            }
            [pscustomobject] @{ Exclude = $exclude; Glob = $glob }
        }
        [pscustomobject] @{ Name = $name; Patterns = $patterns; Compiled = @($compiled) }
    }
    return @($parts)
}

# Names of the parts that own a path, given relative to the production project directory.
function Get-MutationPartsOfPath([object[]] $Parts, [string] $RelativePath) {
    $path = $RelativePath.Replace('\', '/')
    foreach ($part in $Parts) {
        $owned = $false
        foreach ($pattern in $part.Compiled) {
            $selected = if ($pattern.Glob -ceq '**/*.cs') { $path.EndsWith('.cs', [StringComparison]::Ordinal) }
                elseif ($pattern.Glob.EndsWith('/**')) { $path.StartsWith($pattern.Glob.Substring(0, $pattern.Glob.Length - 2), [StringComparison]::Ordinal) }
                else { $path -ceq $pattern.Glob }
            if ($selected) { $owned = -not $pattern.Exclude }
        }
        if ($owned) { $part.Name }
    }
}
