# Clicky — task runner (https://just.systems)
# Install just: winget install Casey.Just

set windows-shell := ["powershell.exe", "-NoLogo", "-Command"]

# list available recipes
default:
    @just --list

# restore NuGet dependencies
restore:
    dotnet restore Clicky.sln

# build app + tests (Debug)
build:
    dotnet build Clicky.sln -c Debug --no-restore

# build in Release mode
release:
    dotnet build src/Clicky.csproj -c Release

# run the unit test suite
test:
    dotnet test tests/Clicky.Tests.csproj -v q

# build + test (pre-commit gate)
verify: build test

# run the Clicky WPF app
run:
    dotnet run --project src/Clicky.csproj

# remove all build artifacts
clean:
    dotnet clean Clicky.sln -v q ; Remove-Item -Recurse -Force src/bin, src/obj, tests/bin, tests/obj -ErrorAction SilentlyContinue

# publish self-contained single-file exe to dist/
publish:
    dotnet publish src/Clicky.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o dist
