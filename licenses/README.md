# Bundled license and notice texts

The main human-readable attribution list is
[`THIRD-PARTY-NOTICES.txt`](../THIRD-PARTY-NOTICES.txt). Its longer license
and upstream notice texts are also kept here as individual files so they are
easy to inspect and ship beside the application.

| File | Applies to |
|---|---|
| `Apache-2.0.txt` | SixLabors.ImageSharp 2.1.9, ManySpeech.AliParaformerAsr 1.1.9, ManySpeech.SpeechFeatures 1.1.7 |
| `GPL-2.0.txt` | libmpv / mpv v0.41.0-744-g304426c39 bundled as `libmpv-2.dll` (GPL-2.0-or-later) |
| `ONNX-Runtime-1.22.1-ThirdPartyNotices.txt` | Microsoft.ML.OnnxRuntime 1.22.1 and its managed/native packages |
| `dotnet-runtime-8.0.29-LICENSE.txt` | Microsoft .NET 8.0.29 self-contained runtime |
| `dotnet-runtime-8.0.29-THIRD-PARTY-NOTICES.TXT` | Microsoft .NET 8.0.29 runtime components |
| `Microsoft.Extensions-10.0.2-THIRD-PARTY-NOTICES.TXT` | Microsoft.Extensions.DependencyInjection.Abstractions, Microsoft.Extensions.Logging.Abstractions, and System.Diagnostics.DiagnosticSource 10.0.2 |
| `System.Numerics.Tensors-9.0.0-THIRD-PARTY-NOTICES.TXT` | System.Numerics.Tensors 9.0.0 |

The upstream ONNX Runtime, .NET runtime, and Microsoft.Extensions notices are
copied verbatim from the NuGet packages restored for this build. The GPLv2
text is the canonical text published by the Free Software Foundation. The
Apache-2.0 text comes from the ManySpeech package license.

When updating a runtime dependency, check its actual published files instead
of copying every entry from the restore graph: framework packs can replace
older package assemblies in a self-contained publish. Keep the attribution
list and these copies in sync with the shipped binaries.
