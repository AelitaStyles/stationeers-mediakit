// Copyright (c) 2026 Aelita Styles
// SPDX-License-Identifier: MIT

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Stationeers.ModKit;

namespace Stationeers.MediaKit;

/// <summary>
/// Thread-safe SHA-256 content-addressed disk cache backed by <see cref="AtomicFileHelper.WriteAtomicBytes"/>
/// and LRU eviction.
/// </summary>
public sealed class ContentAddressedDiskCache {
	private readonly object _sync = new();
	private readonly Func<string> _directoryProvider;
	private readonly bool _useAccessTimeForLru;

	/// <summary>Creates a disk cache rooted at the directory returned by <paramref name="directoryProvider"/>.</summary>
	public ContentAddressedDiskCache(Func<string> directoryProvider, bool useAccessTimeForLru = false) {
		_directoryProvider = directoryProvider ?? throw new ArgumentNullException(nameof(directoryProvider));
		_useAccessTimeForLru = useAccessTimeForLru;
	}

	/// <summary>Returns <c>true</c> when <paramref name="hash"/> is a 64-character lowercase hexadecimal SHA-256 digest.</summary>
	public static bool IsValidSha256Hex(string hash) {
		if (string.IsNullOrEmpty(hash) || hash.Length != 64) {
			return false;
		}
		for (int i = 0; i < 64; i++) {
			char c = hash[i];
			bool isHex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f');
			if (!isHex) {
				return false;
			}
		}
		return true;
	}

	/// <summary>Computes the 64-character lowercase hexadecimal SHA-256 digest of <paramref name="data"/>.</summary>
	public static string ComputeSha256Hex(byte[] data) {
		using SHA256 sha = SHA256.Create();
		byte[] hash = sha.ComputeHash(data);
		char[] chars = new char[64];
		const string hex = "0123456789abcdef";
		for (int i = 0; i < 32; i++) {
			chars[i * 2] = hex[hash[i] >> 4];
			chars[i * 2 + 1] = hex[hash[i] & 0xF];
		}
		return new string(chars);
	}

	/// <summary>Resolves the cache file path for a validated SHA-256 key and dot-prefixed <paramref name="extension"/>.</summary>
	public string GetBlobPath(string sha256Hex, string extension) {
		if (!IsValidSha256Hex(sha256Hex)) {
			throw new ArgumentException("Invalid SHA-256 hash.", nameof(sha256Hex));
		}
		string ext = NormaliseExtension(extension);
		string dir = _directoryProvider();
		Directory.CreateDirectory(dir);
		return Path.Combine(dir, sha256Hex + ext);
	}

	/// <summary>Returns <c>true</c> when a cached blob for <paramref name="sha256Hex"/> exists on disk.</summary>
	public bool HasBlob(string sha256Hex, string extension) =>
		IsValidSha256Hex(sha256Hex) && File.Exists(GetBlobPath(sha256Hex, extension));

	/// <summary>Reads a cached blob from disk and touches its LRU timestamp.</summary>
	public bool TryReadBlob(string sha256Hex, string extension, out byte[] bytes) {
		bytes = null;
		if (!IsValidSha256Hex(sha256Hex)) {
			return false;
		}
		string path = GetBlobPath(sha256Hex, extension);
		lock (_sync) {
			if (!File.Exists(path)) {
				return false;
			}
			bytes = File.ReadAllBytes(path);
			TryTouchTimestamp(path);
			return true;
		}
	}

	/// <summary>
	/// Atomically writes <paramref name="bytes"/> under <paramref name="sha256Hex"/> and enforces
	/// <paramref name="maxCacheBytes"/> via LRU eviction over <paramref name="managedExtensions"/>.
	/// </summary>
	public bool TryWriteBlob(
		string sha256Hex,
		string extension,
		byte[] bytes,
		long maxCacheBytes,
		string[] managedExtensions,
		out string path,
		out string error,
		Action<string> onEvictedHash = null,
		Action<string> onWarning = null
	) {
		path = null;
		error = null;
		if (!IsValidSha256Hex(sha256Hex) || bytes == null || bytes.Length == 0) {
			error = "Invalid cache blob arguments.";
			return false;
		}

		path = GetBlobPath(sha256Hex, extension);
		lock (_sync) {
			try {
				if (!File.Exists(path)) {
					AtomicFileHelper.WriteAtomicBytes(path, bytes, tolerateConcurrentLock: true);
				} else {
					TryTouchTimestamp(path);
				}
			} catch (Exception ex) {
				error = $"Failed to write cache file: {ex.Message}";
				return false;
			}

			EvictIfNeededLocked(Path.GetDirectoryName(path), maxCacheBytes, sha256Hex, managedExtensions, onEvictedHash, onWarning);
		}
		return true;
	}

	private void TryTouchTimestamp(string path) {
		try {
			DateTime now = DateTime.UtcNow;
			if (_useAccessTimeForLru) {
				File.SetLastAccessTimeUtc(path, now);
			} else {
				File.SetLastWriteTimeUtc(path, now);
			}
		} catch (IOException) {
			// Best-effort LRU timestamp update.
		} catch (UnauthorizedAccessException) {
			// Best-effort LRU timestamp update.
		}
	}

	private void EvictIfNeededLocked(
		string cacheDir,
		long maxCacheBytes,
		string protectedHash,
		string[] managedExtensions,
		Action<string> onEvictedHash,
		Action<string> onWarning
	) {
		if (maxCacheBytes <= 0 || string.IsNullOrEmpty(cacheDir) || !Directory.Exists(cacheDir)) {
			return;
		}
		try {
			List<FileInfo> files = new DirectoryInfo(cacheDir)
				.GetFiles("*.*")
				.Where(f => MatchesManagedExtension(f.Extension, managedExtensions))
				.OrderBy(f => _useAccessTimeForLru ? f.LastAccessTimeUtc : f.LastWriteTimeUtc)
				.ToList();

			long total = files.Sum(f => f.Length);
			for (int i = 0; i < files.Count && total > maxCacheBytes; i++) {
				FileInfo candidate = files[i];
				string stem = Path.GetFileNameWithoutExtension(candidate.Name);
				if (string.Equals(stem, protectedHash, StringComparison.Ordinal)) {
					continue;
				}
				if (TryDeleteFile(candidate, out long freedBytes)) {
					total -= freedBytes;
					onEvictedHash?.Invoke(stem);
				}
			}
		} catch (Exception ex) {
			onWarning?.Invoke($"Disk cache eviction failed: {ex.Message}");
		}
	}

	private static bool TryDeleteFile(FileInfo file, out long freedBytes) {
		freedBytes = file.Length;
		try {
			file.Delete();
			return true;
		} catch (IOException) {
			freedBytes = 0;
			return false;
		} catch (UnauthorizedAccessException) {
			freedBytes = 0;
			return false;
		}
	}

	private static bool MatchesManagedExtension(string fileExt, string[] managedExtensions) {
		if (managedExtensions == null || managedExtensions.Length == 0) {
			return true;
		}
		for (int i = 0; i < managedExtensions.Length; i++) {
			if (string.Equals(fileExt, managedExtensions[i], StringComparison.OrdinalIgnoreCase)) {
				return true;
			}
		}
		return false;
	}

	private static string NormaliseExtension(string extension) {
		if (string.IsNullOrWhiteSpace(extension)) {
			return ".bin";
		}
		string trimmed = extension.Trim().ToLowerInvariant();
		return trimmed[0] == '.' ? trimmed : "." + trimmed;
	}
}
