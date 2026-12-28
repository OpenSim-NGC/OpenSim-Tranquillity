/*
 * Copyright (c) 2026, Tranquillity - OpenSimulator NGC
 * Utopia Skye LLC
 *
 * This Source Code Form is subject to the terms of the
 * Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed
 * with this file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */

namespace OpenSim.Region.CoreModules.Tests.Physics;

/// <summary>Low steps in BulletSim.</summary>
public class BulletSimAvatarStepTests() : AvatarStepTests(AvatarPhysicsWorld.Bullet);
