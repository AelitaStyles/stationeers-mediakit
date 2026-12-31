// Copyright (c) 2026 Aelita Styles
// SPDX-License-Identifier: MIT

using System;
using System.Threading.Tasks;

namespace Stationeers.MediaKit;

/// <summary>Single HTTP fetch step returned by an underlying transport to <see cref="SafeHttpRedirectRunner"/>.</summary>
public readonly struct HttpStepResult {
	/// <summary><c>true</c> when the request completed with a non-empty payload.</summary>
	public bool Ok { get; }

	/// <summary>Downloaded raw bytes when <see cref="Ok"/> is <c>true</c>.</summary>
	public byte[] Bytes { get; }

	/// <summary>User-facing error message when the step failed.</summary>
	public string Error { get; }

	/// <summary>Raw <c>Location</c> header value when the server responded with a 3xx redirect.</summary>
	public string RedirectLocation { get; }

	/// <summary>Creates an HTTP step result.</summary>
	public HttpStepResult(bool ok, byte[] bytes, string error, string redirectLocation) {
		Ok = ok;
		Bytes = bytes;
		Error = error;
		RedirectLocation = redirectLocation;
	}

	/// <summary>Creates a successful payload step.</summary>
	public static HttpStepResult Success(byte[] bytes) => new(true, bytes, null, null);

	/// <summary>Creates a failed step with <paramref name="error"/>.</summary>
	public static HttpStepResult Failure(string error) => new(false, null, error, null);

	/// <summary>Creates a redirect step targeting <paramref name="location"/>.</summary>
	public static HttpStepResult Redirect(string location) => new(false, null, null, location);
}

/// <summary>Final outcome of a validated HTTP download.</summary>
public readonly struct SafeDownloadResult {
	/// <summary><c>true</c> when the download succeeded.</summary>
	public bool Ok { get; }

	/// <summary>Downloaded bytes when <see cref="Ok"/> is <c>true</c>.</summary>
	public byte[] Bytes { get; }

	/// <summary>User-facing error message when <see cref="Ok"/> is <c>false</c>.</summary>
	public string Error { get; }

	/// <summary>Creates a download outcome.</summary>
	public SafeDownloadResult(bool ok, byte[] bytes, string error) {
		Ok = ok;
		Bytes = bytes;
		Error = error;
	}
}

/// <summary>
/// Pure C# SSRF-revalidating HTTP redirect loop reusable by both Unity <c>UnityWebRequest</c>
/// transports and unit tests.
/// </summary>
public static class SafeHttpRedirectRunner {
	/// <summary>Default maximum number of redirect hops permitted per download.</summary>
	public const int DefaultMaxRedirects = 3;

	/// <summary>Returns <c>true</c> for HTTP 301, 302, 303, 307, and 308 redirect status codes.</summary>
	public static bool IsRedirectStatusCode(long statusCode) =>
		statusCode is 301 or 302 or 303 or 307 or 308;

	/// <summary>
	/// Executes <paramref name="sendStep"/> while validating the initial URL and every redirect target
	/// through <paramref name="validateUrl"/>.
	/// </summary>
	public static async Task<SafeDownloadResult> ExecuteAsync(
		string initialUrl,
		Func<string, Task<(bool valid, Uri uri, string error)>> validateUrl,
		Func<Uri, Task<HttpStepResult>> sendStep,
		int maxRedirects = DefaultMaxRedirects
	) {
		string currentUrl = initialUrl;
		int limit = Math.Max(0, maxRedirects);

		for (int hop = 0; hop <= limit; hop++) {
			var (valid, uri, validationErr) = await validateUrl(currentUrl).ConfigureAwait(false);
			if (!valid || uri == null) {
				return new SafeDownloadResult(false, null, validationErr ?? "Invalid URL.");
			}

			HttpStepResult step = await sendStep(uri).ConfigureAwait(false);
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
}
