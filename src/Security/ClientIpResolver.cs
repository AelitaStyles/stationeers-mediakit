// Copyright (c) 2026 Aelita Styles
// SPDX-License-Identifier: MIT

using System;
using System.Net;
using Assets.Scripts;
using Assets.Scripts.Networking;
using Brutal.RakNetApi;

namespace Stationeers.MediaKit;

/// <summary>
/// Resolves the remote IP address of a connected multiplayer <see cref="Client"/> via RakNet
/// GUID lookup, falling back to <see cref="Client.address"/> when populated.
/// </summary>
public static class ClientIpResolver {
	/// <summary>
	/// Attempts to resolve the remote IP address of <paramref name="client"/>.
	/// Steam P2P peers do not expose a raw IP and return <c>false</c>.
	/// </summary>
	public static bool TryGetClientIp(Client client, out IPAddress ip, Action<string> logDebug = null) {
		ip = null;
		if (client == null || client.IsHost) {
			return false;
		}

		if (TryGetRakNetIp(client, out ip, logDebug)) {
			return true;
		}

		return TryParseUsableIp(client.address, out ip);
	}

	/// <summary>Parses a raw endpoint or IP string into a usable non-wildcard <see cref="IPAddress"/>.</summary>
	public static bool TryParseUsableIp(string raw, out IPAddress ip) {
		ip = null;
		if (string.IsNullOrWhiteSpace(raw)) {
			return false;
		}

		string cleaned = IpAddressHelper.StripOptionalPort(raw);
		if (!IpAddressHelper.TryParseStrictIp(cleaned, out IPAddress parsed)
			|| IPAddress.Any.Equals(parsed)
			|| IPAddress.IPv6Any.Equals(parsed)
			|| IPAddress.None.Equals(parsed)) {
			return false;
		}

		ip = parsed;
		return true;
	}

	private static bool TryGetRakNetIp(Client client, out IPAddress ip, Action<string> logDebug) {
		ip = null;
		if (client.connectionMethod != ConnectionMethod.RocketNet
			|| NetworkManager.Instance == null
			|| NetworkManager.Instance.rakNet.IsNull()) {
			return false;
		}

		try {
			RakNetGUID guid = new() { G = (ulong)client.connectionId };
			SystemAddress addr = NetworkManager.Instance.rakNet.GetSystemAddressFromGuid(guid);
			if (addr.SystemIndex == ushort.MaxValue) {
				return false;
			}
			return TryParseUsableIp(addr.ToString(includePort: false), out ip);
		} catch (Exception ex) {
			logDebug?.Invoke($"Could not resolve RakNet IP for client {client.ClientId}: {ex.Message}");
			return false;
		}
	}
}
