#pragma once

int RunGuard(int argc, wchar_t **argv);
DWORD VerifyGuard(HANDLE engine, FWP_BYTE_BLOB *app, UINT16 relayPort);
