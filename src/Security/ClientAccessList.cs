// Copyright (c) 2026 Aelita Styles
// SPDX-License-Identifier: MIT

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Xml;
using System.Xml.Serialization;
using Stationeers.ModKit;

namespace Stationeers.MediaKit;

/// <summary>
/// Discriminator for entries in a media whitelist or blacklist XML file.
/// </summary>
public enum AccessEntryType {
	/// <summary>Steam 64-bit / Stationeers client identifier.</summary>
	ClientId = 0,

	/// <summary>Exact IPv4 or IPv6 address.</summary>
	Ip = 1,

	/// <summary>IPv4 or IPv6 CIDR subnet range.</summary>
	Cidr = 2
}

/// <summary>
/// Single persisted entry in a whitelist or blacklist XML file.
/// </summary>
public sealed class AccessEntry {
	/// <summary>Type of identifier matched by this entry.</summary>
	[XmlAttribute]
	public AccessEntryType Type { get; set; }

	/// <summary>Canonical ClientID, IP address, or CIDR string.</summary>
	[XmlAttribute]
	public string Value { get; set; } = string.Empty;

	/// <summary>Optional display username recorded for offline removal and inspection.</summary>
	[XmlAttribute]
	public string Username { get; set; }

	/// <summary>Controls XML serialisation so blank usernames are omitted.</summary>
	public bool ShouldSerializeUsername() => !string.IsNullOrWhiteSpace(Username);
}

/// <summary>
/// Canonical XML root document persisted by <see cref="ClientAccessList"/>.
/// Uses root name <c>UploadAccessList</c> for full backwards compatibility with Signage XML files.
/// </summary>
[XmlRoot("UploadAccessList")]
public sealed class AccessListDocument {
	/// <summary>Persisted access entries.</summary>
	[XmlElement("Entry")]
	public List<AccessEntry> Entries { get; set; } = new();
}

/// <summary>
/// Legacy XML envelope (<c>&lt;ClientAccessList&gt;</c>) still accepted on <see cref="ClientAccessList.Load"/>
/// so existing Cozy Living whitelist and blacklist files migrate transparently without data loss.
/// </summary>
[XmlRoot("ClientAccessList")]
public sealed class LegacyClientAccessListXml {
	/// <summary>Legacy Steam 64-bit IDs.</summary>
	[XmlArray("SteamIds")]
	[XmlArrayItem("Id")]
	public List<ulong> SteamIds { get; set; } = new();

	/// <summary>Legacy IPv4/IPv6 addresses or CIDR blocks.</summary>
	[XmlArray("IpRanges")]
	[XmlArrayItem("Range")]
	public List<string> IpRanges { get; set; } = new();
}

/// <summary>
/// Thread-safe, XML-backed allow/deny list matching clients by Steam 64-bit ClientID, exact IPv4/IPv6
/// address, or pre-parsed CIDR subnet range. Loads both <c>&lt;UploadAccessList&gt;</c> and legacy
/// <c>&lt;ClientAccessList&gt;</c> XML schemas transparently.
/// </summary>
public sealed class ClientAccessList {
	private readonly struct CidrRange {
		public readonly byte[] NetworkBytes;
		public readonly int PrefixLength;
		public readonly AddressFamily Family;

		public CidrRange(byte[] networkBytes, int prefixLength, AddressFamily family) {
			NetworkBytes = networkBytes;
			PrefixLength = prefixLength;
			Family = family;
		}
	}

	private static readonly XmlSerializer CanonicalSerializer = new(typeof(AccessListDocument));
	private static readonly XmlSerializer LegacySerializer = new(typeof(LegacyClientAccessListXml));

	private readonly object _sync = new();
	private readonly List<AccessEntry> _entries = new();
	private readonly HashSet<ulong> _clientIds = new();
	private readonly HashSet<IPAddress> _ips = new();
	private readonly List<CidrRange> _cidrs = new();

	/// <summary>Returns a thread-safe snapshot copy of all entries currently in this list.</summary>
	public List<AccessEntry> GetEntriesSnapshot() {
		lock (_sync) {
			List<AccessEntry> copy = new(_entries.Count);
			for (int i = 0; i < _entries.Count; i++) {
				AccessEntry e = _entries[i];
				copy.Add(new AccessEntry {
					Type = e.Type,
					Value = e.Value,
					Username = e.Username
				});
			}
			return copy;
		}
	}

	/// <summary>Returns <c>true</c> when <paramref name="clientId"/> or <paramref name="ip"/> matches any entry.</summary>
	public bool Matches(ulong clientId, IPAddress ip) {
		IPAddress normalisedIp = IpAddressHelper.NormaliseIp(ip);
		byte[] ipBytes = normalisedIp?.GetAddressBytes();

		lock (_sync) {
			if (clientId != 0 && _clientIds.Contains(clientId)) {
				return true;
			}
			return normalisedIp != null && MatchesIpLocked(normalisedIp, ipBytes);
		}
	}

	/// <summary>Parses a literal ClientID, IP, or CIDR string and adds it to the list.</summary>
	public bool AddEntry(string raw, string username = null) {
		if (!TryParseLiteralTarget(raw, out AccessEntryType type, out string canonical, out _, out _)) {
			return false;
		}
		return AddEntryInternal(type, canonical, username);
	}

	/// <summary>Adds a ClientID entry; returns <c>true</c> if newly added.</summary>
	public bool AddClientId(ulong clientId, string username = null) {
		if (clientId == 0) {
			return false;
		}
		return AddEntryInternal(AccessEntryType.ClientId, clientId.ToString(CultureInfo.InvariantCulture), username);
	}

	/// <summary>Adds an IPv4 or IPv6 address entry; returns <c>true</c> if newly added.</summary>
	public bool AddIp(IPAddress ip, string username = null) {
		IPAddress normalised = IpAddressHelper.NormaliseIp(ip);
		if (normalised == null) {
			return false;
		}
		return AddEntryInternal(AccessEntryType.Ip, normalised.ToString(), username);
	}

	/// <summary>Adds an IPv4 or IPv6 CIDR range entry; returns <c>true</c> if newly added.</summary>
	public bool AddCidr(string cidrInput, string username = null) {
		if (!IpAddressHelper.TryParseCidr(cidrInput, out _, out _, out string canonical)) {
			return false;
		}
		return AddEntryInternal(AccessEntryType.Cidr, canonical, username);
	}

	/// <summary>Removes all entries matching <paramref name="clientId"/> and returns the count removed.</summary>
	public int RemoveClientId(ulong clientId) {
		if (clientId == 0) {
			return 0;
		}
		string canonical = clientId.ToString(CultureInfo.InvariantCulture);
		return RemoveWhere(e => e.Type == AccessEntryType.ClientId && e.Value == canonical);
	}

	/// <summary>Removes all entries matching <paramref name="ip"/> and returns the count removed.</summary>
	public int RemoveIp(IPAddress ip) {
		IPAddress normalised = IpAddressHelper.NormaliseIp(ip);
		if (normalised == null) {
			return 0;
		}
		string canonical = normalised.ToString();
		return RemoveWhere(e => e.Type == AccessEntryType.Ip && e.Value == canonical);
	}

	/// <summary>Removes all entries matching <paramref name="cidrInput"/> and returns the count removed.</summary>
	public int RemoveCidr(string cidrInput) {
		if (!IpAddressHelper.TryParseCidr(cidrInput, out _, out _, out string canonical)) {
			return 0;
		}
		return RemoveWhere(e => e.Type == AccessEntryType.Cidr && e.Value == canonical);
	}

	/// <summary>Removes all entries tagged with <paramref name="username"/> (case-insensitive).</summary>
	public int RemoveByUsername(string username) {
		if (string.IsNullOrWhiteSpace(username)) {
			return 0;
		}
		string trimmed = username.Trim();
		return RemoveWhere(e => !string.IsNullOrWhiteSpace(e.Username)
			&& string.Equals(e.Username.Trim(), trimmed, StringComparison.OrdinalIgnoreCase));
	}

	/// <summary>Removes all entries matching any of <paramref name="username"/>, <paramref name="clientId"/>, or <paramref name="ip"/>.</summary>
	public int RemovePlayer(string username, ulong clientId, IPAddress ip) {
		string trimmedUser = string.IsNullOrWhiteSpace(username) ? null : username.Trim();
		string clientIdStr = clientId != 0 ? clientId.ToString(CultureInfo.InvariantCulture) : null;
		string ipStr = IpAddressHelper.NormaliseIp(ip)?.ToString();
		return RemoveWhere(e => MatchesPlayerEntry(e, trimmedUser, clientIdStr, ipStr));
	}

	/// <summary>Clears all entries in memory.</summary>
	public void Clear() {
		lock (_sync) {
			_entries.Clear();
			_clientIds.Clear();
			_ips.Clear();
			_cidrs.Clear();
		}
	}

	/// <summary>
	/// Loads entries from <paramref name="filePath"/>, accepting both <c>&lt;UploadAccessList&gt;</c>
	/// and legacy <c>&lt;ClientAccessList&gt;</c> XML roots. Optionally creates an empty file when missing.
	/// </summary>
	public bool Load(string filePath, bool createIfMissing = false, Action<string> onWarning = null) {
		if (string.IsNullOrWhiteSpace(filePath)) {
			return false;
		}
		if (!File.Exists(filePath)) {
			Clear();
			if (createIfMissing) {
				Save(filePath, onWarning);
			}
			return true;
		}

		try {
			string rootName = PeekXmlRootName(filePath);
			if (string.Equals(rootName, "ClientAccessList", StringComparison.Ordinal)) {
				return LoadLegacySchema(filePath, onWarning);
			}
			return LoadCanonicalSchema(filePath, onWarning);
		} catch (Exception ex) {
			onWarning?.Invoke($"Failed to load access list '{filePath}': {ex.Message}");
			return false;
		}
	}

	/// <summary>Atomically persists all entries to <paramref name="filePath"/>.</summary>
	public bool Save(string filePath, Action<string> onWarning = null) {
		if (string.IsNullOrWhiteSpace(filePath)) {
			return false;
		}

		try {
			AccessListDocument doc = new() { Entries = GetEntriesSnapshot() };
			AtomicFileHelper.WriteAtomic(filePath, tmpPath => {
				using FileStream fs = File.Create(tmpPath);
				CanonicalSerializer.Serialize(fs, doc);
			});
			return true;
		} catch (Exception ex) {
			onWarning?.Invoke($"Failed to save access list '{filePath}': {ex.Message}");
			return false;
		}
	}

	/// <summary>Creates an empty template XML file on disk if missing so server admins can edit it.</summary>
	public static void EnsureFileExists(string filePath, Action<string> onWarning = null) {
		if (string.IsNullOrWhiteSpace(filePath) || File.Exists(filePath)) {
			return;
		}
		try {
			AtomicFileHelper.WriteAtomic(filePath, tmpPath => {
				using FileStream fs = File.Create(tmpPath);
				CanonicalSerializer.Serialize(fs, new AccessListDocument());
			});
		} catch (Exception ex) {
			onWarning?.Invoke($"Failed to create access list '{filePath}': {ex.Message}");
		}
	}

	/// <summary>
	/// Parses a raw target string as a CIDR range, strict IP address, or 64-bit ClientID.
	/// Returns <c>false</c> for usernames or invalid strings.
	/// </summary>
	public static bool TryParseLiteralTarget(
		string input,
		out AccessEntryType type,
		out string canonicalValue,
		out ulong clientId,
		out IPAddress ip
	) {
		type = default;
		canonicalValue = null;
		clientId = 0;
		ip = null;

		if (string.IsNullOrWhiteSpace(input)) {
			return false;
		}
		string trimmed = input.Trim();

		if (trimmed.IndexOf('/') >= 0) {
			if (IpAddressHelper.TryParseCidr(trimmed, out _, out _, out string canonicalCidr)) {
				type = AccessEntryType.Cidr;
				canonicalValue = canonicalCidr;
				return true;
			}
			return false;
		}

		if (IpAddressHelper.TryParseStrictIp(trimmed, out IPAddress parsedIp)) {
			type = AccessEntryType.Ip;
			ip = parsedIp;
			canonicalValue = parsedIp.ToString();
			return true;
		}

		if (ulong.TryParse(trimmed, NumberStyles.None, CultureInfo.InvariantCulture, out ulong parsedId) && parsedId != 0) {
			type = AccessEntryType.ClientId;
			clientId = parsedId;
			canonicalValue = parsedId.ToString(CultureInfo.InvariantCulture);
			return true;
		}

		return false;
	}

	private bool LoadCanonicalSchema(string filePath, Action<string> onWarning) {
		AccessListDocument doc;
		using (FileStream fs = File.OpenRead(filePath)) {
			doc = CanonicalSerializer.Deserialize(fs) as AccessListDocument;
		}

		lock (_sync) {
			ClearLocked();
			if (doc?.Entries == null) {
				return true;
			}
			for (int i = 0; i < doc.Entries.Count; i++) {
				AccessEntry raw = doc.Entries[i];
				if (raw == null || string.IsNullOrWhiteSpace(raw.Value)) {
					continue;
				}
				TryAddSanitisedLocked(raw.Type, raw.Value, raw.Username, onWarning);
			}
		}
		return true;
	}

	private bool LoadLegacySchema(string filePath, Action<string> onWarning) {
		LegacyClientAccessListXml doc;
		using (FileStream fs = File.OpenRead(filePath)) {
			doc = LegacySerializer.Deserialize(fs) as LegacyClientAccessListXml;
		}

		lock (_sync) {
			ClearLocked();
			if (doc?.SteamIds != null) {
				for (int i = 0; i < doc.SteamIds.Count; i++) {
					if (doc.SteamIds[i] > 0) {
						TryAddClientIdLocked(doc.SteamIds[i].ToString(CultureInfo.InvariantCulture), null, onWarning);
					}
				}
			}
			if (doc?.IpRanges != null) {
				for (int i = 0; i < doc.IpRanges.Count; i++) {
					if (TryParseLiteralTarget(doc.IpRanges[i], out AccessEntryType type, out string canonical, out _, out _)) {
						TryAddSanitisedLocked(type, canonical, null, onWarning);
					}
				}
			}
		}
		return true;
	}

	private static string PeekXmlRootName(string filePath) {
		XmlReaderSettings settings = new() {
			DtdProcessing = DtdProcessing.Prohibit,
			XmlResolver = null
		};
		using FileStream fs = File.OpenRead(filePath);
		using XmlReader reader = XmlReader.Create(fs, settings);
		while (reader.Read()) {
			if (reader.NodeType == XmlNodeType.Element) {
				return reader.LocalName;
			}
		}
		return string.Empty;
	}

	private bool MatchesIpLocked(IPAddress normalisedIp, byte[] ipBytes) {
		if (_ips.Contains(normalisedIp)) {
			return true;
		}
		for (int i = 0; i < _cidrs.Count; i++) {
			CidrRange range = _cidrs[i];
			if (range.Family == normalisedIp.AddressFamily
				&& IpAddressHelper.MatchesPrefixBytes(range.NetworkBytes, ipBytes, range.PrefixLength)) {
				return true;
			}
		}
		return false;
	}

	private static bool MatchesPlayerEntry(AccessEntry entry, string trimmedUser, string clientIdStr, string ipStr) {
		if (trimmedUser != null && !string.IsNullOrWhiteSpace(entry.Username)
			&& string.Equals(entry.Username.Trim(), trimmedUser, StringComparison.OrdinalIgnoreCase)) {
			return true;
		}
		if (clientIdStr != null && entry.Type == AccessEntryType.ClientId && entry.Value == clientIdStr) {
			return true;
		}
		return ipStr != null && entry.Type == AccessEntryType.Ip && entry.Value == ipStr;
	}

	private bool AddEntryInternal(AccessEntryType type, string canonicalValue, string username) {
		string cleanUser = string.IsNullOrWhiteSpace(username) ? null : username.Trim();
		lock (_sync) {
			return TryAddSanitisedLocked(type, canonicalValue, cleanUser, null);
		}
	}

	private bool TryAddSanitisedLocked(AccessEntryType type, string rawValue, string username, Action<string> onWarning) {
		string cleanUser = string.IsNullOrWhiteSpace(username) ? null : username.Trim();
		return type switch {
			AccessEntryType.ClientId => TryAddClientIdLocked(rawValue, cleanUser, onWarning),
			AccessEntryType.Ip => TryAddIpLocked(rawValue, cleanUser, onWarning),
			AccessEntryType.Cidr => TryAddCidrLocked(rawValue, cleanUser, onWarning),
			_ => false
		};
	}

	private bool TryAddClientIdLocked(string rawValue, string cleanUser, Action<string> onWarning) {
		if (!ulong.TryParse(rawValue.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out ulong id) || id == 0) {
			onWarning?.Invoke($"Ignored invalid ClientId entry '{rawValue}'.");
			return false;
		}
		string canonical = id.ToString(CultureInfo.InvariantCulture);
		if (TryUpdateExistingLocked(AccessEntryType.ClientId, canonical, cleanUser)) {
			return false;
		}
		_entries.Add(new AccessEntry { Type = AccessEntryType.ClientId, Value = canonical, Username = cleanUser });
		_clientIds.Add(id);
		return true;
	}

	private bool TryAddIpLocked(string rawValue, string cleanUser, Action<string> onWarning) {
		if (!IpAddressHelper.TryParseStrictIp(rawValue, out IPAddress ip)) {
			onWarning?.Invoke($"Ignored invalid IP entry '{rawValue}'.");
			return false;
		}
		string canonical = ip.ToString();
		if (TryUpdateExistingLocked(AccessEntryType.Ip, canonical, cleanUser)) {
			return false;
		}
		_entries.Add(new AccessEntry { Type = AccessEntryType.Ip, Value = canonical, Username = cleanUser });
		_ips.Add(ip);
		return true;
	}

	private bool TryAddCidrLocked(string rawValue, string cleanUser, Action<string> onWarning) {
		if (!IpAddressHelper.TryParseCidr(rawValue, out IPAddress net, out int prefix, out string canonical)) {
			onWarning?.Invoke($"Ignored invalid CIDR entry '{rawValue}'.");
			return false;
		}
		if (TryUpdateExistingLocked(AccessEntryType.Cidr, canonical, cleanUser)) {
			return false;
		}
		_entries.Add(new AccessEntry { Type = AccessEntryType.Cidr, Value = canonical, Username = cleanUser });
		_cidrs.Add(new CidrRange(net.GetAddressBytes(), prefix, net.AddressFamily));
		return true;
	}

	private bool TryUpdateExistingLocked(AccessEntryType type, string canonical, string cleanUser) {
		for (int i = 0; i < _entries.Count; i++) {
			AccessEntry existing = _entries[i];
			if (existing.Type == type && existing.Value == canonical) {
				if (!string.IsNullOrWhiteSpace(cleanUser)) {
					existing.Username = cleanUser;
				}
				return true;
			}
		}
		return false;
	}

	private int RemoveWhere(Predicate<AccessEntry> match) {
		lock (_sync) {
			int removed = _entries.RemoveAll(match);
			if (removed > 0) {
				RebuildIndexesLocked();
			}
			return removed;
		}
	}

	private void ClearLocked() {
		_entries.Clear();
		_clientIds.Clear();
		_ips.Clear();
		_cidrs.Clear();
	}

	private void RebuildIndexesLocked() {
		_clientIds.Clear();
		_ips.Clear();
		_cidrs.Clear();

		for (int i = 0; i < _entries.Count; i++) {
			AccessEntry e = _entries[i];
			if (e.Type == AccessEntryType.ClientId
				&& ulong.TryParse(e.Value, NumberStyles.None, CultureInfo.InvariantCulture, out ulong id)
				&& id != 0) {
				_clientIds.Add(id);
			} else if (e.Type == AccessEntryType.Ip && IpAddressHelper.TryParseStrictIp(e.Value, out IPAddress ip)) {
				_ips.Add(ip);
			} else if (e.Type == AccessEntryType.Cidr && IpAddressHelper.TryParseCidr(e.Value, out IPAddress net, out int prefix, out _)) {
				_cidrs.Add(new CidrRange(net.GetAddressBytes(), prefix, net.AddressFamily));
			}
		}
	}
}
