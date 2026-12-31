// Copyright (c) 2026 Aelita Styles
// SPDX-License-Identifier: MIT

using System;
using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace Stationeers.MediaKit;

/// <summary>
/// Shared IPv4/IPv6 normalisation, bracket/port stripping, strict IP parsing, and canonical CIDR
/// parsing and prefix matching utilities.
/// </summary>
public static class IpAddressHelper {
	/// <summary>Unwraps IPv4-mapped IPv6 addresses (<c>::ffff:a.b.c.d</c>) to IPv4.</summary>
	public static IPAddress NormaliseIp(IPAddress ip) {
		if (ip == null) {
			return null;
		}
		return ip.AddressFamily == AddressFamily.InterNetworkV6 && ip.IsIPv4MappedToIPv6
			? ip.MapToIPv4()
			: ip;
	}

	/// <summary>Strips surrounding IPv6 square brackets (<c>[...]</c>) if present.</summary>
	public static string StripBrackets(string host) {
		if (string.IsNullOrWhiteSpace(host)) {
			return string.Empty;
		}
		string cleaned = host.Trim();
		if (cleaned.Length >= 2 && cleaned[0] == '[' && cleaned[cleaned.Length - 1] == ']') {
			return cleaned.Substring(1, cleaned.Length - 2);
		}
		return cleaned;
	}

	/// <summary>Strips an optional trailing <c>:port</c> from an IPv4 or bracketed IPv6 endpoint string.</summary>
	public static string StripOptionalPort(string endpoint) {
		if (string.IsNullOrWhiteSpace(endpoint)) {
			return string.Empty;
		}
		string raw = endpoint.Trim();
		if (raw.StartsWith("[", StringComparison.Ordinal)) {
			int closeBracket = raw.IndexOf(']');
			return closeBracket > 1 ? raw.Substring(1, closeBracket - 1) : raw;
		}

		int colon = raw.LastIndexOf(':');
		if (colon > 0 && raw.IndexOf(':') == colon) {
			return raw.Substring(0, colon);
		}
		return raw;
	}

	/// <summary>
	/// Parses an IPv4 or IPv6 address strictly (rejecting bare integer shorthands such as Steam IDs)
	/// and unwraps IPv4-mapped IPv6 addresses.
	/// </summary>
	public static bool TryParseStrictIp(string input, out IPAddress address) {
		address = null;
		if (!TryParseRawStrictIp(input, out IPAddress parsed)) {
			return false;
		}
		address = NormaliseIp(parsed);
		return address != null;
	}

	/// <summary>
	/// Parses an IPv4 or IPv6 CIDR range (including IPv4-mapped IPv6 ranges with prefix &gt;= 96)
	/// and masks host bits into canonical form.
	/// </summary>
	public static bool TryParseCidr(
		string input,
		out IPAddress network,
		out int prefixLength,
		out string canonical
	) {
		network = null;
		prefixLength = 0;
		canonical = null;

		if (!TrySplitCidr(input, out string ipPart, out string prefixPart)
			|| !TryParseRawStrictIp(ipPart, out IPAddress rawIp)
			|| !int.TryParse(prefixPart, NumberStyles.None, CultureInfo.InvariantCulture, out int prefix)) {
			return false;
		}

		int maxBits = rawIp.AddressFamily == AddressFamily.InterNetwork ? 32 : 128;
		if (prefix < 0 || prefix > maxBits) {
			return false;
		}

		IPAddress effectiveIp = rawIp;
		int effectivePrefix = prefix;
		if (rawIp.AddressFamily == AddressFamily.InterNetworkV6 && rawIp.IsIPv4MappedToIPv6) {
			if (prefix < 96) {
				return false;
			}
			effectiveIp = rawIp.MapToIPv4();
			effectivePrefix = prefix - 96;
		}

		byte[] bytes = effectiveIp.GetAddressBytes();
		MaskHostBits(bytes, effectivePrefix);
		network = new IPAddress(bytes);
		prefixLength = effectivePrefix;
		canonical = $"{network}/{effectivePrefix}";
		return true;
	}

	/// <summary>Returns <c>true</c> when the leading <paramref name="prefixLength"/> bits of both addresses match.</summary>
	public static bool MatchesPrefixBytes(byte[] networkBytes, byte[] candidateBytes, int prefixLength) {
		if (networkBytes == null || candidateBytes == null
			|| networkBytes.Length != candidateBytes.Length
			|| prefixLength < 0 || prefixLength > networkBytes.Length * 8) {
			return false;
		}

		int fullBytes = prefixLength / 8;
		int remainingBits = prefixLength % 8;
		for (int i = 0; i < fullBytes; i++) {
			if (networkBytes[i] != candidateBytes[i]) {
				return false;
			}
		}

		if (remainingBits == 0) {
			return true;
		}
		int mask = 0xFF << (8 - remainingBits);
		return (networkBytes[fullBytes] & mask) == (candidateBytes[fullBytes] & mask);
	}

	private static bool TryParseRawStrictIp(string input, out IPAddress address) {
		address = null;
		if (string.IsNullOrWhiteSpace(input)) {
			return false;
		}
		string cleaned = StripBrackets(input);
		if (cleaned.IndexOf('.') < 0 && cleaned.IndexOf(':') < 0) {
			return false;
		}
		if (!IPAddress.TryParse(cleaned, out IPAddress parsed)) {
			return false;
		}
		if (parsed.AddressFamily != AddressFamily.InterNetwork
			&& parsed.AddressFamily != AddressFamily.InterNetworkV6) {
			return false;
		}
		address = parsed;
		return true;
	}

	private static bool TrySplitCidr(string input, out string ipPart, out string prefixPart) {
		ipPart = null;
		prefixPart = null;
		if (string.IsNullOrWhiteSpace(input)) {
			return false;
		}
		string trimmed = input.Trim();
		int slash = trimmed.IndexOf('/');
		if (slash <= 0 || slash >= trimmed.Length - 1 || trimmed.IndexOf('/', slash + 1) >= 0) {
			return false;
		}
		ipPart = trimmed.Substring(0, slash).Trim();
		prefixPart = trimmed.Substring(slash + 1).Trim();
		return true;
	}

	private static void MaskHostBits(byte[] bytes, int prefixLength) {
		int fullBytes = prefixLength / 8;
		int remainingBits = prefixLength % 8;
		if (fullBytes >= bytes.Length) {
			return;
		}
		if (remainingBits > 0) {
			byte mask = (byte)(0xFF << (8 - remainingBits));
			bytes[fullBytes] &= mask;
			fullBytes++;
		}
		for (int i = fullBytes; i < bytes.Length; i++) {
			bytes[i] = 0;
		}
	}
}
