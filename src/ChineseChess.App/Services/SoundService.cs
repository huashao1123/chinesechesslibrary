using System.Runtime.InteropServices;

namespace ChineseChess.App.Services;

/// <summary>
/// 音效服务：走子 / 吃子 / 将军 / 胜 / 负五种提示音。
/// <para>
/// 吃子 / 将军 / 胜负都改用提前合成好的中文语音 wav（Assets/voice_*.wav），
/// 由 Windows 自带 TTS（Microsoft Huihui）生成，离线、无版权风险、音质稳定。
/// 只有普通走子仍用系统蜂鸣器。
/// </para>
/// <para>
/// 播放走 winmm.PlaySoundW 的 SND_MEMORY：直接从嵌入式资源字节播放，不写临时文件。
/// 发声在线程池里串行执行，不阻塞界面线程；失败时写诊断日志，不弹错。
/// </para>
/// </summary>
public sealed class SoundService
{
    public enum Cue { Move, Capture, Check, Win, Lose }

    /// <summary>当前平台是否有可用的发声通道（仅供诊断 / 测试断言，不代表一定听得到）。</summary>
    public static bool IsPlatformCapable => OperatingSystem.IsWindows();

    public bool Enabled { get; set; } = true;

    // 所有提示音共用一个闸门，保证连续两次提示音按顺序播放而不重叠。
    private static readonly SemaphoreSlim Gate = new(1, 1);

    private static readonly (int Frequency, int DurationMs)[] MoveTones = [(520, 55)];

    // 嵌入式语音资源（AvaloniaResource，由 csproj 的 Assets\** 规则打包）。
    private const string CaptureVoiceResource = "avares://ChineseChess.App/Assets/voice_capture.wav";
    private const string CheckVoiceResource = "avares://ChineseChess.App/Assets/voice_check.wav";
    private const string WinVoiceResource = "avares://ChineseChess.App/Assets/voice_win.wav";
    private const string LoseVoiceResource = "avares://ChineseChess.App/Assets/voice_lose.wav";

    /// <summary>播放一个提示音。不会抛异常；禁用时什么都不做。</summary>
    public void Play(Cue cue)
    {
        if (!Enabled) return;

        switch (cue)
        {
            case Cue.Capture:
                _ = Task.Run(() => PlayVoiceSerialized(CaptureVoiceResource));
                break;
            case Cue.Check:
                _ = Task.Run(() => PlayVoiceSerialized(CheckVoiceResource));
                break;
            case Cue.Win:
                _ = Task.Run(() => PlayVoiceSerialized(WinVoiceResource));
                break;
            case Cue.Lose:
                _ = Task.Run(() => PlayVoiceSerialized(LoseVoiceResource));
                break;
            default:
                _ = Task.Run(() => PlaySerialized(MoveTones));
                break;
        }
    }

    private static async Task PlayVoiceSerialized(string resourceUri)
    {
        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (OperatingSystem.IsWindows())
            {
                var wav = LoadResource(resourceUri);
                if (wav is not null)
                {
                    // SND_MEMORY(0x4) | SND_NODEFAULT(0x2)：从内存字节同步播放、不回退默认音。
                    // 绝不能用 SND_ASYNC：它立即返回，而托管 byte[] 没有固定，播放期间可能被 GC 移动/回收，
                    // 导致语音中断或访问已释放内存。本方法跑在线程池，且 Gate 串行化，同步播放不会卡 UI。
                    PlaySoundMemory(wav, IntPtr.Zero, 0x4 | 0x2);
                    return;
                }
            }
            // 非 Windows 或资源缺失：退回蜂鸣，保证仍有反馈。
            Beep(440, 120);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"语音播放失败：{ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            Gate.Release();
        }
    }

    private static async Task PlaySerialized((int Frequency, int DurationMs)[] tones)
    {
        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            foreach (var (frequency, duration) in tones) Beep(frequency, duration);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"提示音播放失败：{ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            Gate.Release();
        }
    }

    private static byte[]? LoadResource(string uri)
    {
        try
        {
            using var stream = Avalonia.Platform.AssetLoader.Open(new Uri(uri));
            using var ms = new MemoryStream();
            stream.CopyTo(ms);
            return ms.ToArray();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"读取语音资源失败：{ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }

    private static void Beep(int frequency, int durationMs)
    {
        if (OperatingSystem.IsWindows())
        {
            BeepWin32(frequency, durationMs);
            return;
        }
        Console.Error.Write('\a');
    }

    [DllImport("kernel32.dll", EntryPoint = "Beep", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BeepWin32(int dwFreq, int dwDuration);

    // PlaySoundW 的 SND_MEMORY 模式：pszSound 指向内存中的 wav 字节。
    [DllImport("winmm.dll", EntryPoint = "PlaySoundW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PlaySoundMemory(byte[] pszSound, IntPtr hmod, uint fdwSound);
}
