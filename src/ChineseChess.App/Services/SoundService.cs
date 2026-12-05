using System.Runtime.InteropServices;

namespace ChineseChess.App.Services;

/// <summary>
/// 音效服务：走子 / 吃子 / 将军 / 胜 / 负五种提示音。
/// <para>
/// 当前是不依赖任何外部音频资源的最小可用实现：用系统蜂鸣器按「频率 + 时长」区分提示音。
/// Windows 走 kernel32.Beep（GUI 进程也可用）；其他平台没有带频率的系统蜂鸣接口，
/// 只向标准错误输出终端响铃符，多数桌面环境听不到——这些平台上的反馈以界面文字和棋盘标记为准。
/// 发声在线程池里串行执行，不阻塞界面线程；蜂鸣不可用时写一行诊断日志，不弹错。
/// </para>
/// </summary>
public sealed class SoundService
{
    public enum Cue { Move, Capture, Check, Win, Lose }

    /// <summary>当前平台是否有可用的发声通道（仅供诊断 / 测试断言，不代表一定听得到）。</summary>
    // Linux 分支只向标准错误写响铃符，GUI 进程通常没有终端，不能算作可用发声通道。
    public static bool IsPlatformCapable => OperatingSystem.IsWindows();

    public bool Enabled { get; set; } = true;

    // 所有提示音共用一个闸门，保证连续两次提示音按顺序播放而不重叠。
    private static readonly SemaphoreSlim Gate = new(1, 1);

    private static readonly (int Frequency, int DurationMs)[] MoveTones = [(520, 55)];
    private static readonly (int Frequency, int DurationMs)[] CaptureTones = [(330, 45), (262, 70)];
    private static readonly (int Frequency, int DurationMs)[] CheckTones = [(784, 90), (988, 120)];
    private static readonly (int Frequency, int DurationMs)[] WinTones = [(523, 90), (659, 90), (784, 90), (1047, 180)];
    private static readonly (int Frequency, int DurationMs)[] LoseTones = [(392, 110), (330, 110), (262, 220)];

    /// <summary>播放一个提示音。不会抛异常；禁用时什么都不做。</summary>
    public void Play(Cue cue)
    {
        if (!Enabled) return;

        var tones = cue switch
        {
            Cue.Capture => CaptureTones,
            Cue.Check => CheckTones,
            Cue.Win => WinTones,
            Cue.Lose => LoseTones,
            _ => MoveTones
        };
        _ = Task.Run(() => PlaySerialized(tones));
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
            // 没有蜂鸣器 / 平台不支持：留下诊断，反馈仍由界面文字与棋盘标记承担。
            System.Diagnostics.Debug.WriteLine($"提示音播放失败：{ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            Gate.Release();
        }
    }

    private static void Beep(int frequency, int durationMs)
    {
        if (OperatingSystem.IsWindows())
        {
            BeepWin32(frequency, durationMs);
            return;
        }
        // 非 Windows 平台没有带频率的系统蜂鸣接口：输出一个终端响铃符，能否听到取决于终端设置。
        Console.Error.Write('\a');
    }

    [DllImport("kernel32.dll", EntryPoint = "Beep", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BeepWin32(int dwFreq, int dwDuration);
}
