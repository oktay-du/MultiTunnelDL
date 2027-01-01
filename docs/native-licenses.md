# Optional graphics components

This review covers the versions referenced by the project. The MIT license for MultiTunnelDL does not relicense external binaries. A digest identifies a file and says nothing about permission to redistribute it.

## AMD FidelityFX SDK 1.1.3

The [versioned README](https://github.com/GPUOpen-LibrariesAndSDKs/FidelityFX-SDK/blob/v1.1.3/readme.md) identifies MIT and points to the [SDK license](https://github.com/GPUOpen-LibrariesAndSDKs/FidelityFX-SDK/blob/v1.1.3/sdk/LICENSE.txt). The license allows use, modification and distribution with the copyright and permission notice. Keep [the notice](../licenses/FidelityFX-SDK.txt) with copies and substantial portions. Check the origin and any additional terms of prebuilt binaries before including them.

## NVIDIA Streamline 2.14.16

The [Streamline license](https://github.com/NVIDIA-RTX/Streamline/blob/v2.14.16/license.txt) grants MIT-style rights to the covered code. Keep [the notice](../licenses/Streamline.txt). The Nsight Perf SDK rules apply separately to sl_nvperf.h and sl_nvperf.dll. Neither is on the installer list.

The [SDK archive](https://github.com/NVIDIA-RTX/Streamline/releases/tag/v2.14.16) matched the SHA-256 pin in Install-PlayerMFG.ps1. Its license.txt, bin/x64/nvngx_dlss.license.txt and bin/x64/reflex.license.txt also matched the installer pins. The latter two are separate NVIDIA agreements. Review the exact distributable files and application terms before distribution. The DLSS agreement requires substantial additional functionality, protective terms, attribution and trademark review, prior notice for applicable commercial releases and compliance with cloud deployment restrictions. It prohibits standalone SDK distribution and unauthorized modifications or bypassing technical controls. The Reflex agreement limits distributable portions and requires application integration. A separately downloaded community unlocker is not covered by the Streamline grant. Compatibility with these terms has not been established. No bundled NVIDIA SDK binaries are cleared by this review.

## RankFTW DLSS NR 310.9.16

The [tag](https://github.com/RankFTW/rhi-repo/tree/dlssnr-310.9.16) did not expose a root license file. The [release](https://github.com/RankFTW/rhi-repo/releases/tag/dlssnr-310.9.16) has no explicit license grant. The ZIP matched the installer SHA-256 and contains only nvngx_dlssnr.dll. No redistribution right for this modified component was verified. Do not package the DLL or a repackaged version. A mirror is not a separate license grant. Review the optional installer before enabling public distribution.

## Local verification

Keep the original ZIPs outside the source tree. To verify existing downloads without executing them, set `MTDL_GRAPHICS_TEST_CACHE` to the directory containing `streamline-sdk-v2.14.16.zip` and `nvngx_dlssnr_310.9.16.zip`, then run `python -IB tools/test_optional_graphics.py`. This checks the pinned archives, eight NVIDIA DLLs, three notices and the RankFTW DLL. The separate community MFG archive is outside this check. With no cache configured, only the source and packaging checks run.
