/* Copyright (c) 2026 Utopia Skye, LLC
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at https://mozilla.org/MPL/2.0/.
 */

using OpenMetaverse.StructuredData;
using osWebRtcVoice;

namespace WebRtcJanusService.Tests;

public class VoiceRequestAuthTests
{
    private const string Secret = "0123456789abcdef0123456789abcdef";

    [Test]
    public void Validate_RequiresMatchingIdentityAndSingleUseNonce()
    {
        OSDMap parameters = new()
        {
            ["request"] = new OSDMap { ["operation"] = "join" },
            ["userID"] = OSD.FromString(Guid.NewGuid().ToString()),
            ["scene"] = OSD.FromString(Guid.NewGuid().ToString())
        };

        Assert.That(VoiceRequestAuth.Sign(parameters, "voice_signaling_request", Secret), Is.True);
        Assert.That(VoiceRequestAuth.Validate(parameters, "voice_signaling_request", Secret), Is.True);
        Assert.That(VoiceRequestAuth.Validate(parameters, "voice_signaling_request", Secret), Is.False);
    }

    [Test]
    public void Validate_RejectsIdentityTampering()
    {
        OSDMap parameters = new()
        {
            ["request"] = new OSDMap { ["operation"] = "join" },
            ["userID"] = OSD.FromString(Guid.NewGuid().ToString()),
            ["scene"] = OSD.FromString(Guid.NewGuid().ToString())
        };
        Assert.That(VoiceRequestAuth.Sign(parameters, "voice_signaling_request", Secret), Is.True);

        parameters["userID"] = OSD.FromString(Guid.NewGuid().ToString());

        Assert.That(VoiceRequestAuth.Validate(parameters, "voice_signaling_request", Secret), Is.False);
    }
}
