// Copyright (c) 2026 Aelita Styles
// SPDX-License-Identifier: MIT

using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Stationeers.ModKit;

namespace Stationeers.MediaKit;

/// <summary>
/// Once-per-process thread-safe loader for an embedded native codec DLL bundle (such as FFmpeg or libwebp),
/// optionally extracting an accompanying licence notice beside the cached DLLs.
/// </summary>
public sealed class NativeCodecLoader {
	private readonly object _sync = new();
	private readonly Assembly _assembly;
	private readonly string _resourcePrefix;
	private readonly Func<string> _cacheDirectoryProvider;
	private readonly IReadOnlyList<string> _dllLoadOrder;
	private readonly bool _gzipCompressed;
	private readonly string _sidecarLicenceFileName;
	private readonly Action<string> _onWarning;
	private readonly Action _onLoaded;

	private volatile bool _loadAttempted;
	private volatile bool _loaded;

	/// <summary>Creates a once-per-process loader for an embedded native codec bundle.</summary>
	public NativeCodecLoader(
		Assembly assembly,
		string resourcePrefix,
		Func<string> cacheDirectoryProvider,
		IReadOnlyList<string> dllLoadOrder,
		bool gzipCompressed = false,
		string sidecarLicenceFileName = null,
		Action<string> onWarning = null,
		Action onLoaded = null
	) {
		_assembly = assembly ?? throw new ArgumentNullException(nameof(assembly));
		_resourcePrefix = resourcePrefix ?? string.Empty;
		_cacheDirectoryProvider = cacheDirectoryProvider ?? throw new ArgumentNullException(nameof(cacheDirectoryProvider));
		_dllLoadOrder = dllLoadOrder ?? throw new ArgumentNullException(nameof(dllLoadOrder));
		_gzipCompressed = gzipCompressed;
		_sidecarLicenceFileName = sidecarLicenceFileName;
		_onWarning = onWarning;
		_onLoaded = onLoaded;
	}

	/// <summary>Extracts and loads the embedded native libraries once per process, caching the outcome.</summary>
	public bool EnsureLoaded() {
		if (_loadAttempted) {
			return _loaded;
		}
		lock (_sync) {
			if (_loadAttempted) {
				return _loaded;
			}

			string nativeDir = _cacheDirectoryProvider();
			bool ok = NativeDllLoader.TryLoadEmbedded(
				_assembly,
				_resourcePrefix,
				nativeDir,
				_dllLoadOrder,
				_gzipCompressed,
				_onWarning
			);
			if (ok) {
				TryExtractSidecarLicence(nativeDir);
				_onLoaded?.Invoke();
			}

			_loaded = ok;
			_loadAttempted = true;
			return _loaded;
		}
	}

	private void TryExtractSidecarLicence(string nativeDir) {
		if (string.IsNullOrWhiteSpace(_sidecarLicenceFileName)) {
			return;
		}

		try {
			string resourceName = _resourcePrefix + _sidecarLicenceFileName;
			using Stream stream = _assembly.GetManifestResourceStream(resourceName);
			if (stream == null) {
				_onWarning?.Invoke($"Missing embedded licence notice: {resourceName}");
				return;
			}

			string targetPath = Path.Combine(nativeDir, _sidecarLicenceFileName);
			if (File.Exists(targetPath) && new FileInfo(targetPath).Length == stream.Length) {
				return;
			}

			AtomicFileHelper.WriteAtomic(
				targetPath,
				tmp => {
					using FileStream fs = new(tmp, FileMode.Create, FileAccess.Write, FileShare.None);
					stream.CopyTo(fs);
				},
				tolerateConcurrentLock: true
			);
		} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
			_onWarning?.Invoke($"Could not extract {_sidecarLicenceFileName} alongside native DLLs: {ex.Message}");
		}
	}
}
