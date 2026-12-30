set windows-shell := ["pwsh", "-NoLogo", "-NoProfile", "-Command"]

# Show all commands
default:
    @just --list

# Build the whole solution
build:
    dotnet build Hyperglide.slnx --nologo -v q

# Run all tests
test:
    dotnet test Hyperglide.slnx --nologo

# Start the app from source
run:
    dotnet run --project src/Hyperglide.App

# Make the release package
release:
    ./packaging/build.ps1
