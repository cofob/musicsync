// Pass the folder emitted by MUSICSYNC_SHADER_DUMP in NativeShaderTests.
#include <d3dcompiler.h>
#include <wrl/client.h>
#include <filesystem>
#include <iostream>

int wmain(int argc, wchar_t** argv) {
    if (argc != 2) return 2;
    int total = 0, failures = 0;
    for (auto& entry : std::filesystem::directory_iterator(argv[1])) {
        if (entry.path().extension() != ".hlsl") continue;
        ++total;
        Microsoft::WRL::ComPtr<ID3DBlob> code, errors;
        auto hr = D3DCompileFromFile(entry.path().c_str(), nullptr, nullptr, "main", "ps_5_0",
                                     D3DCOMPILE_OPTIMIZATION_LEVEL3, 0, &code, &errors);
        if (FAILED(hr)) {
            ++failures;
            std::cerr << entry.path().filename().string() << " ";
            if (errors) std::cerr << static_cast<char*>(errors->GetBufferPointer());
            std::cerr << "\n";
        }
    }
    std::cout << total << " HLSL pixel shaders, " << failures << " failures\n";
    return total && !failures ? 0 : 1;
}
