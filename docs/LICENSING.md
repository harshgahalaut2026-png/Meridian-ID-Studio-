# Licensing (Meridian 1.0.0)

## What exists
- 30-day trial, stored DPAPI-protected in `license.dat`. A clock set back does not extend it.
- A licence is a token `base64url(payload).base64url(RSA-SHA256 signature)`. The app contains only the PUBLIC key (`license-public-key.pem` beside the exe, via `ILicensePublicKeyProvider`).
- `ILicenseServer` exchanges `{licenseKey, machineId}` for `{token}` (HTTPS POST to `AppSettings.LicenseServerUrl`). With no URL configured, activation reports that no server is set up.
- `AppSettings.EnforceLicense` is false by default: nothing is locked until you enable it.

## What you must provide
1. A backend that validates keys, binds them to the machine id, and signs tokens with the PRIVATE key (never ship or commit it).
2. The matching public key file in the installer.
3. Decide the enforcement policy, then set `EnforceLicense`.

## Honest limits
A purely local trial can be bypassed by anyone who deletes state or patches the binary. This is architecture, not copy protection.
