cmake_minimum_required(VERSION 3.24)
project(MusicSyncVisualizer LANGUAGES CXX)
set(CMAKE_RUNTIME_OUTPUT_DIRECTORY_RELEASE "${CMAKE_BINARY_DIR}/runtime")
add_library(Renderer INTERFACE)
target_compile_features(Renderer INTERFACE cxx_std_17)
target_compile_definitions(Renderer INTERFACE NOMINMAX WIN32_LEAN_AND_MEAN)
target_include_directories(Renderer INTERFACE ../../Renderer ../../Renderer/ABI/include)
target_link_libraries(Renderer INTERFACE
    "${CMAKE_CURRENT_SOURCE_DIR}/../runtime/MilkDropCore.lib"
    d3d11 dxgi d3dcompiler windowscodecs ole32 bcrypt)
add_library(MusicSyncVisualizer SHARED Visualizer.cpp PlaybackTap.cpp Preview.cpp)
target_link_libraries(MusicSyncVisualizer PRIVATE Renderer user32 mmdevapi)
add_executable(RendererTests EXCLUDE_FROM_ALL ../../Renderer/Tests/Direct3D.cpp)
target_link_libraries(RendererTests PRIVATE Renderer)
