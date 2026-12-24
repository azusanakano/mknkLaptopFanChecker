#include <windows.h>
#include <shellapi.h>
#include <shlobj.h>
#include <sddl.h>

#include <string>
#include <string_view>

namespace {

std::wstring ExecutablePath() {
    std::wstring path(32768, L'\0');
    const DWORD length = GetModuleFileNameW(nullptr, path.data(), static_cast<DWORD>(path.size()));
    if (length == 0 || length >= path.size()) return L"";
    path.resize(length);
    return path;
}

std::wstring WindowsErrorMessage(DWORD error) {
    wchar_t* buffer = nullptr;
    const DWORD flags = FORMAT_MESSAGE_ALLOCATE_BUFFER | FORMAT_MESSAGE_FROM_SYSTEM |
                        FORMAT_MESSAGE_IGNORE_INSERTS;
    const DWORD length = FormatMessageW(flags, nullptr, error, 0,
                                        reinterpret_cast<wchar_t*>(&buffer), 0, nullptr);
    std::wstring result = length && buffer ? std::wstring(buffer, length) : L"不明なエラー";
    if (buffer) LocalFree(buffer);
    while (!result.empty() && (result.back() == L'\r' || result.back() == L'\n' || result.back() == L' ')) {
        result.pop_back();
    }
    return result;
}

bool HasExactArgument(const wchar_t* expected) {
    int count = 0;
    wchar_t** arguments = CommandLineToArgvW(GetCommandLineW(), &count);
    if (!arguments) return false;
    bool found = false;
    for (int index = 1; index < count; ++index) {
        if (_wcsicmp(arguments[index], expected) == 0) {
            found = true;
            break;
        }
    }
    LocalFree(arguments);
    return found;
}

int StartMonitorTask() {
    std::wstring systemDirectory(32768, L'\0');
    const UINT length = GetSystemDirectoryW(systemDirectory.data(), static_cast<UINT>(systemDirectory.size()));
    if (length == 0 || length >= systemDirectory.size()) return 5;
    systemDirectory.resize(length);
    const std::wstring executable = systemDirectory + L"\\schtasks.exe";
    std::wstring command = L"\"" + executable + L"\" /Run /TN \"mknk Laptop CPU Fan Monitor\"";

    STARTUPINFOW startup{};
    startup.cb = sizeof(startup);
    startup.dwFlags = STARTF_USESHOWWINDOW;
    startup.wShowWindow = SW_HIDE;
    PROCESS_INFORMATION process{};
    if (!CreateProcessW(executable.c_str(), command.data(), nullptr, nullptr, FALSE,
                        CREATE_NO_WINDOW, nullptr, nullptr, &startup, &process)) {
        return static_cast<int>(GetLastError());
    }

    const DWORD wait = WaitForSingleObject(process.hProcess, 15000);
    DWORD exitCode = 0;
    if (wait == WAIT_OBJECT_0) {
        if (!GetExitCodeProcess(process.hProcess, &exitCode)) exitCode = GetLastError();
    } else {
        exitCode = wait == WAIT_TIMEOUT ? 1460 : GetLastError();
    }
    CloseHandle(process.hThread);
    CloseHandle(process.hProcess);
    return static_cast<int>(exitCode);
}

struct BundledFile {
    WORD id;
    const wchar_t* name;
    bool document;
};

// Use explicit source paths for rc.exe: the host and GUI have the same name.
// Strip the build-time prefix before using any path in the export directory.
consteval const wchar_t* RelativeName(const wchar_t* path, std::wstring_view prefix) {
    const std::wstring_view source(path);
    if (!source.starts_with(prefix) || source.find(L"..", prefix.size()) != source.npos)
        throw "Invalid portable file path";
    return path + prefix.size();
}

#define GUI_FILE(id, file) {id, RelativeName(L##file, L"../build/gui/"), false},
#define RUNTIME_FILE(id, file) {id, RelativeName(L##file, L"../runtime/"), false},
#define DOCUMENT_FILE(id, file) {id, RelativeName(L##file, L"../"), true},
constexpr BundledFile files[] = {
#include "portable-files.inc"
};
#undef GUI_FILE
#undef RUNTIME_FILE
#undef DOCUMENT_FILE

DWORD ExtractFiles(const std::wstring& directory, bool documents) {
    for (const auto& file : files) {
        if (file.document != documents) continue;
        HRSRC resource = FindResourceW(nullptr, MAKEINTRESOURCEW(file.id), RT_RCDATA);
        if (!resource) return GetLastError();
        const DWORD size = SizeofResource(nullptr, resource);
        HGLOBAL loaded = LoadResource(nullptr, resource);
        const void* bytes = loaded ? LockResource(loaded) : nullptr;
        if (!size || !bytes) return ERROR_INVALID_DATA;

        const std::wstring path = directory + L"\\" + file.name;
        HANDLE output = CreateFileW(path.c_str(), GENERIC_WRITE, 0, nullptr, CREATE_NEW,
                                    FILE_ATTRIBUTE_NORMAL, nullptr);
        if (output == INVALID_HANDLE_VALUE) return GetLastError();
        DWORD written = 0;
        const DWORD error = WriteFile(output, bytes, size, &written, nullptr) ? 0 : GetLastError();
        CloseHandle(output);
        if (error) return error;
        if (written != size) return ERROR_WRITE_FAULT;
    }
    return ERROR_SUCCESS;
}

DWORD ExportDocuments(const std::wstring& host) {
    const std::wstring directory = host.substr(0, host.find_last_of(L'\\') + 1) +
                                   L"mknkLaptopFanChecker-docs";
    if (!CreateDirectoryW(directory.c_str(), nullptr) ||
        !CreateDirectoryW((directory + L"\\licenses").c_str(), nullptr)) return GetLastError();
    return ExtractFiles(directory, true);
}

// Never run an elevated GUI from a directory supplied by the caller. The
// unelevated demo uses the user's temp directory and never requests elevation.
DWORD CreateRuntimeDirectory(bool elevated, std::wstring& directory) {
    wchar_t base[MAX_PATH + 1]{};
    const DWORD length = elevated ? GetSystemWindowsDirectoryW(base, ARRAYSIZE(base))
                                  : GetTempPathW(ARRAYSIZE(base), base);
    if (!length || length >= ARRAYSIZE(base)) return ERROR_BAD_PATHNAME;
    GUID guid{};
    wchar_t unique[40]{};
    if (FAILED(CoCreateGuid(&guid)) || !StringFromGUID2(guid, unique, ARRAYSIZE(unique)))
        return ERROR_GEN_FAILURE;
    directory = std::wstring(base) + (elevated ? L"\\Temp\\" : L"") + L"mknkFan-" + unique;

    PSECURITY_DESCRIPTOR descriptor = nullptr;
    if (elevated && !ConvertStringSecurityDescriptorToSecurityDescriptorW(
            L"O:BAD:P(A;OICI;FA;;;BA)(A;OICI;FA;;;SY)", SDDL_REVISION_1, &descriptor, nullptr))
        return GetLastError();
    SECURITY_ATTRIBUTES security{sizeof(security), descriptor, FALSE};
    const DWORD error = CreateDirectoryW(directory.c_str(), elevated ? &security : nullptr)
        ? ERROR_SUCCESS : GetLastError();
    if (descriptor) LocalFree(descriptor);
    return error;
}

void RemoveRuntime(const std::wstring& directory) {
    // Only remove the known files from this launch, never walk a directory tree.
    for (int attempt = 0; attempt < 4; ++attempt) {
        if (attempt) Sleep(100 * attempt);
        for (const auto& file : files) {
            if (!file.document) DeleteFileW((directory + L"\\" + file.name).c_str());
        }
        if (RemoveDirectoryW(directory.c_str())) return;
    }
}

DWORD RunGui(const std::wstring& directory, const std::wstring& host, PWSTR args, DWORD& result) {
    if (!SetEnvironmentVariableW(L"MKNK_FAN_PORTABLE_EXE", host.c_str())) return GetLastError();
    const std::wstring target = directory + L"\\mknkLaptopFanChecker.exe";
    std::wstring command = L"\"" + target + L"\"";
    if (args && *args) command += std::wstring(L" ") + args;
    STARTUPINFOW startup{};
    startup.cb = sizeof(startup);
    PROCESS_INFORMATION process{};
    if (!CreateProcessW(target.c_str(), command.data(), nullptr, nullptr, FALSE, 0, nullptr,
                        directory.c_str(), &startup, &process)) return GetLastError();
    CloseHandle(process.hThread);
    const DWORD wait = WaitForSingleObject(process.hProcess, INFINITE);
    const DWORD error = wait == WAIT_OBJECT_0 && GetExitCodeProcess(process.hProcess, &result)
        ? ERROR_SUCCESS : GetLastError();
    CloseHandle(process.hProcess);
    return error;
}

DWORD RequestElevation(const std::wstring& host, PWSTR commandLine) {
    SHELLEXECUTEINFOW launch{};
    launch.cbSize = sizeof(launch);
    launch.fMask = SEE_MASK_FLAG_NO_UI;
    launch.lpVerb = L"runas";
    launch.lpFile = host.c_str();
    launch.lpParameters = commandLine && *commandLine ? commandLine : nullptr;
    launch.nShow = SW_SHOWNORMAL;
    return ShellExecuteExW(&launch) ? ERROR_SUCCESS : GetLastError();
}

}  // namespace

int WINAPI wWinMain(HINSTANCE, HINSTANCE, PWSTR commandLine, int) {
    // The silent HKCU Run watchdog must not display UAC or extract the runtime.
    if (HasExactArgument(L"--start-monitor-task")) return StartMonitorTask();

    const std::wstring host = ExecutablePath();
    const bool documents = HasExactArgument(L"--export-docs");
    const bool elevated = IsUserAnAdmin() != FALSE;
    DWORD error = ERROR_SUCCESS, result = 0;
    if (host.empty()) {
        error = ERROR_BAD_PATHNAME;
    } else if (documents) {
        error = ExportDocuments(host);
    } else if (!elevated && !HasExactArgument(L"--demo")) {
        error = RequestElevation(host, commandLine);
    } else {
        std::wstring directory;
        error = CreateRuntimeDirectory(elevated, directory);
        if (!error) {
            error = ExtractFiles(directory, false);
            if (!error) error = RunGui(directory, host, commandLine, result);
            RemoveRuntime(directory);
        }
    }

    if (!error) return static_cast<int>(result);
    if (error != ERROR_CANCELLED) {
        std::wstring message = documents ? L"説明書とライセンスを保存できませんでした。"
                                         : L"CPUファンチェッカーを起動できませんでした。";
        message += L"\r\n\r\n" + WindowsErrorMessage(error) + L"\r\nエラーコード: " + std::to_wstring(error);
        MessageBoxW(nullptr, message.c_str(), L"CPUファンチェッカー", MB_OK | MB_ICONERROR);
    }
    return static_cast<int>(error);
}
