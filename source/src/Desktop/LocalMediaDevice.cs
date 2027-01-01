using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using MultiTunnelDL.Core;

internal sealed class LocalMediaDevice : IPlaybackDevice
{
    private readonly string alias = "mtdl" + Guid.NewGuid().ToString("N");
    private readonly Stopwatch elapsed = new();
    private WavePreview? wave;
    private IDisposable? priority;
    private bool opened;
    private int start;
    public int Duration { get; private set; }
    public bool Muted => wave != null;
    public string Explanation { get; private set; } = "";
    public int Position => wave == null ? Math.Clamp(Read("position"),0,Duration)
        : (int)Math.Min(Duration, start + elapsed.ElapsedMilliseconds);
    public bool Stopped => Muted ? Position == Duration : Call("status " + alias + " mode") == "stopped";

    public LocalMediaDevice(Engine engine, string id, IntPtr parent)
    {
        string path = engine.LocalPlaybackFile(id);
        bool wav = Path.GetExtension(path).Equals(".wav", StringComparison.OrdinalIgnoreCase);
        string child = parent == IntPtr.Zero ? "" : " style child parent " + parent.ToInt64().ToString(CultureInfo.InvariantCulture);
        try
        {
            if (wav && waveOutGetNumDevs() == 0)
            {
                Preview(engine,id,I18n.Get("No audio output in this session.", "6092cbf00dbc"));
                return;
            }
            if(parent!=IntPtr.Zero)priority=PlaybackPriority.StartVideo();
            try { Open(path,wav ? "waveaudio" : "mpegvideo",child); }
            catch (MediaError e) when (wav && e.Code == 326)
            {
                // The WaveAudio driver may reject a format that the Windows media decoder can render.
                Dispose();
                try { Open(path,"mpegvideo",child); }
                catch (MediaError)
                {
                    Dispose();
                    Preview(engine,id,I18n.Get("Windows cannot output this sound format here.", "10afb87b27e5"));
                }
            }
        }
        catch { Dispose(); throw; }
    }

    private void Open(string path, string driver, string child)
    {
        Call($"open \"{path}\" type {driver} alias {alias}{child}");
        opened = true;
        Call("set " + alias + " time format milliseconds");
        Duration = Read("length");
        if (Duration <= 0) throw new IOException(I18n.Get("Windows could not determine the duration of play.", "ce72d70e20a2"));
    }

    private void Preview(Engine engine, string id, string reason)
    {
        wave = engine.OpenWavePreview(id);
        Duration = wave.Format.DurationMs;
        Explanation = (I18n.Get("Without sound ·", "19a8b825947b") + " ") + reason + (" " + I18n.Get("Waveform and text run locally.", "a41139b939c8"));
    }

    public void Peaks(int position, Span<float> values)
    {
        if (wave != null) wave.ReadPeaks(position,values);
        else values.Clear();
    }

    public void Move(int value, bool play)
    {
        if (wave != null)
        {
            start = value;
            elapsed.Reset();
            if (play) elapsed.Start();
        }
        else Call(play ? $"play {alias} from {value}" : $"seek {alias} to {value}");
    }

    public int Pause()
    {
        if (wave != null) elapsed.Stop();
        else Call("pause " + alias);
        return Position;
    }

    public void Fit(Size area)
    {
        if (!opened || area.Width < 2 || area.Height < 2) return;
        string[] source = Call("where " + alias + " source").Split(' ',StringSplitOptions.RemoveEmptyEntries);
        double scale = source.Length == 4 && int.TryParse(source[2],out int w) && int.TryParse(source[3],out int h)
            && w > 0 && h > 0 ? (double)w / h : 16.0 / 9;
        int width = Math.Clamp((int)(area.Height * scale), 1, area.Width);
        int height = Math.Clamp((int)(width / scale), 1, area.Height);
        Call($"put {alias} destination at {(area.Width-width)/2} {(area.Height-height)/2} {width} {height}");
    }

    private int Read(string what) => int.Parse(Call("status " + alias + " " + what),CultureInfo.InvariantCulture);

    private sealed class MediaError(uint code,string reason) : IOException(reason)
    {
        public uint Code { get; } = code;
    }

    [DllImport("winmm.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    private static extern uint mciSendStringW(string command,StringBuilder result,int length,IntPtr callback);
    [DllImport("winmm.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    private static extern bool mciGetErrorStringW(uint code,StringBuilder result,int length);
    [DllImport("winmm.dll",ExactSpelling=true)]
    private static extern uint waveOutGetNumDevs();

    private static string Call(string command)
    {
        var result = new StringBuilder(512);
        uint error = mciSendStringW(command,result,result.Capacity,IntPtr.Zero);
        if (error == 0) return result.ToString().Trim().ToLowerInvariant();
        uint code = error & 65535;
        string reason = code == 326 && waveOutGetNumDevs() == 0
            ? I18n.Get("No audio output in this session. Connect output and play again.", "b406f11c7dec")
            : mciGetErrorStringW(error,result,result.Capacity) ? result.ToString().Trim()
            : I18n.Get("Windows cannot reproduce this file here.", "df65fc23979f");
        throw new MediaError(code,$"{reason} (MCI {code})");
    }

    public void Dispose()
    {
        Interlocked.Exchange(ref priority,null)?.Dispose();
        wave?.Dispose();
        wave = null;
        elapsed.Reset();
        if (opened) mciSendStringW("close " + alias,new StringBuilder(32),32,IntPtr.Zero);
        opened = false;
    }
}
