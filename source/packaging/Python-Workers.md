# Python workers on Windows

The desktop UI, CLI, MCP, download routing and installer run without Python. FFmpeg, aria2 and the packaged yt-dlp executable run as separate tools. Python is used by media inference (MEDIA), the Aion bridge (AION), the Studio bridge (STUDIO) and development tools.

See [SharedSetup v3](../docs/SharedSetup-v3.md) for the machine contract. The normal worker path needs no environment selector. Use an independently verified installation and protect the complete environments. A launcher digest alone does not authenticate packages. The CPython base must be registered. A rejected v3 policy blocks Python. Only absence of the v3 value permits the legacy machine policy.

Optional selectors MTDL_MEDIA_PYTHON, MTDL_AION_PYTHON and MTDL_STUDIO_PYTHON each require a matching _SHA256 selector. MTDL_SHARED_PYTHON applies only to MEDIA and AION. Role-specific selections take precedence. An override must exactly match the approved host and its digest. Clear both variables to return to the machine selection. The separate profile starter omits these variables. JIT is required for v3. The older v1 path still supports MTDL_PYTHON_JIT=0. Preflight checks package discovery and metadata. GPU execution and model availability require separate tests.

The optional local capabilities probe requires --probe-neuralsplice. It sends a fixed GET /v1/models to loopback port 18092 without user data, redirects or proxies. It does not start a server.
