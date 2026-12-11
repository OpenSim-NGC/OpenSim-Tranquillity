<!--
  Copyright (c) 2026 Legion Builds

  This Source Code Form is subject to the terms of the Mozilla Public
  License, v. 2.0. If a copy of the MPL was not distributed with this
  file, You can obtain one at https://mozilla.org/MPL/2.0/.
-->

# joltc - the Jolt module's native

The Jolt physics module (`Source/OpenSim.Region.PhysicsModules.Jolt`) runs on joltc, the C API over
Jolt Physics that JoltPhysicsSharp binds to. It uses the stock joltc of the `JoltPhysics.Native`
package that JoltPhysicsSharp 2.30.0 depends on, on Windows x64 and Linux x64. A build puts the
package's files in the output under `runtimes/<rid>/native/`, and the module checks the file's hash
against its record (`JoltNative.Known`) before loading it.

All regions in a process share one job pool on this recorded native, and `[Jolt] JobPools` above
1 is reduced to one pool at start with a warning. JoltPhysicsSharp 2.30 requires a caller-owned
`TempAllocator`; the backend creates one per region and serializes all uses of that allocator.
The stock native remains on one pool until concurrent updates across pools have been validated.

## Files

| File | What |
|---|---|
| `Source/OpenSim.Region.PhysicsModules.Jolt.Backend/JoltNative.cs` | Picks the file for the running platform, checks its hash against the table below and loads it |
| `Source/OpenSim.Region.PhysicsModules.Jolt.Backend/JoltNative.targets` | Keeps the package's unused files (`joltc_double.dll`, Android) out of an application's output |
| `Source/OpenSim.Region.PhysicsModules.Jolt.Backend/assert-joltc-native.ps1` | Checks that an output or publish directory holds recorded joltc builds under `runtimes/<rid>/native/` and no other joltc |

The `JoltPhysics.Native` package reaches every application that carries the module (the region
server, the Jolt tests, the Jolt harness) through the backend's package reference. A build with
no runtime identifier puts each platform's file under `runtimes/<rid>/native/` (macOS:
`runtimes/osx/native/`, one file for both architectures); a build or publish for one runtime
identifier puts that platform's file beside the application's assemblies. At start the module
loads the file for the platform it runs on (`JoltNative`), from `runtimes/` first, so a portable
build works on each supported platform.

## The stock files

The files of the `JoltPhysics.Native` package the projects use, read from the package. All are
recorded as not safe for more than one job pool. This project's tests and harness run on win-x64
and linux-x64; the other platforms are recorded but not tested here, and the module logs a notice
saying so when it starts on one. `JoltNativePackageTests` reads the restored package and fails
when its files differ from this record, for example after a version bump, listing what to check
before the new hashes are recorded.

| Package | File | SHA-256 |
|---|---|---|
| `JoltPhysics.Native 1.4.0` | `win-x64/joltc.dll` | `4d91d2e3ed8dee0a9bf9b57004e546a41ee332a44eb5c07f680f6035d8d9ba60` |
| `JoltPhysics.Native 1.4.0` | `linux-x64/libjoltc.so` | `5844245f763742c6ce106a4a177976f9bba10c3a4f401db1fb38accc82763fad` |
| `JoltPhysics.Native 1.4.0` | `win-arm64/joltc.dll` | `03096e7dd1f721e05ef875fe81d60e516ad20ddb784d61ab2f8d5885d9bb920b` |
| `JoltPhysics.Native 1.4.0` | `linux-arm64/libjoltc.so` | `313841565c291923f8327815dda31bf6e3216170c75956bbe41ae3ffd0c84df5` |
| `JoltPhysics.Native 1.4.0` | `osx/libjoltc.dylib` | `6ca66716331264258c86f4eadb8a5675cba3f0a7d8bd9d4a474f3e992d09ae74` |

## Check a file

Against the table above:

```
sha256sum joltc.dll
```

PowerShell: `Get-FileHash joltc.dll -Algorithm SHA256`.

The module loads a file with another hash only with `[Jolt] AllowUnrecordedNative = true`, and runs
one job pool on it, since it cannot tell from the hash that the file has an allocator per physics
system.

## Licences

- joltc: MIT, Copyright (c) Amer Koleci and Contributors. `ThirdPartyLicenses/joltc.txt`.
- Jolt Physics (compiled into the native): MIT, Copyright 2021 Jorrit Rouwe.
  `ThirdPartyLicenses/JoltPhysics.txt`.
- JoltPhysicsSharp, the managed binding: MIT, Copyright (c) Amer Koleci and Contributors.
  `ThirdPartyLicenses/JoltPhysicsSharp.txt`.
