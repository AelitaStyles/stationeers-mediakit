# Stationeers Media Kit (`Stationeers.MediaKit`)

Shared source-only library for Stationeers mods handling remote media downloads, live streams, client access lists, native codec DLL extraction, content-addressed disk caches, and Passive Speaker acoustics.

## Features

- **Security and Access Control (`src/Security/`):**
  - `IpAddressHelper`: IPv4-mapped IPv6 normalisation, bracket/port stripping, strict IP parsing, and canonical CIDR subnet matching.
  - `PublicUrlValidator`: HTTP/HTTPS validation, SSRF private/loopback/link-local/DNS blocking, domain allow/denylists, and `.m3u`/`.pls` playlist extraction.
  - `ClientAccessList`: Thread-safe XML-backed ClientID/IP/CIDR allow/deny list with dual-schema loading (`<UploadAccessList>` and legacy `<ClientAccessList>`).
  - `ClientIpResolver`: Remote IP resolution via RakNet GUID lookup with `Client.address` fallback.
  - `ServerPolicyConfig` and `ServerPolicyDescriptor`: BepInEx config + server-synced policy store with paired whitelist/blacklist XML files.
  - `MediaAccessListCommand`: Reusable Stationeers console command for live mode, whitelist, blacklist, and reload administration.
- **Networking (`src/Networking/`):**
  - `StreamPolicyMessageBase`: Bounded `INetworkMessage` base replicating stream policy mode and domain filters.
- **HTTP (`src/Http/`):**
  - `SafeHttpDownloader`: SSRF-revalidating redirect loop over `UnityWebRequest` with byte-cap aborts and a testable pure redirect runner.
- **Storage (`src/Storage/`):**
  - `ContentAddressedDiskCache`: Thread-safe SHA-256 hex content-addressed disk cache with atomic writes and LRU eviction.
- **Native Codecs (`src/Native/`):**
  - `NativeDllLoader`: Atomic embedded Windows x64 DLL extraction (raw or gzip) and `LoadLibraryW` dependency loading.
  - `NativeCodecLoader`: Once-per-process thread-safe native codec bundle loader with optional sidecar licence extraction.
- **Audio (`src/Audio/`):**
  - `PcmRingBuffer`: Thread-safe circular float PCM buffer supporting independent voice cursors and sample-locked multi-speaker stereo blocks.
  - `SpeakerAcousticsHelper`: 3D `AudioSource` / `AudioLowPassFilter` creation, proximity checks, and acoustic evaluation for `PassiveSpeaker` voices.

## Usage

Import `StationeersModKit.props` followed by `StationeersMediaKit.props` in your mod `.csproj`:

```xml
<Import Project="../stationeers-modkit/StationeersModKit.props" />
<Import Project="../stationeers-mediakit/StationeersMediaKit.props" />
```
