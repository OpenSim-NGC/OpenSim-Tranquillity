/* Copyright (c) 2026 Covey Stores
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using Nini.Config;
using OpenSim.Framework;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Region.ScriptEngine.Shared.Api;
using OpenSim.Tests.Common;

namespace OpenSim.Region.ScriptEngine.Shared.Tests
{
    /// <summary>
    /// llHMAC encoding on YEngine. Second Life returns the HMAC Base64-encoded (wiki llHMAC). YEngine has always
    /// returned lowercase hex and OpenSim content relies on that, so hex stays the default; [LL-Functions]
    /// SecondLifeHmac = true gives Base64, for a region whose scripts are written for Second Life.
    /// </summary>
    // Expected values are the RFC 2104 HMACs of the classic "quick brown fox" message under the key "key".
    public class LSL_ApiHmacTests : OpenSimTestCase
    {
        private const string Message = "The quick brown fox jumps over the lazy dog";

        private LSL_Api m_lslApi = null!;

        private void Setup(bool secondLifeHmac)
        {
            IConfigSource config = new IniConfigSource();
            config.AddConfig("XEngine").Set("Enabled", "true");
            if (secondLifeHmac) config.AddConfig("LL-Functions").Set("SecondLifeHmac", "true");
            Scene scene = new SceneHelpers().SetupScene();
            SceneObjectPart part = SceneHelpers.AddSceneObject(scene).RootPart;
            var engine = new MockScriptEngine();
            engine.Initialise(config);
            engine.AddRegion(scene);

            m_lslApi = new LSL_Api();
            m_lslApi.Initialize(engine, part, new TaskInventoryItem());
        }

        [Theory]
        [InlineData("sha256", "97yD9DBThCSxMpjmqm+xQ+9NWaFJRhdZl0edvC0aPNg=")]
        [InlineData("sha224", "iP+LVGddObj3IyLmX/lFxS2WN5mIraJWOXR+aQ==")]
        [InlineData("sha1", "3nybhbi3iqa8ino29wqQcBydtNk=")]
        [InlineData("md5", "gAcHE0Y+d0m5DC3CSRHidQ==")]
        public void LlHMAC_WithSecondLifeHmac_ReturnsBase64Hmac(string algorithm, string expected)
        {
            TestHelpers.InMethod();
            Setup(secondLifeHmac: true);

            string hmac = m_lslApi.llHMAC("key", Message, algorithm);

            Assert.Equal(expected, hmac);
        }

        [Theory]
        [InlineData("sha256", "f7bc83f430538424b13298e6aa6fb143ef4d59a14946175997479dbc2d1a3cd8")]
        [InlineData("sha224", "88ff8b54675d39b8f72322e65ff945c52d96379988ada25639747e69")]
        [InlineData("sha1", "de7c9b85b8b78aa6bc8a7a36f70a90701c9db4d9")]
        [InlineData("md5", "80070713463e7749b90c2dc24911e275")]
        public void LlHMAC_ByDefault_ReturnsLowercaseHex(string algorithm, string expected)
        {
            TestHelpers.InMethod();
            Setup(secondLifeHmac: false);

            string hmac = m_lslApi.llHMAC("key", Message, algorithm);

            Assert.Equal(expected, hmac);
        }

        /// <summary>
        /// RFC 2104: a key longer than the hash's 64-byte block is hashed first. The expected values are from Python's hmac.
        /// </summary>
        [Theory]
        [InlineData("sha224", 64, "76eee2b8788707facd37a85c8c487e3e16b16b6f441a5d63a5271c2d")]
        [InlineData("sha224", 65, "dbe7757c47ed8fc5b0aed3aa97a5f006eaa928d002be36738ed35cbf")]
        [InlineData("sha224", 131, "d2a5a17d131776cd9eb67705eef6662e0de83d72c84c4abe5553a851")]
        [InlineData("sha256", 131, "bd41b9de45f1d6c37e47d8a7ac6dcb1473df814c12d7b211310228a7de9cd501")]
        public void LlHMAC_WithAKeyOfABlockOrLonger_FollowsRfc2104(string algorithm, int keyLength, string expected)
        {
            TestHelpers.InMethod();
            Setup(secondLifeHmac: false);

            string hmac = m_lslApi.llHMAC(new string('k', keyLength), Message, algorithm);

            Assert.Equal(expected, hmac);
        }
    }
}
