#!/usr/bin/env python3
"""Prepare a COPY of the clandrew/milkdrop 2.25c source for the corpus host.

Run once on an extracted source tree, before building with MSVC Win32. The
DXSDK NuGet package and the original MilkDrop data FX files are supplied
separately. No installed copy of Winamp is changed.
"""
from pathlib import Path
import shutil
import sys

root = Path(sys.argv[1])
plugin = root / "vis_milk2"


def replace(file, old, new):
    path = root / file
    data = path.read_bytes()
    if old not in data:
        raise ValueError(f"Expected original code in {file}: {old[:80]!r}")
    path.write_bytes(data.replace(old, new))


replace("ns-eel2/nseel-compiler.c", b"__floor", b"md_compat_floor")
replace("ns-eel2/nseel-cfunc.c", b"0x4141f00d", b"ReferenceSeed(0)")
replace("ns-eel2/nseel-cfunc.c", b'#include "ns-eel-int.h"', b'#include "ns-eel-int.h"\nextern unsigned int ReferenceSeed(int purpose); // MilkDropOriginal.cpp')
replace("vis_milk2/plugin.h", b'extern "C" int (*warand)(void);', b'extern "C" int (*warand)(void);\nextern "C" unsigned ReferenceSeed(int purpose); // MilkDropOriginal.cpp')
replace("vis_milk2/plugin.rc", b'#include "afxres.h"', b'#include <windows.h>\n#define IDC_STATIC -1')
replace("vis_milk2/plugin.vcxproj", b"<ConfigurationType>DynamicLibrary</ConfigurationType>", b"<ConfigurationType>Application</ConfigurationType>")
replace("vis_milk2/plugin.vcxproj", b"$(ProgramFiles)\\Winamp\\plugins\\vis_milk2.dll", b"$(OutDir)milkdrop-render.exe")
replace("vis_milk2/plugin.vcxproj", b"<ClCompile>", b"<ClCompile>\n      <ForcedIncludeFiles>$(ProjectDir)MilkDropOriginalDialogs.h;%(ForcedIncludeFiles)</ForcedIncludeFiles>")
replace("vis_milk2/pluginshell.h", b"int  PluginRender(unsigned char *pWaveL, unsigned char *pWaveR);",
        b"int  PluginRender(unsigned char *pWaveL, unsigned char *pWaveR);\n    bool ReferenceFrame(int frame, unsigned char* wave, bool capture, const wchar_t* path);\n    void ReferenceFinish();")
replace("vis_milk2/dxcontext.cpp", b'windowed_mode_desired_client_rect.bottom = GetPrivateProfileIntW(L"settings",L"nMainWndBottom",-1,m_szIniFile);',
        b'windowed_mode_desired_client_rect.bottom = GetPrivateProfileIntW(L"settings",L"nMainWndBottom",-1,m_szIniFile);\n'
        b'    SetRect(&windowed_mode_desired_client_rect, m_monitor_work_rect.left+64, m_monitor_work_rect.top+64, '
        b'm_monitor_work_rect.left+64+ReferenceSize(0), m_monitor_work_rect.top+64+ReferenceSize(1));')
replace("vis_milk2/dxcontext.cpp", b'#include "DXContext.h"', b'#include "DXContext.h"\nint ReferenceSize(int n); // MilkDropOriginal.cpp')
replace("vis_milk2/dxcontext.cpp", b"m_window_height,SWP_SHOWWINDOW)", b"m_window_height,SWP_HIDEWINDOW|SWP_NOACTIVATE)")
# Original noise uses the high-resolution wall-clock counter as a random
# input on each row. Seed the RNG once, then retain the original noise math.
replace("vis_milk2/plugin.cpp", b"QueryPerformanceCounter(&q);\n        srand(q.LowPart ^ q.HighPart ^ warand());", b"q.QuadPart = 1;")
replace("vis_milk2/plugin.cpp", b"QueryPerformanceCounter(&q);\n            srand(q.LowPart ^ q.HighPart ^ warand());", b"q.QuadPart = 1;")
replace("vis_milk2/plugin.cpp", b"        LoadRandomPreset(0.0f);\n        m_bInitialPresetSelected = true;",
        b"        extern const wchar_t* g_referencePreset;\n        LoadPreset(g_referencePreset, 0.0f);\n        m_bInitialPresetSelected = true;")
# The same stream for each purpose as in Sources/MilkDropKit/Render/RandomStreams.swift, so that random presets can be
# compared. Only the start of the C generator is set; the original code still draws every number.
for n, call in enumerate((b'AddNoiseTex(L"noise_lq",', b'AddNoiseTex(L"noise_lq_lite",', b'AddNoiseTex(L"noise_mq",',
                          b'AddNoiseTex(L"noise_hq",', b'AddNoiseVol(L"noisevol_lq",', b'AddNoiseVol(L"noisevol_hq",')):
    replace("vis_milk2/plugin.cpp", b"if (!" + call, b"srand(ReferenceSeed(%d)); if (!" % (100 + n) + call)
replace("vis_milk2/plugin.cpp", b"if (!PickRandomTexture(prefix, szRootName))", b"srand(ReferenceSeed(500 + rand_slot));\n                        if (!PickRandomTexture(prefix, szRootName))")
replace("vis_milk2/plugin.cpp", b"    int mixtype = 1 + (warand()%3);", b"    srand(ReferenceSeed(400));\n    int mixtype = 1 + (warand()%3);")
replace("vis_milk2/state.cpp", b"    m_rand_preset = D3DXVECTOR4(", b"    srand(ReferenceSeed(300));\n    m_rand_preset = D3DXVECTOR4(")
replace("vis_milk2/milkdropfs.cpp", b"m_rand_frame = D3DXVECTOR4(", b"srand(ReferenceSeed(1000+GetFrame())); m_rand_frame = D3DXVECTOR4(")
replace("vis_milk2/milkdropfs.cpp", b"pMatrixRotationX(&mx, FRAND * 6.28f);", b"srand(ReferenceSeed(100000+GetFrame()*4+i-20)); pMatrixRotationX(&mx, FRAND * 6.28f);")
# The first preset loads before any frame is timed, and its init code reads `fps`. The host runs at 60.
replace("vis_milk2/pluginshell.cpp", b"m_fps = 30;\n\tm_hWndWinamp", b"m_fps = 60;\n\tm_hWndWinamp")
shutil.copyfile(Path(__file__).resolve().parents[1] / "Renderer/Tests/MilkDropOriginal.cpp", plugin / "MilkDropOriginal.cpp")
shutil.copyfile(Path(__file__).resolve().parents[1] / "Renderer/Tests/MilkDropOriginalDialogs.h", plugin / "MilkDropOriginalDialogs.h")
with (plugin / "vis.cpp").open("ab") as stream:
    stream.write(b'\n#include "MilkDropOriginal.cpp"\n')
print("Prepared original MilkDrop reference source. Build Release|Win32 (PlatformToolset=v143).")
