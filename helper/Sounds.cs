// Plays sounds from their cards. Opening a sound takes half a second and starting an open one takes none, so
// the sounds on the screen are opened ahead of time, from a copy, so that the file itself stays free.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Media;
using System.Windows.Threading;

class Sounds
{
    class Track
    {
        public string Path, Copy;
        public MediaPlayer Player;
        public double Length, SeekTo = -1;
        public long LastUsed;
    }

    /// For tests.
    public static readonly bool Silent = Environment.GetEnvironmentVariable("SHOWTIME_SILENT") != null;

    const int MostOpen = 6;
    const long LargestCopy = 40L << 20;
    static readonly double[] Speeds = { 1, 1.25, 1.5, 2 };

    readonly string folder;
    readonly Action<object[]> send;
    readonly Dictionary<string, Track> tracks = new Dictionary<string, Track>(StringComparer.OrdinalIgnoreCase);
    readonly DispatcherTimer clock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
    readonly Stopwatch sinceChange = Stopwatch.StartNew();
    Track current;
    int speed;
    long counter;
    double lastPosition;

    public bool Playing { get; private set; }

    public Sounds(string folder, Action<object[]> send)
    {
        this.folder = folder;
        this.send = send;
        foreach (var old in Directory.GetFiles(folder, "sound-*")) TryDelete(old);
        clock.Tick += delegate { Report(); };
    }

    public void Load(string path)
    {
        var file = new FileInfo(path);
        if (!file.Exists || file.Length > LargestCopy) return;
        Track open;
        if (tracks.TryGetValue(path, out open))
        {
            if (open == current) return;
            Close(open);
        }
        var others = tracks.Values.Where(t => t != current).OrderBy(t => t.LastUsed).ToArray();
        foreach (var track in others.Take(Math.Max(0, tracks.Count - MostOpen + 1))) Close(track);
        string copy = Path.Combine(folder, "sound-" + (++counter) + file.Extension);
        File.Copy(path, copy, true);
        File.SetAttributes(copy, FileAttributes.Normal);
        Open(path, copy);
    }

    public void Toggle(string path)
    {
        bool same = current != null && current.Path == path;
        Select(path);
        SetPlaying(!same || !Playing);
    }

    public void Seek(string path, double place)
    {
        Select(path);
        if (current.Length > 0) MoveTo(current, place);
        else current.SeekTo = place;
        SetPlaying(true);
    }

    public void NextSpeed()
    {
        speed = (speed + 1) % Speeds.Length;
        clock.Interval = TimeSpan.FromSeconds(1 / Speeds[speed]);
        if (current != null) current.Player.SpeedRatio = Speeds[speed];
        Report();
    }

    public void Pause() { if (Playing) SetPlaying(false); }
    public void Stop() { Pause(); }

    Track Open(string path, string copy)
    {
        var track = new Track { Path = path, Copy = copy, Player = new MediaPlayer { Volume = Silent ? 0 : 1 }, LastUsed = ++counter };
        tracks[path] = track;
        track.Player.MediaOpened += delegate
        {
            track.Length = track.Player.NaturalDuration.HasTimeSpan ? track.Player.NaturalDuration.TimeSpan.TotalSeconds : 0;
            if (track.SeekTo >= 0) MoveTo(track, track.SeekTo);
            track.SeekTo = -1;
            if (track != current) return;
            track.Player.SpeedRatio = Speeds[speed];
            Report();
        };
        track.Player.MediaEnded += delegate
        {
            if (track != current) return;
            lastPosition = 0;
            sinceChange.Restart();
            track.Player.Position = TimeSpan.Zero;
            SetPlaying(false);
        };
        track.Player.MediaFailed += delegate
        {
            if (track == current)
            {
                Playing = false;
                clock.Stop();
                current = null;
                send(new object[] { "error", track.Path });
            }
            Close(track);
        };
        track.Player.Open(new Uri(copy ?? path));
        track.Player.Pause();
        return track;
    }

    void Close(Track track)
    {
        track.Player.Close();
        tracks.Remove(track.Path);
        if (track.Copy != null) TryDelete(track.Copy);
    }

    static void TryDelete(string file)
    {
        try { File.Delete(file); }
        catch (IOException) { }
    }

    void Select(string path)
    {
        Track track;
        if (!tracks.TryGetValue(path, out track)) track = Open(path, null);
        if (current == track) return;
        if (current != null && Playing)
        {
            lastPosition = current.Player.Position.TotalSeconds;
            SetPlaying(false);
        }
        current = track;
        current.LastUsed = ++counter;
        lastPosition = current.Player.Position.TotalSeconds;
    }

    void MoveTo(Track track, double place)
    {
        double second = track.Length * Math.Max(0, Math.Min(0.995, place));
        track.Player.Position = TimeSpan.FromSeconds(second);
        if (track != current) return;
        lastPosition = second;
        sinceChange.Restart();
    }

    void SetPlaying(bool play)
    {
        Playing = play;
        if (play)
        {
            sinceChange.Restart();
            current.Player.Play();
            current.Player.SpeedRatio = Speeds[speed];
            clock.Start();
        }
        else
        {
            current.Player.Pause();
            clock.Stop();
        }
        Report();
    }

    void Report()
    {
        string rate = Speeds[speed].ToString(CultureInfo.InvariantCulture);
        if (current == null)
        {
            send(new object[] { "sound", "", 0, 0, 0, rate });
            return;
        }
        // Right after a start or a jump the player still answers zero or the old place.
        double position = current.Player.Position.TotalSeconds;
        if (sinceChange.ElapsedMilliseconds < 350 && Math.Abs(position - lastPosition) > 0.4) position = lastPosition;
        else lastPosition = position;
        send(new object[] { "sound", current.Path, Seconds(position), Seconds(current.Length), Playing ? 1 : 0, rate });
    }

    static string Seconds(double value) { return value.ToString("0.###", CultureInfo.InvariantCulture); }
}
