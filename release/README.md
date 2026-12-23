# Building and signing releases

Run `powershell -NoProfile -ExecutionPolicy Bypass -File release\make_release.ps1 -NoPublish`
from the repository root for a local Windows x64 installer and ZIP in `release\out\preview`.
Install Inno Setup 6 first. This build needs no private key. Use a clean output directory
when distributing files to avoid picking up signatures from older builds.

## Update authentication

The installed updater embeds [the public key](update-public.xml). A release includes
one binary .sig file per asset (installer and portable ZIP). The signature covers UTF-8
bytes of the exact tag, a line feed, the asset filename, another line feed and the
uppercase SHA-256 hex digest, with no final newline. The algorithm is RSA-3072 PKCS#1
v1.5 with SHA-256. A missing signature prevents automatic installation.

The release operator signs locally using a Windows DPAPI CurrentUser-protected key
in the local application data directory under BarkBarkSigning. Never upload that file
or supply it to pull request builds. Only run the signing script on reviewed code.
Back up the signing identity securely before moving machines or resetting the account.
Copying the protected blob alone to another account will not restore the key.
Key rotation requires shipping a transition build authenticated with the previous key.
If that key is lost, users must manually install a build containing the new key.

The first upgrade from v0.24 still uses the older updater. The portable edition opens
the release page, so verification of manual downloads is the user's responsibility.
To check a downloaded ZIP or installer on Windows PowerShell 5.1, use a previously
trusted checkout, the matching .sig file, and the exact release tag.

```powershell
./release/verify.ps1 -Path .\BBSystemTracker-Portable.zip -Tag v0.25
```

## Windows publisher signing

Install the Windows SDK and make SignTool available on PATH. Connect a timestamp-capable
code signing certificate with its private key accessible through the current user's
personal certificate store. Set BARKBARK_SIGN_THUMBPRINT to its 40-hex thumbprint.
The build signs the staged app before packaging and the installer after compilation.
It verifies the publisher and timestamp on both. With the variable unset, the build
warns and proceeds without Authenticode. Detached update signatures still apply when
publishing. SignTool or certificate failures stop a configured build.

## Publishing

Review the changelog, commit the approved version and push it before publishing.
Run the release script without switches for interactive confirmation. Check the
GitHub release tag, commit and all five downloads, including both .sig files.
Keep the release filenames stable for older updaters. Never edit a published asset
in place. The CI workflow runs offline tests and has no release permissions.
