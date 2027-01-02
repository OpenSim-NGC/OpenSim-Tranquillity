/* Copyright (c) 2026 Covey Stores
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using Nini.Config;
using Xunit;

namespace InWorldz.Phlox.Tests;

/// <summary>
/// With [LL-Functions] SecondLifeHash, llHash and llComputeHash give Second Life's values; without it llHash and md5_sha1
/// keep the values Phlox has always given. In Second Life llHash is SDBM over the characters as llOrd numbers them
/// (https://wiki.secondlife.com/wiki/LlHash). llComputeHash knows md5, md5_sha1, sha1, sha224, sha256, sha384 and sha512
/// (https://wiki.secondlife.com/wiki/LlComputeHash); md5_sha1 is OpenSSL's digest of that name, the MD5 followed by the
/// SHA-1. The expected values were computed outside this code base (Python hashlib and the wiki's formula).
/// </summary>
public class HashValueTests
{
    private static void SecondLifeHash(IConfigSource config) => LlFunctions(config).Set("SecondLifeHash", true);

    private static IConfig LlFunctions(IConfigSource config) => config.Configs["LL-Functions"] ?? config.AddConfig("LL-Functions");

    [Theory]
    [InlineData("", 0)]
    [InlineData("a", 177670)]
    [InlineData("hello", 261238937)]
    public void LlHash_WithoutTheSetting_IsDjb2(string text, int expected)
    {
        using var r = new ApiCallRig();

        Assert.Equal(expected, r.Api.llHash(text));
    }

    [Fact]
    public void LlComputeHash_Md5Sha1WithoutTheSetting_IsTheSha1OfTheMd5sHex()
    {
        using var r = new ApiCallRig();

        Assert.Equal("0f869632dedf073cb0587e8dfa43ec94c872abfc", r.Api.llComputeHash("hello", "md5_sha1"));
    }

    [Fact]
    public void LlComputeHash_Sha224WithoutTheSetting_IsKnown()
    {
        using var r = new ApiCallRig();

        Assert.Equal("ea09ae9cc6768c50fcee903ed054556e5bfc8347907f12598aa24193", r.Api.llComputeHash("hello", "sha224"));
    }

    [Theory]
    [InlineData("", 0)]
    [InlineData("a", 97)]
    [InlineData("hello", 684824882)]
    [InlineData("The quick brown fox jumps over the lazy dog", -1935183501)]
    [InlineData("\u00e9\u20ac", 15292931)]
    [InlineData("\U0001F600!", -159675871)]
    public void LlHash_WithTheSetting_IsSdbm(string text, int expected)
    {
        using var r = new ApiCallRig(SecondLifeHash);

        Assert.Equal(expected, r.Api.llHash(text));
    }

    [Theory]
    [InlineData("md5", "5d41402abc4b2a76b9719d911017c592")]
    [InlineData("sha1", "aaf4c61ddcc5e8a2dabede0f3b482cd9aea9434d")]
    [InlineData("md5_sha1", "5d41402abc4b2a76b9719d911017c592aaf4c61ddcc5e8a2dabede0f3b482cd9aea9434d")]
    [InlineData("sha224", "ea09ae9cc6768c50fcee903ed054556e5bfc8347907f12598aa24193")]
    [InlineData("sha256", "2cf24dba5fb0a30e26e83b2ac5b9e29e1b161e5c1fa7425e73043362938b9824")]
    public void LlComputeHash_KnownAlgorithm_IsItsLowercaseHex(string algorithm, string expected)
    {
        using var r = new ApiCallRig(SecondLifeHash);

        Assert.Equal(expected, r.Api.llComputeHash("hello", algorithm));
        Assert.Empty(r.Errors);
    }
}
