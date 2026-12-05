using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Media;
using NAudio.Wave;
using System.Windows.Threading;

namespace DesktopDock.Services
{
    /// <summary>
    /// 本地播放列表 + 播放引擎（WPF MediaPlayer，够用且不引第三方库）。
    ///
    /// 它和 <see cref="MediaWatcher"/> 是两条平行的音源：
    ///  - 列表里点的歌走这里（本地文件，能精确 seek）
    ///  - 其它软件在放的歌走 GSMTC（只能跟随、粗粒度 seek）
    /// 壁纸左下角优先显示"本地正在播"，没有本地曲目时再显示系统会话。
    /// </summary>
    public sealed class LocalPlayer
    {
        private static readonly string[] SupportedExtensions =
        {
            ".mp3", ".wav", ".wma", ".m4a", ".aac", ".flac", ".ogg", ".opus"
        };

        private readonly MediaPlayer _player = new MediaPlayer();
        private readonly DispatcherTimer _timer;
        private readonly Dispatcher _dispatcher;

        private bool _durationKnown;

        public enum PlayMode { Sequential = 0, RepeatOne = 1, Shuffle = 2 }

        /// <summary>播放模式：顺序 / 单曲循环 / 随机</summary>
        public PlayMode Mode { get; set; } = PlayMode.Sequential;

        /// <summary>切模式并返回新模式</summary>
        public PlayMode CycleMode()
        {
            Mode = (PlayMode)(((int)Mode + 1) % 3);
            Notify();
            return Mode;
        }

        public List<string> Tracks { get; private set; } = new List<string>();
        public int Index { get; private set; } = -1;

        public bool HasTrack => Index >= 0 && Index < Tracks.Count;
        public bool IsPlaying { get; private set; }

        /// <summary>上一条播放失败（多半是系统缺这个格式的解码器）</summary>
        public bool Failed { get; private set; }
        public TimeSpan Duration { get; private set; }

        public string CurrentPath => HasTrack ? Tracks[Index] : "";

        /// <summary>文件名里带「歌手 - 歌名」就拆开，否则整段当歌名</summary>
        private string _tagPath;
        private string _tagTitle;
        private string _tagArtist;

        private void EnsureTags()
        {
            string path = CurrentPath;
            if (string.Equals(path, _tagPath, StringComparison.OrdinalIgnoreCase)) return;

            _tagPath = path;
            _tagTitle = null;
            _tagArtist = null;
            if (string.IsNullOrEmpty(path)) return;

            try
            {
                using (var file = TagLib.File.Create(path))
                {
                    _tagTitle = file.Tag.Title;
                    _tagArtist = file.Tag.FirstPerformer;
                    if (string.IsNullOrWhiteSpace(_tagArtist))
                        _tagArtist = file.Tag.FirstAlbumArtist;
                }
            }
            catch { }
        }

        public string Title
        {
            get
            {
                if (!HasTrack) return "";
                EnsureTags();
                if (!string.IsNullOrWhiteSpace(_tagTitle)) return _tagTitle.Trim();
                var (_, title) = SplitName(Path.GetFileNameWithoutExtension(Tracks[Index]));
                return title;
            }
        }

        public string Artist
        {
            get
            {
                if (!HasTrack) return "";
                EnsureTags();
                if (!string.IsNullOrWhiteSpace(_tagArtist)) return _tagArtist.Trim();
                var (artist, _) = SplitName(Path.GetFileNameWithoutExtension(Tracks[Index]));
                return artist;
            }
        }

        private static (string Artist, string Title) SplitName(string name)
        {
            int split = name.IndexOf(" - ", StringComparison.Ordinal);
            if (split > 0 && split + 3 < name.Length)
                return (name.Substring(0, split).Trim(), name.Substring(split + 3).Trim());

            return ("", name);
        }

        /// <summary>状态/进度有变化（UI 线程）</summary>
        public event Action Changed;

        public LocalPlayer()
        {
            _dispatcher = Dispatcher.CurrentDispatcher;

            _player.MediaOpened += (s, e) =>
            {
                _durationKnown = _player.NaturalDuration.HasTimeSpan;
                Duration = _durationKnown ? _player.NaturalDuration.TimeSpan : TimeSpan.Zero;
                IsPlaying = true;
                Failed = false;
                Notify();
            };

            _player.MediaEnded += (s, e) =>
        {
            // 单曲循环 / 随机 / 顺序
            switch (Mode)
            {
                case PlayMode.RepeatOne:
                    Play(Index);
                    break;
                case PlayMode.Shuffle:
                    PlayRandomNext();
                    break;
                default:
                    Next();
                    break;
            }
        };

            _player.MediaFailed += (s, e) =>
            {
                string file = CurrentPath;
                SettingsStore.Log("本地播放失败(" + Path.GetFileName(file) + "): "
                                  + (e.ErrorException?.Message ?? "格式不支持"));

                // WMA / OGG 这类系统解码器不一定齐，转成 WAV 再播一次
                if (!_fallbackTried)
                {
                    _fallbackTried = true;
                    string wav = TryConvertToWav(file);
                    if (wav != null)
                    {
                        try
                        {
                            SettingsStore.Log("已转码为 WAV 重试: " + Path.GetFileName(wav));
                            _player.Open(new Uri(wav));
                            _player.Play();
                            IsPlaying = true;
                            Failed = false;
                            Notify();
                            return;
                        }
                        catch (Exception ex2)
                        {
                            SettingsStore.Log("WAV 重试失败: " + ex2.Message);
                        }
                    }
                }

                IsPlaying = false;
                Failed = true;
                Notify();
            };

            _timer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromMilliseconds(500)
            };
            _timer.Tick += (s, e) =>
            {
                if (HasTrack) Notify();
            };
            _timer.Start();
        }

        private bool _fallbackTried;

        // 静态 Random：每次 new Random() 在极短时间内种子相同，会重复同一首
        private static readonly Random _rng = new Random();

        // 最近播过的曲目下标，随机时避开，避免"随机等于循环同几首"
        private readonly Queue<int> _recent = new Queue<int>();

        /// <summary>
        /// 把系统解不了的格式（OGG / WMA / M4A…）转成 WAV 缓存起来。
        /// OGG/OPUS 用 Vorbis 解码器，其它交给 MediaFoundation。返回缓存文件路径，失败返回 null。
        /// </summary>
        private static string TryConvertToWav(string src)
        {
            try
            {
                if (string.IsNullOrEmpty(src) || !File.Exists(src)) return null;

                string cache = Path.Combine(Path.GetTempPath(), "DesktopDock", "wavcache");
                Directory.CreateDirectory(cache);

                var info = new FileInfo(src);
                string safe = string.Join("_", Path.GetFileNameWithoutExtension(src).Split(Path.GetInvalidFileNameChars()));
                string outPath = Path.Combine(cache, safe + "_" + info.Length + ".wav");

                if (File.Exists(outPath) && new FileInfo(outPath).Length > 44)
                    return outPath;

                string ext = Path.GetExtension(src).ToLowerInvariant();
                WaveStream reader;

                if (ext == ".ogg" || ext == ".oga" || ext == ".opus")
                    reader = new NAudio.Vorbis.VorbisWaveReader(src);
                else
                    reader = new MediaFoundationReader(src);

                using (reader)
                using (var writer = new WaveFileWriter(outPath, reader.WaveFormat))
                {
                    byte[] buffer = new byte[16384];
                    int read;
                    while ((read = reader.Read(buffer, 0, buffer.Length)) > 0)
                        writer.Write(buffer, 0, read);
                }

                return outPath;
            }
            catch (Exception ex)
            {
                SettingsStore.Log("转码失败(" + Path.GetFileName(src) + "): " + ex.Message);
                return null;
            }
        }

        public TimeSpan Position => _player.Position;

        /// <summary>扫描文件夹里的音频文件（含子目录；按相对路径排序）</summary>
        public int LoadFolder(string folder)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
                {
                    Tracks = new List<string>();
                    Index = -1;
                    Notify();
                    return 0;
                }

                var files = new List<string>();
                Scan(folder, files, 0);

                Tracks = files
                    .OrderBy(f => Path.GetFileName(f), StringComparer.CurrentCultureIgnoreCase)
                    .ToList();

                if (Index >= Tracks.Count) Index = -1;
                Notify();
                return Tracks.Count;
            }
            catch (Exception ex)
            {
                SettingsStore.Log("扫描音乐文件夹失败: " + ex.Message);
                Tracks = new List<string>();
                return 0;
            }
        }

        /// <summary>手写递归：遇到没权限的子目录跳过，不影响其它目录</summary>
        private static void Scan(string folder, List<string> files, int depth)
        {
            if (depth > 6 || files.Count > 3000) return;

            try
            {
                foreach (string file in Directory.GetFiles(folder))
                {
                    if (SupportedExtensions.Contains(Path.GetExtension(file).ToLowerInvariant()))
                        files.Add(file);

                    if (files.Count > 3000) return;
                }
            }
            catch
            {
                // 这个目录读不了就算了
            }

            try
            {
                foreach (string dir in Directory.GetDirectories(folder))
                    Scan(dir, files, depth + 1);
            }
            catch
            {
                // 忽略
            }
        }

        public void Play(int index)
        {
            if (index < 0 || index >= Tracks.Count) return;

            try
            {
                Index = index;
                PushRecent(index);
                _fallbackTried = false;
                _durationKnown = false;
                Duration = TimeSpan.Zero;
                IsPlaying = true;
                Failed = false;

                _player.Open(new Uri(Tracks[index]));
                _player.Play();
                SettingsStore.Log("本地播放: " + Path.GetFileName(Tracks[index]));
                Notify();
            }
            catch (Exception ex)
            {
                SettingsStore.Log("播放失败(" + Path.GetFileName(Tracks[index]) + "): " + ex.Message);
                IsPlaying = false;
                Notify();
            }
        }

        /// <summary>记录最近播放，随机时用来避开</summary>
        private void PushRecent(int index)
        {
            _recent.Enqueue(index);
            int keep = Math.Max(1, Math.Min(12, Tracks.Count / 4));
            while (_recent.Count > keep) _recent.Dequeue();
        }

        /// <summary>随机下一首：避开当前这首和最近播过的若干首</summary>
        public void PlayRandomNext()
        {
            if (Tracks.Count == 0) return;
            if (Tracks.Count == 1) { Play(0); return; }

            int next = Index;
            for (int tries = 0; tries < 200; tries++)
            {
                int candidate = _rng.Next(Tracks.Count);
                if (candidate == Index) continue;
                if (_recent.Contains(candidate)) continue;
                next = candidate;
                break;
            }

            // 兜底：实在避不开（曲库太小）就随便挑一首不同的
            if (next == Index)
                next = (Index + 1 + _rng.Next(Tracks.Count - 1)) % Tracks.Count;

            Play(next);
        }

        /// <summary>音量 0~1</summary>
        public double Volume
        {
            get => _player.Volume;
            set
            {
                try { _player.Volume = Math.Max(0, Math.Min(1, value)); }
                catch { }
            }
        }

        public bool IsMuted { get; private set; }

        public void ToggleMute()
        {
            try
            {
                IsMuted = !IsMuted;
                _player.IsMuted = IsMuted;
                Notify();
            }
            catch { }
        }

        public void TogglePlayPause()
        {
            if (!HasTrack) return;

            try
            {
                if (IsPlaying)
                {
                    _player.Pause();
                    IsPlaying = false;
                }
                else
                {
                    _player.Play();
                    IsPlaying = true;
                }
            }
            catch (Exception ex)
            {
                SettingsStore.Log("本地播放切换失败: " + ex.Message);
            }

            Notify();
        }

        public void Next()
        {
            if (Tracks.Count == 0) return;

            // 随机模式下，点「下一首」也应该是随机，而不是顺序往后挪
            if (Mode == PlayMode.Shuffle) { PlayRandomNext(); return; }

            Play((Index + 1) % Tracks.Count);
        }

        public void Previous()
        {
            if (Tracks.Count == 0) return;
            Play(Index <= 0 ? Tracks.Count - 1 : Index - 1);
        }

        /// <summary>拖动进度条：本地播放可以直接跳到任意位置</summary>
        public void Seek(TimeSpan position)
        {
            if (!HasTrack) return;

            try
            {
                if (position < TimeSpan.Zero) position = TimeSpan.Zero;
                if (_durationKnown && position > Duration) position = Duration;
                _player.Position = position;
                Notify();
            }
            catch
            {
                // 有些格式不支持 seek，忽略
            }
        }

        public void Stop()
        {
            try { _player.Stop(); } catch { }
            IsPlaying = false;
            Index = -1;
            Notify();
        }

        private void Notify()
        {
            if (_dispatcher.CheckAccess())
            {
                Changed?.Invoke();
                return;
            }

            try { _dispatcher.BeginInvoke(new Action(() => Changed?.Invoke())); }
            catch { }
        }
    }
}
