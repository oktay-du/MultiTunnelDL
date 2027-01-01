# Security and release checklist

Please use private vulnerability reporting once it is enabled. Keep credentials, complete logs, profile files and personal endpoints out of issues, pull requests and screenshots. Send only a minimal synthetic reproduction. If a credential is exposed, revoke it at its provider and replace it before redistributing anything.

## Before the first push

1. Start from a new directory with reviewed source files and notices only. Keep local lists, app state, backups, browser data, accounts, VPN profiles and generated binaries outside the export. Never import an existing repository history without reviewing it.
2. Run the following from the clean export with CPython 3.14.11 or newer. Run a separate secret scanner on the entire export and manually review matches and media. A passing scan cannot prove that arbitrary data is anonymous.
3. Review dependency terms at the exact tags and binary hashes. Include all required notices, source offers and redistribution terms. Confirm the license for the project's own contributions.
4. Validate on a clean Windows x64 installation and on Linux with synthetic profiles. Test language changes, recovery, upgrades and offline behavior. Do not ship a build with missing native prerequisites.

```sh
python -IB tools/test_release_guard.py
python -IB tools/check_locales.py
python -IB tools/release_guard.py --source .
python -IB tests/check_offline.py
```

## Repository settings to verify

Enable private vulnerability reporting, secret scanning and push protection, dependency alerts, dependency review and code scanning where available. Use a protected main branch, reviewed pull requests and required checks for security, CLI/MCP and Windows builds. Restrict workflow permissions and review changes to workflows, release tooling and scanning exceptions. Block force pushes, protect version tags and keep release approval disabled during development.

## Release process

Build in an empty runner. Version tags request fresh public VPN feeds. Never reuse a local bootstrap file. Only include distributable filter lists, and inspect generated content. Public feed entries are third-party data and may change. Confirm provenance and inspect decoded configurations before redistribution. The local scanner validates structure and selected patterns, not provider ownership.

Run `python -IB tools/release_guard.py --archive MultiTunnelDL-windows-x64.zip` on the exact final ZIP. Inspect nested archives, public endpoints, licenses and signatures. Artifact upload and creation of a draft release require a version tag and repository variable `MTDL_RELEASE_APPROVED` set to `true`. Keep the variable unset until explicitly approved. A draft requires a separate manual publication decision.
