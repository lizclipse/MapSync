#! /usr/bin/env nu

# Build the project
export def "main build" [
    --dotnet-args: list<string> = [] # Arguments to pass to the dotnet run call
]: nothing -> nothing {
    ^dotnet build ./MapSync/MapSync.csproj ...$dotnet_args
}

# Build and package the project for a release
export def "main package" [
    --dotnet-args: list<string> = [] # Arguments to pass to the dotnet run call
    --run-args: list<string> = [] # Arguments to pass to the executable that will be run
]: nothing -> nothing {
    ^dotnet run --project ./CakeBuild/CakeBuild.csproj ...$dotnet_args -- ...$run_args
}

# Runs Vintage Story with the current build
export def "main run" [
    --build-first (-b) # Build the project before running
]: nothing -> nothing {
    if $build_first { main build }

    ^(
        [
            $env.VINTAGE_STORY
            (if $nu.os-info.family == unix { "Vintagestory" } else { "Vintagestory.exe" })
        ] | path join
    ) --tracelog --addModPath ("./MapSync/bin/Debug/Mods" | path expand) --addOrigin ("./MapSync/assets" | path expand)
}

# Formats the codebase
export def "main fmt" [
    --check (-c) # Skip writing (i.e. dry-run)
] {
    if $check {
        dprint check
    } else {
        dprint fmt
    }
}

# Returns the path to the current build artefact
export def "main artefact" []: nothing -> path {
    ls Releases/ | where name like `mapsync_.*?\.zip` | get 0.name | path expand
}

# Returns the game's data path
export def "main data-path" []: nothing -> string {
    [
        [$env.HOME Library "Application Support" "VintagestoryData"]
        [$env.HOME .var app at.vintagestory.VintageStory config VintagestoryData]
        [$env.XDG_CONFIG_HOME VintagestoryData]
    ] | each { path join | path expand } | where { path exists } | get 0
}

# The main toolkit for managing the project lifecycle
export def main []: nothing -> string {
    ./toolkit.nu --help
}
