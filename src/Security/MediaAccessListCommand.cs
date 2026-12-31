// Copyright (c) 2026 Aelita Styles
// SPDX-License-Identifier: MIT

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text;
using Assets.Scripts;
using Assets.Scripts.Networking;
using Assets.Scripts.Objects.Entities;
using Util.Commands;

namespace Stationeers.MediaKit;

/// <summary>
/// Configuration descriptor binding a <see cref="MediaAccessListCommand"/> to a mod's
/// whitelist, blacklist, mode setting, and policy broadcast hook.
/// </summary>
public sealed class MediaAccessCommandDescriptor {
	/// <summary>Console command name registered with <see cref="CommandLine"/> (e.g. <c>signage</c> or <c>cozy-radio</c>).</summary>
	public string CommandKey { get; set; }

	/// <summary>Human-readable subsystem name shown in console output (e.g. <c>Signage</c> or <c>Cozy Radio</c>).</summary>
	public string DisplayName { get; set; }

	/// <summary>Label for the policy mode setting (e.g. <c>CustomUploadMode</c> or <c>RadioMode</c>).</summary>
	public string ModeLabel { get; set; }

	/// <summary>Short description for the command's help banner.</summary>
	public string Summary { get; set; }

	/// <summary>Valid lowercase mode tokens accepted by <c>&lt;cmd&gt; mode &lt;value&gt;</c>.</summary>
	public string[] ModeNames { get; set; }

	/// <summary>Returns the current configured mode name.</summary>
	public Func<string> GetModeName { get; set; }

	/// <summary>Attempts to parse and apply a mode token; returns <c>true</c> on success and outputs canonical name.</summary>
	public Func<string, string> TrySetMode { get; set; }

	/// <summary>Returns whether the whitelist (<c>true</c>) or blacklist (<c>false</c>) is currently active.</summary>
	public Func<bool, bool> IsListActive { get; set; }

	/// <summary>Whitelist instance.</summary>
	public ClientAccessList Whitelist { get; set; }

	/// <summary>Blacklist instance.</summary>
	public ClientAccessList Blacklist { get; set; }

	/// <summary>Saves the whitelist to disk.</summary>
	public Func<bool> SaveWhitelist { get; set; }

	/// <summary>Saves the blacklist to disk.</summary>
	public Func<bool> SaveBlacklist { get; set; }

	/// <summary>Reloads both lists from disk.</summary>
	public Func<bool> ReloadLists { get; set; }

	/// <summary>Optional callback invoked after any mode, list, or reload change to broadcast policies to clients.</summary>
	public Action OnPolicyChanged { get; set; }

	/// <summary>Optional debug logger for RakNet IP resolution diagnostics.</summary>
	public Action<string> LogDebug { get; set; }

	/// <summary>Creates a descriptor bound directly to a <see cref="ServerPolicyConfig"/> instance.</summary>
	public static MediaAccessCommandDescriptor FromServerPolicy(
		string commandKey,
		string displayName,
		string modeLabel,
		ServerPolicyConfig policy,
		Action onPolicyChanged = null,
		Action<string> logDebug = null
	) {
		if (policy == null) {
			throw new ArgumentNullException(nameof(policy));
		}

		return new MediaAccessCommandDescriptor {
			CommandKey = commandKey,
			DisplayName = displayName,
			ModeLabel = modeLabel,
			Summary = $"Manage {displayName} permissions.",
			ModeNames = new[] { "disabled", "presetsonly", "whitelist", "blacklist" },
			GetModeName = () => policy.LocalMode.ToString(),
			TrySetMode = raw => {
				if (!Enum.TryParse(raw, ignoreCase: true, out StreamPolicyMode parsed)) {
					return null;
				}
				policy.SetLocalMode(parsed);
				return parsed.ToString();
			},
			IsListActive = isWhitelist => isWhitelist
				? policy.LocalMode == StreamPolicyMode.Whitelist
				: policy.LocalMode == StreamPolicyMode.Blacklist,
			Whitelist = policy.Whitelist,
			Blacklist = policy.Blacklist,
			SaveWhitelist = policy.SaveWhitelist,
			SaveBlacklist = policy.SaveBlacklist,
			ReloadLists = () => policy.ReloadAccessLists(createIfMissing: false),
			OnPolicyChanged = onPolicyChanged,
			LogDebug = logDebug
		};
	}
}

/// <summary>
/// Reusable host/single-player Stationeers console command for managing media access modes and
/// XML-backed whitelist/blacklist entries with online/offline player lookup and RakNet IP resolution.
/// </summary>
public sealed class MediaAccessListCommand : CommandBase {
	private static readonly string[] RootCompletions = { "mode", "whitelist", "blacklist", "reload" };
	private static readonly string[] ListSubCompletions = { "add", "remove", "list" };

	private readonly MediaAccessCommandDescriptor _desc;
	private readonly string[] _secondCompletions;
	private readonly string _helpText;
	private readonly string[] _arguments;

	/// <summary>Creates a console command bound to <paramref name="descriptor"/>.</summary>
	public MediaAccessListCommand(MediaAccessCommandDescriptor descriptor) {
		_desc = descriptor ?? throw new ArgumentNullException(nameof(descriptor));
		string[] modes = _desc.ModeNames ?? new[] { "disabled", "whitelist", "blacklist" };
		_secondCompletions = ListSubCompletions.Concat(modes).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
		string modeUsage = string.Join("|", modes);
		string key = _desc.CommandKey;
		_helpText =
			$"{_desc.Summary} "
			+ $"Usage: {key} mode [{modeUsage}] | "
			+ $"{key} <whitelist|blacklist> <add|remove> <username|clientId|ip|cidr> | "
			+ $"{key} <whitelist|blacklist> list | {key} reload";
		_arguments = new[] {
			$"mode [{modeUsage}]",
			"<whitelist|blacklist> add <username|clientId|ip|cidr>",
			"<whitelist|blacklist> remove <username|clientId|ip|cidr>",
			"<whitelist|blacklist> list",
			"reload"
		};
	}

	/// <inheritdoc />
	public override CommandScope Scope => CommandScope.HostOrSinglePlayer;

	/// <inheritdoc />
	public override bool IsLaunchCmd => false;

	/// <inheritdoc />
	public override string HelpText => _helpText;

	/// <inheritdoc />
	public override string[] Arguments => _arguments;

	/// <inheritdoc />
	public override IEnumerable<string> GetCompletions(int argIndex, string prefix) {
		string p = prefix ?? string.Empty;
		return argIndex switch {
			0 => FilterByPrefix(RootCompletions, p),
			1 => FilterByPrefix(_secondCompletions, p),
			2 => GetOnlinePlayerCompletions(p),
			_ => Array.Empty<string>()
		};
	}

	/// <inheritdoc />
	public override string Execute(string[] args) {
		if (!EnforceScope(_desc.CommandKey)) {
			return null;
		}
		if (args == null || args.Length == 0) {
			return ERROR_INVALID_SYNTAX;
		}

		return args[0].ToLowerInvariant() switch {
			"mode" => ExecuteMode(args),
			"whitelist" => ExecuteListAction(isWhitelist: true, args),
			"blacklist" => ExecuteListAction(isWhitelist: false, args),
			"reload" => ExecuteReload(),
			_ => ERROR_INVALID_SYNTAX
		};
	}

	private string ExecuteMode(string[] args) {
		if (args.Length == 1) {
			int wCount = _desc.Whitelist.GetEntriesSnapshot().Count;
			int bCount = _desc.Blacklist.GetEntriesSnapshot().Count;
			return $"{_desc.ModeLabel} is {_desc.GetModeName()} (whitelist: {wCount}, blacklist: {bCount}).";
		}

		string applied = _desc.TrySetMode(args[1]);
		if (applied == null) {
			string expected = string.Join(", ", _desc.ModeNames ?? Array.Empty<string>());
			ConsoleWindow.PrintError($"Invalid mode '{args[1]}'. Expected one of: {expected}.", suppressStacktrace: true);
			return null;
		}

		_desc.OnPolicyChanged?.Invoke();
		return $"{_desc.ModeLabel} set to {applied}.";
	}

	private string ExecuteReload() {
		bool ok = _desc.ReloadLists();
		_desc.OnPolicyChanged?.Invoke();
		int wCount = _desc.Whitelist.GetEntriesSnapshot().Count;
		int bCount = _desc.Blacklist.GetEntriesSnapshot().Count;
		if (!ok) {
			ConsoleWindow.PrintError("Failed to load access list files; see log.", suppressStacktrace: true);
			return null;
		}
		return $"Reloaded {_desc.DisplayName} access lists (whitelist: {wCount}, blacklist: {bCount}).";
	}

	private string ExecuteListAction(bool isWhitelist, string[] args) {
		if (args.Length < 2) {
			return ERROR_INVALID_SYNTAX;
		}

		string listName = isWhitelist ? "whitelist" : "blacklist";
		ClientAccessList list = isWhitelist ? _desc.Whitelist : _desc.Blacklist;
		Func<bool> saveList = isWhitelist ? _desc.SaveWhitelist : _desc.SaveBlacklist;

		return args[1].ToLowerInvariant() switch {
			"list" => FormatList(listName, isWhitelist, list),
			"add" => args.Length >= 3 ? ExecuteAdd(listName, list, saveList, JoinTargetArgs(args, 2)) : ERROR_INVALID_SYNTAX,
			"remove" => args.Length >= 3 ? ExecuteRemove(listName, list, saveList, JoinTargetArgs(args, 2)) : ERROR_INVALID_SYNTAX,
			_ => ERROR_INVALID_SYNTAX
		};
	}

	private string ExecuteAdd(string listName, ClientAccessList list, Func<bool> saveList, string target) {
		if (string.IsNullOrWhiteSpace(target)) {
			return ERROR_INVALID_ARGUMENTS;
		}

		if (TryAddLiteralTarget(listName, list, saveList, target, out string literalResult)) {
			return literalResult;
		}

		Client online = FindOnlineClientByName(target);
		if (online != null) {
			return AddOnlineClient(listName, list, saveList, online);
		}

		Human offlineHuman = FindOfflineHumanByName(target);
		if (offlineHuman != null && offlineHuman.OwnerClientId != 0) {
			return AddOfflineHuman(listName, list, saveList, offlineHuman, target);
		}

		ConsoleWindow.PrintError(
			$"Player '{target}' not found. Pass a ClientID, IP, or CIDR directly.",
			suppressStacktrace: true
		);
		return null;
	}

	private bool TryAddLiteralTarget(
		string listName,
		ClientAccessList list,
		Func<bool> saveList,
		string target,
		out string result
	) {
		result = null;
		if (!ClientAccessList.TryParseLiteralTarget(
			target,
			out AccessEntryType type,
			out string canonical,
			out ulong clientId,
			out IPAddress ip
		)) {
			return false;
		}

		bool added = type switch {
			AccessEntryType.ClientId => list.AddClientId(clientId, Client.Find(clientId)?.name),
			AccessEntryType.Ip => list.AddIp(ip),
			AccessEntryType.Cidr => list.AddCidr(canonical),
			_ => false
		};

		saveList();
		_desc.OnPolicyChanged?.Invoke();
		result = added
			? $"Added {type} '{canonical}' to {listName}."
			: $"{type} '{canonical}' is already on the {listName}.";
		return true;
	}

	private string AddOnlineClient(string listName, ClientAccessList list, Func<bool> saveList, Client online) {
		bool addedId = list.AddClientId(online.ClientId, online.name);
		bool hasIp = ClientIpResolver.TryGetClientIp(online, out IPAddress clientIp, _desc.LogDebug);
		bool addedIp = hasIp && list.AddIp(clientIp, online.name);

		saveList();
		_desc.OnPolicyChanged?.Invoke();

		string details = hasIp
			? $"ClientID {online.ClientId}, IP {clientIp}"
			: $"ClientID {online.ClientId}, no IP available";

		return addedId || addedIp
			? $"Added '{online.name}' ({details}) to {listName}."
			: $"'{online.name}' ({details}) is already on the {listName}.";
	}

	private string AddOfflineHuman(
		string listName,
		ClientAccessList list,
		Func<bool> saveList,
		Human offlineHuman,
		string fallbackName
	) {
		string displayName = !string.IsNullOrWhiteSpace(offlineHuman.DisplayName) ? offlineHuman.DisplayName : fallbackName;
		bool addedId = list.AddClientId(offlineHuman.OwnerClientId, displayName);

		saveList();
		_desc.OnPolicyChanged?.Invoke();

		return addedId
			? $"Added offline player '{displayName}' (ClientID {offlineHuman.OwnerClientId}, no IP available) to {listName}."
			: $"Offline player '{displayName}' (ClientID {offlineHuman.OwnerClientId}) is already on the {listName}.";
	}

	private string ExecuteRemove(string listName, ClientAccessList list, Func<bool> saveList, string target) {
		if (string.IsNullOrWhiteSpace(target)) {
			return ERROR_INVALID_ARGUMENTS;
		}

		if (ClientAccessList.TryParseLiteralTarget(
			target,
			out AccessEntryType type,
			out string canonical,
			out ulong clientId,
			out IPAddress ip
		)) {
			return RemoveLiteralTarget(listName, list, saveList, type, canonical, clientId, ip);
		}

		return RemovePlayerTarget(listName, list, saveList, target);
	}

	private string RemoveLiteralTarget(
		string listName,
		ClientAccessList list,
		Func<bool> saveList,
		AccessEntryType type,
		string canonical,
		ulong clientId,
		IPAddress ip
	) {
		int removed = type switch {
			AccessEntryType.ClientId => list.RemoveClientId(clientId),
			AccessEntryType.Ip => list.RemoveIp(ip),
			AccessEntryType.Cidr => list.RemoveCidr(canonical),
			_ => 0
		};

		if (removed > 0) {
			saveList();
			_desc.OnPolicyChanged?.Invoke();
			return $"Removed {type} '{canonical}' from {listName}.";
		}
		return $"{type} '{canonical}' was not found on the {listName}.";
	}

	private string RemovePlayerTarget(string listName, ClientAccessList list, Func<bool> saveList, string target) {
		ulong resolvedId = 0;
		IPAddress resolvedIp = null;
		Client online = FindOnlineClientByName(target);
		if (online != null) {
			resolvedId = online.ClientId;
			ClientIpResolver.TryGetClientIp(online, out resolvedIp, _desc.LogDebug);
		} else {
			Human offlineHuman = FindOfflineHumanByName(target);
			if (offlineHuman != null) {
				resolvedId = offlineHuman.OwnerClientId;
			}
		}

		int removed = list.RemovePlayer(target, resolvedId, resolvedIp);
		if (removed > 0) {
			saveList();
			_desc.OnPolicyChanged?.Invoke();
			return $"Removed {removed} entr{(removed == 1 ? "y" : "ies")} for '{target}' from {listName}.";
		}
		return $"No entries matching '{target}' found on the {listName}.";
	}

	private string FormatList(string listName, bool isWhitelist, ClientAccessList list) {
		List<AccessEntry> entries = list.GetEntriesSnapshot();
		bool isActive = _desc.IsListActive(isWhitelist);

		StringBuilder sb = new();
		sb.Append($"{_desc.DisplayName} {listName} ({(isActive ? "active" : "inactive")}, mode={_desc.GetModeName()}, {entries.Count} entr{(entries.Count == 1 ? "y" : "ies")})");
		if (entries.Count == 0) {
			sb.Append(": (empty)");
			return sb.ToString();
		}

		for (int i = 0; i < entries.Count; i++) {
			AccessEntry e = entries[i];
			sb.AppendLine();
			sb.Append($"  [{e.Type}] {e.Value}");
			if (!string.IsNullOrWhiteSpace(e.Username)) {
				sb.Append($" ({e.Username})");
			}
		}
		return sb.ToString();
	}

	private static IEnumerable<string> FilterByPrefix(string[] options, string prefix) =>
		options.Where(opt => opt.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

	private static IEnumerable<string> GetOnlinePlayerCompletions(string prefix) =>
		NetworkBase.Clients
			.Where(c => c != null && !string.IsNullOrWhiteSpace(c.name) && c.name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
			.Select(c => c.name);

	private static string JoinTargetArgs(string[] args, int startIndex) =>
		args.Length - startIndex == 1
			? args[startIndex].Trim()
			: string.Join(" ", args, startIndex, args.Length - startIndex).Trim();

	private static Client FindOnlineClientByName(string username) {
		Client found = NetworkBase.Clients.FirstOrDefault(c => c != null && string.Equals(c.name, username, StringComparison.OrdinalIgnoreCase));
		if (found != null) {
			return found;
		}
		if (NetworkManager.HostClient != null
			&& string.Equals(NetworkManager.HostClient.name, username, StringComparison.OrdinalIgnoreCase)) {
			return NetworkManager.HostClient;
		}
		return null;
	}

	private static Human FindOfflineHumanByName(string username) =>
		Human.AllHumans?.FirstOrDefault(h =>
			h != null && !string.IsNullOrWhiteSpace(h.DisplayName)
			&& string.Equals(h.DisplayName, username, StringComparison.OrdinalIgnoreCase));
}
