cmake_minimum_required(VERSION 3.22)
project(MusicSync LANGUAGES C CXX)

get_filename_component(ROOT "${CMAKE_CURRENT_SOURCE_DIR}/../../../../.." ABSOLUTE)
set(SWIFT_LIBRARY "${ROOT}/Android/app/build/swift/${ANDROID_ABI}/libMilkDropCore.so")
add_library(MilkDropCore SHARED IMPORTED)
set_target_properties(MilkDropCore PROPERTIES IMPORTED_LOCATION "${SWIFT_LIBRARY}")

add_library(receiver SHARED receiver.cpp "${ROOT}/Renderer/HLSLParser/Translate.cpp")
target_compile_features(receiver PRIVATE cxx_std_20)
target_include_directories(receiver PRIVATE "${ROOT}/Renderer" "${ROOT}/Renderer/ABI/include")
target_link_libraries(receiver PRIVATE MilkDropCore GLESv3 EGL android log jnigraphics)
target_link_options(receiver PRIVATE "-Wl,-z,max-page-size=16384")
set_target_properties(receiver PROPERTIES DEBUG_POSTFIX "")
