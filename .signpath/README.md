# SignPath signing configuration

These files are the version-controlled source of truth for SrcBox's SignPath
artifact configurations. The project uses the `SrcBox` project slug and the
`srcbox-app` and `srcbox-installer` artifact configuration slugs. Only the
manual `SignPath Test Signing` workflow uses the `test-signing` policy, for
integration validation; the official release workflow (`release.yml`) does not
call SignPath and publishes unsigned artifacts until the SignPath Foundation
activates the `release-signing` production policy.

## Artifact configurations

Paste the corresponding file into the SignPath portal under
**Project → Artifact configurations → Edit → XML**:

- `artifact-configurations/srcbox-app.xml` — `srcbox-app`
- `artifact-configurations/srcbox-installer.xml` — `srcbox-installer`

Both configurations declare a required `version` parameter and restrict the
signed PE file to `product-name="SrcBox"` and `product-version="${version}"`.
The test-signing workflow passes `version` from the single source of truth in
`LibmpvIptvClient.csproj`.

## Metadata contract

Every signed PE must have the same product metadata before it is uploaded:

| Artifact | Product name | Product version |
|---|---|---|
| `SrcBox.exe` | `SrcBox` | `1.1.26` for version `1.1.26` |
| `SrcBox_Setup_v1.1.26.exe` | `SrcBox` | `1.1.26` for version `1.1.26` |

- `LibmpvIptvClient.csproj` keeps the .NET source-revision suffix out of
  `ProductVersion`.
- `setup.iss` sets explicit Inno Setup `VersionInfo*` values. Its
  `MyAppProductVersion` value must match the project `<Version>` and
  `MyAppVersion`.
- Inno Setup writes its version-info strings into fixed-width UTF-16 slots and
  pads them with spaces. SignPath checks the restricted values exactly, so the
  workflow runs `strip-inno-version-padding.ps1` on the compiled installer
  before upload. It replaces only the trailing padding in `ProductName` and
  `ProductVersion` with NUL characters in place, then verifies that both
  reported values exactly equal `SrcBox` and the requested version. Do not
  remove this step; trimming only in the validation script would hide the
  padding from the check but leave it in the binary sent to SignPath.
- Do not sign a generic/unsigned artifact or an upstream third-party binary
  with SrcBox's SignPath subscription. The app, installer, and portable ZIP
  must contain the SrcBox build produced by this repository.

## Updating the version

1. Update `<Version>` in `LibmpvIptvClient.csproj` (and its assembly/file
   versions) as usual.
2. Update `MyAppVersion` and `MyAppProductVersion` in `setup.iss` to the same
   version. Keep `MyAppProductVersion` numeric without a leading `v`.
3. Run the `SignPath Test Signing` workflow. It passes the version as the
   SignPath `parameters` input and verifies the returned Authenticode
   signatures.

## Production signing

`test-signing` uses the SignPath test certificate and is for manual integration
validation only; it is never used by `release.yml`, and the test workflow
refuses to run on release tags. Until the SignPath Foundation activates the
`release-signing` policy, official releases are published unsigned without
SignPath. Once the policy is enabled, add production signing to `release.yml`
with `signing-policy-slug: release-signing` and the same metadata restrictions
— never `test-signing`.
