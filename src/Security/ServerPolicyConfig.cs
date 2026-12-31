// Copyright (c) 2026 Aelita Styles
// SPDX-License-Identifier: MIT

using System;
using System.IO;
using System.Net;
using Assets.Scripts;
using Assets.Scripts.Networking;
using BepInEx;
using BepInEx.Configuration;
using Stationeers.ModKit;

namespace Stationeers.MediaKit;

/// <summary>
/// Server policy modes governing remote media streaming and custom URL permissions.
/// </summary>
public enum StreamPolicyMode : byte {
	/// <summary>Feature completely disabled.</summary>
	Disabled = 0,

	/// <summary>Built-in presets only; players cannot add custom URLs.</summary>
	PresetsOnly = 1,

	/// <summary>Only Steam IDs / IP ranges in the whitelist XML may set custom URLs.</summary>
	Whitelist = 2,

	/// <summary>All players except those in the blacklist XML may set custom URLs.</summary>
	Blacklist = 3
}

/// <summary>
/// Declarative configuration descriptor for a <see cref="ServerPolicyConfig"/> streaming subsystem.
/// </summary>
public sealed class ServerPolicyDescriptor {
	/// <summary>BepInEx plugin GUID used to name whitelist and blacklist XML files.</summary>
	public string PluginGuid { get; set; }

	/// <summary>BepInEx configuration section name.</summary>
	public string Section { get; set; }

	/// <summary>Config key for the <see cref="StreamPolicyMode"/> entry.</summary>
	public string ModeKey { get; set; }

	/// <summary>Config description for the mode entry.</summary>
	public string ModeDescription { get; set; }

	/// <summary>Config key for the client-side privacy toggle allowing peer custom URLs.</summary>
	public string AllowRemoteKey { get; set; }

	/// <summary>Config description for the client-side privacy toggle.</summary>
	public string AllowRemoteDescription { get; set; }

	/// <summary>Config description for the comma-separated domain allowlist.</summary>
	public string AllowedDomainsDescription { get; set; }

	/// <summary>Config description for the comma-separated domain denylist.</summary>
	public string BlockedDomainsDescription { get; set; }

	/// <summary>
	/// Optional filename suffix inserted between <see cref="PluginGuid"/> and <c>whitelist.xml</c> /
	/// <c>blacklist.xml</c>. Leave <c>null</c> or empty to use <c>{PluginGuid}-whitelist.xml</c>.
	/// </summary>
	public string AccessListSuffix { get; set; }
}

/// <summary>
/// Reusable BepInEx configuration and server-synced custom-URL policy store with paired
/// <see cref="ClientAccessList"/> XML whitelist/blacklist files and RakNet/IPv4/IPv6 IP resolution.
/// </summary>
public sealed class ServerPolicyConfig {
	private readonly ServerPolicyDescriptor _descriptor;

	private ConfigFile _configFile;
	private ConfigEntry<StreamPolicyMode> _mode;
	private ConfigEntry<bool> _allowRemoteCustomUrls;
	private ConfigEntry<string> _allowedDomains;
	private ConfigEntry<string> _blockedDomains;
	private Action<string> _onWarning;

	private StreamPolicyMode? _serverMode;
	private string _serverAllowedDomains;
	private string _serverBlockedDomains;

	/// <summary>XML-backed whitelist for <see cref="StreamPolicyMode.Whitelist"/>.</summary>
	public ClientAccessList Whitelist { get; } = new();

	/// <summary>XML-backed blacklist for <see cref="StreamPolicyMode.Blacklist"/>.</summary>
	public ClientAccessList Blacklist { get; } = new();

	/// <summary>Resolved path to the whitelist XML file on disk.</summary>
	public string WhitelistFilePath { get; private set; } = string.Empty;

	/// <summary>Resolved path to the blacklist XML file on disk.</summary>
	public string BlacklistFilePath { get; private set; } = string.Empty;

	/// <summary>Local configured policy mode.</summary>
	public StreamPolicyMode LocalMode => ConfigHelper.Read(_mode, StreamPolicyMode.Blacklist);

	/// <summary>Effective policy mode (server-authoritative on remote clients).</summary>
	public StreamPolicyMode EffectiveMode =>
		NetworkRoles.IsRemoteClient && _serverMode.HasValue ? _serverMode.Value : LocalMode;

	/// <summary><c>true</c> when the feature is enabled under the active policy.</summary>
	public bool IsFeatureEnabled => EffectiveMode != StreamPolicyMode.Disabled;

	/// <summary><c>true</c> when the local user may add custom URLs.</summary>
	public bool CanLocalUserAddCustomUrls =>
		EffectiveMode != StreamPolicyMode.Disabled && EffectiveMode != StreamPolicyMode.PresetsOnly;

	/// <summary>Client-side privacy toggle controlling whether non-preset URLs from peers are opened.</summary>
	public bool AllowRemoteCustomUrls => ConfigHelper.Read(_allowRemoteCustomUrls, true);

	/// <summary>Effective comma-separated allowed domains filter (empty allows any public domain).</summary>
	public string EffectiveAllowedDomains =>
		NetworkRoles.IsRemoteClient && _serverAllowedDomains != null
			? _serverAllowedDomains
			: (_allowedDomains?.Value ?? string.Empty);

	/// <summary>Effective comma-separated blocked domains filter.</summary>
	public string EffectiveBlockedDomains =>
		NetworkRoles.IsRemoteClient && _serverBlockedDomains != null
			? _serverBlockedDomains
			: (_blockedDomains?.Value ?? string.Empty);

	/// <summary>Creates a server policy config store from a <see cref="ServerPolicyDescriptor"/>.</summary>
	public ServerPolicyConfig(ServerPolicyDescriptor descriptor) {
		_descriptor = descriptor ?? throw new ArgumentNullException(nameof(descriptor));
	}

	/// <summary>Binds config entries and loads the subsystem's whitelist and blacklist XML files.</summary>
	public void Bind(ConfigFile config, Action<string> onWarning = null) {
		if (config == null) {
			return;
		}

		_configFile = config;
		_onWarning = onWarning;
		_mode = config.Bind(_descriptor.Section, _descriptor.ModeKey, StreamPolicyMode.Blacklist, _descriptor.ModeDescription);
		_allowRemoteCustomUrls = config.Bind(_descriptor.Section, _descriptor.AllowRemoteKey, true, _descriptor.AllowRemoteDescription);
		_allowedDomains = config.Bind(_descriptor.Section, "AllowedDomains", string.Empty, _descriptor.AllowedDomainsDescription);
		_blockedDomains = config.Bind(_descriptor.Section, "BlockedDomains", string.Empty, _descriptor.BlockedDomainsDescription);

		LoadAccessListPair(
			config,
			_descriptor.PluginGuid,
			_descriptor.AccessListSuffix,
			Whitelist,
			Blacklist,
			out string whitePath,
			out string blackPath,
			onWarning
		);
		WhitelistFilePath = whitePath;
		BlacklistFilePath = blackPath;
	}

	/// <summary>Updates the local configured <see cref="StreamPolicyMode"/> and persists the BepInEx config.</summary>
	public void SetLocalMode(StreamPolicyMode mode) {
		if (_mode == null) {
			return;
		}
		_mode.Value = mode;
		_configFile?.Save();
	}

	/// <summary>Persists the whitelist XML file to disk.</summary>
	public bool SaveWhitelist() => Whitelist.Save(WhitelistFilePath, _onWarning);

	/// <summary>Persists the blacklist XML file to disk.</summary>
	public bool SaveBlacklist() => Blacklist.Save(BlacklistFilePath, _onWarning);

	/// <summary>Reloads both whitelist and blacklist XML files from disk.</summary>
	public bool ReloadAccessLists(bool createIfMissing = false) {
		bool okW = Whitelist.Load(WhitelistFilePath, createIfMissing, _onWarning);
		bool okB = Blacklist.Load(BlacklistFilePath, createIfMissing, _onWarning);
		return okW && okB;
	}

	/// <summary>Applies the server's active policy on a remote client.</summary>
	public void ApplyServerPolicy(StreamPolicyMode mode, string allowedDomains, string blockedDomains) {
		_serverMode = mode;
		_serverAllowedDomains = allowedDomains ?? string.Empty;
		_serverBlockedDomains = blockedDomains ?? string.Empty;
	}

	/// <summary>Clears remote server overrides on world teardown.</summary>
	public void ClearSessionOverrides() {
		_serverMode = null;
		_serverAllowedDomains = null;
		_serverBlockedDomains = null;
	}

	/// <summary>Evaluates whether <paramref name="connectionId"/> is permitted to set custom URLs on the server.</summary>
	public bool IsConnectionAllowedCustomUrls(long connectionId) {
		StreamPolicyMode mode = LocalMode;
		if (mode == StreamPolicyMode.Disabled || mode == StreamPolicyMode.PresetsOnly) {
			return false;
		}
		if (connectionId <= 0) {
			return true;
		}

		Client client = Client.Find(connectionId);
		if (client == null) {
			return false;
		}
		if (client.IsHost) {
			return true;
		}

		ClientIpResolver.TryGetClientIp(client, out IPAddress ip);
		return mode switch {
			StreamPolicyMode.Whitelist => Whitelist.Matches(client.ClientId, ip),
			StreamPolicyMode.Blacklist => !Blacklist.Matches(client.ClientId, ip),
			_ => false
		};
	}

	/// <summary>Clears cached config entry references and loaded access lists on plugin shutdown.</summary>
	public void Reset() {
		ClearSessionOverrides();
		Whitelist.Clear();
		Blacklist.Clear();
		WhitelistFilePath = string.Empty;
		BlacklistFilePath = string.Empty;
		_configFile = null;
		_onWarning = null;
		_mode = null;
		_allowRemoteCustomUrls = null;
		_allowedDomains = null;
		_blockedDomains = null;
	}

	/// <summary>Ensures and loads a paired whitelist/blacklist XML set beside <paramref name="config"/>.</summary>
	public static void LoadAccessListPair(
		ConfigFile config,
		string pluginGuid,
		string suffix,
		ClientAccessList whitelist,
		ClientAccessList blacklist,
		Action<string> onWarning = null
	) => LoadAccessListPair(config, pluginGuid, suffix, whitelist, blacklist, out _, out _, onWarning);

	/// <summary>Ensures and loads a paired whitelist/blacklist XML set beside <paramref name="config"/>, returning both resolved file paths.</summary>
	public static void LoadAccessListPair(
		ConfigFile config,
		string pluginGuid,
		string suffix,
		ClientAccessList whitelist,
		ClientAccessList blacklist,
		out string whitePath,
		out string blackPath,
		Action<string> onWarning = null
	) {
		ResolveAccessListPaths(config, pluginGuid, suffix, out whitePath, out blackPath);
		ClientAccessList.EnsureFileExists(whitePath, onWarning);
		ClientAccessList.EnsureFileExists(blackPath, onWarning);
		whitelist.Load(whitePath, createIfMissing: false, onWarning);
		blacklist.Load(blackPath, createIfMissing: false, onWarning);
	}

	/// <summary>
	/// Resolves paired whitelist and blacklist XML file paths. When <paramref name="suffix"/> is
	/// null or blank, resolves <c>{pluginGuid}-whitelist.xml</c> / <c>{pluginGuid}-blacklist.xml</c>.
	/// </summary>
	public static void ResolveAccessListPaths(
		ConfigFile config,
		string pluginGuid,
		string suffix,
		out string whitePath,
		out string blackPath
	) {
		string configDir = !string.IsNullOrWhiteSpace(config?.ConfigFilePath)
			? Path.GetDirectoryName(config.ConfigFilePath)
			: Paths.ConfigPath;
		if (string.IsNullOrWhiteSpace(configDir)) {
			configDir = Paths.ConfigPath;
		}

		string prefix = string.IsNullOrWhiteSpace(suffix)
			? pluginGuid
			: $"{pluginGuid}-{suffix.Trim()}";
		whitePath = Path.Combine(configDir, $"{prefix}-whitelist.xml");
		blackPath = Path.Combine(configDir, $"{prefix}-blacklist.xml");
	}
}
