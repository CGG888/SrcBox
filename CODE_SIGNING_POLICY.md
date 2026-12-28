# SrcBox Code Signing Policy

## Free code signing

Free code signing provided by [SignPath.io](https://about.signpath.io), certificate by [SignPath Foundation](https://signpath.org).

## Signed software

Only the following Windows executables produced by this project are submitted
for signing:

- `SrcBox.exe` — the SrcBox application built from this repository;
- `SrcBox_Setup_v*.exe` — the SrcBox installer built from the same source and
  version.

SignPath test certificates are used only for integration testing and are never
presented as official release signatures. Official releases use the
Foundation-approved production signing policy and production certificate.

Third-party components (for example `libmpv-2.dll`) remain under their own
licenses and are not signed as SrcBox software. They may be bundled inside the
installer as dependencies required for SrcBox to work. SrcBox does not sign
other people's software or unrelated upstream binaries.

## Project roles and members

| Role | Member | Responsibilities |
|---|---|---|
| Author | CGG888 (Chao Luo) | Maintains the source code and has write access; authors may modify source without additional review. |
| Reviewer | CGG888 (Chao Luo) | Reviews pull requests from external contributors before merge. External contributors do not have approval rights. |
| Approver | CGG888 (Chao Luo) | Manually reviews and approves each production signing request before a production signature is released. |

All project members with access to the repository or the SignPath organization
are required to enable multi-factor authentication on both GitHub and SignPath.

## Build and approval process

1. Official artifacts are built by GitHub Actions from the
   [CGG888/SrcBox](https://github.com/CGG888/SrcBox) repository on
   GitHub-hosted runners, using the project's SignPath GitHub App integration.
2. The build verifies the PE metadata of both executables before uploading
   anything to SignPath. The two SignPath artifact configurations are stored
   in [.signpath/artifact-configurations](./.signpath/artifact-configurations)
   and also enforce the product name and requested product version.
3. Test builds may use the `test-signing` policy only through the manual,
   release-independent `SignPath Test Signing` workflow; the official release
   workflow never uses the test certificate. Until the Foundation activates the
   production signing policy, official releases are published unsigned. Once
   enabled, production releases must use the production signing policy; every
   production signing request is manually approved by the Approver in SignPath
   before it completes. Merging a pull request or running CI does not replace
   that approval.
4. After SignPath completes, the signed executables are verified with
   `Get-AuthenticodeSignature` before publication. Failed or unexpected
   signatures are not published.

See [.signpath/README.md](./.signpath/README.md) for the maintainer
configuration and version-update procedure.

## Privacy Policy

This program will not transfer any information to other networked systems unless specifically requested by the user or the person installing or operating it.

The project's privacy practices are also described in the
[English Privacy Policy](./README_EN.md#privacy-policy) and
[中文隐私政策](./README.md#隐私政策).
