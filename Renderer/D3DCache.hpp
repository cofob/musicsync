#pragma once
#include <d3d11.h>
#include <d3dcompiler.h>
#include <bcrypt.h>
#include <wrl/client.h>
#include <array>
#include <atomic>
#include <cstring>
#include <filesystem>
#include <fstream>
#include <mutex>
#include <string>

namespace milk::d3d::cache {
// Only for the generated ps_5_0 "main" entry, compiled with optimization
// level 3. Cache portable DXBC, never device handles or driver binaries.
// A changed shader source automatically selects another entry.
namespace fs = std::filesystem;
using Digest = std::array<unsigned char,32>;
inline std::once_flag initialized;
inline fs::path folder;
inline std::atomic<uint64_t> hits{0};

inline void configure(const wchar_t* location) {
    std::call_once(initialized,[&] { folder = location; });
}

inline bool digest(const void* data, size_t count, Digest& result) {
    if (count > UINT32_MAX) return false;
    return BCryptHash(BCRYPT_SHA256_ALG_HANDLE, nullptr, 0,
        reinterpret_cast<PUCHAR>(const_cast<void*>(data)), static_cast<ULONG>(count),
        result.data(), static_cast<ULONG>(result.size())) >= 0;
}

struct Entry {
    fs::path file;
    static constexpr size_t limit = 1024*1024;

    explicit Entry(const char* source) noexcept {
        if (folder.empty()) return;
        try {
            Digest key{};
            if (!digest(source,std::strlen(source),key)) return;
            constexpr auto digits = "0123456789abcdef";
            std::string name;
            name.reserve(69);
            for (auto byte : key) { name += digits[byte>>4]; name += digits[byte&15]; }
            file = folder / (name + ".dxbc");
        } catch (...) { file.clear(); }
    }

    /// `bytes` gets the code too, for its reflection.
    bool read(ID3D11Device* device, ID3D11PixelShader** shader, ID3DBlob** bytes = nullptr) const noexcept {
        if (file.empty()) return false;
        try {
            std::ifstream input(file,std::ios::binary | std::ios::ate);
            auto count = static_cast<std::streamoff>(input.tellg()) - static_cast<std::streamoff>(sizeof(Digest));
            if (count < 32 || count > static_cast<std::streamoff>(limit)) return false;
            input.seekg(0);
            Digest saved{}, observed{};
            Microsoft::WRL::ComPtr<ID3DBlob> code;
            if (FAILED(D3DCreateBlob(static_cast<SIZE_T>(count), &code))) return false;
            auto data = static_cast<char*>(code->GetBufferPointer());
            if (!input.read(reinterpret_cast<char*>(saved.data()),sizeof(saved)) ||
                !input.read(data,count) || std::memcmp(data,"DXBC",4) ||
                !digest(data,code->GetBufferSize(),observed) || saved != observed) return false;
            if (FAILED(device->CreatePixelShader(data,code->GetBufferSize(),nullptr,shader))) return false;
            if (bytes) *bytes = code.Detach();
            hits.fetch_add(1,std::memory_order_relaxed);
            return true;
        } catch (...) { return false; }
    }

    void store(ID3DBlob* code) const noexcept {
        if (file.empty() || code->GetBufferSize() > limit) return;
        try {
            Digest sum{};
            if (!digest(code->GetBufferPointer(),code->GetBufferSize(),sum)) return;
            auto temp = file;
            temp += L"." + std::to_wstring(GetCurrentProcessId()) + L"." +
                    std::to_wstring(GetCurrentThreadId()) + L".tmp";
            std::ofstream out(temp,std::ios::binary | std::ios::trunc);
            if (!out) return;
            out.write(reinterpret_cast<const char*>(sum.data()),sizeof(sum));
            out.write(static_cast<const char*>(code->GetBufferPointer()),code->GetBufferSize());
            out.close();
            if (!out || !MoveFileExW(temp.c_str(),file.c_str(),MOVEFILE_REPLACE_EXISTING))
                DeleteFileW(temp.c_str());
        } catch (...) { /* Disk errors must not affect playback. */ }
    }
};
}
