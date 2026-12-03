# Third-party notices

Steam MCP's own code is LGPL-2.1-only. The separately loaded libraries that ship
in its .NET Tool and application image retain their respective licenses.

- **SteamKit2 3.5.0** is copyright its contributors and distributed under
  LGPL-2.1-only. The corresponding unmodified source is available from the
  [SteamKit2 3.5.0 release](https://github.com/SteamRE/SteamKit/releases/tag/3.5.0).
  The license text and upstream notices are under `licenses/` in distributions.
  SteamKit2 is shipped as a separate DLL, not statically linked or bundled into a
  single file. You may replace it with an interface-compatible build.
- **ModelContextProtocol** (including Core and AspNetCore) is
  [Apache-2.0](https://github.com/modelcontextprotocol/csharp-sdk/blob/v2.4.0/LICENSE).
- **Spectre.Console** (including Ansi) and **Spectre.Console.Cli** are MIT-licensed.
  See the [Console](https://github.com/spectreconsole/spectre.console) and
  [CLI](https://github.com/spectreconsole/spectre.console.cli) upstream notices.
- **Net.Codecrete.QrCodeGenerator** is MIT-licensed; see the
  [upstream source and notices](https://github.com/manuelbl/QrCodeGenerator).
- **protobuf-net** and **protobuf-net.Core** are
  [Apache-2.0](https://github.com/protobuf-net/protobuf-net/blob/main/Licence.txt).
- **Microsoft.Extensions.AI.Abstractions**, **System.IO.Hashing** and **ZstdSharp.Port**
  are MIT-licensed. See [Microsoft.Extensions](https://github.com/dotnet/extensions),
  [.NET runtime](https://github.com/dotnet/runtime), and
  [ZstdSharp](https://github.com/oleg-st/ZstdSharp) for source and notices.

Exact transitive dependency versions are tracked in [packages.lock.json](packages.lock.json).
