using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace LocalMusic
{
    public class HttpServer
    {
        private readonly TcpListener listener;
        private readonly Thread thread;
        private volatile bool running = true;
        private readonly MusicLibrary library;
        private readonly string uiDir;

        public Func<string, bool> RemoveRootHandler;
        public Action<string> RevealHandler;
        public Action<string> OpenFolderHandler;

        public int Port { get; private set; }

        // 固定端口可以让 WebView2 的 localStorage（收藏、排序、布局、播放设置）
        // 在多次启动之间保持同一个 origin；端口被占用时再退回随机端口。
        private const int PreferredPort = 45871;

        public HttpServer(MusicLibrary lib, string uiDir)
        {
            library = lib;
            this.uiDir = Path.GetFullPath(uiDir);
            listener = TryListen(PreferredPort);
            if (listener == null) listener = TryListen(0);
            if (listener == null) throw new IOException("无法启动本地音乐服务");
            Port = ((IPEndPoint)listener.LocalEndpoint).Port;
            try { ConfigStore.EnsureDirs(); File.WriteAllText(Path.Combine(ConfigStore.DataDir, "port.txt"), Port.ToString()); } catch { }
            thread = new Thread(Loop);
            thread.IsBackground = true;
            thread.Start();
        }

        private static TcpListener TryListen(int port)
        {
            TcpListener l = null;
            try
            {
                l = new TcpListener(IPAddress.Loopback, port);
                l.Start();
                return l;
            }
            catch
            {
                try { if (l != null) l.Stop(); } catch { }
                return null;
            }
        }

        public void Stop()
        {
            running = false;
            try { listener.Stop(); } catch { }
        }

        private void Loop()
        {
            while (running)
            {
                TcpClient client = null;
                try
                {
                    client = listener.AcceptTcpClient();
                    ThreadPool.QueueUserWorkItem(delegate (object state) { Handle((TcpClient)state); }, client);
                }
                catch
                {
                    if (client != null) { try { client.Close(); } catch { } }
                    if (!running) break;
                }
            }
        }

        private void Handle(TcpClient client)
        {
            try
            {
                client.NoDelay = true;
                client.ReceiveTimeout = 15000;
                client.SendTimeout = 30000;
                using (NetworkStream stream = client.GetStream())
                {
                    byte[] headerBytes = ReadHeader(stream);
                    if (headerBytes == null) return;
                    string headerText = Encoding.UTF8.GetString(headerBytes);
                    string[] lines = headerText.Split(new string[] { "\r\n" }, StringSplitOptions.None);
                    if (lines.Length == 0) return;
                    string[] requestLine = lines[0].Split(' ');
                    if (requestLine.Length < 2) return;
                    string method = requestLine[0];
                    string rawUrl = requestLine[1];
                    Dictionary<string, string> headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    for (int i = 1; i < lines.Length; i++)
                    {
                        int c = lines[i].IndexOf(':');
                        if (c > 0) headers[lines[i].Substring(0, c).Trim()] = lines[i].Substring(c + 1).Trim();
                    }

                    string rawPath = rawUrl;
                    string rawQuery = "";
                    int qi = rawUrl.IndexOf('?');
                    if (qi >= 0) { rawPath = rawUrl.Substring(0, qi); rawQuery = rawUrl.Substring(qi + 1); }
                    string path = Uri.UnescapeDataString(rawPath);
                    Dictionary<string, string> query = ParseQuery(rawQuery);

                    bool head = string.Equals(method, "HEAD", StringComparison.OrdinalIgnoreCase);

                    if (path == "/" || path == "/index.html")
                    {
                        ServeStatic(stream, "index.html", head);
                    }
                    else if (path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase))
                    {
                        HandleApi(stream, path, query, head);
                    }
                    else if (path.StartsWith("/audio", StringComparison.OrdinalIgnoreCase))
                    {
                        ServeAudio(stream, query, headers, head);
                    }
                    else
                    {
                        ServeStatic(stream, path.TrimStart('/'), head);
                    }
                }
            }
            catch (IOException) { }
            catch (Exception ex) { ConfigStore.Log("http :: " + ex.ToString()); }
            finally
            {
                try { client.Close(); } catch { }
            }
        }

        private static byte[] ReadHeader(NetworkStream stream)
        {
            MemoryStream ms = new MemoryStream();
            byte[] one = new byte[1];
            int state = 0;
            while (ms.Length < 65536)
            {
                int n = stream.Read(one, 0, 1);
                if (n <= 0) return null;
                byte b = one[0];
                ms.WriteByte(b);
                if (state == 0 && b == '\r') state = 1;
                else if (state == 1 && b == '\n') state = 2;
                else if (state == 2 && b == '\r') state = 3;
                else if (state == 3 && b == '\n') return ms.ToArray();
                else state = 0;
            }
            return null;
        }

        private static Dictionary<string, string> ParseQuery(string raw)
        {
            Dictionary<string, string> d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrEmpty(raw)) return d;
            foreach (string part in raw.Split('&'))
            {
                if (part.Length == 0) continue;
                int eq = part.IndexOf('=');
                string k = eq >= 0 ? part.Substring(0, eq) : part;
                string v = eq >= 0 ? part.Substring(eq + 1) : "";
                try
                {
                    k = Uri.UnescapeDataString(k.Replace("+", " "));
                    v = Uri.UnescapeDataString(v.Replace("+", " "));
                }
                catch { }
                d[k] = v;
            }
            return d;
        }

        private void HandleApi(NetworkStream stream, string path, Dictionary<string, string> query, bool head)
        {
            string p = path.ToLowerInvariant();
            if (p == "/api/songs")
            {
                SendText(stream, 200, "OK", "application/json; charset=utf-8", library.SongsJson(), head, "no-store");
                return;
            }
            if (p == "/api/status")
            {
                SendText(stream, 200, "OK", "application/json; charset=utf-8", library.StatusJson(), head, "no-store");
                return;
            }
            if (p == "/api/rescan")
            {
                library.StartScan();
                SendJson(stream, head, "{\"ok\":true}");
                return;
            }
            if (p == "/api/roots")
            {
                Dictionary<string, object> root = new Dictionary<string, object>();
                root["roots"] = library.Roots;
                SendText(stream, 200, "OK", "application/json; charset=utf-8", new JavaScriptSerializer().Serialize(root), head, "no-store");
                return;
            }
            if (p == "/api/lyrics")
            {
                int id = GetInt(query, "id");
                string text = library.GetLyrics(id);
                SendText(stream, 200, "OK", "text/plain; charset=utf-8", text, head, "no-store");
                return;
            }
            if (p == "/api/cover")
            {
                int id = GetInt(query, "id");
                byte[] data = library.GetCover(id);
                if (data == null || data.Length == 0)
                {
                    SendText(stream, 404, "Not Found", "text/plain; charset=utf-8", "no cover", head, "no-store");
                    return;
                }
                SendBytes(stream, 200, "OK", ImageMime(data), data, head, "public, max-age=86400");
                return;
            }
            if (p == "/api/reveal")
            {
                int id = GetInt(query, "id");
                Song s = library.GetSong(id);
                if (s != null && RevealHandler != null) RevealHandler(s.path);
                SendJson(stream, head, "{\"ok\":true}");
                return;
            }
            if (p == "/api/openfolder")
            {
                string folder = query.ContainsKey("path") ? query["path"] : "";
                if (Directory.Exists(folder) && OpenFolderHandler != null) OpenFolderHandler(folder);
                SendJson(stream, head, "{\"ok\":true}");
                return;
            }
            if (p == "/api/removeroot")
            {
                string folder = query.ContainsKey("path") ? query["path"] : "";
                bool ok = RemoveRootHandler != null && RemoveRootHandler(folder);
                SendJson(stream, head, "{\"ok\":" + (ok ? "true" : "false") + "}");
                return;
            }
            if (p == "/api/ping")
            {
                SendJson(stream, head, "{\"ok\":true,\"port\":" + Port + "}");
                return;
            }
            SendText(stream, 404, "Not Found", "text/plain; charset=utf-8", "not found", head, "no-store");
        }

        private static int GetInt(Dictionary<string, string> q, string key)
        {
            int v = 0;
            if (q.ContainsKey(key)) int.TryParse(q[key], out v);
            return v;
        }

        private void ServeStatic(NetworkStream stream, string rel, bool head)
        {
            try
            {
                string full = Path.GetFullPath(Path.Combine(uiDir, rel.Replace('/', Path.DirectorySeparatorChar)));
                string guard = uiDir.TrimEnd('\\') + "\\";
                if (!full.StartsWith(guard, StringComparison.OrdinalIgnoreCase) && !string.Equals(full, uiDir, StringComparison.OrdinalIgnoreCase))
                {
                    SendText(stream, 403, "Forbidden", "text/plain; charset=utf-8", "forbidden", head, "no-store");
                    return;
                }
                if (!File.Exists(full))
                {
                    SendText(stream, 404, "Not Found", "text/plain; charset=utf-8", "not found", head, "no-store");
                    return;
                }
                byte[] data = File.ReadAllBytes(full);
                SendBytes(stream, 200, "OK", MimeFor(full), data, head, "no-cache");
            }
            catch (Exception ex)
            {
                ConfigStore.Log("static " + rel + " :: " + ex.Message);
                SendText(stream, 500, "Internal Server Error", "text/plain; charset=utf-8", "error", head, "no-store");
            }
        }

        private void ServeAudio(NetworkStream stream, Dictionary<string, string> query, Dictionary<string, string> headers, bool head)
        {
            int id = GetInt(query, "id");
            Song s = library.GetSong(id);
            if (s == null || !File.Exists(s.path))
            {
                SendText(stream, 404, "Not Found", "text/plain; charset=utf-8", "audio not found", head, "no-store");
                return;
            }
            using (FileStream fs = new FileStream(s.path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                long total = fs.Length;
                long start = 0;
                long end = total - 1;
                bool partial = false;
                string range;
                if (headers.TryGetValue("Range", out range) && !string.IsNullOrEmpty(range) && range.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase))
                {
                    string spec = range.Substring(6).Split(',')[0].Trim();
                    int dash = spec.IndexOf('-');
                    if (dash >= 0)
                    {
                        string a = spec.Substring(0, dash).Trim();
                        string b = spec.Substring(dash + 1).Trim();
                        if (a.Length == 0)
                        {
                            long suffix;
                            if (long.TryParse(b, out suffix)) { start = Math.Max(0, total - suffix); end = total - 1; }
                        }
                        else
                        {
                            long.TryParse(a, out start);
                            if (b.Length > 0) long.TryParse(b, out end); else end = total - 1;
                        }
                        if (start < 0) start = 0;
                        if (end >= total) end = total - 1;
                        if (start > end || start >= total)
                        {
                            string hdr416 = "HTTP/1.1 416 Range Not Satisfiable\r\nContent-Range: bytes */" + total + "\r\nConnection: close\r\n\r\n";
                            byte[] hb = Encoding.ASCII.GetBytes(hdr416);
                            stream.Write(hb, 0, hb.Length);
                            return;
                        }
                        partial = true;
                    }
                }

                long length = end - start + 1;
                StringBuilder sb = new StringBuilder();
                sb.Append(partial ? "HTTP/1.1 206 Partial Content\r\n" : "HTTP/1.1 200 OK\r\n");
                sb.Append("Content-Type: ").Append(MimeFor(s.path)).Append("\r\n");
                sb.Append("Content-Length: ").Append(length).Append("\r\n");
                sb.Append("Accept-Ranges: bytes\r\n");
                if (partial) sb.Append("Content-Range: bytes ").Append(start).Append("-").Append(end).Append("/").Append(total).Append("\r\n");
                sb.Append("Cache-Control: public, max-age=3600\r\n");
                sb.Append("Connection: close\r\n\r\n");
                byte[] header = Encoding.ASCII.GetBytes(sb.ToString());
                stream.Write(header, 0, header.Length);
                if (head) return;

                fs.Position = start;
                byte[] buf = new byte[64 * 1024];
                long remaining = length;
                while (remaining > 0)
                {
                    int want = (int)Math.Min(buf.Length, remaining);
                    int n = fs.Read(buf, 0, want);
                    if (n <= 0) break;
                    stream.Write(buf, 0, n);
                    remaining -= n;
                }
            }
        }

        private static void SendJson(NetworkStream stream, bool head, string json)
        {
            SendText(stream, 200, "OK", "application/json; charset=utf-8", json, head, "no-store");
        }

        private static void SendText(NetworkStream stream, int code, string status, string contentType, string body, bool head, string cache)
        {
            byte[] data = Encoding.UTF8.GetBytes(body ?? "");
            bool hasBody = !head && code != 204 && code != 304;
            StringBuilder sb = new StringBuilder();
            sb.Append("HTTP/1.1 ").Append(code).Append(' ').Append(status).Append("\r\n");
            sb.Append("Content-Type: ").Append(contentType).Append("\r\n");
            sb.Append("Content-Length: ").Append(data.Length).Append("\r\n");
            sb.Append("Cache-Control: ").Append(cache).Append("\r\n");
            sb.Append("X-Content-Type-Options: nosniff\r\n");
            sb.Append("Connection: close\r\n\r\n");
            byte[] header = Encoding.ASCII.GetBytes(sb.ToString());
            stream.Write(header, 0, header.Length);
            if (hasBody) stream.Write(data, 0, data.Length);
        }

        private static void SendBytes(NetworkStream stream, int code, string status, string contentType, byte[] data, bool head, string cache)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("HTTP/1.1 ").Append(code).Append(' ').Append(status).Append("\r\n");
            sb.Append("Content-Type: ").Append(contentType).Append("\r\n");
            sb.Append("Content-Length: ").Append(data.Length).Append("\r\n");
            sb.Append("Cache-Control: ").Append(cache).Append("\r\n");
            sb.Append("X-Content-Type-Options: nosniff\r\n");
            sb.Append("Connection: close\r\n\r\n");
            byte[] header = Encoding.ASCII.GetBytes(sb.ToString());
            stream.Write(header, 0, header.Length);
            if (!head) stream.Write(data, 0, data.Length);
        }

        private static string MimeFor(string path)
        {
            string e = Path.GetExtension(path).ToLowerInvariant();
            switch (e)
            {
                case ".html": case ".htm": return "text/html; charset=utf-8";
                case ".css": return "text/css; charset=utf-8";
                case ".js": return "application/javascript; charset=utf-8";
                case ".json": return "application/json; charset=utf-8";
                case ".svg": return "image/svg+xml";
                case ".png": return "image/png";
                case ".jpg": case ".jpeg": return "image/jpeg";
                case ".webp": return "image/webp";
                case ".gif": return "image/gif";
                case ".ico": return "image/x-icon";
                case ".woff2": return "font/woff2";
                case ".mp3": return "audio/mpeg";
                case ".m4a": case ".m4b": case ".mp4": case ".aac": return "audio/mp4";
                case ".flac": return "audio/flac";
                case ".wav": return "audio/wav";
                case ".ogg": case ".opus": return "audio/ogg";
                case ".ape": return "audio/x-ape";
                case ".wma": return "audio/x-ms-wma";
                default: return "application/octet-stream";
            }
        }

        private static string ImageMime(byte[] b)
        {
            if (b.Length >= 3 && b[0] == 0xFF && b[1] == 0xD8) return "image/jpeg";
            if (b.Length >= 8 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47) return "image/png";
            if (b.Length >= 3 && b[0] == 'G' && b[1] == 'I' && b[2] == 'F') return "image/gif";
            if (b.Length >= 2 && b[0] == 'B' && b[1] == 'M') return "image/bmp";
            if (b.Length >= 12 && b[0] == 'R' && b[1] == 'I' && b[2] == 'F' && b[3] == 'F' && b[8] == 'W' && b[9] == 'E' && b[10] == 'B' && b[11] == 'P') return "image/webp";
            return "application/octet-stream";
        }
    }
}
