// Copyright (c) 2026 Aelita Styles
// SPDX-License-Identifier: MIT

using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Threading.Tasks;
using Xunit;

namespace Stationeers.MediaKit.Tests;

public sealed class MediaKitTests {
	[Theory]
	[InlineData("http://[::]/stream")]
	[InlineData("http://[::1]/stream")]
	[InlineData("http://localhost./stream")]
	[InlineData("http://sub.localhost/stream")]
	[InlineData("http://224.0.0.1/stream")]
	[InlineData("http://[ff02::1]/stream")]
	[InlineData("http://127.0.0.1/stream")]
	[InlineData("http://10.0.0.1/stream")]
	[InlineData("http://[::ffff:192.168.1.5]/stream")]
	[InlineData("http://[fec0::1]/stream")]
	[InlineData("http://[::127.0.0.1]/stream")]
	[InlineData("http://[::10.0.0.1]/stream")]
	public void PublicUrlValidator_BlocksSsrfAndLocalBypasses(string url) {
		Assert.False(PublicUrlValidator.TryValidateUrl(url, null, null, out _, out _));
	}

	[Fact]
	public void PublicUrlValidator_BlocksTrailingDotAgainstDenylist() {
		Assert.False(PublicUrlValidator.TryValidateUrl("https://evil.example.com./audio.mp3", null, "example.com", out _, out _));
		Assert.True(PublicUrlValidator.TryValidateUrl("https://radio.example.org/stream", "example.org", null, out _, out _));
	}

	[Fact]
	public void IpAddressHelper_StripsPortsAndBracketsCleanly() {
		Assert.Equal("203.0.113.5", IpAddressHelper.StripOptionalPort("203.0.113.5:27015"));
		Assert.Equal("2001:db8::1", IpAddressHelper.StripOptionalPort("[2001:db8::1]:27015"));
		Assert.Equal("2001:db8::1", IpAddressHelper.StripBrackets("[2001:db8::1]"));
		Assert.False(IpAddressHelper.TryParseStrictIp("76561198000000001", out _));
		Assert.True(IpAddressHelper.TryParseStrictIp("::ffff:203.0.113.5", out IPAddress unwrapped));
		Assert.Equal(IPAddress.Parse("203.0.113.5"), unwrapped);
	}

	[Fact]
	public void ClientAccessList_MatchesIpv4MappedIpv6AddressesAndCidrs() {
		ClientAccessList list = new();
		Assert.True(list.AddEntry("192.168.1.5"));
		Assert.True(list.AddEntry("10.20.0.0/16"));
		Assert.True(list.AddEntry("::ffff:172.16.4.0/120"));

		Assert.True(list.Matches(0, IPAddress.Parse("::ffff:192.168.1.5")));
		Assert.True(list.Matches(0, IPAddress.Parse("::ffff:10.20.42.9")));
		Assert.True(list.Matches(0, IPAddress.Parse("172.16.4.99")));
		Assert.False(list.Matches(0, IPAddress.Parse("::ffff:172.16.5.1")));
	}

	[Fact]
	public void ClientAccessList_LoadsBothUploadAccessListAndLegacyClientAccessListXml() {
		string tempDir = Path.Combine(Path.GetTempPath(), "mediakit-acl-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(tempDir);
		try {
			// 1. Canonical <UploadAccessList> schema (Signage format)
			string canonicalPath = Path.Combine(tempDir, "signage-blacklist.xml");
			ClientAccessList original = new();
			Assert.True(original.AddClientId(76561198000000099UL, "Charlie"));
			Assert.True(original.AddIp(IPAddress.Parse("198.51.100.77"), "Charlie"));
			Assert.True(original.AddCidr("10.10.0.5/16"));
			Assert.True(original.Save(canonicalPath));

			string xml = File.ReadAllText(canonicalPath);
			Assert.Contains("<UploadAccessList", xml);

			ClientAccessList reloadedCanonical = new();
			Assert.True(reloadedCanonical.Load(canonicalPath));
			Assert.Equal(3, reloadedCanonical.GetEntriesSnapshot().Count);
			Assert.True(reloadedCanonical.Matches(76561198000000099UL, null));
			Assert.True(reloadedCanonical.Matches(0UL, IPAddress.Parse("198.51.100.77")));
			Assert.True(reloadedCanonical.Matches(0UL, IPAddress.Parse("10.10.42.5")));
			Assert.Equal("Charlie", reloadedCanonical.GetEntriesSnapshot()[0].Username);

			// 2. Legacy <ClientAccessList> schema (Cozy Living format)
			string legacyPath = Path.Combine(tempDir, "cozy-radio-blacklist.xml");
			File.WriteAllText(
				legacyPath,
				"<?xml version=\"1.0\" encoding=\"utf-8\"?>\n"
				+ "<ClientAccessList>\n"
				+ "  <SteamIds><Id>76561198000000123</Id></SteamIds>\n"
				+ "  <IpRanges><Range>203.0.113.10</Range><Range>192.168.10.129/26</Range></IpRanges>\n"
				+ "</ClientAccessList>\n"
			);

			ClientAccessList reloadedLegacy = new();
			Assert.True(reloadedLegacy.Load(legacyPath));
			Assert.Equal(3, reloadedLegacy.GetEntriesSnapshot().Count);
			Assert.True(reloadedLegacy.Matches(76561198000000123UL, null));
			Assert.True(reloadedLegacy.Matches(0UL, IPAddress.Parse("203.0.113.10")));
			Assert.True(reloadedLegacy.Matches(0UL, IPAddress.Parse("192.168.10.191")));
			Assert.False(reloadedLegacy.Matches(0UL, IPAddress.Parse("192.168.10.192")));

			// Re-saving legacy list upgrades cleanly and stays loadable.
			Assert.True(reloadedLegacy.Save(legacyPath));
			ClientAccessList postMigration = new();
			Assert.True(postMigration.Load(legacyPath));
			Assert.Equal(3, postMigration.GetEntriesSnapshot().Count);
			Assert.True(postMigration.Matches(76561198000000123UL, null));
		} finally {
			if (Directory.Exists(tempDir)) {
				Directory.Delete(tempDir, recursive: true);
			}
		}
	}

	[Fact]
	public void ContentAddressedDiskCache_WritesReadsAndEvictsLru() {
		string tempDir = Path.Combine(Path.GetTempPath(), "mediakit-cache-" + Guid.NewGuid().ToString("N"));
		try {
			ContentAddressedDiskCache cache = new(() => tempDir, useAccessTimeForLru: false);
			byte[] a = new byte[128];
			byte[] b = new byte[128];
			byte[] c = new byte[128];
			a[0] = 1;
			b[0] = 2;
			c[0] = 3;

			string hashA = ContentAddressedDiskCache.ComputeSha256Hex(a);
			string hashB = ContentAddressedDiskCache.ComputeSha256Hex(b);
			string hashC = ContentAddressedDiskCache.ComputeSha256Hex(c);
			string[] exts = { ".bin" };

			Assert.True(cache.TryWriteBlob(hashA, ".bin", a, 260, exts, out string pathA, out _));
			File.SetLastWriteTimeUtc(pathA, DateTime.UtcNow.AddMinutes(-10));

			Assert.True(cache.TryWriteBlob(hashB, ".bin", b, 260, exts, out string pathB, out _));
			File.SetLastWriteTimeUtc(pathB, DateTime.UtcNow.AddMinutes(-5));

			var evicted = new List<string>();
			Assert.True(cache.TryWriteBlob(hashC, ".bin", c, 260, exts, out _, out _, h => evicted.Add(h)));

			Assert.Contains(hashA, evicted);
			Assert.False(cache.HasBlob(hashA, ".bin"));
			Assert.True(cache.HasBlob(hashB, ".bin"));
			Assert.True(cache.HasBlob(hashC, ".bin"));

			Assert.True(cache.TryReadBlob(hashC, ".bin", out byte[] readBack));
			Assert.Equal(c, readBack);
		} finally {
			if (Directory.Exists(tempDir)) {
				Directory.Delete(tempDir, recursive: true);
			}
		}
	}

	[Fact]
	public async Task SafeHttpRedirectRunner_RevalidatesEveryHopAndBlocksSsrfRedirect() {
		var visited = new List<string>();
		SafeDownloadResult blocked = await SafeHttpRedirectRunner.ExecuteAsync(
			"https://cdn.example.org/start.png",
			url => {
				bool ok = PublicUrlValidator.TryValidateImportUrl(url, out Uri uri, out string err, resolveDns: false);
				return Task.FromResult((ok, uri, err));
			},
			uri => {
				visited.Add(uri.AbsoluteUri);
				return Task.FromResult(HttpStepResult.Redirect("http://127.0.0.1/secret"));
			}
		);

		Assert.False(blocked.Ok);
		Assert.Single(visited);
		Assert.Contains("Local or private", blocked.Error);
	}

	[Fact]
	public async Task SafeHttpRedirectRunner_EnforcesMaxRedirectsAndFollowsValidHop() {
		SafeDownloadResult okResult = await SafeHttpRedirectRunner.ExecuteAsync(
			"https://cdn.example.org/a",
			url => {
				bool ok = PublicUrlValidator.TryValidateImportUrl(url, out Uri uri, out string err, resolveDns: false);
				return Task.FromResult((ok, uri, err));
			},
			uri => uri.AbsolutePath == "/a"
				? Task.FromResult(HttpStepResult.Redirect("/b"))
				: Task.FromResult(HttpStepResult.Success(new byte[] { 1, 2, 3 }))
		);

		Assert.True(okResult.Ok);
		Assert.Equal(new byte[] { 1, 2, 3 }, okResult.Bytes);

		SafeDownloadResult tooMany = await SafeHttpRedirectRunner.ExecuteAsync(
			"https://cdn.example.org/loop",
			url => {
				bool ok = PublicUrlValidator.TryValidateImportUrl(url, out Uri uri, out string err, resolveDns: false);
				return Task.FromResult((ok, uri, err));
			},
			_ => Task.FromResult(HttpStepResult.Redirect("https://cdn.example.org/loop")),
			maxRedirects: 2
		);

		Assert.False(tooMany.Ok);
		Assert.Equal("Too many redirects.", tooMany.Error);
	}

	[Fact]
	public void PcmRingBuffer_SharedStereoBlockKeepsMultipleSpeakersInExactLockstep() {
		PcmRingBuffer ring = new(capacitySamples: 8192, initialLeadSamples: 2048);
		float[] input = new float[4096];
		for (int i = 0; i < input.Length; i++) {
			input[i] = i * 0.0001f;
		}
		ring.Write(input, 0, input.Length);

		int voiceA = 0;
		int voiceB = 0;
		float[] outA = new float[512];
		float[] outB = new float[512];
		ring.ReadSharedStereoBlock(ref voiceA, outA, 2);
		ring.ReadSharedStereoBlock(ref voiceB, outB, 2);

		Assert.Equal(voiceA, voiceB);
		Assert.Equal(outA, outB);
	}
}
