// Copyright (c) 2026 Aelita Styles
// SPDX-License-Identifier: MIT

using Assets.Scripts.Networking;
using LaunchPadBooster.Networking;

namespace Stationeers.MediaKit;

/// <summary>
/// Shared base for server-to-client stream policy messages carrying <see cref="StreamPolicyMode"/>
/// and bounded comma-separated domain allowlist/denylist strings.
/// </summary>
public abstract class StreamPolicyMessageBase : INetworkMessage {
	/// <summary>Maximum character length permitted for either domain filter string.</summary>
	public const int MaxDomainsLength = 4096;

	/// <summary>Active server <see cref="StreamPolicyMode"/> byte.</summary>
	public byte Mode { get; set; }

	/// <summary>Comma-separated domain allowlist.</summary>
	public string AllowedDomains { get; set; } = string.Empty;

	/// <summary>Comma-separated domain denylist.</summary>
	public string BlockedDomains { get; set; } = string.Empty;

	/// <summary>Initialises an empty message for LaunchPadBooster deserialisation.</summary>
	protected StreamPolicyMessageBase() { }

	/// <summary>Initialises a server policy message.</summary>
	protected StreamPolicyMessageBase(StreamPolicyMode mode, string allowedDomains, string blockedDomains) {
		Mode = (byte)mode;
		AllowedDomains = ClampDomains(allowedDomains);
		BlockedDomains = ClampDomains(blockedDomains);
	}

	/// <summary>Writes policy mode and bounded domain filters.</summary>
	public void Serialize(RocketBinaryWriter writer) {
		writer.WriteByte(Mode);
		writer.WriteString(ClampDomains(AllowedDomains));
		writer.WriteString(ClampDomains(BlockedDomains));
	}

	/// <summary>Reads policy mode and bounded domain filters.</summary>
	public void Deserialize(RocketBinaryReader reader) {
		Mode = reader.ReadByte();
		AllowedDomains = ClampDomains(reader.ReadString());
		BlockedDomains = ClampDomains(reader.ReadString());
	}

	/// <summary>Applies the host's active policy on remote clients, failing closed on invalid bytes.</summary>
	public void Process(long clientId) {
		if (NetworkManager.IsServer) {
			return;
		}
		StreamPolicyMode sanitised = Mode <= (byte)StreamPolicyMode.Blacklist
			? (StreamPolicyMode)Mode
			: StreamPolicyMode.Disabled;
		ApplyServerPolicy(sanitised, AllowedDomains, BlockedDomains);
	}

	/// <summary>Stores the sanitised server policy in the subsystem's config store.</summary>
	protected abstract void ApplyServerPolicy(StreamPolicyMode mode, string allowedDomains, string blockedDomains);

	private static string ClampDomains(string value) {
		if (string.IsNullOrEmpty(value)) {
			return string.Empty;
		}
		return value.Length > MaxDomainsLength ? value.Substring(0, MaxDomainsLength) : value;
	}
}
