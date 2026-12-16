# Shared helpers for mutation lanes that are split into parts (#592). Dot-source this file; it runs nothing itself.
# A part owns the Stryker "mutate" patterns of one slice of the production project. The patterns are relative to the
# production project directory, use '/' and may exclude with a leading '!'. Stryker gets them unchanged, so only a subset
# is allowed that this matcher and Stryker read alike: plain case-sensitive paths with '*', '?' and whole '**' segments.

function ConvertTo-MutationGlobRegex([string] $Pattern) {
    $glob = $Pattern
    $builder = [Text.StringBuilder]::new('^')
    for ($index = 0; $index -lt $glob.Length; $index++) {
        $char = $glob[$index]
        if ($char -eq '*' -and $index + 1 -lt $glob.Length -and $glob[$index + 1] -eq '*') {
            $index++
            $afterSlash = $index + 1 -lt $glob.Length -and $glob[$index + 1] -eq '/'
            if ($afterSlash) { [void] $builder.Append('(?:.*/)?'); $index++ } else { [void] $builder.Append('.*') }
        }
        elseif ($char -eq '*') { [void] $builder.Append('[^/]*') }
        elseif ($char -eq '?') { [void] $builder.Append('[^/]') }
        else { [void] $builder.Append([regex]::Escape([string] $char)) }
    }
    [void] $builder.Append('\z')
    return [regex]::new($builder.ToString(), [Text.RegularExpressions.RegexOptions] 'CultureInvariant, Singleline')
}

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
            $segments = $glob.Split('/')
            if ($glob -cnotmatch '\A[A-Za-z0-9_.*?/-]+\z' -or
                @($segments | Where-Object { $_ -in @('', '.', '..') -or ($_.Contains('**') -and $_ -ne '**') }).Count -gt 0) {
                throw "Mutation part '$name' of lane '$($Lane.name)' has an unsupported mutate pattern '$pattern'; use a project-relative path with '/', '*', '?' and whole '**' segments."
            }
            if ($exclude) { $sawExclusion = $true }
            elseif ($sawExclusion) {
                throw "Mutation part '$name' of lane '$($Lane.name)': exclusions must come after all inclusions, but '$pattern' follows an exclusion."
            }
            [pscustomobject] @{ Exclude = $exclude; Regex = ConvertTo-MutationGlobRegex $glob }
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
            if ($pattern.Regex.IsMatch($path)) { $owned = -not $pattern.Exclude }
        }
        if ($owned) { $part.Name }
    }
}
