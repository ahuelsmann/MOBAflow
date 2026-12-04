# Piper TTS Setup

MOBAflow supports local text-to-speech announcements with Piper TTS. Piper runs
offline, does not require an API key, and is suitable for open-source usage.

## Install Piper

The recommended open-source distribution is
[`OHF-Voice/piper1-gpl`](https://github.com/OHF-Voice/piper1-gpl):

```powershell
py -m pip install piper-tts
```

After installation, use the generated `piper.exe` from your Python environment
or virtual environment, for example `.venv\Scripts\piper.exe`.

1. Install Piper with `py -m pip install piper-tts`.
2. Download a German voice model from <https://huggingface.co/rhasspy/piper-voices>.
3. Keep the `.onnx` model and optional `.onnx.json` config file in a folder you can reference from MOBAflow.
4. Advanced users may also use a standalone Piper binary if it supports the same CLI options.

## Engine and Voice Licenses

The recommended [Piper engine](https://github.com/OHF-Voice/piper1-gpl) is licensed
under GPL-3.0. MOBAflow calls a separately installed executable; this repository
does not bundle that executable or voice models. If you redistribute an engine
or model, comply with that component's own license.

Voice licenses are independent of the engine license. Before downloading, using
or redistributing a voice, read its `MODEL_CARD` and check that its terms permit
the intended use. The [upstream voice documentation](https://github.com/OHF-Voice/piper1-gpl/blob/main/docs/VOICES.md)
explains that some voices have restrictive licenses. MOBAflow's MIT license does
not change those terms.

## Configure MOBAflow

1. Open **Settings → Speech Synthesis**.
2. Select **Piper TTS**.
3. Set **Piper Executable** to the local `piper.exe`.
4. Set **Piper Model** to the downloaded `.onnx` voice model.
5. Optionally set **Piper Config** to the matching `.json` config file.
6. Click **Test Speech**.

## Example Configuration

```json
{
  "Speech": {
    "ProviderId": "piper",
    "FallbackProviderId": "system-speech",
    "CacheSizeLimitMegabytes": 500,
    "Piper": {
      "ExecutablePath": "C:\\Tools\\piper\\piper.exe",
      "ModelPath": "C:\\Tools\\piper\\voices\\de_DE-thorsten-medium.onnx",
      "ConfigPath": "",
      "SentenceSilenceSeconds": 0,
      "EnablePronunciationNormalization": true
    },
    "SystemSpeech": { "DefaultVoiceName": "" },
    "Azure": {
      "Region": "",
      "DefaultVoiceName": ""
    },
    "Rate": -1,
    "Volume": 90,
    "VoiceName": "",
    "TestMessage": "This is a speech synthesis test. Next stop: Central Station."
  }
}
```

## Automatic fallback and local audio cache

Provider selection takes effect on the next announcement, including **Test Speech**.
When the active provider fails or is unavailable (for example, an unconfigured Piper path or an unreachable **Azure AI Speech** endpoint), MOBAflow automatically falls back to the first available local provider (unless the **Fallback Provider** is set to **None**, which turns fallback off; the default stays Piper):

1. the **Fallback Provider** selected in **Settings → Speech Synthesis** (`FallbackProviderId`),
2. **Piper TTS** if configured and available, and
3. **System Speech (Windows SAPI)** (if another local provider failed).

Announcements played successfully are stored in the shared local WAV cache under `%LOCALAPPDATA%\MOBAflow\SpeechCache` (up to `CacheSizeLimitMegabytes`, 500 MB by default). Cache hits play even when an online provider is offline, and transient cloud synthesis misses are queued in the background (`Pending syntheses`) to warm the cache for later runs without replaying past announcements. Use **Clear Cache** or **Refresh** in **Settings → Speech Synthesis** to inspect or reset the cache, or select **System Speech (Windows SAPI)** directly when you do not want to use Piper.

## Troubleshooting

- If the status says **Not Configured**, check the `piper.exe` and model paths.
- If startup fails, run `piper.exe --help` in a terminal to verify the executable.
- If no audio is heard, use **Test Speech** with Windows SAPI to verify the local audio device.
