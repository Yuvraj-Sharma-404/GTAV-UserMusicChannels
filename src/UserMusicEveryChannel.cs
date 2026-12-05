using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using System.Windows.Media;
using System.Windows.Threading;
using GTA;
using GTA.Input;
using GTA.Native;
using GTA.UI;

namespace UserMusicEveryChannel
{
    public class RadioReplacerScript : Script
    {
        private sealed class StationSlot
        {
            public string TrackPath;
            public double TrackDurationSec;
            public double StartOffsetSec;
            public DateTime StartedUtc;
            public bool HasDuration;
        }

        private sealed class ChannelConfig
        {
            public string StationId;
            public string Line1;
            public string Line2;
            public string Folder;
            public List<string> Tracks = new List<string>();
        }

        private static readonly HashSet<string> SupportedExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".mp3", ".m4a", ".aac", ".wma", ".wav"
        };

        private readonly object _stateLock = new object();
        private readonly Random _rng = new Random();
        private readonly Dictionary<string, ChannelConfig> _channels = new Dictionary<string, ChannelConfig>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, StationSlot> _stations = new Dictionary<string, StationSlot>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, List<string>> _stationHistory = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, int> _stationHistoryIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, double> _durationCache = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _failedTracks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, int> _vehiclePlayCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _cappedStations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, DateTime> _dirWriteTimes = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);

        private List<string> _allTracks = new List<string>();
        private string _musicFolder;
        private double _volume = 0.85;
        private double _duckVolume = 0.15;
        private int _maxPlaysPerVehicle = 2;
        private Keys _prevTrackKey = Keys.Oemcomma;
        private Keys _nextTrackKey = Keys.OemPeriod;
        private Keys _skipKey = Keys.F10;
        private Keys _rescanKey = Keys.F9;
        private Keys _volumeUpKey = Keys.OemCloseBrackets;
        private Keys _volumeDownKey = Keys.OemOpenBrackets;
        private bool _showSubtitle = true;
        private bool _showWheelLabel = true;
        private bool _hideVanillaStationBanner = true;
        private bool _autoNormalizeNew = true;

        private Thread _audioThread;
        private Dispatcher _dispatcher;
        private DispatcherTimer _audioTimer;
        private ManualResetEventSlim _dispatcherReady = new ManualResetEventSlim(false);
        private MediaPlayer _player;

        private Vehicle _lastVehicle = null;
        private string _currentStation = null;
        private bool _isShouldPlay = false;
        private bool _isDucked = false;
        private DateTime _lastSpeechUtc = DateTime.MinValue;
        private bool _staPlaying = false;
        private double _staCurrentVol = 0.85;
        private bool _pausedByWatchdog = false;
        private string _loadedTrack = null;
        private double _pendingSeekSec = -1.0;
        private double _pendingSeekFraction = -1.0;
        private bool _openingMedia = false;
        private string _pendingSubtitle = null;
        private string _bannerLine1 = null;
        private string _bannerLine2 = null;
        private DateTime _bannerUntilUtc = DateTime.MinValue;
        private DateTime _lastTickCheck = DateTime.MinValue;
        private DateTime _lastDirCheck = DateTime.MinValue;
        private DateTime _suppressNativeRadioUntilUtc = DateTime.MinValue;
        private bool _prevKeyWasDown = false;
        private bool _nextKeyWasDown = false;
        private long _lastTickUtcTicks = DateTime.UtcNow.Ticks;
        private volatile bool _shuttingDown = false;
        private bool _announcedLoad = false;

        public RadioReplacerScript()
        {
            LoadConfig();
            LoadChannelsConfig();
            ScanTracks();
            StartAudioThread();

            if (_autoNormalizeNew)
            {
                TriggerAutoNormalize();
            }

            Tick += OnTick;
            KeyUp += OnKeyUp;
            Aborted += OnAborted;
        }

        private void LoadConfig()
        {
            string defaultMusic = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                @"Rockstar Games\GTA V\User Music");
            _musicFolder = defaultMusic;

            string iniPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "scripts", "UserMusicEveryChannel.ini");
            if (!File.Exists(iniPath))
            {
                return;
            }

            try
            {
                foreach (string rawLine in File.ReadAllLines(iniPath))
                {
                    string line = rawLine.Trim();
                    if (line.Length == 0 || line.StartsWith(";") || line.StartsWith("#") || line.StartsWith("["))
                    {
                        continue;
                    }

                    int eq = line.IndexOf('=');
                    if (eq <= 0)
                    {
                        continue;
                    }

                    string key = line.Substring(0, eq).Trim();
                    string val = line.Substring(eq + 1).Trim();

                    if (key.Equals("MusicFolder", StringComparison.OrdinalIgnoreCase) && val.Length > 0)
                    {
                        _musicFolder = val;
                    }
                    else if (key.Equals("Volume", StringComparison.OrdinalIgnoreCase))
                    {
                        double parsedVol;
                        if (double.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out parsedVol))
                        {
                            _volume = Math.Max(0.0, Math.Min(1.0, parsedVol));
                        }
                    }
                    else if (key.Equals("DuckVolume", StringComparison.OrdinalIgnoreCase))
                    {
                        double parsedDuck;
                        if (double.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out parsedDuck))
                        {
                            _duckVolume = Math.Max(0.0, Math.Min(1.0, parsedDuck));
                        }
                    }
                    else if (key.Equals("PrevTrackKey", StringComparison.OrdinalIgnoreCase))
                    {
                        Keys parsedKey;
                        if (Enum.TryParse(val, true, out parsedKey))
                        {
                            _prevTrackKey = parsedKey;
                        }
                    }
                    else if (key.Equals("NextTrackKey", StringComparison.OrdinalIgnoreCase))
                    {
                        Keys parsedKey;
                        if (Enum.TryParse(val, true, out parsedKey))
                        {
                            _nextTrackKey = parsedKey;
                        }
                    }
                    else if (key.Equals("SkipKey", StringComparison.OrdinalIgnoreCase))
                    {
                        Keys parsedKey;
                        if (Enum.TryParse(val, true, out parsedKey))
                        {
                            _skipKey = parsedKey;
                        }
                    }
                    else if (key.Equals("RescanKey", StringComparison.OrdinalIgnoreCase))
                    {
                        Keys parsedKey;
                        if (Enum.TryParse(val, true, out parsedKey))
                        {
                            _rescanKey = parsedKey;
                        }
                    }
                    else if (key.Equals("VolumeUpKey", StringComparison.OrdinalIgnoreCase))
                    {
                        Keys parsedKey;
                        if (Enum.TryParse(val, true, out parsedKey))
                        {
                            _volumeUpKey = parsedKey;
                        }
                    }
                    else if (key.Equals("VolumeDownKey", StringComparison.OrdinalIgnoreCase))
                    {
                        Keys parsedKey;
                        if (Enum.TryParse(val, true, out parsedKey))
                        {
                            _volumeDownKey = parsedKey;
                        }
                    }
                    else if (key.Equals("ShowSubtitle", StringComparison.OrdinalIgnoreCase))
                    {
                        bool parsedShow;
                        if (bool.TryParse(val, out parsedShow))
                        {
                            _showSubtitle = parsedShow;
                        }
                    }
                    else if (key.Equals("ShowWheelLabel", StringComparison.OrdinalIgnoreCase))
                    {
                        bool parsedWheel;
                        if (bool.TryParse(val, out parsedWheel))
                        {
                            _showWheelLabel = parsedWheel;
                        }
                    }
                    else if (key.Equals("HideVanillaStationBanner", StringComparison.OrdinalIgnoreCase))
                    {
                        bool parsedHide;
                        if (bool.TryParse(val, out parsedHide))
                        {
                            _hideVanillaStationBanner = parsedHide;
                        }
                    }
                    else if (key.Equals("AutoNormalizeNew", StringComparison.OrdinalIgnoreCase))
                    {
                        bool parsedAuto;
                        if (bool.TryParse(val, out parsedAuto))
                        {
                            _autoNormalizeNew = parsedAuto;
                        }
                    }
                    else if (key.Equals("MaxPlaysPerVehicle", StringComparison.OrdinalIgnoreCase))
                    {
                        int parsedMax;
                        if (int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsedMax))
                        {
                            _maxPlaysPerVehicle = Math.Max(1, parsedMax);
                        }
                    }
                }
            }
            catch
            {
            }
        }

        private void SeedDefaultChannels(Dictionary<string, ChannelConfig> target)
        {
            Action<string, string, string, string> add = (st, l1, l2, f) =>
            {
                target[st] = new ChannelConfig { StationId = st, Line1 = l1, Line2 = l2, Folder = f };
            };

            add("RADIO_12_REGGAE", "Haryanvi", "Gangster", "01_Haryanvi_Gangster");
            add("RADIO_13_JAZZ", "Haryanvi", "Party & DJ", "02_Haryanvi_Party_DJ");
            add("RADIO_14_DANCE_02", "Punjabi", "Gangster", "03_Punjabi_Gangster");
            add("RADIO_15_MOTOWN", "Punjabi", "Party", "04_Punjabi_Party");
            add("RADIO_20_THELAB", "Punjabi", "Romantic", "05_Punjabi_Romantic");
            add("RADIO_16_SILVERLAKE", "Hindi", "Rap & Hip-Hop", "06_Hindi_Rap");
            add("RADIO_17_FUNK", "Hindi", "Party & Dance", "07_Hindi_Party");
            add("RADIO_18_90S_ROCK", "Hindi", "Chill", "08_Hindi_Chill");
            add("RADIO_21_DLC_XM17", "English", "Party", "09_English_Party");
            add("RADIO_22_DLC_BATTLE_MIX1_RADIO", "English", "Chill", "10_English_Chill");
            add("RADIO_23_DLC_XM19_RADIO", "Russian", "Mix", "11_Russian_Mix");
            add("RADIO_19_USER", "English", "Podcast", "12_Podcast");
        }

        private void LoadChannelsConfig()
        {
            var loaded = new Dictionary<string, ChannelConfig>(StringComparer.OrdinalIgnoreCase);

            string cfgPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "scripts", "UserMusicChannels.ini");
            if (File.Exists(cfgPath))
            {
                try
                {
                    foreach (string rawLine in File.ReadAllLines(cfgPath))
                    {
                        string line = rawLine.Trim();
                        if (line.Length == 0 || line.StartsWith(";") || line.StartsWith("#") || line.StartsWith("["))
                        {
                            continue;
                        }

                        int eq = line.IndexOf('=');
                        if (eq <= 0)
                        {
                            continue;
                        }

                        string stationId = line.Substring(0, eq).Trim();
                        string rhs = line.Substring(eq + 1).Trim();
                        string[] parts = rhs.Split('|');
                        if (parts.Length >= 3 && stationId.Length > 0)
                        {
                            string l1 = parts[0].Trim();
                            string l2 = parts[1].Trim();
                            string folder = parts[2].Trim();
                            loaded[stationId] = new ChannelConfig
                            {
                                StationId = stationId,
                                Line1 = l1,
                                Line2 = l2,
                                Folder = folder
                            };
                        }
                    }
                }
                catch
                {
                }
            }
            else
            {
                SeedDefaultChannels(loaded);
            }

            lock (_stateLock)
            {
                _channels.Clear();
                foreach (var kv in loaded)
                {
                    _channels[kv.Key] = kv.Value;
                }
            }
        }

        private ChannelConfig GetChannelForStation(string station)
        {
            if (string.IsNullOrEmpty(station))
            {
                return null;
            }
            ChannelConfig cfg;
            if (_channels.TryGetValue(station, out cfg))
            {
                return cfg;
            }
            return null;
        }

        private double GetEffectiveDuckVolume()
        {
            return Math.Min(_duckVolume, _volume * 0.25);
        }

        private static string FormatShortTrackTitle(string path)
        {
            string name = Path.GetFileNameWithoutExtension(path) ?? "Track";
            if (name.Length > 42)
            {
                return name.Substring(0, 39).TrimEnd() + "...";
            }
            return name;
        }

        private void SaveVolumeToConfig(double volume)
        {
            try
            {
                string iniPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "scripts", "UserMusicEveryChannel.ini");
                string formatted = volume.ToString("0.00", CultureInfo.InvariantCulture);
                if (!File.Exists(iniPath))
                {
                    File.WriteAllText(iniPath, "[Settings]\r\nVolume=" + formatted + "\r\n");
                    return;
                }

                string[] lines = File.ReadAllLines(iniPath);
                bool replaced = false;
                for (int i = 0; i < lines.Length; i++)
                {
                    string trimmed = lines[i].Trim();
                    if (trimmed.StartsWith("Volume=", StringComparison.OrdinalIgnoreCase))
                    {
                        lines[i] = "Volume=" + formatted;
                        replaced = true;
                        break;
                    }
                }

                if (replaced)
                {
                    File.WriteAllLines(iniPath, lines);
                }
                else
                {
                    File.AppendAllText(iniPath, "\r\nVolume=" + formatted + "\r\n");
                }
            }
            catch
            {
            }
        }

        private void AdjustVolume(double delta)
        {
            double newVol;
            bool duckedNow;
            lock (_stateLock)
            {
                newVol = Math.Round(Math.Max(0.0, Math.Min(1.0, _volume + delta)), 2);
                _volume = newVol;
                duckedNow = _isDucked;
                _pendingSubtitle = "~b~Radio Volume:~s~ " + ((int)Math.Round(newVol * 100.0)) + "%";
            }

            SaveVolumeToConfig(newVol);

            if (_dispatcher != null && !_shuttingDown)
            {
                _dispatcher.BeginInvoke(new Action(() =>
                {
                    if (_shuttingDown || _player == null)
                    {
                        return;
                    }
                    double applied = duckedNow ? GetEffectiveDuckVolume() : newVol;
                    _staCurrentVol = applied;
                    if (!_openingMedia)
                    {
                        _player.Volume = applied;
                    }
                }));
            }
        }

        private void ScanTracks()
        {
            var allFound = new List<string>();
            var allSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var folderCache = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            var dirTimes = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);

            if (!string.IsNullOrEmpty(_musicFolder) && Directory.Exists(_musicFolder))
            {
                try
                {
                    dirTimes[_musicFolder] = Directory.GetLastWriteTimeUtc(_musicFolder);
                }
                catch
                {
                }

                CollectDirectory(_musicFolder, allFound, allSeen, 0, dirTimes);
            }

            lock (_stateLock)
            {
                foreach (var kv in _channels)
                {
                    ChannelConfig cfg = kv.Value;
                    string folderKey = cfg.Folder ?? string.Empty;
                    List<string> list;
                    if (!folderCache.TryGetValue(folderKey, out list))
                    {
                        list = new List<string>();
                        if (folderKey == "*" || folderKey.Length == 0)
                        {
                            list.AddRange(allFound);
                        }
                        else if (!string.IsNullOrEmpty(_musicFolder))
                        {
                            string targetDir = Path.IsPathRooted(folderKey)
                                ? folderKey
                                : Path.Combine(_musicFolder, folderKey);
                            if (Directory.Exists(targetDir))
                            {
                                var localSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                                CollectDirectory(targetDir, list, localSeen, 0, dirTimes);
                            }
                        }
                        folderCache[folderKey] = list;
                    }
                    cfg.Tracks = list;
                }

                _allTracks = allFound;
                _failedTracks.Clear();
                _cappedStations.Clear();
                _dirWriteTimes.Clear();
                foreach (var kv in dirTimes)
                {
                    _dirWriteTimes[kv.Key] = kv.Value;
                }
            }
        }

        private static void CollectDirectory(
            string dir,
            List<string> results,
            HashSet<string> seen,
            int depth,
            Dictionary<string, DateTime> dirTimes)
        {
            if (depth > 3 || !Directory.Exists(dir))
            {
                return;
            }

            try
            {
                dirTimes[dir] = Directory.GetLastWriteTimeUtc(dir);
            }
            catch
            {
            }

            try
            {
                foreach (string file in Directory.GetFiles(dir))
                {
                    string name = Path.GetFileName(file);
                    if (name.IndexOf(".normtmp.", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        name.IndexOf(".trimtmp.", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        continue;
                    }

                    string ext = Path.GetExtension(file);
                    if (SupportedExtensions.Contains(ext))
                    {
                        if (seen.Add(file))
                        {
                            results.Add(file);
                        }
                    }
                    else if (ext.Equals(".lnk", StringComparison.OrdinalIgnoreCase))
                    {
                        string target = ResolveShortcutTarget(file);
                        if (!string.IsNullOrEmpty(target))
                        {
                            if (File.Exists(target) && SupportedExtensions.Contains(Path.GetExtension(target)))
                            {
                                if (seen.Add(target))
                                {
                                    results.Add(target);
                                }
                            }
                            else if (Directory.Exists(target))
                            {
                                CollectDirectory(target, results, seen, depth + 1, dirTimes);
                            }
                        }
                    }
                }

                foreach (string sub in Directory.GetDirectories(dir))
                {
                    CollectDirectory(sub, results, seen, depth + 1, dirTimes);
                }
            }
            catch
            {
            }
        }

        private static string ResolveShortcutTarget(string lnkPath)
        {
            try
            {
                Type shellType = Type.GetTypeFromProgID("WScript.Shell");
                if (shellType == null)
                {
                    return null;
                }

                object shell = Activator.CreateInstance(shellType);
                object shortcut = shellType.InvokeMember(
                    "CreateShortcut",
                    BindingFlags.InvokeMethod,
                    null,
                    shell,
                    new object[] { lnkPath });

                if (shortcut == null)
                {
                    return null;
                }

                object target = shortcut.GetType().InvokeMember(
                    "TargetPath",
                    BindingFlags.GetProperty,
                    null,
                    shortcut,
                    null);

                return target as string;
            }
            catch
            {
                return null;
            }
        }

        private void TriggerAutoNormalize()
        {
            try
            {
                string rstarDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                    @"Rockstar Games\GTA V");

                string scriptPath = null;
                if (!string.IsNullOrEmpty(_musicFolder))
                {
                    string musicParent = Path.GetDirectoryName(_musicFolder);
                    if (!string.IsNullOrEmpty(musicParent))
                    {
                        string besideMusic = Path.Combine(musicParent, "normalize_new_tracks.py");
                        if (File.Exists(besideMusic))
                        {
                            scriptPath = besideMusic;
                        }
                    }
                }
                if (scriptPath == null)
                {
                    string defaultScript = Path.Combine(rstarDir, "normalize_new_tracks.py");
                    if (File.Exists(defaultScript))
                    {
                        scriptPath = defaultScript;
                    }
                }
                if (string.IsNullOrEmpty(scriptPath))
                {
                    return;
                }

                string pythonw = FindPythonw();
                if (string.IsNullOrEmpty(pythonw))
                {
                    return;
                }

                string argLine = "\"" + scriptPath + "\" --silent";
                if (!string.IsNullOrEmpty(_musicFolder))
                {
                    argLine += " --music-dir \"" + _musicFolder.TrimEnd('\\') + "\"";
                }

                var psi = new ProcessStartInfo
                {
                    FileName = pythonw,
                    Arguments = argLine,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                Process.Start(psi);
            }
            catch
            {
            }
        }

        private static string FindPythonw()
        {
            string localPy = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                @"Programs\Python");
            foreach (string ver in new[] { "Python313", "Python312", "Python311", "Python310" })
            {
                string candidate = Path.Combine(localPy, ver, "pythonw.exe");
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }

            string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
            foreach (string dir in pathEnv.Split(';'))
            {
                if (string.IsNullOrWhiteSpace(dir))
                {
                    continue;
                }
                try
                {
                    string candidate = Path.Combine(dir.Trim(), "pythonw.exe");
                    if (File.Exists(candidate))
                    {
                        return candidate;
                    }
                }
                catch
                {
                }
            }
            return null;
        }

        private void StartAudioThread()
        {
            _staCurrentVol = _volume;
            _audioThread = new Thread(AudioThreadMain);
            _audioThread.IsBackground = true;
            _audioThread.SetApartmentState(ApartmentState.STA);
            _audioThread.Start();
            _dispatcherReady.Wait(3000);
        }

        private void AudioThreadMain()
        {
            _dispatcher = Dispatcher.CurrentDispatcher;
            _player = new MediaPlayer();
            _player.Volume = _volume;
            _player.MediaOpened += OnMediaOpened;
            _player.MediaEnded += OnMediaEnded;
            _player.MediaFailed += OnMediaFailed;

            _audioTimer = new DispatcherTimer(DispatcherPriority.Normal, _dispatcher);
            _audioTimer.Interval = TimeSpan.FromMilliseconds(80);
            _audioTimer.Tick += OnAudioTimerTick;
            _audioTimer.Start();

            _dispatcherReady.Set();

            Dispatcher.Run();

            try
            {
                _audioTimer.Stop();
                _player.Stop();
                _player.Close();
            }
            catch
            {
            }
        }

        private void OnAudioTimerTick(object sender, EventArgs e)
        {
            if (_shuttingDown || _player == null)
            {
                return;
            }

            long lastTicks = Interlocked.Read(ref _lastTickUtcTicks);
            long ageMs = (DateTime.UtcNow.Ticks - lastTicks) / TimeSpan.TicksPerMillisecond;

            bool shouldPlayNow;
            bool duckedNow;
            string loaded;
            bool opening;
            lock (_stateLock)
            {
                shouldPlayNow = _isShouldPlay;
                duckedNow = _isDucked;
                loaded = _loadedTrack;
                opening = _openingMedia;
            }

            if (ageMs > 300)
            {
                if (_staPlaying)
                {
                    _player.Pause();
                    _staPlaying = false;
                    _pausedByWatchdog = true;
                }
                return;
            }

            if (_pausedByWatchdog)
            {
                _pausedByWatchdog = false;
                if (shouldPlayNow && !string.IsNullOrEmpty(loaded) && !opening)
                {
                    _player.Play();
                    _staPlaying = true;
                }
            }

            if (opening || string.IsNullOrEmpty(loaded))
            {
                return;
            }

            if (!shouldPlayNow && _staPlaying)
            {
                _player.Pause();
                _staPlaying = false;
            }
            else if (shouldPlayNow && !_staPlaying)
            {
                _player.Play();
                _staPlaying = true;
            }

            double targetVol = duckedNow ? GetEffectiveDuckVolume() : _volume;
            if (Math.Abs(_staCurrentVol - targetVol) > 0.005)
            {
                double step = 0.12;
                if (_staCurrentVol < targetVol)
                {
                    _staCurrentVol = Math.Min(targetVol, _staCurrentVol + step);
                }
                else
                {
                    _staCurrentVol = Math.Max(targetVol, _staCurrentVol - step);
                }
                _player.Volume = _staCurrentVol;
            }
        }

        private void OnMediaOpened(object sender, EventArgs e)
        {
            if (_shuttingDown || _player == null)
            {
                return;
            }

            double durationSec = _player.NaturalDuration.HasTimeSpan
                ? _player.NaturalDuration.TimeSpan.TotalSeconds
                : 0.0;

            double seekTarget = 0.0;
            bool shouldPlayNow;
            bool duckedNow;

            lock (_stateLock)
            {
                _openingMedia = false;

                if (!string.IsNullOrEmpty(_loadedTrack) && durationSec > 0.0)
                {
                    _durationCache[_loadedTrack] = durationSec;
                }

                if (_pendingSeekFraction >= 0.0)
                {
                    seekTarget = durationSec > 8.0
                        ? durationSec * _pendingSeekFraction
                        : 0.0;
                }
                else if (_pendingSeekSec >= 0.0)
                {
                    seekTarget = (durationSec > 4.0)
                        ? Math.Min(_pendingSeekSec, Math.Max(0.0, durationSec - 2.0))
                        : 0.0;
                }

                if (!string.IsNullOrEmpty(_currentStation) && _stations.ContainsKey(_currentStation))
                {
                    StationSlot slot = _stations[_currentStation];
                    if (string.Equals(slot.TrackPath, _loadedTrack, StringComparison.OrdinalIgnoreCase))
                    {
                        slot.TrackDurationSec = durationSec;
                        slot.HasDuration = durationSec > 0.0;
                        slot.StartOffsetSec = seekTarget;
                        slot.StartedUtc = DateTime.UtcNow;
                    }
                }

                _pendingSeekSec = -1.0;
                _pendingSeekFraction = -1.0;
                shouldPlayNow = _isShouldPlay;
                duckedNow = _isDucked;
            }

            if (seekTarget > 0.5 && _player.CanPause)
            {
                _player.Position = TimeSpan.FromSeconds(seekTarget);
            }

            long ageMs = (DateTime.UtcNow.Ticks - Interlocked.Read(ref _lastTickUtcTicks)) / TimeSpan.TicksPerMillisecond;
            _staCurrentVol = duckedNow ? GetEffectiveDuckVolume() : _volume;
            _player.Volume = _staCurrentVol;

            if (shouldPlayNow && ageMs <= 300)
            {
                _player.Play();
                _staPlaying = true;
            }
            else
            {
                _player.Pause();
                _staPlaying = false;
            }
        }

        private void OnMediaEnded(object sender, EventArgs e)
        {
            if (_shuttingDown)
            {
                return;
            }

            string station;
            lock (_stateLock)
            {
                station = _currentStation;
                if (string.IsNullOrEmpty(station) || !_isShouldPlay)
                {
                    return;
                }
            }

            AssignNewTrackAndPlay(station, forceRandomOffset: false, recordHistory: true);
        }

        private void OnMediaFailed(object sender, ExceptionEventArgs e)
        {
            if (_shuttingDown)
            {
                return;
            }

            string station = null;
            int remaining = 0;
            lock (_stateLock)
            {
                _openingMedia = false;
                if (!string.IsNullOrEmpty(_loadedTrack))
                {
                    _failedTracks.Add(_loadedTrack);
                }

                station = _currentStation;
                List<string> pool = GetPoolForStationLocked(station);
                foreach (string t in pool)
                {
                    if (!_failedTracks.Contains(t))
                    {
                        remaining++;
                    }
                }
            }

            if (!string.IsNullOrEmpty(station) && remaining > 0)
            {
                AssignNewTrackAndPlay(station, forceRandomOffset: true, recordHistory: false);
            }
        }

        private List<string> GetPoolForStationLocked(string station)
        {
            if (_channels.Count == 0)
            {
                return _allTracks;
            }
            ChannelConfig cfg = GetChannelForStation(station);
            if (cfg != null && cfg.Tracks != null)
            {
                return cfg.Tracks;
            }
            return new List<string>();
        }

        private void SetBannerLocked(string station, DateTime now)
        {
            ChannelConfig cfg = GetChannelForStation(station);
            if (cfg != null)
            {
                _bannerLine1 = cfg.Line1;
                _bannerLine2 = cfg.Line2;
                _bannerUntilUtc = now.AddSeconds(3.0);
            }
            else
            {
                _bannerLine1 = null;
                _bannerLine2 = null;
            }
        }

        private void DrawTwoLineCard(string line1, string line2, float centerY, float width, float height, int alpha)
        {
            float centerX = GTA.UI.Screen.ScaledWidth * 0.5f;
            var box = new ContainerElement(
                new PointF(centerX, centerY),
                new SizeF(width, height),
                System.Drawing.Color.FromArgb(alpha, 12, 14, 20),
                true);
            box.ScaledDraw();

            var topBar = new ContainerElement(
                new PointF(centerX, centerY - (height * 0.5f) + 1.5f),
                new SizeF(width, 3.0f),
                System.Drawing.Color.FromArgb(245, 240, 196, 75),
                true);
            topBar.ScaledDraw();

            var t1 = new TextElement(
                line1 ?? string.Empty,
                new PointF(centerX, centerY - 29f),
                0.56f,
                System.Drawing.Color.White,
                GTA.UI.Font.ChaletLondon,
                Alignment.Center,
                false,
                true);
            t1.ScaledDraw();

            var t2 = new TextElement(
                line2 ?? string.Empty,
                new PointF(centerX, centerY + 3f),
                0.42f,
                System.Drawing.Color.FromArgb(255, 240, 196, 75),
                GTA.UI.Font.ChaletLondon,
                Alignment.Center,
                false,
                true);
            t2.ScaledDraw();
        }

        private void OnTick(object sender, EventArgs e)
        {
            if (_shuttingDown)
            {
                return;
            }

            Interlocked.Exchange(ref _lastTickUtcTicks, DateTime.UtcNow.Ticks);

            DateTime now = DateTime.UtcNow;
            bool isPaused = Game.IsPaused || (Function.Call<int>(Hash.GET_PAUSE_MENU_STATE) != 0);
            bool isCutscene = Game.IsCutsceneActive;
            Ped playerPed = Game.Player.Character;
            bool inVehicle = playerPed != null && playerPed.Exists() && playerPed.IsAlive && playerPed.IsInVehicle();

            bool wheelOpen = inVehicle && !isPaused && !isCutscene &&
                (Controls.IsControlPressed(ControlType.PlayerControl, ControlAction.VehicleRadioWheel) ||
                 Controls.IsControlJustPressed(ControlType.PlayerControl, ControlAction.VehicleRadioWheel) ||
                 Controls.IsDisabledControlPressed(ControlType.PlayerControl, ControlAction.VehicleRadioWheel));

            // Suppress native station-change keys when user presses , (<) or . (>) to switch track on the same channel
            bool prevKeyNow = inVehicle && !isPaused && !isCutscene && !wheelOpen && Game.IsKeyPressed(_prevTrackKey);
            bool nextKeyNow = inVehicle && !isPaused && !isCutscene && !wheelOpen && Game.IsKeyPressed(_nextTrackKey);

            if (prevKeyNow || nextKeyNow)
            {
                _suppressNativeRadioUntilUtc = now.AddMilliseconds(240);
            }
            if (now < _suppressNativeRadioUntilUtc && !wheelOpen)
            {
                Controls.DisableControlActionThisFrame(ControlType.PlayerControl, ControlAction.VehicleNextRadio, true);
                Controls.DisableControlActionThisFrame(ControlType.PlayerControl, ControlAction.VehiclePrevRadio, true);
                Controls.DisableControlActionThisFrame(ControlType.PlayerControl, ControlAction.VehicleNextRadioTrack, true);
                Controls.DisableControlActionThisFrame(ControlType.PlayerControl, ControlAction.VehiclePrevRadioTrack, true);
            }

            if (prevKeyNow && !_prevKeyWasDown)
            {
                HandleTrackKeyPress(-1, now);
            }
            else if (nextKeyNow && !_nextKeyWasDown)
            {
                HandleTrackKeyPress(1, now);
            }
            _prevKeyWasDown = prevKeyNow;
            _nextKeyWasDown = nextKeyNow;

            // Every-frame HUD overlays (must run before 120ms audio state throttle to prevent flickering)
            if (inVehicle && !isPaused && !isCutscene)
            {
                if (wheelOpen)
                {
                    if (_showWheelLabel)
                    {
                        string hovered = Function.Call<string>(Hash.GET_PLAYER_RADIO_STATION_NAME);
                        bool hoveredOff = string.IsNullOrEmpty(hovered) ||
                                          hovered.Equals("OFF", StringComparison.OrdinalIgnoreCase) ||
                                          hovered.Equals("RADIO_OFF", StringComparison.OrdinalIgnoreCase);
                        if (!hoveredOff)
                        {
                            ChannelConfig hoveredCfg;
                            lock (_stateLock)
                            {
                                hoveredCfg = GetChannelForStation(hovered);
                            }
                            if (hoveredCfg != null)
                            {
                                DrawTwoLineCard(hoveredCfg.Line1, hoveredCfg.Line2, 336f, 250f, 70f, 232);
                            }
                        }
                    }
                }
                else
                {
                    bool showBannerNow;
                    string b1;
                    string b2;
                    lock (_stateLock)
                    {
                        showBannerNow = _bannerLine1 != null && now < _bannerUntilUtc;
                        b1 = _bannerLine1;
                        b2 = _bannerLine2;
                    }
                    if (_hideVanillaStationBanner)
                    {
                        Hud.HideComponentThisFrame(HudComponent.RadioStationsWheel);
                    }
                    if (showBannerNow)
                    {
                        DrawTwoLineCard(b1, b2, 54f, 240f, 66f, 210);
                    }
                }
            }

            if (!_announcedLoad && !isPaused)
            {
                if (playerPed != null && playerPed.Exists())
                {
                    _announcedLoad = true;
                    int count;
                    lock (_stateLock)
                    {
                        count = _allTracks.Count;
                    }
                    GTA.UI.Notification.PostTicker(
                        "~b~User Music Channels:~s~ " + count + " track(s) loaded. Hold Q for channels, , / . to change track.",
                        false,
                        false);
                }
            }

            string subtitleToShow = null;
            lock (_stateLock)
            {
                if (_pendingSubtitle != null)
                {
                    subtitleToShow = _pendingSubtitle;
                    _pendingSubtitle = null;
                }
            }

            if (subtitleToShow != null && _showSubtitle && !isPaused)
            {
                GTA.UI.Screen.ShowSubtitle(subtitleToShow, 3000);
            }

            if ((now - _lastDirCheck).TotalSeconds >= 4.0)
            {
                _lastDirCheck = now;
                CheckFolderModified();
            }

            if ((now - _lastTickCheck).TotalMilliseconds < 120)
            {
                return;
            }
            _lastTickCheck = now;

            if (inVehicle)
            {
                Vehicle curVeh = playerPed.CurrentVehicle;
                if (curVeh != null && curVeh.Exists())
                {
                    bool vehicleChanged = _lastVehicle == null || !_lastVehicle.Exists() || curVeh.Handle != _lastVehicle.Handle;
                    if (vehicleChanged)
                    {
                        _lastVehicle = curVeh;
                        lock (_stateLock)
                        {
                            _vehiclePlayCounts.Clear();
                            _stations.Clear();
                            _stationHistory.Clear();
                            _stationHistoryIndex.Clear();
                            _cappedStations.Clear();
                            _currentStation = null;
                        }
                    }

                    // Extra defense: if GTA still tried to bump station within suppress window after pressing , or .
                    if (now < _suppressNativeRadioUntilUtc && !wheelOpen)
                    {
                        string curSt;
                        lock (_stateLock)
                        {
                            curSt = _currentStation;
                        }
                        if (!string.IsNullOrEmpty(curSt))
                        {
                            string readSt = Function.Call<string>(Hash.GET_PLAYER_RADIO_STATION_NAME);
                            if (!string.IsNullOrEmpty(readSt) && !string.Equals(readSt, curSt, StringComparison.OrdinalIgnoreCase))
                            {
                                Function.Call(Hash.SET_VEH_RADIO_STATION, curVeh, curSt);
                            }
                        }
                    }
                }
            }

            // While radio wheel is open, don't commit channel switch yet; keep current station playing cleanly
            if (wheelOpen)
            {
                return;
            }

            string station = null;
            if (inVehicle && !isCutscene && !isPaused)
            {
                station = Function.Call<string>(Hash.GET_PLAYER_RADIO_STATION_NAME);
            }

            bool capBlocked = false;
            bool hasMappedPool = false;
            if (!string.IsNullOrEmpty(station))
            {
                lock (_stateLock)
                {
                    capBlocked = _cappedStations.Contains(station);
                    hasMappedPool = GetPoolForStationLocked(station).Count > 0;
                    if (!hasMappedPool)
                    {
                        _bannerLine1 = null;
                        _bannerLine2 = null;
                    }
                }
            }

            bool radioOn = !string.IsNullOrEmpty(station) &&
                           !station.Equals("OFF", StringComparison.OrdinalIgnoreCase) &&
                           !station.Equals("RADIO_OFF", StringComparison.OrdinalIgnoreCase);

            bool shouldPlay = inVehicle && !isCutscene && !isPaused && radioOn && hasMappedPool && !capBlocked;
            bool shouldDuck = shouldPlay && CheckSpeechOrCall(playerPed);

            if (shouldDuck)
            {
                _lastSpeechUtc = now;
            }
            bool duckWithHold = shouldPlay && (shouldDuck || (now - _lastSpeechUtc).TotalSeconds < 1.0);

            HandleRadioState(station, shouldPlay, duckWithHold, now);
        }

        private void HandleTrackKeyPress(int direction, DateTime now)
        {
            string station;
            bool active;
            lock (_stateLock)
            {
                station = _currentStation;
                active = _isShouldPlay;
                if (active && !string.IsNullOrEmpty(station))
                {
                    SetBannerLocked(station, now);
                }
            }

            if (active && !string.IsNullOrEmpty(station))
            {
                SwitchTrackOnCurrentChannel(station, direction);
            }
        }

        private void CheckFolderModified()
        {
            try
            {
                if (string.IsNullOrEmpty(_musicFolder) || !Directory.Exists(_musicFolder))
                {
                    return;
                }

                bool changed = false;
                List<string> watchedDirs;
                lock (_stateLock)
                {
                    watchedDirs = new List<string>(_dirWriteTimes.Keys);
                }

                if (watchedDirs.Count == 0)
                {
                    watchedDirs.Add(_musicFolder);
                }

                foreach (string dir in watchedDirs)
                {
                    if (!Directory.Exists(dir))
                    {
                        changed = true;
                        break;
                    }
                    DateTime wt = Directory.GetLastWriteTimeUtc(dir);
                    DateTime prev;
                    lock (_stateLock)
                    {
                        if (!_dirWriteTimes.TryGetValue(dir, out prev) || wt > prev)
                        {
                            changed = true;
                            break;
                        }
                    }
                }

                if (changed)
                {
                    ScanTracks();
                }
            }
            catch
            {
            }
        }

        private static bool CheckSpeechOrCall(Ped playerPed)
        {
            try
            {
                if (Function.Call<bool>(Hash.IS_MOBILE_PHONE_CALL_ONGOING) ||
                    Function.Call<bool>(Hash.IS_SCRIPTED_CONVERSATION_ONGOING) ||
                    Function.Call<bool>(Hash.IS_PED_IN_CURRENT_CONVERSATION, playerPed) ||
                    Function.Call<bool>(Hash.IS_SCRIPTED_SPEECH_PLAYING, playerPed))
                {
                    return true;
                }

                Vehicle veh = playerPed.CurrentVehicle;
                if (veh != null && veh.Exists())
                {
                    Ped[] occupants = veh.Occupants;
                    if (occupants != null)
                    {
                        foreach (Ped occ in occupants)
                        {
                            if (occ == null || !occ.Exists() || !occ.IsAlive || occ.Handle == playerPed.Handle)
                            {
                                continue;
                            }

                            if (Function.Call<bool>(Hash.IS_AMBIENT_SPEECH_PLAYING, occ) ||
                                Function.Call<bool>(Hash.IS_SCRIPTED_SPEECH_PLAYING, occ) ||
                                Function.Call<bool>(Hash.IS_PED_IN_CURRENT_CONVERSATION, occ))
                            {
                                return true;
                            }
                        }
                    }
                }
            }
            catch
            {
            }
            return false;
        }

        private void OnKeyUp(object sender, KeyEventArgs e)
        {
            if (_shuttingDown || Game.IsPaused || (Function.Call<int>(Hash.GET_PAUSE_MENU_STATE) != 0))
            {
                return;
            }

            if (e.KeyCode == _rescanKey)
            {
                LoadConfig();
                LoadChannelsConfig();
                ScanTracks();
                if (_autoNormalizeNew)
                {
                    TriggerAutoNormalize();
                }
                int count;
                lock (_stateLock)
                {
                    count = _allTracks.Count;
                }
                GTA.UI.Notification.PostTicker("~b~User Music Channels:~s~ Found " + count + " track(s).", false, false);
            }
            else if (e.KeyCode == _skipKey)
            {
                HandleTrackKeyPress(1, DateTime.UtcNow);
            }
            else if (e.KeyCode == _volumeUpKey)
            {
                AdjustVolume(0.10);
            }
            else if (e.KeyCode == _volumeDownKey)
            {
                AdjustVolume(-0.10);
            }
        }

        private void HandleRadioState(string station, bool shouldPlay, bool shouldDuck, DateTime now)
        {
            bool stationChanged = false;
            bool playStateChanged = false;

            lock (_stateLock)
            {
                _isDucked = shouldDuck;

                if (!shouldPlay)
                {
                    if (_isShouldPlay)
                    {
                        _isShouldPlay = false;
                        playStateChanged = true;

                        if (!string.IsNullOrEmpty(_currentStation) && _stations.ContainsKey(_currentStation))
                        {
                            StationSlot prevSlot = _stations[_currentStation];
                            double elapsed = (now - prevSlot.StartedUtc).TotalSeconds;
                            if (elapsed > 0)
                            {
                                prevSlot.StartOffsetSec += elapsed;
                                prevSlot.StartedUtc = now;
                            }
                        }
                    }

                    if (!string.IsNullOrEmpty(station) &&
                        !station.Equals("OFF", StringComparison.OrdinalIgnoreCase) &&
                        !station.Equals("RADIO_OFF", StringComparison.OrdinalIgnoreCase))
                    {
                        _currentStation = station;
                    }
                }
                else
                {
                    if (!string.Equals(_currentStation, station, StringComparison.OrdinalIgnoreCase))
                    {
                        if (!string.IsNullOrEmpty(_currentStation) && _stations.ContainsKey(_currentStation))
                        {
                            StationSlot oldSlot = _stations[_currentStation];
                            double elapsed = (now - oldSlot.StartedUtc).TotalSeconds;
                            if (elapsed > 0)
                            {
                                oldSlot.StartOffsetSec += elapsed;
                                oldSlot.StartedUtc = now;
                            }
                        }

                        _currentStation = station;
                        stationChanged = true;
                        SetBannerLocked(station, now);
                    }

                    if (!_isShouldPlay)
                    {
                        _isShouldPlay = true;
                        playStateChanged = true;
                        SetBannerLocked(station, now);
                    }
                }
            }

            if (stationChanged)
            {
                TuneToStation(station);
            }
            else if (playStateChanged)
            {
                DispatchPlayPause(shouldPlay);
            }
        }

        private void TuneToStation(string station)
        {
            string trackToResume = null;
            double resumePosSec = 0.0;
            bool needNewRandomTrack = false;

            lock (_stateLock)
            {
                List<string> pool = GetPoolForStationLocked(station);
                if (pool.Count == 0)
                {
                    return;
                }

                StationSlot slot;
                if (!_stations.TryGetValue(station, out slot) ||
                    string.IsNullOrEmpty(slot.TrackPath) ||
                    !File.Exists(slot.TrackPath) ||
                    _failedTracks.Contains(slot.TrackPath))
                {
                    needNewRandomTrack = true;
                }
                else
                {
                    double advanced = slot.StartOffsetSec + (DateTime.UtcNow - slot.StartedUtc).TotalSeconds;
                    if (slot.HasDuration && advanced >= slot.TrackDurationSec - 2.5)
                    {
                        needNewRandomTrack = true;
                    }
                    else if (!slot.HasDuration && advanced > 180.0)
                    {
                        needNewRandomTrack = true;
                    }
                    else
                    {
                        trackToResume = slot.TrackPath;
                        resumePosSec = Math.Max(0.0, advanced);
                        slot.StartOffsetSec = resumePosSec;
                        slot.StartedUtc = DateTime.UtcNow;
                    }
                }
            }

            if (needNewRandomTrack)
            {
                AssignNewTrackAndPlay(station, forceRandomOffset: true, recordHistory: true);
            }
            else if (trackToResume != null)
            {
                OpenOrResumeTrack(trackToResume, resumePosSec, -1.0);
            }
        }

        private void SwitchTrackOnCurrentChannel(string station, int direction)
        {
            string chosen = null;
            bool capReached = false;

            lock (_stateLock)
            {
                List<string> pool = GetPoolForStationLocked(station);
                if (pool.Count == 0)
                {
                    return;
                }

                // Single-track channels (e.g. Podcast) cleanly restart from 00:00 without hitting vehicle play-count lockout
                if (pool.Count == 1)
                {
                    string sole = pool[0];
                    if (!_failedTracks.Contains(sole) && File.Exists(sole))
                    {
                        chosen = sole;
                        _stations[station] = new StationSlot
                        {
                            TrackPath = chosen,
                            TrackDurationSec = _durationCache.ContainsKey(chosen) ? _durationCache[chosen] : 0.0,
                            HasDuration = _durationCache.ContainsKey(chosen),
                            StartOffsetSec = 0.0,
                            StartedUtc = DateTime.UtcNow
                        };
                        if (_showSubtitle)
                        {
                            _pendingSubtitle = "~g~" + FormatShortTrackTitle(chosen);
                        }
                    }
                }
                else
                {
                    List<string> hist;
                    if (!_stationHistory.TryGetValue(station, out hist))
                    {
                        hist = new List<string>();
                        _stationHistory[station] = hist;
                        _stationHistoryIndex[station] = -1;
                    }
                    int idx = _stationHistoryIndex[station];

                    if (direction > 0 && idx + 1 < hist.Count)
                    {
                        for (int j = idx + 1; j < hist.Count; j++)
                        {
                            string cand = hist[j];
                            int cnt;
                            _vehiclePlayCounts.TryGetValue(cand, out cnt);
                            if (!_failedTracks.Contains(cand) && File.Exists(cand) && cnt < _maxPlaysPerVehicle)
                            {
                                chosen = cand;
                                _stationHistoryIndex[station] = j;
                                break;
                            }
                        }
                    }
                    else if (direction < 0 && idx > 0)
                    {
                        for (int j = idx - 1; j >= 0; j--)
                        {
                            string cand = hist[j];
                            int cnt;
                            _vehiclePlayCounts.TryGetValue(cand, out cnt);
                            if (!_failedTracks.Contains(cand) && File.Exists(cand) && cnt < _maxPlaysPerVehicle)
                            {
                                chosen = cand;
                                _stationHistoryIndex[station] = j;
                                break;
                            }
                        }
                    }

                    if (chosen == null)
                    {
                        // Delegate to random eligible track on this channel starting from 00:00
                        chosen = PickEligibleTrackLocked(pool);
                        if (chosen == null)
                        {
                            capReached = true;
                            _cappedStations.Add(station);
                            _isShouldPlay = false;
                            ChannelConfig ch = GetChannelForStation(station);
                            string label = ch != null ? (ch.Line1 + " / " + ch.Line2) : station;
                            _pendingSubtitle = "~y~" + label + ": all songs played " + _maxPlaysPerVehicle + "x in this vehicle.";
                        }
                        else
                        {
                            if (direction < 0)
                            {
                                hist.Insert(0, chosen);
                                _stationHistoryIndex[station] = 0;
                            }
                            else
                            {
                                if (idx >= 0 && idx + 1 < hist.Count)
                                {
                                    hist.RemoveRange(idx + 1, hist.Count - (idx + 1));
                                }
                                hist.Add(chosen);
                                _stationHistoryIndex[station] = hist.Count - 1;
                            }
                        }
                    }

                    if (chosen != null)
                    {
                        int prevCnt;
                        _vehiclePlayCounts.TryGetValue(chosen, out prevCnt);
                        _vehiclePlayCounts[chosen] = prevCnt + 1;

                        double cachedDur = 0.0;
                        bool hasDur = _durationCache.TryGetValue(chosen, out cachedDur);
                        _stations[station] = new StationSlot
                        {
                            TrackPath = chosen,
                            TrackDurationSec = cachedDur,
                            HasDuration = hasDur,
                            StartOffsetSec = 0.0,
                            StartedUtc = DateTime.UtcNow
                        };
                        if (_showSubtitle)
                        {
                            _pendingSubtitle = "~g~" + FormatShortTrackTitle(chosen);
                        }
                    }
                }
            }

            if (capReached)
            {
                DispatchPlayPause(false);
                return;
            }
            if (chosen != null)
            {
                OpenOrResumeTrack(chosen, 0.0, -1.0);
            }
        }

        private string PickEligibleTrackLocked(List<string> pool)
        {
            var candidates = new List<string>();
            foreach (string t in pool)
            {
                if (_failedTracks.Contains(t) || !File.Exists(t))
                {
                    continue;
                }
                if (pool.Count <= 1)
                {
                    candidates.Add(t);
                    continue;
                }
                int count;
                _vehiclePlayCounts.TryGetValue(t, out count);
                if (count < _maxPlaysPerVehicle)
                {
                    candidates.Add(t);
                }
            }

            if (candidates.Count == 0)
            {
                return null;
            }

            if (candidates.Count > 1 && !string.IsNullOrEmpty(_loadedTrack))
            {
                candidates.RemoveAll(p => string.Equals(p, _loadedTrack, StringComparison.OrdinalIgnoreCase));
                if (candidates.Count == 0)
                {
                    foreach (string t in pool)
                    {
                        if (_failedTracks.Contains(t) || !File.Exists(t)) continue;
                        int count;
                        _vehiclePlayCounts.TryGetValue(t, out count);
                        if (pool.Count <= 1 || count < _maxPlaysPerVehicle) candidates.Add(t);
                    }
                }
            }

            return candidates.Count > 0 ? candidates[_rng.Next(candidates.Count)] : null;
        }

        private void AssignNewTrackAndPlay(string station, bool forceRandomOffset, bool recordHistory)
        {
            string chosen = null;
            double fraction = 0.0;
            bool capReached = false;

            lock (_stateLock)
            {
                ChannelConfig cfg = GetChannelForStation(station);
                bool isPodcast = cfg != null &&
                    (((cfg.Folder ?? string.Empty).IndexOf("podcast", StringComparison.OrdinalIgnoreCase) >= 0) ||
                     ((cfg.Line2 ?? string.Empty).IndexOf("podcast", StringComparison.OrdinalIgnoreCase) >= 0));

                List<string> pool = GetPoolForStationLocked(station);
                chosen = PickEligibleTrackLocked(pool);

                if (chosen == null)
                {
                    capReached = pool.Count > 0;
                    if (capReached)
                    {
                        _cappedStations.Add(station);
                        _isShouldPlay = false;
                        string label = cfg != null ? (cfg.Line1 + " / " + cfg.Line2) : station;
                        _pendingSubtitle = "~y~" + label + ": all songs played " + _maxPlaysPerVehicle + "x in this vehicle.";
                    }
                }
                else
                {
                    if (pool.Count > 1)
                    {
                        int prevCount;
                        _vehiclePlayCounts.TryGetValue(chosen, out prevCount);
                        _vehiclePlayCounts[chosen] = prevCount + 1;
                    }

                    if (recordHistory)
                    {
                        List<string> hist;
                        if (!_stationHistory.TryGetValue(station, out hist))
                        {
                            hist = new List<string>();
                            _stationHistory[station] = hist;
                        }
                        if (hist.Count == 0 || !string.Equals(hist[hist.Count - 1], chosen, StringComparison.OrdinalIgnoreCase))
                        {
                            hist.Add(chosen);
                        }
                        _stationHistoryIndex[station] = hist.Count - 1;
                    }

                    fraction = (forceRandomOffset && pool.Count > 0 && !isPodcast) ? (0.05 + _rng.NextDouble() * 0.70) : 0.0;

                    double cachedDuration = 0.0;
                    bool hasCachedDuration = _durationCache.TryGetValue(chosen, out cachedDuration);

                    _stations[station] = new StationSlot
                    {
                        TrackPath = chosen,
                        TrackDurationSec = cachedDuration,
                        HasDuration = hasCachedDuration,
                        StartOffsetSec = hasCachedDuration ? cachedDuration * fraction : 0.0,
                        StartedUtc = DateTime.UtcNow
                    };

                    if (_showSubtitle)
                    {
                        _pendingSubtitle = "~g~" + FormatShortTrackTitle(chosen);
                    }
                }
            }

            if (capReached)
            {
                DispatchPlayPause(false);
                return;
            }
            if (chosen != null)
            {
                OpenOrResumeTrack(chosen, -1.0, fraction);
            }
        }

        private void OpenOrResumeTrack(string trackPath, double seekSec, double seekFraction)
        {
            if (_dispatcher == null || _shuttingDown)
            {
                return;
            }

            _dispatcher.BeginInvoke(new Action(() =>
            {
                if (_shuttingDown || _player == null)
                {
                    return;
                }

                bool alreadyLoaded;
                lock (_stateLock)
                {
                    alreadyLoaded = string.Equals(_loadedTrack, trackPath, StringComparison.OrdinalIgnoreCase);
                }

                if (alreadyLoaded && seekFraction < 0.0)
                {
                    if (seekSec >= 0.0)
                    {
                        _player.Position = TimeSpan.FromSeconds(seekSec);
                    }
                    _staCurrentVol = _isDucked ? GetEffectiveDuckVolume() : _volume;
                    _player.Volume = _staCurrentVol;
                    if (_isShouldPlay)
                    {
                        _player.Play();
                        _staPlaying = true;
                    }
                    return;
                }

                lock (_stateLock)
                {
                    _loadedTrack = trackPath;
                    _pendingSeekSec = seekSec;
                    _pendingSeekFraction = seekFraction;
                    _openingMedia = true;
                    if (_showSubtitle && _pendingSubtitle == null)
                    {
                        _pendingSubtitle = "~g~" + FormatShortTrackTitle(trackPath);
                    }
                }

                _player.Volume = 0.0;
                _player.Open(new Uri(trackPath, UriKind.Absolute));
            }));
        }

        private void DispatchPlayPause(bool play)
        {
            if (_dispatcher == null || _shuttingDown)
            {
                return;
            }

            _dispatcher.BeginInvoke(new Action(() =>
            {
                if (_shuttingDown || _player == null || string.IsNullOrEmpty(_loadedTrack))
                {
                    return;
                }

                if (play)
                {
                    _staCurrentVol = _isDucked ? GetEffectiveDuckVolume() : _volume;
                    _player.Volume = _staCurrentVol;
                    _player.Play();
                    _staPlaying = true;
                }
                else
                {
                    _player.Pause();
                    _staPlaying = false;
                }
            }));
        }

        private void OnAborted(object sender, EventArgs e)
        {
            _shuttingDown = true;
            try
            {
                if (_dispatcher != null && !_dispatcher.HasShutdownStarted)
                {
                    _dispatcher.BeginInvoke(new Action(() =>
                    {
                        try
                        {
                            if (_audioTimer != null)
                            {
                                _audioTimer.Stop();
                            }
                            if (_player != null)
                            {
                                _player.Stop();
                                _player.Close();
                            }
                        }
                        catch
                        {
                        }
                    }));
                    _dispatcher.BeginInvokeShutdown(DispatcherPriority.Normal);
                }

                if (_audioThread != null && _audioThread.IsAlive)
                {
                    _audioThread.Join(1000);
                }
            }
            catch
            {
            }
        }
    }
}
