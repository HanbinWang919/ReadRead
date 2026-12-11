using System.IO;
using System.Runtime.InteropServices;
using System.Speech.Synthesis;
using System.Xml.Linq;
using ReadRead.Models;

namespace ReadRead.Services;

public sealed record SynthesizedAudio(byte[] PcmBytes, int SampleRate, int BitsPerSample, int Channels);

public sealed class NaturalVoiceEngine : IDisposable
{
    private const int S_OK = 0;
    private const int E_NOTIMPL = unchecked((int)0x80004001);
    private const int SPERR_NOT_FOUND = unchecked((int)0x8004503A);
    private const uint SPVES_ABORT = 1 << 0;
    private const uint LOAD_WITH_ALTERED_SEARCH_PATH = 0x00000008;

    private static readonly Guid CLSID_NaturalVoiceTTSEngine = new("013ab33b-ad1a-401c-8bee-f6e2b046a94e");
    private static readonly Guid IID_IClassFactory = new("00000001-0000-0000-C000-000000000046");
    private static readonly Guid IID_IUnknown = new("00000000-0000-0000-C000-000000000046");
    private static readonly Guid SPDFID_WaveFormatEx = new("C31ADBAE-527F-4ff5-A230-F62BB61FF70C");

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadLibraryEx(string lpFileName, IntPtr hFile, uint dwFlags);

    [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true)]
    private static extern IntPtr GetProcAddress(IntPtr hModule, string procName);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int DllGetClassObjectDelegate(ref Guid rclsid, ref Guid riid, out IntPtr ppv);

    private readonly object _synthLock = new();
    private IntPtr _adapterModule = IntPtr.Zero;
    private IClassFactory? _classFactory;
    private object? _currentComEngineObj;
    private ISpTTSEngine? _currentNaturalEngine;
    private string? _loadedVoicePath;
    private volatile bool _disposed;

    public string AdapterDllPath { get; }
    public string VoicesRootPath { get; }

    public NaturalVoiceEngine()
    {
        string root = ResolvePortableRoot();
        AdapterDllPath = Path.Combine(root, "adapter", "x64", "NaturalVoiceSAPIAdapter.dll");
        VoicesRootPath = Path.Combine(root, "voices");
    }

    public static string ResolvePortableRoot()
    {
        string dir = AppContext.BaseDirectory;
        for (int i = 0; i < 6; i++)
        {
            if (Directory.Exists(Path.Combine(dir, "voices")) &&
                File.Exists(Path.Combine(dir, "adapter", "x64", "NaturalVoiceSAPIAdapter.dll")))
            {
                return dir;
            }
            var parent = Directory.GetParent(dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (parent == null) break;
            dir = parent.FullName;
        }
        return AppContext.BaseDirectory;
    }

    public List<VoiceOption> DiscoverVoices()
    {
        var list = new List<VoiceOption>();

        // 1. 扫描内置离线自然语音包（免注册、免管理员、Win10/Win11 通用）
        if (File.Exists(AdapterDllPath) && Directory.Exists(VoicesRootPath))
        {
            foreach (var subDir in Directory.GetDirectories(VoicesRootPath).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
            {
                if (!File.Exists(Path.Combine(subDir, "Tokens.xml")) &&
                    !Directory.GetFiles(subDir, "*.bin").Any())
                    continue;

                var (friendlyName, locale, langHex) = ReadVoiceMetadata(subDir);
                list.Add(new VoiceOption
                {
                    Id = $"embedded:{Path.GetFileName(subDir)}",
                    DisplayName = $"{friendlyName} [本地离线自然语音]",
                    EngineType = VoiceEngineType.EmbeddedNatural,
                    VoicePath = subDir,
                    Locale = locale,
                    LangHex = langHex
                });
            }
        }

        // 2. 枚举本机系统 SAPI5 离线语音作为补充
        try
        {
            using var sapi = new SpeechSynthesizer();
            foreach (var installed in sapi.GetInstalledVoices())
            {
                if (!installed.Enabled) continue;
                var info = installed.VoiceInfo;
                list.Add(new VoiceOption
                {
                    Id = $"sapi:{info.Name}",
                    DisplayName = $"{info.Name} ({info.Culture.Name}) [系统语音]",
                    EngineType = VoiceEngineType.SystemSapi,
                    SapiVoiceName = info.Name,
                    Locale = info.Culture.Name
                });
            }
        }
        catch
        {
            // 忽略无 SAPI 语音的极端系统环境
        }

        return list;
    }

    public Task<SynthesizedAudio> SynthesizeAsync(VoiceOption voice, string text, double speedMultiplier, CancellationToken ct)
    {
        return Task.Run(() => SynthesizeCore(voice, text, speedMultiplier, ct), ct);
    }

    private SynthesizedAudio SynthesizeCore(VoiceOption voice, string text, double speedMultiplier, CancellationToken ct)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(NaturalVoiceEngine));
        ct.ThrowIfCancellationRequested();

        int sapiRate = SpeedToSapiRate(speedMultiplier);

        lock (_synthLock)
        {
            ct.ThrowIfCancellationRequested();

            if (voice.EngineType == VoiceEngineType.EmbeddedNatural)
                return SynthesizeEmbeddedNatural(voice, text, sapiRate, ct);

            return SynthesizeSystemSapi(voice, text, sapiRate, ct);
        }
    }

    private SynthesizedAudio SynthesizeEmbeddedNatural(VoiceOption voice, string text, int sapiRate, CancellationToken ct)
    {
        EnsureNaturalEngineLoaded(voice);

        var site = new CaptureSite(ct) { Rate = sapiRate, Volume = 100 };
        IntPtr pText = Marshal.StringToHGlobalUni(text);
        IntPtr pFrag = IntPtr.Zero;
        IntPtr pWfx = IntPtr.Zero;

        try
        {
            ushort langId = 0x0804;
            if (!string.IsNullOrWhiteSpace(voice.LangHex) &&
                ushort.TryParse(voice.LangHex, System.Globalization.NumberStyles.HexNumber, null, out ushort parsedLang))
            {
                langId = parsedLang;
            }

            var frag = new SPVTEXTFRAG
            {
                pNext = IntPtr.Zero,
                State = new SPVSTATE
                {
                    eAction = 0, // SPVA_Speak
                    LangID = langId,
                    Volume = 100,
                    RateAdj = 0
                },
                pTextStart = pText,
                ulTextLen = (uint)text.Length,
                ulTextSrcOffset = 0
            };

            pFrag = Marshal.AllocHGlobal(Marshal.SizeOf<SPVTEXTFRAG>());
            Marshal.StructureToPtr(frag, pFrag, false);

            var wfx = new WAVEFORMATEX
            {
                wFormatTag = 1,
                nChannels = 1,
                nSamplesPerSec = 24000,
                nAvgBytesPerSec = 48000,
                nBlockAlign = 2,
                wBitsPerSample = 16,
                cbSize = 0
            };
            pWfx = Marshal.AllocHGlobal(Marshal.SizeOf<WAVEFORMATEX>());
            Marshal.StructureToPtr(wfx, pWfx, false);

            var fmtGuid = SPDFID_WaveFormatEx;
            int hr = _currentNaturalEngine!.Speak(0, ref fmtGuid, pWfx, pFrag, site);
            ct.ThrowIfCancellationRequested();

            if (hr != S_OK)
                throw new InvalidOperationException($"离线语音合成失败 (HRESULT=0x{hr:X8})");

            return new SynthesizedAudio(site.Audio.ToArray(), 24000, 16, 1);
        }
        finally
        {
            if (pWfx != IntPtr.Zero) Marshal.FreeHGlobal(pWfx);
            if (pFrag != IntPtr.Zero) Marshal.FreeHGlobal(pFrag);
            Marshal.FreeHGlobal(pText);
        }
    }

    private static SynthesizedAudio SynthesizeSystemSapi(VoiceOption voice, string text, int sapiRate, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var synth = new SpeechSynthesizer();
        if (!string.IsNullOrWhiteSpace(voice.SapiVoiceName))
            synth.SelectVoice(voice.SapiVoiceName);

        synth.Rate = Math.Clamp(sapiRate, -10, 10);
        synth.Volume = 100;

        using var ms = new MemoryStream();
        synth.SetOutputToWaveStream(ms);
        synth.Speak(text);
        ct.ThrowIfCancellationRequested();

        byte[] wav = ms.ToArray();
        return ParseWavToPcm(wav);
    }

    private static SynthesizedAudio ParseWavToPcm(byte[] wav)
    {
        if (wav.Length < 44)
            return new SynthesizedAudio(Array.Empty<byte>(), 22050, 16, 1);

        int channels = BitConverter.ToInt16(wav, 22);
        int sampleRate = BitConverter.ToInt32(wav, 24);
        int bitsPerSample = BitConverter.ToInt16(wav, 34);

        // 定位 data chunk
        int pos = 12;
        while (pos + 8 <= wav.Length)
        {
            string chunkId = System.Text.Encoding.ASCII.GetString(wav, pos, 4);
            int chunkSize = BitConverter.ToInt32(wav, pos + 4);
            pos += 8;
            if (chunkId == "data")
            {
                int avail = Math.Min(Math.Max(0, chunkSize), wav.Length - pos);
                byte[] pcm = new byte[avail];
                Buffer.BlockCopy(wav, pos, pcm, 0, avail);
                return new SynthesizedAudio(pcm, sampleRate, bitsPerSample, channels);
            }
            pos += chunkSize;
        }

        byte[] fallback = new byte[wav.Length - 44];
        Buffer.BlockCopy(wav, 44, fallback, 0, fallback.Length);
        return new SynthesizedAudio(fallback, sampleRate, bitsPerSample, channels);
    }

    private void EnsureNaturalEngineLoaded(VoiceOption voice)
    {
        if (_currentNaturalEngine != null &&
            string.Equals(_loadedVoicePath, voice.VoicePath, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        ReleaseCurrentNaturalEngine();

        if (_classFactory == null)
        {
            if (!File.Exists(AdapterDllPath))
                throw new FileNotFoundException($"未找到离线语音适配器：{AdapterDllPath}");

            _adapterModule = LoadLibraryEx(AdapterDllPath, IntPtr.Zero, LOAD_WITH_ALTERED_SEARCH_PATH);
            if (_adapterModule == IntPtr.Zero)
                throw new InvalidOperationException($"加载 NaturalVoiceSAPIAdapter.dll 失败 (Win32={Marshal.GetLastWin32Error()})");

            IntPtr pFn = GetProcAddress(_adapterModule, "DllGetClassObject");
            if (pFn == IntPtr.Zero)
                throw new InvalidOperationException("NaturalVoiceSAPIAdapter.dll 缺少 DllGetClassObject 导出。");

            var getClassObj = Marshal.GetDelegateForFunctionPointer<DllGetClassObjectDelegate>(pFn);
            var clsid = CLSID_NaturalVoiceTTSEngine;
            var iidCf = IID_IClassFactory;
            int hrCf = getClassObj(ref clsid, ref iidCf, out IntPtr pCf);
            if (hrCf != S_OK)
                throw new InvalidOperationException($"初始化语音工厂失败 (HRESULT=0x{hrCf:X8})");

            _classFactory = (IClassFactory)Marshal.GetObjectForIUnknown(pCf);
            Marshal.Release(pCf);
        }

        var iidUnk = IID_IUnknown;
        int hr = _classFactory.CreateInstance(IntPtr.Zero, ref iidUnk, out IntPtr pObj);
        if (hr != S_OK)
            throw new InvalidOperationException($"创建离线语音引擎实例失败 (HRESULT=0x{hr:X8})");

        object obj = Marshal.GetObjectForIUnknown(pObj);
        Marshal.Release(pObj);

        var withToken = (ISpObjectWithToken)obj;
        var engine = (ISpTTSEngine)obj;
        var token = new MemoryVoiceToken($"LocalVoice\\{Path.GetFileName(voice.VoicePath)}", voice.VoicePath, voice.LangHex, voice.Locale);

        hr = withToken.SetObjectToken(token);
        if (hr != S_OK)
        {
            Marshal.ReleaseComObject(obj);
            throw new InvalidOperationException($"加载离线语音模型失败 (HRESULT=0x{hr:X8})，请确认语音路径不含中文：{voice.VoicePath}");
        }

        _currentComEngineObj = obj;
        _currentNaturalEngine = engine;
        _loadedVoicePath = voice.VoicePath;
    }

    private void ReleaseCurrentNaturalEngine()
    {
        if (_currentComEngineObj != null)
        {
            try { Marshal.ReleaseComObject(_currentComEngineObj); } catch { }
            _currentComEngineObj = null;
        }
        _currentNaturalEngine = null;
        _loadedVoicePath = null;
    }

    private static (string friendlyName, string locale, string langHex) ReadVoiceMetadata(string voiceDir)
    {
        string folderName = Path.GetFileName(voiceDir);
        string locale = "zh-CN";
        string langHex = "804";
        string? nameFromXml = null;

        string tokensXml = Path.Combine(voiceDir, "Tokens.xml");
        if (File.Exists(tokensXml))
        {
            try
            {
                var doc = XDocument.Load(tokensXml);
                var attrs = doc.Descendants("Attribute")
                    .ToDictionary(
                        e => (string?)e.Attribute("name") ?? "",
                        e => (string?)e.Attribute("value") ?? "",
                        StringComparer.OrdinalIgnoreCase);

                if (attrs.TryGetValue("Language", out var lang) && !string.IsNullOrWhiteSpace(lang))
                    langHex = lang.Split(';')[0].Trim();
                if (attrs.TryGetValue("Name", out var nm) && !string.IsNullOrWhiteSpace(nm))
                    nameFromXml = nm;
            }
            catch
            {
                // 忽略解析异常，使用目录名兜底
            }
        }

        if (folderName.Contains("Xiaoxiao", StringComparison.OrdinalIgnoreCase))
            return ("晓晓 · 女声", "zh-CN", langHex);
        if (folderName.Contains("Yunxi", StringComparison.OrdinalIgnoreCase))
            return ("云希 · 男声", "zh-CN", langHex);
        if (folderName.Contains("Xiaoyi", StringComparison.OrdinalIgnoreCase))
            return ("晓伊 · 女声", "zh-CN", langHex);
        if (folderName.Contains("Yunjian", StringComparison.OrdinalIgnoreCase))
            return ("云健 · 男声", "zh-CN", langHex);

        return (nameFromXml ?? folderName, locale, langHex);
    }

    public static int SpeedToSapiRate(double speed)
    {
        if (speed >= 1.0)
            return (int)Math.Round(Math.Clamp((speed - 1.0) / 0.15, 0, 10));
        return (int)Math.Round(Math.Clamp((speed - 1.0) / 0.10, -5, 0));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        lock (_synthLock)
        {
            ReleaseCurrentNaturalEngine();
            if (_classFactory != null)
            {
                try { Marshal.ReleaseComObject(_classFactory); } catch { }
                _classFactory = null;
            }
        }
    }

    #region COM Definitions

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("00000001-0000-0000-C000-000000000046")]
    private interface IClassFactory
    {
        [PreserveSig] int CreateInstance(IntPtr pUnkOuter, ref Guid riid, out IntPtr ppvObject);
        [PreserveSig] int LockServer([MarshalAs(UnmanagedType.Bool)] bool fLock);
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("14056581-E16C-11D2-BB90-00C04F8EE6C0")]
    private interface ISpDataKey
    {
        [PreserveSig] int SetData([MarshalAs(UnmanagedType.LPWStr)] string pszValueName, uint cbData, IntPtr pData);
        [PreserveSig] int GetData([MarshalAs(UnmanagedType.LPWStr)] string pszValueName, ref uint pcbData, IntPtr pData);
        [PreserveSig] int SetStringValue([MarshalAs(UnmanagedType.LPWStr)] string? pszValueName, [MarshalAs(UnmanagedType.LPWStr)] string pszValue);
        [PreserveSig] int GetStringValue([MarshalAs(UnmanagedType.LPWStr)] string? pszValueName, out IntPtr ppszValue);
        [PreserveSig] int SetDWORD([MarshalAs(UnmanagedType.LPWStr)] string pszValueName, uint dwValue);
        [PreserveSig] int GetDWORD([MarshalAs(UnmanagedType.LPWStr)] string pszValueName, out uint pdwValue);
        [PreserveSig] int OpenKey([MarshalAs(UnmanagedType.LPWStr)] string pszSubKeyName, out ISpDataKey? ppSubKey);
        [PreserveSig] int CreateKey([MarshalAs(UnmanagedType.LPWStr)] string pszSubKey, out ISpDataKey? ppSubKey);
        [PreserveSig] int DeleteKey([MarshalAs(UnmanagedType.LPWStr)] string pszSubKey);
        [PreserveSig] int DeleteValue([MarshalAs(UnmanagedType.LPWStr)] string pszValueName);
        [PreserveSig] int EnumKeys(uint Index, out IntPtr ppszSubKeyName);
        [PreserveSig] int EnumValues(uint Index, out IntPtr ppszValueName);
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("14056589-E16C-11D2-BB90-00C04F8EE6C0")]
    private interface ISpObjectToken : ISpDataKey
    {
        [PreserveSig] new int SetData([MarshalAs(UnmanagedType.LPWStr)] string pszValueName, uint cbData, IntPtr pData);
        [PreserveSig] new int GetData([MarshalAs(UnmanagedType.LPWStr)] string pszValueName, ref uint pcbData, IntPtr pData);
        [PreserveSig] new int SetStringValue([MarshalAs(UnmanagedType.LPWStr)] string? pszValueName, [MarshalAs(UnmanagedType.LPWStr)] string pszValue);
        [PreserveSig] new int GetStringValue([MarshalAs(UnmanagedType.LPWStr)] string? pszValueName, out IntPtr ppszValue);
        [PreserveSig] new int SetDWORD([MarshalAs(UnmanagedType.LPWStr)] string pszValueName, uint dwValue);
        [PreserveSig] new int GetDWORD([MarshalAs(UnmanagedType.LPWStr)] string pszValueName, out uint pdwValue);
        [PreserveSig] new int OpenKey([MarshalAs(UnmanagedType.LPWStr)] string pszSubKeyName, out ISpDataKey? ppSubKey);
        [PreserveSig] new int CreateKey([MarshalAs(UnmanagedType.LPWStr)] string pszSubKey, out ISpDataKey? ppSubKey);
        [PreserveSig] new int DeleteKey([MarshalAs(UnmanagedType.LPWStr)] string pszSubKey);
        [PreserveSig] new int DeleteValue([MarshalAs(UnmanagedType.LPWStr)] string pszValueName);
        [PreserveSig] new int EnumKeys(uint Index, out IntPtr ppszSubKeyName);
        [PreserveSig] new int EnumValues(uint Index, out IntPtr ppszValueName);

        [PreserveSig] int SetId([MarshalAs(UnmanagedType.LPWStr)] string? pszCategoryId, [MarshalAs(UnmanagedType.LPWStr)] string pszTokenId, [MarshalAs(UnmanagedType.Bool)] bool fCreateIfNotExist);
        [PreserveSig] int GetId(out IntPtr ppszCoMemTokenId);
        [PreserveSig] int GetCategory(out IntPtr ppTokenCategory);
        [PreserveSig] int CreateInstance(IntPtr pUnkOuter, uint dwClsContext, ref Guid riid, out IntPtr ppvObject);
        [PreserveSig] int GetStorageFileName(ref Guid clsidCaller, [MarshalAs(UnmanagedType.LPWStr)] string pszValueName, [MarshalAs(UnmanagedType.LPWStr)] string? pszFileNameSpecifier, uint nFolder, out IntPtr ppszFilePath);
        [PreserveSig] int RemoveStorageFileName(ref Guid clsidCaller, [MarshalAs(UnmanagedType.LPWStr)] string pszKeyName, [MarshalAs(UnmanagedType.Bool)] bool fDeleteFile);
        [PreserveSig] int Remove(IntPtr pclsidCaller);
        [PreserveSig] int IsUISupported([MarshalAs(UnmanagedType.LPWStr)] string pszTypeOfUI, IntPtr pvExtraData, uint cbExtraData, IntPtr punkObject, out int pfSupported);
        [PreserveSig] int DisplayUI(IntPtr hwndParent, [MarshalAs(UnmanagedType.LPWStr)] string pszTitle, [MarshalAs(UnmanagedType.LPWStr)] string pszTypeOfUI, IntPtr pvExtraData, uint cbExtraData, IntPtr punkObject);
        [PreserveSig] int MatchesAttributes([MarshalAs(UnmanagedType.LPWStr)] string pszAttributes, out int pfMatches);
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("5B559F40-E952-11D2-BB91-00C04F8EE6C0")]
    private interface ISpObjectWithToken
    {
        [PreserveSig] int SetObjectToken(ISpObjectToken pToken);
        [PreserveSig] int GetObjectToken(out ISpObjectToken ppToken);
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("9880499B-CCE9-11D2-B503-00C04F797396")]
    private interface ISpTTSEngineSite
    {
        [PreserveSig] int AddEvents(IntPtr pEventArray, uint ulCount);
        [PreserveSig] int GetEventInterest(out ulong pullEventInterest);
        [PreserveSig] uint GetActions();
        [PreserveSig] int Write(IntPtr pBuff, uint cb, out uint pcbWritten);
        [PreserveSig] int GetRate(out int pRateAdjust);
        [PreserveSig] int GetVolume(out ushort pusVolume);
        [PreserveSig] int GetSkipInfo(out int peType, out int plNumItems);
        [PreserveSig] int CompleteSkip(int ulNumSkipped);
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("A74D7C8E-4CC5-4F2F-A6EB-804DEE18500E")]
    private interface ISpTTSEngine
    {
        [PreserveSig] int Speak(uint dwSpeakFlags, ref Guid rguidFormatId, IntPtr pWaveFormatEx, IntPtr pTextFragList, ISpTTSEngineSite pOutputSite);
        [PreserveSig] int GetOutputFormat(ref Guid pTargetFmtId, IntPtr pTargetWaveFormatEx, out Guid pOutputFormatId, out IntPtr ppCoMemOutputWaveFormatEx);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SPVPITCH { public int MiddleAdj; public int RangeAdj; }

    [StructLayout(LayoutKind.Sequential)]
    private struct SPVCONTEXT { public IntPtr pCategory; public IntPtr pBefore; public IntPtr pAfter; }

    [StructLayout(LayoutKind.Sequential)]
    private struct SPVSTATE
    {
        public int eAction;
        public ushort LangID;
        public ushort wReserved;
        public int EmphAdj;
        public int RateAdj;
        public uint Volume;
        public SPVPITCH PitchAdj;
        public uint SilenceMSecs;
        public IntPtr pPhoneIds;
        public SPVCONTEXT Context;
        public int ePartOfSpeech;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SPVTEXTFRAG
    {
        public IntPtr pNext;
        public SPVSTATE State;
        public IntPtr pTextStart;
        public uint ulTextLen;
        public uint ulTextSrcOffset;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WAVEFORMATEX
    {
        public ushort wFormatTag;
        public ushort nChannels;
        public uint nSamplesPerSec;
        public uint nAvgBytesPerSec;
        public ushort nBlockAlign;
        public ushort wBitsPerSample;
        public ushort cbSize;
    }

    private class MemoryDataKey : ISpDataKey
    {
        private readonly Dictionary<string, string> _strings = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, uint> _dwords = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, MemoryDataKey> _subKeys = new(StringComparer.OrdinalIgnoreCase);

        public MemoryDataKey AddString(string k, string v) { _strings[k] = v; return this; }
        public MemoryDataKey AddSubKey(string k, MemoryDataKey sub) { _subKeys[k] = sub; return this; }

        public int SetData(string pszValueName, uint cbData, IntPtr pData) => E_NOTIMPL;
        public int GetData(string pszValueName, ref uint pcbData, IntPtr pData) => SPERR_NOT_FOUND;
        public int SetStringValue(string? pszValueName, string pszValue) { _strings[pszValueName ?? ""] = pszValue; return S_OK; }
        public int GetStringValue(string? pszValueName, out IntPtr ppszValue)
        {
            if (_strings.TryGetValue(pszValueName ?? "", out var v))
            {
                ppszValue = Marshal.StringToCoTaskMemUni(v);
                return S_OK;
            }
            ppszValue = IntPtr.Zero;
            return SPERR_NOT_FOUND;
        }
        public int SetDWORD(string pszValueName, uint dwValue) { _dwords[pszValueName] = dwValue; return S_OK; }
        public int GetDWORD(string pszValueName, out uint pdwValue)
        {
            if (_dwords.TryGetValue(pszValueName, out pdwValue)) return S_OK;
            pdwValue = 0;
            return SPERR_NOT_FOUND;
        }
        public int OpenKey(string pszSubKeyName, out ISpDataKey? ppSubKey)
        {
            if (_subKeys.TryGetValue(pszSubKeyName, out var sub)) { ppSubKey = sub; return S_OK; }
            ppSubKey = null;
            return SPERR_NOT_FOUND;
        }
        public int CreateKey(string pszSubKey, out ISpDataKey? ppSubKey) { ppSubKey = null; return E_NOTIMPL; }
        public int DeleteKey(string pszSubKey) => E_NOTIMPL;
        public int DeleteValue(string pszValueName) => E_NOTIMPL;
        public int EnumKeys(uint Index, out IntPtr ppszSubKeyName) { ppszSubKeyName = IntPtr.Zero; return SPERR_NOT_FOUND; }
        public int EnumValues(uint Index, out IntPtr ppszValueName) { ppszValueName = IntPtr.Zero; return SPERR_NOT_FOUND; }
    }

    private sealed class MemoryVoiceToken : MemoryDataKey, ISpObjectToken
    {
        private readonly string _id;
        public MemoryVoiceToken(string id, string voicePath, string langHex, string locale)
        {
            _id = id;
            AddSubKey("NaturalVoiceConfig", new MemoryDataKey().AddString("Path", voicePath));
            AddSubKey("Attributes", new MemoryDataKey().AddString("Language", langHex).AddString("Locale", locale));
        }
        public int SetId(string? pszCategoryId, string pszTokenId, bool fCreateIfNotExist) => S_OK;
        public int GetId(out IntPtr ppszCoMemTokenId) { ppszCoMemTokenId = Marshal.StringToCoTaskMemUni(_id); return S_OK; }
        public int GetCategory(out IntPtr ppTokenCategory) { ppTokenCategory = IntPtr.Zero; return E_NOTIMPL; }
        public int CreateInstance(IntPtr pUnkOuter, uint dwClsContext, ref Guid riid, out IntPtr ppvObject) { ppvObject = IntPtr.Zero; return E_NOTIMPL; }
        public int GetStorageFileName(ref Guid clsidCaller, string pszValueName, string? pszFileNameSpecifier, uint nFolder, out IntPtr ppszFilePath) { ppszFilePath = IntPtr.Zero; return E_NOTIMPL; }
        public int RemoveStorageFileName(ref Guid clsidCaller, string pszKeyName, bool fDeleteFile) => E_NOTIMPL;
        public int Remove(IntPtr pclsidCaller) => E_NOTIMPL;
        public int IsUISupported(string pszTypeOfUI, IntPtr pvExtraData, uint cbExtraData, IntPtr punkObject, out int pfSupported) { pfSupported = 0; return S_OK; }
        public int DisplayUI(IntPtr hwndParent, string pszTitle, string pszTypeOfUI, IntPtr pvExtraData, uint cbExtraData, IntPtr punkObject) => E_NOTIMPL;
        public int MatchesAttributes(string pszAttributes, out int pfMatches) { pfMatches = 1; return S_OK; }
    }

    private sealed class CaptureSite : ISpTTSEngineSite
    {
        private readonly CancellationToken _ct;
        public MemoryStream Audio { get; } = new();
        public int Rate { get; set; }
        public ushort Volume { get; set; } = 100;

        public CaptureSite(CancellationToken ct) => _ct = ct;

        public int AddEvents(IntPtr pEventArray, uint ulCount) => S_OK;
        public int GetEventInterest(out ulong pullEventInterest) { pullEventInterest = 0; return S_OK; }
        public uint GetActions() => _ct.IsCancellationRequested ? SPVES_ABORT : 0;
        public int Write(IntPtr pBuff, uint cb, out uint pcbWritten)
        {
            if (_ct.IsCancellationRequested)
            {
                pcbWritten = 0;
                return S_OK;
            }
            byte[] buf = new byte[cb];
            Marshal.Copy(pBuff, buf, 0, (int)cb);
            Audio.Write(buf, 0, (int)cb);
            pcbWritten = cb;
            return S_OK;
        }
        public int GetRate(out int pRateAdjust) { pRateAdjust = Rate; return S_OK; }
        public int GetVolume(out ushort pusVolume) { pusVolume = Volume; return S_OK; }
        public int GetSkipInfo(out int peType, out int plNumItems) { peType = 0; plNumItems = 0; return S_OK; }
        public int CompleteSkip(int ulNumSkipped) => S_OK;
    }

    #endregion
}
