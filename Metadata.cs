using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace LocalMusic
{
    public class TrackMeta
    {
        public string title = "";
        public string artist = "";
        public string album = "";
        public int track = 0;
        public int year = 0;
        public double duration = 0;
        public bool hasCover = false;
        public string embeddedLyrics = "";
    }

    public static class Metadata
    {
        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);
        private static readonly Encoding Gb = Encoding.GetEncoding(54936);
        private static readonly Encoding GbStrict = Encoding.GetEncoding(54936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        private static readonly Encoding Latin1 = Encoding.GetEncoding(28591);

        public static TrackMeta Read(string path)
        {
            TrackMeta m = new TrackMeta();
            string ext = Path.GetExtension(path).ToLowerInvariant();
            try
            {
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    long len = fs.Length;
                    if (ext == ".mp3") ReadMp3(fs, len, m);
                    else if (ext == ".m4a" || ext == ".mp4" || ext == ".aac" || ext == ".m4b") ReadMp4(fs, len, m);
                    else if (ext == ".flac") ReadFlac(fs, len, m);
                    else if (ext == ".wav") ReadWav(fs, len, m);
                    else if (ext == ".ogg" || ext == ".opus") ReadOgg(fs, len, m);
                }
            }
            catch (Exception ex) { ConfigStore.Log("metadata " + path + " :: " + ex.Message); }
            return m;
        }

        public static byte[] GetCover(string path)
        {
            string ext = Path.GetExtension(path).ToLowerInvariant();
            byte[] embedded = null;
            try
            {
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    long len = fs.Length;
                    if (ext == ".mp3") embedded = Mp3Cover(fs, len);
                    else if (ext == ".m4a" || ext == ".mp4" || ext == ".m4b") embedded = Mp4Cover(fs, len);
                    else if (ext == ".flac") embedded = FlacCover(fs, len);
                }
            }
            catch { }
            if (embedded != null && embedded.Length > 0) return embedded;
            return SidecarCover(path);
        }

        public static string GetLyrics(string path)
        {
            try
            {
                string dir = Path.GetDirectoryName(path);
                string baseName = Path.GetFileNameWithoutExtension(path);
                if (Directory.Exists(dir))
                {
                    foreach (string f in Directory.GetFiles(dir))
                    {
                        string e = Path.GetExtension(f).ToLowerInvariant();
                        if (e == ".lrc" && string.Equals(Path.GetFileNameWithoutExtension(f), baseName, StringComparison.OrdinalIgnoreCase))
                            return DecodeFileText(f);
                    }
                    foreach (string f in Directory.GetFiles(dir))
                    {
                        string e = Path.GetExtension(f).ToLowerInvariant();
                        if (e == ".lrc" && Path.GetFileNameWithoutExtension(f).IndexOf(baseName, StringComparison.OrdinalIgnoreCase) >= 0)
                            return DecodeFileText(f);
                    }
                }
            }
            catch { }

            try
            {
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    long len = fs.Length;
                    string ext = Path.GetExtension(path).ToLowerInvariant();
                    TrackMeta m = new TrackMeta();
                    if (ext == ".mp3") ReadMp3(fs, len, m);
                    else if (ext == ".m4a" || ext == ".mp4" || ext == ".m4b") ReadMp4(fs, len, m);
                    if (!string.IsNullOrEmpty(m.embeddedLyrics)) return m.embeddedLyrics;
                }
            }
            catch { }
            return "";
        }

        public static string DecodeFileText(string path)
        {
            try
            {
                byte[] b = File.ReadAllBytes(path);
                int offset = 0;
                if (b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF) offset = 3;
                return DecodeBytes(b, offset, b.Length - offset).Replace("\r\n", "\n");
            }
            catch { return ""; }
        }

        private static string DecodeBytes(byte[] b, int start, int count)
        {
            if (count <= 0) return "";
            try
            {
                return StrictUtf8.GetString(b, start, count).Trim('\0', ' ', '\r', '\n', '\t');
            }
            catch
            {
                try { return GbStrict.GetString(b, start, count).Trim('\0', ' ', '\r', '\n', '\t'); }
                catch { return Gb.GetString(b, start, count).Trim('\0', ' ', '\r', '\n', '\t'); }
            }
        }

        private static string DecodeTextFrame(byte[] data)
        {
            if (data == null || data.Length == 0) return "";
            int enc = data[0];
            int s = 1;
            int n = data.Length - 1;
            try
            {
                if (enc == 0) return DecodeBytes(data, s, n);
                if (enc == 3) return StrictUtf8.GetString(data, s, n).Trim('\0', ' ');
                if (enc == 1 || enc == 2)
                {
                    Encoding e = Encoding.Unicode;
                    if (data.Length >= 3 && data[1] == 0xFE && data[2] == 0xFF) { e = Encoding.BigEndianUnicode; s = 3; n = data.Length - 3; }
                    else if (data.Length >= 3 && data[1] == 0xFF && data[2] == 0xFE) { e = Encoding.Unicode; s = 3; n = data.Length - 3; }
                    else if (enc == 2) e = Encoding.BigEndianUnicode;
                    return e.GetString(data, s, n).Trim('\0', ' ');
                }
            }
            catch { }
            return DecodeBytes(data, s, Math.Max(0, n));
        }

        private static byte[] ReadAt(FileStream fs, long pos, int count)
        {
            if (pos < 0 || count <= 0) return new byte[0];
            if (pos + count > fs.Length) count = (int)Math.Max(0, fs.Length - pos);
            byte[] buf = new byte[count];
            fs.Position = pos;
            int read = 0;
            while (read < count)
            {
                int n = fs.Read(buf, read, count - read);
                if (n <= 0) break;
                read += n;
            }
            if (read == count) return buf;
            byte[] smaller = new byte[read];
            Array.Copy(buf, smaller, read);
            return smaller;
        }

        private static int Be32(byte[] b, int p)
        {
            if (p + 4 > b.Length) return 0;
            return (b[p] << 24) | (b[p + 1] << 16) | (b[p + 2] << 8) | b[p + 3];
        }

        private static int Be16(byte[] b, int p)
        {
            if (p + 2 > b.Length) return 0;
            return (b[p] << 8) | b[p + 1];
        }

        private static int Syncsafe(byte[] b, int p)
        {
            if (p + 4 > b.Length) return 0;
            return ((b[p] & 0x7F) << 21) | ((b[p + 1] & 0x7F) << 14) | ((b[p + 2] & 0x7F) << 7) | (b[p + 3] & 0x7F);
        }

        private static long Le64(byte[] b, int p)
        {
            if (p + 8 > b.Length) return 0;
            return (long)b[p] | ((long)b[p + 1] << 8) | ((long)b[p + 2] << 16) | ((long)b[p + 3] << 24)
                 | ((long)b[p + 4] << 32) | ((long)b[p + 5] << 40) | ((long)b[p + 6] << 48) | ((long)b[p + 7] << 56);
        }

        private static int Le32(byte[] b, int p)
        {
            if (p + 4 > b.Length) return 0;
            return b[p] | (b[p + 1] << 8) | (b[p + 2] << 16) | (b[p + 3] << 24);
        }

        /* ---------------- MP3 / ID3 ---------------- */

        private static int ReadMp3(FileStream fs, long len, TrackMeta m)
        {
            int id3End = 0;
            long readLen = Math.Min(len, 8L * 1024 * 1024);
            byte[] head = ReadAt(fs, 0, (int)readLen);
            if (head.Length >= 10 && head[0] == 'I' && head[1] == 'D' && head[2] == '3')
            {
                int ver = head[3];
                int flags = head[5];
                int tagSize = Syncsafe(head, 6);
                id3End = 10 + tagSize;
                if (id3End > head.Length) id3End = head.Length;
                ParseId3Frames(head, ver, flags, 10, id3End, m);
            }

            if (len >= 128)
            {
                byte[] tail = ReadAt(fs, len - 128, 128);
                if (tail.Length == 128 && tail[0] == 'T' && tail[1] == 'A' && tail[2] == 'G')
                {
                    if (string.IsNullOrEmpty(m.title)) m.title = DecodeBytes(tail, 3, 30);
                    if (string.IsNullOrEmpty(m.artist)) m.artist = DecodeBytes(tail, 33, 30);
                    if (string.IsNullOrEmpty(m.album)) m.album = DecodeBytes(tail, 63, 30);
                    if (m.year == 0) int.TryParse(DecodeBytes(tail, 93, 4), out m.year);
                }
            }

            m.duration = Mp3Duration(fs, id3End, len, head);
            return id3End;
        }

        private static void ParseId3Frames(byte[] b, int ver, int flags, int start, int end, TrackMeta m)
        {
            int pos = start;
            bool tagUnsync = (flags & 0x80) != 0;
            if ((flags & 0x40) != 0 && pos + 4 <= end)
            {
                if (ver == 4) pos += Syncsafe(b, pos);
                else pos += 4 + Be32(b, pos);
            }
            while (pos + 10 <= end)
            {
                if (!(b[pos] >= 'A' && b[pos] <= 'Z')) break;
                string id = Latin1.GetString(b, pos, 4);
                int size = ver == 4 ? Syncsafe(b, pos + 4) : Be32(b, pos + 4);
                if (size < 0 || pos + 10 + size > end) break;
                int fflags = Be16(b, pos + 8);
                int dataPos = pos + 10;
                int dataLen = size;
                if (ver == 4 && (fflags & 0x0004) != 0) { dataPos += 4; dataLen -= 4; }
                bool unsync = tagUnsync || (ver == 4 && (fflags & 0x0002) != 0);
                if (dataLen > 0)
                {
                    byte[] data;
                    if (unsync)
                    {
                        List<byte> list = new List<byte>(dataLen);
                        for (int i = 0; i < dataLen; i++)
                        {
                            list.Add(b[dataPos + i]);
                            if (b[dataPos + i] == 0xFF && i + 1 < dataLen && b[dataPos + i + 1] == 0x00) i++;
                        }
                        data = list.ToArray();
                    }
                    else
                    {
                        data = new byte[dataLen];
                        Array.Copy(b, dataPos, data, 0, dataLen);
                    }
                    ApplyId3Frame(id, data, m);
                }
                pos += 10 + size;
            }
        }

        private static void ApplyId3Frame(string id, byte[] data, TrackMeta m)
        {
            if (id == "TIT2") m.title = DecodeTextFrame(data);
            else if (id == "TPE1") m.artist = DecodeTextFrame(data);
            else if (id == "TALB") m.album = DecodeTextFrame(data);
            else if (id == "TRCK")
            {
                string s = DecodeTextFrame(data);
                int slash = s.IndexOf('/');
                if (slash >= 0) s = s.Substring(0, slash);
                int t; if (int.TryParse(s.Trim(), out t)) m.track = t;
            }
            else if (id == "TYER" || id == "TDRC")
            {
                string s = DecodeTextFrame(data);
                if (s.Length >= 4) int.TryParse(s.Substring(0, 4), out m.year);
            }
            else if (id == "APIC") m.hasCover = true;
            else if (id == "USLT")
            {
                try
                {
                    int enc = data[0];
                    int p = 4;
                    if (enc == 1 || enc == 2)
                    {
                        while (p + 1 < data.Length && !(data[p] == 0 && data[p + 1] == 0)) p += 2;
                        p += 2;
                    }
                    else
                    {
                        while (p < data.Length && data[p] != 0) p++;
                        p++;
                    }
                    if (p < data.Length)
                    {
                        byte[] txt = new byte[data.Length - p];
                        Array.Copy(data, p, txt, 0, txt.Length);
                        byte[] framed = new byte[txt.Length + 1];
                        framed[0] = (byte)enc;
                        Array.Copy(txt, 0, framed, 1, txt.Length);
                        m.embeddedLyrics = DecodeTextFrame(framed).Replace("\r\n", "\n");
                    }
                }
                catch { }
            }
        }

        private static byte[] Mp3Cover(FileStream fs, long len)
        {
            long readLen = Math.Min(len, 8L * 1024 * 1024);
            byte[] b = ReadAt(fs, 0, (int)readLen);
            if (b.Length < 10 || b[0] != 'I' || b[1] != 'D' || b[2] != '3') return null;
            int ver = b[3];
            int flags = b[5];
            int end = Math.Min(b.Length, 10 + Syncsafe(b, 6));
            int pos = 10;
            if ((flags & 0x40) != 0)
            {
                if (ver == 4) pos += Syncsafe(b, pos);
                else pos += 4 + Be32(b, pos);
            }
            while (pos + 10 <= end)
            {
                if (!(b[pos] >= 'A' && b[pos] <= 'Z')) break;
                string id = Latin1.GetString(b, pos, 4);
                int size = ver == 4 ? Syncsafe(b, pos + 4) : Be32(b, pos + 4);
                if (size < 0 || pos + 10 + size > end) break;
                if (id == "APIC")
                {
                    int p = pos + 10;
                    int dataEnd = p + size;
                    int enc = p < dataEnd ? b[p] : 0;
                    p++;
                    while (p < dataEnd && b[p] != 0) p++;
                    p++;
                    p++;
                    if (enc == 1 || enc == 2)
                    {
                        while (p + 1 < dataEnd && !(b[p] == 0 && b[p + 1] == 0)) p += 2;
                        p += 2;
                    }
                    else
                    {
                        while (p < dataEnd && b[p] != 0) p++;
                        p++;
                    }
                    if (p < dataEnd)
                    {
                        byte[] img = new byte[dataEnd - p];
                        Array.Copy(b, p, img, 0, img.Length);
                        return img;
                    }
                }
                pos += 10 + size;
            }
            return null;
        }

        private static double Mp3Duration(FileStream fs, int start, long len, byte[] head)
        {
            int limit = Math.Min(head.Length - 4, start + 2 * 1024 * 1024);
            int frameStart = -1;
            int frameHeader = 0;
            for (int i = Math.Max(0, start); i < limit; i++)
            {
                if ((head[i] & 0xFF) == 0xFF && (head[i + 1] & 0xE0) == 0xE0)
                {
                    int h = ((head[i] & 0xFF) << 24) | ((head[i + 1] & 0xFF) << 16) | ((head[i + 2] & 0xFF) << 8) | (head[i + 3] & 0xFF);
                    if (ValidMp3Header(h)) { frameStart = i; frameHeader = h; break; }
                }
            }
            if (frameStart < 0) return 0;

            int versionBits = (frameHeader >> 19) & 3;
            int layerBits = (frameHeader >> 17) & 3;
            int bitrateIdx = (frameHeader >> 12) & 15;
            int rateIdx = (frameHeader >> 10) & 3;
            int padding = (frameHeader >> 9) & 1;
            if (bitrateIdx == 0 || bitrateIdx == 15 || rateIdx == 3) return 0;

            int sampleRate;
            if (versionBits == 3) sampleRate = new int[] { 44100, 48000, 32000 }[rateIdx];
            else if (versionBits == 2) sampleRate = new int[] { 22050, 24000, 16000 }[rateIdx];
            else sampleRate = new int[] { 11025, 12000, 8000 }[rateIdx];

            int bitrate;
            if (versionBits == 3)
            {
                if (layerBits == 3) bitrate = new int[] { 0, 32, 64, 96, 128, 160, 192, 224, 256, 288, 320, 352, 384, 416, 448, 0 }[bitrateIdx];
                else if (layerBits == 2) bitrate = new int[] { 0, 32, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320, 384, 0 }[bitrateIdx];
                else bitrate = new int[] { 0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320, 0 }[bitrateIdx];
            }
            else
            {
                if (layerBits == 3) bitrate = new int[] { 0, 32, 48, 56, 64, 80, 96, 112, 128, 144, 160, 176, 192, 224, 256, 0 }[bitrateIdx];
                else bitrate = new int[] { 0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160, 0 }[bitrateIdx];
            }
            bitrate *= 1000;
            if (bitrate <= 0) return 0;

            int samplesPerFrame = layerBits == 3 ? (versionBits == 3 ? 1152 : 576) : (layerBits == 2 ? 1152 : 384);
            int xingPos = frameStart + 4 + (versionBits == 3 ? 32 : 17);
            if (xingPos + 12 < head.Length)
            {
                string x = Latin1.GetString(head, xingPos, 4);
                if (x == "Xing" || x == "Info")
                {
                    int flags = Be32(head, xingPos + 4);
                    if ((flags & 1) != 0)
                    {
                        int frames = Be32(head, xingPos + 8);
                        if (frames > 0) return (double)frames * samplesPerFrame / sampleRate;
                    }
                }
            }

            long audioBytes = len - frameStart;
            return (double)audioBytes * 8.0 / bitrate;
        }

        private static bool ValidMp3Header(int h)
        {
            if ((h & 0xFFE00000) != 0xFFE00000) return false;
            int version = (h >> 19) & 3;
            int layer = (h >> 17) & 3;
            int bitrate = (h >> 12) & 15;
            int rate = (h >> 10) & 3;
            return version != 1 && layer != 0 && bitrate != 0 && bitrate != 15 && rate != 3;
        }

        /* ---------------- MP4 / M4A ---------------- */

        private static void ReadMp4(FileStream fs, long len, TrackMeta m)
        {
            WalkMp4(fs, 0, len, "", m, 0);
        }

        private static void WalkMp4(FileStream fs, long start, long end, string parent, TrackMeta m, int depth)
        {
            if (depth > 8) return;
            long pos = start;
            while (pos + 8 <= end)
            {
                byte[] h = ReadAt(fs, pos, 8);
                if (h.Length < 8) break;
                long size = ((long)h[0] << 24) | ((long)h[1] << 16) | ((long)h[2] << 8) | h[3];
                string type = Latin1.GetString(h, 4, 4);
                long headerSize = 8;
                if (size == 1)
                {
                    byte[] ext = ReadAt(fs, pos + 8, 8);
                    if (ext.Length < 8) break;
                    size = ((long)ext[0] << 56) | ((long)ext[1] << 48) | ((long)ext[2] << 40) | ((long)ext[3] << 32)
                         | ((long)ext[4] << 24) | ((long)ext[5] << 16) | ((long)ext[6] << 8) | ext[7];
                    headerSize = 16;
                }
                else if (size == 0) size = end - pos;
                if (size < headerSize || pos + size > end) break;

                string full = parent.Length == 0 ? type : parent + "/" + type;

                if (type == "mvhd")
                {
                    byte[] b = ReadAt(fs, pos + headerSize, (int)Math.Min(size - headerSize, 64));
                    if (b.Length >= 20)
                    {
                        if (b[0] == 1 && b.Length >= 32)
                        {
                            long timescale = Be32(b, 20);
                            long dur = ((long)Be32(b, 24) << 32) | (uint)Be32(b, 28);
                            if (timescale > 0) m.duration = (double)dur / timescale;
                        }
                        else
                        {
                            long timescale = Be32(b, 12);
                            long dur = Be32(b, 16);
                            if (timescale > 0) m.duration = (double)dur / timescale;
                        }
                    }
                }
                else if (type == "ilst")
                {
                    ParseIlst(fs, pos + headerSize, pos + size, m);
                }
                else if (type == "moov" || type == "udta" || type == "trak" || type == "mdia")
                {
                    WalkMp4(fs, pos + headerSize, pos + size, full, m, depth + 1);
                }
                else if (type == "meta")
                {
                    WalkMp4(fs, pos + headerSize + 4, pos + size, full, m, depth + 1);
                }
                pos += size;
            }
        }

        private static void ParseIlst(FileStream fs, long start, long end, TrackMeta m)
        {
            long pos = start;
            while (pos + 8 <= end)
            {
                byte[] h = ReadAt(fs, pos, 8);
                if (h.Length < 8) break;
                long size = ((long)h[0] << 24) | ((long)h[1] << 16) | ((long)h[2] << 8) | h[3];
                string tag = Latin1.GetString(h, 4, 4);
                if (size < 8 || pos + size > end) break;

                long dpos = pos + 8;
                long dend = pos + size;
                while (dpos + 8 <= dend)
                {
                    byte[] dh = ReadAt(fs, dpos, 8);
                    long dsize = ((long)dh[0] << 24) | ((long)dh[1] << 16) | ((long)dh[2] << 8) | dh[3];
                    string dtype = Latin1.GetString(dh, 4, 4);
                    if (dsize < 8 || dpos + dsize > dend) break;
                    if (dtype == "data")
                    {
                        int payload = (int)Math.Min(dsize - 8, 2 * 1024 * 1024);
                        byte[] data = ReadAt(fs, dpos + 8, payload);
                        if (data.Length >= 8)
                        {
                            byte[] value = new byte[data.Length - 8];
                            Array.Copy(data, 8, value, 0, value.Length);
                            ApplyMp4Tag(tag, value, m);
                        }
                        break;
                    }
                    dpos += dsize;
                }
                pos += size;
            }
        }

        private static void ApplyMp4Tag(string tag, byte[] value, TrackMeta m)
        {
            if (tag == "\u00A9nam") m.title = DecodeBytes(value, 0, value.Length);
            else if (tag == "\u00A9ART") m.artist = DecodeBytes(value, 0, value.Length);
            else if (tag == "\u00A9alb") m.album = DecodeBytes(value, 0, value.Length);
            else if (tag == "\u00A9day")
            {
                string s = DecodeBytes(value, 0, value.Length);
                if (s.Length >= 4) int.TryParse(s.Substring(0, 4), out m.year);
            }
            else if (tag == "trkn")
            {
                if (value.Length >= 4) m.track = (value[2] << 8) | value[3];
            }
            else if (tag == "covr") m.hasCover = true;
            else if (tag == "\u00A9lyr") m.embeddedLyrics = DecodeBytes(value, 0, value.Length).Replace("\r\n", "\n");
        }

        private static byte[] Mp4Cover(FileStream fs, long len)
        {
            TrackMeta tmp = new TrackMeta();
            return Mp4CoverSearch(fs, 0, len, tmp, 0);
        }

        private static byte[] Mp4CoverSearch(FileStream fs, long start, long end, TrackMeta m, int depth)
        {
            if (depth > 8) return null;
            long pos = start;
            while (pos + 8 <= end)
            {
                byte[] h = ReadAt(fs, pos, 8);
                if (h.Length < 8) break;
                long size = ((long)h[0] << 24) | ((long)h[1] << 16) | ((long)h[2] << 8) | h[3];
                string type = Latin1.GetString(h, 4, 4);
                long headerSize = 8;
                if (size == 1)
                {
                    byte[] ext = ReadAt(fs, pos + 8, 8);
                    size = ((long)ext[0] << 56) | ((long)ext[1] << 48) | ((long)ext[2] << 40) | ((long)ext[3] << 32)
                         | ((long)ext[4] << 24) | ((long)ext[5] << 16) | ((long)ext[6] << 8) | ext[7];
                    headerSize = 16;
                }
                else if (size == 0) size = end - pos;
                if (size < headerSize || pos + size > end) break;

                if (type == "covr")
                {
                    long dpos = pos + headerSize;
                    while (dpos + 8 <= pos + size)
                    {
                        byte[] dh = ReadAt(fs, dpos, 8);
                        long dsize = ((long)dh[0] << 24) | ((long)dh[1] << 16) | ((long)dh[2] << 8) | dh[3];
                        string dtype = Latin1.GetString(dh, 4, 4);
                        if (dsize < 8) break;
                        if (dtype == "data" && dsize > 8)
                        {
                            return ReadAt(fs, dpos + 16, (int)Math.Min(Math.Max(0, dsize - 16), 16 * 1024 * 1024));
                        }
                        dpos += dsize;
                    }
                }
                else if (type == "moov" || type == "udta" || type == "meta" || type == "ilst")
                {
                    long childStart = pos + headerSize + (type == "meta" ? 4 : 0);
                    byte[] r = Mp4CoverSearch(fs, childStart, pos + size, m, depth + 1);
                    if (r != null) return r;
                }
                pos += size;
            }
            return null;
        }

        /* ---------------- FLAC ---------------- */

        private static void ReadFlac(FileStream fs, long len, TrackMeta m)
        {
            byte[] magic = ReadAt(fs, 0, 4);
            if (magic.Length < 4 || magic[0] != 'f' || magic[1] != 'L' || magic[2] != 'a' || magic[3] != 'C') return;
            long pos = 4;
            for (int block = 0; block < 128 && pos + 4 <= len; block++)
            {
                byte[] h = ReadAt(fs, pos, 4);
                if (h.Length < 4) break;
                bool last = (h[0] & 0x80) != 0;
                int type = h[0] & 0x7F;
                int size = (h[1] << 16) | (h[2] << 8) | h[3];
                long dataPos = pos + 4;
                if (dataPos + size > len) break;
                if (type == 0 && size >= 34)
                {
                    byte[] b = ReadAt(fs, dataPos, 34);
                    int sampleRate = (b[10] << 12) | (b[11] << 4) | (b[12] >> 4);
                    long totalSamples = ((long)(b[13] & 0x0F) << 32) | ((long)b[14] << 24) | ((long)b[15] << 16) | ((long)b[16] << 8) | b[17];
                    if (sampleRate > 0 && totalSamples > 0) m.duration = (double)totalSamples / sampleRate;
                }
                else if (type == 4)
                {
                    byte[] b = ReadAt(fs, dataPos, (int)Math.Min(size, 4 * 1024 * 1024));
                    ParseVorbisComments(b, m);
                }
                else if (type == 6) m.hasCover = true;
                pos = dataPos + size;
                if (last) break;
            }
        }

        private static void ParseVorbisComments(byte[] b, TrackMeta m)
        {
            try
            {
                int p = 0;
                int vendorLen = Le32(b, p); p += 4 + vendorLen;
                if (p + 4 > b.Length) return;
                int count = Le32(b, p); p += 4;
                for (int i = 0; i < count && p + 4 <= b.Length; i++)
                {
                    int clen = Le32(b, p); p += 4;
                    if (clen < 0 || p + clen > b.Length) break;
                    string line = DecodeBytes(b, p, clen);
                    p += clen;
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string key = line.Substring(0, eq).Trim().ToUpperInvariant();
                    string val = line.Substring(eq + 1).Trim();
                    if (key == "TITLE") m.title = val;
                    else if (key == "ARTIST") m.artist = val;
                    else if (key == "ALBUM") m.album = val;
                    else if (key == "TRACKNUMBER")
                    {
                        int slash = val.IndexOf('/');
                        if (slash >= 0) val = val.Substring(0, slash);
                        int t; if (int.TryParse(val, out t)) m.track = t;
                    }
                    else if (key == "DATE" && val.Length >= 4) int.TryParse(val.Substring(0, 4), out m.year);
                    else if (key == "LYRICS" || key == "UNSYNCEDLYRICS") m.embeddedLyrics = val.Replace("\r\n", "\n");
                }
            }
            catch { }
        }

        private static byte[] FlacCover(FileStream fs, long len)
        {
            byte[] magic = ReadAt(fs, 0, 4);
            if (magic.Length < 4 || magic[0] != 'f' || magic[1] != 'L' || magic[2] != 'a' || magic[3] != 'C') return null;
            long pos = 4;
            for (int block = 0; block < 128 && pos + 4 <= len; block++)
            {
                byte[] h = ReadAt(fs, pos, 4);
                if (h.Length < 4) break;
                bool last = (h[0] & 0x80) != 0;
                int type = h[0] & 0x7F;
                int size = (h[1] << 16) | (h[2] << 8) | h[3];
                long dataPos = pos + 4;
                if (type == 6)
                {
                    byte[] b = ReadAt(fs, dataPos, (int)Math.Min(size, 16 * 1024 * 1024));
                    int p = 4;
                    int mimeLen = Le32(b, p); p += 4 + mimeLen;
                    int descLen = Le32(b, p); p += 4 + descLen;
                    p += 16;
                    int dataLen = Le32(b, p); p += 4;
                    if (dataLen > 0 && p + dataLen <= b.Length)
                    {
                        byte[] img = new byte[dataLen];
                        Array.Copy(b, p, img, 0, dataLen);
                        return img;
                    }
                    return null;
                }
                pos = dataPos + size;
                if (last) break;
            }
            return null;
        }

        /* ---------------- WAV ---------------- */

        private static void ReadWav(FileStream fs, long len, TrackMeta m)
        {
            byte[] h = ReadAt(fs, 0, 12);
            if (h.Length < 12 || h[0] != 'R' || h[1] != 'I' || h[2] != 'F' || h[3] != 'F') return;
            long pos = 12;
            int byteRate = 0;
            long dataSize = 0;
            for (int i = 0; i < 64 && pos + 8 <= len; i++)
            {
                byte[] ch = ReadAt(fs, pos, 8);
                string id = Latin1.GetString(ch, 0, 4);
                int sz = Le32(ch, 4);
                if (id == "fmt " && sz >= 16)
                {
                    byte[] f = ReadAt(fs, pos + 8, 16);
                    byteRate = Le32(f, 8);
                }
                else if (id == "data") dataSize = sz;
                pos += 8 + sz + (sz & 1);
            }
            if (byteRate > 0 && dataSize > 0) m.duration = (double)dataSize / byteRate;
        }

        /* ---------------- OGG ---------------- */

        private static void ReadOgg(FileStream fs, long len, TrackMeta m)
        {
            byte[] head = ReadAt(fs, 0, (int)Math.Min(len, 65536));
            int rate = 0;
            int preSkip = 0;
            bool opus = false;
            if (head.Length > 40 && head[1] == 'v' && head[2] == 'o')
            {
                int idx = IndexOf(head, Encoding.ASCII.GetBytes("vorbis"));
                if (idx >= 0 && idx + 15 < head.Length) rate = Le32(head, idx + 11);
            }
            int oi = IndexOf(head, Encoding.ASCII.GetBytes("OpusHead"));
            if (oi >= 0 && oi + 12 < head.Length)
            {
                opus = true;
                preSkip = head[oi + 10] | (head[oi + 11] << 8);
                rate = 48000;
            }
            if (rate <= 0) return;
            long tailLen = Math.Min(len, 256 * 1024);
            byte[] tail = ReadAt(fs, len - tailLen, (int)tailLen);
            int last = -1;
            for (int i = tail.Length - 4; i >= 0; i--)
            {
                if (tail[i] == 'O' && tail[i + 1] == 'g' && tail[i + 2] == 'g' && tail[i + 3] == 'S') { last = i; break; }
            }
            if (last >= 0 && last + 14 <= tail.Length)
            {
                long granule = Le64(tail, last + 6);
                if (opus) granule -= preSkip;
                if (granule > 0) m.duration = (double)granule / rate;
            }
        }

        private static int IndexOf(byte[] haystack, byte[] needle)
        {
            for (int i = 0; i <= haystack.Length - needle.Length; i++)
            {
                bool ok = true;
                for (int j = 0; j < needle.Length; j++) { if (haystack[i + j] != needle[j]) { ok = false; break; } }
                if (ok) return i;
            }
            return -1;
        }

        /* ---------------- sidecar cover ---------------- */

        private static byte[] SidecarCover(string audioPath)
        {
            try
            {
                string dir = Path.GetDirectoryName(audioPath);
                if (!Directory.Exists(dir)) return null;
                string[] names = new string[] { "cover.jpg", "cover.png", "folder.jpg", "folder.png", "Folder.jpg", "Front.jpg", "front.jpg", "AlbumArt.jpg" };
                foreach (string n in names)
                {
                    string p = Path.Combine(dir, n);
                    if (File.Exists(p)) return File.ReadAllBytes(p);
                }
                foreach (string f in Directory.GetFiles(dir))
                {
                    string name = Path.GetFileName(f).ToLowerInvariant();
                    if ((name.StartsWith("albumart") || name.StartsWith("folder")) && (name.EndsWith(".jpg") || name.EndsWith(".jpeg") || name.EndsWith(".png")))
                        return File.ReadAllBytes(f);
                }
            }
            catch { }
            return null;
        }
    }
}
