using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace LocalMusic
{
    public class Song
    {
        public int id { get; set; }
        public string path { get; set; }
        public string title { get; set; }
        public string artist { get; set; }
        public string album { get; set; }
        public int track { get; set; }
        public int year { get; set; }
        public double duration { get; set; }
        public long size { get; set; }
        public long mtime { get; set; }
        public string ext { get; set; }
        public bool cover { get; set; }
        public string folder { get; set; }
    }

    public class MusicLibrary
    {
        public static readonly string[] AudioExtensions = new string[] { ".mp3", ".flac", ".wav", ".m4a", ".aac", ".ogg", ".opus", ".ape", ".wma", ".m4b" };

        private readonly object sync = new object();
        private readonly object coverLock = new object();
        private List<Song> songs = new List<Song>();
        private Dictionary<int, Song> byId = new Dictionary<int, Song>();
        private List<string> roots = new List<string>();
        private string songsJson = "";
        private bool scanning = false;
        private bool ready = false;
        private string lastError = "";
        private long scanMs = 0;
        private int scannedFiles = 0;
        private int totalFiles = 0;
        private long lastScanTicks = 0;
        private int lastTotal = 0;
        private Dictionary<int, byte[]> coverCache = new Dictionary<int, byte[]>();
        private long coverCacheBytes = 0;

        public event EventHandler ScanCompleted;

        public List<string> Roots
        {
            get { lock (sync) { return new List<string>(roots); } }
        }

        public bool Ready { get { lock (sync) { return ready; } } }
        public bool Scanning { get { lock (sync) { return scanning; } } }
        public int Total { get { lock (sync) { return songs.Count; } } }

        public void SetRoots(List<string> newRoots)
        {
            List<string> clean = new List<string>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (newRoots != null)
            {
                foreach (string r in newRoots)
                {
                    if (string.IsNullOrEmpty(r)) continue;
                    string full;
                    try { full = Path.GetFullPath(r); } catch { continue; }
                    if (!Directory.Exists(full)) continue;
                    full = full.TrimEnd('\\');
                    if (seen.Add(full)) clean.Add(full);
                }
            }
            lock (sync) { roots = clean; }
        }

        public void StartScan()
        {
            lock (sync)
            {
                if (scanning) return;
                scanning = true;
                ready = false;
            }
            ThreadPool.QueueUserWorkItem(delegate { DoScan(); });
        }

        public void ScanNow()
        {
            lock (sync) { scanning = true; }
            DoScan();
        }

        private void DoScan()
        {
            DateTime started = DateTime.Now;
            string error = "";
            List<Song> result = new List<Song>();
            List<string> rootList;
            lock (sync) { rootList = new List<string>(roots); }
            try
            {
                List<string> files = new List<string>();
                HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string root in rootList)
                {
                    if (!Directory.Exists(root)) continue;
                    CollectFiles(root, files, seen, 0);
                }
                lock (sync) { totalFiles = files.Count; scannedFiles = 0; }

                ConcurrentBag<Song> bag = new ConcurrentBag<Song>();
                int scanned = 0;
                ParallelOptions opt = new ParallelOptions();
                opt.MaxDegreeOfParallelism = Math.Max(2, Math.Min(6, Environment.ProcessorCount));
                Parallel.ForEach(files, opt, delegate (string file)
                {
                    try
                    {
                        Song s = BuildSong(file);
                        if (s != null) bag.Add(s);
                    }
                    catch (Exception ex) { ConfigStore.Log("scan file " + file + " :: " + ex.Message); }
                    Interlocked.Increment(ref scanned);
                    lock (sync) { scannedFiles = scanned; }
                });
                result.AddRange(bag);
                result.Sort(CompareSongs);
                AssignIds(result);
            }
            catch (Exception ex)
            {
                error = ex.Message;
                ConfigStore.Log("scan :: " + ex.ToString());
            }

            int count = result.Count;
            scanMs = (long)(DateTime.Now - started).TotalMilliseconds;
            string json;
            try
            {
                json = BuildSongsJson(result);
            }
            catch (Exception ex)
            {
                error = ex.Message;
                json = "{\"ready\":true,\"total\":" + count + ",\"songs\":[]}";
            }

            lock (sync)
            {
                songs = result;
                byId = new Dictionary<int, Song>();
                foreach (Song s in result) byId[s.id] = s;
                songsJson = json;
                scanning = false;
                ready = true;
                lastError = error;
                lastScanTicks = DateTime.Now.Ticks;
                lastTotal = count;
                coverCache.Clear();
                coverCacheBytes = 0;
            }
            try { EventHandler h = ScanCompleted; if (h != null) h(this, EventArgs.Empty); } catch { }
        }

        private void CollectFiles(string root, List<string> files, HashSet<string> seen, int depth)
        {
            if (depth > 14) return;
            if (files.Count > 50000) return;
            string exeDir = ConfigStore.ExeDir.TrimEnd('\\');
            string dataDir = ConfigStore.DataDir.TrimEnd('\\');
            IEnumerable<string> dirs;
            try { dirs = Directory.EnumerateDirectories(root); } catch { return; }
            foreach (string dir in dirs)
            {
                try
                {
                    string full = Path.GetFullPath(dir).TrimEnd('\\');
                    if (string.Equals(full, exeDir, StringComparison.OrdinalIgnoreCase)) continue;
                    if (string.Equals(full, dataDir, StringComparison.OrdinalIgnoreCase)) continue;
                    if (full.StartsWith(exeDir + "\\", StringComparison.OrdinalIgnoreCase)) continue;
                    string name = Path.GetFileName(full);
                    if (SkipDirName(name)) continue;
                    DirectoryInfo di = new DirectoryInfo(full);
                    if ((di.Attributes & FileAttributes.System) != 0) continue;
                    if ((di.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    CollectFiles(full, files, seen, depth + 1);
                }
                catch { }
            }

            IEnumerable<string> fs;
            try { fs = Directory.EnumerateFiles(root); } catch { return; }
            foreach (string f in fs)
            {
                if (!IsAudio(f)) continue;
                string full;
                try { full = Path.GetFullPath(f); } catch { continue; }
                if (!seen.Add(full)) continue;
                files.Add(full);
            }
        }

        private static bool SkipDirName(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            string n = name.ToLowerInvariant();
            if (n.StartsWith(".")) return true;
            if (n == "node_modules" || n == "$recycle.bin" || n == "system volume information" || n == "recovery") return true;
            if (n == "windows" || n == "program files" || n == "program files (x86)" || n == "programdata") return true;
            return false;
        }

        public static bool IsAudio(string path)
        {
            string e = Path.GetExtension(path).ToLowerInvariant();
            foreach (string a in AudioExtensions) if (a == e) return true;
            return false;
        }

        private Song BuildSong(string fullPath)
        {
            if (!File.Exists(fullPath)) return null;
            FileInfo fi = new FileInfo(fullPath);
            TrackMeta meta = Metadata.Read(fullPath);
            string dir = Path.GetDirectoryName(fullPath);
            string folderName = Path.GetFileName(dir);
            string fileName = Path.GetFileNameWithoutExtension(fullPath);
            string artist = CleanTag(meta.artist);
            string album = CleanTag(meta.album);
            string title = CleanTag(meta.title);
            int track = meta.track;
            int year = (meta.year >= 1900 && meta.year <= 2100) ? meta.year : 0;

            // 目录约定：<音乐库根目录>/<歌手>/<专辑>/...。目录结构清晰时优先采用目录信息，
            // 这样即使 ID3 标签缺失或写错，也能按文件夹稳定归类。
            string[] relative = RelativeToRoot(fullPath);
            if (relative.Length >= 2)
            {
                string folderArtist = CleanTag(relative[0]);
                string folderAlbum = CleanTag(relative[1]);
                if (!string.IsNullOrEmpty(folderArtist)) artist = folderArtist;
                if (!string.IsNullOrEmpty(folderAlbum)) album = folderAlbum;
            }

            if (string.IsNullOrEmpty(artist))
            {
                int dash = fileName.IndexOf(" - ", StringComparison.Ordinal);
                if (dash > 0)
                {
                    artist = fileName.Substring(0, dash).Trim();
                    if (string.IsNullOrEmpty(title)) title = fileName.Substring(dash + 3).Trim();
                }
                else
                {
                    string[] parts = RelativeDirs(fullPath);
                    if (parts.Length >= 2) artist = parts[parts.Length - 2];
                }
            }
            if (string.IsNullOrEmpty(album))
            {
                album = CleanAlbum(folderName);
            }
            else
            {
                album = CleanAlbum(album);
            }
            if (string.IsNullOrEmpty(title))
            {
                title = fileName;
                int dash = title.IndexOf(" - ", StringComparison.Ordinal);
                if (dash > 0 && !string.IsNullOrEmpty(artist) && title.StartsWith(artist, StringComparison.OrdinalIgnoreCase))
                    title = title.Substring(dash + 3);
                title = System.Text.RegularExpressions.Regex.Replace(title, @"^\d{1,3}[\.\-_\s]+", "");
            }
            if (track == 0)
            {
                System.Text.RegularExpressions.Match mm = System.Text.RegularExpressions.Regex.Match(fileName, @"^(\d{1,3})[\.\-_\s]+");
                if (mm.Success) int.TryParse(mm.Groups[1].Value, out track);
            }
            if (string.IsNullOrEmpty(artist)) artist = "未知歌手";
            if (string.IsNullOrEmpty(album)) album = "未知专辑";
            if (string.IsNullOrEmpty(title)) title = fileName;

            Song s = new Song();
            s.path = fullPath;
            s.title = title.Trim();
            s.artist = artist.Trim();
            s.album = album.Trim();
            s.track = track;
            s.year = year;
            s.duration = Math.Round(meta.duration, 1);
            s.size = fi.Length;
            s.mtime = (long)(fi.LastWriteTimeUtc - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
            s.ext = Path.GetExtension(fullPath).TrimStart('.').ToLowerInvariant();
            s.folder = dir;
            s.cover = meta.hasCover || HasSidecarCover(dir);
            return s;
        }

        private static string[] RelativeDirs(string fullPath)
        {
            try
            {
                string dir = Path.GetDirectoryName(fullPath);
                List<string> parts = new List<string>();
                DirectoryInfo di = new DirectoryInfo(dir);
                while (di != null && di.Parent != null)
                {
                    parts.Insert(0, di.Name);
                    di = di.Parent;
                    if (parts.Count > 8) break;
                }
                return parts.ToArray();
            }
            catch { return new string[0]; }
        }

        /// <summary>
        /// 返回文件所在目录相对于“最近一层音乐库根目录”的各级目录名。
        /// 例如根目录 D:\Music，文件 D:\Music\歌手\专辑\a.mp3 返回 ["歌手", "专辑"]。
        /// 不在任何根目录下时返回空数组。
        /// </summary>
        private string[] RelativeToRoot(string fullPath)
        {
            string dir;
            try { dir = Path.GetFullPath(Path.GetDirectoryName(fullPath)); }
            catch { return new string[0]; }

            List<string> rootList;
            lock (sync) { rootList = new List<string>(roots); }
            string best = null;
            foreach (string root in rootList)
            {
                string full;
                try { full = Path.GetFullPath(root).TrimEnd('\\'); }
                catch { continue; }
                if (dir.Equals(full, StringComparison.OrdinalIgnoreCase) ||
                    dir.StartsWith(full + "\\", StringComparison.OrdinalIgnoreCase))
                {
                    if (best == null || full.Length > best.Length) best = full;
                }
            }
            if (best == null) return new string[0];

            string rel = dir.Substring(best.Length).Trim('\\');
            if (rel.Length == 0) return new string[0];
            return rel.Split('\\');
        }

        private static string CleanTag(string value)
        {
            string s = (value ?? "").Trim();
            if (s.Length == 0) return "";
            int bad = 0;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '�' || (c < 32 && c != '	')) bad++;
            }
            if (bad > 0 || s.Length > 160) return "";
            return s;
        }

        private static string CleanAlbum(string album)
        {
            string a = (album ?? "").Trim();
            a = System.Text.RegularExpressions.Regex.Replace(a, @"\s*-\s*Single\s*$", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            a = System.Text.RegularExpressions.Regex.Replace(a, @"\s*-\s*EP\s*$", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            return a.Trim();
        }

        private static bool HasSidecarCover(string dir)
        {
            try
            {
                string[] names = new string[] { "cover.jpg", "cover.png", "folder.jpg", "Folder.jpg", "front.jpg" };
                foreach (string n in names) if (File.Exists(Path.Combine(dir, n))) return true;
                foreach (string f in Directory.GetFiles(dir, "*.jpg"))
                {
                    string name = Path.GetFileName(f).ToLowerInvariant();
                    if (name.StartsWith("albumart") || name.StartsWith("folder")) return true;
                }
            }
            catch { }
            return false;
        }

        private static int CompareSongs(Song a, Song b)
        {
            int c = string.Compare(a.artist, b.artist, CultureInfo.CurrentCulture, CompareOptions.IgnoreCase);
            if (c != 0) return c;
            c = string.Compare(a.album, b.album, CultureInfo.CurrentCulture, CompareOptions.IgnoreCase);
            if (c != 0) return c;
            if (a.track != b.track) return a.track.CompareTo(b.track);
            return string.Compare(a.title, b.title, CultureInfo.CurrentCulture, CompareOptions.IgnoreCase);
        }

        private static void AssignIds(List<Song> list)
        {
            HashSet<int> used = new HashSet<int>();
            foreach (Song s in list)
            {
                int id = Fnv(s.path.ToLowerInvariant());
                while (id == 0 || used.Contains(id)) id = (id + 1) & 0x7FFFFFFF;
                used.Add(id);
                s.id = id;
            }
        }

        private static int Fnv(string text)
        {
            uint h = 2166136261;
            for (int i = 0; i < text.Length; i++)
            {
                h ^= (byte)text[i];
                h *= 16777619;
            }
            return (int)(h & 0x7FFFFFFF);
        }

        private string BuildSongsJson(List<Song> list)
        {
            Dictionary<string, object> root = new Dictionary<string, object>();
            root["ready"] = true;
            root["scanning"] = false;
            root["total"] = list.Count;
            root["songs"] = list;
            root["scanMs"] = scanMs;
            root["roots"] = Roots;
            return new JavaScriptSerializer().Serialize(root);
        }

        public string SongsJson()
        {
            lock (sync)
            {
                if (!string.IsNullOrEmpty(songsJson)) return songsJson;
                Dictionary<string, object> root = new Dictionary<string, object>();
                root["ready"] = ready;
                root["scanning"] = scanning;
                root["total"] = songs.Count;
                root["songs"] = new List<Song>();
                root["roots"] = roots;
                root["scanMs"] = scanMs;
                return new JavaScriptSerializer().Serialize(root);
            }
        }

        public string StatusJson()
        {
            lock (sync)
            {
                Dictionary<string, object> root = new Dictionary<string, object>();
                root["ready"] = ready;
                root["scanning"] = scanning;
                root["total"] = songs.Count;
                root["totalFiles"] = totalFiles;
                root["scannedFiles"] = scannedFiles;
                root["scanMs"] = scanMs;
                root["error"] = lastError;
                root["roots"] = roots;
                root["lastScan"] = lastScanTicks;
                return new JavaScriptSerializer().Serialize(root);
            }
        }

        public Song GetSong(int id)
        {
            lock (sync)
            {
                Song s;
                if (byId.TryGetValue(id, out s)) return s;
                return null;
            }
        }

        public byte[] GetCover(int id)
        {
            Song s = GetSong(id);
            if (s == null) return null;
            lock (coverLock)
            {
                byte[] cached;
                if (coverCache.TryGetValue(id, out cached)) return cached;
            }
            byte[] data = Metadata.GetCover(s.path);
            if (data != null && data.Length > 0)
            {
                lock (coverLock)
                {
                    if (coverCacheBytes > 120L * 1024 * 1024) { coverCache.Clear(); coverCacheBytes = 0; }
                    coverCache[id] = data;
                    coverCacheBytes += data.Length;
                }
            }
            return data;
        }

        public string GetLyrics(int id)
        {
            Song s = GetSong(id);
            if (s == null) return "";
            return Metadata.GetLyrics(s.path);
        }

        public string GetSongsJsonForOrganize()
        {
            lock (sync)
            {
                Dictionary<string, object> root = new Dictionary<string, object>();
                root["total"] = songs.Count;
                root["songs"] = songs;
                return new JavaScriptSerializer().Serialize(root);
            }
        }
    }
}
