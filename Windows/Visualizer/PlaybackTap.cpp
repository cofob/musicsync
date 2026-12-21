#include <windows.h>
#include <mmdeviceapi.h>
#include <audioclient.h>
#include <audioclientactivationparams.h>
#include <wrl.h>
#include <memory>

using namespace Microsoft::WRL;

namespace {
// Activation completes on a Windows worker. All subsequent capture operations
// run on one MTA thread, including releasing the audio client.
class Activation final : public RuntimeClass<RuntimeClassFlags<ClassicCom>,
    IActivateAudioInterfaceCompletionHandler, FtmBase> {
public:
    HANDLE done = CreateEventW(nullptr, TRUE, FALSE, nullptr);
    HRESULT result = E_PENDING;
    ComPtr<IAudioClient> client;
    ~Activation() { if (done) CloseHandle(done); }

    STDMETHOD(ActivateCompleted)(IActivateAudioInterfaceAsyncOperation* operation) override {
        ComPtr<IUnknown> audio;
        HRESULT status;
        result = operation->GetActivateResult(&status, &audio);
        if (SUCCEEDED(result)) result = status;
        if (SUCCEEDED(result)) result = audio.As(&client);
        SetEvent(done);
        return S_OK;
    }
};

struct Tap {
    ComPtr<IAudioClient> client;
    ComPtr<IAudioCaptureClient> capture;
    float samples[4096]{};
    unsigned head = 0;
    ~Tap() { if (client) client->Stop(); }
};
}

// Only MusicSync and its children. Never open a microphone or device-wide loopback.
extern "C" __declspec(dllexport) HRESULT ms_tap_open(Tap** output) noexcept {
    *output = nullptr;
    auto activation = Make<Activation>();
    if (!activation || !activation->done) return E_OUTOFMEMORY;
    AUDIOCLIENT_ACTIVATION_PARAMS options{};
    options.ActivationType = AUDIOCLIENT_ACTIVATION_TYPE_PROCESS_LOOPBACK;
    options.ProcessLoopbackParams.TargetProcessId = GetCurrentProcessId();
    options.ProcessLoopbackParams.ProcessLoopbackMode = PROCESS_LOOPBACK_MODE_INCLUDE_TARGET_PROCESS_TREE;
    PROPVARIANT params{};
    params.vt = VT_BLOB;
    params.blob.cbSize = sizeof(options);
    params.blob.pBlobData = reinterpret_cast<BYTE*>(&options);
    ComPtr<IActivateAudioInterfaceAsyncOperation> op;
    auto hr = ActivateAudioInterfaceAsync(VIRTUAL_AUDIO_DEVICE_PROCESS_LOOPBACK,
        __uuidof(IAudioClient), &params, activation.Get(), &op);
    if (FAILED(hr)) return hr;
    if (WaitForSingleObject(activation->done, 5000) != WAIT_OBJECT_0) return HRESULT_FROM_WIN32(ERROR_TIMEOUT);
    if (FAILED(activation->result)) return activation->result;
    std::unique_ptr<Tap> tap(new(std::nothrow) Tap());
    if (!tap) return E_OUTOFMEMORY;
    tap->client = activation->client;
    WAVEFORMATEX format{ WAVE_FORMAT_PCM, 2, 44100, 44100*4, 4, 16, 0 };
    hr = tap->client->Initialize(AUDCLNT_SHAREMODE_SHARED,
        AUDCLNT_STREAMFLAGS_LOOPBACK | AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM, 1000000, 0, &format, nullptr);
    if (FAILED(hr)) return hr;
    hr = tap->client->GetService(IID_PPV_ARGS(&tap->capture));
    if (FAILED(hr)) return hr;
    hr = tap->client->Start();
    if (FAILED(hr)) return hr;
    *output = tap.release();
    return S_OK;
}

extern "C" __declspec(dllexport) HRESULT ms_tap_stereo(Tap* tap, float* buffer) noexcept {
    for (;;) {
        UINT32 frames = 0;
        BYTE* data;
        DWORD flags;
        auto hr = tap->capture->GetBuffer(&data, &frames, &flags, nullptr, nullptr);
        if (hr == AUDCLNT_S_BUFFER_EMPTY) break;
        if (FAILED(hr)) return hr;
        auto pcm = reinterpret_cast<const short*>(data);
        for (UINT32 i=0; i<frames*2; ++i)
            tap->samples[tap->head++ & 4095] = flags & AUDCLNT_BUFFERFLAGS_SILENT ? 0.f :
                pcm[i] / 32768.f;
        hr = tap->capture->ReleaseBuffer(frames);
        if (FAILED(hr)) return hr;
    }
    for (unsigned i=0; i<4096; ++i) buffer[i] = tap->samples[(tap->head+i)&4095];
    return S_OK;
}

extern "C" __declspec(dllexport) void ms_tap_close(Tap* tap) noexcept { delete tap; }
