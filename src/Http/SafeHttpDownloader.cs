// Copyright (c) 2026 Aelita Styles
// SPDX-License-Identifier: MIT

using System;
using System.Text;
using Cysharp.Threading.Tasks;
using UnityEngine.Networking;

namespace Stationeers.MediaKit;

/// <summary>
/// Downloads remote HTTP/HTTPS bytes via <see cref="UnityWebRequest"/> with manual redirect handling,
/// per-hop SSRF + DNS revalidation through <see cref="PublicUrlValidator"/>, and streaming byte-cap aborts.
/// </summary>
public static class SafeHttpDownloader {
	/// <summary>Downloads raw bytes from <paramref name="initialUrl"/> enforcing <paramref name="maxBytes"/> and SSRF rules on every redirect hop.</summary>
	public static async UniTask<SafeDownloadResult> DownloadBytesAsync(
		string initialUrl,
		int maxBytes,
		int timeoutSeconds = 15,
		int maxRedirects = SafeHttpRedirectRunner.DefaultMaxRedirects,
		string allowedDomains = null,
		string blockedDomains = null,
		string tooLargeLabel = "File"
	) {
		string currentUrl = initialUrl;
		int limit = Math.Max(0, maxRedirects);

		for (int hop = 0; hop <= limit; hop++) {
			var (valid, uri, validationErr) = await ValidateHopOnThreadPoolAsync(currentUrl, allowedDomains, blockedDomains);
			if (!valid || uri == null) {
				return new SafeDownloadResult(false, null, validationErr ?? "Invalid URL.");
			}

			HttpStepResult step = await SendSingleRequestAsync(uri, maxBytes, timeoutSeconds, tooLargeLabel);
			if (step.RedirectLocation != null) {
				if (hop >= limit) {
					return new SafeDownloadResult(false, null, "Too many redirects.");
				}
				if (!Uri.TryCreate(uri, step.RedirectLocation, out Uri nextUri)) {
					return new SafeDownloadResult(false, null, "Invalid redirect URL.");
				}
				currentUrl = nextUri.AbsoluteUri;
				continue;
			}

			return new SafeDownloadResult(step.Ok, step.Bytes, step.Error);
		}

		return new SafeDownloadResult(false, null, "Too many redirects.");
	}

	/// <summary>Downloads a UTF-8 text response (such as an <c>.m3u</c> or <c>.pls</c> playlist) with SSRF redirect revalidation.</summary>
	public static async UniTask<(bool ok, string text, string error)> DownloadTextAsync(
		string initialUrl,
		int maxBytes = 64 * 1024,
		int timeoutSeconds = 8,
		int maxRedirects = SafeHttpRedirectRunner.DefaultMaxRedirects,
		string allowedDomains = null,
		string blockedDomains = null
	) {
		SafeDownloadResult result = await DownloadBytesAsync(
			initialUrl,
			maxBytes,
			timeoutSeconds,
			maxRedirects,
			allowedDomains,
			blockedDomains,
			tooLargeLabel: "Response"
		);
		if (!result.Ok) {
			return (false, null, result.Error);
		}
		return (true, Encoding.UTF8.GetString(result.Bytes), null);
	}

	private static async UniTask<(bool valid, Uri uri, string error)> ValidateHopOnThreadPoolAsync(
		string url,
		string allowedDomains,
		string blockedDomains
	) {
		var result = await UniTask.RunOnThreadPool(() => {
			if (!PublicUrlValidator.TryValidateImportUrl(url, out Uri parsed, out string err, resolveDns: true)) {
				return (false, (Uri)null, err);
			}
			bool hasDomainRules = !string.IsNullOrWhiteSpace(allowedDomains) || !string.IsNullOrWhiteSpace(blockedDomains);
			if (hasDomainRules && !PublicUrlValidator.TryValidateUrl(parsed.AbsoluteUri, allowedDomains, blockedDomains, out _, out string domainErr)) {
				return (false, (Uri)null, domainErr);
			}
			return (true, parsed, (string)null);
		});
		await UniTask.SwitchToMainThread();
		return result;
	}

	private static async UniTask<HttpStepResult> SendSingleRequestAsync(
		Uri uri,
		int maxBytes,
		int timeoutSeconds,
		string tooLargeLabel
	) {
		using UnityWebRequest req = UnityWebRequest.Get(uri);
		req.timeout = Math.Max(1, timeoutSeconds);
		// Follow redirects manually so every redirect target is re-validated against SSRF rules.
		req.redirectLimit = 0;

		UnityWebRequestAsyncOperation op = req.SendWebRequest();
		while (!op.isDone) {
			if (maxBytes > 0 && req.downloadedBytes > (ulong)maxBytes) {
				req.Abort();
				return HttpStepResult.Failure(FormatTooLargeMessage(tooLargeLabel, maxBytes));
			}
			await UniTask.Yield();
		}

		if (SafeHttpRedirectRunner.IsRedirectStatusCode(req.responseCode)) {
			string location = req.GetResponseHeader("Location");
			if (!string.IsNullOrWhiteSpace(location)) {
				return HttpStepResult.Redirect(location.Trim());
			}
		}

		if (req.result != UnityWebRequest.Result.Success) {
			return HttpStepResult.Failure($"Download failed: {req.error}");
		}

		byte[] raw = req.downloadHandler?.data;
		if (raw == null || raw.Length == 0) {
			return HttpStepResult.Failure("Empty response.");
		}
		if (maxBytes > 0 && raw.Length > maxBytes) {
			return HttpStepResult.Failure(FormatTooLargeMessage(tooLargeLabel, maxBytes));
		}

		return HttpStepResult.Success(raw);
	}

	private static string FormatTooLargeMessage(string label, int maxBytes) =>
		maxBytes >= 1024 * 1024
			? $"{label} too large (max {maxBytes / (1024 * 1024)} MB)."
			: $"{label} too large (max {Math.Max(1, maxBytes / 1024)} KB).";
}
