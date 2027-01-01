# MultiTunnelDL

[![Latest release](https://img.shields.io/github/v/release/oktay-du/MultiTunnelDL)](https://github.com/oktay-du/MultiTunnelDL/releases/latest) [![Downloads](https://img.shields.io/github/downloads/oktay-du/MultiTunnelDL/total)](https://github.com/oktay-du/MultiTunnelDL/releases) [![Windows installer](https://github.com/oktay-du/MultiTunnelDL/actions/workflows/sharedsetup.yml/badge.svg?branch=main)](https://github.com/oktay-du/MultiTunnelDL/actions/workflows/sharedsetup.yml) [![Security policy](https://img.shields.io/badge/security-policy-475569)](https://github.com/oktay-du/MultiTunnelDL/security/policy)

[![MultiTunnelDL · Pick a tunnel for each download](docs/images/mt-cover.png)](https://oktay-du.github.io/MultiTunnelDL/)

**Pick a tunnel for each download.** Send one download through a VPN tunnel and another over a direct connection. Check the route and destination for each job in the same queue.

[Project website](https://oktay-du.github.io/MultiTunnelDL/) · [Releases](https://github.com/oktay-du/MultiTunnelDL/releases) · [Security policy](SECURITY.md) · [Source](source/) · [Build guide](source/BUILD.md)

[**Download for Windows x64 · v0.8.42**](https://github.com/oktay-du/MultiTunnelDL/releases/download/v0.8.42/MultiTunnelDL-0.8.42-x64.exe) · [SHA-256 checksums](https://github.com/oktay-du/MultiTunnelDL/releases/download/v0.8.42/SHA256SUMS.txt)

**Windows 0.8.42.** Manage download queues, review transfer destinations and choose optional media components. The setup includes the Windows desktop and command-line tools. Optional GPU components have their own requirements. The installer is unsigned. Verify its SHA-256 before running it. The public source snapshot and the packaged Windows build are versioned separately.

## Explore the controls

1. **Start with the queue.** Review the source, destination and job state before starting a transfer. Only download material you have permission to access.
2. **Separate connections.** Give each profile a recognizable name. Verify the selected route and its status before assigning a queue.
3. **Review defaults.** Inspect folder choices, network preferences and retry behavior. Keep account information and cookies out of shared settings.

## Desktop tour

Interface preview from version 0.8.39. All profiles are examples. No transfer or external connection is required to view this tour.

![MultiTunnelDL · workspace and queue, connection profiles, transfer settings](docs/images/mt-walkthrough.gif)

[Workspace and queue](docs/images/mt-view-1.png) · [Connection profiles](docs/images/mt-view-2.png) · [Transfer settings](docs/images/mt-view-3.png)

## Downloads and privacy

Run the EXE for a new installation or an update. Back up profiles first. If setup cannot verify an old installation, use a separate empty folder. Keep profiles, credentials, personal files and diagnostic logs private. Use synthetic examples in issue reports.

## License

Original material in this repository is available under [PolyForm Noncommercial 1.0.0](LICENSE). Third-party software retains its own terms.
