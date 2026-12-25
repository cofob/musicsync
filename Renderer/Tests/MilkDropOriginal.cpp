// Included by the original MilkDrop 2.25c vis.cpp in a separate reference build.
// This host supplies Winamp's resource and PCM interfaces without changing
// the original preset evaluation or Direct3D 9 rendering code.
#include <d3d9.h>
#include <cstdio>
#include <cstdlib>

const wchar_t* g_referencePreset = nullptr;

// 256 x 192, or the size of MILKDROP_SIZE=1024x768, or the width, height and number of frames of MILKDROP_BENCH=1920x1080x300.
int ReferenceSize(int n) {
    int size[3]={256,192,0};
    if (auto text=_wgetenv(L"MILKDROP_SIZE")) swscanf_s(text,L"%dx%d",&size[0],&size[1]);
    if (auto text=_wgetenv(L"MILKDROP_BENCH")) swscanf_s(text,L"%dx%dx%d",&size[0],&size[1],&size[2]);
    return size[n];
}

static double Milliseconds() {
    LARGE_INTEGER now, second;
    QueryPerformanceCounter(&now);
    QueryPerformanceFrequency(&second);
    return 1000.*now.QuadPart/second.QuadPart;
}

namespace {
class ReferenceLanguage : public api_language {
public:
    int _dispatch(int msg, void* ret, void** params, int n) override {
        HINSTANCE module = GetMyInstance();
        if (msg == API_LANGUAGE_GETSTRINGW && n == 5) {
            static wchar_t local[4096];
            auto buffer = *static_cast<wchar_t**>(params[3]);
            auto size = *static_cast<size_t*>(params[4]);
            if (!buffer) { buffer=local; size=4096; }
            buffer[0]=0;
            LoadStringW(module,*static_cast<UINT*>(params[2]),buffer,int(size));
            *static_cast<wchar_t**>(ret)=buffer;
            return 1;
        }
        if (msg == API_LANGUAGE_GETSTRING && n == 5) {
            static char local[4096];
            auto buffer = *static_cast<char**>(params[3]);
            auto size = *static_cast<size_t*>(params[4]);
            if (!buffer) { buffer=local; size=4096; }
            buffer[0]=0;
            LoadStringA(module,*static_cast<UINT*>(params[2]),buffer,int(size));
            *static_cast<char**>(ret)=buffer;
            return 1;
        }
        if (msg == API_LANGUAGE_STARTUP) {
            *static_cast<HINSTANCE*>(ret)=module;
            return 1;
        }
        if ((msg == API_LANGUAGE_LOADLMENUW || msg == API_LANGUAGE_LOADLMENU) && n == 3) {
            *static_cast<HMENU*>(ret)=LoadMenuW(module,MAKEINTRESOURCEW(*static_cast<UINT*>(params[2])));
            return 1;
        }
        return 0;
    }
};
}

// Capture before Present (and before the skin/UI overlays). Original audio
// analysis sees the same 44.1 kHz clip through its native 576-sample API.
bool CPluginShell::ReferenceFrame(int frame, unsigned char* wave, bool capture, const wchar_t* path) {
    m_time = float(frame)/60;
    m_fps = 60;
    m_frame = frame;
    AnalyzeNewSound(wave,wave);
    AlignWaves();
    auto dev = GetDevice();
    if (!dev || FAILED(dev->BeginScene())) return false;
    MyRenderFn(0);
    if (FAILED(dev->EndScene())) return false;
    if (!capture) return true;
    IDirect3DSurface9* target = nullptr;
    IDirect3DSurface9* system = nullptr;
    if (FAILED(dev->GetBackBuffer(0,0,D3DBACKBUFFER_TYPE_MONO,&target))) return false;
    D3DSURFACE_DESC desc{};
    target->GetDesc(&desc);
    if (int(desc.Width) != ReferenceSize(0) || int(desc.Height) != ReferenceSize(1) ||
        (desc.Format != D3DFMT_X8R8G8B8 && desc.Format != D3DFMT_A8R8G8B8)) {
        fprintf(stderr,"Unexpected original framebuffer %u x %u format %d\n",desc.Width,desc.Height,desc.Format);
        target->Release();
        return false;
    }
    auto hr = dev->CreateOffscreenPlainSurface(desc.Width,desc.Height,desc.Format,D3DPOOL_SYSTEMMEM,&system,nullptr);
    if (SUCCEEDED(hr)) hr=dev->GetRenderTargetData(target,system);
    target->Release();
    if (FAILED(hr)) { if(system) system->Release(); return false; }
    D3DLOCKED_RECT lock{};
    if (FAILED(system->LockRect(&lock,nullptr,D3DLOCK_READONLY))) { system->Release(); return false; }
    const size_t bytes=size_t(4)*desc.Width*desc.Height;
    auto rgba=static_cast<unsigned char*>(malloc(bytes));
    if (!rgba) { system->UnlockRect(); system->Release(); return false; }
    for (unsigned y=0;y<desc.Height;++y) {
        auto row=static_cast<unsigned char*>(lock.pBits)+y*lock.Pitch;
        for (unsigned x=0;x<desc.Width;++x) {
            auto out=&rgba[(size_t(y)*desc.Width+x)*4];
            out[0]=row[x*4+2]; out[1]=row[x*4+1]; out[2]=row[x*4]; out[3]=255;
        }
    }
    system->UnlockRect(); system->Release();
    auto file=_wfopen(path,L"wb");
    bool ok=file && fwrite(rgba,1,bytes,file)==bytes;
    free(rgba);
    return file && fclose(file)==0 && ok;
}

// Waits for the GPU.
void CPluginShell::ReferenceFinish() {
    static IDirect3DQuery9* done=nullptr;
    if (!done) {
        fprintf(stderr,"Size %d x %d\n",GetWidth(),GetHeight());
        if (FAILED(GetDevice()->CreateQuery(D3DQUERYTYPE_EVENT,&done))) return;
    }
    done->Issue(D3DISSUE_END);
    while (done->GetData(nullptr,0,D3DGETDATA_FLUSH)==S_FALSE) {}
}

// Where a random stream starts, as in RandomStreams.swift: MILKDROP_SEED (1) is the seed, and `purpose` 0 stands for it.
extern "C" unsigned ReferenceSeed(int purpose) {
    static const unsigned seed=_wgetenv(L"MILKDROP_SEED") ? _wtoi(_wgetenv(L"MILKDROP_SEED")) : 1;
    return purpose ? (seed-1)*1000003u+purpose : seed;
}

static int Compare(const void* a, const void* b) {
    double x=*static_cast<const double*>(a), y=*static_cast<const double*>(b);
    return x<y ? -1 : x>y;
}

// The same measurement as `bench` in CorpusCapture.hpp. The preset loads once more, because the start of the program loads
// fonts and textures too.
static int Bench(const wchar_t* preset, FILE* pcm, int count) {
    unsigned char input[735], wave[576];
    static double frames[4096], parts[4096];
    const int warmup=60;
    if (count>4096) return 1;
    auto start=Milliseconds();
    g_plugin.LoadPreset(preset,0.f);
    g_plugin.ReferenceFinish();
    double loaded=Milliseconds()-start, first=0, sum=0;
    for (int frame=0;frame<warmup+count;++frame) {
        if (fread(input,1,sizeof(input),pcm)!=sizeof(input)) { rewind(pcm); if (fread(input,1,sizeof(input),pcm)!=sizeof(input)) return 4; }
        for (int i=0;i<576;++i) wave[i]=input[735-576+i]^128;
        start=Milliseconds();
        if (!g_plugin.ReferenceFrame(frame,wave,false,L"")) return 5;
        double submitted=Milliseconds()-start;
        g_plugin.ReferenceFinish();
        double total=Milliseconds()-start;
        if (!frame) first=total;
        if (frame>=warmup) { frames[frame-warmup]=total; parts[frame-warmup]=submitted; sum+=total; }
    }
    qsort(frames,count,sizeof(double),Compare);
    qsort(parts,count,sizeof(double),Compare);
    printf("bench {\"load\": %.3f, \"first\": %.3f, \"median\": %.4f, \"p95\": %.4f, \"mean\": %.4f, \"submit\": %.4f}\n",loaded,first,
        frames[count/2],frames[count*95/100],sum/count,parts[count/2]);
    fflush(stdout);
    return 0;
}

static bool RefusedShader() {
    return !_wgetenv(L"MILKDROP_ALLOW_FALLBACK") && ((g_plugin.m_pState->m_nWarpPSVersion > 0 && g_plugin.m_shaders.warp.ptr == g_plugin.m_fallbackShaders_ps.warp.ptr) ||
        (g_plugin.m_pState->m_nCompPSVersion > 0 && g_plugin.m_shaders.comp.ptr == g_plugin.m_fallbackShaders_ps.comp.ptr));
}

// Changes to `preset` between two frames. MilkDrop spreads a load with a blend over eight frames; the blend starts after the last part.
static void Change(const wchar_t* preset, float blend) {
    g_plugin.LoadPreset(preset,blend);
    for (int part=0;part<64 && g_plugin.m_nLoadingPreset>0;++part) g_plugin.LoadPresetTick();
}

int wmain(int argc, wchar_t** argv) {
    if (argc < 4) return 1;
    bool keep[1025]{};
    int last=0;
    wchar_t* context=nullptr;
    for (auto part=wcstok_s(argv[3],L",",&context);part;part=wcstok_s(nullptr,L",",&context)) {
        int frame=_wtoi(part);
        if (frame<1 || frame>1024) return 1;
        keep[frame]=true;
        if (frame>last) last=frame;
    }
    if (!last) return 1;
    SetErrorMode(SEM_FAILCRITICALERRORS | SEM_NOGPFAULTERRORBOX | SEM_NOOPENFILEERRORBOX);
    static ReferenceLanguage language;
    WASABI_API_LNG=&language;
    WASABI_API_ORIG_HINST=WASABI_API_LNG_HINST=GetMyInstance();
    g_use_C_locale=_create_locale(LC_NUMERIC,"C");
    warand=fallback_rand_fn;
    srand(1);
    mod1.hwndParent=nullptr;
    mod1.hDllInstance=GetMyInstance();
    mod1.sRate=44100;
    mod1.nCh=2;
    // As in CorpusCapture.hpp: MILKDROP_PREVIOUS is on the screen for the first MILKDROP_LEAD frames, and then blends for MILKDROP_BLEND seconds.
    auto previous=_wgetenv(L"MILKDROP_PREVIOUS");
    auto leadText=_wgetenv(L"MILKDROP_LEAD"), blendText=_wgetenv(L"MILKDROP_BLEND");
    const int lead=leadText?_wtoi(leadText):120;
    // MILKDROP_NEXT follows MILKDROP_GAP frames later in the same way.
    auto next=_wgetenv(L"MILKDROP_NEXT"), gapText=_wgetenv(L"MILKDROP_GAP");
    const int gap=gapText?_wtoi(gapText):60;
    const float blend=blendText?float(_wtof(blendText)):2.7f;
    g_referencePreset=previous?previous:argv[1];
    fprintf(stderr,"Initializing MilkDrop 2.25c\n");
    if (!g_plugin.PluginPreInitialize(nullptr,GetMyInstance())) return 2;
    g_plugin.m_bPreventScollLockHandling=true;
    g_plugin.m_bSongTitleAnims=false;
    g_plugin.m_bTexSizeWasAutoExact=true;
    g_plugin.m_bTexSizeWasAutoPow2=false;
    g_plugin.m_nGridX=48;
    g_plugin.m_nGridY=36;
    if (!g_plugin.PluginInitialize()) return 3;
    fprintf(stderr,"Preset initialized\n");
    if (RefusedShader()) {
        fprintf(stderr,"Original MilkDrop shader fallback\n");
        return 6;
    }
    g_plugin.m_bPresetLockedByUser=true;
    auto pcmPath=_wgetenv(L"MILKDROP_AUDIO_U8");
    FILE* pcm=pcmPath?_wfopen(pcmPath,L"rb"):nullptr;
    if (!pcm) return 4;
    if (ReferenceSize(2)>0) return Bench(argv[1],pcm,ReferenceSize(2));
    unsigned char input[735], wave[576];
    wchar_t logPath[4096];
    swprintf_s(logPath,4096,L"%s\\telemetry.tsv",argv[2]);
    FILE* telemetry=_wfopen(logPath,L"wb");
    if (!telemetry) return 4;
    fprintf(telemetry,"frame\ttime\tfps\tbass\tmid\ttreb\tbass_att\tmid_att\ttreb_att");
    for (int q=1;q<=32;++q) fprintf(telemetry,"\tq%d",q);
    fprintf(telemetry,"\n");
    for(int frame=0;frame<last;++frame) {
        if(fread(input,1,sizeof(input),pcm)!=sizeof(input)) return 4;
        for(int i=0;i<576;++i) wave[i]=input[735-576+i]^128;
        if(previous && frame==lead) {
            Change(argv[1],blend);
            if(RefusedShader()) { fprintf(stderr,"Original MilkDrop shader fallback\n"); return 6; }
        }
        if(next && frame==lead+gap) Change(next,blend);
        wchar_t path[4096];
        swprintf_s(path,4096,L"%s\\%d.rgba",argv[2],frame+1);
        if(!g_plugin.ReferenceFrame(frame,wave,keep[frame+1],path)) return 5;
        fprintf(telemetry,"%d\t%.9g\t60",frame+1,frame/60.0);
        for(int band=0;band<3;++band) fprintf(telemetry,"\t%.9g",g_plugin.mysound.imm_rel[band]);
        for(int band=0;band<3;++band) fprintf(telemetry,"\t%.9g",g_plugin.mysound.avg_rel[band]);
        for(int q=0;q<32;++q) fprintf(telemetry,"\t%.9g",*g_plugin.m_pState->var_pf_q[q]);
        fprintf(telemetry,"\n");
    }
    fclose(pcm);
    fclose(telemetry);
    g_plugin.PluginQuit();
    return 0;
}
