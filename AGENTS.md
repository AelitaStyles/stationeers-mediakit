# Stationeers Media Kit Agent Notes

Source-only sibling library (`namespace Stationeers.MediaKit;`) layered one-way on top of `stationeers-modkit`.

## Invariants
- Target compatibility: `net48` (mods) and `net10.0` (pure unit tests). No nullable reference annotations (`?` on reference types) or .NET 5+ APIs.
- `ClientAccessList.Load` MUST load both `<UploadAccessList><Entry .../></UploadAccessList>` (Signage format) and `<ClientAccessList><SteamIds/><IpRanges/></ClientAccessList>` (legacy Cozy Living format) without data loss.
- `ServerPolicyConfig.LoadAccessListPair` MUST omit the suffix segment when `suffix` is null or empty (`{guid}-whitelist.xml` / `{guid}-blacklist.xml`) so Signage preserves existing config filenames.
- `StreamPolicyMessageBase` enforces `MaxDomainsLength` on both serialise and deserialise paths.
- Run `dotnet test tests/StationeersMediaKit.Tests.csproj -c Release` after any edit (0 warnings, 0 errors).
