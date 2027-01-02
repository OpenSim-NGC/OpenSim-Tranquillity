# Notices

Tranquillity is derived from [OpenSimulator](http://opensimulator.org/). Its licensing is set out in
[LICENSE.txt](LICENSE.txt); this file summarises it and lists the third-party licence texts kept in
[ThirdPartyLicenses/](ThirdPartyLicenses/). The licence text in each file, and in each source file's header, is
what applies; this summary does not replace it.

## Tranquillity's own code

- **Code from OpenSimulator** is copyright the OpenSimulator contributors ([Docs/CONTRIBUTORS.txt](Docs/CONTRIBUTORS.txt))
  under the BSD three-clause licence in [LICENSE.txt](LICENSE.txt). Files derived from it keep that header.
- **New files and substantive changes** in Tranquillity are licensed under the
  [Mozilla Public License 2.0](https://mozilla.org/MPL/2.0/), copyright their contributors as each file's header
  states.
- **Addons** under [Addons/](Addons/) are copyright their authors; see the files and the addon's own licence.

## Third-party code and material

The licence texts below are in [ThirdPartyLicenses/](ThirdPartyLicenses/). The "Terms" column is a short guide to
each text.

| Component | Terms | Licence file |
| --- | --- | --- |
| Aurora-Sim | BSD | `Aurora-Sim.txt` |
| BclExtras | Microsoft Public License | `BclExtras.txt` |
| Bullet physics | zlib | `BulletLicense.txt` |
| Bullet for XNA (ModifiedBulletX) | zlib | `Bullet for Xna (ModifiedBulletX).txt` |
| BulletXNA | zlib | `Bullet-XNA.txt` |
| C5 collections | MIT | `C5.txt` |
| CircularBuffer | BSD | `CircularBuffer.txt` |
| ConvexDecompositionDotNet | MIT | `ConvexDecompositionDotNet.txt` |
| Compiler tools in C# (LSL compiler generator) | Permission of the author, with attribution | `CSCompilerTools.txt` |
| CSJ2K (JPEG 2000) | JJ2000 licence | `CSJ2K.txt` |
| C# Webserver | Apache 2.0 | `C# Webserver.txt` |
| Default terrain and viewer artwork | Creative Commons BY-SA 3.0 | `DefaultTerrain.txt`, `SecondLifeViewer-LICENSE-logos.txt` |
| DotNetOpenId | BSD | `DotNetOpenid.txt` |
| DotNetZip and its zlib and bzip2 parts | Microsoft Public License; zlib; BSD | `DotNetZip.txt`, `DotNetZip-zlib.txt`, `DotNetZip-bzip2.txt` |
| Google Protocol Buffers | BSD | `GoogleProtoBuffer.txt` |
| GTCache | Mozilla Public License | `GTCache.txt` |
| Halcyon | BSD | `Halcyon.txt` |
| SharpZipLib | GPL with linking exception | `ICSharpCode.SharpZipLib.license.txt` |
| RunningStat (John D. Cook) | Free use, as the author states | `JohnDCook-RunningStat.txt` |
| Jolt Physics | MIT | `JoltPhysics.txt` |
| joltc | MIT | `joltc.txt` |
| JoltPhysicsSharp | MIT | `JoltPhysicsSharp.txt` |
| libsecondlife / libopenmetaverse | BSD | `libsl.txt` |
| log4net | Apache 2.0 | `log4net` |
| LSL definitions | MIT | `lsl-definitions.txt` |
| Lua | MIT | `Lua.txt` |
| Luau | MIT | `Luau.txt` |
| Microsoft reference source | MIT | `Microsoft-referencesource.txt` |
| Mono.Addins | MIT | `MonoAddins.txt` |
| Mono.Xna (MonoXnaCompactMaths) | MIT | `Mono.Xna (MonoXnaCompactMaths).txt` |
| MXP | Apache 2.0 | `MXP.txt` |
| MySQL client | GPL 2.0 with the FLOSS exception | `MySQL.txt` |
| Nini | MIT | `Nini.txt` |
| Npgsql | PostgreSQL licence | `Npgsql.txt` |
| ODE | BSD | `ODE.txt` |
| OpenJPEG | BSD | `OpenJpeg.txt` |
| Phlox (InWorldz) | Apache 2.0 | `Phlox.txt` |
| protobuf-net | BSD | `Protobuf-net.txt` |
| Prototype JavaScript framework | MIT | `Prototype.txt` |
| Second Life viewer source | LGPL 2.1 | `SecondLifeViewer-LICENSE-source.txt`, `SecondLifeViewer-LGPL-2.1.txt` |
| SLua runtime (`slua_shim` native libraries) and everything linked into them | MIT, Apache 2.0, BSD 3-clause, public domain; GPL 3.0 with the Bison exception for one generated parser | `SLua.txt` |
| SmartThreadPool | Microsoft Public License | `SmartThreadPool.txt` |
| xUnit.net v3 | Apache 2.0; copyright .NET Foundation | `Phlox.txt` (shared Apache 2.0 licence text) |
| XML-RPC.NET | MIT | `XML-RPC.NET.txt` |
| XmlRpcCore (NuGet), derived from XmlRpcCS | BSD 3-clause; copyright Nicholas Christopher and Sjofn LLC | `XmlRpcCore.txt` |
| zlib | zlib | `zlib.txt` |

NuGet packages restored at build time carry their own licences, which are listed in each package.

## Adding third-party code

Code or material copied from another project keeps its copyright notice and licence. Add the licence text to
[ThirdPartyLicenses/](ThirdPartyLicenses/) and a row to the table above in the same pull request. Only add material
whose licence allows it to be distributed with Tranquillity under the terms above.
